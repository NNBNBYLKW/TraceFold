using System.Text.RegularExpressions;

namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Pure ledger transition policy. Persistence must execute the same checks,
/// idempotency lookup and revision update atomically in its store transaction.
/// </summary>
public static partial class SoftwareLaunchLedgerStateMachine
{
    public static bool IsTerminal(SoftwareLaunchLedgerState state) =>
        state is SoftwareLaunchLedgerState.Exited
            or SoftwareLaunchLedgerState.NotStarted;

    public static bool IsNonterminal(SoftwareLaunchLedgerState state) =>
        state is SoftwareLaunchLedgerState.Starting
            or SoftwareLaunchLedgerState.CreatedSuspended
            or SoftwareLaunchLedgerState.Running
            or SoftwareLaunchLedgerState.Unknown;

    public static void ValidateIntent(SoftwareLaunchLedgerIntent? intent)
    {
        if (intent is null || intent.LaunchId == Guid.Empty
            || intent.PackageId == Guid.Empty
            || intent.MediaAssetId == Guid.Empty
            || intent.ImportOperationId == Guid.Empty
            || intent.PublicationId == Guid.Empty
            || intent.PackageId != intent.MediaAssetId
            || intent.LaunchOrdinal < 0
            || intent.MetadataVersion < 0
            || intent.LifecycleVersion <= 0
            || intent.PayloadVersion <= 0
            || intent.ExecutableLength < 0
            || !IsSha256(intent.ConfigFingerprint)
            || !IsSha256(intent.ImportFingerprint)
            || !IsSha256(intent.PayloadSha256)
            || !IsSha256(intent.ExecutableSha256)
            || !IsSafeRelativePath(intent.RelativePayloadPath)
            || !IsSafeRelativePath(intent.RelativeExecutablePath)
            || !intent.RelativeExecutablePath.StartsWith(
                intent.RelativePayloadPath + "/", StringComparison.Ordinal))
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidRequest);

        string[] payload = intent.RelativePayloadPath.Split('/');
        const string prefix = ".tracefold-software-publication-";
        if (payload.Length != 2
            || payload[0].Length != prefix.Length + 32
            || !payload[0].StartsWith(prefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(payload[0][prefix.Length..], "N",
                out Guid publicationId)
            || publicationId != intent.PublicationId
            || payload[1] != "payload")
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidRequest);
    }

    public static void ValidateRecord(SoftwareLaunchLedgerRecord? record)
    {
        if (record is null || record.Revision < 0
            || !Enum.IsDefined(record.State)
            || record.UpdatedAtUtc == default)
            throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
        ValidateIntent(record.Intent);
        ValidateProcessMetadata(record.ProcessMetadata);
        if (record.State == SoftwareLaunchLedgerState.Starting)
        {
            if (record.Revision != 0 || record.ReasonCode is not null
                || record.ProcessMetadata is not null
                || record.TreeExitEvidence is not null
                || record.NoProcessEvidence is not null)
                throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
            return;
        }
        if (record.Revision == 0)
            throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
        switch (record.State)
        {
            case SoftwareLaunchLedgerState.CreatedSuspended:
                if (record.ReasonCode is not null
                    || record.TreeExitEvidence is not null
                    || record.NoProcessEvidence is not null
                    || record.ProcessMetadata is null
                    || record.ProcessMetadata.ProcessId is not > 0
                    || record.ProcessMetadata
                        .ProcessCreationTimeUtcFileTime is not > 0
                    || string.IsNullOrWhiteSpace(
                        record.ProcessMetadata.JobReference))
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchLedgerState.Running:
                if (record.ReasonCode is not null
                    || record.TreeExitEvidence is not null
                    || record.NoProcessEvidence is not null)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchLedgerState.Unknown:
                if (!IsReasonCode(record.ReasonCode)
                    || record.TreeExitEvidence is not null
                    || record.NoProcessEvidence is not null)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchLedgerState.Exited:
                ValidateTreeExitEvidence(record.TreeExitEvidence,
                    record.Intent);
                if (record.ReasonCode is not null
                    || record.NoProcessEvidence is not null)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchLedgerState.NotStarted:
                ValidateNoProcessEvidence(record.NoProcessEvidence,
                    record.Intent);
                if (record.ReasonCode is not null
                    || record.ProcessMetadata is not null
                    || record.TreeExitEvidence is not null)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            default:
                throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
        }
    }

    public static SoftwareLaunchLedgerState TargetState(
        SoftwareLaunchLedgerTransition transition) => transition switch
        {
            SoftwareLaunchCreatedSuspendedTransition =>
                SoftwareLaunchLedgerState.CreatedSuspended,
            SoftwareLaunchRunningTransition => SoftwareLaunchLedgerState.Running,
            SoftwareLaunchUnknownTransition => SoftwareLaunchLedgerState.Unknown,
            SoftwareLaunchExitedTransition => SoftwareLaunchLedgerState.Exited,
            SoftwareLaunchNotStartedTransition =>
                SoftwareLaunchLedgerState.NotStarted,
            _ => throw Error(SoftwareLaunchLedgerErrorCode.InvalidTransition)
        };

    /// <summary>
    /// Applies one new transition. Duplicate TransitionId handling belongs to
    /// the store's durable idempotency record and must not call this method.
    /// </summary>
    public static SoftwareLaunchLedgerRecord ApplyNew(
        SoftwareLaunchLedgerRecord current,
        SoftwareLaunchLedgerTransition transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        ValidateRecord(current);
        if (current.State is SoftwareLaunchLedgerState.Exited
                or SoftwareLaunchLedgerState.NotStarted
            || transition.TransitionId == Guid.Empty
            || transition.LaunchId != current.Intent.LaunchId
            || transition.ExpectedRevision != current.Revision
            || current.Revision == long.MaxValue
            || transition.RecordedAtUtc < current.UpdatedAtUtc)
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidTransition);

        long revision = current.Revision + 1;
        return transition switch
        {
            SoftwareLaunchCreatedSuspendedTransition created
                when current.State == SoftwareLaunchLedgerState.Starting
                => CreatedSuspended(current, created, revision),
            SoftwareLaunchRunningTransition running
                when current.State == SoftwareLaunchLedgerState.CreatedSuspended
                => Running(current, running, revision),
            SoftwareLaunchUnknownTransition unknown
                when current.State is SoftwareLaunchLedgerState.Starting
                    or SoftwareLaunchLedgerState.CreatedSuspended
                    or SoftwareLaunchLedgerState.Running
                => Unknown(current, unknown, revision),
            SoftwareLaunchExitedTransition exited
                when current.State is SoftwareLaunchLedgerState.Starting
                    or SoftwareLaunchLedgerState.CreatedSuspended
                    or SoftwareLaunchLedgerState.Running
                    or SoftwareLaunchLedgerState.Unknown
                => Exited(current, exited, revision),
            SoftwareLaunchNotStartedTransition notStarted
                when current.State == SoftwareLaunchLedgerState.Starting
                => NotStarted(current, notStarted, revision),
            _ => throw Error(SoftwareLaunchLedgerErrorCode.InvalidTransition)
        };
    }

    /// <summary>
    /// Validates the complete durable receipt for one exact transition. This is
    /// used after a transition response is recovered so a store cannot return a
    /// stale record, another launch/intent or incomplete process binding.
    /// Expected process metadata is the durable-row expectation and may be null
    /// for an Exited transition from Starting; live owner identity is a separate
    /// producer constraint and must not be substituted into ledger history.
    /// </summary>
    public static void ValidateTransitionReceipt(
        SoftwareLaunchLedgerRecord? record,
        SoftwareLaunchLedgerTransition transition,
        SoftwareLaunchLedgerIntent expectedIntent,
        SoftwareLaunchProcessMetadata? expectedProcessMetadata = null)
    {
        ArgumentNullException.ThrowIfNull(transition);
        ValidateIntent(expectedIntent);
        ValidateRecord(record);
        if (transition.TransitionId == Guid.Empty
            || transition.ExpectedRevision is < 0 or long.MaxValue
            || transition.RecordedAtUtc == default
            || transition.LaunchId != expectedIntent.LaunchId
            || record!.Intent != expectedIntent
            || record.Revision != checked(transition.ExpectedRevision + 1)
            || record.State != TargetState(transition)
            || record.UpdatedAtUtc != transition.RecordedAtUtc)
            throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);

        switch (transition)
        {
            case SoftwareLaunchCreatedSuspendedTransition created:
                if (record.ProcessMetadata != created.ProcessMetadata
                    || created.ProcessMetadata != expectedProcessMetadata)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchRunningTransition running:
                if (expectedProcessMetadata is not null
                    && running.ProcessMetadata is not null
                    && running.ProcessMetadata != expectedProcessMetadata)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                SoftwareLaunchProcessMetadata? runningMetadata =
                    running.ProcessMetadata ?? expectedProcessMetadata;
                if (runningMetadata is null
                    || record.ProcessMetadata != runningMetadata)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchUnknownTransition unknown:
                if (expectedProcessMetadata is not null
                    && unknown.ProcessMetadata is not null
                    && unknown.ProcessMetadata != expectedProcessMetadata)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                SoftwareLaunchProcessMetadata? unknownMetadata =
                    unknown.ProcessMetadata ?? expectedProcessMetadata;
                if (!StringComparer.Ordinal.Equals(record.ReasonCode,
                        unknown.ReasonCode)
                    || record.ProcessMetadata != unknownMetadata)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchExitedTransition exited:
                if (record.ProcessMetadata != expectedProcessMetadata
                    || record.TreeExitEvidence != exited.TreeExitEvidence)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            case SoftwareLaunchNotStartedTransition notStarted:
                if (record.ProcessMetadata is not null
                    || record.NoProcessEvidence != notStarted.NoProcessEvidence)
                    throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
                break;
            default:
                throw Error(SoftwareLaunchLedgerErrorCode.StoreContract);
        }
    }

    private static SoftwareLaunchLedgerRecord CreatedSuspended(
        SoftwareLaunchLedgerRecord current,
        SoftwareLaunchCreatedSuspendedTransition transition,
        long revision)
    {
        ValidateProcessMetadata(transition.ProcessMetadata);
        if (transition.ProcessMetadata.ProcessId is not > 0
            || transition.ProcessMetadata
                .ProcessCreationTimeUtcFileTime is not > 0
            || string.IsNullOrWhiteSpace(
                transition.ProcessMetadata.JobReference))
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidTransition);
        return current with
        {
            Revision = revision,
            State = SoftwareLaunchLedgerState.CreatedSuspended,
            UpdatedAtUtc = transition.RecordedAtUtc,
            ReasonCode = null,
            ProcessMetadata = transition.ProcessMetadata,
            TreeExitEvidence = null,
            NoProcessEvidence = null
        };
    }

    private static SoftwareLaunchLedgerRecord Running(
        SoftwareLaunchLedgerRecord current,
        SoftwareLaunchRunningTransition transition,
        long revision)
    {
        ValidateProcessMetadata(transition.ProcessMetadata);
        return current with
        {
            Revision = revision,
            State = SoftwareLaunchLedgerState.Running,
            UpdatedAtUtc = transition.RecordedAtUtc,
            ReasonCode = null,
            ProcessMetadata = transition.ProcessMetadata
                ?? current.ProcessMetadata,
            TreeExitEvidence = null,
            NoProcessEvidence = null
        };
    }

    private static SoftwareLaunchLedgerRecord Unknown(
        SoftwareLaunchLedgerRecord current,
        SoftwareLaunchUnknownTransition transition,
        long revision)
    {
        if (!IsReasonCode(transition.ReasonCode))
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidTransition);
        ValidateProcessMetadata(transition.ProcessMetadata);
        return current with
        {
            Revision = revision,
            State = SoftwareLaunchLedgerState.Unknown,
            UpdatedAtUtc = transition.RecordedAtUtc,
            ReasonCode = transition.ReasonCode,
            ProcessMetadata = transition.ProcessMetadata
                ?? current.ProcessMetadata,
            TreeExitEvidence = null,
            NoProcessEvidence = null
        };
    }

    private static SoftwareLaunchLedgerRecord Exited(
        SoftwareLaunchLedgerRecord current,
        SoftwareLaunchExitedTransition transition,
        long revision)
    {
        ValidateTreeExitEvidence(transition.TreeExitEvidence,
            current.Intent);
        return current with
        {
            Revision = revision,
            State = SoftwareLaunchLedgerState.Exited,
            UpdatedAtUtc = transition.RecordedAtUtc,
            ReasonCode = null,
            ProcessMetadata = current.ProcessMetadata,
            TreeExitEvidence = transition.TreeExitEvidence,
            NoProcessEvidence = null
        };
    }

    private static SoftwareLaunchLedgerRecord NotStarted(
        SoftwareLaunchLedgerRecord current,
        SoftwareLaunchNotStartedTransition transition,
        long revision)
    {
        ValidateNoProcessEvidence(transition.NoProcessEvidence,
            current.Intent);
        return current with
        {
            Revision = revision,
            State = SoftwareLaunchLedgerState.NotStarted,
            UpdatedAtUtc = transition.RecordedAtUtc,
            ReasonCode = null,
            ProcessMetadata = null,
            TreeExitEvidence = null,
            NoProcessEvidence = transition.NoProcessEvidence
        };
    }

    private static void ValidateProcessMetadata(
        SoftwareLaunchProcessMetadata? metadata)
    {
        if (metadata is null)
            return;
        if (metadata.ProcessId is <= 0
            || metadata.ProcessCreationTimeUtcFileTime is <= 0
            || metadata.JobReference is { Length: > 256 }
            || metadata.JobReference?.Any(char.IsControl) == true)
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidRequest);
    }

    private static void ValidateTreeExitEvidence(
        SoftwareLaunchControlledTreeExitEvidence? evidence,
        SoftwareLaunchLedgerIntent intent)
    {
        if (evidence is null || evidence.EvidenceId == Guid.Empty
            || evidence.LaunchId != intent.LaunchId
            || !StringComparer.Ordinal.Equals(evidence.ConfigFingerprint,
                intent.ConfigFingerprint))
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidTransition);
    }

    private static void ValidateNoProcessEvidence(
        SoftwareLaunchNoProcessCreatedEvidence? evidence,
        SoftwareLaunchLedgerIntent intent)
    {
        if (evidence is null || evidence.EvidenceId == Guid.Empty
            || evidence.LaunchId != intent.LaunchId
            || !StringComparer.Ordinal.Equals(evidence.ConfigFingerprint,
                intent.ConfigFingerprint)
            || !Enum.IsDefined(evidence.Reason))
            throw Error(SoftwareLaunchLedgerErrorCode.InvalidTransition);
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 32767
            || path[0] == '/' || path[^1] == '/' || path.Contains('\\'))
            return false;
        string[] parts = path.Split('/');
        return parts.Length <= 128 && parts.All(part =>
            part is not ("." or "..")
            && part.Length is > 0 and <= 255
            && !part.EndsWith('.')
            && !part.EndsWith(' ')
            && !part.Any(character => char.IsControl(character)
                || "<>:\"|?*".Contains(character)));
    }

    private static bool IsReasonCode(string? value) =>
        value is not null && ReasonCodePattern().IsMatch(value);

    [GeneratedRegex("^[a-z][a-z0-9_.-]{0,95}$",
        RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCodePattern();

    private static SoftwareLaunchLedgerException Error(
        SoftwareLaunchLedgerErrorCode code, Exception? inner = null) =>
        new(code, inner);
}
