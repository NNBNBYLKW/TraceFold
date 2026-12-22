using System.Collections.ObjectModel;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public enum SpaceMetadataCurrentState
{
    Unknown,
    OldCurrent,
    NewCurrent,
    Missing
}

public sealed record SpaceMetadataObservation(
    string Role, string Path, string State, long? ByteLength, string? Sha256,
    bool MatchesOld, bool MatchesNew, string? ErrorType);

/// <summary>Observed file facts, never inferred solely from ReplaceFile's exception.</summary>
public sealed class SpaceMetadataPublicationException : IOException
{
    internal SpaceMetadataPublicationException(SpaceMetadataCurrentState beforeRecovery,
        SpaceMetadataCurrentState currentState, bool recoveryAttempted,
        IEnumerable<SpaceMetadataObservation> observations, Exception cause, Exception? recoveryFailure)
        : base("space.metadata_publication_failed:" + currentState, cause)
    {
        BeforeRecovery = beforeRecovery;
        CurrentState = currentState;
        RecoveryAttempted = recoveryAttempted;
        Observations = Array.AsReadOnly(observations.ToArray());
        RecoveryFailure = recoveryFailure;
    }

    public SpaceMetadataCurrentState BeforeRecovery { get; }
    public SpaceMetadataCurrentState CurrentState { get; }
    public bool RecoveryAttempted { get; }
    public ReadOnlyCollection<SpaceMetadataObservation> Observations { get; }
    public Exception? RecoveryFailure { get; }
}

/// <summary>
/// Small metadata publication primitive. Production caller MUST hold its resolved
/// directory guard and short registry lock and supply already validated old
/// bytes. Not an ownership/permission grant or a general data-file replacement.
/// Injectable replacement is only for labelled owned fault-fixture definitions;
/// production calls use the default OS operation. No constructor/static I/O.
/// </summary>
public static class SpaceMetadataPublication
{
    public static void Publish(string target, byte[] expectedCurrent, byte[] replacement,
        ICollection<string>? knownOwnedPaths = null,
        Action<string, string, string>? replaceForFixture = null)
    {
        ArgumentNullException.ThrowIfNull(expectedCurrent);
        ArgumentNullException.ThrowIfNull(replacement);
        if (!Path.IsPathFullyQualified(target) || expectedCurrent.Length == 0 || replacement.Length == 0
            || expectedCurrent.Length > SpaceRegistryCodec.MaximumByteLength
            || replacement.Length > SpaceRegistryCodec.MaximumByteLength)
        {
            throw new ArgumentException("space.metadata_publication_input");
        }

        byte[] oldBytes = expectedCurrent.ToArray();
        byte[] newBytes = replacement.ToArray();
        string prefix = target + "." + Guid.NewGuid().ToString("N");
        string snapshot = prefix + ".old-snapshot";
        string pending = prefix + ".pending";
        string backup = prefix + ".replace-backup";
        string recovery = prefix + ".recovery";
        bool snapshotCreated = false;
        Exception? failure = null;
        try
        {
            Probe original = Observe("canonical", target, oldBytes, newBytes);
            if (!original.Fact.MatchesOld)
            {
                throw new InvalidDataException("space.metadata_expected_old_changed");
            }

            using (var stream = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                snapshotCreated = true;
                knownOwnedPaths?.Add(snapshot);
                stream.Write(oldBytes);
                stream.Flush(flushToDisk: true);
            }
            WriteNew(pending, newBytes, knownOwnedPaths);
            if (Observe("backup", backup, oldBytes, newBytes).Fact.State != "missing"
                || !Observe("old-snapshot", snapshot, oldBytes, newBytes).Fact.MatchesOld)
            {
                throw new InvalidDataException("space.metadata_snapshot_or_backup_unknown");
            }

            if (replaceForFixture is null)
            {
                File.Replace(pending, target, backup);
            }
            else
            {
                replaceForFixture(pending, target, backup);
            }

            if (Classify(Observe("canonical", target, oldBytes, newBytes)) == SpaceMetadataCurrentState.NewCurrent)
            {
                return;
            }
            failure = new IOException("space.metadata_new_not_observed_after_replace");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or SpaceClaimException)
        {
            failure = exception;
        }

        // ReplaceFile 1176/1177 and other failures do NOT imply old target exists.
        // Observe all exact paths; retain every version. Never replace an unknown
        // canonical value with old bytes merely because the OS call threw.
        Probe canonical = Observe("canonical-before-recovery", target, oldBytes, newBytes);
        Probe saved = Observe("old-snapshot", snapshot, oldBytes, newBytes);
        var observations = new List<SpaceMetadataObservation>
        {
            canonical.Fact, Observe("pending", pending, oldBytes, newBytes).Fact,
            saved.Fact, Observe("backup", backup, oldBytes, newBytes).Fact
        };
        SpaceMetadataCurrentState before = Classify(canonical);
        bool recoveryAttempted = false;
        Exception? recoveryFailure = null;
        if (before == SpaceMetadataCurrentState.Missing && snapshotCreated && saved.Fact.MatchesOld)
        {
            recoveryAttempted = true;
            try
            {
                WriteNew(recovery, saved.Bytes!, knownOwnedPaths);
                File.Move(recovery, target, overwrite: false); // Never overwrite any appearing/unknown target.
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                recoveryFailure = exception;
            }
        }

        Probe final = Observe("canonical-final", target, oldBytes, newBytes);
        observations.Add(final.Fact);
        observations.Add(Observe("recovery-pending", recovery, oldBytes, newBytes).Fact);
        throw new SpaceMetadataPublicationException(before, Classify(final), recoveryAttempted,
            observations, failure ?? new IOException("space.metadata_publication_unknown"), recoveryFailure);
    }

    private static void WriteNew(string path, byte[] bytes, ICollection<string>? owned)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        owned?.Add(path);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static Probe Observe(string role, string path, byte[] oldBytes, byte[] newBytes)
    {
        try
        {
            byte[] bytes = SpaceRegistryFile.ReadFile(path, SpaceRegistryCodec.MaximumByteLength);
            return new Probe(new SpaceMetadataObservation(role, path, "readable", bytes.Length,
                SpaceDescriptorCodec.ComputeRawSha256(bytes), bytes.AsSpan().SequenceEqual(oldBytes),
                bytes.AsSpan().SequenceEqual(newBytes), null), bytes);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 2 or 3)
        {
            return new Probe(new SpaceMetadataObservation(role, path, "missing", null, null, false, false,
                exception.GetType().Name), null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or SpaceClaimException)
        {
            return new Probe(new SpaceMetadataObservation(role, path, "unknown", null, null, false, false,
                exception.GetType().Name), null);
        }
    }

    private static SpaceMetadataCurrentState Classify(Probe probe) => probe.Fact.MatchesNew
        ? SpaceMetadataCurrentState.NewCurrent : probe.Fact.MatchesOld
        ? SpaceMetadataCurrentState.OldCurrent : probe.Fact.State == "missing"
        ? SpaceMetadataCurrentState.Missing : SpaceMetadataCurrentState.Unknown;

    private sealed record Probe(SpaceMetadataObservation Fact, byte[]? Bytes);
}
