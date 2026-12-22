using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Desktop.Interop;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Preferences;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _refreshSettingsReady;
    private bool _handlingRefreshSettings;
    private bool _watchingSettingsBusy;
    private long _tabSelectionGeneration;
    private readonly IUiStringProvider _strings;

    public SettingsPage(
        SettingsViewModel viewModel,
        SystemDiagnosticsViewModel diagnosticsViewModel,
        UiPreferencesViewModel uiPreferences,
        DataSpacesViewModel dataSpaces,
        StorageUsageViewModel storageUsage,
        ManagedSpaceMigrationViewModel migration,
        ManagedSpaceMigrationRecoveryViewModel recovery,
        DataProtectionViewModel dataProtection,
        ReadOnlyIpcViewModel readOnlyIpc,
        IUiStringProvider strings)
    {
        ViewModel = viewModel;
        DiagnosticsViewModel = diagnosticsViewModel;
        UiPreferences = uiPreferences;
        DataSpaces = dataSpaces;
        StorageUsage = storageUsage;
        Migration = migration;
        Recovery = recovery;
        DataProtection = dataProtection;
        ReadOnlyIpc = readOnlyIpc;
        _strings = strings;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataSpaces.DeactivatePage();
        StorageUsage.DeactivatePage();
        DiagnosticsViewModel.FolderSettingsNavigationRequested +=
            OnFolderSettingsNavigationRequested;
    }

    public SettingsViewModel ViewModel { get; }

    public SystemDiagnosticsViewModel DiagnosticsViewModel { get; }

    public UiPreferencesViewModel UiPreferences { get; }

    public DataSpacesViewModel DataSpaces { get; }

    public StorageUsageViewModel StorageUsage { get; }

    public ManagedSpaceMigrationViewModel Migration { get; }

    public ManagedSpaceMigrationRecoveryViewModel Recovery { get; }

    public DataProtectionViewModel DataProtection { get; }

    public ReadOnlyIpcViewModel ReadOnlyIpc { get; }

    private async void OnLoaded(
        object sender,
        Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        try
        {
            if (!_watchingSettingsBusy)
            {
                ViewModel.PropertyChanged +=
                    OnSettingsViewModelPropertyChanged;
                _watchingSettingsBusy = true;
            }
            if (IsLoaded
                && ReferenceEquals(
                    SettingsTabs.SelectedItem,
                    DataSpacesTab))
            {
                DataSpaces.ActivatePage();
                DataProtection.SetInspectionViewActive(true);
                StorageUsage.ActivatePage();
                _ = ApplyExternalActionGateAsync();
            }
            else
            {
                DataSpaces.DeactivatePage();
                DataProtection.SetInspectionViewActive(false);
                StorageUsage.DeactivatePage();
            }
            _refreshSettingsReady = false;
            await UiPreferences.LoadAsync(CancellationToken.None);
            await ViewModel.LoadAsync(CancellationToken.None);
            ReadOnlyIpc.Refresh();
            _refreshSettingsReady = true;
        }
        catch (Exception exception)
        {
            Log.Error(exception, "DesktopSettingsLoadFailed");
            ViewModel.StatusMessage = _strings.Get(UiTextKey.SettingsLoadFailed);
        }
    }

    private async void OnSettingsTabSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        long generation = Interlocked.Increment(
            ref _tabSelectionGeneration);
        if (ReferenceEquals(
                SettingsTabs.SelectedItem,
                DataSpacesTab))
        {
            DataSpaces.ActivatePage();
            await ActivateDataSpacesAsync(generation);
            return;
        }

        DataSpaces.DeactivatePage();
        DataProtection.SetInspectionViewActive(false);
        StorageUsage.DeactivatePage();
        Task cancellation = CancelStorageUsageAsync();
        Task dataProtectionDeactivation =
            CancelDataProtectionInspectionForNavigationAsync();
        await cancellation;
        if (!IsCurrentTab(generation))
        {
            await dataProtectionDeactivation;
            return;
        }

        await dataProtectionDeactivation;
        if (!IsCurrentTab(generation))
            return;

        await DetachManagedSpaceMigrationViewAsync();
        if (!IsCurrentTab(generation))
            return;

        await DetachRecoveryViewAsync();
        if (!IsCurrentTab(generation))
            return;

        if (ReferenceEquals(
                SettingsTabs.SelectedItem,
                ReadOnlyIpcTab))
        {
            ReadOnlyIpc.Refresh();
            return;
        }

        if (!ReferenceEquals(
                SettingsTabs.SelectedItem,
                SystemDiagnosticsTab))
        {
            return;
        }

        try
        {
            await DiagnosticsViewModel.ActivateAsync(
                CancellationToken.None);
        }
        catch (Exception)
        {
            Log.Error("DesktopSystemDiagnosticsActivationFailed");
            DiagnosticsViewModel.ReportUiBoundaryFailure();
        }
    }

    private async void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (_watchingSettingsBusy)
        {
            ViewModel.PropertyChanged -=
                OnSettingsViewModelPropertyChanged;
            _watchingSettingsBusy = false;
        }
        Interlocked.Increment(ref _tabSelectionGeneration);
        DataSpaces.DeactivatePage();
        DataProtection.SetInspectionViewActive(false);
        StorageUsage.DeactivatePage();
        Task cancellation = CancelStorageUsageAsync();
        Task dataProtectionDeactivation =
            DeactivateDataProtectionAsync();
        DiagnosticsViewModel.CancelCurrentRun();
        await cancellation;
        await dataProtectionDeactivation;
        await DetachManagedSpaceMigrationViewAsync();
        await DetachRecoveryViewAsync();
    }

    private async void OnSettingsViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        _ = sender;
        if (IsLoaded
            && args.PropertyName == nameof(SettingsViewModel.IsBusy))
            await ApplyExternalActionGateAsync();
    }

    private async Task ApplyExternalActionGateAsync()
    {
        Exception? failure =
            await StorageUsage.SetExternalActionGateAsync(!ViewModel.IsBusy);
        if (failure is not null)
        {
            Log.Error(
                failure,
                "DesktopStorageUsageOpenFolderCancelFailed");
        }
    }

    private async Task ActivateDataSpacesAsync(long generation)
    {
        if (!IsCurrentDataSpaces(generation))
            return;

        DataSpaces.ActivatePage();
        DataProtection.SetInspectionViewActive(true);
        StorageUsage.ActivatePage();
        _ = ApplyExternalActionGateAsync();
        try
        {
            await DataSpaces.ActivateAsync();
            if (!IsCurrentDataSpaces(generation))
                return;
            await Recovery.ActivateAsync(CancellationToken.None);
        }
        catch
        {
            if (IsCurrentDataSpaces(generation))
            {
                DataProtection.SetInspectionViewActive(false);
                StorageUsage.DeactivatePage();
                try
                {
                    Exception? cancellationFailure =
                        await StorageUsage.SetExternalActionGateAsync(false);
                    if (cancellationFailure is not null)
                    {
                        Log.Error(
                            cancellationFailure,
                            "DesktopStorageUsageOpenFolderCancelFailed");
                    }
                }
                catch (Exception cleanupException)
                {
                    Log.Error(
                        cleanupException,
                        "DesktopStorageUsageOpenFolderCancelFailed");
                }
            }
            throw;
        }
    }

    private bool IsCurrentTab(long generation) =>
        IsLoaded
        && generation == Volatile.Read(ref _tabSelectionGeneration)
        && !ReferenceEquals(
            SettingsTabs.SelectedItem,
            DataSpacesTab);

    private bool IsCurrentDataSpaces(long generation) =>
        IsLoaded
        && generation == Volatile.Read(ref _tabSelectionGeneration)
        && ReferenceEquals(
            SettingsTabs.SelectedItem,
            DataSpacesTab);

    private void OnFolderSettingsNavigationRequested(
        object? sender,
        SystemDiagnosticActionTarget target)
    {
        _ = sender;
        TextBox? folderField = target switch
        {
            SystemDiagnosticActionTarget.InboxDirectory => InboxFolderPath,
            SystemDiagnosticActionTarget.LibraryDirectory => LibraryFolderPath,
            SystemDiagnosticActionTarget.WorkDirectory => WorkFolderPath,
            _ => null
        };
        if (folderField is null)
        {
            return;
        }

        SettingsTabs.SelectedItem = FolderSettingsTab;
        folderField.Focus(FocusState.Programmatic);
        folderField.SelectAll();
    }

    private async Task CancelStorageUsageAsync()
    {
        try
        {
            Exception? failure =
                await StorageUsage.CancelPendingOperationAsync();
            if (failure is not null)
            {
                Log.Error(
                    failure,
                    "DesktopStorageUsageCancellationFailed");
            }
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "DesktopStorageUsageCancellationFailed");
        }
    }

    private async Task DeactivateDataProtectionAsync()
    {
        try
        {
            await DataProtection.DeactivateAsync();
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "DesktopDataProtectionDeactivateFailed");
        }
    }

    private async Task
        CancelDataProtectionInspectionForNavigationAsync()
    {
        try
        {
            await DataProtection
                .CancelInspectionForNavigationAsync();
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "DesktopDataProtectionInspectionCancelFailed");
        }
    }

    private async Task DetachManagedSpaceMigrationViewAsync()
    {
        try
        {
            Exception? failure = await Migration.DetachViewAsync();
            if (failure is not null)
            {
                Log.Error(
                    failure,
                    "DesktopManagedSpaceMigrationCancellationFailed");
            }
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "DesktopManagedSpaceMigrationCancellationFailed");
        }
    }

    private async Task DetachRecoveryViewAsync()
    {
        try
        {
            Exception? failure = await Recovery.DetachViewAsync();
            if (failure is not null)
            {
                Log.Error(
                    failure,
                    "DesktopManagedSpaceRecoveryCancellationFailed");
            }
        }
        catch (Exception exception)
        {
            Log.Error(
                exception,
                "DesktopManagedSpaceRecoveryCancellationFailed");
        }
    }

    private async void OnAutoScanToggled(
        object sender,
        Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!_refreshSettingsReady || _handlingRefreshSettings)
        {
            return;
        }

        _handlingRefreshSettings = true;
        try
        {
            await ViewModel.SaveAutoScanAsync(
                AutoScanToggle.IsOn,
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "DesktopAutoScanPreferenceSaveFailed");
            ViewModel.StatusMessage =
                _strings.Get(UiTextKey.AutoScanSettingsSaveFailed);
        }
        finally
        {
            _handlingRefreshSettings = false;
        }
    }

    private async void OnPageRefreshToggled(
        object sender,
        RoutedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!_refreshSettingsReady || _handlingRefreshSettings)
        {
            return;
        }

        _handlingRefreshSettings = true;
        try
        {
            await ViewModel.SavePageRefreshAsync(
                PageRefreshToggle.IsOn,
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "DesktopPageRefreshPreferenceSaveFailed");
            ViewModel.StatusMessage =
                _strings.Get(UiTextKey.PageRefreshSettingsSaveFailed);
        }
        finally
        {
            _handlingRefreshSettings = false;
        }
    }

    private async void OnAutoScanIntervalSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!_refreshSettingsReady)
        {
            return;
        }

        ViewModel.AutoScanIntervalPreset =
            AutoScanIntervalSelector.SelectedItem as RefreshIntervalOption;
        await SaveRefreshIntervalsAsync();
    }

    private async void OnPageRefreshIntervalSelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        if (!_refreshSettingsReady)
        {
            return;
        }

        ViewModel.PageRefreshIntervalPreset =
            PageRefreshIntervalSelector.SelectedItem as RefreshIntervalOption;
        await SaveRefreshIntervalsAsync();
    }

    private async void OnAutoScanCustomIntervalChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        _ = sender;
        if (!_refreshSettingsReady)
        {
            return;
        }

        ViewModel.AutoScanCustomIntervalSeconds = args.NewValue;
        await SaveRefreshIntervalsAsync();
    }

    private async void OnPageRefreshCustomIntervalChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        _ = sender;
        if (!_refreshSettingsReady)
        {
            return;
        }

        ViewModel.PageRefreshCustomIntervalSeconds = args.NewValue;
        await SaveRefreshIntervalsAsync();
    }

    private async Task SaveRefreshIntervalsAsync()
    {
        if (!_refreshSettingsReady || _handlingRefreshSettings)
        {
            return;
        }

        _handlingRefreshSettings = true;
        try
        {
            await ViewModel.SaveRefreshIntervalsAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "DesktopRefreshIntervalSaveFailed");
            ViewModel.StatusMessage =
                _strings.Get(UiTextKey.RefreshIntervalSaveFailed);
        }
        finally
        {
            _handlingRefreshSettings = false;
        }
    }
}
