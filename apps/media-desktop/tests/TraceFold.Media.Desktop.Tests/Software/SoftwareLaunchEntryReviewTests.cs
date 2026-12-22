using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Software;

public sealed class SoftwareLaunchEntryReviewTests
{
    private static readonly Guid AssetId =
        Guid.Parse("21000000-0000-0000-0000-000000000002");
    private static readonly Guid OtherAssetId =
        Guid.Parse("21000000-0000-0000-0000-000000000003");

    [Fact]
    public async Task Exact_entry_is_verified_but_requires_explicit_choice_and_keeps_original_start_request()
    {
        SoftwareLaunchTarget target = Target();
        var binding = new SoftwareLaunchEntryBinding(
            target,
            1,
            "second.exe");
        var reader = new ScriptedChoiceReader
        {
            Handler = _ => Task.FromResult(Choices(
                target,
                new SoftwareLaunchChoice(0, "first.exe"),
                new SoftwareLaunchChoice(1, "second.exe"),
                new SoftwareLaunchChoice(2, "second.exe")))
        };
        var service = new RecordingLaunchService();
        IUiStringProvider strings = Strings();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            service,
            strings);

        await viewModel.LoadEntryReviewAsync(
            binding,
            TestContext.Current.CancellationToken);

        ReaderCall call = Assert.Single(reader.Calls);
        Assert.Equal(target.AssetId, call.AssetId);
        Assert.Equal(target.MetadataVersion, call.MetadataVersion);
        Assert.Equal(target.LifecycleVersion!.Value, call.LifecycleVersion);
        SoftwareLaunchChoiceItem choice = Assert.Single(viewModel.Choices);
        Assert.Equal(1, choice.Ordinal);
        Assert.Equal("second.exe", choice.SafeLabel);
        Assert.Equal("2. second.exe", choice.DisplayLabel);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.Equal("2. second.exe", viewModel.VerifiedEntryText);
        Assert.Equal(
            Visibility.Visible,
            viewModel.VerifiedEntryVisibility);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchReady),
            viewModel.StatusMessage);
        Assert.Equal(0, service.StartCalls);
        viewModel.StartCommand.Execute(null);
        Assert.Equal(0, service.StartCalls);

        viewModel.SelectedChoice = choice;
        Assert.True(viewModel.CanStart);
        Assert.True(viewModel.StartCommand.CanExecute(null));
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchSelectionReady),
            viewModel.StatusMessage);
        await viewModel.StartCommand.ExecuteAsync(null);

        StartCall started = Assert.Single(service.Calls);
        Assert.Equal(target.AssetId, started.Request.AssetId);
        Assert.Equal(
            target.MetadataVersion,
            started.Request.ExpectedMetadataVersion);
        Assert.Equal(
            target.LifecycleVersion!.Value,
            started.Request.ExpectedLifecycleVersion);
        Assert.Equal(1, started.Request.LaunchOrdinal);
        Assert.True(viewModel.WasStarted);
        Assert.False(viewModel.WasExisting);
    }

    [Fact]
    public async Task Refresh_revokes_selection_and_replaces_the_verified_choice()
    {
        SoftwareLaunchTarget target = Target();
        var binding = new SoftwareLaunchEntryBinding(
            target,
            1,
            "second.exe");
        var reader = new ScriptedChoiceReader
        {
            Handler = _ => Task.FromResult(Choices(
                target,
                new SoftwareLaunchChoice(0, "first.exe"),
                new SoftwareLaunchChoice(1, "second.exe")))
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            service,
            Strings());
        await viewModel.LoadEntryReviewAsync(
            binding,
            TestContext.Current.CancellationToken);
        SoftwareLaunchChoiceItem firstVerified =
            Assert.Single(viewModel.Choices);
        viewModel.SelectedChoice = firstVerified;
        Assert.True(viewModel.CanStart);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, reader.Calls.Count);
        SoftwareLaunchChoiceItem refreshed =
            Assert.Single(viewModel.Choices);
        Assert.NotSame(firstVerified, refreshed);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.Equal("2. second.exe", viewModel.VerifiedEntryText);
        Assert.Equal(
            Visibility.Visible,
            viewModel.VerifiedEntryVisibility);
        viewModel.SelectedChoice = firstVerified;
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.Equal(0, service.StartCalls);

        viewModel.SelectedChoice = refreshed;
        Assert.True(viewModel.CanStart);
    }

    [Fact]
    public async Task Refresh_mismatch_clears_choices_and_never_falls_back_to_another_entry()
    {
        SoftwareLaunchTarget target = Target();
        var binding = new SoftwareLaunchEntryBinding(
            target,
            1,
            "second.exe");
        int reads = 0;
        var reader = new ScriptedChoiceReader
        {
            Handler = _ =>
            {
                reads++;
                return Task.FromResult(reads switch
                {
                    1 => Choices(
                        target,
                        new SoftwareLaunchChoice(0, "other.exe"),
                        new SoftwareLaunchChoice(1, "second.exe"),
                        new SoftwareLaunchChoice(2, "third.exe")),
                    2 => Choices(
                        target,
                        new SoftwareLaunchChoice(0, "other.exe"),
                        new SoftwareLaunchChoice(1, "renamed.exe"),
                        new SoftwareLaunchChoice(2, "third.exe")),
                    _ => Choices(
                        target,
                        new SoftwareLaunchChoice(0, "other.exe"),
                        new SoftwareLaunchChoice(1, "second.exe"),
                        new SoftwareLaunchChoice(2, "third.exe"))
                });
            }
        };
        var service = new RecordingLaunchService();
        IUiStringProvider strings = Strings();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            service,
            strings);
        await viewModel.LoadEntryReviewAsync(
            binding,
            TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = Assert.Single(viewModel.Choices);
        Assert.True(viewModel.CanStart);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.Choices);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.False(viewModel.StartCommand.CanExecute(null));
        Assert.Empty(viewModel.VerifiedEntryText);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.VerifiedEntryVisibility);
        Assert.Equal(
            WindowsSoftwareLaunchDialogService.EntryBindingChangedCode,
            viewModel.LastErrorCode);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchChanged),
            viewModel.StatusMessage);
        Assert.Equal(0, service.StartCalls);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        SoftwareLaunchChoiceItem recovered =
            Assert.Single(viewModel.Choices);
        Assert.Equal(1, recovered.Ordinal);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.Equal("2. second.exe", viewModel.VerifiedEntryText);
        Assert.Equal(0, service.StartCalls);
    }

    [Fact]
    public async Task Review_rejects_identity_or_exact_entry_mismatch_without_start()
    {
        SoftwareLaunchTarget target = Target();
        var binding = new SoftwareLaunchEntryBinding(
            target,
            1,
            "second.exe");
        var variants = new (string Name, SoftwareLaunchChoices Choices)[]
        {
            ("other-asset", Choices(
                new SoftwareLaunchTarget(OtherAssetId, 7, 11),
                new SoftwareLaunchChoice(1, "second.exe"))),
            ("other-metadata", new SoftwareLaunchChoices(
                target.AssetId, 8, 11,
                Array.AsReadOnly(new[]
                {
                    new SoftwareLaunchChoice(1, "second.exe")
                }))),
            ("other-lifecycle", new SoftwareLaunchChoices(
                target.AssetId, 7, 12,
                Array.AsReadOnly(new[]
                {
                    new SoftwareLaunchChoice(1, "second.exe")
                }))),
            ("missing-ordinal", Choices(
                target,
                new SoftwareLaunchChoice(0, "second.exe"))),
            ("different-label", Choices(
                target,
                new SoftwareLaunchChoice(1, "other.exe"))),
            ("duplicate-ordinal", Choices(
                target,
                new SoftwareLaunchChoice(1, "second.exe"),
                new SoftwareLaunchChoice(1, "second.exe"))),
            ("null-entry", new SoftwareLaunchChoices(
                target.AssetId, 7, 11,
                Array.AsReadOnly(new SoftwareLaunchChoice[]
                {
                    null!
                })))
        };

        foreach ((string name,
            SoftwareLaunchChoices choices) in variants)
        {
            var reader = new ScriptedChoiceReader
            {
                Handler = _ => Task.FromResult(choices)
            };
            var service = new RecordingLaunchService();
            var viewModel = new SoftwareLaunchDialogViewModel(
                reader,
                service,
                Strings());

            await viewModel.LoadEntryReviewAsync(
                binding,
                TestContext.Current.CancellationToken);

            Assert.Empty(viewModel.Choices);
            Assert.Null(viewModel.SelectedChoice);
            Assert.False(viewModel.CanStart, name);
            Assert.False(
                viewModel.StartCommand.CanExecute(null),
                name);
            Assert.Empty(viewModel.VerifiedEntryText);
            Assert.Equal(
                Visibility.Collapsed,
                viewModel.VerifiedEntryVisibility);
            Assert.Equal(
                WindowsSoftwareLaunchDialogService.EntryBindingChangedCode,
                viewModel.LastErrorCode);
            Assert.Equal(0, service.StartCalls);
        }
    }

    [Fact]
    public async Task Invalid_binding_or_target_does_not_read_or_enable_start()
    {
        SoftwareLaunchTarget target = Target();
        SoftwareLaunchEntryBinding[] invalidBindings =
        [
            new(target, -1, "safe.exe"),
            new(target, 0, string.Empty),
            new(target, 0, null!)
        ];
        foreach (SoftwareLaunchEntryBinding binding in invalidBindings)
        {
            var reader = new ScriptedChoiceReader();
            var service = new RecordingLaunchService();
            var viewModel = new SoftwareLaunchDialogViewModel(
                reader,
                service,
                Strings());

            await viewModel.LoadEntryReviewAsync(
                binding,
                TestContext.Current.CancellationToken);

            Assert.Empty(reader.Calls);
            Assert.Empty(viewModel.Choices);
            Assert.Null(viewModel.SelectedChoice);
            Assert.False(viewModel.CanStart);
            Assert.Equal(
                WindowsSoftwareLaunchDialogService.EntryBindingChangedCode,
                viewModel.LastErrorCode);
            Assert.Equal(0, service.StartCalls);
        }

        var invalidTarget = new SoftwareLaunchTarget(
            Guid.Empty,
            7,
            11);
        var invalidTargetBinding = new SoftwareLaunchEntryBinding(
            invalidTarget,
            0,
            "safe.exe");
        var targetReader = new ScriptedChoiceReader();
        var targetService = new RecordingLaunchService();
        var targetViewModel = new SoftwareLaunchDialogViewModel(
            targetReader,
            targetService,
            Strings());
        await targetViewModel.LoadEntryReviewAsync(
            invalidTargetBinding,
            TestContext.Current.CancellationToken);
        Assert.Empty(targetReader.Calls);
        Assert.Empty(targetViewModel.Choices);
        Assert.Equal(
            WindowsSoftwareLaunchDialogService.TargetUnavailableCode,
            targetViewModel.LastErrorCode);
        Assert.False(targetViewModel.CanStart);
        Assert.Equal(0, targetService.StartCalls);
    }

    [Fact]
    public async Task Late_result_from_previous_target_or_refresh_cannot_replace_current_entry()
    {
        SoftwareLaunchTarget firstTarget = Target();
        SoftwareLaunchTarget secondTarget = new(
            OtherAssetId,
            7,
            11);
        var firstBinding = new SoftwareLaunchEntryBinding(
            firstTarget,
            1,
            "old.exe");
        var secondBinding = new SoftwareLaunchEntryBinding(
            secondTarget,
            1,
            "new.exe");
        var firstEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource<SoftwareLaunchChoices>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScriptedChoiceReader
        {
            Handler = async call =>
            {
                if (call.AssetId == firstTarget.AssetId)
                {
                    firstEntered.TrySetResult();
                    return await firstRelease.Task;
                }

                return Choices(
                    secondTarget,
                    new SoftwareLaunchChoice(0, "other.exe"),
                    new SoftwareLaunchChoice(1, "new.exe"));
            }
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            service,
            Strings());

        Task firstLoad = viewModel.LoadEntryReviewAsync(
            firstBinding,
            TestContext.Current.CancellationToken);
        await firstEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.LoadEntryReviewAsync(
            secondBinding,
            TestContext.Current.CancellationToken);
        Assert.Equal("2. new.exe", viewModel.VerifiedEntryText);
        SoftwareLaunchChoiceItem current =
            Assert.Single(viewModel.Choices);

        firstRelease.SetResult(Choices(
            firstTarget,
            new SoftwareLaunchChoice(1, "old.exe")));
        await firstLoad.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Same(current, Assert.Single(viewModel.Choices));
        Assert.Equal("2. new.exe", viewModel.VerifiedEntryText);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.Equal(0, service.StartCalls);

        int refreshReads = 0;
        var refreshEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshRelease =
            new TaskCompletionSource<SoftwareLaunchChoices>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshReader = new ScriptedChoiceReader
        {
            Handler = async _ =>
            {
                refreshReads++;
                if (refreshReads == 1)
                {
                    refreshEntered.TrySetResult();
                    return await refreshRelease.Task;
                }

                return Choices(
                    secondTarget,
                    new SoftwareLaunchChoice(1, "new.exe"));
            }
        };
        var refreshViewModel = new SoftwareLaunchDialogViewModel(
            refreshReader,
            service,
            Strings());
        Task staleRefresh = refreshViewModel.LoadEntryReviewAsync(
            secondBinding,
            TestContext.Current.CancellationToken);
        await refreshEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await refreshViewModel.LoadEntryReviewAsync(
            secondBinding,
            TestContext.Current.CancellationToken);
        SoftwareLaunchChoiceItem newest =
            Assert.Single(refreshViewModel.Choices);
        refreshViewModel.SelectedChoice = newest;
        Assert.True(refreshViewModel.CanStart);
        refreshRelease.SetResult(Choices(
            secondTarget,
            new SoftwareLaunchChoice(1, "new.exe")));
        await staleRefresh.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.Same(newest, Assert.Single(refreshViewModel.Choices));
        Assert.Same(newest, refreshViewModel.SelectedChoice);
        Assert.True(refreshViewModel.CanStart);
    }

    [Fact]
    public async Task Close_and_cancel_clear_the_verified_entry_and_revoke_start()
    {
        SoftwareLaunchTarget target = Target();
        var binding = new SoftwareLaunchEntryBinding(
            target,
            0,
            "verified.exe");
        var reader = new ScriptedChoiceReader
        {
            Handler = _ => Task.FromResult(Choices(
                target,
                new SoftwareLaunchChoice(0, "verified.exe")))
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            service,
            Strings());
        await viewModel.LoadEntryReviewAsync(
            binding,
            TestContext.Current.CancellationToken);
        viewModel.SelectedChoice = Assert.Single(viewModel.Choices);
        Assert.True(viewModel.CanStart);

        viewModel.RequestCancellation();

        Assert.True(viewModel.IsClosed);
        Assert.Empty(viewModel.Choices);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.Empty(viewModel.VerifiedEntryText);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.VerifiedEntryVisibility);
        Assert.Equal(0, service.StartCalls);

        var pendingEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingRelease = new TaskCompletionSource<SoftwareLaunchChoices>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingReader = new ScriptedChoiceReader
        {
            Handler = async _ =>
            {
                pendingEntered.TrySetResult();
                return await pendingRelease.Task;
            }
        };
        var pendingViewModel = new SoftwareLaunchDialogViewModel(
            pendingReader,
            service,
            Strings());
        Task pendingLoad = pendingViewModel.LoadEntryReviewAsync(
            binding,
            TestContext.Current.CancellationToken);
        await pendingEntered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        pendingViewModel.RequestCancellation();
        pendingRelease.SetResult(Choices(
            target,
            new SoftwareLaunchChoice(0, "verified.exe")));
        await pendingLoad.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(pendingViewModel.IsClosed);
        Assert.Empty(pendingViewModel.Choices);
        Assert.Null(pendingViewModel.SelectedChoice);
        Assert.Empty(pendingViewModel.VerifiedEntryText);
        Assert.False(pendingViewModel.CanStart);
        Assert.Equal(0, service.StartCalls);
    }

    [Fact]
    public async Task Verified_entry_keeps_duplicate_start_suppression()
    {
        SoftwareLaunchTarget target = Target();
        var binding = new SoftwareLaunchEntryBinding(
            target,
            1,
            "second.exe");
        var reader = new ScriptedChoiceReader
        {
            Handler = _ => Task.FromResult(Choices(
                target,
                new SoftwareLaunchChoice(1, "second.exe")))
        };
        var release = new TaskCompletionSource<SoftwareLaunchServiceResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RecordingLaunchService
        {
            StartHandler = async call =>
                await release.Task.WaitAsync(call.Token)
        };
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            service,
            Strings());
        await viewModel.LoadEntryReviewAsync(
            binding,
            TestContext.Current.CancellationToken);
        SoftwareLaunchChoiceItem verified =
            Assert.Single(viewModel.Choices);
        viewModel.SelectedChoice = verified;

        Task running = viewModel.StartCommand.ExecuteAsync(null);
        await service.Entered.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(viewModel.IsStarting);
        Assert.False(viewModel.CanStart);
        Task reentered = viewModel.StartCommand.ExecuteAsync(null);
        await reentered.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, service.StartCalls);
        StartCall first = Assert.Single(service.Calls);
        release.SetResult(Started(first.Request.LaunchId));
        await running.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(viewModel.WasStarted);
        Assert.Equal(1, first.Request.LaunchOrdinal);
        Assert.Equal(target.MetadataVersion,
            first.Request.ExpectedMetadataVersion);
        Assert.Equal(target.LifecycleVersion!.Value,
            first.Request.ExpectedLifecycleVersion);
    }

    [Fact]
    public async Task Window_service_rejects_invalid_review_binding_or_unavailable_host()
    {
        var windowContext = new WindowContext();
        var service = new WindowsSoftwareLaunchDialogService(
            new EmptyServices(),
            windowContext);
        SoftwareLaunchTarget target = Target();
        var package = new SoftwareLaunchPackageDisplay(
            target.AssetId,
            target.MetadataVersion,
            target.LifecycleVersion!.Value,
            "Install package",
            "installer.zip");

        SoftwareLaunchDialogResult invalid =
            await service.ShowEntryReviewAsync(
                new SoftwareLaunchEntryBinding(
                    target,
                    -1,
                    "safe.exe"),
                package,
                TestContext.Current.CancellationToken);
        Assert.False(invalid.Started);
        Assert.Equal(
            WindowsSoftwareLaunchDialogService.EntryBindingChangedCode,
            invalid.ErrorCode);
        Assert.Empty(invalid.FailureHolders);
        Assert.Empty(invalid.StartAttempts);

        SoftwareLaunchDialogResult unavailable =
            await service.ShowEntryReviewAsync(
                new SoftwareLaunchEntryBinding(
                    target,
                    1,
                    "safe.exe"),
                package,
                TestContext.Current.CancellationToken);
        Assert.False(unavailable.Started);
        Assert.Equal(
            WindowsSoftwareLaunchDialogService.UnavailableCode,
            unavailable.ErrorCode);
        Assert.Empty(unavailable.FailureHolders);
        Assert.Empty(unavailable.StartAttempts);
    }

    [Fact]
    public void Presentation_snapshot_keeps_current_space_identity_and_leaf_package_names()
    {
        IUiStringProvider strings = Strings();
        SoftwareLaunchTarget target = Target();
        var package = new SoftwareLaunchPackageDisplay(
            target.AssetId,
            target.MetadataVersion,
            target.LifecycleVersion!.Value,
            "Shared Package Display",
            "release-a.zip");
        DesktopSpaceIdentityPresentation firstSpace =
            ManagedSpacePresentation(
                strings,
                "11111111-2222-4333-8444-555555555555",
                "Duplicate space name");
        DesktopSpaceIdentityPresentation secondSpace =
            ManagedSpacePresentation(
                strings,
                "11111111-2222-4333-8444-666666666666",
                "Duplicate space name");

        SoftwareLaunchPresentationSnapshot? first =
            SoftwareLaunchPresentationRules.Create(target, package, firstSpace);
        SoftwareLaunchPresentationSnapshot? second =
            SoftwareLaunchPresentationRules.Create(target, package, secondSpace);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("Shared Package Display", first!.Package.DisplayName);
        Assert.Equal("release-a.zip", first.Package.ActualFilename);
        Assert.Equal("Duplicate space name", first.Space.DisplayName);
        Assert.Equal(
            "11111111-2222-4333-8444-555555555555",
            first.Space.FullSpaceId);
        Assert.Contains(
            "11111111-2222-4333-8444-555555555555",
            first.Space.AccessibleName,
            StringComparison.Ordinal);
        Assert.NotEqual(first.Space.FullSpaceId, second!.Space.FullSpaceId);
        Assert.True(SoftwareLaunchPresentationRules.MatchesTarget(first, target));

        DesktopSpaceIdentityPresentation legacy =
            new(new DesktopSpaceIdentity(ManagedContext: null), strings);
        SoftwareLaunchPresentationSnapshot? legacySnapshot =
            SoftwareLaunchPresentationRules.Create(target, package, legacy);
        Assert.NotNull(legacySnapshot);
        Assert.False(legacySnapshot!.Space.IsManaged);
        Assert.Equal(
            strings.Get(UiTextKey.DataSpacesLegacyName),
            legacySnapshot.Space.DisplayName);
        Assert.Equal(
            strings.Get(UiTextKey.DataSpacesUnassigned),
            legacySnapshot.Space.FullSpaceId);

        Assert.Null(SoftwareLaunchPresentationRules.Create(
            target,
            package with { ActualFilename = @"C:\private\release-a.zip" },
            firstSpace));
        Assert.Null(SoftwareLaunchPresentationRules.Create(
            target,
            package with { ActualFilename = "nested/release-a.zip" },
            firstSpace));
        Assert.Null(SoftwareLaunchPresentationRules.Create(
            target,
            package with { DisplayName = " " },
            firstSpace));
        Assert.Null(SoftwareLaunchPresentationRules.Create(
            target,
            package with { MetadataVersion = target.MetadataVersion + 1 },
            firstSpace));
        Assert.Null(SoftwareLaunchPresentationRules.Create(
            target,
            package,
            spaceIdentity: null));
    }

    [Fact]
    public async Task Dialog_identity_card_updates_only_from_the_explicit_current_choice()
    {
        IUiStringProvider strings = Strings();
        SoftwareLaunchTarget target = Target();
        var package = new SoftwareLaunchPackageDisplay(
            target.AssetId,
            target.MetadataVersion,
            target.LifecycleVersion!.Value,
            "Friendly Package",
            "registered-release.zip");
        SoftwareLaunchPresentationSnapshot snapshot =
            SoftwareLaunchPresentationRules.Create(
                target,
                package,
                ManagedSpacePresentation(
                    strings,
                    "11111111-2222-4333-8444-777777777777",
                    "Current Host Space"))!;
        var reader = new ScriptedChoiceReader
        {
            Handler = _ => Task.FromResult(Choices(
                target,
                new SoftwareLaunchChoice(0, "first.exe"),
                new SoftwareLaunchChoice(1, "second.exe")))
        };
        var service = new RecordingLaunchService();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            service,
            strings,
            presentation: snapshot);

        await viewModel.LoadAsync(
            target,
            TestContext.Current.CancellationToken);

        Assert.Equal(Visibility.Visible, viewModel.IdentityVisibility);
        Assert.Equal("Current Host Space", viewModel.SpaceDisplayName);
        Assert.Equal(
            "11111111-2222-4333-8444-777777777777",
            viewModel.SpaceFullId);
        Assert.Equal("Friendly Package", viewModel.PackageDisplayName);
        Assert.Equal("registered-release.zip", viewModel.PackageActualFilename);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchIdentityHeading),
            viewModel.IdentityHeading);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchIdentityNoEntrySelected),
            viewModel.SelectedEntryText);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);

        SoftwareLaunchChoiceItem choice = viewModel.Choices[1];
        viewModel.SelectedChoice = choice;
        Assert.Equal("2. second.exe", viewModel.SelectedEntryText);
        Assert.True(viewModel.CanStart);
        Assert.Equal(0, service.StartCalls);

        await viewModel.RefreshCommand.ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Null(viewModel.SelectedChoice);
        Assert.False(viewModel.CanStart);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchIdentityNoEntrySelected),
            viewModel.SelectedEntryText);
        Assert.Equal("Current Host Space", viewModel.SpaceDisplayName);
        Assert.Equal("Friendly Package", viewModel.PackageDisplayName);
        Assert.Equal("registered-release.zip", viewModel.PackageActualFilename);
        Assert.Equal(2, reader.Calls.Count);
        Assert.Equal(0, service.StartCalls);
    }

    [Fact]
    public async Task Dialog_rejects_new_target_when_frozen_identity_snapshot_still_matches_old_target()
    {
        IUiStringProvider strings = Strings();
        SoftwareLaunchTarget oldTarget = Target();
        var package = new SoftwareLaunchPackageDisplay(
            oldTarget.AssetId,
            oldTarget.MetadataVersion,
            oldTarget.LifecycleVersion!.Value,
            "Package",
            "package.zip");
        SoftwareLaunchPresentationSnapshot snapshot =
            SoftwareLaunchPresentationRules.Create(
                oldTarget,
                package,
                ManagedSpacePresentation(
                    strings,
                    "11111111-2222-4333-8444-888888888888",
                    "Current Host Space"))!;
        var reader = new ScriptedChoiceReader();
        var viewModel = new SoftwareLaunchDialogViewModel(
            reader,
            new RecordingLaunchService(),
            strings,
            presentation: snapshot);

        await viewModel.LoadAsync(
            new SoftwareLaunchTarget(OtherAssetId, 7, 11),
            TestContext.Current.CancellationToken);

        Assert.Empty(reader.Calls);
        Assert.Empty(viewModel.Choices);
        Assert.False(viewModel.CanStart);
        Assert.Equal(
            WindowsSoftwareLaunchDialogService.PresentationUnavailableCode,
            viewModel.LastErrorCode);
        Assert.Equal(
            strings.Get(UiTextKey.SoftwareLaunchChanged),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Window_service_requires_current_host_space_before_opening()
    {
        SoftwareLaunchTarget target = Target();
        var package = new SoftwareLaunchPackageDisplay(
            target.AssetId,
            target.MetadataVersion,
            target.LifecycleVersion!.Value,
            "Package",
            "package.zip");
        var reader = new ScriptedChoiceReader();
        var launch = new RecordingLaunchService();
        var service = new WindowsSoftwareLaunchDialogService(
            new ChoiceAndLaunchServices(reader, launch),
            new WindowContext());

        SoftwareLaunchDialogResult result = await service.ShowAsync(
            target,
            package,
            TestContext.Current.CancellationToken);

        Assert.False(result.Started);
        Assert.False(result.Existing);
        Assert.Equal(
            WindowsSoftwareLaunchDialogService.PresentationUnavailableCode,
            result.ErrorCode);
        Assert.Empty(reader.Calls);
        Assert.Empty(launch.Calls);
        Assert.Empty(result.FailureHolders);
        Assert.Empty(result.StartAttempts);
    }

    [Fact]
    public void Review_contract_keeps_only_identity_ordinal_and_safe_label_fields()
    {
        Assert.Equal(
            new[]
            {
                "AssetId",
                "LifecycleVersion",
                "MetadataVersion"
            },
            PublicPropertyNames(typeof(SoftwareLaunchTarget)));
        Assert.Equal(
            new[]
            {
                "Ordinal",
                "SafeLabel",
                "Target"
            },
            PublicPropertyNames(typeof(SoftwareLaunchEntryBinding)));
        Assert.Equal(
            new[]
            {
                "Ordinal",
                "SafeLabel"
            },
            PublicPropertyNames(typeof(SoftwareLaunchChoice)));
        Assert.Equal(
            new[]
            {
                "AssetId",
                "ExpectedLifecycleVersion",
                "ExpectedMetadataVersion",
                "LaunchId",
                "LaunchOrdinal"
            },
            PublicPropertyNames(typeof(SoftwareLaunchServiceRequest)));
    }

    [Fact]
    public void Dialog_surface_exposes_verified_entry_and_uses_review_loader()
    {
        string root = FindRepositoryRoot();
        string dialogXaml = File.ReadAllText(Path.Combine(
            root, "apps", "media-desktop", "src",
            "TraceFold.Media.Desktop", "Dialogs",
            "SoftwareLaunchDialog.xaml"));
        string dialogCode = File.ReadAllText(Path.Combine(
            root, "apps", "media-desktop", "src",
            "TraceFold.Media.Desktop", "Dialogs",
            "SoftwareLaunchDialog.xaml.cs"));
        string serviceCode = File.ReadAllText(Path.Combine(
            root, "apps", "media-desktop", "src",
            "TraceFold.Media.Desktop", "Dialogs",
            "SoftwareLaunchDialogService.cs"));

        Assert.Contains(
            "AutomationProperties.AutomationId=\"SoftwareLaunchVerifiedEntry\"",
            dialogXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind ViewModel.VerifiedEntryText, Mode=OneWay}\"",
            dialogXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.VerifiedEntryVisibility, Mode=OneWay}\"",
            dialogXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectedItem=\"{x:Bind ViewModel.SelectedChoice, Mode=TwoWay}\"",
            dialogXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind ViewModel.StartCommand}\"",
            dialogXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "ViewModel.LoadEntryReviewAsync(",
            dialogCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "ShowEntryReviewAsync(",
            serviceCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "public sealed record SoftwareLaunchEntryBinding(",
            serviceCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "RowDefinitions=\"Auto,*,Auto\"",
            dialogXaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "DefaultButton=\"None\"",
            dialogXaml,
            StringComparison.Ordinal);
        foreach (string automationId in new[]
                 {
                     "SoftwareLaunchIdentity",
                     "SoftwareLaunchSpaceName",
                     "SoftwareLaunchSpaceId",
                     "SoftwareLaunchPackageName",
                     "SoftwareLaunchPackageFilename",
                     "SoftwareLaunchSelectedEntry",
                     "SoftwareLaunchScrollRoot"
                 })
        {
            Assert.Contains(
                "AutomationProperties.AutomationId=\"" + automationId + "\"",
                dialogXaml,
                StringComparison.Ordinal);
        }
        Assert.Contains(
            "Text=\"{x:Bind ViewModel.SelectedEntryText, Mode=OneWay}\"",
            dialogXaml,
            StringComparison.Ordinal);

        XDocument xaml = XDocument.Load(Path.Combine(
            root, "apps", "media-desktop", "src",
            "TraceFold.Media.Desktop", "Dialogs",
            "SoftwareLaunchDialog.xaml"));
        XElement identityPanel = Assert.Single(
            xaml.Descendants(),
            element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName.EndsWith(
                    ".AutomationId",
                    StringComparison.Ordinal)
                && attribute.Value == "SoftwareLaunchIdentity"));
        Assert.DoesNotContain(
            identityPanel.Ancestors(),
            ancestor => ancestor.Name.LocalName == "ScrollViewer");
        Assert.Single(
            xaml.Descendants(),
            element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName.EndsWith(
                    ".AutomationId",
                    StringComparison.Ordinal)
                && attribute.Value == "SoftwareLaunchScrollRoot"));
    }

    [Fact]
    public void Identity_resources_are_bilingual_and_cover_every_card_field()
    {
        string[] keys =
        [
            UiTextKey.SoftwareLaunchIdentityHeading,
            UiTextKey.SoftwareLaunchIdentitySpaceNameLabel,
            UiTextKey.SoftwareLaunchIdentitySpaceIdLabel,
            UiTextKey.SoftwareLaunchIdentityPackageNameLabel,
            UiTextKey.SoftwareLaunchIdentityPackageFilenameLabel,
            UiTextKey.SoftwareLaunchIdentitySelectedEntryLabel,
            UiTextKey.SoftwareLaunchIdentityNoEntrySelected
        ];
        IUiStringProvider english =
            UiStringTestData.FromResources("en-US", keys);
        IUiStringProvider chinese =
            UiStringTestData.FromResources("zh-Hans", keys);

        foreach (string key in keys)
        {
            string en = english.Get(key);
            string zh = chinese.Get(key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
            Assert.NotEqual(en, zh);
        }
    }

    private static DesktopSpaceIdentityPresentation ManagedSpacePresentation(
        IUiStringProvider strings,
        string spaceId,
        string displayName)
    {
        SpaceId id = SpaceId.Parse(spaceId);
        var context = new SpaceContext(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                @"C:\spaces\" + spaceId,
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));
        return new DesktopSpaceIdentityPresentation(
            new DesktopSpaceIdentity(context),
            strings);
    }

    private static SoftwareLaunchTarget Target() =>
        new(AssetId, 7, 11);

    private static SoftwareLaunchChoices Choices(
        SoftwareLaunchTarget target,
        params SoftwareLaunchChoice[] entries) =>
        new(
            target.AssetId,
            target.MetadataVersion,
            target.LifecycleVersion!.Value,
            Array.AsReadOnly(entries));

    private static SoftwareLaunchServiceResult Started(Guid launchId) =>
        new(
            SoftwareLaunchProducerStatus.Started,
            launchId,
            null,
            null);

    private static IUiStringProvider Strings() =>
        UiStringTestData.FromResources("en-US");

    private static string[] PublicPropertyNames(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetMethod?.IsPublic == true)
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(
                current.FullName,
                "apps",
                "media-desktop",
                "TraceFold.MediaDesktop.slnx")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new InvalidOperationException(
            "Repository root was not found.");
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            _ = serviceType;
            return null;
        }
    }

    private sealed class ChoiceAndLaunchServices(
        ISoftwareLaunchChoiceReader choiceReader,
        ISoftwareLaunchService launchService) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ISoftwareLaunchChoiceReader) ? choiceReader
            : serviceType == typeof(ISoftwareLaunchService) ? launchService
            : null;
    }

    private sealed record ReaderCall(
        Guid AssetId,
        long MetadataVersion,
        long LifecycleVersion,
        CancellationToken Token);

    private sealed class ScriptedChoiceReader
        : ISoftwareLaunchChoiceReader
    {
        public List<ReaderCall> Calls { get; } = [];

        public Func<ReaderCall, Task<SoftwareLaunchChoices>>? Handler
        {
            get;
            set;
        }

        public async ValueTask<SoftwareLaunchChoices> ReadAsync(
            Guid assetId,
            long expectedMetadataVersion,
            long expectedLifecycleVersion,
            CancellationToken cancellationToken)
        {
            var call = new ReaderCall(
                assetId,
                expectedMetadataVersion,
                expectedLifecycleVersion,
                cancellationToken);
            Calls.Add(call);
            return Handler is not null
                ? await Handler(call)
                : throw new InvalidOperationException(
                    "missing fixture choices");
        }
    }

    private sealed record StartCall(
        int Number,
        SoftwareLaunchServiceRequest Request,
        CancellationToken Token);

    private sealed class RecordingLaunchService : ISoftwareLaunchService
    {
        public List<StartCall> Calls { get; } = [];

        public int StartCalls { get; private set; }

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<StartCall, Task<SoftwareLaunchServiceResult>>?
            StartHandler
        {
            get;
            set;
        }

        public async ValueTask<SoftwareLaunchServiceResult> StartAsync(
            SoftwareLaunchServiceRequest request,
            CancellationToken cancellationToken)
        {
            StartCalls++;
            var call = new StartCall(
                StartCalls,
                request,
                cancellationToken);
            Calls.Add(call);
            Entered.TrySetResult();
            return StartHandler is not null
                ? await StartHandler(call)
                : Started(request.LaunchId);
        }

        public bool TryGetRunOwner(
            Guid launchId,
            out SoftwareLaunchRunOwner? owner)
        {
            _ = launchId;
            owner = null;
            return false;
        }

        public ValueTask<SoftwareLaunchServiceCloseObservation> CloseAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            return ValueTask.FromResult(
                new SoftwareLaunchServiceCloseObservation(
                    true,
                    Array.Empty<SoftwareLaunchRunOwner>(),
                    Array.Empty<Exception>()));
        }

        public bool TryGetObservationStatus(
            Guid launchId,
            out SoftwareLaunchServiceObservation? observation)
        {
            _ = launchId;
            observation = null;
            return false;
        }

        public ValueTask<SoftwareLaunchServiceObservation>
            RetryObservationAsync(
            Guid launchId,
            CancellationToken cancellationToken)
        {
            _ = launchId;
            _ = cancellationToken;
            throw new NotSupportedException();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
