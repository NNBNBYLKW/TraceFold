using System.Xml.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class DataSpacesViewModelTests
{
    [Fact]
    public async Task Activate_reads_catalog_only_on_demand_and_keeps_duplicate_names()
    {
        SpaceId firstId = SpaceId.Parse(
            "11111111-1111-4111-8111-111111111111");
        SpaceId secondId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(firstId, "Work", @"C:\Spaces\Work"),
                Entry(secondId, "Work", @"C:\Spaces\Work2"))
        };
        DataSpacesViewModel viewModel = CreateViewModel(backend);

        Assert.Equal(0, backend.CatalogReads);
        await viewModel.ActivateAsync();

        Assert.Equal(1, backend.CatalogReads);
        Assert.Equal(2, viewModel.Spaces.Count);
        Assert.Equal(
            new[] { "Work", "Work" },
            viewModel.Spaces.Select(item => item.DisplayName));
        Assert.NotEqual(viewModel.Spaces[0].SpaceId, viewModel.Spaces[1].SpaceId);
        Assert.All(viewModel.Spaces, item => Assert.True(item.CanOpen));
    }

    [Theory]
    [InlineData(SpaceCatalogNamespaceState.Missing, "Missing")]
    [InlineData(SpaceCatalogNamespaceState.NotInitialized, "Not initialized")]
    [InlineData(SpaceCatalogNamespaceState.Unknown, "Unknown")]
    public async Task Bootstrap_required_namespace_requires_explicit_confirmation_before_create(
        SpaceCatalogNamespaceState namespaceState,
        string expectedStateText)
    {
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = new SpaceCatalogSnapshot(
                namespaceState,
                "space.registry.unavailable",
                generation: null,
                registrySnapshotSha256: null,
                entries: [])
        };
        DataSpacesViewModel viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();

        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";

        Assert.Equal(expectedStateText, viewModel.CatalogStateText);
        Assert.Equal(
            ManagedSpaceNamespaceIntent.BootstrapNewNamespace,
            viewModel.SelectedNamespaceIntent?.Value);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.BootstrapConfirmationVisibility);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.CreateBlockedVisibility);
        Assert.False(viewModel.CanCreateSpace);

        viewModel.CreateBootstrapConfirmed = true;

        Assert.True(viewModel.CanCreateSpace);
    }

    [Fact]
    public async Task Create_blank_never_sends_bootstrap_when_its_confirmation_is_hidden()
    {
        var backend = new RecordingDataSpacesBackend();
        var viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";
        viewModel.SelectedNamespaceIntent = viewModel.NamespaceIntentOptions[1];
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.BootstrapConfirmationVisibility);
        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);

        Assert.Null(backend.LastCreationRequest);
        Assert.False(viewModel.CanCreateSpace);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.CreateBlockedVisibility);
        Assert.Contains(viewModel.NamespaceIntentOptions[0].Label, viewModel.CreateBlockedText,
            StringComparison.Ordinal);
        viewModel.SelectedNamespaceIntent = viewModel.NamespaceIntentOptions[0];
        Assert.True(viewModel.CanCreateSpace);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.CreateBlockedVisibility);
    }

    [Theory]
    [InlineData("intent")]
    [InlineData("catalog")]
    [InlineData("inactive")]
    [InlineData("failed-read")]
    [InlineData("submitted")]
    public async Task Create_blank_does_not_reuse_a_previous_bootstrap_confirmation(string change)
    {
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = new SpaceCatalogSnapshot(SpaceCatalogNamespaceState.NotInitialized,
                "space.catalog_not_initialized", null, null, [])
        };
        var viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";
        viewModel.CreateBootstrapConfirmed = true;
        Assert.True(viewModel.CanCreateSpace);

        switch (change)
        {
            case "intent":
                viewModel.SelectedNamespaceIntent = viewModel.NamespaceIntentOptions[0];
                Assert.False(viewModel.CanCreateSpace);
                viewModel.SelectedNamespaceIntent = viewModel.NamespaceIntentOptions[1];
                break;
            case "catalog":
                backend.Catalog = new SpaceCatalogSnapshot(SpaceCatalogNamespaceState.Unknown,
                    "space.registry.unknown", null, null, []);
                await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
                break;
            case "inactive":
                viewModel.DeactivatePage();
                await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);
                Assert.Null(backend.LastCreationRequest);
                viewModel.ActivatePage();
                break;
            case "failed-read":
                backend.CatalogError = new InvalidOperationException();
                await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
                break;
            case "submitted":
                backend.CreateError = new InvalidOperationException();
                await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);
                Assert.NotNull(backend.LastCreationRequest);
                break;
        }

        Assert.False(viewModel.CreateBootstrapConfirmed);
        Assert.False(viewModel.CanCreateSpace);
        if (change == "failed-read")
        {
            Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, viewModel.CreateBlockedVisibility);
            backend.CatalogError = null;
            await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
            Assert.False(viewModel.CanCreateSpace);
        }
        viewModel.CreateBootstrapConfirmed = true;
        Assert.True(viewModel.CanCreateSpace);
    }

    [Fact]
    public async Task Create_blank_requires_a_fresh_catalog_after_an_unreadable_refresh()
    {
        var backend = new RecordingDataSpacesBackend();
        var viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";
        Assert.True(viewModel.CanCreateSpace);

        backend.CatalogError = new InvalidOperationException();
        await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);
        Assert.Null(backend.LastCreationRequest);
        Assert.False(viewModel.CanCreateSpace);
        Assert.Contains("Refresh", viewModel.CreateBlockedText, StringComparison.OrdinalIgnoreCase);

        backend.CatalogError = null;
        await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.True(viewModel.CanCreateSpace);
        Assert.Empty(viewModel.CreateBlockedText);
        Assert.Equal("Work", viewModel.CreateDisplayName);
    }

    [Fact]
    public async Task Not_initialized_namespace_sends_explicit_bootstrap_intent()
    {
        SpaceId actualId = SpaceId.Parse(
            "33333333-3333-4333-8333-333333333333");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = new SpaceCatalogSnapshot(
                SpaceCatalogNamespaceState.NotInitialized,
                "space.catalog_not_initialized",
                generation: null,
                registrySnapshotSha256: null,
                entries: []),
            Created = Creation(actualId, "Work", @"C:\Spaces\Work")
        };
        DataSpacesViewModel viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";
        viewModel.CreateBootstrapConfirmed = true;

        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);

        Assert.NotNull(backend.LastCreationRequest);
        Assert.Equal(
            ManagedSpaceNamespaceIntent.BootstrapNewNamespace,
            backend.LastCreationRequest!.NamespaceIntent);
    }

    [Theory]
    [InlineData("selected")]
    [InlineData("cancelled")]
    [InlineData("failed")]
    [InlineData("inactive")]
    [InlineData("edited")]
    [InlineData("restored-text")]
    [InlineData("late-failure")]
    public async Task Create_parent_picker_publishes_only_to_the_active_unchanged_request(string change)
    {
        var token = TestContext.Current.CancellationToken;
        var picker = new DeferredCreateFolderPicker();
        var backend = new RecordingDataSpacesBackend();
        var viewModel = CreateViewModel(backend, folderPicker: picker);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Draft";
        viewModel.CreateDirectoryName = "Work";
        string before = viewModel.StatusMessage;
        Task pending = viewModel.ChooseCreateParentCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.CanCreateSpace);
        Assert.Equal(1, picker.Count);
        if (change is "inactive" or "late-failure")
        {
            viewModel.DeactivatePage();
            viewModel.ActivatePage();
        }
        else if (change is "edited" or "restored-text")
        {
            viewModel.CreateParentDirectory = @"C:\NewDraft";
            if (change == "restored-text")
                viewModel.CreateParentDirectory = @"C:\Draft";
        }

        if (change is "late-failure" or "failed")
            picker.Choice.SetException(new InvalidOperationException());
        else
            picker.Choice.SetResult(change == "cancelled" ? null : @"C:\Picked");
        await pending.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.CanCreateSpace);
        Assert.Null(backend.LastCreationRequest);
        Assert.Equal(change switch
        {
            "selected" => @"C:\Picked",
            "edited" => @"C:\NewDraft",
            _ => @"C:\Draft"
        }, viewModel.CreateParentDirectory);
        if (change == "failed")
        {
            Assert.Contains("desktop.folder_picker_failed", viewModel.StatusMessage, StringComparison.Ordinal);
            picker.Choice = new(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Choice.SetResult(@"C:\Retry");
            await viewModel.ChooseCreateParentCommand.ExecuteAsync(null);
            Assert.Equal(@"C:\Retry", viewModel.CreateParentDirectory);
            Assert.Empty(viewModel.StatusMessage);
        }
        else if (change != "selected")
            Assert.Equal(before, viewModel.StatusMessage);
        if (change is "inactive" or "late-failure")
            Assert.True(picker.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Create_blank_passes_typed_request_and_reports_actual_identity()
    {
        SpaceId actualId = SpaceId.Parse(
            "33333333-3333-4333-8333-333333333333");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(),
            Created = Creation(actualId, "Work", @"C:\Spaces\Work")
        };
        var gate = new RecordingWriteGate();
        DataSpacesViewModel viewModel =
            CreateViewModel(backend, gate);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";
        backend.BeforeCreate = () =>
        {
            Assert.True(gate.IsActive);
            return Task.CompletedTask;
        };

        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);

        Assert.NotNull(backend.LastCreationRequest);
        Assert.Equal("Work", backend.LastCreationRequest!.DisplayName);
        Assert.Equal(@"C:\Spaces", backend.LastCreationRequest.ParentDirectory);
        Assert.Equal("Work", backend.LastCreationRequest.DirectoryName);
        Assert.Equal(
            ManagedSpaceNamespaceIntent.ExistingNamespace,
            backend.LastCreationRequest.NamespaceIntent);
        Assert.Contains(
            actualId.ToString(),
            viewModel.CreatedSpaceSummary,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
        Assert.Equal(2, backend.CatalogReads);
    }

    [Fact]
    public async Task Create_rejected_gate_prevents_creator_request()
    {
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog()
        };
        var gate = new RecordingWriteGate();
        DataSpacesViewModel viewModel = CreateViewModel(backend, gate);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";
        gate.StopAccepting();

        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);

        Assert.Null(backend.LastCreationRequest);
        Assert.Contains(
            "desktop.ui_writes_stopped",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.False(gate.IsActive);
    }

    [Fact]
    public async Task Open_requests_only_ready_entries_and_passes_stable_id()
    {
        SpaceId readyId = SpaceId.Parse(
            "44444444-4444-4444-8444-444444444444");
        SpaceId unavailableId = SpaceId.Parse(
            "55555555-5555-4555-8555-555555555555");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work"),
                Entry(
                    unavailableId,
                    "Old",
                    @"C:\Spaces\Old",
                    SpaceCatalogEntryState.Unavailable,
                    "space.entry.root_missing"))
        };
        DataSpacesViewModel viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();

        Assert.True(viewModel.Spaces[0].CanOpen);
        Assert.False(viewModel.Spaces[1].CanOpen);
        await viewModel.Spaces[0].OpenCommand.ExecuteAsync(null);

        Assert.Equal(readyId, backend.LastOpenRequest!.Value);
        Assert.Contains(
            "Open requested",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("removed")]
    [InlineData("unavailable")]
    [InlineData("inactive")]
    public async Task Open_rejects_an_obsolete_or_unavailable_catalog_button(string change)
    {
        SpaceId id = SpaceId.Parse("41111111-1111-4111-8111-111111111111");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(Entry(id, "Work", @"C:\Spaces\Work",
                change == "unavailable" ? SpaceCatalogEntryState.Unavailable : SpaceCatalogEntryState.Ready))
        };
        var viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        var row = Assert.Single(viewModel.Spaces);
        switch (change)
        {
            case "refresh":
                await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
                Assert.NotSame(row, Assert.Single(viewModel.Spaces));
                break;
            case "removed":
                backend.Catalog = HealthyCatalog();
                await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
                Assert.Empty(viewModel.Spaces);
                break;
            case "inactive":
                viewModel.DeactivatePage();
                break;
        }

        string previousStatus = viewModel.StatusMessage;
        await row.OpenCommand.ExecuteAsync(null);
        Assert.Null(backend.LastOpenRequest);
        Assert.False(row.OpenCommand.CanExecute(null));
        Assert.Equal(previousStatus, viewModel.StatusMessage);
        if (change == "inactive")
        {
            viewModel.ActivatePage();
            Assert.True(row.OpenCommand.CanExecute(null));
            await row.OpenCommand.ExecuteAsync(null);
            Assert.Equal(id, backend.LastOpenRequest);
        }
    }

    [Fact]
    public async Task Open_identifies_which_of_two_spaces_with_the_same_name_was_requested()
    {
        SpaceId first = SpaceId.Parse("41111111-1111-4111-8111-111111111111");
        SpaceId second = SpaceId.Parse("42222222-2222-4222-8222-222222222222");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(Entry(first, "Work", @"C:\First"), Entry(second, "Work", @"C:\Second"))
        };
        var viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        await viewModel.Spaces[1].OpenCommand.ExecuteAsync(null);

        Assert.Equal(second, backend.LastOpenRequest);
        Assert.Contains("Work", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(second.ToString(), viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(first.ToString(), viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("unavailable")]
    [InlineData("inactive")]
    [InlineData("renamed")]
    public async Task Open_created_space_only_uses_the_current_creation_receipt(string condition)
    {
        var id = SpaceId.Parse("43333333-3333-4333-8333-333333333333");
        var backend = new RecordingDataSpacesBackend
        {
            Created = Creation(id, "First", @"C:\Spaces\First")
        };
        var viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "First";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "First";
        backend.Catalog = HealthyCatalog(Entry(id, "First", @"C:\Spaces\First"));
        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);
        Assert.True(viewModel.CanOpenCreatedSpace);
        viewModel.CreateDisplayName = "Second";
        viewModel.CreateDirectoryName = "Second";

        if (condition is "failed" or "cancelled")
        {
            backend.CreateError = condition == "failed"
                ? new InvalidOperationException()
                : new OperationCanceledException();
            await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);
            Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, viewModel.CreatedSpaceSummaryVisibility);
            Assert.Empty(viewModel.CreatedSpaceSummary);
        }
        else if (condition == "inactive")
        {
            viewModel.DeactivatePage();
        }
        else
        {
            backend.Catalog = HealthyCatalog(Entry(id, "Renamed", @"C:\Spaces\First",
                condition == "renamed" ? SpaceCatalogEntryState.Ready : SpaceCatalogEntryState.Unavailable));
            await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
        }

        await viewModel.OpenCreatedSpaceCommand.ExecuteAsync(null);
        if (condition == "renamed")
        {
            Assert.Equal(id, backend.LastOpenRequest);
            Assert.Contains("Renamed", viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.Contains(id.ToString(), viewModel.StatusMessage, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(backend.LastOpenRequest);
            Assert.False(viewModel.CanOpenCreatedSpace);
            Assert.False(viewModel.OpenCreatedSpaceCommand.CanExecute(null));
        }
    }

    [Fact]
    public async Task Open_uses_write_gate_before_launcher_request()
    {
        SpaceId readyId = SpaceId.Parse(
            "77777777-7777-4777-8777-777777777777");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work"))
        };
        var gate = new RecordingWriteGate();
        DataSpacesViewModel viewModel = CreateViewModel(backend, gate);
        await viewModel.ActivateAsync();
        backend.BeforeOpen = () =>
        {
            Assert.True(gate.IsActive);
            return Task.CompletedTask;
        };

        await viewModel.Spaces[0].OpenCommand.ExecuteAsync(null);

        Assert.Equal(readyId, backend.LastOpenRequest);
        Assert.False(gate.IsActive);
    }

    [Fact]
    public async Task Open_holds_write_lease_while_launcher_request_is_in_flight()
    {
        SpaceId readyId = SpaceId.Parse(
            "88888888-8888-4888-8888-888888888888");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work"))
        };
        var gate = new RecordingWriteGate();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        backend.BeforeOpen = async () =>
        {
            started.TrySetResult();
            await release.Task;
        };
        DataSpacesViewModel viewModel = CreateViewModel(backend, gate);
        await viewModel.ActivateAsync();

        Task open = viewModel.Spaces[0].OpenCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);

        Assert.True(gate.IsActive);
        Assert.Null(backend.LastOpenRequest);

        release.TrySetResult();
        await open;

        Assert.False(gate.IsActive);
        Assert.Equal(readyId, backend.LastOpenRequest);
    }

    [Fact]
    public async Task Open_blocks_other_rows_and_drops_the_previous_page_feedback_without_releasing_early()
    {
        var id = SpaceId.Parse("45555555-5555-4555-8555-555555555555");
        var other = SpaceId.Parse("46666666-6666-4666-8666-666666666666");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(Entry(id, "First", @"C:\First"), Entry(other, "Other", @"C:\Other"))
        };
        var gate = new RecordingWriteGate();
        var viewModel = CreateViewModel(backend, gate);
        await viewModel.ActivateAsync();
        string before = viewModel.StatusMessage;
        bool otherEnabled = true;
        bool held = false;
        backend.BeforeOpen = () =>
        {
            otherEnabled = viewModel.Spaces[1].OpenCommand.CanExecute(null);
            viewModel.DeactivatePage();
            viewModel.ActivatePage();
            held = gate.IsActive;
            return Task.CompletedTask;
        };

        await viewModel.Spaces[0].OpenCommand.ExecuteAsync(null);

        Assert.False(otherEnabled);
        Assert.True(held);
        Assert.False(gate.IsActive);
        Assert.Equal(id, backend.LastOpenRequest);
        Assert.Equal(before, viewModel.StatusMessage);
        Assert.True(viewModel.Spaces[1].OpenCommand.CanExecute(null));
    }

    [Fact]
    public async Task Open_created_space_still_uses_verified_receipt_if_the_catalog_read_failed()
    {
        var id = SpaceId.Parse("47777777-7777-4777-8777-777777777777");
        var backend = new RecordingDataSpacesBackend { Created = Creation(id, "New", @"C:\Spaces\New") };
        var viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        backend.CatalogError = new InvalidOperationException();
        viewModel.CreateDisplayName = "New";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "New";
        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);

        Assert.True(viewModel.CanOpenCreatedSpace);
        Assert.Contains("space.catalog.load_failed", viewModel.StatusMessage, StringComparison.Ordinal);
        await viewModel.OpenCreatedSpaceCommand.ExecuteAsync(null);
        Assert.Equal(id, backend.LastOpenRequest);
        Assert.Contains("New", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(id.ToString(), viewModel.StatusMessage, StringComparison.Ordinal);
        backend.CatalogError = null;
        await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
        Assert.False(viewModel.CanOpenCreatedSpace);
    }

    [Fact]
    public async Task Open_rejected_gate_prevents_launcher_request()
    {
        SpaceId readyId = SpaceId.Parse(
            "99999999-9999-4999-8999-999999999999");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work"))
        };
        var gate = new RecordingWriteGate();
        DataSpacesViewModel viewModel = CreateViewModel(backend, gate);
        await viewModel.ActivateAsync();
        gate.StopAccepting();

        await viewModel.Spaces[0].OpenCommand.ExecuteAsync(null);

        Assert.Null(backend.LastOpenRequest);
        Assert.Contains(
            "desktop.ui_writes_stopped",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Creation_failure_keeps_phase_registration_and_owned_facts()
    {
        SpaceId actualId = SpaceId.Parse(
            "66666666-6666-4666-8666-666666666666");
        SpaceContext context = Context(actualId, @"C:\Spaces\Work", "Work");
        var failure = new ManagedSpaceCreationServiceException(
            "space.creation.cancelled",
            new ManagedSpaceCreationFacts(
                ManagedSpaceCreationPhase.CloseDatabase,
                ManagedSpaceRegistrationState.Committed,
                ManagedSpaceInitializationState.Incomplete,
                Ready: false,
                Context: context,
                DatabaseWritersClosed: null,
                LeaseReleased: false,
                KnownOwnedPaths: [@"C:\Spaces\Work"],
                InitializationObservationFailure: null),
            new OperationCanceledException(),
            []);
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(),
            CreateError = failure
        };
        DataSpacesViewModel viewModel = CreateViewModel(backend);
        await viewModel.ActivateAsync();
        viewModel.CreateDisplayName = "Work";
        viewModel.CreateParentDirectory = @"C:\Spaces";
        viewModel.CreateDirectoryName = "Work";

        await viewModel.CreateBlankSpaceCommand.ExecuteAsync(null);

        Assert.Contains(
            "space.creation.cancelled",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "Committed",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            actualId.ToString(),
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "Known owned paths retained: 1",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.CreatedSpaceSummaryVisibility);
    }

    [Theory]
    [InlineData(OfflineSpaceRootCheckState.Matched)]
    [InlineData(OfflineSpaceRootCheckState.Mismatch)]
    [InlineData(OfflineSpaceRootCheckState.Unknown)]
    public async Task Offline_root_check_is_one_read_only_entry_comparison(
        OfflineSpaceRootCheckState state)
    {
        SpaceId readyId = SpaceId.Parse(
            "12121212-1212-4212-8212-121212121212");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work")),
            OfflineRootResult = state switch
            {
                OfflineSpaceRootCheckState.Matched => new(
                    state,
                    "space.offline_root.matched",
                    @"\\?\Volume{11111111-1111-1111-1111-111111111111}\Work",
                    true,
                    true),
                OfflineSpaceRootCheckState.Mismatch => new(
                    state,
                    "space.offline_root.physical_identity_mismatch",
                    @"\\?\Volume{22222222-2222-2222-2222-222222222222}\Work",
                    false,
                    null),
                _ => new(
                    state,
                    "space.offline_root.root_unavailable",
                    null,
                    null,
                    null)
            }
        };
        var gate = new RecordingWriteGate();
        var picker = new QueueFolderPicker(
            @"C:\Offline\Work");
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            gate,
            picker);
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel item = Assert.Single(
            viewModel.Spaces);

        await item.CheckOfflineRootCommand.ExecuteAsync(null);

        Assert.Equal(readyId, backend.LastOfflineRootCheck?.SpaceId);
        Assert.Equal(
            @"C:\Offline\Work",
            backend.LastOfflineRootCheck?.CandidateRoot);
        Assert.Equal(1, backend.OfflineRootChecks);
        Assert.Null(backend.LastOpenRequest);
        Assert.False(gate.IsActive);
        Assert.Equal(state, item.OfflineCheckState);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            item.OfflineCheckVisibility);
        Assert.Contains(
            state switch
            {
                OfflineSpaceRootCheckState.Matched => "Match:",
                OfflineSpaceRootCheckState.Mismatch => "Mismatch:",
                _ => "Unable to verify:"
            },
            item.OfflineCheckText,
            StringComparison.Ordinal);
        Assert.Contains(
            backend.OfflineRootResult.ReasonCode,
            item.OfflineCheckText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Offline_root_picker_cancel_does_not_call_backend()
    {
        SpaceId readyId = SpaceId.Parse(
            "13131313-1313-4313-8313-131313131313");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work"))
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            folderPicker: new QueueFolderPicker(
                new string?[] { null }));
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel item = Assert.Single(
            viewModel.Spaces);

        await item.CheckOfflineRootCommand.ExecuteAsync(null);

        Assert.Equal(0, backend.OfflineRootChecks);
        Assert.Equal(
            OfflineSpaceRootCheckState.Unknown,
            item.OfflineCheckState);
        Assert.Contains(
            "Cancelled.",
            item.OfflineCheckText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Offline_root_late_result_is_discarded_after_catalog_refresh()
    {
        SpaceId readyId = SpaceId.Parse(
            "14141414-1414-4414-8414-141414141414");
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work")),
            BeforeOfflineRootCheck = async () =>
            {
                entered.TrySetResult();
                await release.Task;
            },
            OfflineRootResult = new(
                OfflineSpaceRootCheckState.Matched,
                "space.offline_root.matched",
                @"\\?\Volume{33333333-3333-3333-3333-333333333333}\Work",
                true,
                true)
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            folderPicker: new QueueFolderPicker(
                @"C:\Offline\Work"));
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel oldItem = Assert.Single(
            viewModel.Spaces);

        Task check = oldItem.CheckOfflineRootCommand.ExecuteAsync(
            null);
        await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.RefreshCatalogCommand.ExecuteAsync(null);
        release.TrySetResult();
        await check;

        Assert.DoesNotContain(oldItem, viewModel.Spaces);
        Assert.Null(oldItem.OfflineCheckState);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            oldItem.OfflineCheckVisibility);
        Assert.Null(viewModel.Spaces[0].OfflineCheckState);
    }

    [Fact]
    public async Task Offline_root_switching_entry_discards_first_late_result()
    {
        SpaceId firstId = SpaceId.Parse(
            "15151515-1515-4515-8515-151515151515");
        SpaceId secondId = SpaceId.Parse(
            "16161616-1616-4616-8616-161616161616");
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(firstId, "First", @"C:\Spaces\First"),
                Entry(secondId, "Second", @"C:\Spaces\Second")),
            OfflineRootCheckHandler = async (candidate, _) =>
            {
                if (candidate.EndsWith(
                        @"\First",
                        StringComparison.OrdinalIgnoreCase))
                {
                    entered.TrySetResult();
                    await release.Task;
                }
                return new(
                    OfflineSpaceRootCheckState.Matched,
                    "space.offline_root.matched",
                    @"\\?\Volume{44444444-4444-4444-4444-444444444444}\"
                        + Path.GetFileName(candidate),
                    true,
                    true);
            }
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            folderPicker: new QueueFolderPicker(
                @"C:\Offline\First",
                @"C:\Offline\Second"));
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel first = viewModel.Spaces[0];
        DataSpaceCatalogItemViewModel second = viewModel.Spaces[1];

        Task firstCheck = first.CheckOfflineRootCommand.ExecuteAsync(
            null);
        await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await second.CheckOfflineRootCommand.ExecuteAsync(null);
        release.TrySetResult();
        await firstCheck;

        Assert.Null(first.OfflineCheckState);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            first.OfflineCheckVisibility);
        Assert.Equal(
            OfflineSpaceRootCheckState.Matched,
            second.OfflineCheckState);
    }

    [Fact]
    public async Task Offline_picker_cancel_on_page_deactivate_is_not_published()
    {
        SpaceId readyId = SpaceId.Parse(
            "17171717-1717-4717-8717-171717171717");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work"))
        };
        var picker = new BlockingFolderPicker();
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            folderPicker: picker);
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel item = Assert.Single(
            viewModel.Spaces);

        Task check = item.CheckOfflineRootCommand.ExecuteAsync(null);
        await picker.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.DeactivatePage();
        await check.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(0, backend.OfflineRootChecks);
        Assert.Null(item.OfflineCheckState);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            item.OfflineCheckVisibility);
    }

    [Fact]
    public async Task Offline_backend_completion_after_deactivate_is_not_published()
    {
        SpaceId readyId = SpaceId.Parse(
            "18181818-1818-4818-8818-181818181818");
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work")),
            OfflineRootCheckHandler = async (_, _) =>
            {
                entered.TrySetResult();
                await release.Task;
                return new(
                    OfflineSpaceRootCheckState.Matched,
                    "space.offline_root.matched",
                    @"\\?\Volume{55555555-5555-5555-5555-555555555555}\Work",
                    true,
                    true);
            }
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            folderPicker: new QueueFolderPicker(
                @"C:\Offline\Work"));
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel item = Assert.Single(
            viewModel.Spaces);

        Task check = item.CheckOfflineRootCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.DeactivatePage();
        release.TrySetResult();
        await check.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Null(item.OfflineCheckState);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            item.OfflineCheckVisibility);
    }

    [Fact]
    public async Task Offline_backend_runs_off_the_calling_thread()
    {
        SpaceId readyId = SpaceId.Parse(
            "19191919-1919-4919-8919-191919191919");
        int backendThread = 0;
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(readyId, "Work", @"C:\Spaces\Work")),
            OfflineRootCheckHandler = (_, _) =>
            {
                backendThread =
                    Environment.CurrentManagedThreadId;
                return Task.FromResult(
                    new OfflineSpaceRootCheckResult(
                        OfflineSpaceRootCheckState.Matched,
                        "space.offline_root.matched",
                        @"\\?\Volume{66666666-6666-6666-6666-666666666666}\Work",
                        true,
                        true));
            }
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            folderPicker: new QueueFolderPicker(
                @"C:\Offline\Work"));
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel item = Assert.Single(
            viewModel.Spaces);

        Task<int> callingThread = RunOnDedicatedThread(
            async () =>
            {
                int threadId =
                    Environment.CurrentManagedThreadId;
                await item.CheckOfflineRootCommand.ExecuteAsync(null);
                return threadId;
            });
        int callerThread = await callingThread.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.NotEqual(callerThread, backendThread);
        Assert.Equal(
            OfflineSpaceRootCheckState.Matched,
            item.OfflineCheckState);
    }

    [Fact]
    public async Task Rename_requires_the_confirmed_preview_and_refreshes_the_catalog()
    {
        SpaceId currentId = SpaceId.Parse(
            "11111111-1111-4111-8111-111111111111");
        SpaceId targetId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(
                    currentId,
                    "Current",
                    @"C:\Spaces\Current"),
                Entry(
                    targetId,
                    "Target",
                    @"C:\Spaces\Target"))
        };
        ManagedSpaceRenamePreview preview =
            RenamePreview(currentId, targetId);
        backend.RenamePreview = preview;
        backend.RenameResult = new ManagedSpaceRenameResult(
            Completed: true,
            RecoveryRequired: false,
            Code: "space.rename.completed",
            preview.OperationId,
            targetId,
            preview.NewDisplayName,
            preview.OldDescriptorSha256,
            preview.NewDescriptorSha256,
            RegistryGeneration: 8);
        var dialogs = new RecordingRenameDialogs
        {
            Name = preview.NewDisplayName,
            ConfirmRename = true
        };
        var gate = new RecordingWriteGate();
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            gate,
            currentSpace: ManagedCurrent(
                currentId,
                "Current",
                @"C:\Spaces\Current"),
            renameDialogs: dialogs);
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel target =
            Assert.Single(
                viewModel.Spaces,
                item => item.SpaceId == targetId);
        DataSpaceCatalogItemViewModel current =
            Assert.Single(
                viewModel.Spaces,
                item => item.SpaceId == currentId);

        Assert.True(target.CanRename);
        Assert.False(current.CanRename);
        Assert.Equal("Rename", target.RenameLabel);
        await target.RenameCommand.ExecuteAsync(null);

        Assert.Equal(preview, Assert.Single(dialogs.RenameReviews));
        Assert.Equal(preview.ToRequest(), backend.LastRenameRequest);
        Assert.Equal(2, backend.CatalogReads);
        Assert.False(gate.IsActive);
        Assert.Contains(
            preview.NewDisplayName,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rename_confirmation_after_deactivate_never_submits()
    {
        SpaceId currentId = SpaceId.Parse(
            "11111111-1111-4111-8111-111111111111");
        SpaceId targetId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(
                    currentId,
                    "Current",
                    @"C:\Spaces\Current"),
                Entry(
                    targetId,
                    "Target",
                    @"C:\Spaces\Target")),
            RenamePreview =
                RenamePreview(currentId, targetId)
        };
        var dialogs = new BlockingRenameConfirmationDialogs
        {
            Name = "Renamed target"
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            currentSpace: ManagedCurrent(
                currentId,
                "Current",
                @"C:\Spaces\Current"),
            renameDialogs: dialogs);
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel target =
            Assert.Single(
                viewModel.Spaces,
                item => item.SpaceId == targetId);

        Task operation =
            target.RenameCommand.ExecuteAsync(null);
        await dialogs.ConfirmationEntered.Task;
        viewModel.DeactivatePage();
        dialogs.ReleaseConfirmation.TrySetResult(true);
        await operation;

        Assert.Null(backend.LastRenameRequest);
        Assert.Equal(1, backend.CatalogReads);
    }

    [Fact]
    public async Task Rename_preview_for_a_different_target_is_never_confirmed()
    {
        SpaceId currentId = SpaceId.Parse(
            "11111111-1111-4111-8111-111111111111");
        SpaceId targetId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        SpaceId otherId = SpaceId.Parse(
            "33333333-3333-4333-8333-333333333333");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(
                    currentId,
                    "Current",
                    @"C:\Spaces\Current"),
                Entry(
                    targetId,
                    "Target",
                    @"C:\Spaces\Target")),
            RenamePreview =
                RenamePreview(currentId, otherId)
        };
        var dialogs = new RecordingRenameDialogs
        {
            Name = "Renamed target",
            ConfirmRename = true
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            currentSpace: ManagedCurrent(
                currentId,
                "Current",
                @"C:\Spaces\Current"),
            renameDialogs: dialogs);
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel target =
            Assert.Single(
                viewModel.Spaces,
                item => item.SpaceId == targetId);

        await target.RenameCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.RenameReviews);
        Assert.Null(backend.LastRenameRequest);
        Assert.Contains(
            "changed before confirmation",
            viewModel.StatusMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Recovery_rechecks_the_exact_intent_preview_before_submitting()
    {
        SpaceId currentId = SpaceId.Parse(
            "11111111-1111-4111-8111-111111111111");
        SpaceId targetId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        Guid operationId = Guid.Parse(
            "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var pending = new PendingManagedSpaceRename(
            operationId,
            currentId,
            "Target",
            "Renamed target",
            new string('D', 64),
            "space.rename.intent_prepared");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(
                    currentId,
                    "Current",
                    @"C:\Spaces\Current"),
                Entry(
                    targetId,
                    "Target",
                    @"C:\Spaces\Target",
                    SpaceCatalogEntryState.Unknown,
                    "space.initialization_unknown",
                    pending)),
            RecoveryPreview =
                new ManagedSpaceRenameRecoveryPreview(
                    operationId,
                    currentId,
                    targetId,
                    "Target",
                    "Renamed target",
                    @"C:\Spaces\Target",
                    new RootIdentity(
                        1,
                        new string('A', 32)),
                    new string('B', 64),
                    new string('D', 64),
                    new string('E', 64),
                    BaseRegistryGeneration: 7,
                    BaseRegistrySha256: new string('F', 64),
                    "space.rename.recovery_confirmation_required",
                    CanRecover: true),
            RecoveryResult = new ManagedSpaceRenameResult(
                Completed: true,
                RecoveryRequired: false,
                Code: "space.rename.completed",
                operationId,
                targetId,
                "Renamed target",
                new string('B', 64),
                new string('D', 64),
                RegistryGeneration: 8)
        };
        var dialogs = new RecordingRenameDialogs
        {
            ConfirmRecovery = true
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            currentSpace: ManagedCurrent(
                currentId,
                "Current",
                @"C:\Spaces\Current"),
            renameDialogs: dialogs);
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel target =
            Assert.Single(
                viewModel.Spaces,
                item => item.SpaceId == targetId);

        Assert.True(target.CanRecoverRename);
        Assert.False(target.CanRename);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            target.RecoverRenameVisibility);
        await target.RecoverRenameCommand.ExecuteAsync(null);

        Assert.Equal(
            backend.RecoveryPreview,
            Assert.Single(dialogs.RecoveryReviews));
        Assert.Equal(
            backend.RecoveryPreview!.ToRequest(),
            backend.LastRecoveryRequest);
        Assert.Equal(2, backend.CatalogReads);
    }

    [Fact]
    public async Task Unrecoverable_pending_intent_never_opens_confirmation()
    {
        SpaceId currentId = SpaceId.Parse(
            "11111111-1111-4111-8111-111111111111");
        SpaceId targetId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        Guid operationId = Guid.Parse(
            "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var pending = new PendingManagedSpaceRename(
            operationId,
            currentId,
            "Target",
            "Later target",
            new string('D', 64),
            "space.rename.completed_replay_conflict");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(
                    currentId,
                    "Current",
                    @"C:\Spaces\Current"),
                Entry(
                    targetId,
                    "Later target",
                    @"C:\Spaces\Target",
                    SpaceCatalogEntryState.Unavailable,
                    "space.catalog_descriptor_id_or_hash_conflict",
                    pending)),
            RecoveryPreview =
                new ManagedSpaceRenameRecoveryPreview(
                    operationId,
                    currentId,
                    targetId,
                    "Target",
                    "Later target",
                    @"C:\Spaces\Target",
                    new RootIdentity(
                        1,
                        new string('A', 32)),
                    new string('B', 64),
                    new string('D', 64),
                    new string('E', 64),
                    BaseRegistryGeneration: 7,
                    BaseRegistrySha256: new string('F', 64),
                    "space.rename.completed_replay_conflict",
                    CanRecover: false)
        };
        var dialogs = new RecordingRenameDialogs
        {
            ConfirmRecovery = true
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            currentSpace: ManagedCurrent(
                currentId,
                "Current",
                @"C:\Spaces\Current"),
            renameDialogs: dialogs);
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel target =
            Assert.Single(
                viewModel.Spaces,
                item => item.SpaceId == targetId);

        Assert.Equal("Later target", target.DisplayName);
        await target.RecoverRenameCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.RecoveryReviews);
        Assert.Null(backend.LastRecoveryRequest);
        Assert.Contains(
            "cannot be recovered",
            viewModel.StatusMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Pending_rename_names_its_initiating_space_on_another_host()
    {
        SpaceId initiatingId = SpaceId.Parse(
            "11111111-1111-4111-8111-111111111111");
        SpaceId currentId = SpaceId.Parse(
            "33333333-3333-4333-8333-333333333333");
        SpaceId targetId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        Guid operationId = Guid.Parse(
            "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var pending = new PendingManagedSpaceRename(
            operationId,
            initiatingId,
            "Target",
            "Renamed target",
            new string('D', 64),
            "space.rename.intent_prepared");
        var backend = new RecordingDataSpacesBackend
        {
            Catalog = HealthyCatalog(
                Entry(
                    currentId,
                    "Other current",
                    @"C:\Spaces\Other"),
                Entry(
                    targetId,
                    "Renamed target",
                    @"C:\Spaces\Target",
                    SpaceCatalogEntryState.Unavailable,
                    "space.catalog_descriptor_id_or_hash_conflict",
                    pending))
        };
        DataSpacesViewModel viewModel = CreateViewModel(
            backend,
            currentSpace: ManagedCurrent(
                currentId,
                "Other current",
                @"C:\Spaces\Other"));
        await viewModel.ActivateAsync();
        DataSpaceCatalogItemViewModel target =
            Assert.Single(
                viewModel.Spaces,
                item => item.SpaceId == targetId);

        Assert.False(target.CanRecoverRename);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            target.RecoverRenameVisibility);
        Assert.Contains(
            initiatingId.ToString(),
            target.PendingRenameText,
            StringComparison.Ordinal);
        Assert.Contains(
            operationId.ToString("D"),
            target.PendingRenameText,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Ready_catalog_entries_cannot_carry_pending_rename()
    {
        SpaceId targetId = SpaceId.Parse(
            "22222222-2222-4222-8222-222222222222");
        ArgumentException failure =
            Assert.Throws<ArgumentException>(() =>
                Entry(
                    targetId,
                    "Renamed target",
                    @"C:\Spaces\Target",
                    SpaceCatalogEntryState.Ready,
                    "space.catalog_ready_observed",
                    new PendingManagedSpaceRename(
                        Guid.Parse(
                            "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
                        SpaceId.Parse(
                            "11111111-1111-4111-8111-111111111111"),
                        "Target",
                        "Renamed target",
                        new string('D', 64),
                        "space.rename.intent_prepared")));

        Assert.Equal(
            "space.catalog_entry_shape",
            failure.Message);
    }

    [Fact]
    public void Data_spaces_tab_is_fourth_and_exposes_backup_and_restore_actions()
    {
        XDocument page = XDocument.Load(FindFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Pages/SettingsPage.xaml"));
        XElement[] tabs =
        [
            .. page.Descendants()
                .Where(element => element.Name.LocalName == "TabViewItem")
        ];

        Assert.Equal(4, tabs.Length);
        Assert.Equal(
            "DataSpacesTab",
            tabs[3].Attribute("AutomationProperties.AutomationId")?.Value);
        string xml = page.ToString();
        Assert.Contains("RefreshDataSpaces", xml, StringComparison.Ordinal);
        Assert.Contains(
            "CheckOfflineRootAutomationId",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "CheckOfflineRootCommand",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "RenameAutomationId",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "RenameCommand",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "RecoverRenameAutomationId",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "RecoverRenameCommand",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "PendingRenameText",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.LiveSetting=\"Polite\"",
            xml,
            StringComparison.Ordinal);
        Assert.Contains("CreateBlankSpace", xml, StringComparison.Ordinal);
        Assert.Contains("OpenCreatedSpace", xml, StringComparison.Ordinal);
        Assert.Contains(
            "CreateDataProtectionBackup",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "InspectCreatedDataProtectionBackup",
            xml,
            StringComparison.Ordinal);
        Assert.Contains(
            "PrepareDataProtectionRestore",
            xml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Production_backend_and_settings_activation_keep_catalog_lazy()
    {
        string backend = File.ReadAllText(FindFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Services/"
            + "DataSpacesDesktopServices.cs"));
        string composition = File.ReadAllText(FindFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Composition/"
            + "DesktopCompositionRoot.cs"));
        string codeBehind = File.ReadAllText(FindFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Pages/"
            + "SettingsPage.xaml.cs"));

        Assert.Contains(
            "Lazy<JsonRootClaimCoordinator>",
            backend,
            StringComparison.Ordinal);
        Assert.Contains(
            "PreviewRenameAsync",
            backend,
            StringComparison.Ordinal);
        Assert.Contains(
            "IManagedSpaceRenameDialogService",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "CurrentUserSpaceServicesFactory.CreateProduction",
            composition,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "ReadCatalogAsync();",
            backend,
            StringComparison.Ordinal);
        Assert.Contains(
            "await DataSpaces.ActivateAsync();",
            codeBehind,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Rename_copy_and_dialog_layout_show_only_user_verifiable_facts()
    {
        string[] keys =
        [
            UiTextKey.DataSpacesRenameConfirmationWarning,
            UiTextKey.DataSpacesRenameRecoveryWarning
        ];
        IUiStringProvider chinese =
            UiStringTestData.FromResources("zh-Hans", keys);
        string confirm =
            chinese.Get(
                UiTextKey.DataSpacesRenameConfirmationWarning);
        string recovery =
            chinese.Get(
                UiTextKey.DataSpacesRenameRecoveryWarning);
        Assert.Contains("空间 ID", confirm, StringComparison.Ordinal);
        Assert.Contains("不会移动数据库或原件", confirm, StringComparison.Ordinal);
        Assert.Contains("旧名→新名", recovery, StringComparison.Ordinal);
        Assert.Contains("只清除待恢复提示", recovery, StringComparison.Ordinal);

        string dialog = File.ReadAllText(FindFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Dialogs/"
            + "WindowsManagedSpaceRenameDialogService.cs"));
        Assert.Contains("ScrollViewer", dialog, StringComparison.Ordinal);
        Assert.Contains(
            "MaxHeight = 560",
            dialog,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "MinWidth = 500",
            dialog,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Data_spaces_offline_check_scope_follows_page_tab_lifecycle()
    {
        string codeBehind = File.ReadAllText(FindFile(
            "apps/media-desktop/src/TraceFold.Media.Desktop/Pages/"
            + "SettingsPage.xaml.cs"));

        Assert.Contains(
            "DataSpaces.ActivatePage();",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "DataSpaces.DeactivatePage();",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains(
            "private async void OnUnloaded",
            codeBehind,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Every_data_spaces_key_is_bilingual_with_matching_placeholders()
    {
        string[] keys =
        [
            .. typeof(UiTextKey)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                .Select(field => (string)field.GetRawConstantValue()!)
                .Where(value => value.StartsWith(
                    "DataSpaces",
                    StringComparison.Ordinal))
        ];
        IUiStringProvider english =
            UiStringTestData.FromResources("en-US", keys);
        IUiStringProvider chinese =
            UiStringTestData.FromResources("zh-Hans", keys);

        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            string en = english.Get(key);
            string zh = chinese.Get(key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
            Assert.Equal(
                Placeholders(en),
                Placeholders(zh));
        }
    }

    private static DataSpacesViewModel CreateViewModel(
        RecordingDataSpacesBackend backend,
        RecordingWriteGate? gate = null,
        IFolderPicker? folderPicker = null,
        DesktopSpaceIdentity? currentSpace = null,
        IManagedSpaceRenameDialogService? renameDialogs = null) =>
        new(
            backend,
            gate ?? new RecordingWriteGate(),
            folderPicker ?? new NullFolderPicker(),
            new AppDataPaths(
                @"C:\TraceFold\data",
                @"C:\TraceFold\data\media-desktop.db",
                @"C:\TraceFold\data\logs",
                @"C:\TraceFold\data\work"),
            currentSpace
                ?? new DesktopSpaceIdentity(
                    ManagedContext: null),
            UiStringTestData.FromResources("en-US"),
            renameDialogs
                ?? new CancellingRenameDialogs());

    private static Task<T> RunOnDedicatedThread<T>(
        Func<Task<T>> action)
    {
        var completion = new TaskCompletionSource<T>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.TrySetResult(
                    action().GetAwaiter().GetResult());
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        })
        {
            IsBackground = true
        };
        thread.Start();
        return completion.Task;
    }

    private static SpaceCatalogSnapshot HealthyCatalog(
        params SpaceCatalogEntry[] entries) =>
        new(
            SpaceCatalogNamespaceState.Healthy,
            "space.registry.healthy",
            1,
            new string('A', 64),
            entries);

    private static SpaceCatalogEntry Entry(
        SpaceId id,
        string name,
        string root,
        SpaceCatalogEntryState state = SpaceCatalogEntryState.Ready,
        string reason = "space.entry.ready",
        PendingManagedSpaceRename? pendingRename = null) =>
        new(
            id,
            root,
            state == SpaceCatalogEntryState.Ready ? name : null,
            state == SpaceCatalogEntryState.Ready ? root : null,
            state,
            reason,
            pendingRename);

    private static DesktopSpaceIdentity ManagedCurrent(
        SpaceId id,
        string name,
        string root) =>
        new(Context(id, root, name));

    private static ManagedSpaceRenamePreview RenamePreview(
        SpaceId currentId,
        SpaceId targetId) =>
        new(
            Guid.Parse(
                "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
            currentId,
            targetId,
            "Target",
            "Renamed target",
            @"C:\Spaces\Target",
            new RootIdentity(
                1,
                new string('A', 32)),
            new string('B', 64),
            new string('D', 64),
            new string('E', 64),
            BaseRegistryGeneration: 7,
            BaseRegistrySha256: new string('F', 64),
            CanApply: true,
            ReasonCode: "space.rename.preview_ready");

    private static ManagedSpaceCreationResult Creation(
        SpaceId id,
        string displayName,
        string root)
    {
        var context = new SpaceContext(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                root,
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));
        return new ManagedSpaceCreationResult(
            context,
            new AppDataPaths(
                root,
                Path.Combine(root, "database", "space.db"),
                Path.Combine(root, "logs"),
                Path.Combine(root, "work")),
            new ManagedSpaceCreationFacts(
                ManagedSpaceCreationPhase.Ready,
                ManagedSpaceRegistrationState.Committed,
                ManagedSpaceInitializationState.Ready,
                Ready: true,
                Context: context,
                DatabaseWritersClosed: true,
                LeaseReleased: true,
                KnownOwnedPaths: [],
                InitializationObservationFailure: null));
    }

    private static SpaceContext Context(
        SpaceId id,
        string root,
        string displayName) =>
        new(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                root,
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));

    private static string FindFile(string relativePath)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string path = Path.Combine(
                current.FullName,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                return path;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(relativePath);
    }

    private static string[] Placeholders(string value) =>
        [.. Regex.Matches(value, @"\{\d+\}")
            .Select(match => match.Value)
            .Order(StringComparer.Ordinal)];

    private sealed class RecordingDataSpacesBackend : IDataSpacesBackend
    {
        public SpaceCatalogSnapshot Catalog { get; set; } =
            HealthyCatalog();

        public ManagedSpaceCreationResult? Created { get; set; }

        public Exception? CreateError { get; set; }

        public Exception? CatalogError { get; set; }

        public int CatalogReads { get; private set; }

        public ManagedSpaceCreationRequest? LastCreationRequest
        {
            get;
            private set;
        }

        public SpaceId? LastOpenRequest { get; private set; }

        public OfflineSpaceRootCheckResult OfflineRootResult
        {
            get;
            set;
        } = new(
            OfflineSpaceRootCheckState.Unknown,
            "space.offline_root.unknown",
            null,
            null,
            null);

        public (SpaceId SpaceId, string CandidateRoot)?
            LastOfflineRootCheck
        {
            get;
            private set;
        }

        public int OfflineRootChecks { get; private set; }

        public Func<Task>? BeforeOfflineRootCheck { get; set; }

        public Func<string, CancellationToken,
            Task<OfflineSpaceRootCheckResult>>?
            OfflineRootCheckHandler { get; set; }

        public Func<Task>? BeforeCreate { get; set; }

        public Func<Task>? BeforeOpen { get; set; }

        public ManagedSpaceRenamePreview? RenamePreview
        {
            get;
            set;
        }

        public ManagedSpaceRenameResult? RenameResult
        {
            get;
            set;
        }

        public ManagedSpaceRenameRecoveryPreview?
            RecoveryPreview
        {
            get;
            set;
        }

        public ManagedSpaceRenameResult? RecoveryResult
        {
            get;
            set;
        }

        public ManagedSpaceRenameRequest? LastRenameRequest
        {
            get;
            private set;
        }

        public ManagedSpaceRenameRecoveryRequest?
            LastRecoveryRequest
        {
            get;
            private set;
        }

        public async ValueTask<SpaceCatalogSnapshot> ReadCatalogAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CatalogReads++;
            if (CatalogError is { } error)
                throw error;
            return await Task.FromResult(Catalog);
        }

        public async Task<ManagedSpaceCreationResult> CreateBlankSpaceAsync(
            ManagedSpaceCreationRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BeforeCreate is not null)
            {
                await BeforeCreate();
            }

            LastCreationRequest = request;
            if (CreateError is not null)
            {
                throw CreateError;
            }

            return Created
                ?? throw new InvalidOperationException("No creation result.");
        }

        public async Task<ManagedSpaceLaunchRequestResult> RequestOpenAsync(
            SpaceId spaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BeforeOpen is not null)
            {
                await BeforeOpen();
            }

            LastOpenRequest = spaceId;
            return new ManagedSpaceLaunchRequestResult(true, null);
        }

        public async ValueTask<OfflineSpaceRootCheckResult>
            CheckOfflineRootAsync(
                SpaceId spaceId,
                string candidateRoot,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BeforeOfflineRootCheck is not null)
            {
                await BeforeOfflineRootCheck();
            }
            OfflineRootChecks++;
            LastOfflineRootCheck = (spaceId, candidateRoot);
            return OfflineRootCheckHandler is null
                ? OfflineRootResult
                : await OfflineRootCheckHandler(
                    candidateRoot,
                    cancellationToken);
        }

        public ValueTask<ManagedSpaceRenamePreview>
            PreviewRenameAsync(
                SpaceId currentSpaceId,
                SpaceId targetSpaceId,
                string newDisplayName,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(
                RenamePreview
                ?? throw new InvalidOperationException(
                    "No rename preview."));
        }

        public Task<ManagedSpaceRenameResult> RenameAsync(
            ManagedSpaceRenameRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastRenameRequest = request;
            return Task.FromResult(
                RenameResult
                ?? throw new InvalidOperationException(
                    "No rename result."));
        }

        public ValueTask<ManagedSpaceRenameRecoveryPreview?>
            PreviewRenameRecoveryAsync(
                SpaceId currentSpaceId,
                SpaceId targetSpaceId,
                Guid operationId,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(
                RecoveryPreview);
        }

        public Task<ManagedSpaceRenameResult>
            RecoverRenameAsync(
                ManagedSpaceRenameRecoveryRequest request,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastRecoveryRequest = request;
            return Task.FromResult(
                RecoveryResult
                ?? throw new InvalidOperationException(
                    "No recovery result."));
        }
    }

    private sealed class CancellingRenameDialogs
        : IManagedSpaceRenameDialogService
    {
        public Task<string?> PromptDisplayNameAsync(
            ManagedSpaceRenameNameRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task<bool> ConfirmRenameAsync(
            ManagedSpaceRenamePreview preview,
            string currentSpaceName,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<bool> ConfirmRecoveryAsync(
            ManagedSpaceRenameRecoveryPreview preview,
            string currentSpaceName,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class RecordingRenameDialogs
        : IManagedSpaceRenameDialogService
    {
        public string? Name { get; set; }

        public bool ConfirmRename { get; set; }

        public bool ConfirmRecovery { get; set; }

        public List<ManagedSpaceRenameNameRequest> NameRequests
        {
            get;
        } = [];

        public List<ManagedSpaceRenamePreview> RenameReviews
        {
            get;
        } = [];

        public List<ManagedSpaceRenameRecoveryPreview>
            RecoveryReviews
        {
            get;
        } = [];

        public Task<string?> PromptDisplayNameAsync(
            ManagedSpaceRenameNameRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NameRequests.Add(request);
            return Task.FromResult(Name);
        }

        public Task<bool> ConfirmRenameAsync(
            ManagedSpaceRenamePreview preview,
            string currentSpaceName,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RenameReviews.Add(preview);
            return Task.FromResult(ConfirmRename);
        }

        public Task<bool> ConfirmRecoveryAsync(
            ManagedSpaceRenameRecoveryPreview preview,
            string currentSpaceName,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RecoveryReviews.Add(preview);
            return Task.FromResult(ConfirmRecovery);
        }
    }

    private sealed class BlockingRenameConfirmationDialogs
        : IManagedSpaceRenameDialogService
    {
        public string? Name { get; set; }

        public TaskCompletionSource ConfirmationEntered
        {
            get;
        } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> ReleaseConfirmation
        {
            get;
        } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string?> PromptDisplayNameAsync(
            ManagedSpaceRenameNameRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(Name);

        public async Task<bool> ConfirmRenameAsync(
            ManagedSpaceRenamePreview preview,
            string currentSpaceName,
            CancellationToken cancellationToken)
        {
            ConfirmationEntered.TrySetResult();
            return await ReleaseConfirmation.Task.WaitAsync(
                cancellationToken);
        }

        public Task<bool> ConfirmRecoveryAsync(
            ManagedSpaceRenameRecoveryPreview preview,
            string currentSpaceName,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class RecordingWriteGate : IUiWriteGate
    {
        private bool _accepting = true;

        public bool IsActive { get; private set; }

        public IMediaOperationLease Begin(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_accepting)
            {
                throw new MediaOperationRejectedException();
            }

            Assert.False(IsActive);
            IsActive = true;
            return new Lease(this);
        }

        public void StopAccepting()
        {
            _accepting = false;
        }

        private sealed class Lease(RecordingWriteGate owner)
            : IMediaOperationLease
        {
            public CancellationToken CancellationToken => CancellationToken.None;

            public ValueTask DisposeAsync()
            {
                owner.IsActive = false;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class NullFolderPicker : IFolderPicker
    {
        public Task<string?> PickFolderAsync(
            string title,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }

    private sealed class QueueFolderPicker : IFolderPicker
    {
        private readonly Queue<string?> _values;

        public QueueFolderPicker(params string?[] values)
        {
            _values = new Queue<string?>(values);
        }

        public Task<string?> PickFolderAsync(
            string title,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                _values.Count == 0 ? null : _values.Dequeue());
        }
    }

    private sealed class DeferredCreateFolderPicker : IFolderPicker
    {
        public TaskCompletionSource<string?> Choice { get; set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count { get; private set; }
        public CancellationToken Token { get; private set; }

        public Task<string?> PickFolderAsync(string title, CancellationToken cancellationToken)
        {
            Count++;
            Token = cancellationToken;
            return Choice.Task;
        }
    }

    private sealed class BlockingFolderPicker : IFolderPicker
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string?> PickFolderAsync(
            string title,
            CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);
            return null;
        }
    }
}
