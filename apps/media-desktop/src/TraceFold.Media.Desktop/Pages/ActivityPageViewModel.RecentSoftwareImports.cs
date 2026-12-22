using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Pages;

public sealed record RecentSoftwareImportRowViewModel(
    RecentSoftwareImportRow Source,
    string OperationText,
    string CreatedText,
    string NameText,
    string StatusText,
    string SourceCleanupText,
    string? ErrorCode,
    string? ObservationText,
    string AccessibleName,
    Guid? NavigableLibraryAssetId,
    string OpenLibraryLabel,
    string OpenLibraryAccessibleName)
{
    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorCode)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility ObservationVisibility =>
        string.IsNullOrWhiteSpace(ObservationText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public bool CanOpenInLibrary =>
        NavigableLibraryAssetId is Guid assetId
        && assetId != Guid.Empty;

    public Visibility OpenLibraryVisibility =>
        CanOpenInLibrary ? Visibility.Visible : Visibility.Collapsed;
}

public sealed partial class ActivityPageViewModel
{
    private readonly IRecentSoftwareImportService? _softwareImports;
    private readonly IRecentSoftwareImportLookupService?
        _softwareImportLookup;
    private readonly ISoftwareImportNavigationAdapter?
        _softwareImportNavigation;
    private readonly Dictionary<long, TaskCompletionSource>
        _softwareImportCompletions = [];
    private readonly Dictionary<long, TaskCompletionSource>
        _softwareImportNavigationCompletions = [];
    private CancellationTokenSource? _softwareImportOperation;
    private CancellationTokenSource? _softwareImportNavigationOperation;
    private RecentSoftwareImportPageCursor? _softwareImportNextCursor;
    private long _softwareImportGeneration;
    private long _softwareImportLookupInputRevision;
    private bool _softwareImportNavigationFromLookup;
    private long _softwareImportNavigationGeneration;

    public ObservableCollection<RecentSoftwareImportRowViewModel>
        SoftwareImportRows { get; } = [];

    public ObservableCollection<RecentSoftwareImportRowViewModel>
        SoftwareImportLookupRows { get; } = [];

    public string SoftwareImportsHeading { get; }

    public string SoftwareImportsDescription { get; }

    public string SoftwareImportsRefreshLabel { get; }

    public string SoftwareImportsLoadMoreLabel { get; }

    public string SoftwareImportsEmptyText { get; }

    public string SoftwareImportLookupLabel { get; }

    public string SoftwareImportLookupPlaceholder { get; }

    public string SoftwareImportLookupActionLabel { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LookupSoftwareImportCommand))]
    public partial string SoftwareImportLookupIdText { get; set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportLookupStatusVisibility))]
    public partial string SoftwareImportLookupStatusMessage
    {
        get;
        private set;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportLookupResultsVisibility))]
    public partial bool HasSoftwareImportLookupResult { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsStatusVisibility))]
    public partial string SoftwareImportsStatusMessage
    {
        get;
        private set;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsCoverageVisibility))]
    public partial string SoftwareImportsCoverageText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderSoftwareImportsCommand))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsResultsVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsLoadMoreVisibility))]
    public partial bool HasSoftwareImportsSnapshot { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsCoverageVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderSoftwareImportsCommand))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsLoadMoreVisibility))]
    public partial bool HasMoreSoftwareImports { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LookupSoftwareImportCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderSoftwareImportsCommand))]
    public partial bool IsSoftwareImportsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsResultsVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsEmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportLookupResultsVisibility))]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderSoftwareImportsCommand))]
    [NotifyPropertyChangedFor(nameof(SoftwareImportsLoadMoreVisibility))]
    public partial bool IsSoftwareImportsUnavailable { get; private set; }

    public bool CanRefreshSoftwareImports =>
        _softwareImports is not null
        && !IsSoftwareImportsBusy
        && Volatile.Read(ref _closing) == 0
        && Volatile.Read(ref _activityPageActive) != 0
        && string.Equals(
            _shell.SelectedPageKey,
            "activity",
            StringComparison.Ordinal);

    public bool CanLookupSoftwareImport =>
        _softwareImportLookup is not null
        && !IsSoftwareImportsBusy
        && Volatile.Read(ref _closing) == 0
        && Volatile.Read(ref _activityPageActive) != 0
        && string.Equals(
            _shell.SelectedPageKey,
            "activity",
            StringComparison.Ordinal);

    public bool CanLoadOlderSoftwareImports =>
        _softwareImports is IRecentSoftwareImportPageService
        && HasSoftwareImportsSnapshot
        && HasMoreSoftwareImports
        && _softwareImportNextCursor is not null
        && !IsSoftwareImportsBusy
        && Volatile.Read(ref _closing) == 0
        && Volatile.Read(ref _activityPageActive) != 0
        && string.Equals(
            _shell.SelectedPageKey,
            "activity",
            StringComparison.Ordinal);

    public Visibility SoftwareImportsStatusVisibility =>
        string.IsNullOrWhiteSpace(SoftwareImportsStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility SoftwareImportsResultsVisibility =>
        HasSoftwareImportsSnapshot
        && !IsSoftwareImportsUnavailable
        && SoftwareImportRows.Count != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportsCoverageVisibility =>
        HasSoftwareImportsSnapshot
        && !IsSoftwareImportsUnavailable
        && !string.IsNullOrWhiteSpace(SoftwareImportsCoverageText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportsLoadMoreVisibility =>
        _softwareImports is IRecentSoftwareImportPageService
        && HasSoftwareImportsSnapshot
        && HasMoreSoftwareImports
        && _softwareImportNextCursor is not null
        && !IsSoftwareImportsUnavailable
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportsEmptyVisibility =>
        HasSoftwareImportsSnapshot
        && !IsSoftwareImportsUnavailable
        && SoftwareImportRows.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility SoftwareImportLookupStatusVisibility =>
        string.IsNullOrWhiteSpace(SoftwareImportLookupStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility SoftwareImportLookupResultsVisibility =>
        HasSoftwareImportLookupResult
        && !IsSoftwareImportsUnavailable
        && SoftwareImportLookupRows.Count != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public async Task OpenSoftwareImportInLibraryAsync(
        RecentSoftwareImportRowViewModel? row,
        CancellationToken cancellationToken)
    {
        if (row?.CanOpenInLibrary != true
            || row.Source.ImportOperationId is not Guid importOperationId
            || importOperationId == Guid.Empty
            || row.NavigableLibraryAssetId is not Guid assetId
            || assetId == Guid.Empty
            || _softwareImportNavigation is not
                ISoftwareImportNavigationAdapter navigation)
        {
            return;
        }

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginSoftwareImportNavigationOperation(
                row,
                cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        CancellationTokenSource navigationIntent =
            BeginActivityNavigationIntent(operation.Token);
        bool IsActionCurrent() =>
            IsSoftwareImportNavigationCurrent(generation, row)
            && IsActivityNavigationIntentCurrent(navigationIntent);
        PropertyChangedEventHandler startupStateChanged = (_, args) =>
        {
            if ((args.PropertyName is null
                    || string.Equals(
                        args.PropertyName,
                        nameof(ShellViewModel.StartupState),
                        StringComparison.Ordinal))
                && _shell.StartupState != StartupState.Ready)
            {
                CancelActivityNavigationIntent(navigationIntent);
            }
        };
        bool subscribedToStartupState = false;
        try
        {
            _shell.PropertyChanged += startupStateChanged;
            subscribedToStartupState = true;
            if (_shell.StartupState != StartupState.Ready)
            {
                CancelActivityNavigationIntent(navigationIntent);
                if (IsSoftwareImportRowCurrent(row))
                {
                    SoftwareImportsStatusMessage = _strings.Get(
                        UiTextKey
                            .ActivitySoftwareImportsUnavailableBeforeReady);
                }
                return;
            }
            if (!IsActionCurrent())
            {
                if (IsSoftwareImportRowCurrent(row))
                {
                    SoftwareImportsStatusMessage = _strings.Get(
                        UiTextKey
                            .ActivitySoftwareImportsNavigationUnavailable);
                }
                return;
            }

            SearchNavigationResult result =
                await navigation.OpenSoftwareImportAssetAsync(
                    importOperationId,
                    assetId,
                    navigationIntent.Token);
            if (!IsActionCurrent())
            {
                return;
            }
            ReportSoftwareImportNavigationResult(result);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested
                || navigationIntent.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsActionCurrent())
            {
                SoftwareImportsStatusMessage = _strings.Get(
                    UiTextKey.ActivitySoftwareImportsNavigationFailed);
            }
        }
        finally
        {
            if (subscribedToStartupState)
            {
                _shell.PropertyChanged -= startupStateChanged;
            }
            CompleteActivityNavigationIntent(navigationIntent);
            CompleteSoftwareImportNavigationOperation(
                generation,
                operation);
        }
    }

    [RelayCommand(CanExecute = nameof(CanLookupSoftwareImport))]
    private async Task LookupSoftwareImportAsync(
        CancellationToken cancellationToken)
    {
        IRecentSoftwareImportLookupService? service =
            _softwareImportLookup;
        if (service is null || !CanLookupSoftwareImport)
            return;
        long revision = Volatile.Read(ref _softwareImportLookupInputRevision);
        string requestedText =
            (SoftwareImportLookupIdText ?? string.Empty).Trim();
        if (!Guid.TryParse(requestedText, out Guid importOperationId)
            || importOperationId == Guid.Empty)
        {
            ClearSoftwareImportLookup(
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportLookupInvalid));
            return;
        }

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginSoftwareImportOperation(cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        bool TryContinueLookup()
        {
            if (!IsSoftwareImportsCurrent(generation)
                || revision != Volatile.Read(ref _softwareImportLookupInputRevision))
            {
                return false;
            }
            if (operation.IsCancellationRequested)
            {
                ClearSoftwareImportLookup(_strings.Get(
                    UiTextKey.ActivitySoftwareImportLookupPrompt));
                return false;
            }
            if (_shell.StartupState != StartupState.Ready)
            {
                ClearSoftwareImportLookup(_strings.Get(
                    UiTextKey.ActivitySoftwareImportLookupUnavailableBeforeReady));
                return false;
            }
            return true;
        }

        try
        {
            if (!TryContinueLookup())
                return;
            ClearSoftwareImportLookup(_strings.Get(
                UiTextKey.ActivitySoftwareImportLookupLoading));
            RecentSoftwareImportRow? row =
                await service.ReadByOperationIdAsync(
                    importOperationId,
                    operation.Token);
            if (!TryContinueLookup())
                return;
            if (row is not null && row.ImportOperationId != importOperationId)
            {
                ClearSoftwareImportLookup(_strings.Get(
                    UiTextKey.ActivitySoftwareImportLookupFailed));
                return;
            }
            ApplySoftwareImportLookup(row);
        }
        catch (Exception)
        {
            if (TryContinueLookup())
            {
                ClearSoftwareImportLookup(_strings.Get(
                    UiTextKey.ActivitySoftwareImportLookupFailed));
            }
        }
        finally
        {
            CompleteSoftwareImportOperation(generation, operation);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshSoftwareImports))]
    private async Task RefreshSoftwareImportsAsync(
        CancellationToken cancellationToken)
    {
        IRecentSoftwareImportService? service = _softwareImports;
        if (service is null)
            return;

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginSoftwareImportOperation(cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        try
        {
            if (_shell.StartupState != StartupState.Ready)
            {
                if (IsSoftwareImportsCurrent(generation))
                {
                    ClearSoftwareImports();
                    SoftwareImportsStatusMessage = _strings.Get(
                        UiTextKey.ActivitySoftwareImportsUnavailableBeforeReady);
                }
                return;
            }

            SoftwareImportsStatusMessage = _strings.Get(
                UiTextKey.ActivitySoftwareImportsLoading);
            RecentSoftwareImportPage page;
            if (service is IRecentSoftwareImportPageService paged)
            {
                page = await paged.ReadPageAsync(
                        after: null,
                        operation.Token)
                    .ConfigureAwait(true);
            }
            else
            {
                RecentSoftwareImportSnapshot snapshot =
                    await service.ReadRecentAsync(operation.Token)
                        .ConfigureAwait(true);
                page = new RecentSoftwareImportPage(
                    snapshot.Rows,
                    snapshot.HasMore,
                    NextCursor: null);
            }
            if (!IsSoftwareImportsCurrent(generation)
                || operation.IsCancellationRequested)
            {
                return;
            }
            ApplySoftwareImports(
                page,
                requireCursorForMore:
                    service is IRecentSoftwareImportPageService);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsSoftwareImportsCurrent(generation))
                return;
            SoftwareImportsStatusMessage = _strings.Get(
                UiTextKey.ActivitySoftwareImportsFailed);
        }
        finally
        {
            CompleteSoftwareImportOperation(generation, operation);
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadOlderSoftwareImports))]
    private async Task LoadOlderSoftwareImportsAsync(
        CancellationToken cancellationToken)
    {
        if (_softwareImports is not
                IRecentSoftwareImportPageService service
            || _softwareImportNextCursor is not
                RecentSoftwareImportPageCursor after)
        {
            return;
        }

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginSoftwareImportOperation(cancellationToken);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        try
        {
            if (_shell.StartupState != StartupState.Ready)
            {
                if (IsSoftwareImportsCurrent(generation))
                {
                    SoftwareImportsStatusMessage = _strings.Get(
                        UiTextKey.ActivitySoftwareImportsUnavailableBeforeReady);
                }
                return;
            }

            SoftwareImportsStatusMessage = _strings.Get(
                UiTextKey.ActivitySoftwareImportsLoadingOlder);
            RecentSoftwareImportPage page =
                await service.ReadPageAsync(after, operation.Token)
                    .ConfigureAwait(true);
            if (!IsSoftwareImportsCurrent(generation)
                || operation.IsCancellationRequested)
            {
                return;
            }
            ApplyOlderSoftwareImports(page, after);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsSoftwareImportsCurrent(generation))
            {
                SoftwareImportsStatusMessage = _strings.Get(
                    UiTextKey.ActivitySoftwareImportsLoadOlderFailed);
            }
        }
        finally
        {
            CompleteSoftwareImportOperation(generation, operation);
        }
    }

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginSoftwareImportOperation(
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancellationTokenSource operation;
        CancellationTokenSource? previous;
        CancellationTokenSource? previousNavigation;
        long generation;
        lock (_operationSync)
        {
            if (_closing != 0
                || _softwareImports is null
                || Volatile.Read(ref _activityPageActive) == 0
                || !string.Equals(
                    _shell.SelectedPageKey,
                    "activity",
                    StringComparison.Ordinal))
            {
                return null;
            }
            operation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            generation = ++_softwareImportGeneration;
            previous = _softwareImportOperation;
            _softwareImportOperation = operation;
            previousNavigation = _softwareImportNavigationOperation;
            if (previousNavigation is not null)
            {
                _softwareImportNavigationOperation = null;
                _softwareImportNavigationGeneration++;
            }
            _softwareImportCompletions[generation] =
                new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            previous?.Cancel();
        }
        catch (Exception exception)
        {
            RecordCancellationFailure(exception);
        }
        try
        {
            previousNavigation?.Cancel();
        }
        catch (Exception exception)
        {
            RecordCancellationFailure(exception);
        }
        IsSoftwareImportsBusy = true;
        RefreshSoftwareImportsCommand.NotifyCanExecuteChanged();
        LookupSoftwareImportCommand.NotifyCanExecuteChanged();
        LoadOlderSoftwareImportsCommand.NotifyCanExecuteChanged();
        return (generation, operation);
    }

    partial void OnSoftwareImportLookupIdTextChanged(string value)
    {
        _ = value;
        Interlocked.Increment(ref _softwareImportLookupInputRevision);
        try
        {
            LookupSoftwareImportCommand.Cancel();
        }
        catch (Exception exception)
        {
            RecordCancellationFailure(exception);
        }
        CancelSoftwareImportNavigationOperation(lookupOnly: true);
        ClearSoftwareImportLookup(
            _softwareImportLookup is null
                ? _strings.Get(
                    UiTextKey.ActivitySoftwareImportsUnavailable)
                : _strings.Get(
                    UiTextKey.ActivitySoftwareImportLookupPrompt));
    }

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginSoftwareImportNavigationOperation(
            RecentSoftwareImportRowViewModel row,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancellationTokenSource operation;
        long generation;
        lock (_operationSync)
        {
            if (_closing != 0
                || _softwareImportNavigation is null
                || _softwareImportOperation is not null
                || Volatile.Read(ref _activityPageActive) == 0
                || !string.Equals(
                    _shell.SelectedPageKey,
                    "activity",
                    StringComparison.Ordinal)
                || _softwareImportNavigationOperation is not null
                || !IsDisplayedSoftwareImportRow(row))
            {
                return null;
            }
            operation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            generation = ++_softwareImportNavigationGeneration;
            _softwareImportNavigationOperation = operation;
            _softwareImportNavigationFromLookup =
                SoftwareImportLookupRows.Any(candidate => ReferenceEquals(candidate, row));
            _softwareImportNavigationCompletions[generation] =
                new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }
        return (generation, operation);
    }

    private bool IsSoftwareImportNavigationCurrent(
        long generation,
        RecentSoftwareImportRowViewModel row)
    {
        lock (_operationSync)
        {
            return _closing == 0
                && generation == _softwareImportNavigationGeneration
                && _softwareImportNavigationOperation is not null
                && Volatile.Read(ref _activityPageActive) != 0
                && string.Equals(
                    _shell.SelectedPageKey,
                    "activity",
                    StringComparison.Ordinal)
                && IsDisplayedSoftwareImportRow(row);
        }
    }

    private void CompleteSoftwareImportNavigationOperation(
        long generation,
        CancellationTokenSource operation)
    {
        TaskCompletionSource? completion;
        lock (_operationSync)
        {
            if (ReferenceEquals(
                    _softwareImportNavigationOperation,
                    operation))
            {
                _softwareImportNavigationOperation = null;
            }
            _softwareImportNavigationCompletions.Remove(
                generation,
                out completion);
        }
        operation.Dispose();
        completion?.TrySetResult();
    }

    private Exception? CancelSoftwareImportNavigationOperation(
        bool lookupOnly = false)
    {
        CancellationTokenSource? active;
        lock (_operationSync)
        {
            if (lookupOnly && (_softwareImportNavigationOperation is null
                || !_softwareImportNavigationFromLookup))
            {
                return null;
            }
            _softwareImportNavigationGeneration++;
            active = _softwareImportNavigationOperation;
            _softwareImportNavigationOperation = null;
        }
        Exception? cancellationFailure = null;
        try
        {
            active?.Cancel();
        }
        catch (Exception exception)
        {
            cancellationFailure = exception;
            RecordCancellationFailure(exception);
        }
        return cancellationFailure;
    }

    private bool IsSoftwareImportsCurrent(long generation)
    {
        lock (_operationSync)
        {
            return _closing == 0
                && generation == _softwareImportGeneration
                && Volatile.Read(ref _activityPageActive) != 0
                && string.Equals(
                    _shell.SelectedPageKey,
                    "activity",
                    StringComparison.Ordinal);
        }
    }

    private void CompleteSoftwareImportOperation(
        long generation,
        CancellationTokenSource operation)
    {
        bool updateBusy = false;
        TaskCompletionSource? completion;
        lock (_operationSync)
        {
            if (ReferenceEquals(
                    _softwareImportOperation,
                    operation))
            {
                _softwareImportOperation = null;
            }
            if (generation == _softwareImportGeneration)
                updateBusy = true;
            _softwareImportCompletions.Remove(
                generation,
                out completion);
        }
        operation.Dispose();
        completion?.TrySetResult();
        if (updateBusy)
        {
            IsSoftwareImportsBusy = false;
            RefreshSoftwareImportsCommand.NotifyCanExecuteChanged();
            LookupSoftwareImportCommand.NotifyCanExecuteChanged();
            LoadOlderSoftwareImportsCommand.NotifyCanExecuteChanged();
        }
    }

    private Exception? CancelSoftwareImportOperation()
    {
        CancellationTokenSource? active;
        lock (_operationSync)
        {
            _softwareImportGeneration++;
            active = _softwareImportOperation;
            _softwareImportOperation = null;
        }
        bool clearTransientStatus = active is not null
            && (string.Equals(
                    SoftwareImportsStatusMessage,
                    _strings.Get(UiTextKey.ActivitySoftwareImportsLoading),
                    StringComparison.Ordinal)
                || string.Equals(
                    SoftwareImportsStatusMessage,
                    _strings.Get(
                        UiTextKey.ActivitySoftwareImportsLoadingOlder),
                    StringComparison.Ordinal));
        Exception? cancellationFailure = null;
        try
        {
            active?.Cancel();
        }
        catch (Exception exception)
        {
            cancellationFailure = exception;
            RecordCancellationFailure(exception);
        }
        finally
        {
            if (clearTransientStatus)
            {
                SoftwareImportsStatusMessage = HasSoftwareImportsSnapshot
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey.ActivitySoftwareImportsLoadedFormat),
                        SoftwareImportRows.Count)
                    : _strings.Get(
                        UiTextKey.ActivitySoftwareImportsPrompt);
            }
            IsSoftwareImportsBusy = false;
            RefreshSoftwareImportsCommand.NotifyCanExecuteChanged();
            LookupSoftwareImportCommand.NotifyCanExecuteChanged();
            LoadOlderSoftwareImportsCommand.NotifyCanExecuteChanged();
        }
        return cancellationFailure;
    }

    private void InitializeSoftwareImports()
    {
        IsSoftwareImportsUnavailable = _softwareImports is null;
        SoftwareImportsStatusMessage = _softwareImports is null
            ? _strings.Get(
                UiTextKey.ActivitySoftwareImportsUnavailable)
            : _strings.Get(
                UiTextKey.ActivitySoftwareImportsPrompt);
        SoftwareImportLookupStatusMessage = _softwareImportLookup is null
            ? _strings.Get(
                UiTextKey.ActivitySoftwareImportsUnavailable)
            : _strings.Get(
                UiTextKey.ActivitySoftwareImportLookupPrompt);
    }

    private void ClearSoftwareImportsForNavigation()
    {
        ClearSoftwareImports();
        ClearSoftwareImportLookup(
            IsSoftwareImportsUnavailable
                ? _strings.Get(
                    UiTextKey.ActivitySoftwareImportsUnavailable)
                : _strings.Get(
                    UiTextKey.ActivitySoftwareImportLookupPrompt));
        SoftwareImportsStatusMessage = IsSoftwareImportsUnavailable
            ? _strings.Get(
                UiTextKey.ActivitySoftwareImportsUnavailable)
            : _strings.Get(
                UiTextKey.ActivitySoftwareImportsPrompt);
    }

    private void ClearSoftwareImports()
    {
        SoftwareImportRows.Clear();
        _softwareImportNextCursor = null;
        SoftwareImportsCoverageText = string.Empty;
        HasMoreSoftwareImports = false;
        HasSoftwareImportsSnapshot = false;
        OnPropertyChanged(nameof(SoftwareImportsResultsVisibility));
        OnPropertyChanged(nameof(SoftwareImportsEmptyVisibility));
    }

    private void ClearSoftwareImportLookup(string? statusMessage = null)
    {
        SoftwareImportLookupRows.Clear();
        HasSoftwareImportLookupResult = false;
        if (statusMessage is not null)
            SoftwareImportLookupStatusMessage = statusMessage;
        OnPropertyChanged(nameof(SoftwareImportLookupResultsVisibility));
    }

    private void ApplySoftwareImportLookup(RecentSoftwareImportRow? row)
    {
        SoftwareImportLookupRows.Clear();
        if (row is null)
        {
            HasSoftwareImportLookupResult = false;
            SoftwareImportLookupStatusMessage = _strings.Get(
                UiTextKey.ActivitySoftwareImportLookupNotFound);
            OnPropertyChanged(nameof(SoftwareImportLookupResultsVisibility));
            return;
        }

        SoftwareImportLookupRows.Add(ProjectSoftwareImport(row));
        HasSoftwareImportLookupResult = true;
        SoftwareImportLookupStatusMessage = _strings.Get(
            UiTextKey.ActivitySoftwareImportLookupFound);
        OnPropertyChanged(nameof(SoftwareImportLookupResultsVisibility));
    }

    private void ApplySoftwareImports(
        RecentSoftwareImportPage page,
        bool requireCursorForMore)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (requireCursorForMore
            && page.HasMore
            && page.NextCursor is null)
        {
            throw new InvalidOperationException(
                "A paged recent-import result with more rows must provide a cursor.");
        }
        SoftwareImportRows.Clear();
        foreach (RecentSoftwareImportRow row in page.Rows)
            SoftwareImportRows.Add(ProjectSoftwareImport(row));

        _softwareImportNextCursor =
            page.HasMore ? page.NextCursor : null;
        HasMoreSoftwareImports = page.HasMore;
        UpdateSoftwareImportsCoverage();
        SoftwareImportsStatusMessage = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivitySoftwareImportsLoadedFormat),
            page.Rows.Count);
        HasSoftwareImportsSnapshot = true;
        OnPropertyChanged(nameof(SoftwareImportsResultsVisibility));
        OnPropertyChanged(nameof(SoftwareImportsEmptyVisibility));
        OnPropertyChanged(nameof(SoftwareImportsLoadMoreVisibility));
    }

    private void ApplyOlderSoftwareImports(
        RecentSoftwareImportPage page,
        RecentSoftwareImportPageCursor requestedCursor)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(requestedCursor);
        if (page.HasMore
            && (page.NextCursor is null
                || page.NextCursor == requestedCursor))
        {
            throw new InvalidOperationException(
                "The next recent-import cursor did not advance.");
        }

        var displayedIds = new HashSet<string>(
            SoftwareImportRows.Select(row =>
                row.Source.StoredImportOperationId),
            StringComparer.Ordinal);
        foreach (RecentSoftwareImportRow row in page.Rows)
        {
            if (displayedIds.Add(row.StoredImportOperationId))
                SoftwareImportRows.Add(ProjectSoftwareImport(row));
        }

        _softwareImportNextCursor =
            page.HasMore ? page.NextCursor : null;
        HasMoreSoftwareImports = page.HasMore;
        UpdateSoftwareImportsCoverage();
        SoftwareImportsStatusMessage = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivitySoftwareImportsLoadedFormat),
            SoftwareImportRows.Count);
        OnPropertyChanged(nameof(SoftwareImportsResultsVisibility));
        OnPropertyChanged(nameof(SoftwareImportsEmptyVisibility));
        OnPropertyChanged(nameof(SoftwareImportsLoadMoreVisibility));
    }

    private void UpdateSoftwareImportsCoverage()
    {
        SoftwareImportsCoverageText = HasMoreSoftwareImports
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCoverageMore),
                SoftwareImportRows.Count)
            : _strings.Get(
                UiTextKey.ActivitySoftwareImportsCoverageEnd);
    }

    private RecentSoftwareImportRowViewModel ProjectSoftwareImport(
        RecentSoftwareImportRow row)
    {
        string operationText = row.ImportOperationId is Guid operationId
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsOperationFormat),
                operationId)
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsOperationUnknownFormat),
                row.StoredImportOperationId);
        string createdText = row.CreatedAtUtc is DateTimeOffset createdAt
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCreatedFormat),
                createdAt.ToUniversalTime().ToString(
                    "u",
                    CultureInfo.InvariantCulture))
            : _strings.Get(
                UiTextKey.ActivitySoftwareImportsTimeUnknown);
        if (row.CommittedAtUtc is DateTimeOffset committedAt)
        {
            createdText += " " + string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCommittedFormat),
                committedAt.ToUniversalTime().ToString(
                    "u",
                    CultureInfo.InvariantCulture));
        }
        string nameText = string.IsNullOrWhiteSpace(
                row.RegisteredDisplayName)
            ? _strings.Get(
                UiTextKey.ActivitySoftwareImportsNameUnknown)
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsNameFormat),
                row.RegisteredDisplayName);
        string statusText = _strings.Get(row.ResultState switch
        {
            RecentSoftwareImportResultState.CommittedConfirmed =>
                UiTextKey.ActivitySoftwareImportsStateCommittedConfirmed,
            RecentSoftwareImportResultState.Blocked =>
                UiTextKey.ActivitySoftwareImportsStateBlocked,
            RecentSoftwareImportResultState.Unconfirmed =>
                UiTextKey.ActivitySoftwareImportsStateUnconfirmed,
            _ => UiTextKey.ActivitySoftwareImportsStateNonTerminal
        });
        string sourceCleanupText = SourceCleanupText(row);
        string? observationText = row.IssueCodes.Count == 0
            ? null
            : string.Join(
                ", ",
                row.IssueCodes.Select(code => string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.ActivitySoftwareImportsIssueFormat),
                    code)));
        string accessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ActivitySoftwareImportsRowAccessibleNameFormat),
            operationText,
            statusText,
            nameText) + " " + sourceCleanupText;
        return new(
            row,
            operationText,
            createdText,
            nameText,
            statusText,
            sourceCleanupText,
            row.ErrorCode,
            observationText,
            accessibleName,
            _softwareImports is null
                || _softwareImportNavigation is null
                ? null
                : row.NavigableLibraryAssetId,
            _strings.Get(
                UiTextKey.ActivitySoftwareImportsOpenLibrary),
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey
                        .ActivitySoftwareImportsOpenLibraryAccessibleNameFormat),
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsOpenLibrary),
                nameText,
                operationText));
    }

    private string SourceCleanupText(RecentSoftwareImportRow row) =>
        row.SourceCleanupState switch
        {
            SoftwareSourceCleanupState.Kept
                when row.SourceKind == SoftwarePackageSourceKind.ZipArchive =>
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCleanupZipNotApplicable),
            SoftwareSourceCleanupState.Kept =>
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCleanupKept),
            SoftwareSourceCleanupState.Declined =>
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCleanupDeclined),
            SoftwareSourceCleanupState.Completed =>
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCleanupCompleted),
            SoftwareSourceCleanupState.Failed =>
                _strings.Get(
                    UiTextKey.ActivitySoftwareImportsCleanupFailed),
            _ => _strings.Get(
                UiTextKey.ActivitySoftwareImportsCleanupUnknown)
        };

    private bool IsSoftwareImportRowCurrent(
        RecentSoftwareImportRowViewModel row)
    {
        lock (_operationSync)
        {
            return _closing == 0
                && Volatile.Read(ref _activityPageActive) != 0
                && string.Equals(
                    _shell.SelectedPageKey,
                    "activity",
                    StringComparison.Ordinal)
                && IsDisplayedSoftwareImportRow(row);
        }
    }

    private bool IsDisplayedSoftwareImportRow(
        RecentSoftwareImportRowViewModel row) =>
        SoftwareImportRows.Any(candidate =>
            ReferenceEquals(candidate, row))
        || SoftwareImportLookupRows.Any(candidate =>
            ReferenceEquals(candidate, row));

    private void ReportSoftwareImportNavigationResult(
        SearchNavigationResult result)
    {
        SoftwareImportsStatusMessage = result.Outcome switch
        {
            SearchNavigationOutcome.Opened
                or SearchNavigationOutcome.Superseded =>
                SoftwareImportsStatusMessage,
            SearchNavigationOutcome.TargetMissing =>
                _strings.Get(
                    UiTextKey
                        .ActivitySoftwareImportsNavigationUnavailable),
            SearchNavigationOutcome.ShuttingDown =>
                _strings.Get(
                    UiTextKey
                        .ActivitySoftwareImportsNavigationShuttingDown),
            SearchNavigationOutcome.Failed
                when string.Equals(
                    result.ErrorCode,
                    "desktop.search.metadata_flush_failed",
                    StringComparison.Ordinal) =>
                _strings.Get(
                    UiTextKey
                        .ActivitySoftwareImportsNavigationMetadataFailed),
            _ => _strings.Get(
                UiTextKey.ActivitySoftwareImportsNavigationFailed)
        };
    }
}
