using TraceFold.Media.Application.Comics;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;

namespace TraceFold.Media.Desktop.Services;

public enum ComicReaderWriteRole
{
    Inspector,
    Reader,
    Editor
}

public sealed class ComicReaderWriteOwnershipConflictException(
    Guid assetId,
    ComicReaderWriteRole role) : InvalidOperationException(
        $"Comic write ownership is unavailable for {assetId:D} ({role}).")
{
    public Guid AssetId { get; } = assetId;
    public ComicReaderWriteRole Role { get; } = role;
}

public interface IComicReaderWriteAdmission
{
    bool IsSealedForHostStop { get; }

    ValueTask<IAsyncDisposable> BeginWriteAsync(
        Guid assetId,
        ComicReaderWriteRole role,
        CancellationToken cancellationToken);

    ValueTask<IAsyncDisposable> AcquireEditorAsync(
        Guid assetId,
        CancellationToken cancellationToken);

    void SealForHostStop();
}

/// <summary>
/// Host-local coordination for the one independent comic window allowed per
/// comic. Inspector writes are blocked while that comic has a reading/editor
/// owner, and window startup waits for already-admitted inspector writes.
/// </summary>
public sealed class ComicReaderWriteAdmission : IComicReaderWriteAdmission
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, AssetWrites> _assets = [];
    private bool _sealedForHostStop;

    public bool IsSealedForHostStop
    {
        get
        {
            lock (_sync)
            {
                return _sealedForHostStop;
            }
        }
    }

    public ValueTask<IAsyncDisposable> BeginWriteAsync(
        Guid assetId,
        ComicReaderWriteRole role,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_sealedForHostStop)
            {
                throw new ComicReaderWriteOwnershipConflictException(
                    assetId,
                    role);
            }

            AssetWrites state = State(assetId);
            if (role != ComicReaderWriteRole.Inspector)
            {
                if (state.EditorOwnership is null
                    || state.EditorClosing)
                {
                    throw new ComicReaderWriteOwnershipConflictException(
                        assetId,
                        role);
                }

                if (state.EditorWrites++ == 0)
                {
                    state.EditorDrained = new(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            else
            {
                if (state.EditorPending
                    || state.EditorOwnership is not null)
                {
                    throw new ComicReaderWriteOwnershipConflictException(
                        assetId,
                        role);
                }

                if (state.InspectorWrites++ == 0)
                {
                    state.InspectorDrained = new(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }

        return new ValueTask<IAsyncDisposable>(
            new WriteLease(this, assetId, role));
    }

    public async ValueTask<IAsyncDisposable> AcquireEditorAsync(
        Guid assetId,
        CancellationToken cancellationToken)
    {
        Task inspectorDrained;
        AssetWrites state;
        lock (_sync)
        {
            if (_sealedForHostStop)
            {
                throw new ComicReaderWriteOwnershipConflictException(
                    assetId,
                    ComicReaderWriteRole.Editor);
            }

            state = State(assetId);
            if (state.EditorPending || state.EditorOwnership is not null)
            {
                throw new ComicReaderWriteOwnershipConflictException(
                    assetId,
                    ComicReaderWriteRole.Editor);
            }

            state.EditorPending = true;
            inspectorDrained = state.InspectorWrites == 0
                ? Task.CompletedTask
                : state.InspectorDrained!.Task;
        }

        try
        {
            await inspectorDrained.WaitAsync(cancellationToken);
        }
        catch
        {
            lock (_sync)
            {
                state.EditorPending = false;
            }

            throw;
        }

        lock (_sync)
        {
            if (_sealedForHostStop || state.InspectorWrites != 0)
            {
                state.EditorPending = false;
                throw new ComicReaderWriteOwnershipConflictException(
                    assetId,
                    ComicReaderWriteRole.Editor);
            }

            state.EditorPending = false;
            state.EditorClosing = false;
            state.EditorDrained = new(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var ownership = new EditorOwnership(this, assetId, state);
            state.EditorOwnership = ownership;
            return ownership;
        }
    }

    public void SealForHostStop()
    {
        lock (_sync)
        {
            _sealedForHostStop = true;
        }
    }

    private AssetWrites State(Guid assetId)
    {
        if (!_assets.TryGetValue(assetId, out AssetWrites? state))
        {
            state = new();
            _assets.Add(assetId, state);
        }

        return state;
    }

    private void ReleaseWrite(
        Guid assetId,
        ComicReaderWriteRole role)
    {
        TaskCompletionSource? released = null;
        TaskCompletionSource? editorReleased = null;
        lock (_sync)
        {
            if (!_assets.TryGetValue(assetId, out AssetWrites? state))
            {
                return;
            }

            if (role != ComicReaderWriteRole.Inspector)
            {
                if (state.EditorWrites <= 0)
                {
                    throw new InvalidOperationException(
                        "The editor write count is already zero.");
                }

                state.EditorWrites--;
                if (state.EditorWrites == 0)
                {
                    editorReleased = state.EditorDrained;
                }
            }
            else
            {
                if (state.InspectorWrites <= 0)
                {
                    throw new InvalidOperationException(
                        "The inspector write count is already zero.");
                }

                state.InspectorWrites--;
                if (state.InspectorWrites == 0
                    && state.EditorPending)
                {
                    released = state.InspectorDrained;
                }
            }
        }

        released?.TrySetResult();
        editorReleased?.TrySetResult();
    }

    private async ValueTask ReleaseEditorAsync(
        Guid assetId,
        EditorOwnership ownership,
        AssetWrites state)
    {
        Task editorDrained;
        lock (_sync)
        {
            if (ownership.Released)
            {
                return;
            }

            ownership.MarkReleasing();
            editorDrained = state.EditorWrites == 0
                ? Task.CompletedTask
                : state.EditorDrained!.Task;
        }

        await editorDrained;
        lock (_sync)
        {
            if (!ReferenceEquals(state.EditorOwnership, ownership))
            {
                return;
            }

            state.EditorOwnership = null;
            ownership.MarkReleased();
        }
    }

    private sealed class AssetWrites
    {
        public int InspectorWrites;
        public int EditorWrites;
        public bool EditorPending;
        public bool EditorClosing;
        public TaskCompletionSource? InspectorDrained;
        public TaskCompletionSource? EditorDrained;
        public EditorOwnership? EditorOwnership;
    }

    private sealed class WriteLease(
        ComicReaderWriteAdmission owner,
        Guid assetId,
        ComicReaderWriteRole role) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleaseWrite(assetId, role);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class EditorOwnership(
        ComicReaderWriteAdmission owner,
        Guid assetId,
        AssetWrites state) : IAsyncDisposable
    {
        private int _releasing;
        private int _released;

        public bool Released => Volatile.Read(ref _released) != 0;

        public void MarkReleasing() =>
            Interlocked.Exchange(ref _releasing, 1);

        public void MarkReleased() =>
            Interlocked.Exchange(ref _released, 1);

        public async ValueTask DisposeAsync()
        {
            lock (owner._sync)
            {
                if (Volatile.Read(ref _released) != 0
                    || Volatile.Read(ref _releasing) != 0)
                {
                    return;
                }

                Volatile.Write(ref _releasing, 1);
                state.EditorClosing = true;
                state.EditorDrained = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            await owner.ReleaseEditorAsync(assetId, this, state);
        }
    }
}

public enum ComicEditorOpenResult
{
    Opened,
    ActivatedExisting,
    AnotherEditorOpen,
    TargetChanged,
    InvalidTarget,
    Unavailable,
    Cancelled,
    Failed,
    CleanupFailed
}

public sealed record ComicEditorTarget(
    ComicLibraryBinding Binding,
    Guid AssetId,
    ComicSourceKind SourceKind,
    Guid SourceVersionId,
    string SourceSha256)
{
    public static ComicEditorTarget Create(
        ComicLibraryBinding binding,
        Guid assetId,
        ComicSourceKind sourceKind,
        Guid sourceVersionId,
        string sourceSha256)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (assetId == Guid.Empty || sourceVersionId == Guid.Empty)
        {
            throw new ArgumentException(
                "The comic target identity is incomplete.");
        }

        return new(
            binding,
            assetId,
            sourceKind,
            sourceVersionId,
            ComicArchiveManifest.RequireSha256(sourceSha256));
    }

    public bool Matches(ComicEditorTarget other) =>
        Binding.Matches(other.Binding)
        && AssetId == other.AssetId
        && SourceKind == other.SourceKind
        && SourceVersionId == other.SourceVersionId
        && StringComparer.Ordinal.Equals(
            SourceSha256,
            other.SourceSha256);
}

public interface IComicEditorSession
{
    Guid AssetId { get; }

    bool Matches(ComicEditorTarget target);

    Task LoadAsync(CancellationToken cancellationToken);

    ComicVolumeState? ReadingVolume => null;

    Task ConfirmWindowActivatedAsync(
        CancellationToken cancellationToken) =>
        Task.CompletedTask;

    Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken);
}

public sealed class ComicReaderEditorSession(
    ComicReaderViewModel viewModel) : IComicEditorSession
{
    internal ComicReaderViewModel ViewModel { get; } =
        viewModel ?? throw new ArgumentNullException(nameof(viewModel));

    public Guid AssetId { get; private set; }

    public bool Matches(ComicEditorTarget target) =>
        ViewModel.Binding is { } binding
        && ViewModel.Volume is { } volume
        && ViewModel.IsEditorTargetReady
        && target.Binding.Matches(binding)
        && target.AssetId == volume.AssetId
        && target.SourceKind == volume.SourceKind
        && target.SourceVersionId == volume.SourceVersionId
        && StringComparer.Ordinal.Equals(
            target.SourceSha256,
            volume.SourceManifest.SourceSha256);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (AssetId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "The editor asset id has not been assigned.");
        }

        await ViewModel.LoadAsync(AssetId, cancellationToken);
    }

    internal void Bind(Guid assetId)
    {
        if (assetId == Guid.Empty)
        {
            throw new ArgumentException(
                "A comic asset id is required.",
                nameof(assetId));
        }

        if (AssetId != Guid.Empty && AssetId != assetId)
        {
            throw new InvalidOperationException(
                "An editor session cannot change comic targets.");
        }

        AssetId = assetId;
    }

    public Task ConfirmWindowActivatedAsync(
        CancellationToken cancellationToken) =>
        ViewModel.ConfirmWindowActivatedAsync(cancellationToken);

    public ComicVolumeState? ReadingVolume =>
        ViewModel.SessionMode == ComicReaderSessionMode.Reading
            ? ViewModel.LastCommittedReadingVolume
            : null;

    public Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken) =>
        ViewModel.CloseForShutdownAsync(cancellationToken);
}

public interface IComicEditorViewModelFactory
{
    IComicEditorSession CreateEditor();

    IComicEditorSession CreateEditor(
        ComicReaderSessionMode sessionMode) =>
        CreateEditor();
}

public sealed class ComicReaderEditorViewModelFactory(
    IUiStringProvider strings,
    IComicReadingServiceFactory factory,
    IUiWriteGate uiWrites,
    IComicReaderWriteAdmission writeAdmission)
    : IComicEditorViewModelFactory
{
    public IComicEditorSession CreateEditor() =>
        CreateEditor(ComicReaderSessionMode.Editor);

    public IComicEditorSession CreateEditor(
        ComicReaderSessionMode sessionMode) =>
        new ComicReaderEditorSession(
            new ComicReaderViewModel(
                strings,
                factory,
                uiWrites,
                writeAdmission: writeAdmission,
                sessionMode: sessionMode));
}

public interface IComicEditorWindow
{
    /// <summary>
    /// True after the native window raises Closed, independent of cleanup.
    /// </summary>
    bool IsClosed { get; }

    bool IsCloseRequested => false;

    void InitializePresentation();

    void Activate();

    Task<bool> WaitForActivatedAsync(
        CancellationToken cancellationToken) =>
        Task.FromResult(true);

    /// <summary>
    /// Closes the native window once and completes only after presentation
    /// cleanup is confirmed. If cleanup is incomplete after Closed, later
    /// calls retry only the unfinished cleanup without closing again.
    /// </summary>
    Task CloseAfterOwnerApprovedAsync();
}

public interface IComicEditorWindowFactory
{
    IComicEditorWindow Create(
        IComicEditorSession session,
        string displayName,
        Func<Task<bool>> requestClose);
}

public sealed class ComicEditorWindowFactory(
    IUiStringProvider strings,
    UiPreferencesRuntime preferences,
    IOwnedValidationChildMarkerSource? ownedValidationChildMarkerSource = null)
    : IComicEditorWindowFactory
{
    public IComicEditorWindow Create(
        IComicEditorSession session,
        string displayName,
        Func<Task<bool>> requestClose)
    {
        if (session is not ComicReaderEditorSession editor)
        {
            throw new ArgumentException(
                "The production comic window requires a comic reader session.",
                nameof(session));
        }

        bool showPointerCheckHud =
            ownedValidationChildMarkerSource is not null
            && StringComparer.Ordinal.Equals(
                Environment.GetEnvironmentVariable(
                    "TRACEFOLD_COMIC_POINTER_CHECK"),
                "1");
        return new ComicEditorWindow(
            editor.ViewModel,
            displayName,
            strings,
            preferences,
            requestClose,
            showPointerCheckHud,
            editor.ViewModel.SessionMode,
            editor.ViewModel.StopAcceptingReadingPresentations);
    }
}

public sealed class ComicEditorWindowCoordinator(
    IUiDispatcher dispatcher,
    IComicReaderWriteAdmission writeAdmission,
    IComicEditorViewModelFactory viewModels,
    IComicEditorWindowFactory windows,
    ComicReaderViewModel inspectorReader,
    LibraryInspectorViewModel? libraryInspector = null)
    : IAsyncDisposable, IComicReadingWindowRoute
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private ActiveEditor? _active;
    private int _accepting = 1;

    public event Action? ReadingProgressCommitted;

    public Task<ComicEditorOpenResult> OpenAsync(
        ComicEditorTarget target,
        string displayName,
        CancellationToken cancellationToken) =>
        OpenAsync(
            target,
            displayName,
            ComicReaderSessionMode.Editor,
            requireValidReadingProgress: false,
            minimumProgressVersion: null,
            requiredPageAtSameVersion: null,
            cancellationToken: cancellationToken);

    public Task<ComicEditorOpenResult> OpenReaderAsync(
        ComicEditorTarget target,
        string displayName,
        CancellationToken cancellationToken) =>
        OpenAsync(
            target,
            displayName,
            ComicReaderSessionMode.Reading,
            requireValidReadingProgress: false,
            minimumProgressVersion: null,
            requiredPageAtSameVersion: null,
            cancellationToken: cancellationToken);

    public Task<ComicEditorOpenResult> OpenFromProgressAsync(
        ComicEditorTarget target,
        string displayName,
        long minimumProgressVersion,
        Guid expectedPageId,
        CancellationToken cancellationToken) =>
        OpenAsync(
            target,
            displayName,
            ComicReaderSessionMode.Reading,
            requireValidReadingProgress: true,
            minimumProgressVersion: minimumProgressVersion,
            requiredPageAtSameVersion: expectedPageId,
            cancellationToken: cancellationToken);

    private async Task<ComicEditorOpenResult> OpenAsync(
        ComicEditorTarget target,
        string displayName,
        ComicReaderSessionMode sessionMode,
        bool requireValidReadingProgress,
        long? minimumProgressVersion,
        Guid? requiredPageAtSameVersion,
        CancellationToken cancellationToken)
    {
        if (target is null || target.AssetId == Guid.Empty)
        {
            return ComicEditorOpenResult.InvalidTarget;
        }

        if (Volatile.Read(ref _accepting) == 0)
        {
            return ComicEditorOpenResult.Unavailable;
        }

        ComicEditorOpenResult result = ComicEditorOpenResult.Failed;
        try
        {
            await dispatcher.InvokeAsync(async () =>
            {
                result = await OpenCoreAsync(
                    target,
                    displayName,
                    sessionMode,
                    requireValidReadingProgress,
                    minimumProgressVersion,
                    requiredPageAtSameVersion,
                    cancellationToken);
            });
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return ComicEditorOpenResult.Unavailable;
        }
        catch (OperationCanceledException)
        {
            return ComicEditorOpenResult.Cancelled;
        }
        catch
        {
            return ComicEditorOpenResult.Failed;
        }

        return result;
    }

    public async Task<bool> CloseAllForShutdownAsync(
        CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _accepting, 0);
        writeAdmission.SealForHostStop();
        try
        {
            _shutdown.Cancel();
        }
        catch
        {
            // Cancellation callbacks are not part of editor ownership.
        }

        bool closed = false;
        try
        {
            await dispatcher.InvokeAsync(async () =>
            {
                closed = await CloseAllOnUiThreadAsync(cancellationToken);
            });
        }
        catch
        {
            return false;
        }

        return closed;
    }

    public async ValueTask DisposeAsync()
    {
        bool closed = await CloseAllForShutdownAsync(
            CancellationToken.None);
        if (closed)
        {
            _shutdown.Dispose();
        }
    }

    private async Task<ComicEditorOpenResult> OpenCoreAsync(
        ComicEditorTarget target,
        string displayName,
        ComicReaderSessionMode sessionMode,
        bool requireValidReadingProgress,
        long? minimumProgressVersion,
        Guid? requiredPageAtSameVersion,
        CancellationToken callerToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            callerToken,
            _shutdown.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            if (Volatile.Read(ref _accepting) == 0
                || _shutdown.IsCancellationRequested)
            {
                return ComicEditorOpenResult.Unavailable;
            }

            if (_active is not null)
            {
                if (_active.Window is null || _active.Window.IsClosed)
                {
                    bool finalized = await CloseActiveOnUiThreadAsync(
                        _active,
                        CancellationToken.None,
                        refreshInspector: false,
                        closeWindow: true);
                    if (!finalized)
                    {
                        return ComicEditorOpenResult.CleanupFailed;
                    }
                }
            }

            if (_active is not null)
            {
                if (_active.Target.AssetId != target.AssetId)
                {
                    return ComicEditorOpenResult.AnotherEditorOpen;
                }

                if (_active.SessionMode != sessionMode)
                {
                    return ComicEditorOpenResult.AnotherEditorOpen;
                }

                if (!_active.Target.Matches(target))
                {
                    return ComicEditorOpenResult.TargetChanged;
                }

                if (_active.Window is null)
                {
                    return ComicEditorOpenResult.CleanupFailed;
                }

                if (_active.Session is null
                    || !_active.Session.Matches(_active.Target))
                {
                    return ComicEditorOpenResult.TargetChanged;
                }

                if (requireValidReadingProgress
                    && (_active.Window.IsCloseRequested
                        || linked.IsCancellationRequested))
                {
                    return ComicEditorOpenResult.Cancelled;
                }

                if (requireValidReadingProgress
                    && !HasCurrentInProgressReading(
                        _active.Session,
                        minimumProgressVersion,
                        requiredPageAtSameVersion))
                {
                    return ComicEditorOpenResult.TargetChanged;
                }

                _active.Window.Activate();
                return ComicEditorOpenResult.ActivatedExisting;
            }

            IAsyncDisposable ownership;
            try
            {
                ownership = await writeAdmission.AcquireEditorAsync(
                    target.AssetId,
                    linked.Token);
            }
            catch (OperationCanceledException)
            {
                return ComicEditorOpenResult.Cancelled;
            }
            catch (ComicReaderWriteOwnershipConflictException)
            {
                return ComicEditorOpenResult.Unavailable;
            }

            IComicEditorSession? session = null;
            ActiveEditor? active = null;
            bool windowCreated = false;
            try
            {
                session = viewModels.CreateEditor(sessionMode);
                if (session is ComicReaderEditorSession concrete)
                {
                    concrete.Bind(target.AssetId);
                }

                await session.LoadAsync(linked.Token);
                if (linked.IsCancellationRequested)
                {
                    bool closed = await CloseUncreatedEditorAsync(
                        session,
                        ownership,
                        CancellationToken.None,
                        sessionMode,
                        target);
                    return closed
                        ? ComicEditorOpenResult.Cancelled
                        : ComicEditorOpenResult.CleanupFailed;
                }

                if (!session.Matches(target))
                {
                    bool closed = await CloseUncreatedEditorAsync(
                        session,
                        ownership,
                        CancellationToken.None,
                        sessionMode,
                        target);
                    return closed
                        ? ComicEditorOpenResult.TargetChanged
                        : ComicEditorOpenResult.CleanupFailed;
                }

                if (requireValidReadingProgress
                    && !HasCurrentInProgressReading(
                        session,
                        minimumProgressVersion,
                        requiredPageAtSameVersion))
                {
                    bool closed = await CloseUncreatedEditorAsync(
                        session,
                        ownership,
                        CancellationToken.None,
                        sessionMode,
                        target);
                    return closed
                        ? ComicEditorOpenResult.TargetChanged
                        : ComicEditorOpenResult.CleanupFailed;
                }

                active = new ActiveEditor(
                    target,
                    sessionMode,
                    session,
                    ownership);
                active.Window = windows.Create(
                    session,
                    displayName,
                    () => RequestCloseAsync(active));
                windowCreated = true;
                _active = active;
                active.Window.InitializePresentation();
                active.Window.Activate();
                bool activated;
                try
                {
                    activated = await active.Window.WaitForActivatedAsync(
                        linked.Token);
                }
                catch (OperationCanceledException)
                    when (linked.IsCancellationRequested)
                {
                    bool closed = await CloseActiveOnUiThreadAsync(
                        active,
                        CancellationToken.None,
                        refreshInspector: false,
                        closeWindow: true);
                    return closed
                        ? callerToken.IsCancellationRequested
                            ? ComicEditorOpenResult.Cancelled
                            : ComicEditorOpenResult.Unavailable
                        : ComicEditorOpenResult.CleanupFailed;
                }
                if (!activated
                    || active.Window.IsCloseRequested
                    || linked.IsCancellationRequested)
                {
                    ComicEditorOpenResult stoppedResult =
                        active.Window.IsCloseRequested
                            ? ComicEditorOpenResult.Cancelled
                            : linked.IsCancellationRequested
                                ? callerToken.IsCancellationRequested
                                    ? ComicEditorOpenResult.Cancelled
                                    : ComicEditorOpenResult.Unavailable
                                : ComicEditorOpenResult.Failed;
                    bool closed = await CloseActiveOnUiThreadAsync(
                        active,
                        CancellationToken.None,
                        refreshInspector: false,
                        closeWindow: true);
                    return closed
                        ? stoppedResult
                        : ComicEditorOpenResult.CleanupFailed;
                }

                await session.ConfirmWindowActivatedAsync(linked.Token);
                return ComicEditorOpenResult.Opened;
            }
            catch
            {
                if (active is not null && windowCreated)
                {
                    bool closed = await CloseActiveOnUiThreadAsync(
                        active,
                        CancellationToken.None,
                        refreshInspector: false,
                        closeWindow: true);
                    return closed
                        ? ComicEditorOpenResult.Failed
                        : ComicEditorOpenResult.CleanupFailed;
                }

                if (session is not null)
                {
                    bool closed = await CloseUncreatedEditorAsync(
                        session,
                        ownership,
                        CancellationToken.None,
                        sessionMode,
                        target);
                    return closed
                        ? ComicEditorOpenResult.Failed
                        : ComicEditorOpenResult.CleanupFailed;
                }
                else
                {
                    try
                    {
                        await ownership.DisposeAsync();
                    }
                    catch
                    {
                        _active = new ActiveEditor(
                            target,
                            sessionMode,
                            session: null,
                            ownership: ownership);
                        return ComicEditorOpenResult.CleanupFailed;
                    }
                }

                return ComicEditorOpenResult.Failed;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool HasCurrentInProgressReading(
        IComicEditorSession session,
        long? minimumProgressVersion,
        Guid? requiredPageAtSameVersion) =>
        session is ComicReaderEditorSession editor
        && editor.ViewModel.SessionMode == ComicReaderSessionMode.Reading
        && editor.ViewModel.Volume is
        {
            Status: ComicVolumeStatus.Active,
            Progress.CurrentPageId: Guid currentPageId
        } volume
        && !volume.Progress.IsCompleted
        && volume.DisplayPageIds.Contains(currentPageId)
        && (minimumProgressVersion is not long minimum
            || volume.Progress.Version > minimum
            || volume.Progress.Version == minimum
                && currentPageId == requiredPageAtSameVersion)
        && editor.ViewModel.HasActiveReadingSessionFor(volume.AssetId);

    private async Task<bool> CloseUncreatedEditorAsync(
        IComicEditorSession session,
        IAsyncDisposable ownership,
        CancellationToken cancellationToken,
        ComicReaderSessionMode sessionMode,
        ComicEditorTarget target)
    {
        bool sessionClosed;
        try
        {
            sessionClosed = await session.CloseForShutdownAsync(
                cancellationToken);
        }
        catch
        {
            _active = new ActiveEditor(
                target,
                sessionMode,
                session,
                ownership);
            return false;
        }

        if (!sessionClosed)
        {
            _active = new ActiveEditor(
                target,
                sessionMode,
                session,
                ownership);
            return false;
        }

        try
        {
            await ownership.DisposeAsync();
            return true;
        }
        catch
        {
            _active = new ActiveEditor(
                target,
                sessionMode,
                session,
                ownership);
            return false;
        }
    }

    private async Task<bool> RequestCloseAsync(ActiveEditor active)
    {
        bool closed = false;
        try
        {
            await dispatcher.InvokeAsync(async () =>
            {
                await _gate.WaitAsync();
                try
                {
                    closed = await CloseActiveOnUiThreadAsync(
                        active,
                        CancellationToken.None,
                        refreshInspector:
                            active.SessionMode
                            == ComicReaderSessionMode.Editor,
                        closeWindow: true,
                        notifyReadingProgressCommitted: true);
                }
                finally
                {
                    _gate.Release();
                }
            });
        }
        catch
        {
            return false;
        }

        return closed;
    }

    private async Task<bool> CloseAllOnUiThreadAsync(
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_active is null)
            {
                return true;
            }

            return await CloseActiveOnUiThreadAsync(
                _active,
                cancellationToken,
                refreshInspector: false,
                closeWindow: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> CloseActiveOnUiThreadAsync(
        ActiveEditor active,
        CancellationToken cancellationToken,
        bool refreshInspector,
        bool closeWindow,
        bool notifyReadingProgressCommitted = false)
    {
        if (!ReferenceEquals(_active, active))
        {
            return true;
        }

        ComicVolumeState? completedReadingVolume = null;
        if (active.Session is not null)
        {
            bool sessionClosed;
            try
            {
                sessionClosed = await active.Session.CloseForShutdownAsync(
                    cancellationToken);
            }
            catch
            {
                return false;
            }

            if (!sessionClosed)
            {
                return false;
            }

            completedReadingVolume = active.Session.ReadingVolume;
        }

        if (refreshInspector
            && inspectorReader.AssetId == active.Target.AssetId
            && (libraryInspector is null
                || libraryInspector.IsCurrentSelectionForAsset(
                    active.Target.AssetId)))
        {
            long? selectionGeneration =
                libraryInspector?.CurrentSelectionGeneration;
            try
            {
                await inspectorReader.LoadAsync(
                    active.Target.AssetId,
                    cancellationToken,
                    () =>
                        inspectorReader.AssetId
                            == active.Target.AssetId
                        && (libraryInspector is null
                            || libraryInspector
                                .IsCurrentSelectionForAsset(
                                    active.Target.AssetId)
                            && selectionGeneration
                                == libraryInspector
                                    .CurrentSelectionGeneration));
            }
            catch
            {
                return false;
            }
        }

        if (closeWindow && active.Window is not null)
        {
            try
            {
                await active.Window.CloseAfterOwnerApprovedAsync();
            }
            catch
            {
                return false;
            }
        }

        try
        {
            await active.Ownership.DisposeAsync();
        }
        catch
        {
            return false;
        }

        _active = null;
        if (completedReadingVolume is not null)
        {
            try
            {
                libraryInspector?.ApplyCompletedReadingProgress(
                    active.Target,
                    completedReadingVolume);
            }
            catch
            {
                // The confirmed close and ownership release remain complete.
                // A stale preview must not turn successful cleanup into a
                // retained-window failure or overwrite newer selection state.
            }

            if (notifyReadingProgressCommitted)
            {
                try
                {
                    ReadingProgressCommitted?.Invoke();
                }
                catch
                {
                    // Closing and ownership release are already complete.
                }
            }
        }

        return true;
    }

    private sealed class ActiveEditor(
        ComicEditorTarget target,
        ComicReaderSessionMode sessionMode,
        IComicEditorSession? session,
        IAsyncDisposable ownership)
    {
        public ComicEditorTarget Target { get; } = target;
        public ComicReaderSessionMode SessionMode { get; } = sessionMode;
        public IComicEditorSession? Session { get; } = session;
        public IAsyncDisposable Ownership { get; } = ownership;
        public IComicEditorWindow? Window { get; set; }
    }
}

/// <summary>
/// Closes editor windows before the inspector reader during normal app
/// shutdown. A failed editor cleanup remains owned and prevents host stop.
/// </summary>
public sealed class CompositeComicReaderShutdown(
    ComicReaderViewModel inspectorReader,
    ComicEditorWindowCoordinator editorWindows) : IComicReaderShutdown
{
    public async Task<bool> CloseForShutdownAsync(
        CancellationToken cancellationToken)
    {
        bool editorsClosed = false;
        bool inspectorClosed = false;
        Exception? firstFailure = null;

        try
        {
            editorsClosed = await editorWindows.CloseAllForShutdownAsync(
                cancellationToken);
        }
        catch (Exception exception)
        {
            firstFailure = exception;
        }

        try
        {
            inspectorClosed = await inspectorReader.CloseForShutdownAsync(
                cancellationToken);
        }
        catch (Exception exception)
        {
            firstFailure ??= exception;
        }

        if (firstFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(firstFailure)
                .Throw();
        }

        return editorsClosed && inspectorClosed;
    }
}
