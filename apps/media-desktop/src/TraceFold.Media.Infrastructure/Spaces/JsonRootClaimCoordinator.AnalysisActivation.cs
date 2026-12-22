using System.Security.Cryptography;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence.Analysis;

namespace TraceFold.Media.Infrastructure.Spaces;

internal enum AnalysisSpaceActivationPublicationStatus
{
    Created,
    Replayed
}

/// <summary>
/// Durable first-enrollment provenance only. It is not a writer lease, a
/// current-owner assertion, or ongoing Analysis authority.
/// </summary>
internal sealed record AnalysisSpaceActivationPublicationResult(
    AnalysisSpaceActivationPublicationStatus Status,
    Guid EventId,
    long Sequence,
    string RecordSha256,
    string LedgerSha256,
    SpaceId SpaceId,
    string DescriptorSha256,
    RootClaimLeaseReference LeaseReference,
    DateTimeOffset ActivatedAtUtc,
    string RegistryRawSha256,
    long RegistryGeneration);

internal enum AnalysisSpaceActivationReadStatus
{
    KnownAbsent,
    Found
}

internal sealed record AnalysisSpaceActivationReadEvent(
    Guid EventId,
    long Sequence,
    string RecordSha256,
    string Nonce,
    SpaceId SpaceId,
    string DescriptorSha256,
    RootClaimLeaseReference LeaseReference,
    DateTimeOffset ActivatedAtUtc,
    string RegistryRawSha256,
    long RegistryGeneration);

internal sealed record AnalysisSpaceActivationReadResult(
    AnalysisSpaceActivationReadStatus Status,
    string? LedgerSha256,
    AnalysisSpaceActivationReadEvent? Event);

public sealed partial class JsonRootClaimCoordinator
{
    private const string AnalysisSpaceActivationLedgerFileName =
        "analysis-space-activation-ledger.json";

    /// <summary>
    /// Creates or replays the first Analysis activation event for one managed
    /// space. The supplied object must be this coordinator's genuine retained
    /// lease; a copied reference or another coordinator's lease is insufficient.
    /// </summary>
    internal AnalysisSpaceActivationPublicationResult EnsureAnalysisSpaceActivation(
        IRootClaimLease retainedLease)
    {
        ArgumentNullException.ThrowIfNull(retainedLease);
        if (retainedLease is not CreatedManagedLease managed
            || !managed.BelongsTo(this))
        {
            throw new SpaceClaimException(
                "analysis.activation.genuine_managed_lease_required");
        }

        return managed.EnsureAnalysisSpaceActivation();
    }

    /// <summary>
    /// Reads immutable first-enrollment provenance from the fixed read-side
    /// sidecar. It performs no activation, append, nonce/time minting or file
    /// publication and grants no current-space authority.
    /// </summary>
    internal AnalysisSpaceActivationReadResult
        ReadExistingAnalysisSpaceActivation(
            IRootClaimLease retainedLease)
    {
        ArgumentNullException.ThrowIfNull(retainedLease);
        if (retainedLease is not CreatedManagedLease managed
            || !managed.BelongsTo(this))
        {
            throw new SpaceClaimException(
                "analysis.activation.genuine_managed_lease_required");
        }

        return managed.ReadExistingAnalysisSpaceActivation();
    }

    private sealed partial class CreatedManagedLease
    {
        internal AnalysisSpaceActivationReadResult
            ReadExistingAnalysisSpaceActivation()
        {
            lock (_sync)
            {
                RequireAnalysisActivationLease();
                SpaceRegistryFile.Session? locked = null;
                var temporary = new List<IRootIdentityHandle>();
                AnalysisSpaceActivationReadResult? result = null;
                Exception? primary = null;
                try
                {
                    locked = _coordinator._registry.OpenAdmissionSession();
                    result = ReadExistingAnalysisSpaceActivationCore(
                        locked,
                        temporary);
                }
                catch (Exception exception)
                {
                    primary = exception;
                }
                var cleanup = new List<Exception>();
                foreach (IRootIdentityHandle guard in temporary)
                    DisposeCreationResource(guard, cleanup);
                if (locked is not null)
                    DisposeCreationResource(locked, cleanup);
                ThrowOwnedOperationFailures(
                    primary,
                    cleanup,
                    "analysis.activation.read_cleanup_failed");
                return result
                    ?? throw new SpaceClaimException(
                        "analysis.activation.read_result_missing");
            }
        }

        private AnalysisSpaceActivationReadResult
            ReadExistingAnalysisSpaceActivationCore(
                SpaceRegistryFile.Session locked,
                List<IRootIdentityHandle> temporary)
        {
            WriterSessionRegistration registration =
                _coordinator.RequireRootCreation(locked, _own);
            if (registration.State != WriterSessionState.Active
                || registration.Phase
                    != WriterRegistrationPhase.Registered)
            {
                throw new SpaceClaimException(
                    "analysis.activation.active_registered_owner_required");
            }
            if (locked.Version3?.ActiveRelocation is not null)
            {
                throw new SpaceClaimException(
                    "analysis.activation.registry_relocation_active");
            }

            RootIdentitySnapshot root =
                _coordinator.Resolve(
                    Context.DataRoot.CanonicalPath,
                    temporary);
            if (root.Identity != Context.DataRoot.Identity
                || !string.Equals(
                    root.CanonicalPath,
                    Context.DataRoot.CanonicalPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new SpaceClaimException(
                    "analysis.activation.data_root_changed");
            }

            SpaceContext fresh =
                JsonRootClaimCoordinator.ReadContext(root);
            if (fresh.SpaceId != Context.SpaceId
                || fresh.Descriptor != Context.Descriptor
                || !string.Equals(
                    fresh.DescriptorSha256,
                    Context.DescriptorSha256,
                    StringComparison.Ordinal))
            {
                throw new SpaceClaimException(
                    "analysis.activation.descriptor_changed");
            }

            SpaceRootRegistration? ownership =
                locked.Document.Ownerships.SingleOrDefault(
                    item => item.SpaceId == fresh.SpaceId);
            if (ownership is null
                || ownership.Identity != root.Identity
                || !string.Equals(
                    ownership.CanonicalPath,
                    root.CanonicalPath,
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    ownership.DescriptorSha256,
                    fresh.DescriptorSha256,
                    StringComparison.Ordinal))
            {
                throw new SpaceClaimException(
                    "analysis.activation.ownership_tuple_changed");
            }

            SpaceCreationIntent.RequireReady(fresh);
            if (JsonRootClaimCoordinator.Overlaps(
                root,
                locked.NamespaceSnapshot))
            {
                throw new SpaceClaimException(
                    "analysis.activation.ledger_namespace_overlaps_root");
            }

            string pinnedNamespaceParent =
                locked.NamespaceSnapshot.CanonicalPath;
            string target = Path.Combine(
                pinnedNamespaceParent,
                AnalysisSpaceActivationLedgerFileName);
            byte[]? bytes =
                ReadAnalysisActivationLedgerOrMissing(
                    target,
                    pinnedNamespaceParent);
            if (bytes is null)
            {
                return new(
                    AnalysisSpaceActivationReadStatus.KnownAbsent,
                    LedgerSha256: null,
                    Event: null);
            }

            AnalysisSpaceActivationLedger ledger =
                AnalysisSpaceActivationLedgerCodec.Decode(
                    bytes,
                    locked.Document.UserScope);
            AnalysisSpaceActivationEvent? activation =
                ledger.Events.SingleOrDefault(
                    item => item.SpaceId == fresh.SpaceId);
            if (activation is null)
            {
                return new(
                    AnalysisSpaceActivationReadStatus.KnownAbsent,
                    ledger.LedgerSha256,
                    Event: null);
            }
            if (!string.Equals(
                activation.DescriptorSha256,
                fresh.DescriptorSha256,
                StringComparison.Ordinal))
            {
                throw new SpaceClaimException(
                    "analysis.activation.read_descriptor_conflict");
            }

            return new(
                AnalysisSpaceActivationReadStatus.Found,
                ledger.LedgerSha256,
                new AnalysisSpaceActivationReadEvent(
                    activation.EventId,
                    activation.Sequence,
                    activation.RecordSha256,
                    activation.Nonce,
                    activation.SpaceId,
                    activation.DescriptorSha256,
                    activation.LeaseReference,
                    activation.CanonicalUtc,
                    activation.RegistryRawSha256,
                    activation.RegistryGeneration));
        }

        internal AnalysisSpaceActivationPublicationResult
            EnsureAnalysisSpaceActivation()
        {
            lock (_sync)
            {
                RequireAnalysisActivationLease();
                SpaceRegistryFile.Session? locked = null;
                var temporary = new List<IRootIdentityHandle>();
                AnalysisSpaceActivationPublicationResult? result = null;
                Exception? primary = null;
                try
                {
                    locked = _coordinator._registry.OpenAdmissionSession();
                    result = EnsureAnalysisSpaceActivationCore(
                        locked,
                        temporary);
                }
                catch (Exception exception)
                {
                    primary = exception;
                }
                var cleanup = new List<Exception>();
                foreach (IRootIdentityHandle guard in temporary)
                    DisposeCreationResource(guard, cleanup);
                if (locked is not null)
                    DisposeCreationResource(locked, cleanup);
                ThrowOwnedOperationFailures(
                    primary,
                    cleanup,
                    "analysis.activation.cleanup_failed");
                return result
                    ?? throw new SpaceClaimException(
                        "analysis.activation.publication_result_missing");
            }
        }

        private AnalysisSpaceActivationPublicationResult
            EnsureAnalysisSpaceActivationCore(
                SpaceRegistryFile.Session locked,
                List<IRootIdentityHandle> temporary)
        {
            WriterSessionRegistration registration =
                _coordinator.RequireRootCreation(locked, _own);
            if (registration.State != WriterSessionState.Active
                || registration.Phase
                    != WriterRegistrationPhase.Registered)
            {
                throw new SpaceClaimException(
                    "analysis.activation.active_registered_owner_required");
            }
            if (locked.Version3?.ActiveRelocation is not null)
            {
                throw new SpaceClaimException(
                    "analysis.activation.registry_relocation_active");
            }

            RootIdentitySnapshot root =
                _coordinator.Resolve(
                    Context.DataRoot.CanonicalPath,
                    temporary);
            if (root.Identity != Context.DataRoot.Identity
                || !string.Equals(
                    root.CanonicalPath,
                    Context.DataRoot.CanonicalPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new SpaceClaimException(
                    "analysis.activation.data_root_changed");
            }

            SpaceContext fresh =
                JsonRootClaimCoordinator.ReadContext(root);
            if (fresh.SpaceId != Context.SpaceId
                || fresh.Descriptor != Context.Descriptor
                || !string.Equals(
                    fresh.DescriptorSha256,
                    Context.DescriptorSha256,
                    StringComparison.Ordinal))
            {
                throw new SpaceClaimException(
                    "analysis.activation.descriptor_changed");
            }

            SpaceRootRegistration? ownership =
                locked.Document.Ownerships.SingleOrDefault(
                    item => item.SpaceId == fresh.SpaceId);
            if (ownership is null
                || ownership.Identity != root.Identity
                || !string.Equals(
                    ownership.CanonicalPath,
                    root.CanonicalPath,
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    ownership.DescriptorSha256,
                    fresh.DescriptorSha256,
                    StringComparison.Ordinal))
            {
                throw new SpaceClaimException(
                    "analysis.activation.ownership_tuple_changed");
            }

            SpaceCreationIntent.RequireReady(fresh);
            if (JsonRootClaimCoordinator.Overlaps(
                root,
                locked.NamespaceSnapshot))
            {
                throw new SpaceClaimException(
                    "analysis.activation.ledger_namespace_overlaps_root");
            }

            string pinnedNamespaceParent =
                locked.NamespaceSnapshot.CanonicalPath;
            string target = Path.Combine(
                pinnedNamespaceParent,
                AnalysisSpaceActivationLedgerFileName);
            byte[]? existing =
                ReadAnalysisActivationLedgerOrMissing(
                    target,
                    pinnedNamespaceParent);
            AnalysisSpaceActivationCandidate candidate =
                CreateAnalysisActivationCandidate(locked, fresh);
            AnalysisSpaceActivationLedger current = existing is null
                ? AnalysisSpaceActivationLedger.CreateEmpty(
                    locked.Document.UserScope)
                : AnalysisSpaceActivationLedgerCodec.Decode(
                    existing,
                    locked.Document.UserScope);
            AnalysisSpaceActivationAppendResult append =
                AnalysisSpaceActivationLedgerCodec.Append(
                    current,
                    candidate);
            if (append.Status == AnalysisSpaceActivationAppendStatus.Conflict)
            {
                throw new AnalysisSpaceActivationLedgerException(
                    "space.activation.publication_conflict",
                    append.ReasonCode
                        ?? "space.activation.publication_conflict");
            }

            AnalysisSpaceActivationEvent durable = append.Event
                ?? throw new SpaceClaimException(
                    "analysis.activation.durable_event_missing");
            if (append.Status
                == AnalysisSpaceActivationAppendStatus.Replayed)
            {
                if (existing is null)
                {
                    throw new SpaceClaimException(
                        "analysis.activation.replay_without_ledger");
                }
                RequireAnalysisActivationLedgerUnchanged(
                    target,
                    existing,
                    pinnedNamespaceParent,
                    locked.Document.UserScope);
                return ConfirmAnalysisActivationPublication(
                    target,
                    pinnedNamespaceParent,
                    locked.Document.UserScope,
                    append.Ledger,
                    durable,
                    AnalysisSpaceActivationPublicationStatus.Replayed);
            }
            if (append.Status
                != AnalysisSpaceActivationAppendStatus.Appended)
            {
                throw new SpaceClaimException(
                    "analysis.activation.append_outcome_unknown");
            }

            byte[] replacement =
                AnalysisSpaceActivationLedgerCodec.Encode(append.Ledger);
            if (existing is null)
            {
                PublishInitialAnalysisActivationLedger(
                    target,
                    pinnedNamespaceParent,
                    replacement);
            }
            else
            {
                RequireAnalysisActivationReplacementLimit(
                    existing,
                    replacement);
                SpaceMetadataPublication.Publish(
                    target,
                    existing,
                    replacement);
            }

            return ConfirmAnalysisActivationPublication(
                target,
                pinnedNamespaceParent,
                locked.Document.UserScope,
                append.Ledger,
                durable,
                AnalysisSpaceActivationPublicationStatus.Created);
        }

        private void RequireAnalysisActivationLease()
        {
            if (_ended
                || !_completed
                || _operationFaulted
                || _lifecycleClosing
                || _relocationSealed
                || !_own.File.CanRead
                || _own.File.SafeFileHandle.IsClosed
                || _own.File.SafeFileHandle.IsInvalid)
            {
                throw new SpaceClaimException(
                    "analysis.activation.live_managed_lease_required");
            }
        }

        private AnalysisSpaceActivationCandidate
            CreateAnalysisActivationCandidate(
                SpaceRegistryFile.Session locked,
                SpaceContext fresh)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(32);
            return new AnalysisSpaceActivationCandidate(
                Guid.NewGuid(),
                locked.Document.UserScope,
                fresh.SpaceId,
                fresh.DescriptorSha256,
                Reference,
                DateTimeOffset.UtcNow,
                Convert.ToBase64String(nonce)
                    .TrimEnd('=')
                    .Replace('+', '-')
                    .Replace('/', '_'),
                locked.RegistryRawSha256,
                locked.Document.Generation);
        }

        private void PublishInitialAnalysisActivationLedger(
            string target,
            string pinnedNamespaceParent,
            byte[] expected)
        {
            string pending = target + "."
                + Guid.NewGuid().ToString("N") + ".pending";
            using (var stream = new FileStream(
                pending,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                stream.Write(expected);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(pending, target, overwrite: false);
            }
            catch (Exception moveFailure)
                when (moveFailure is IOException
                    or UnauthorizedAccessException
                    or ArgumentException)
            {
                byte[]? raced =
                    ReadAnalysisActivationLedgerOrMissing(
                        target,
                        pinnedNamespaceParent);
                if (raced is null
                    || !raced.AsSpan().SequenceEqual(expected))
                {
                    throw new SpaceClaimException(
                        "analysis.activation.initial_publication_unknown",
                        moveFailure);
                }
            }
        }

        private static byte[]? ReadAnalysisActivationLedgerOrMissing(
            string target,
            string pinnedNamespaceParent)
        {
            string? targetParent = Path.GetDirectoryName(target);
            if (!Path.IsPathFullyQualified(target)
                || !Path.IsPathFullyQualified(pinnedNamespaceParent)
                || targetParent is null
                || !string.Equals(
                    Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(targetParent)),
                    Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(pinnedNamespaceParent)),
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    Path.GetFileName(target),
                    AnalysisSpaceActivationLedgerFileName,
                    StringComparison.Ordinal))
            {
                throw new SpaceClaimException(
                    "analysis.activation.ledger_path_unknown");
            }

            try
            {
                return SpaceRegistryFile.ReadFile(
                    target,
                    AnalysisSpaceActivationLedgerCodec
                        .MaximumLedgerUtf8Bytes);
            }
            catch (IOException exception)
                when ((exception.HResult & 0xffff) == 2)
            {
                return null;
            }
            catch (Exception exception)
                when (exception is IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or SpaceClaimException)
            {
                throw new SpaceClaimException(
                    "analysis.activation.ledger_read_unknown",
                    exception);
            }
        }

        private static void RequireAnalysisActivationLedgerUnchanged(
            string target,
            byte[] expected,
            string pinnedNamespaceParent,
            string userScope)
        {
            byte[]? actual =
                ReadAnalysisActivationLedgerOrMissing(
                    target,
                    pinnedNamespaceParent);
            if (actual is null
                || !actual.AsSpan().SequenceEqual(expected))
            {
                throw new SpaceClaimException(
                    "analysis.activation.ledger_changed_during_replay");
            }
            _ = AnalysisSpaceActivationLedgerCodec.Decode(
                actual,
                userScope);
        }

        private static void RequireAnalysisActivationReplacementLimit(
            byte[] expectedCurrent,
            byte[] replacement)
        {
            if (expectedCurrent.Length
                    > SpaceRegistryCodec.MaximumByteLength
                || replacement.Length
                    > SpaceRegistryCodec.MaximumByteLength)
            {
                throw new SpaceClaimException(
                    "analysis.activation.publication_metadata_limit");
            }
        }

        private static AnalysisSpaceActivationPublicationResult
            ConfirmAnalysisActivationPublication(
                string target,
                string pinnedNamespaceParent,
                string userScope,
                AnalysisSpaceActivationLedger expectedLedger,
                AnalysisSpaceActivationEvent expectedEvent,
                AnalysisSpaceActivationPublicationStatus status)
        {
            byte[] expected =
                AnalysisSpaceActivationLedgerCodec.Encode(expectedLedger);
            byte[]? actual =
                ReadAnalysisActivationLedgerOrMissing(
                    target,
                    pinnedNamespaceParent);
            if (actual is null
                || !actual.AsSpan().SequenceEqual(expected))
            {
                throw new SpaceClaimException(
                    "analysis.activation.publication_readback_unknown");
            }

            AnalysisSpaceActivationLedger decoded;
            try
            {
                decoded = AnalysisSpaceActivationLedgerCodec.Decode(
                    actual,
                    userScope);
            }
            catch (AnalysisSpaceActivationLedgerException exception)
            {
                throw new SpaceClaimException(
                    "analysis.activation.publication_readback_unknown",
                    exception);
            }
            AnalysisSpaceActivationEvent? durable =
                decoded.Events.SingleOrDefault(
                    item => item.EventId == expectedEvent.EventId);
            if (durable is null
                || durable.Sequence != expectedEvent.Sequence
                || !string.Equals(
                    durable.RecordSha256,
                    expectedEvent.RecordSha256,
                    StringComparison.Ordinal)
                || !string.Equals(
                    decoded.LedgerSha256,
                    expectedLedger.LedgerSha256,
                    StringComparison.Ordinal))
            {
                throw new SpaceClaimException(
                    "analysis.activation.publication_readback_mismatch");
            }

            return new AnalysisSpaceActivationPublicationResult(
                status,
                durable.EventId,
                durable.Sequence,
                durable.RecordSha256,
                decoded.LedgerSha256,
                durable.SpaceId,
                durable.DescriptorSha256,
                durable.LeaseReference,
                durable.CanonicalUtc,
                durable.RegistryRawSha256,
                durable.RegistryGeneration);
        }
    }
}
