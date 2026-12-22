using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Lifecycle;

internal interface IRecoveredTargetReadyObserver
{
    Task ObserveAsync(
        IHost host,
        IRootClaimLease readyLease,
        CancellationToken cancellationToken);
}

internal sealed class OwnedValidationSettingsWriteObserver
    : IRecoveredTargetReadyObserver
{
    public async Task ObserveAsync(
        IHost host,
        IRootClaimLease readyLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(readyLease);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(
                host.Services.GetRequiredService<IRootClaimLease>(),
                readyLease))
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_observer_space_mismatch");
        }

        string dataRoot = readyLease.Context.DataRoot.CanonicalPath;
        string inbox = Path.Combine(
            dataRoot,
            SpaceDescriptorContract.InboxDirectory);
        string library = Path.Combine(
            dataRoot,
            SpaceDescriptorContract.LibraryDirectory);
        string work = Path.Combine(
            dataRoot,
            SpaceDescriptorContract.WorkDirectory);

        SettingsPage settingsPage =
            host.Services.GetRequiredService<SettingsPage>();
        SettingsViewModel settings = settingsPage.ViewModel;
        IStartupCoordinator startupCoordinator =
            host.Services.GetRequiredService<IStartupCoordinator>();
        settings.InboxDirectory = inbox;
        settings.LibraryDirectory = library;
        settings.WorkDirectory = work;
        if (!settings.SaveCommand.CanExecute(null))
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_settings_save_unavailable");
        }

        await settings.SaveCommand.ExecuteAsync(null);
        cancellationToken.ThrowIfCancellationRequested();
        if (settings.Errors.Count != 0)
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_settings_save_failed");
        }
        if (startupCoordinator.Current.State != StartupState.Ready)
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_settings_reinitialize_failed");
        }

        IDirectorySettingsStore store =
            host.Services.GetRequiredService<IDirectorySettingsStore>();
        LibraryFolders? persisted =
            await store.LoadAsync(cancellationToken);
        if (persisted is null
            || !StringComparer.OrdinalIgnoreCase.Equals(
                persisted.InboxDirectory,
                inbox)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                persisted.LibraryDirectory,
                library)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                persisted.WorkDirectory,
                work))
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_settings_write_unconfirmed");
        }

        ISavedViewStore savedViewStore =
            host.Services.GetRequiredService<ISavedViewStore>();
        IReadOnlyList<SavedLibraryView> before =
            await savedViewStore.ListAsync(cancellationToken);
        ArgumentNullException.ThrowIfNull(before);
        var knownIds = new HashSet<Guid>();
        var knownNames = new HashSet<string>(
            StringComparer.Ordinal);
        foreach (SavedLibraryView row in before)
        {
            if (row is null
                || row.Id == Guid.Empty
                || string.IsNullOrWhiteSpace(row.Name))
            {
                throw new InvalidOperationException(
                    "desktop.owned_validation_saved_view_snapshot_invalid");
            }
            knownIds.Add(row.Id);
            knownNames.Add(row.Name);
        }

        LibraryViewModel libraryViewModel =
            host.Services.GetRequiredService<LibraryViewModel>();
        var savedViews = new LibrarySavedViewsViewModel(
            host.Services.GetRequiredService<ISavedViewService>(),
            host.Services.GetRequiredService<IUiWriteGate>(),
            host.Services.GetRequiredService<IUiStringProvider>(),
            libraryViewModel.Inspector.Metadata.FlushAsync,
            () => LibraryQuery.Default,
            libraryViewModel.ApplyFilterAsync);
        string viewName =
            $"owned-{readyLease.Reference.ProcessEpoch:N}-{Guid.NewGuid():N}";
        if (viewName.Length > SavedViewLimits.MaximumNameLength
            || knownNames.Contains(viewName))
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_saved_view_name_invalid");
        }

        savedViews.NameText = viewName;
        if (!savedViews.SaveCurrentCommand.CanExecute(null))
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_saved_view_save_unavailable");
        }

        await savedViews.SaveCurrentCommand.ExecuteAsync(null);
        cancellationToken.ThrowIfCancellationRequested();
        LibrarySavedViewItemViewModel created =
            savedViews.SelectedItem
            ?? throw new InvalidOperationException(
                "desktop.owned_validation_saved_view_save_failed");
        if (knownIds.Contains(created.Id)
            || created.Version != 1
            || !StringComparer.Ordinal.Equals(
                created.Name,
                viewName))
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_saved_view_identity_invalid");
        }

        SavedLibraryView? persistedView =
            await savedViewStore.FindAsync(
                created.Id,
                cancellationToken);
        string expectedDefinition =
            SavedViewDefinitionCodec.Encode(LibraryQuery.Default);
        SavedViewDefinitionResult? definition =
            persistedView is null
                ? null
                : SavedViewDefinitionCodec.Decode(
                    persistedView.DefinitionVersion,
                    persistedView.DefinitionJson);
        if (persistedView is null
            || persistedView.Id != created.Id
            || persistedView.Version != 1
            || persistedView.DefinitionVersion
                != SavedViewLimits.DefinitionVersion
            || !StringComparer.Ordinal.Equals(
                persistedView.Name,
                viewName)
            || !StringComparer.Ordinal.Equals(
                persistedView.DefinitionJson,
                expectedDefinition)
            || definition is null
            || definition.State
                != SavedViewDefinitionState.Supported
            || definition.Query is not { } query
            || query.AuthorIds.Count != 0
            || query.SeriesId is not null
            || query.TagIds.Count != 0)
        {
            throw new InvalidOperationException(
                "desktop.owned_validation_saved_view_write_unconfirmed");
        }
    }
}
