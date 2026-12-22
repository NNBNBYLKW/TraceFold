using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Interop;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Desktop.Lifecycle;

public interface IDesktopHostStopper
{
    Task StopAsync(CancellationToken cancellationToken);
}

public interface IDesktopHostPreCloseGate
{
    Task<DesktopLibraryShutdownCloseObservation> PreCloseAsync(
        CancellationToken cancellationToken);
}

public sealed record DesktopLibraryShutdownCloseObservation(
    bool Confirmed,
    string Code,
    IReadOnlyList<string> UnconfirmedResources);

public interface IComicReaderShutdown
{
    Task<bool> CloseForShutdownAsync(CancellationToken cancellationToken);
}

public interface IActivityPageShutdown
{
    Exception? BeginClosing();

    Task<ActivityPageCloseObservation> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Exception? failure;
        try
        {
            failure = BeginClosing();
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        return Task.FromResult(
            failure is null
                ? new ActivityPageCloseObservation(
                    Confirmed: true,
                    ActivityPageCloseCode.Confirmed,
                    UnconfirmedResources: [])
                : new ActivityPageCloseObservation(
                    Confirmed: false,
                    ActivityPageCloseCode.CancellationCallbackFailed,
                    UnconfirmedResources: ["activity-page"],
                    FirstFailureCode:
                        ActivityPageCloseCode.CancellationCallbackFailed));
    }
}

public interface IStorageUsagePageShutdown
{
    Task<Exception?> CloseForShutdownAsync();
}

public interface IAudioSessionShutdown
{
    Task CloseForShutdownAsync(CancellationToken cancellationToken);
}

public sealed class AudioSessionHubShutdown(AudioSessionHub hub)
    : IAudioSessionShutdown
{
    public async Task CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await hub.DisposeAsync();
    }
}

internal static class DesktopShutdownProbe
{
    internal static void Write(
        string stage,
        string status,
        Exception? exception = null)
    {
        try
        {
            string suffix = exception is null
                ? string.Empty
                : " ExceptionType="
                    + (exception.GetType().FullName ?? "Unknown")
                    + " HResult=0x"
                    + exception.HResult.ToString("X8");
            Console.Error.WriteLine(
                "TraceFoldShutdownProbe Stage="
                + stage
                + " Status="
                + status
                + " ProcessId="
                + Environment.ProcessId
                + suffix);
        }
        catch
        {
            // Diagnostics must not alter shutdown behavior or ownership.
        }
    }
}

public sealed class DesktopHostStopper :
    IDesktopHostStopper,
    IDesktopHostPreCloseGate
{
    private static readonly ConditionalWeakTable<
        IHost,
        HostLibraryShutdownGate> LibraryCloseGates = new();
    private readonly IHost _host;
    private readonly HostLibraryShutdownGate _libraryCloseGate;

    public DesktopHostStopper(IHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _libraryCloseGate = LibraryCloseGates.GetValue(
            host,
            static _ => new HostLibraryShutdownGate());
    }

    public Task<DesktopLibraryShutdownCloseObservation> PreCloseAsync(
        CancellationToken cancellationToken) =>
        _libraryCloseGate.GetAsync(_host, cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _libraryCloseGate.StopHostAsync(
            _host,
            cancellationToken);
    }

    private sealed class HostLibraryShutdownGate
    {
        private readonly object _sync = new();
        private Task<DesktopLibraryShutdownCloseObservation>? _inFlight;
        private DesktopLibraryShutdownCloseObservation? _confirmed;
        private Task? _hostStopTask;
        private Exception? _hostShutdownFailure;

        internal Task<DesktopLibraryShutdownCloseObservation> GetAsync(
            IHost host,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_hostShutdownFailure is not null)
                {
                    return Task.FromResult(
                        Failure(
                            "desktop.host_stop.previously_failed",
                            _hostShutdownFailure));
                }
                if (_confirmed is not null)
                {
                    return Task.FromResult(_confirmed);
                }
                if (_inFlight is not null)
                {
                    return _inFlight;
                }

                var completion = new TaskCompletionSource<
                    DesktopLibraryShutdownCloseObservation>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _inFlight = completion.Task;
                _ = RunAttemptAsync(
                    host,
                    completion,
                    cancellationToken);
                return completion.Task;
            }
        }

        internal async Task StopHostAsync(
            IHost host,
            CancellationToken cancellationToken)
        {
            DesktopLibraryShutdownCloseObservation closeObservation =
                await GetAsync(host, cancellationToken)
                    .WaitAsync(cancellationToken);
            if (!closeObservation.Confirmed)
            {
                throw new InvalidOperationException(
                    closeObservation.Code + ": "
                    + string.Join(
                        ",",
                        closeObservation.UnconfirmedResources));
            }

            cancellationToken.ThrowIfCancellationRequested();
            Task stopTask;
            TaskCompletionSource? completion = null;
            lock (_sync)
            {
                if (_hostStopTask is null)
                {
                    completion = new TaskCompletionSource(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    _hostStopTask = completion.Task;
                }
                stopTask = _hostStopTask;
            }
            if (completion is not null)
            {
                _ = RunHostShutdownAsync(
                    host,
                    cancellationToken,
                    completion);
            }
            await stopTask.WaitAsync(cancellationToken);
        }

        private async Task RunAttemptAsync(
            IHost host,
            TaskCompletionSource<DesktopLibraryShutdownCloseObservation>
                completion,
            CancellationToken cancellationToken)
        {
            DesktopLibraryShutdownCloseObservation result =
                await CloseCoreAsync(host, cancellationToken);
            lock (_sync)
            {
                if (result.Confirmed)
                {
                    _confirmed = result;
                }
                completion.TrySetResult(result);
                _inFlight = null;
            }
        }

        private static async Task<DesktopLibraryShutdownCloseObservation>
            CloseCoreAsync(
                IHost host,
                CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                IServiceProvider services = host.Services;
                ILibraryFavoriteStore? favoriteAlias =
                    services.GetService<ILibraryFavoriteStore>();
                EfLibraryFavoriteStore? favoriteConcrete =
                    services.GetService<EfLibraryFavoriteStore>();
                ILibraryMissingRecordStore? missingAlias =
                    services.GetService<ILibraryMissingRecordStore>();
                EfLibraryMissingRecordStore? missingConcrete =
                    services.GetService<EfLibraryMissingRecordStore>();
                if (!ReferenceEquals(
                        favoriteAlias,
                        favoriteConcrete))
                {
                    return Failure(
                        "desktop.host_stop.library_close_alias_mismatch");
                }
                if (favoriteAlias
                    is not ILibraryShutdownCloseParticipant favorite)
                {
                    return Failure(
                        "desktop.host_stop.library_close_observer_unavailable");
                }
                if (!ReferenceEquals(
                        missingAlias,
                        missingConcrete))
                {
                    return Failure(
                        "desktop.host_stop.library_close_alias_mismatch");
                }
                if (missingAlias
                    is not ILibraryShutdownCloseParticipant missing)
                {
                    return Failure(
                        "desktop.host_stop.library_close_observer_unavailable");
                }

                bool favoriteSealed =
                    favorite.TrySealForShutdown();
                bool missingSealed =
                    missing.TrySealForShutdown();
                if (!favoriteSealed || !missingSealed)
                {
                    var sealedResources = new List<string>();
                    if (!favoriteSealed)
                        sealedResources.Add("favorite:active-write");
                    if (!missingSealed)
                        sealedResources.Add("missing:active-write");
                    return Failure(
                        "desktop.host_stop.library_write_active",
                        sealedResources);
                }

                cancellationToken.ThrowIfCancellationRequested();
                LibraryShutdownCloseResult favoriteClose =
                    await favorite.CloseRetainedForShutdownAsync(
                        cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                LibraryShutdownCloseResult missingClose =
                    await missing.CloseRetainedForShutdownAsync(
                        cancellationToken);
                string[] resources = favoriteClose
                    .UnconfirmedResources
                    .Concat(missingClose.UnconfirmedResources)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (favoriteClose.Confirmed && missingClose.Confirmed)
                {
                    return new DesktopLibraryShutdownCloseObservation(
                        Confirmed: true,
                        Code: "desktop.host_stop.library_close_confirmed",
                        UnconfirmedResources: []);
                }

                return new DesktopLibraryShutdownCloseObservation(
                    Confirmed: false,
                    Code: !favoriteClose.Confirmed
                        ? favoriteClose.Code
                        : missingClose.Code,
                    UnconfirmedResources: Array.AsReadOnly(resources));
            }
            catch (Exception exception)
            {
                return Failure(
                    "desktop.host_stop.library_close_failed",
                    exception);
            }
        }

        private static DesktopLibraryShutdownCloseObservation Failure(
            string code) =>
            Failure(code, Array.Empty<string>());

        private static DesktopLibraryShutdownCloseObservation Failure(
            string code,
            Exception exception) =>
            Failure(
                code,
                new[]
                {
                    exception.GetType().FullName ?? "Unknown"
                });

        private static DesktopLibraryShutdownCloseObservation Failure(
            string code,
            IEnumerable<string> resources) =>
            new(
                Confirmed: false,
                Code: code,
                UnconfirmedResources: Array.AsReadOnly(
                    resources.Distinct(StringComparer.Ordinal).ToArray()));

        private async Task RunHostShutdownAsync(
            IHost host,
            CancellationToken cancellationToken,
            TaskCompletionSource completion)
        {
            try
            {
                Exception? firstFailure = null;
                DesktopShutdownProbe.Write("HostStop", "Started");
                try
                {
                    await host.StopAsync(cancellationToken);
                    DesktopShutdownProbe.Write("HostStop", "Completed");
                }
                catch (Exception exception)
                {
                    firstFailure = exception;
                    DesktopShutdownProbe.Write(
                        "HostStop", "Failed", exception);
                }

                DesktopShutdownProbe.Write("HostDispose", "Started");
                try
                {
                    if (host is IAsyncDisposable asyncDisposable)
                        await asyncDisposable.DisposeAsync();
                    else
                        host.Dispose();
                    DesktopShutdownProbe.Write("HostDispose", "Completed");
                }
                catch (Exception exception)
                {
                    firstFailure ??= exception;
                    DesktopShutdownProbe.Write(
                        "HostDispose", "Failed", exception);
                }

                if (firstFailure is not null)
                {
                    lock (_sync)
                    {
                        _hostShutdownFailure ??= firstFailure;
                    }
                    ExceptionDispatchInfo.Capture(firstFailure).Throw();
                }

                completion.TrySetResult();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }
    }
}

public sealed class AppShutdownCoordinator
{
    private static readonly EventId ShutdownReceiptEvent =
        new(2300, "DesktopShutdownReceipt");

    private enum ShutdownReceiptPhase
    {
        Begin,
        SoftwareLaunchAdmission,
        SoftwareLaunchService,
        ReadOnlyIpc,
        PageClosing,
        AudioTransport,
        AudioSessions,
        ComicReader,
        MetadataFlush,
        MediaDrain,
        MediaJoin,
        LibraryClose,
        HostJoin,
        Terminal
    }

    private enum ShutdownReceiptStatus
    {
        Started,
        Completed,
        Deferred
    }

    public static bool CanCompleteWithoutShutdownCoordinator(
        bool hasHost,
        bool hasLaunchSession,
        bool hasMigrationWork) =>
        !hasHost && !hasLaunchSession && !hasMigrationWork;

    private readonly object _sync = new();
    private readonly IMetadataEditorRegistry _editorRegistry;
    private readonly IMediaOperationDrainObserver? _mediaDrainObserver;
    private readonly IReadOnlyList<IThumbnailPresentationShutdown>
        _thumbnailPresentations;
    private readonly IUiWriteGate _uiWrites;
    private readonly IComicReaderShutdown _comicReader;
    private readonly IActivityPageShutdown? _activityPage;
    private readonly IStorageUsagePageShutdown? _storageUsagePage;
    private readonly IAudioSessionShutdown? _audioSessions;
    private readonly IAudioTransportShutdown? _audioTransport;
    private readonly IReadOnlyIpcShutdown? _readOnlyIpc;
    private readonly ISoftwareLaunchAdmissionGate
        _softwareLaunchAdmission;
    private readonly ISoftwareLaunchService? _softwareLaunchService;
    private readonly IDesktopHostStopper _hostStopper;
    private readonly ILogger<AppShutdownCoordinator> _logger;
    private readonly TimeSpan _timeout;
    private readonly object _failureSync = new();
    private readonly List<DesktopLifecycleFailure> _failures = [];
    private Task<bool>? _stopTask;
    private Task? _audioHubCloseTask;
    private Exception? _maintenanceSealFailure;
    private ISoftwareLaunchMaintenanceLease?
        _softwareLaunchMaintenanceLease;
    private readonly object _softwareLaunchMaintenanceSync = new();

    public AppShutdownCoordinator(
        IMetadataEditorRegistry editorRegistry,
        IMediaOperationCoordinator mediaOperations,
        IUiWriteGate uiWrites,
        IDesktopHostStopper hostStopper,
        ILogger<AppShutdownCoordinator> logger,
        ISoftwareLaunchAdmissionGate softwareLaunchAdmission,
        TimeSpan? timeout = null,
        IMediaOperationDrainObserver? mediaDrainObserver = null,
        IEnumerable<IThumbnailPresentationShutdown>?
            thumbnailPresentations = null,
        IReadOnlyIpcShutdown? readOnlyIpc = null,
        ISoftwareLaunchService? softwareLaunchService = null,
        IAudioTransportShutdown? audioTransport = null)
        : this(
            editorRegistry,
            mediaOperations,
            uiWrites,
            NoopComicReaderShutdown.Instance,
            hostStopper,
            logger,
            softwareLaunchAdmission,
            timeout,
            audioSessions: null,
            activityPage: null,
            storageUsagePage: null,
            mediaDrainObserver: mediaDrainObserver,
            thumbnailPresentations: thumbnailPresentations,
            readOnlyIpc: readOnlyIpc,
            softwareLaunchService: softwareLaunchService,
            audioTransport: audioTransport)
    {
    }

    public AppShutdownCoordinator(
        IMetadataEditorRegistry editorRegistry,
        IMediaOperationCoordinator mediaOperations,
        IUiWriteGate uiWrites,
        IComicReaderShutdown comicReader,
        IDesktopHostStopper hostStopper,
        ILogger<AppShutdownCoordinator> logger,
        ISoftwareLaunchAdmissionGate softwareLaunchAdmission,
        TimeSpan? timeout = null,
        IAudioSessionShutdown? audioSessions = null,
        IActivityPageShutdown? activityPage = null,
        IStorageUsagePageShutdown? storageUsagePage = null,
        IMediaOperationDrainObserver? mediaDrainObserver = null,
        IEnumerable<IThumbnailPresentationShutdown>?
            thumbnailPresentations = null,
        IReadOnlyIpcShutdown? readOnlyIpc = null,
        ISoftwareLaunchService? softwareLaunchService = null,
        IAudioTransportShutdown? audioTransport = null)
    {
        ArgumentNullException.ThrowIfNull(uiWrites);
        _editorRegistry = editorRegistry;
        _mediaDrainObserver = mediaDrainObserver
            ?? mediaOperations as IMediaOperationDrainObserver;
        _thumbnailPresentations = Array.AsReadOnly(
            (thumbnailPresentations ?? []).ToArray());
        _uiWrites = uiWrites;
        _comicReader = comicReader
            ?? throw new ArgumentNullException(nameof(comicReader));
        _hostStopper = hostStopper;
        _logger = logger;
        _timeout = timeout ?? TimeSpan.FromSeconds(15);
        _audioSessions = audioSessions;
        _audioTransport = audioTransport;
        _activityPage = activityPage;
        _storageUsagePage = storageUsagePage;
        _readOnlyIpc = readOnlyIpc;
        _softwareLaunchAdmission = softwareLaunchAdmission
            ?? throw new ArgumentNullException(
                nameof(softwareLaunchAdmission));
        _softwareLaunchService = softwareLaunchService;
    }

    public Task<bool> StopAsync(CancellationToken cancellationToken)
    {
        Task<bool> task;
        lock (_sync)
        {
            task = _stopTask ??= StopCoreAsync(cancellationToken);
        }
        return ObserveStopTaskAsync(task);
    }

    private async Task<bool> ObserveStopTaskAsync(Task<bool> task)
    {
        try
        {
            bool completed = await task;
            if (!completed)
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_stopTask, task))
                        _stopTask = null;
                }
            }
            return completed;
        }
        catch
        {
            lock (_sync)
            {
                if (ReferenceEquals(_stopTask, task))
                    _stopTask = null;
            }
            throw;
        }
    }

    public IReadOnlyList<DesktopLifecycleFailure> Failures
    {
        get
        {
            lock (_failureSync)
            {
                DesktopLifecycleFailure[] snapshot = [.. _failures];
                return Array.AsReadOnly(snapshot);
            }
        }
    }

    public async Task SealSourceAdmissionForMaintenanceAsync(
        CancellationToken cancellationToken) =>
        await SealSourceAdmissionForMaintenanceCoreAsync(
            cancellationToken);

    private async Task<SoftwareLaunchLedgerActivityState?>
        SealSourceAdmissionForMaintenanceCoreAsync(
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ISoftwareLaunchMaintenanceLease? maintenanceLease;
        lock (_softwareLaunchMaintenanceSync)
        {
            maintenanceLease = _softwareLaunchMaintenanceLease;
        }
        if (maintenanceLease is null)
        {
            try
            {
                maintenanceLease =
                    await _softwareLaunchAdmission
                        .SealForMaintenanceAsync(cancellationToken);
            }
            catch (SoftwareLaunchAdmissionException exception)
            {
                RecordSoftwareLaunchAdmissionFailure(
                    exception.Observation,
                    exception);
                return exception.Observation?.State
                    == SoftwareLaunchAdmissionState.Blocked
                    ? SoftwareLaunchLedgerActivityState.Blocked
                    : SoftwareLaunchLedgerActivityState.Unknown;
            }
            catch (Exception exception)
            {
                RecordSoftwareLaunchAdmissionFailure(
                    observation: null,
                    exception);
                return SoftwareLaunchLedgerActivityState.Unknown;
            }

            bool retained = false;
            lock (_softwareLaunchMaintenanceSync)
            {
                if (_softwareLaunchMaintenanceLease is null)
                {
                    _softwareLaunchMaintenanceLease = maintenanceLease;
                    retained = true;
                }
            }
            if (!retained)
                await maintenanceLease.DisposeAsync();
        }

        _uiWrites.StopAccepting();
        SealAudioTransport();
        if (_readOnlyIpc is not null)
        {
            try
            {
                if (!await _readOnlyIpc.CloseForShutdownAsync(
                        cancellationToken))
                {
                    _maintenanceSealFailure ??=
                        new InvalidOperationException(
                            "readonly_ipc.shutdown_incomplete");
                }
            }
            catch (Exception exception)
            {
                _maintenanceSealFailure ??= exception;
            }
        }
        if (_mediaDrainObserver is null)
        {
            _maintenanceSealFailure =
                new InvalidOperationException(
                    "media_operation_drain.observer_unavailable");
            return null;
        }

        MediaOperationDrainObservation observation;
        try
        {
            observation = _mediaDrainObserver.StopAccepting();
            _maintenanceSealFailure ??=
                observation.CancellationCallbackFailure;
        }
        catch (Exception exception)
        {
            _maintenanceSealFailure ??= exception;
        }

        foreach (IThumbnailPresentationShutdown presentations in
            _thumbnailPresentations)
        {
            try
            {
                presentations.ClearThumbnailPresentations();
            }
            catch (Exception exception)
            {
                _maintenanceSealFailure ??= exception;
            }
        }

        return null;
    }

    public async Task<ManagedSpaceMigrationQuiescence>
        DrainSourceForMaintenanceAsync(
            RootClaimLeaseReference sourceLease,
            CancellationToken cancellationToken)
    {
        SoftwareLaunchLedgerActivityState? launchState =
            await SealSourceAdmissionForMaintenanceCoreAsync(
                cancellationToken);
        var unconfirmed = new List<string>();
        if (launchState is { } blockerState)
        {
            unconfirmed.Add(
                "software-launches:"
                + blockerState.ToString().ToLowerInvariant());
            return new ManagedSpaceMigrationQuiescence(
                sourceLease,
                ManagedSpaceMigrationQuiescenceState.Blocked,
                Array.AsReadOnly(unconfirmed.ToArray()));
        }
        if (_maintenanceSealFailure is not null)
            unconfirmed.Add("preview-admission");

        ActivityPageCloseObservation? activityObservation =
            await CloseActivityPageAsync(
                cancellationToken,
                "ActivityPageShutdownFailed");
        if (activityObservation is { Confirmed: false } activityFailure)
        {
            unconfirmed.Add("activity-page");
            unconfirmed.Add(activityFailure.Code);
            unconfirmed.AddRange(
                activityFailure.UnconfirmedResources.Select(
                    resource => $"activity-page:{resource}"));
        }
        if (_storageUsagePage is not null)
        {
            try
            {
                if (await _storageUsagePage.CloseForShutdownAsync()
                    is Exception storageFailure)
                {
                    unconfirmed.Add("storage-usage-page");
                    RecordFailure(
                        DesktopLifecyclePhases.Shutdown,
                        "desktop.shutdown.storage_usage_cancel_failed",
                        storageFailure);
                }
            }
            catch (Exception exception)
            {
                unconfirmed.Add("storage-usage-page");
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.storage_usage_cancel_failed",
                    exception);
            }
        }
        if (!await CloseAudioTransportAsync(cancellationToken))
        {
            unconfirmed.Add("audio-transport");
        }
        if (_audioSessions is not null)
        {
            try
            {
                await GetAudioHubCloseTask().WaitAsync(
                    cancellationToken);
            }
            catch (Exception exception)
            {
                unconfirmed.Add("audio-session");
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.audio_failed",
                    exception);
            }
        }
        try
        {
            if (!await _comicReader.CloseForShutdownAsync(
                    cancellationToken))
            {
                unconfirmed.Add("comic-reader");
            }
        }
        catch (Exception exception)
        {
            unconfirmed.Add("comic-reader");
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.reader_failed",
                exception);
        }
        try
        {
            await _editorRegistry.FlushAllAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            unconfirmed.Add("metadata-editors");
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.metadata_failed",
                exception);
        }

        if (_mediaDrainObserver is null)
        {
            unconfirmed.Add("media-operations");
        }
        else
        {
            MediaOperationDrainObservation observation =
                await _mediaDrainObserver.DrainObservedAsync(
                    cancellationToken);
            if (!observation.CleanlyDrained)
            {
                unconfirmed.Add("media-operations");
                if (observation.ActiveLeaseCount > 0)
                    unconfirmed.Add(
                        $"media-leases:{observation.ActiveLeaseCount}");
                if (observation.CancellationCallbackFailure is not null)
                    unconfirmed.Add("media-cancellation-callback");
                if (observation.WaitCancellationFailure is not null)
                    unconfirmed.Add("media-drain-wait");
            }
        }

        if (unconfirmed.Count == 0
            && _hostStopper is IDesktopHostPreCloseGate closeGate)
        {
            try
            {
                DesktopLibraryShutdownCloseObservation closeObservation =
                    await closeGate.PreCloseAsync(cancellationToken)
                        .WaitAsync(cancellationToken);
                if (!closeObservation.Confirmed)
                {
                    unconfirmed.Add(closeObservation.Code);
                    unconfirmed.AddRange(
                        closeObservation.UnconfirmedResources);
                    RecordFailure(
                        DesktopLifecyclePhases.Shutdown,
                        closeObservation.Code,
                        new InvalidOperationException(
                            closeObservation.Code
                            + ": "
                            + string.Join(
                                ",",
                                closeObservation.UnconfirmedResources)));
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                unconfirmed.Add("library-persistence-close");
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.library_close_failed",
                    exception);
            }
        }

        return new ManagedSpaceMigrationQuiescence(
            sourceLease,
            unconfirmed.Count == 0
                ? ManagedSpaceMigrationQuiescenceState.Confirmed
                : ManagedSpaceMigrationQuiescenceState.Blocked,
            Array.AsReadOnly(unconfirmed.ToArray()));
    }

    private async Task<bool> StopCoreAsync(CancellationToken callerToken)
    {
        long receiptStarted = Stopwatch.GetTimestamp();
        Receipt(ShutdownReceiptPhase.Begin, ShutdownReceiptStatus.Started, receiptStarted);
        using var timeout = new CancellationTokenSource(_timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            callerToken,
            timeout.Token);
        bool fullyStopped = true;
        SoftwareLaunchAdmissionSealObservation? launchObservation = null;
        Exception? launchFailure = null;
        _uiWrites.StopAccepting();
        SealAudioTransport();
        try
        {
            Receipt(ShutdownReceiptPhase.SoftwareLaunchAdmission,
                ShutdownReceiptStatus.Started, receiptStarted);
            launchObservation =
                await _softwareLaunchAdmission.SealForShutdownAsync(
                    linked.Token);
        }
        catch (SoftwareLaunchAdmissionException exception)
            when (exception.Code
                == SoftwareLaunchAdmissionErrorCode.AlreadySealed)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.software_launch_maintenance_sealed",
                exception);
            _logger.LogWarning(
                "SoftwareLaunchAdmissionShutdownDeferredMaintenanceSealed");
            Receipt(ShutdownReceiptPhase.SoftwareLaunchAdmission,
                ShutdownReceiptStatus.Deferred, receiptStarted);
            return false;
        }
        catch (Exception exception)
        {
            launchFailure = exception;
        }
        if (launchObservation?.IsReady != true)
        {
            RecordSoftwareLaunchAdmissionFailure(
                launchObservation,
                launchFailure);
            Receipt(ShutdownReceiptPhase.SoftwareLaunchAdmission,
                ShutdownReceiptStatus.Deferred, receiptStarted);
            return false;
        }
        Receipt(ShutdownReceiptPhase.SoftwareLaunchAdmission,
            ShutdownReceiptStatus.Completed, receiptStarted);
        Receipt(ShutdownReceiptPhase.SoftwareLaunchService,
            ShutdownReceiptStatus.Started, receiptStarted);
        if (!await CloseSoftwareLaunchServiceAsync(linked.Token))
        {
            Receipt(ShutdownReceiptPhase.SoftwareLaunchService,
                ShutdownReceiptStatus.Deferred, receiptStarted);
            return false;
        }
        Receipt(ShutdownReceiptPhase.SoftwareLaunchService,
            ShutdownReceiptStatus.Completed, receiptStarted);

        Receipt(ShutdownReceiptPhase.ReadOnlyIpc,
            ShutdownReceiptStatus.Started, receiptStarted);
        bool readOnlyIpcClosed = await CloseReadOnlyIpcAsync(linked.Token);
        fullyStopped &= readOnlyIpcClosed;
        Receipt(ShutdownReceiptPhase.ReadOnlyIpc,
            readOnlyIpcClosed
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);
        Receipt(ShutdownReceiptPhase.PageClosing,
            ShutdownReceiptStatus.Started, receiptStarted);
        ActivityPageCloseObservation? activityObservation =
            await CloseActivityPageAsync(
                linked.Token,
                "ActivityPageShutdownFailed");
        bool activityPageClosed =
            activityObservation?.Confirmed ?? true;
        bool storageUsagePageClosed = await CloseStorageUsagePageAsync(
            "desktop.shutdown.storage_usage_cancel_failed",
            "StorageUsagePageClosingFailed");
        fullyStopped &= activityPageClosed && storageUsagePageClosed;
        Receipt(ShutdownReceiptPhase.PageClosing,
            activityPageClosed && storageUsagePageClosed
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);

        Receipt(ShutdownReceiptPhase.AudioTransport,
            ShutdownReceiptStatus.Started, receiptStarted);
        bool audioTransportClosed = await CloseAudioTransportAsync(
            linked.Token);
        fullyStopped &= audioTransportClosed;
        Receipt(ShutdownReceiptPhase.AudioTransport,
            audioTransportClosed
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);

        Receipt(ShutdownReceiptPhase.AudioSessions,
            ShutdownReceiptStatus.Started, receiptStarted);
        bool audioClosed = true;
        if (_audioSessions is not null)
        {
            try
            {
                await GetAudioHubCloseTask().WaitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                fullyStopped = false;
                audioClosed = false;
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.audio_timed_out");
                _logger.LogWarning("AudioSessionShutdownTimedOut");
            }
            catch (Exception exception)
            {
                fullyStopped = false;
                audioClosed = false;
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.audio_failed",
                    exception);
                _logger.LogError(exception, "AudioSessionShutdownFailed");
            }
        }
        Receipt(ShutdownReceiptPhase.AudioSessions,
            audioClosed
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);

        Receipt(ShutdownReceiptPhase.ComicReader,
            ShutdownReceiptStatus.Started, receiptStarted);
        bool comicReaderClosed = true;
        try
        {
            if (!await _comicReader.CloseForShutdownAsync(linked.Token))
            {
                fullyStopped = false;
                comicReaderClosed = false;
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.reader_incomplete");
                _logger.LogWarning("ComicReaderShutdownIncomplete");
            }
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            fullyStopped = false;
            comicReaderClosed = false;
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.reader_timed_out");
            _logger.LogWarning("ComicReaderShutdownTimedOut");
        }
        catch (Exception exception)
        {
            fullyStopped = false;
            comicReaderClosed = false;
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.reader_failed",
                exception);
            _logger.LogError(exception, "ComicReaderShutdownFailed");
        }
        Receipt(ShutdownReceiptPhase.ComicReader,
            comicReaderClosed
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);

        Receipt(ShutdownReceiptPhase.MetadataFlush,
            ShutdownReceiptStatus.Started, receiptStarted);
        bool metadataFlushed = true;
        try
        {
            await _editorRegistry.FlushAllAsync(linked.Token);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            fullyStopped = false;
            metadataFlushed = false;
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.metadata_failed",
                exception);
            _logger.LogError(exception, "MetadataFlushDuringShutdownFailed");
        }
        Receipt(ShutdownReceiptPhase.MetadataFlush,
            metadataFlushed
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);

        Receipt(ShutdownReceiptPhase.MediaDrain,
            ShutdownReceiptStatus.Started, receiptStarted);
        bool mediaDrained = await DrainMediaOperationsAsync(
            callerToken,
            timeout.Token,
            linked.Token);
        fullyStopped &= mediaDrained;
        Receipt(ShutdownReceiptPhase.MediaDrain,
            mediaDrained
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);

        if (fullyStopped
            && _hostStopper is IDesktopHostPreCloseGate closeGate)
        {
            Receipt(ShutdownReceiptPhase.LibraryClose,
                ShutdownReceiptStatus.Started,
                receiptStarted);
            try
            {
                DesktopLibraryShutdownCloseObservation
                    closeObservation = await closeGate.PreCloseAsync(
                        linked.Token).WaitAsync(linked.Token);
                if (!closeObservation.Confirmed)
                {
                    fullyStopped = false;
                    RecordFailure(
                        DesktopLifecyclePhases.Shutdown,
                        closeObservation.Code,
                        new InvalidOperationException(
                            closeObservation.Code
                            + ": "
                            + string.Join(
                                ",",
                                closeObservation.UnconfirmedResources)));
                    _logger.LogError(
                        "DesktopLibraryPersistenceCloseUnconfirmed " +
                        "Code={Code} Resources={Resources}",
                        closeObservation.Code,
                        closeObservation.UnconfirmedResources);
                }
            }
            catch (Exception exception)
            {
                fullyStopped = false;
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.library_close_failed",
                    exception);
                _logger.LogError(
                    exception,
                    "DesktopLibraryPersistenceCloseFailed");
            }
            Receipt(
                ShutdownReceiptPhase.LibraryClose,
                fullyStopped
                    ? ShutdownReceiptStatus.Completed
                    : ShutdownReceiptStatus.Deferred,
                receiptStarted);
        }

        if (!fullyStopped)
        {
            _logger.LogError(
                "DesktopHostStopDeferredShutdownUnconfirmed");
            Receipt(ShutdownReceiptPhase.Terminal,
                ShutdownReceiptStatus.Deferred, receiptStarted);
            return false;
        }

        Receipt(ShutdownReceiptPhase.HostJoin,
            ShutdownReceiptStatus.Started, receiptStarted);
        try
        {
            await _hostStopper.StopAsync(CancellationToken.None);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            fullyStopped = false;
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.host_timed_out");
            _logger.LogWarning("DesktopShutdownTimedOut");
        }
        catch (Exception exception)
        {
            fullyStopped = false;
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.host_failed",
                exception);
            _logger.LogError(exception, "DesktopShutdownFailed");
        }

        Receipt(ShutdownReceiptPhase.Terminal,
            fullyStopped
                ? ShutdownReceiptStatus.Completed
                : ShutdownReceiptStatus.Deferred,
            receiptStarted);
        return fullyStopped;
    }

    private void Receipt(ShutdownReceiptPhase phase,
        ShutdownReceiptStatus status, long startedAt)
    {
        try
        {
            long elapsed = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            _logger.LogInformation(ShutdownReceiptEvent,
                "DesktopShutdownReceipt Phase={Phase} Status={Status} ElapsedMs={ElapsedMs}",
                phase, status, elapsed);
        }
        catch (Exception)
        {
            // Diagnostic receipts are best effort and must never alter shutdown.
        }
    }

    public async ValueTask ReleaseSoftwareLaunchMaintenanceAsync()
    {
        ISoftwareLaunchMaintenanceLease? lease;
        lock (_softwareLaunchMaintenanceSync)
        {
            lease = _softwareLaunchMaintenanceLease;
            _softwareLaunchMaintenanceLease = null;
        }
        if (lease is not null)
            await lease.DisposeAsync();
    }

    private void RecordSoftwareLaunchAdmissionFailure(
        SoftwareLaunchAdmissionSealObservation? observation,
        Exception? exception)
    {
        bool blocked = observation?.State
            == SoftwareLaunchAdmissionState.Blocked;
        RecordFailure(
            DesktopLifecyclePhases.Shutdown,
            blocked
                ? "desktop.shutdown.software_launch_blocked"
                : "desktop.shutdown.software_launch_unknown",
            exception);
        if (!blocked)
        {
            _logger.LogError(
                exception,
                "SoftwareLaunchAdmissionShutdownUnknown");
            return;
        }

        _logger.LogWarning(
            "SoftwareLaunchAdmissionShutdownBlocked State={State} " +
            "BlockerCount={BlockerCount}",
            observation!.State,
            observation.Ledger.Blockers.Count);
    }

    private async Task<bool> CloseSoftwareLaunchServiceAsync(
        CancellationToken cancellationToken)
    {
        if (_softwareLaunchService is null)
            return true;

        SoftwareLaunchServiceCloseObservation observation;
        try
        {
            observation = await _softwareLaunchService.CloseAsync(
                cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.software_launch_owner_close_failed",
                exception);
            _logger.LogWarning(
                "SoftwareLaunchServiceCloseInterrupted");
            return false;
        }
        catch (Exception exception)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.software_launch_owner_close_failed",
                exception);
            _logger.LogError(
                exception,
                "SoftwareLaunchServiceCloseFailed");
            return false;
        }

        if (observation.AllOwnersReleased
            && observation.ActiveOwners.Count == 0
            && observation.Failures.Count == 0)
        {
            return true;
        }

        Exception failure = observation.Failures.Count switch
        {
            0 => new InvalidOperationException(
                "software.launch.service.close_unconfirmed_active_owners"),
            1 => observation.Failures[0],
            _ => new AggregateException(observation.Failures)
        };
        RecordFailure(
            DesktopLifecyclePhases.Shutdown,
            "desktop.shutdown.software_launch_owner_close_failed",
            failure);
        _logger.LogError(
            failure,
            "SoftwareLaunchServiceCloseUnconfirmed " +
            "ActiveOwners={ActiveOwners} Failures={FailureCount}",
            observation.ActiveOwners.Count,
            observation.Failures.Count);
        return false;
    }

    private async Task<bool> CloseReadOnlyIpcAsync(
        CancellationToken cancellationToken)
    {
        if (_readOnlyIpc is null)
            return true;

        try
        {
            if (await _readOnlyIpc.CloseForShutdownAsync(cancellationToken))
                return true;

            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.readonly_ipc_incomplete");
            _logger.LogWarning("ReadOnlyIpcShutdownIncomplete");
            return false;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.readonly_ipc_cancelled");
            _logger.LogWarning("ReadOnlyIpcShutdownCancelled");
            return false;
        }
        catch (Exception exception)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.readonly_ipc_failed",
                exception);
            _logger.LogError(exception, "ReadOnlyIpcShutdownFailed");
            return false;
        }
    }

    private async Task<bool> DrainMediaOperationsAsync(
        CancellationToken callerToken,
        CancellationToken timeoutToken,
        CancellationToken waitToken)
    {
        if (_mediaDrainObserver is null)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.media_drain_unobservable");
            _logger.LogError("MediaOperationDrainObserverUnavailable");
            return false;
        }

        Exception? stopFailure = null;
        try
        {
            _mediaDrainObserver.StopAccepting();
        }
        catch (Exception exception)
        {
            stopFailure = exception;
        }

        foreach (IThumbnailPresentationShutdown presentations in
            _thumbnailPresentations)
        {
            try
            {
                presentations.ClearThumbnailPresentations();
            }
            catch (Exception exception)
            {
                stopFailure ??= exception;
            }
        }

        MediaOperationDrainObservation observation;
        try
        {
            observation =
                await _mediaDrainObserver.DrainObservedAsync(waitToken);
        }
        catch (OperationCanceledException exception)
            when (callerToken.IsCancellationRequested)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.media_drain_cancelled",
                exception);
            _logger.LogWarning("MediaOperationDrainCancelled");
            return false;
        }
        catch (OperationCanceledException exception)
            when (timeoutToken.IsCancellationRequested)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.media_drain_timed_out",
                exception);
            _logger.LogWarning("MediaOperationDrainTimedOut");
            return false;
        }
        catch (Exception exception)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.media_drain_failed",
                exception);
            _logger.LogError(exception, "MediaOperationDrainFailed");
            return false;
        }

        if (stopFailure is null && observation.CleanlyDrained)
            return true;

        if (!observation.CleanlyDrained)
        {
            if (observation.WaitCancellationFailure is not null)
            {
                string interruptCode = callerToken.IsCancellationRequested
                    ? "desktop.shutdown.media_drain_cancelled"
                    : "desktop.shutdown.media_drain_timed_out";
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    interruptCode,
                    observation.WaitCancellationFailure);
                if (callerToken.IsCancellationRequested)
                    _logger.LogWarning("MediaOperationDrainCancelled");
                else
                    _logger.LogWarning("MediaOperationDrainTimedOut");
            }

            try
            {
                Receipt(ShutdownReceiptPhase.MediaJoin,
                    ShutdownReceiptStatus.Started, Stopwatch.GetTimestamp());
                observation = await _mediaDrainObserver
                    .DrainObservedAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                RecordFailure(
                    DesktopLifecyclePhases.Shutdown,
                    "desktop.shutdown.media_drain_failed",
                    exception);
                _logger.LogError(exception, "MediaOperationDrainFailed");
                return false;
            }
            if (observation.CleanlyDrained)
                return true;
        }

        if (stopFailure is not null
            || observation.CancellationCallbackFailure is not null)
        {
            Exception failure = stopFailure
                ?? observation.CancellationCallbackFailure!;
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.media_cancel_failed",
                failure);
            _logger.LogError(
                failure,
                "MediaOperationDrainCancellationFailed");
        }
        else if (observation.WaitCancellationFailure is not null)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.media_drain_blocked",
                observation.WaitCancellationFailure);
            _logger.LogWarning("MediaOperationDrainBlocked");
        }
        else
        {
            MediaOperationDrainException incomplete =
                new(observation);
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.media_drain_blocked",
                incomplete);
            _logger.LogError(
                incomplete,
                "MediaOperationDrainBlocked ActiveLeaseCount={ActiveLeaseCount}",
                observation.ActiveLeaseCount);
        }

        return false;
    }

    private async Task<ActivityPageCloseObservation?>
        CloseActivityPageAsync(
            CancellationToken cancellationToken,
            string logEvent)
    {
        if (_activityPage is null)
        {
            return null;
        }

        try
        {
            ActivityPageCloseObservation observation =
                await _activityPage.CloseForShutdownAsync(
                    cancellationToken);
            if (observation.Confirmed)
            {
                return observation;
            }

            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.activity_close_unconfirmed",
                new InvalidOperationException(
                    observation.Code
                    + ": "
                    + string.Join(
                        ",",
                        observation.UnconfirmedResources)));
            _logger.LogWarning(
                "{LogEvent} Code={Code} Resources={Resources}",
                logEvent,
                observation.Code,
                observation.UnconfirmedResources);
            return observation;
        }
        catch (Exception exception)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.activity_close_failed",
                exception);
            _logger.LogError(exception, logEvent);
            return new ActivityPageCloseObservation(
                Confirmed: false,
                ActivityPageCloseCode.HistoryCloseFailed,
                UnconfirmedResources: ["activity-page"],
                FirstFailureCode:
                    ActivityPageCloseCode.HistoryCloseFailed);
        }
    }

    private async Task<bool> CloseStorageUsagePageAsync(
        string failureCode,
        string logEvent)
    {
        if (_storageUsagePage is null)
            return true;

        try
        {
            Exception? failure =
                await _storageUsagePage.CloseForShutdownAsync();
            if (failure is null)
                return true;

            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                failureCode,
                failure);
            _logger.LogError(failure, logEvent);
            return false;
        }
        catch (Exception exception)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                failureCode,
                exception);
            _logger.LogError(exception, logEvent);
            return false;
        }
    }

    private void SealAudioTransport()
    {
        if (_audioTransport is null)
        {
            return;
        }
        try
        {
            _audioTransport.SealForShutdown();
        }
        catch (Exception exception)
        {
            _maintenanceSealFailure ??= exception;
        }
    }

    private Task GetAudioHubCloseTask()
    {
        lock (_sync)
        {
            if (_audioHubCloseTask is { IsCompleted: true } completed
                && (completed.IsFaulted || completed.IsCanceled))
            {
                // A timeout only cancels the outer wait. An incomplete attempt
                // stays cached; only an observed terminal failure/cancel lets
                // a later independent stop call try the retained Hub again.
                _audioHubCloseTask = null;
            }
            if (_audioHubCloseTask is null)
            {
                try
                {
                    _audioHubCloseTask = _audioSessions!
                        .CloseForShutdownAsync(CancellationToken.None);
                }
                catch (Exception exception)
                {
                    _audioHubCloseTask = Task.FromException(exception);
                }
            }
            return _audioHubCloseTask;
        }
    }

    private async Task<bool> CloseAudioTransportAsync(
        CancellationToken cancellationToken)
    {
        if (_audioTransport is null)
        {
            return true;
        }

        try
        {
            Exception? failure = await _audioTransport
                .CloseForShutdownAsync(cancellationToken);
            if (failure is null)
            {
                return true;
            }
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.audio_transport_failed",
                failure);
            _logger.LogError(
                failure,
                "AudioTransportShutdownFailed");
            return false;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.audio_transport_timed_out");
            _logger.LogWarning("AudioTransportShutdownTimedOut");
            return false;
        }
        catch (Exception exception)
        {
            RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown.audio_transport_failed",
                exception);
            _logger.LogError(
                exception,
                "AudioTransportShutdownFailed");
            return false;
        }
    }

    private void RecordFailure(
        string phase,
        string code,
        Exception? exception = null)
    {
        lock (_failureSync)
        {
            _failures.Add(new DesktopLifecycleFailure(
                phase,
                code,
                exception?.GetType().FullName,
                exception?.HResult,
                Cleanup: true,
                AttributionKnown: true));
        }
    }

    private sealed class NoopComicReaderShutdown : IComicReaderShutdown
    {
        public static NoopComicReaderShutdown Instance { get; } = new();

        public Task<bool> CloseForShutdownAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(true);
        }
    }
}
