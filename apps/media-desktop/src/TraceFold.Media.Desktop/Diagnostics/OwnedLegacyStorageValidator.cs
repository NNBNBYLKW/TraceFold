using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Workers;

namespace TraceFold.Media.Desktop.Diagnostics;

public sealed record OwnedLegacyStorageValidationRequest(
    string RunId,
    string Phase);

public sealed record OwnedLegacyStorageValidationOutcome(
    bool Ready,
    string ResultPath,
    string? ErrorCode,
    string? ExceptionType,
    int? HResult);

public sealed record OwnedLegacyHostLifecycleRequest(
    string RunId,
    string Phase);

public sealed record OwnedLegacyHostWorkerFact(
    string TypeName,
    string TaskStatus,
    bool Faulted);

public sealed record OwnedLegacyHostLifecycleFacts(
    bool StartAttempted,
    bool StartReturned,
    bool HostStarted,
    bool WorkerStarted,
    bool FourExpectedWorkers,
    bool ReadyGateObserved,
    IReadOnlyList<OwnedLegacyHostWorkerFact> WorkersAtStart,
    IReadOnlyList<OwnedLegacyHostWorkerFact> WorkersAtReady,
    bool HostStopperAttempted,
    bool HostStopperCompleted,
    IReadOnlyList<OwnedLegacyHostWorkerFact> WorkersAfterStop,
    bool HostDisposed,
    bool LegacyDrainCompleted,
    bool DrainSkippedForUnknown,
    bool ProvesWindowClose);

public sealed record OwnedLegacyHostReleaseFacts(
    bool PageReleased,
    bool ReadSessionReleased,
    bool ReaderFactoryReleased,
    bool ShutdownAdmissionAttempted,
    string ShutdownAdmissionState,
    string ShutdownLedgerState,
    string? ShutdownAdmissionErrorCode,
    int ShutdownBlockerCount,
    bool HostReleaseAllowed,
    bool ProvesWindowClose);

public sealed record OwnedLegacyHostLifecycleResult(
    string Schema,
    int SchemaVersion,
    string CapturedUtc,
    string RunId,
    string Phase,
    bool Ready,
    string ScopeId,
    string SandboxRoot,
    string LegacyDataRoot,
    string DatabasePath,
    bool DatabaseExists,
    long DatabaseBytes,
    bool DatabaseWalExists,
    bool DatabaseShmExists,
    string? FirstStartupState,
    string? SecondStartupState,
    OwnedLegacyComicRootFact InboxRoot,
    OwnedLegacyComicRootFact LibraryRoot,
    string DatabaseLibraryDirectory,
    string ReaderLibraryRoot,
    bool LibraryPhysicalIdentityMatched,
    OwnedLegacyComicScanFacts Scan,
    OwnedLegacyComicReadFacts Read,
    OwnedLegacyHostLifecycleFacts HostLifecycle,
    OwnedLegacyHostReleaseFacts Release,
    string? PrimaryErrorCode,
    string? PrimaryExceptionType,
    int? PrimaryHResult,
    bool CleanupCompleted,
    IReadOnlyList<OwnedLegacyStorageValidationCleanupFailure>
        CleanupFailures,
    string LogPath,
    long LogBytes,
    string LogSha256,
    string ResultPath);

public sealed record OwnedLegacyStorageValidationCleanupFailure(
    string Stage,
    string Code,
    string ExceptionType,
    int HResult);

public sealed record OwnedLegacyStorageValidationResult(
    string Schema,
    int SchemaVersion,
    string CapturedUtc,
    string RunId,
    string Phase,
    bool Ready,
    string ScopeId,
    string SandboxRoot,
    string LegacyDataRoot,
    string DatabasePath,
    string? FirstStartupState,
    string? SecondStartupState,
    int? InboxItemsAfterFirstStartup,
    int? InboxItemsAfterReady,
    bool DatabaseExists,
    long DatabaseBytes,
    bool DatabaseWalExists,
    bool DatabaseShmExists,
    string? PrimaryErrorCode,
    string? PrimaryExceptionType,
    int? PrimaryHResult,
    bool CleanupCompleted,
    IReadOnlyList<OwnedLegacyStorageValidationCleanupFailure>
        CleanupFailures,
    string LogPath,
    long LogBytes,
    string LogSha256,
    string ResultPath);

public sealed class OwnedLegacyStorageValidationException : InvalidOperationException
{
    public OwnedLegacyStorageValidationException(
        string code,
        Exception? innerException = null)
        : base(code, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

internal sealed class OwnedLegacyHostLifecycleCapture
{
    public OwnedLegacyComicReadCapture Comic { get; } = new();
    public bool StartAttempted { get; set; }
    public bool StartReturned { get; set; }
    public bool HostStarted { get; set; }
    public bool WorkerStarted { get; set; }
    public bool FourExpectedWorkers { get; set; }
    public bool ReadyGateObserved { get; set; }
    public IReadOnlyList<OwnedLegacyHostWorkerFact> WorkersAtStart
    { get; set; } = [];
    public IReadOnlyList<OwnedLegacyHostWorkerFact> WorkersAtReady
    { get; set; } = [];
    public bool HostStopperAttempted { get; set; }
    public bool HostStopperCompleted { get; set; }
    public IReadOnlyList<OwnedLegacyHostWorkerFact> WorkersAfterStop
    { get; set; } = [];
    public bool HostDisposed { get; set; }
    public bool LegacyDrainCompleted { get; set; }
    public bool DrainSkippedForUnknown { get; set; }
    public OwnedLegacyStorageValidationOutcome? Outcome { get; set; }
}

public static class OwnedLegacyStorageValidator
{
    private const string ResultSchema =
        "tracefold-owned-legacy-storage-validation-result";
    private const int SchemaVersion = 1;
    private const string ResultFileName =
        "storage-validation-result.json";
    private const string LogFileName =
        "storage-validation.log";
    private const string HostLifecycleResultSchema =
        "tracefold-owned-legacy-host-lifecycle-result";
    private const int HostLifecycleSchemaVersion = 1;
    private const string HostLifecycleResultFileName =
        "host-lifecycle-result.json";
    private const string HostLifecycleLogFileName =
        "host-lifecycle.log";
    private static readonly Type[] HostLifecycleWorkerTypes =
    [
        typeof(CandidateStabilityWorker),
        typeof(AutomaticInboxScanWorker),
        typeof(ProcessingQueueWorker),
        typeof(IngestCleanupWorker)
    ];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static ValueTask<OwnedLegacyStorageValidationOutcome>
        ValidateAsync(
            OwnedLegacyStorageValidationRequest request,
            string token,
            CancellationToken cancellationToken) =>
        ValidateCoreAsync(
            request,
            token,
            cancellationToken,
            comicRead: null);

    internal static async ValueTask<OwnedLegacyComicReadOutcome>
        ValidateComicReadAsync(
            OwnedLegacyComicReadRequest request,
            string token,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capture = new OwnedLegacyComicReadCapture();
        _ = await ValidateCoreAsync(
            new OwnedLegacyStorageValidationRequest(
                request.RunId,
                request.Phase),
            token,
            cancellationToken,
            capture);
        return capture.Outcome
            ?? new OwnedLegacyComicReadOutcome(
                false,
                string.Empty,
                "owned.comic_result_unavailable",
                null,
                null);
    }

    internal static async ValueTask<OwnedLegacyStorageValidationOutcome>
        ValidateHostLifecycleAsync(
            OwnedLegacyHostLifecycleRequest request,
            string token,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capture = new OwnedLegacyHostLifecycleCapture();
        _ = await ValidateCoreAsync(
            new OwnedLegacyStorageValidationRequest(
                request.RunId,
                request.Phase),
            token,
            cancellationToken,
            comicRead: null,
            hostLifecycle: capture);
        return capture.Outcome
            ?? new OwnedLegacyStorageValidationOutcome(
                false,
                string.Empty,
                "owned.host_lifecycle_result_unavailable",
                null,
                null);
    }

    private static async ValueTask<OwnedLegacyStorageValidationOutcome>
        ValidateCoreAsync(
            OwnedLegacyStorageValidationRequest request,
            string token,
            CancellationToken cancellationToken,
            OwnedLegacyComicReadCapture? comicRead,
            OwnedLegacyHostLifecycleCapture? hostLifecycle = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (comicRead is not null && hostLifecycle is not null)
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.host_lifecycle_capture_overlap");
        }
        comicRead ??= hostLifecycle?.Comic;
        ValidateTokenFormat(
            token,
            hostLifecycle is not null
                ? "owned.host_lifecycle_token_invalid"
                : comicRead is null
                ? "owned.storage_token_invalid"
                : "owned.comic_token_invalid");
        if (StringComparer.Ordinal.Equals(request.RunId, "11"))
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_run_id_forbidden");
        }

        if (StringComparer.Ordinal.Equals(request.Phase, "initial"))
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_phase_initial_forbidden");
        }

        OwnedLegacyTestProvisionResult provision =
            await OwnedLegacyTestProvisioner.PrepareAsync(
                new OwnedLegacyTestProvisionRequest(
                    request.RunId,
                    request.Phase),
                token,
                cancellationToken);

        string phaseDirectory = Path.GetDirectoryName(
            provision.ResultPath)
            ?? throw new OwnedLegacyStorageValidationException(
                "owned.storage_phase_directory_missing");
        string expectedPhaseDirectory = Path.Combine(
            provision.SandboxRootLocator,
            "phases",
            request.Phase);
        if (!SamePath(phaseDirectory, expectedPhaseDirectory))
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_phase_directory_mismatch");
        }

        string resultPath = Path.Combine(
            phaseDirectory,
            hostLifecycle is not null
                ? HostLifecycleResultFileName
                : comicRead is null
                ? ResultFileName
                : OwnedLegacyComicReadScenario.ResultFileName);
        string logPath = Path.Combine(
            phaseDirectory,
            hostLifecycle is not null
                ? HostLifecycleLogFileName
                : comicRead is null
                ? LogFileName
                : OwnedLegacyComicReadScenario.LogFileName);

        OwnedValidationLaunchEnvironment? scope = null;
        ILegacyStartupSession? session = null;
        IHost? host = null;
        RootIdentityProbeResult? phaseDirectoryProof = null;
        ValidationLog? log = null;
        var createdRoots = new List<ILegacyCreatedRootUse>();
        var cleanupFailures =
            new List<OwnedLegacyStorageValidationCleanupFailure>();
        Exception? primary = null;
        string? firstStartupState = null;
        string? secondStartupState = null;
        int? inboxItemsAfterFirstStartup = null;
        int? inboxItemsAfterReady = null;
        bool databaseExists = false;
        long databaseBytes = 0;
        bool databaseWalExists = false;
        bool databaseShmExists = false;
        string databasePath = GetDatabasePath(
            provision.LegacyDataRoot);
        string databaseLibraryDirectory = string.Empty;
        string readerLibraryRoot = string.Empty;
        string comicSandboxDos = string.Empty;
        string comicLegacyDos = string.Empty;
        string comicInboxDos = string.Empty;
        string comicLibraryDos = string.Empty;
        string comicWorkDos = string.Empty;
        bool libraryPhysicalIdentityMatched = false;
        bool legacyDrainCompleted = false;
        bool drainSkippedForUnknown = false;
        BackgroundService[] lifecycleWorkers = [];
        OwnedLegacyComicRootFact inboxRoot = new(
            string.Empty,
            string.Empty,
            0,
            string.Empty);
        OwnedLegacyComicRootFact libraryRoot = new(
            string.Empty,
            string.Empty,
            0,
            string.Empty);

        try
        {
            OwnedValidationMarker marker =
                OwnedValidationMarkerCodec.DecodeAndVerify(
                    provision.EncodedMarker,
                    token);
            if (!Guid.TryParseExact(
                    provision.ScopeId,
                    "N",
                    out Guid scopeId)
                || marker.ScopeId != scopeId
                || marker.Mode != OwnedValidationLaunchMode.Legacy
                || marker.ManagedSpaceId is not null)
            {
                throw new OwnedLegacyStorageValidationException(
                    "owned.storage_scope_mismatch");
            }

            scope =
                await OwnedValidationSpaceServicesFactory
                    .CreateExplicitAsync(
                        provision.EncodedMarker,
                        token,
                        cancellationToken);
            if (scope.Mode != OwnedValidationLaunchMode.Legacy
                || scope.ManagedSpaceId is not null
                || scope.ScopeId != scopeId
                || scope.LegacyDataRoot is not string scopeLegacyRoot)
            {
                throw new OwnedLegacyStorageValidationException(
                    "owned.storage_scope_mismatch");
            }

            RequireSameOwnedPaths(
                scope.VerifiedSandboxRoot,
                provision.SandboxRootLocator,
                scopeLegacyRoot,
                provision.LegacyDataRoot);
            RequireSyntheticRootsOutsideProfiles(
                scope.VerifiedSandboxRoot,
                scopeLegacyRoot);

            phaseDirectoryProof =
                scope.IdentityProbe.Probe(phaseDirectory);
            if (phaseDirectoryProof.State
                    != RootIdentityProbeState.VerifiedExistingDirectory
                || phaseDirectoryProof.Handle is null
                || !SamePath(
                    phaseDirectoryProof.Handle.Snapshot.CanonicalPath,
                    phaseDirectory)
                || !IsSameOrDescendant(
                    scope.VerifiedSandboxRoot,
                    phaseDirectory))
            {
                throw new OwnedLegacyStorageValidationException(
                    "owned.storage_phase_identity_unknown");
            }

            log = ValidationLog.CreateNew(logPath, token);
            log.Write("owned-storage-validation:begin");
            log.Write("scope=" + provision.ScopeId);
            log.Write(
                "environment=Production;hostStarted="
                + (hostLifecycle is null
                    ? "false"
                    : "expected"));

            databasePath = GetDatabasePath(scopeLegacyRoot);
            RequireDatabaseComponentsMissing(databasePath);
            log.Write("database-precondition=missing");

            session = await scope.Coordinator
                .BeginLegacyStartupAsync(
                    scopeLegacyRoot,
                    cancellationToken);
            if (!SamePath(
                    session.StartupPaths.RootDirectory,
                    scopeLegacyRoot))
            {
                throw new OwnedLegacyStorageValidationException(
                    "owned.storage_startup_paths_mismatch");
            }

            string inboxDirectory = await CreateSyntheticRootAsync(
                session,
                scopeLegacyRoot,
                request.Phase + "-inbox",
                createdRoots,
                cancellationToken);
            string libraryDirectory = await CreateSyntheticRootAsync(
                session,
                scopeLegacyRoot,
                request.Phase + "-library",
                createdRoots,
                cancellationToken);
            string workDirectory = await CreateSyntheticRootAsync(
                session,
                scopeLegacyRoot,
                request.Phase + "-work",
                createdRoots,
                cancellationToken);
            log.Write("synthetic-roots=created");
            if (comicRead is not null)
            {
                string workspace =
                    OwnedLegacyComicReadScenario.FindWorkspace();
                comicSandboxDos = Path.Combine(
                    workspace,
                    ".cache",
                    "tmp",
                    "tracefold-owned-legacy-" + request.RunId);
                comicLegacyDos = Path.Combine(
                    comicSandboxDos,
                    "legacy");
                comicInboxDos = Path.Combine(
                    comicLegacyDos,
                    request.Phase + "-inbox");
                comicLibraryDos = Path.Combine(
                    comicLegacyDos,
                    request.Phase + "-library");
                comicWorkDos = Path.Combine(
                    comicLegacyDos,
                    request.Phase + "-work");
                _ = OwnedLegacyComicReadScenario
                    .RequireSameDirectory(
                        scope.IdentityProbe,
                        comicSandboxDos,
                        scope.VerifiedSandboxRoot,
                        "owned.comic_sandbox_identity_unknown");
                _ = OwnedLegacyComicReadScenario
                    .RequireSameDirectory(
                        scope.IdentityProbe,
                        comicLegacyDos,
                        scopeLegacyRoot,
                        "owned.comic_legacy_identity_unknown");
                RootIdentity inboxIdentity =
                    OwnedLegacyComicReadScenario
                        .RequireSameDirectory(
                            scope.IdentityProbe,
                            comicInboxDos,
                            inboxDirectory,
                            "owned.comic_inbox_identity_unknown");
                RootIdentity libraryIdentity =
                    OwnedLegacyComicReadScenario
                        .RequireSameDirectory(
                            scope.IdentityProbe,
                            comicLibraryDos,
                            libraryDirectory,
                            "owned.comic_library_identity_unknown");
                _ = OwnedLegacyComicReadScenario
                    .RequireSameDirectory(
                        scope.IdentityProbe,
                        comicWorkDos,
                        workDirectory,
                        "owned.comic_work_identity_unknown");
                inboxRoot = new(
                    comicInboxDos,
                    inboxDirectory,
                    inboxIdentity.VolumeSerialNumber,
                    inboxIdentity.FileId);
                libraryRoot = new(
                    comicLibraryDos,
                    libraryDirectory,
                    libraryIdentity.VolumeSerialNumber,
                    libraryIdentity.FileId);
            }

            host = BuildHost(
                scope,
                session,
                message => { _ = log.Write(message); },
                useProductionBorrowedRoleBinder:
                    hostLifecycle is not null);
            if (hostLifecycle is not null)
            {
                IHostedService[] hostedServices = host.Services
                    .GetServices<IHostedService>()
                    .ToArray();
                lifecycleWorkers = hostedServices
                    .OfType<BackgroundService>()
                    .ToArray();
                hostLifecycle.FourExpectedWorkers =
                    hostedServices.Length
                        == HostLifecycleWorkerTypes.Length
                    && lifecycleWorkers.Length
                        == HostLifecycleWorkerTypes.Length
                    && HostLifecycleWorkerTypes.All(type =>
                        lifecycleWorkers.Count(worker =>
                            worker.GetType() == type) == 1);
                if (!hostLifecycle.FourExpectedWorkers)
                {
                    throw new OwnedLegacyStorageValidationException(
                        "owned.host_lifecycle_worker_set_mismatch");
                }

                hostLifecycle.StartAttempted = true;
                log.Write("host-start=started");
                await host.StartAsync(cancellationToken);
                hostLifecycle.StartReturned = true;
                hostLifecycle.WorkersAtStart =
                    CaptureHostWorkers(lifecycleWorkers);
                hostLifecycle.WorkerStarted =
                    lifecycleWorkers.All(worker =>
                        worker.ExecuteTask is { IsCompleted: false });
                if (!hostLifecycle.WorkerStarted)
                {
                    throw new OwnedLegacyStorageValidationException(
                        "owned.host_lifecycle_worker_not_started");
                }
                hostLifecycle.HostStarted = true;
                log.Write("host-start=completed;workers=4");
            }
            IStartupCoordinator startup =
                host.Services.GetRequiredService<IStartupCoordinator>();
            DirectorySettingsService settings =
                host.Services.GetRequiredService<
                    DirectorySettingsService>();
            IInboxQueryService inbox =
                host.Services.GetRequiredService<IInboxQueryService>();

            await startup.InitializeAsync(cancellationToken);
            firstStartupState = startup.Current.State.ToString();
            log.Write("startup-first=" + firstStartupState);
            switch (startup.Current.State)
            {
                case StartupState.SetupRequired:
                {
                    LibraryFolders? loaded =
                        await settings.LoadAsync(cancellationToken);
                    if (loaded is not null)
                    {
                        throw new OwnedLegacyStorageValidationException(
                            "owned.storage_initial_settings_not_empty");
                    }
                    inboxItemsAfterFirstStartup =
                        await CountEmptyInboxAsync(
                            inbox,
                            cancellationToken);

                    DirectorySettingsResult saved =
                        await settings.SaveAsync(
                            comicRead is null
                                ? new LibraryFolders(
                                    inboxDirectory,
                                    libraryDirectory,
                                    workDirectory)
                                : new LibraryFolders(
                                    comicInboxDos,
                                    comicLibraryDos,
                                    comicWorkDos),
                            cancellationToken);
                    if (!saved.Succeeded)
                    {
                        throw new OwnedLegacyStorageValidationException(
                            "owned.storage_directories_save_failed");
                    }

                    await startup.InitializeAsync(cancellationToken);
                    secondStartupState =
                        startup.Current.State.ToString();
                    log.Write(
                        "startup-second=" + secondStartupState);
                    if (startup.Current.State != StartupState.Ready)
                    {
                        throw new OwnedLegacyStorageValidationException(
                            "owned.storage_second_startup_not_ready");
                    }
                    break;
                }
                case StartupState.Ready:
                    if (comicRead is not null)
                    {
                        throw new OwnedLegacyStorageValidationException(
                            "owned.comic_setup_required");
                    }
                    secondStartupState = "NotRequired";
                    break;
                default:
                    throw new OwnedLegacyStorageValidationException(
                        "owned.storage_startup_failed");
            }
            if (hostLifecycle is not null)
            {
                hostLifecycle.ReadyGateObserved =
                    startup.Current.State == StartupState.Ready
                    && lifecycleWorkers.All(worker =>
                        worker.ExecuteTask is { IsCompleted: false });
                hostLifecycle.WorkersAtReady =
                    CaptureHostWorkers(lifecycleWorkers);
                if (!hostLifecycle.ReadyGateObserved)
                {
                    throw new OwnedLegacyStorageValidationException(
                        "owned.host_lifecycle_ready_gate_unobserved");
                }
                log.Write("runtime-gate=ready;workers=4");
            }

            LibraryFolders? configured =
                await settings.LoadAsync(cancellationToken);
            if (configured is null)
            {
                throw new OwnedLegacyStorageValidationException(
                    "owned.storage_settings_missing");
            }
            if (comicRead is not null)
            {
                if (!SamePath(
                        configured.LibraryDirectory,
                        comicLibraryDos)
                    || SamePath(
                        configured.LibraryDirectory,
                        libraryDirectory))
                {
                    throw new OwnedLegacyStorageValidationException(
                        "owned.comic_dos_library_not_preserved");
                }
                databaseLibraryDirectory =
                    configured.LibraryDirectory;
            }
            inboxItemsAfterReady =
                await CountEmptyInboxAsync(
                    inbox,
                    cancellationToken);
            log.Write("settings-consumer=ready");
            log.Write("inbox-consumer=ready");
            if (comicRead is not null)
            {
                string fixturePath =
                    OwnedLegacyComicReadScenario
                        .ResolveFixturePath(
                            OwnedLegacyComicReadScenario
                                .FindWorkspace());
                await OwnedLegacyComicReadScenario.ExecuteAsync(
                    host,
                    comicRead,
                    fixturePath,
                    inboxDirectory,
                    workDirectory,
                    libraryDirectory,
                    databaseLibraryDirectory,
                    scope.IdentityProbe,
                    cleanupFailures,
                    message => { _ = log.Write(message); },
                    cancellationToken);
                readerLibraryRoot =
                    comicRead.ReaderLibraryRoot;
                libraryPhysicalIdentityMatched =
                    comicRead.LibraryPhysicalIdentityMatched;
            }
        }
        catch (Exception exception)
        {
            primary = exception;
            log?.Write(
                "primary="
                + (comicRead is null
                    ? StableCode(exception)
                    : OwnedLegacyComicReadScenario
                        .StableCode(exception))
                + ";type=" + exception.GetType().FullName
                + ";hresult=0x" + exception.HResult.ToString("X8"));
        }

        if (hostLifecycle is not null
            && log?.Withheld == true
            && primary is null)
        {
            primary = new OwnedLegacyStorageValidationException(
                "owned.host_lifecycle_evidence_withheld");
        }
        bool cleanupFailuresBeforeProvider =
            cleanupFailures.Count == 0;
        bool cleanupPrerequisitesStopped = false;
        bool preserveHostLifecycleOwnership = false;
        if (hostLifecycle is not null)
        {
            bool lifecycleBusinessSafe =
                primary is null
                && cleanupFailuresBeforeProvider
                && comicRead is not null
                && ComicBusinessComplete(comicRead)
                && comicRead.HostReleaseAllowed;
            if (!lifecycleBusinessSafe)
            {
                drainSkippedForUnknown = true;
                hostLifecycle.DrainSkippedForUnknown = true;
                preserveHostLifecycleOwnership = true;
            }
            else
            {
                hostLifecycle.HostStopperAttempted = true;
                log?.Write("host-stopper=started");
                try
                {
                    await new DesktopHostStopper(host!)
                        .StopAsync(CancellationToken.None);
                    hostLifecycle.HostStopperCompleted = true;
                    hostLifecycle.HostDisposed = true;
                    comicRead!.HostDisposed = true;
                    log?.Write("host-stopper=completed");
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(CleanupFailure(
                        "host-stopper",
                        exception));
                }

                hostLifecycle.WorkersAfterStop =
                    CaptureHostWorkers(lifecycleWorkers);
                bool workersClean =
                    HostWorkersStoppedCleanly(
                        hostLifecycle.WorkersAfterStop);
                if (log?.Withheld == true && primary is null)
                {
                    primary =
                        new OwnedLegacyStorageValidationException(
                            "owned.host_lifecycle_evidence_withheld");
                }
                if (!workersClean)
                {
                    cleanupFailures.Add(new(
                        "host-worker-terminal",
                        "owned.host_lifecycle_worker_terminal_unknown",
                        "OwnedLegacyStorageValidationException",
                        new OwnedLegacyStorageValidationException(
                            "owned.host_lifecycle_worker_terminal_unknown")
                            .HResult));
                }
                cleanupPrerequisitesStopped =
                    cleanupFailuresBeforeProvider
                    && primary is null
                    && hostLifecycle.HostStopperCompleted
                    && workersClean;
                if (!cleanupPrerequisitesStopped)
                {
                    drainSkippedForUnknown = true;
                    hostLifecycle.DrainSkippedForUnknown = true;
                    preserveHostLifecycleOwnership = true;
                }
            }
        }
        else
        {
            cleanupPrerequisitesStopped = host is null;
            if (comicRead is { HostReleaseAllowed: false })
            {
                comicRead.DrainSkippedForUnknown = true;
                cleanupPrerequisitesStopped = false;
            }
            if (host is not null
                && comicRead?.HostReleaseAllowed != false)
            {
                if (comicRead is not null)
                {
                    bool disposed = false;
                    if (host is IAsyncDisposable asyncHost)
                    {
                        disposed = await CaptureCleanupAsync(
                            "provider-dispose",
                            asyncHost.DisposeAsync,
                            cleanupFailures);
                    }
                    else
                    {
                        cleanupFailures.Add(new(
                            "provider-dispose",
                            "owned.comic_host_not_async_disposable",
                            "OwnedLegacyComicReadException",
                            new OwnedLegacyComicReadException(
                                "owned.comic_host_not_async_disposable")
                                .HResult));
                    }
                    cleanupPrerequisitesStopped =
                        cleanupFailuresBeforeProvider
                        && disposed;
                    comicRead.HostDisposed = disposed;
                }
                else
                {
                    cleanupPrerequisitesStopped = CaptureCleanup(
                        "provider-dispose",
                        host.Dispose,
                        cleanupFailures);
                }
            }
            if (comicRead is not null)
            {
                cleanupPrerequisitesStopped &=
                    cleanupFailuresBeforeProvider;
            }
        }

        if (!preserveHostLifecycleOwnership)
        {
            for (int index = createdRoots.Count - 1;
                 index >= 0;
                 index--)
            {
                ILegacyCreatedRootUse root = createdRoots[index];
                if (!CaptureCleanup(
                        "created-root-dispose",
                        root.Dispose,
                        cleanupFailures))
                {
                    cleanupPrerequisitesStopped = false;
                    if (hostLifecycle is not null)
                    {
                        preserveHostLifecycleOwnership = true;
                        break;
                    }
                }
            }

            if (!preserveHostLifecycleOwnership && log is not null)
            {
                if (!CaptureCleanup(
                        "log-dispose",
                        log.Dispose,
                        cleanupFailures))
                {
                    cleanupPrerequisitesStopped = false;
                    if (hostLifecycle is not null)
                        preserveHostLifecycleOwnership = true;
                }
            }
        }

        if (session is not null)
        {
            if (cleanupPrerequisitesStopped)
            {
                try
                {
                    await session.CompleteDrainAsync(
                        CancellationToken.None);
                    legacyDrainCompleted = true;
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(CleanupFailure(
                        "session-complete-drain",
                        exception));
                    if (hostLifecycle is not null)
                        preserveHostLifecycleOwnership = true;
                }
            }
            else if (comicRead is not null)
            {
                drainSkippedForUnknown = true;
                if (hostLifecycle is not null)
                    preserveHostLifecycleOwnership = true;
            }

            if (!preserveHostLifecycleOwnership)
            {
                try
                {
                    await session.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(CleanupFailure(
                        "session-dispose",
                        exception));
                }
            }
        }
        if (comicRead is not null)
        {
            comicRead.LegacyDrainCompleted =
                legacyDrainCompleted;
            comicRead.DrainSkippedForUnknown =
                drainSkippedForUnknown;
        }
        if (hostLifecycle is not null)
        {
            hostLifecycle.LegacyDrainCompleted =
                legacyDrainCompleted;
            hostLifecycle.DrainSkippedForUnknown =
                drainSkippedForUnknown;
        }

        if (preserveHostLifecycleOwnership)
        {
            cleanupFailures.Add(new(
                "host-lifecycle-preserve",
                "owned.host_lifecycle_ownership_retained",
                "OwnedLegacyStorageValidationException",
                new OwnedLegacyStorageValidationException(
                    "owned.host_lifecycle_ownership_retained")
                    .HResult));
        }
        else if (phaseDirectoryProof is not null)
        {
            CaptureCleanup(
                "phase-directory-dispose",
                phaseDirectoryProof.Dispose,
                cleanupFailures);
        }

        if (!preserveHostLifecycleOwnership && scope is not null)
        {
            CaptureCleanup(
                "scope-dispose",
                scope.Dispose,
                cleanupFailures);
        }

        string databasePathAfterCleanup = databasePath;
        try
        {
            databaseExists = PathEntryExistsStrict(
                databasePathAfterCleanup);
            if (databaseExists)
            {
                FileAttributes attributes = File.GetAttributes(
                    databasePathAfterCleanup);
                if ((attributes
                        & (FileAttributes.Directory
                            | FileAttributes.ReparsePoint))
                    != 0)
                {
                    throw new OwnedLegacyStorageValidationException(
                        "owned.storage_database_not_regular");
                }
                databaseBytes = new FileInfo(
                    databasePathAfterCleanup).Length;
            }
            databaseWalExists = PathEntryExistsStrict(
                databasePathAfterCleanup + "-wal");
            databaseShmExists = PathEntryExistsStrict(
                databasePathAfterCleanup + "-shm");
        }
        catch (Exception exception)
        {
            cleanupFailures.Add(CleanupFailure(
                "database-final-observation",
                exception));
        }

        if (log?.Withheld == true && primary is null)
        {
            primary = comicRead is null
                ? new OwnedLegacyStorageValidationException(
                    "owned.storage_evidence_withheld")
                : new OwnedLegacyComicReadException(
                    "owned.comic_evidence_withheld");
        }

        if (primary is null && !databaseExists)
        {
            primary = comicRead is null
                ? new OwnedLegacyStorageValidationException(
                    "owned.storage_database_missing_after_startup")
                : new OwnedLegacyComicReadException(
                    "owned.comic_database_missing_after_startup");
        }

        long logBytes = 0;
        string logSha256 = string.Empty;
        try
        {
            if (PathEntryExistsStrict(logPath))
            {
                logBytes = new FileInfo(logPath).Length;
                logSha256 = ComputeSha256(logPath);
            }
        }
        catch (Exception exception)
        {
            cleanupFailures.Add(CleanupFailure(
                "log-final-observation",
                exception));
        }

        bool cleanupCompleted =
            cleanupFailures.Count == 0
            && !drainSkippedForUnknown;
        bool lifecycleWorkersClean =
            hostLifecycle is not null
            && HostWorkersStoppedCleanly(
                hostLifecycle.WorkersAfterStop);
        bool comicBusinessCompleted =
            hostLifecycle is not null
                ? comicRead is not null
                    && ComicBusinessComplete(comicRead)
                : comicRead is null
                    || OwnedLegacyComicReadScenario.IsComplete(
                        comicRead);
        bool hostLifecycleCompleted =
            hostLifecycle is not null
            && hostLifecycle.StartAttempted
            && hostLifecycle.StartReturned
            && hostLifecycle.HostStarted
            && hostLifecycle.WorkerStarted
            && hostLifecycle.FourExpectedWorkers
            && hostLifecycle.ReadyGateObserved
            && lifecycleWorkersClean
            && hostLifecycle.HostStopperAttempted
            && hostLifecycle.HostStopperCompleted
            && hostLifecycle.HostDisposed
            && hostLifecycle.LegacyDrainCompleted
            && !hostLifecycle.DrainSkippedForUnknown;
        bool ready = primary is null
            && cleanupCompleted
            && comicBusinessCompleted
            && (hostLifecycle is null
                || hostLifecycleCompleted)
            && (comicRead is null
                || legacyDrainCompleted);
        string? primaryCode = primary is null
            ? null
            : comicRead is null
                ? StableCode(primary)
                : OwnedLegacyComicReadScenario
                    .StableCode(primary);
        if (hostLifecycle is not null)
        {
            string? outcomeCode = primaryCode
                ?? (cleanupFailures.Count != 0
                    ? "owned.host_lifecycle_cleanup_unknown"
                    : !comicBusinessCompleted
                        ? "owned.host_lifecycle_comic_incomplete"
                        : !hostLifecycleCompleted
                            ? "owned.host_lifecycle_incomplete"
                            : null);
            OwnedLegacyComicReadCapture lifecycleComic =
                comicRead!;
            var result = new OwnedLegacyHostLifecycleResult(
                HostLifecycleResultSchema,
                HostLifecycleSchemaVersion,
                DateTimeOffset.UtcNow.ToString("o"),
                request.RunId,
                request.Phase,
                ready,
                provision.ScopeId,
                provision.SandboxRootLocator,
                provision.LegacyDataRoot,
                databasePathAfterCleanup,
                databaseExists,
                databaseBytes,
                databaseWalExists,
                databaseShmExists,
                firstStartupState,
                secondStartupState,
                inboxRoot,
                libraryRoot,
                databaseLibraryDirectory,
                readerLibraryRoot,
                libraryPhysicalIdentityMatched,
                new(
                    lifecycleComic.InitialScanOutcome,
                    lifecycleComic.InitialObservedFiles,
                    lifecycleComic.InitialCreatedItems,
                    lifecycleComic.StabilityScanOutcome,
                    lifecycleComic.StabilityObservedFiles,
                    lifecycleComic.StabilityUpdatedItems,
                    lifecycleComic.InboxState,
                    lifecycleComic.InboxItemId),
                new(
                    lifecycleComic.FixtureSourcePath,
                    lifecycleComic.FixtureSourceBytes,
                    lifecycleComic.FixtureSourceSha256,
                    lifecycleComic.OperationId,
                    lifecycleComic.AssetId,
                    lifecycleComic.SourceVersionId,
                    lifecycleComic.SourcePageIds,
                    lifecycleComic.NaturalPageIds,
                    lifecycleComic.DisplayPageIds,
                    lifecycleComic.OpenedPageId,
                    lifecycleComic.OpenedPageEntryName,
                    lifecycleComic.OpenedPageFormat,
                    lifecycleComic.OpenedPageWidth,
                    lifecycleComic.OpenedPageHeight,
                    lifecycleComic.OpenedPageBytes,
                    lifecycleComic.OpenedPageSha256),
                new(
                    hostLifecycle.StartAttempted,
                    hostLifecycle.StartReturned,
                    hostLifecycle.HostStarted,
                    hostLifecycle.WorkerStarted,
                    hostLifecycle.FourExpectedWorkers,
                    hostLifecycle.ReadyGateObserved,
                    hostLifecycle.WorkersAtStart,
                    hostLifecycle.WorkersAtReady,
                    hostLifecycle.HostStopperAttempted,
                    hostLifecycle.HostStopperCompleted,
                    hostLifecycle.WorkersAfterStop,
                    hostLifecycle.HostDisposed,
                    hostLifecycle.LegacyDrainCompleted,
                    hostLifecycle.DrainSkippedForUnknown,
                    false),
                new(
                    lifecycleComic.PageReleased,
                    lifecycleComic.ReadSessionReleased,
                    lifecycleComic.ReaderFactoryReleased,
                    lifecycleComic.ShutdownAdmissionAttempted,
                    lifecycleComic.ShutdownAdmissionState,
                    lifecycleComic.ShutdownLedgerState,
                    lifecycleComic.ShutdownAdmissionErrorCode,
                    lifecycleComic.ShutdownBlockerCount,
                    lifecycleComic.HostReleaseAllowed,
                    false),
                primaryCode,
                primary?.GetType().FullName,
                primary?.HResult,
                cleanupCompleted,
                cleanupFailures,
                logPath,
                logBytes,
                logSha256,
                resultPath);
            await WriteJsonCreateNewAsync(
                resultPath,
                result,
                token,
                CancellationToken.None);
            hostLifecycle.Outcome =
                new OwnedLegacyStorageValidationOutcome(
                    ready,
                    resultPath,
                    outcomeCode,
                    primary?.GetType().FullName
                        ?? cleanupFailures.FirstOrDefault()
                            ?.ExceptionType,
                    primary?.HResult
                        ?? cleanupFailures.FirstOrDefault()
                            ?.HResult);
        }
        else if (comicRead is null)
        {
            OwnedLegacyStorageValidationResult result = new(
                ResultSchema,
                SchemaVersion,
                DateTimeOffset.UtcNow.ToString("o"),
                request.RunId,
                request.Phase,
                ready,
                provision.ScopeId,
                provision.SandboxRootLocator,
                provision.LegacyDataRoot,
                databasePathAfterCleanup,
                firstStartupState,
                secondStartupState,
                inboxItemsAfterFirstStartup,
                inboxItemsAfterReady,
                databaseExists,
                databaseBytes,
                databaseWalExists,
                databaseShmExists,
                primaryCode,
                primary?.GetType().FullName,
                primary?.HResult,
                cleanupCompleted,
                cleanupFailures,
                logPath,
                logBytes,
                logSha256,
                resultPath);
            await WriteJsonCreateNewAsync(
                resultPath,
                result,
                token,
                CancellationToken.None);
        }
        else
        {
            OwnedLegacyComicReadCleanupFailure[]
                comicCleanupFailures = cleanupFailures
                    .Select(failure => new
                        OwnedLegacyComicReadCleanupFailure(
                            failure.Stage,
                            failure.Code,
                            failure.ExceptionType,
                            failure.HResult))
                    .ToArray();
            string? outcomeCode = primaryCode
                ?? (cleanupFailures.Count != 0
                    ? "owned.comic_cleanup_unknown"
                    : !comicBusinessCompleted
                        ? "owned.comic_business_incomplete"
                        : !legacyDrainCompleted
                            ? "owned.comic_drain_unknown"
                            : null);
            var result = new OwnedLegacyComicReadResult(
                OwnedLegacyComicReadScenario.ResultSchema,
                OwnedLegacyComicReadScenario.SchemaVersion,
                DateTimeOffset.UtcNow.ToString("o"),
                request.RunId,
                request.Phase,
                ready,
                provision.ScopeId,
                provision.SandboxRootLocator,
                comicSandboxDos,
                provision.LegacyDataRoot,
                comicLegacyDos,
                databasePathAfterCleanup,
                firstStartupState ?? "Unknown",
                secondStartupState ?? "Unknown",
                inboxRoot,
                libraryRoot,
                databaseLibraryDirectory,
                readerLibraryRoot,
                libraryPhysicalIdentityMatched,
                new(
                    comicRead.InitialScanOutcome,
                    comicRead.InitialObservedFiles,
                    comicRead.InitialCreatedItems,
                    comicRead.StabilityScanOutcome,
                    comicRead.StabilityObservedFiles,
                    comicRead.StabilityUpdatedItems,
                    comicRead.InboxState,
                    comicRead.InboxItemId),
                new(
                    comicRead.FixtureSourcePath,
                    comicRead.FixtureSourceBytes,
                    comicRead.FixtureSourceSha256,
                    comicRead.OperationId,
                    comicRead.AssetId,
                    comicRead.SourceVersionId,
                    comicRead.SourcePageIds,
                    comicRead.NaturalPageIds,
                    comicRead.DisplayPageIds,
                    comicRead.OpenedPageId,
                    comicRead.OpenedPageEntryName,
                    comicRead.OpenedPageFormat,
                    comicRead.OpenedPageWidth,
                    comicRead.OpenedPageHeight,
                    comicRead.OpenedPageBytes,
                    comicRead.OpenedPageSha256),
                new(
                    comicRead.PageReleased,
                    comicRead.ReadSessionReleased,
                    comicRead.ReaderFactoryReleased,
                    comicRead.HostStarted,
                    comicRead.WorkerStarted,
                    comicRead.HostDisposed,
                    comicRead.LegacyDrainCompleted,
                    comicRead.DrainSkippedForUnknown,
                    comicRead.ShutdownAdmissionAttempted,
                    comicRead.ShutdownAdmissionState,
                    comicRead.ShutdownLedgerState,
                    comicRead.ShutdownAdmissionErrorCode,
                    comicRead.ShutdownBlockerCount,
                    comicRead.HostReleaseAllowed,
                    false),
                primaryCode,
                primary?.GetType().FullName,
                primary?.HResult,
                cleanupCompleted,
                comicCleanupFailures,
                logPath,
                logBytes,
                logSha256,
                resultPath);
            await WriteJsonCreateNewAsync(
                resultPath,
                result,
                token,
                CancellationToken.None);
            comicRead.Outcome =
                new OwnedLegacyComicReadOutcome(
                    ready,
                    resultPath,
                    outcomeCode,
                    primary?.GetType().FullName
                        ?? cleanupFailures.FirstOrDefault()
                            ?.ExceptionType,
                    primary?.HResult
                        ?? cleanupFailures.FirstOrDefault()
                            ?.HResult);
        }

        return new OwnedLegacyStorageValidationOutcome(
            ready,
            resultPath,
            primaryCode
                ?? (hostLifecycle is not null
                    ? cleanupFailures.Count != 0
                        ? "owned.host_lifecycle_cleanup_unknown"
                        : !hostLifecycleCompleted
                            ? "owned.host_lifecycle_incomplete"
                            : null
                    : cleanupFailures.Count == 0
                        ? null
                        : "owned.storage_cleanup_unknown"),
            primary?.GetType().FullName
                ?? cleanupFailures.FirstOrDefault()?.ExceptionType,
            primary?.HResult
                ?? cleanupFailures.FirstOrDefault()?.HResult);
    }

    public static string StableCode(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            OwnedLegacyStorageValidationException storage => storage.Code,
            SpaceClaimException claim => claim.Code,
            LegacyStartupException startup => startup.Code,
            UnauthorizedAccessException =>
                "owned.storage_access_denied",
            IOException => "owned.storage_io_failed",
            JsonException => "owned.storage_json_failed",
            _ => "owned.storage_failed"
        };
    }

    private static IReadOnlyList<OwnedLegacyHostWorkerFact>
        CaptureHostWorkers(
            IEnumerable<BackgroundService> workers) =>
        Array.AsReadOnly(workers.Select(worker =>
        {
            Task? task = worker.ExecuteTask;
            return new OwnedLegacyHostWorkerFact(
                worker.GetType().FullName ?? worker.GetType().Name,
                task?.Status.ToString() ?? "NotStarted",
                task?.IsFaulted == true);
        }).ToArray());

    private static bool HostWorkersStoppedCleanly(
        IReadOnlyList<OwnedLegacyHostWorkerFact> workers) =>
        workers.Count == HostLifecycleWorkerTypes.Length
        && workers.All(worker =>
            !worker.Faulted
            && (worker.TaskStatus
                    == nameof(TaskStatus.RanToCompletion)
                || worker.TaskStatus
                    == nameof(TaskStatus.Canceled)));

    private static bool ComicBusinessComplete(
        OwnedLegacyComicReadCapture capture) =>
        StringComparer.Ordinal.Equals(
            capture.FixtureSourceSha256,
            "1B09263173078DACB4EBAC453C6EB1E70EE150112D3DAF797731D98FA02B00FD")
        && capture.FixtureSourceBytes == 39051
        && StringComparer.Ordinal.Equals(
            capture.InitialScanOutcome,
            "Completed")
        && StringComparer.Ordinal.Equals(
            capture.StabilityScanOutcome,
            "Completed")
        && StringComparer.Ordinal.Equals(
            capture.InboxState,
            "ReadyToTag")
        && capture.InboxItemId is not null
        && capture.OperationId is not null
        && capture.AssetId is not null
        && capture.SourceVersionId is not null
        && capture.SourcePageIds.Count == 3
        && capture.NaturalPageIds.Count == 3
        && capture.DisplayPageIds.Count == 3
        && capture.OpenedPageId is not null
        && capture.OpenedPageBytes == 11586
        && StringComparer.Ordinal.Equals(
            capture.OpenedPageEntryName,
            "page1.png")
        && StringComparer.Ordinal.Equals(
            capture.OpenedPageFormat,
            "Png")
        && capture.OpenedPageWidth == 540
        && capture.OpenedPageHeight == 810
        && StringComparer.Ordinal.Equals(
            capture.OpenedPageSha256,
            "1EB0F69340E4A47139A4DDFC96CF46F41E71C74238D32B676025EC3FEDFCC446")
        && capture.LibraryPhysicalIdentityMatched
        && capture.PageReleased
        && capture.ReadSessionReleased
        && capture.ReaderFactoryReleased
        && capture.ShutdownAdmissionAttempted
        && StringComparer.Ordinal.Equals(
            capture.ShutdownAdmissionState,
            "Ready")
        && StringComparer.Ordinal.Equals(
            capture.ShutdownLedgerState,
            "Clear")
        && capture.ShutdownAdmissionErrorCode is null
        && capture.ShutdownBlockerCount == 0
        && capture.HostReleaseAllowed;

    internal static IHost BuildHost(
        OwnedValidationLaunchEnvironment scope,
        ILegacyStartupSession session,
        Action<string> writeLog,
        bool useProductionBorrowedRoleBinder = false)
    {
        HostApplicationBuilder builder =
            Host.CreateEmptyApplicationBuilder(
                new HostApplicationBuilderSettings
                {
                    Args = [],
                    DisableDefaults = true,
                    EnvironmentName = Environments.Production,
                    ContentRootPath = scope.VerifiedSandboxRoot,
                    ApplicationName =
                        typeof(OwnedLegacyStorageValidator)
                            .Assembly
                            .GetName()
                            .Name
                        ?? "TraceFold.Media.Desktop"
                });
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddProvider(
            new ValidationLogProvider(writeLog));

        JsonRootClaimCoordinator coordinator = scope.Coordinator;
        builder.Services.AddSingleton(coordinator);
        builder.Services.AddSingleton(
            new Lazy<JsonRootClaimCoordinator>(
                () => coordinator,
                LazyThreadSafetyMode.ExecutionAndPublication));
        builder.Services.AddSingleton<IRootIdentityProbe>(
            scope.IdentityProbe);
        builder.Services.AddSingleton<ILegacyWriterSession>(session);
        builder.Services.AddSingleton<ILegacyStartupSession>(session);
        if (!useProductionBorrowedRoleBinder)
        {
            ICurrentLibraryRootRoleBinder rootRoleBinder =
                session as ICurrentLibraryRootRoleBinder
                ?? throw new OwnedLegacyStorageValidationException(
                    "owned.storage_legacy_role_binder_required");
            builder.Services.AddSingleton(rootRoleBinder);
        }
        builder.Services.AddMediaApplication();
        builder.Services.AddMediaInfrastructureWithPaths(
            session.StartupPaths);
        return builder.Build();
    }

    internal static async Task<string> CreateSyntheticRootAsync(
        ILegacyStartupSession session,
        string existingParent,
        string leaf,
        ICollection<ILegacyCreatedRootUse> createdRoots,
        CancellationToken cancellationToken)
    {
        ILegacyCreatedRootUse use =
            await session.CreateContainedRootAsync(
                existingParent,
                leaf,
                cancellationToken);
        createdRoots.Add(use);
        return use.Root.CanonicalPath;
    }

    private static async Task<int> CountEmptyInboxAsync(
        IInboxQueryService inbox,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<InboxCardDto> cards =
            await inbox.SearchAsync(
                new InboxQuery(
                    Search: null,
                    State: null),
                cancellationToken);
        if (cards.Count != 0)
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_inbox_not_empty");
        }
        return cards.Count;
    }

    internal static void RequireDatabaseComponentsMissing(
        string databasePath)
    {
        foreach (string path in new[]
                 {
                     databasePath,
                     databasePath + "-wal",
                     databasePath + "-shm"
                 })
        {
            if (PathEntryExistsStrict(path))
            {
                throw new OwnedLegacyStorageValidationException(
                    "owned.storage_database_component_exists");
            }
        }
    }

    internal static void RequireSameOwnedPaths(
        string verifiedSandbox,
        string provisionSandbox,
        string verifiedLegacy,
        string provisionLegacy)
    {
        if (!SamePath(verifiedSandbox, provisionSandbox)
            || !SamePath(verifiedLegacy, provisionLegacy)
            || !IsSameOrDescendant(
                verifiedSandbox,
                verifiedLegacy))
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_scope_mismatch");
        }
    }

    internal static void RequireSyntheticRootsOutsideProfiles(
        string sandboxRoot,
        string legacyRoot)
    {
        string userProfile = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);
        string localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        string productionRoot = Path.Combine(
            localApplicationData,
            "TraceFold",
            "MediaDesktop");
        if (SamePath(userProfile, legacyRoot)
            || SamePath(productionRoot, legacyRoot)
            || IsSameOrDescendant(productionRoot, legacyRoot)
            || IsSameOrDescendant(legacyRoot, productionRoot))
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_profile_forbidden");
        }

        if (!IsSameOrDescendant(sandboxRoot, legacyRoot))
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_legacy_root_outside_sandbox");
        }
    }

    internal static string GetDatabasePath(string legacyRoot) =>
        Path.Combine(legacyRoot, "media-desktop.db");

    private static bool PathEntryExistsStrict(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    internal static bool SamePath(string left, string right) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(right)));

    internal static bool IsSameOrDescendant(
        string parent,
        string candidate)
    {
        if (string.IsNullOrWhiteSpace(parent)
            || string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        string canonicalParent = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(parent));
        string canonicalCandidate =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(candidate));
        if (SamePath(canonicalParent, canonicalCandidate))
        {
            return true;
        }

        string relative = Path.GetRelativePath(
            canonicalParent,
            canonicalCandidate);
        return !Path.IsPathRooted(relative)
            && relative != ".."
            && !relative.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal)
            && !relative.StartsWith(
                ".." + Path.AltDirectorySeparatorChar,
                StringComparison.Ordinal);
    }

    private static bool CaptureCleanup(
        string stage,
        Action action,
        ICollection<OwnedLegacyStorageValidationCleanupFailure>
            failures)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception exception)
        {
            failures.Add(CleanupFailure(stage, exception));
            return false;
        }
    }

    private static async Task<bool> CaptureCleanupAsync(
        string stage,
        Func<ValueTask> action,
        ICollection<OwnedLegacyStorageValidationCleanupFailure>
            failures)
    {
        try
        {
            await action();
            return true;
        }
        catch (Exception exception)
        {
            failures.Add(CleanupFailure(stage, exception));
            return false;
        }
    }

    private static OwnedLegacyStorageValidationCleanupFailure
        CleanupFailure(
            string stage,
            Exception exception) =>
        new(
            stage,
            StableCode(exception),
            exception.GetType().FullName ?? "Unknown",
            exception.HResult);

    private static void ValidateTokenFormat(
        string? token,
        string invalidCode = "owned.storage_token_invalid")
    {
        if (token is null
            || token.Length != 43
            || token.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not ('-' or '_')))
        {
            throw new OwnedLegacyStorageValidationException(
                invalidCode);
        }

        byte[] bytes;
        try
        {
            string base64 = token.Replace('-', '+')
                .Replace('_', '/');
            base64 += new string(
                '=',
                (4 - base64.Length % 4) % 4);
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new OwnedLegacyStorageValidationException(
                invalidCode,
                exception);
        }

        try
        {
            if (bytes.Length != 32
                || !StringComparer.Ordinal.Equals(
                    Convert.ToBase64String(bytes)
                        .TrimEnd('=')
                        .Replace('+', '-')
                        .Replace('/', '_'),
                    token))
            {
                throw new OwnedLegacyStorageValidationException(
                    invalidCode);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static string ComputeSha256(string path)
    {
        using FileStream input = new(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.SequentialScan
            });
        return Convert.ToHexString(
            SHA256.HashData(input));
    }

    internal static async Task WriteJsonCreateNewAsync<T>(
        string path,
        T value,
        string token,
        CancellationToken cancellationToken)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(
            value,
            JsonOptions);
        if (Encoding.UTF8.GetString(body)
            .Contains(token, StringComparison.Ordinal))
        {
            throw new OwnedLegacyStorageValidationException(
                "owned.storage_evidence_withheld");
        }

        byte[] lineEnding = Encoding.UTF8.GetBytes(
            Environment.NewLine);
        await using var output = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous
                    | FileOptions.WriteThrough
            });
        await output.WriteAsync(body, cancellationToken);
        await output.WriteAsync(lineEnding, cancellationToken);
        await output.FlushAsync(cancellationToken);
        output.Flush(flushToDisk: true);
    }

    internal sealed class ValidationLog : IDisposable
    {
        private readonly object sync = new();
        private readonly FileStream stream;
        private readonly StreamWriter writer;
        private string? token;
        private bool disposed;

        private ValidationLog(
            string path,
            string token)
        {
            this.token = token;
            stream = new FileStream(
                path,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.Read,
                    Options = FileOptions.SequentialScan
                });
            writer = new StreamWriter(
                stream,
                new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }

        public static ValidationLog CreateNew(
            string path,
            string token) =>
            new(path, token);

        public bool Withheld { get; private set; }

        public bool Write(string message)
        {
            try
            {
                lock (sync)
                {
                    if (disposed)
                    {
                        return false;
                    }
                    string line =
                        DateTimeOffset.UtcNow.ToString("o")
                        + " " + message;
                    if (token is string secret
                        && line.Contains(
                            secret,
                            StringComparison.Ordinal))
                    {
                        Withheld = true;
                        return false;
                    }
                    writer.WriteLine(line);
                    return true;
                }
            }
            catch
            {
                // File logging must not replace the primary validation result.
                return false;
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }
                disposed = true;
                try
                {
                    Exception? flushFailure = null;
                    try
                    {
                        writer.Flush();
                        stream.Flush(flushToDisk: true);
                    }
                    catch (Exception exception)
                    {
                        flushFailure = exception;
                    }

                    try
                    {
                        writer.Dispose();
                    }
                    catch (Exception closeFailure)
                        when (flushFailure is not null)
                    {
                        throw new AggregateException(
                            flushFailure,
                            closeFailure);
                    }

                    if (flushFailure is not null)
                    {
                        ExceptionDispatchInfo
                            .Capture(flushFailure)
                            .Throw();
                    }
                }
                finally
                {
                    token = null;
                }
            }
        }
    }

    private sealed class ValidationLogProvider(
        Action<string> writeLog) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) =>
            new ValidationLogger(writeLog, categoryName);

        public void Dispose()
        {
        }
    }

    private sealed class ValidationLogger(
        Action<string> writeLog,
        string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            string message;
            try
            {
                message = formatter(state, exception);
            }
            catch
            {
                message = "log.formatter_failed";
            }
            writeLog(
                "level=" + logLevel
                + ";category=" + categoryName
                + ";message=" + message
                + (exception is null
                    ? string.Empty
                    : ";exception=" + exception.GetType().FullName
                        + ";hresult=0x"
                        + exception.HResult.ToString("X8")));
        }
    }
}
