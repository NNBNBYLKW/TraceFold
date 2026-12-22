using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public static class DesktopLifecyclePhases
{
    public const string ManagedRouting = "managed-routing";
    public const string RecoveryDiscovery = "recovery-discovery";
    public const string InstanceRouting = "instance-routing";
    public const string ManagedAdmission = "managed-admission";
    public const string LegacyAdmission = "legacy-admission";
    public const string OwnedValidation = "owned-validation";
    public const string Preferences = "preferences";
    public const string AppStart = "app-start";
    public const string AppLaunch = "app-launch";
    public const string Shutdown = "shutdown";
    public const string LegacyDrain = "legacy-drain";
    public const string LegacyRelease = "legacy-release";
    public const string ManagedRelease = "managed-release";
    public const string InstanceKeyRelease = "instance-key-release";
    public const string SpacesUnknown = "spaces.unknown";

    public static string FromSpacesFailure(
        SpacesFailurePhase phase,
        string fallbackPhase) =>
        phase switch
        {
            SpacesFailurePhase.StartupAnchor => "spaces.startup-anchor",
            SpacesFailurePhase.StartupAdmission => "spaces.startup-admission",
            SpacesFailurePhase.StartupRoles => "spaces.startup-roles",
            SpacesFailurePhase.OperationReservation => "spaces.operation-reservation",
            SpacesFailurePhase.OperationPromotion => "spaces.operation-promotion",
            SpacesFailurePhase.SessionRelease => "spaces.session-release",
            SpacesFailurePhase.InitializationComplete => "spaces.initialization-complete",
            _ => fallbackPhase
        };
}

public sealed record DesktopLifecycleFailure(
    string Phase,
    string Code,
    string? ExceptionType,
    int? HResult,
    bool Cleanup,
    // False means the container proved neither primary nor cleanup ownership.
    bool AttributionKnown);

public sealed record DesktopLifecycleSnapshot(
    int ExitCode,
    bool IsTerminal,
    bool RequiresUserNotice,
    IReadOnlyList<DesktopLifecycleFailure> Failures)
{
    public DesktopLifecycleFailure? Primary =>
        Failures.FirstOrDefault(failure =>
            failure.AttributionKnown && !failure.Cleanup);

    public DesktopLifecycleFailure? CleanupFailure =>
        Failures.FirstOrDefault(failure =>
            failure.AttributionKnown && failure.Cleanup);
}

/// <summary>
/// Process-boundary facts independent of a target data root, Host logger or
/// event source. The object holds no paths, exception messages, user data or
/// cleanup capability.
/// </summary>
public sealed class DesktopLifecycleOutcome
{
    private const int MaximumFailures = 32;
    private const int MaximumSpacesFactsDepth = 16;
    private const int MaximumSpacesFactNodes = 32;
    private readonly object _sync = new();
    private readonly List<DesktopLifecycleFailure> _failures = [];
    private bool _truncated;
    private bool _terminal;

    public void RecordFailure(
        string phase,
        Exception exception,
        string fallbackCode,
        bool cleanup = false)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (SpacesFailureFacts.TryRead(
                exception,
                out SpacesFailureFacts? facts))
        {
            RecordSpacesFailure(
                phase,
                exception,
                facts,
                fallbackCode,
                cleanup);
            return;
        }

        bool attributionKnown = exception is not AggregateException || cleanup;
        RecordFailure(
            phase,
            attributionKnown
                ? DesktopLifecycleExceptionCodes.ForTyped(
                    exception,
                    fallbackCode)
                : fallbackCode,
            exception.GetType().FullName,
            exception.HResult,
            cleanup,
            attributionKnown);
    }

    public void RecordFailure(
        string phase,
        string code,
        string? exceptionType = null,
        int? hResult = null,
        bool cleanup = false,
        bool attributionKnown = true)
    {
        if (string.IsNullOrWhiteSpace(phase)
            || string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Lifecycle failure facts are required.");
        }

        lock (_sync)
        {
            if (_truncated)
            {
                return;
            }

            if (_failures.Count >= MaximumFailures - 1)
            {
                _truncated = true;
                _failures.Add(new DesktopLifecycleFailure(
                    "diagnostics",
                    "desktop.diagnostics.truncated",
                    ExceptionType: null,
                    HResult: null,
                    Cleanup: false,
                    AttributionKnown: false));
                return;
            }

            _failures.Add(new DesktopLifecycleFailure(
                phase,
                code,
                exceptionType,
                hResult,
                cleanup,
                attributionKnown));
        }
    }

    private void RecordSpacesFailure(
        string phase,
        Exception exception,
        SpacesFailureFacts facts,
        string fallbackCode,
        bool processCleanup)
    {
        var visited = new HashSet<SpacesFailureFacts>(
            SpacesFailureFactsReferenceComparer.Instance);
        var visitedExceptions = new HashSet<Exception>(
            ExceptionReferenceComparer.Instance);
        var recordedEdges =
            new HashSet<(SpacesFailureFacts Facts, Exception Owner, bool? Cleanup)>(
                SpacesFailureEdgeReferenceComparer.Instance);
        var truncatedOwners = new HashSet<Exception>(
            ExceptionReferenceComparer.Instance);
        RecordSpacesFailureNode(
            facts,
            exception,
            phase,
            fallbackCode,
            processCleanup ? true : null,
            depth: 0,
            visited: visited,
            visitedExceptions: visitedExceptions,
            recordedEdges: recordedEdges,
            truncatedOwners: truncatedOwners);
    }

    private void RecordSpacesFailureNode(
        SpacesFailureFacts facts,
        Exception owner,
        string fallbackPhase,
        string fallbackCode,
        bool? forcedCleanup,
        int depth,
        HashSet<SpacesFailureFacts> visited,
        HashSet<Exception> visitedExceptions,
        HashSet<(SpacesFailureFacts Facts, Exception Owner, bool? Cleanup)>
            recordedEdges,
        HashSet<Exception> truncatedOwners)
    {
        if (depth >= MaximumSpacesFactsDepth
            || visited.Count + recordedEdges.Count >= MaximumSpacesFactNodes)
        {
            if (truncatedOwners.Add(owner))
            {
                RecordFailure(
                    "diagnostics",
                    "desktop.diagnostics.truncated",
                    owner.GetType().FullName,
                    owner.HResult,
                    cleanup: false,
                    attributionKnown: false);
            }
            return;
        }

        if (!visited.Add(facts)
            || !visitedExceptions.Add(owner))
        {
            if (recordedEdges.Add((facts, owner, forcedCleanup)))
            {
                RecordSpacesReferenceEdge(
                    facts,
                    owner,
                    fallbackPhase,
                    fallbackCode,
                    forcedCleanup);
            }
            return;
        }

        string boundaryPhase =
            facts.BoundaryPhase == SpacesFailurePhase.Unknown
                ? fallbackPhase
                : DesktopLifecyclePhases.FromSpacesFailure(
                    facts.BoundaryPhase,
                    fallbackPhase);
        string boundaryCode = facts.BoundaryStableCode
            ?? DesktopLifecycleExceptionCodes.ForTyped(
                owner,
                fallbackCode);
        RecordFailure(
            boundaryPhase,
            boundaryCode,
            owner.GetType().FullName,
            owner.HResult,
            cleanup: forcedCleanup == true,
            attributionKnown: forcedCleanup == true);

        if (facts.PrimaryFailure is Exception primary)
        {
            bool? primaryCleanup = forcedCleanup
                ?? (facts.PrimaryAttributionKnown ? false : null);
            string primaryPhase =
                facts.PrimaryPhase == SpacesFailurePhase.Unknown
                    ? DesktopLifecyclePhases.SpacesUnknown
                    : DesktopLifecyclePhases.FromSpacesFailure(
                        facts.PrimaryPhase,
                        boundaryPhase);
            if (!ReferenceEquals(primary, owner)
                && SpacesFailureFacts.TryRead(
                    primary,
                    out SpacesFailureFacts? nestedFacts))
            {
                RecordSpacesFailureNode(
                    nestedFacts,
                    primary,
                    primaryPhase,
                    "desktop.lifecycle_primary_failed",
                    primaryCleanup,
                    checked(depth + 1),
                    visited,
                    visitedExceptions,
                    recordedEdges,
                    truncatedOwners);
            }
            else if (facts.PrimaryAttributionKnown)
            {
                RecordFailure(
                    primaryPhase,
                    facts.PrimaryStableCode
                        ?? DesktopLifecycleExceptionCodes.ForTyped(
                            primary,
                            "desktop.lifecycle_primary_failed"),
                    primary.GetType().FullName,
                    primary.HResult,
                    cleanup: primaryCleanup == true,
                    attributionKnown: true);
            }
        }

        foreach (Exception cleanup in facts.CleanupFailures)
        {
            if (visitedExceptions.Count + recordedEdges.Count
                >= MaximumSpacesFactNodes)
            {
                if (truncatedOwners.Add(owner))
                {
                    RecordFailure(
                        "diagnostics",
                        "desktop.diagnostics.truncated",
                        owner.GetType().FullName,
                        owner.HResult,
                        cleanup: false,
                        attributionKnown: false);
                }
                break;
            }

            if (!ReferenceEquals(cleanup, owner)
                && SpacesFailureFacts.TryRead(
                    cleanup,
                    out SpacesFailureFacts? nestedFacts))
            {
                RecordSpacesFailureNode(
                    nestedFacts,
                    cleanup,
                    boundaryPhase,
                    "desktop.lifecycle_cleanup_failed",
                    forcedCleanup: true,
                    depth: checked(depth + 1),
                    visited: visited,
                    visitedExceptions: visitedExceptions,
                    recordedEdges: recordedEdges,
                    truncatedOwners: truncatedOwners);
            }
            else
            {
                if (!visitedExceptions.Add(cleanup))
                {
                    continue;
                }

                RecordFailure(
                    boundaryPhase,
                    DesktopLifecycleExceptionCodes.ForTyped(
                        cleanup,
                        "desktop.lifecycle_cleanup_failed"),
                    cleanup.GetType().FullName,
                    cleanup.HResult,
                    cleanup: true,
                    attributionKnown: true);
            }
        }
    }

    private void RecordSpacesReferenceEdge(
        SpacesFailureFacts facts,
        Exception owner,
        string fallbackPhase,
        string fallbackCode,
        bool? forcedCleanup)
    {
        bool knownCleanup = forcedCleanup == true;
        string phase = facts.BoundaryPhase == SpacesFailurePhase.Unknown
            ? fallbackPhase
            : DesktopLifecyclePhases.FromSpacesFailure(
                facts.BoundaryPhase,
                fallbackPhase);
        string code = knownCleanup
            ? facts.BoundaryStableCode
                ?? DesktopLifecycleExceptionCodes.ForTyped(
                    owner,
                    "desktop.lifecycle_cleanup_failed")
            : "desktop.diagnostics.repeated_facts";
        RecordFailure(
            phase,
            code,
            owner.GetType().FullName,
            owner.HResult,
            cleanup: knownCleanup,
            attributionKnown: knownCleanup);
    }

    private sealed class SpacesFailureFactsReferenceComparer
        : IEqualityComparer<SpacesFailureFacts>
    {
        public static readonly SpacesFailureFactsReferenceComparer Instance = new();

        public bool Equals(
            SpacesFailureFacts? left,
            SpacesFailureFacts? right) =>
            ReferenceEquals(left, right);

        public int GetHashCode(SpacesFailureFacts value) =>
            RuntimeHelpers.GetHashCode(value);
    }

    private sealed class ExceptionReferenceComparer
        : IEqualityComparer<Exception>
    {
        public static readonly ExceptionReferenceComparer Instance = new();

        public bool Equals(Exception? left, Exception? right) =>
            ReferenceEquals(left, right);

        public int GetHashCode(Exception value) =>
            RuntimeHelpers.GetHashCode(value);
    }

    private sealed class SpacesFailureEdgeReferenceComparer
        : IEqualityComparer<(
            SpacesFailureFacts Facts,
            Exception Owner,
            bool? Cleanup)>
    {
        public static readonly SpacesFailureEdgeReferenceComparer Instance =
            new();

        public bool Equals(
            (SpacesFailureFacts Facts, Exception Owner, bool? Cleanup) left,
            (SpacesFailureFacts Facts, Exception Owner, bool? Cleanup) right) =>
            ReferenceEquals(left.Facts, right.Facts)
            && ReferenceEquals(left.Owner, right.Owner)
            && left.Cleanup == right.Cleanup;

        public int GetHashCode(
            (SpacesFailureFacts Facts, Exception Owner, bool? Cleanup) value) =>
            HashCode.Combine(
                RuntimeHelpers.GetHashCode(value.Facts),
                RuntimeHelpers.GetHashCode(value.Owner),
                value.Cleanup);
    }

    public void MarkTerminal()
    {
        lock (_sync)
        {
            _terminal = true;
        }
    }

    public DesktopLifecycleSnapshot Capture()
    {
        lock (_sync)
        {
            DesktopLifecycleFailure[] failures = [.. _failures];
            return new DesktopLifecycleSnapshot(
                failures.Length == 0 && _terminal ? 0 : 1,
                _terminal,
                failures.Length != 0,
                Array.AsReadOnly(failures));
        }
    }
}

public static class DesktopLifecycleExceptionCodes
{
    public static string For(Exception exception, string fallbackCode)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (SpacesFailureFacts.TryRead(
                exception,
                out SpacesFailureFacts? facts)
            && facts.PrimaryAttributionKnown
            && facts.PrimaryStableCode is string primaryCode)
        {
            return primaryCode;
        }

        return ForTyped(exception, fallbackCode);
    }

    public static string ForTyped(Exception exception, string fallbackCode) =>
        exception switch
        {
            DesktopLaunchContractException launch => launch.Code,
            ManagedDirectorySettingsException settings => settings.Code,
            ManagedSpaceLaunchPreparationException launch => launch.ErrorCode,
            LegacyStartupException startup => startup.Code,
            SpaceClaimException claim => claim.Code,
            LegacyWriterCreationException legacy =>
                "writer.legacy_creation_failed:" + legacy.Stage,
            ManagedWorkRootCreationException work =>
                "space.work_root_failed:" + work.Stage,
            _ when !string.IsNullOrWhiteSpace(fallbackCode) => fallbackCode,
            _ => "desktop.lifecycle_failed"
        };
}

public static class DesktopLifecycleDiagnostics
{
    private const int MessageBoxOk = 0x00000000;
    private const int MessageBoxIconError = 0x00000010;

    public static string Format(DesktopLifecycleSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        DesktopLifecycleFailure? primary = snapshot.Primary;
        DesktopLifecycleFailure? cleanup = snapshot.CleanupFailure;
        string details = string.Join(
            Environment.NewLine,
            snapshot.Failures.Select(failure =>
                string.Format(
                    "  {0} {1}: {2}{3}{4}",
                    !failure.AttributionKnown
                        ? "unknown"
                        : failure.Cleanup ? "cleanup" : "primary",
                    failure.Phase,
                    failure.Code,
                    string.IsNullOrWhiteSpace(failure.ExceptionType)
                        ? string.Empty
                        : " [" + failure.ExceptionType + "]",
                    failure.HResult is int hResult
                        ? " hr=0x" + hResult.ToString("X8")
                        : string.Empty)));
        return string.Format(
            "TraceFold lifecycle failure: exit={0}; terminal={1}; primary={2}:{3}; cleanup={4}:{5}{6}{7}",
            snapshot.ExitCode,
            snapshot.IsTerminal,
            primary?.Phase ?? "none",
            primary?.Code ?? "none",
            cleanup?.Phase ?? "none",
            cleanup?.Code ?? "none",
            Environment.NewLine,
            details);
    }

    public static void Present(
        DesktopLifecycleSnapshot snapshot,
        Action<string>? standardError = null,
        Action<string>? userNotice = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.ExitCode == 0 && snapshot.IsTerminal)
        {
            return;
        }

        string message = Format(snapshot);
        if (standardError is not null)
        {
            Try(() => standardError(message));
        }
        else
        {
            Try(() => Console.Error.WriteLine(message));
        }

        Try(() => OutputDebugString(message));
        if (!snapshot.RequiresUserNotice)
        {
            return;
        }

        if (userNotice is not null)
        {
            Try(() => userNotice(message));
            return;
        }

        if (Environment.UserInteractive)
        {
            Try(() => _ = MessageBox(
                    nint.Zero,
                    message,
                    "TraceFold",
                    MessageBoxOk | MessageBoxIconError));
        }
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(
        nint window,
        string text,
        string caption,
        uint type);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern void OutputDebugString(string text);
}
