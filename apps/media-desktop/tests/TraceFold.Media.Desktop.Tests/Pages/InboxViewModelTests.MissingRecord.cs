using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed partial class InboxViewModelTests
{
    [Fact]
    public async Task Missing_record_first_click_cannot_clear_or_report_a_success()
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var vm = await SelectMissingAsync(query, token);
        Assert.True(vm.ClearMissingCommand.CanExecute(null));
        await vm.ClearMissingCommand.ExecuteAsync(null);
        Assert.Equal(0, query.ClearMissingCalls);
        Assert.Same(vm.Items[0], vm.SelectedItem);
        Assert.Empty(query.ReviewedClears);
        Assert.Empty(vm.InboxItemStatus);
        Assert.Equal(vm.Inspector.StatusMessage, vm.OperationMessage);
        Assert.DoesNotContain("Missing record cleared.", vm.OperationMessage, StringComparison.Ordinal);
        Assert.NotEmpty(vm.MissingReviewText);
        Assert.True(vm.CancelClearMissingCommand.CanExecute(null));
        Assert.True(vm.ConfirmClearMissingCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("en-US", "cannot be undone", "Missing record cleared.")]
    [InlineData("zh-Hans", "无法恢复", "已清除失效记录。")]
    public async Task Missing_record_page_review_clears_the_confirmed_row_and_keeps_a_receipt(
        string culture, string warning, string receipt)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await InboxLookupSqliteFixture.CreateAsync();
        var target = InboxLookupSqliteFixture.TargetInboxId;
        var other = InboxLookupSqliteFixture.ControlInboxId;
        string path = await SeedMissingAsync(fixture, target, token);
        await SeedMissingAsync(fixture, other, token);
        var service = new InboxQueryService(new EfInboxQueryStore(fixture.Factory));
        IUiStringProvider strings = UiStringTestData.FromResources(culture);
        var vm = CreateViewModel(service, CreateMetadata(), strings: strings);
        await vm.LoadAsync(token);
        var selected = vm.Items.Single(item => item.Id == target);
        int ordinal = vm.Items.IndexOf(selected) + 1;
        await vm.SelectManySafeAsync([selected], token);
        Assert.False(vm.Inspector.CanEditMetadata);
        await vm.ClearMissingCommand.ExecuteAsync(null);
        Assert.Contains(warning, vm.MissingReviewText, StringComparison.Ordinal);
        Assert.Contains(ordinal.ToString(System.Globalization.CultureInfo.CurrentCulture),
            vm.MissingReviewText, StringComparison.Ordinal);
        Assert.Contains(selected.ActualFilename, vm.MissingReviewText, StringComparison.Ordinal);
        Assert.DoesNotContain(target.ToString(), vm.MissingReviewText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.MissingReviewVisibility);
        Assert.Equal(strings.Get(UiTextKey.DataSpacesLegacyName), vm.MissingReviewSpaceName);
        Assert.Equal(strings.Get(UiTextKey.DataSpacesUnassigned), vm.MissingReviewSpaceId);
        Assert.False(Guid.TryParse(vm.MissingReviewSpaceId, out _));
        Assert.Contains(strings.Get(UiTextKey.DataSpacesUnassigned),
            vm.MissingReviewSpaceAccessibleName, StringComparison.Ordinal);
        Assert.Contains(strings.Get(UiTextKey.DataSpacesUnassigned),
            vm.MissingReviewSpaceIdAccessibleName, StringComparison.Ordinal);
        Assert.False(vm.ClearMissingCommand.CanExecute(null));

        vm.CancelClearMissingCommand.Execute(null);
        Assert.Empty(vm.MissingReviewSpaceName);
        Assert.Empty(vm.MissingReviewSpaceId);
        Assert.Empty(vm.MissingReviewSpaceAccessibleName);
        Assert.Empty(vm.MissingReviewSpaceIdAccessibleName);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.MissingReviewVisibility);
        await vm.ConfirmClearMissingCommand.ExecuteAsync(null);
        Assert.Empty(vm.MissingReviewText);
        Assert.NotNull(await service.GetDetailsAsync(target, token));
        Assert.Same(selected, vm.SelectedItem);
        await vm.ClearMissingCommand.ExecuteAsync(null);
        Assert.Equal(strings.Get(UiTextKey.DataSpacesLegacyName), vm.MissingReviewSpaceName);
        Assert.Equal(strings.Get(UiTextKey.DataSpacesUnassigned), vm.MissingReviewSpaceId);
        Assert.True(vm.ConfirmClearMissingCommand.CanExecute(null));
        await vm.ConfirmClearMissingCommand.ExecuteAsync(null);
        Assert.Equal(receipt, vm.InboxItemStatus);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.InboxItemStatusVisibility);
        Assert.Null(vm.SelectedItem);
        Assert.Equal(other, Assert.Single(vm.Items).Id);
        Assert.Empty(vm.MissingReviewText);
        Assert.Empty(vm.MissingReviewSpaceName);
        Assert.Empty(vm.MissingReviewSpaceId);
        Assert.Empty(vm.MissingReviewSpaceAccessibleName);
        Assert.Empty(vm.MissingReviewSpaceIdAccessibleName);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.MissingReviewVisibility);
        Assert.False(vm.ConfirmClearMissingCommand.CanExecute(null));
        Assert.Null(await service.GetDetailsAsync(target, token));
        Assert.NotNull(await service.GetDetailsAsync(other, token));
        Assert.Equal("fixture only", await File.ReadAllTextAsync(path, token));
    }

    [Fact]
    public async Task Missing_record_review_shows_exact_host_space_identity_for_same_name_spaces()
    {
        var token = TestContext.Current.CancellationToken;
        IUiStringProvider strings = UiStringTestData.FromResources("en-US");
        SpaceId firstId = SpaceId.Parse("11111111-2222-4333-8444-555555555555");
        SpaceId secondId = SpaceId.Parse("11111111-2222-4333-8444-66666666ffff");
        DesktopSpaceIdentityPresentation firstIdentity =
            ManagedIdentity(strings, firstId, "Shared library");
        DesktopSpaceIdentityPresentation secondIdentity =
            ManagedIdentity(strings, secondId, "Shared library");
        var firstQuery = new RecordingInboxQuery();
        var secondQuery = new RecordingInboxQuery();
        InboxViewModel first = await SelectMissingAsync(
            firstQuery, token, spaceIdentity: firstIdentity);
        InboxViewModel second = await SelectMissingAsync(
            secondQuery, token, spaceIdentity: secondIdentity);

        await first.ClearMissingCommand.ExecuteAsync(null);
        await second.ClearMissingCommand.ExecuteAsync(null);

        Assert.Equal("Shared library", first.MissingReviewSpaceName);
        Assert.Equal(firstId.ToString(), first.MissingReviewSpaceId);
        Assert.Equal(firstIdentity.AccessibleName, first.MissingReviewSpaceAccessibleName);
        Assert.Equal(firstIdentity.IdAccessibleName,
            first.MissingReviewSpaceIdAccessibleName);
        Assert.Equal("Shared library", second.MissingReviewSpaceName);
        Assert.Equal(secondId.ToString(), second.MissingReviewSpaceId);
        Assert.NotEqual(first.MissingReviewSpaceId, second.MissingReviewSpaceId);
        Assert.DoesNotContain("…", first.MissingReviewSpaceId, StringComparison.Ordinal);
        Assert.Equal(strings.Get(UiTextKey.InboxMissingReviewSpaceHeading),
            first.MissingReviewSpaceHeading);
        Assert.Equal(strings.Get(UiTextKey.InboxMissingReviewSpaceNameLabel),
            first.MissingReviewSpaceNameLabel);
        Assert.Equal(strings.Get(UiTextKey.InboxMissingReviewSpaceIdLabel),
            first.MissingReviewSpaceIdLabel);
        Assert.Contains("current Host", first.MissingReviewSpaceHelp,
            StringComparison.Ordinal);
        Assert.Contains("not deleted", first.MissingReviewSpaceHelp,
            StringComparison.Ordinal);

        await first.ConfirmClearMissingCommand.ExecuteAsync(null);

        Assert.Single(firstQuery.ReviewedClears);
        Assert.Empty(secondQuery.ReviewedClears);
        Assert.Empty(first.MissingReviewSpaceName);
        Assert.Empty(first.MissingReviewSpaceId);
        Assert.Equal(secondId.ToString(), second.MissingReviewSpaceId);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible,
            second.MissingReviewVisibility);

        second.CancelClearMissingCommand.Execute(null);
        Assert.Empty(second.MissingReviewSpaceName);
        Assert.Empty(second.MissingReviewSpaceId);
        Assert.Empty(second.MissingReviewSpaceAccessibleName);
        Assert.Empty(second.MissingReviewSpaceIdAccessibleName);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed,
            second.MissingReviewVisibility);
    }

    [Fact]
    public async Task Missing_record_review_is_dismissed_by_refresh_when_rows_keep_order()
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        InboxViewModel vm = await SelectMissingAsync(query, token);
        InboxCardViewModel selected = Assert.IsType<InboxCardViewModel>(vm.SelectedItem);
        InboxCardViewModel row = vm.Items[0];
        await vm.ClearMissingCommand.ExecuteAsync(null);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, vm.MissingReviewVisibility);
        Assert.True(vm.ConfirmClearMissingCommand.CanExecute(null));
        int searchesBefore = query.SearchCount;

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(searchesBefore + 1, query.SearchCount);
        Assert.Same(row, vm.Items[0]);
        Assert.Same(selected, vm.SelectedItem);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.MissingReviewVisibility);
        Assert.Empty(vm.MissingReviewText);
        Assert.Empty(vm.MissingReviewSpaceName);
        Assert.Empty(vm.MissingReviewSpaceId);
        Assert.Empty(vm.MissingReviewSpaceAccessibleName);
        Assert.Empty(vm.MissingReviewSpaceIdAccessibleName);
        Assert.False(vm.ConfirmClearMissingCommand.CanExecute(null));
        Assert.False(vm.CancelClearMissingCommand.CanExecute(null));
        await vm.ConfirmClearMissingCommand.ExecuteAsync(null);
        Assert.Empty(query.ReviewedClears);
        Assert.Equal(0, query.ClearMissingCalls);
    }

    [Theory]
    [InlineData("change")]
    [InlineData("return")]
    [InlineData("version")]
    [InlineData("search")]
    [InlineData("leave")]
    public async Task Missing_record_review_cannot_outlive_its_row_or_session(string action)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery();
        var vm = await SelectMissingAsync(query, token);
        var row = vm.Items[0];
        await vm.ClearMissingCommand.ExecuteAsync(null);
        Assert.True(vm.ConfirmClearMissingCommand.CanExecute(null));
        switch (action)
        {
            case "change":
            case "return":
                await vm.SelectManySafeAsync([vm.Items[1]], token);
                if (action == "return")
                    await vm.SelectManySafeAsync([row], token);
                break;
            case "version":
                row.UpdateMetadataVersion(7);
                break;
            case "search":
                vm.SearchText = "other";
                break;
            case "leave":
                await vm.StopPageSessionAsync();
                await vm.LoadAsync(token);
                break;
        }
        await vm.ConfirmClearMissingCommand.ExecuteAsync(null);
        Assert.Empty(vm.MissingReviewText);
        Assert.Empty(vm.MissingReviewSpaceName);
        Assert.Empty(vm.MissingReviewSpaceId);
        Assert.Empty(vm.MissingReviewSpaceAccessibleName);
        Assert.Empty(vm.MissingReviewSpaceIdAccessibleName);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.MissingReviewVisibility);
        Assert.Empty(query.ReviewedClears);
        Assert.Equal(0, query.ClearMissingCalls);
        Assert.False(vm.ConfirmClearMissingCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(InboxMissingClearOutcome.AlreadyAbsent, "already absent")]
    [InlineData(InboxMissingClearOutcome.HistoryRetained, "history")]
    [InlineData(InboxMissingClearOutcome.Changed, "record changed")]
    [InlineData(InboxMissingClearOutcome.Unavailable, "could not be cleared")]
    [InlineData((InboxMissingClearOutcome)99, "Could not confirm")]
    public async Task Missing_record_non_success_never_claims_the_record_was_cleared(
        InboxMissingClearOutcome outcome, string expected)
    {
        var token = TestContext.Current.CancellationToken;
        var query = new RecordingInboxQuery
        {
            OnReviewedClear = _ => Task.FromResult(outcome)
        };
        var vm = await SelectMissingAsync(query, token);
        await vm.ClearMissingCommand.ExecuteAsync(null);
        await vm.ConfirmClearMissingCommand.ExecuteAsync(null);
        Assert.Equal(query.Cards[0].Id, Assert.Single(query.ReviewedClears).InboxItemId);
        Assert.Contains(expected, vm.InboxItemStatus, StringComparison.Ordinal);
        Assert.DoesNotContain("Missing record cleared.", vm.InboxItemStatus, StringComparison.Ordinal);
        Assert.False(vm.IsBusy);
        Assert.Same(vm.Items[0], vm.SelectedItem);
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("cancel")]
    [InlineData("read")]
    [InlineData("switch")]
    [InlineData("leave")]
    public async Task Missing_record_commit_is_single_use_and_retries_only_the_read(string action)
    {
        var token = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource<InboxMissingClearOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new RecordingInboxQuery { OnReviewedClear = _ => release.Task };
        var vm = await SelectMissingAsync(query, token);
        var next = vm.Items[1];
        await vm.ClearMissingCommand.ExecuteAsync(null);
        Task clearing = vm.ConfirmClearMissingCommand.ExecuteAsync(null);
        Assert.True(vm.IsBusy);
        Assert.Empty(vm.MissingReviewSpaceName);
        Assert.Empty(vm.MissingReviewSpaceId);
        Assert.Empty(vm.MissingReviewText);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, vm.MissingReviewVisibility);
        Assert.False(vm.ConfirmClearMissingCommand.CanExecute(null));
        Assert.False(vm.CancelClearMissingCommand.CanExecute(null));
        Assert.False(vm.ClearMissingCommand.CanExecute(null));
        Assert.Contains("Clearing", vm.InboxItemStatus, StringComparison.Ordinal);
        if (action == "switch")
            await vm.SelectManySafeAsync([next], token);
        if (action == "leave")
            await vm.StopPageSessionAsync();
        if (action == "cancel")
            vm.ConfirmClearMissingCommand.Cancel();
        if (action == "read")
            query.FailNextSearch = true;
        if (action is "cancel" or "throw")
            release.SetException(new IOException("private-path"));
        else
        {
            query.Remove(query.Cards[0].Id);
            release.SetResult(InboxMissingClearOutcome.Cleared);
        }

        await clearing.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.False(vm.IsBusy);
        Assert.DoesNotContain("private-path", vm.InboxItemStatus, StringComparison.Ordinal);
        if (action is "switch" or "leave")
        {
            Assert.Empty(vm.InboxItemStatus);
            if (action == "switch")
                Assert.Same(next, vm.SelectedItem);
        }
        else
        {
            Assert.Contains(action == "read" ? "record cleared" : "Could not confirm",
                vm.InboxItemStatus, StringComparison.Ordinal);
            Assert.True(vm.RetryInboxListCommand.CanExecute(null));
            Assert.False(vm.ClearMissingCommand.CanExecute(null));
            await vm.ConfirmClearMissingCommand.ExecuteAsync(null);
            await vm.RetryInboxListCommand.ExecuteAsync(null);
            Assert.False(vm.RetryInboxListCommand.CanExecute(null));
            if (action == "read")
                Assert.Same(next, Assert.Single(vm.Items));
        }
        Assert.Single(query.ReviewedClears);
        Assert.Equal(0, query.ClearMissingCalls);
    }

    [Fact]
    public async Task Missing_record_store_checks_the_issuing_space_and_deletes_only_the_reviewed_row()
    {
        var token = TestContext.Current.CancellationToken;
        using var first = await InboxLookupSqliteFixture.CreateAsync();
        using var second = await InboxLookupSqliteFixture.CreateAsync();
        var target = InboxLookupSqliteFixture.TargetInboxId;
        var control = InboxLookupSqliteFixture.ControlInboxId;
        string original = await SeedMissingAsync(first, target, token);
        await SeedMissingAsync(first, control, token);
        await SeedMissingAsync(second, target, token);
        var service = new InboxQueryService(new EfInboxQueryStore(first.Factory));
        var other = new InboxQueryService(new EfInboxQueryStore(second.Factory));
        var review = Assert.IsType<InboxMissingReview>(
            (await service.GetDetailsAsync(target, token))!.MissingReview);

        Assert.Equal(InboxMissingClearOutcome.Changed,
            await other.ClearReviewedMissingAsync(review, token));
        Assert.Equal(InboxMissingClearOutcome.Cleared,
            await service.ClearReviewedMissingAsync(review, token));
        Assert.Equal(InboxMissingClearOutcome.AlreadyAbsent,
            await service.ClearReviewedMissingAsync(review, token));
        await using var reopened = await first.Factory.CreateDbContextAsync(token);
        Assert.Equal(control, (await reopened.InboxItems.SingleAsync(token)).Id);
        Assert.Equal(control, (await reopened.MetadataDrafts.SingleAsync(token)).InboxItemId);
        Assert.Equal(control, (await reopened.SourceFiles.SingleAsync(token)).InboxItemId);
        Assert.Equal("fixture only", await File.ReadAllTextAsync(original, token));
        Assert.NotNull(await other.GetDetailsAsync(target, token));
    }

    [Theory]
    [InlineData("state")]
    [InlineData("time")]
    [InlineData("metadata")]
    [InlineData("filename")]
    public async Task Missing_record_review_cannot_clear_a_later_record(string change)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await InboxLookupSqliteFixture.CreateAsync();
        var id = InboxLookupSqliteFixture.TargetInboxId;
        await SeedMissingAsync(fixture, id, token);
        var service = new InboxQueryService(new EfInboxQueryStore(fixture.Factory));
        var review = Assert.IsType<InboxMissingReview>(
            (await service.GetDetailsAsync(id, token))!.MissingReview);
        await using (var context = await fixture.Factory.CreateDbContextAsync(token))
        {
            var row = await context.InboxItems.Include(item => item.MetadataDraft).SingleAsync(token);
            if (change == "state")
                row.State = InboxItemState.ReadyToTag;
            if (change == "time")
                row.UpdatedAtUtc = row.UpdatedAtUtc.AddSeconds(1);
            if (change == "metadata")
                row.MetadataDraft!.Version++;
            if (change == "filename")
                row.ActualFilename = "renamed.jpg";
            await context.SaveChangesAsync(token);
        }

        Assert.Equal(InboxMissingClearOutcome.Changed,
            await service.ClearReviewedMissingAsync(review, token));
        var details = await service.GetDetailsAsync(id, token);
        Assert.NotNull(details);
        if (change == "state")
            Assert.Null(details.MissingReview);
    }

    [Fact]
    public async Task Missing_record_with_processing_history_is_retained()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await InboxLookupSqliteFixture.CreateAsync();
        await fixture.SeedProcessingHistoryAsync(3, token);
        var id = InboxLookupSqliteFixture.TargetInboxId;
        await using (var context = await fixture.Factory.CreateDbContextAsync(token))
        {
            var row = await context.InboxItems.SingleAsync(item => item.Id == id, token);
            row.State = InboxItemState.SourceMissing;
            row.MetadataDraft = new MetadataDraftRow { UpdatedAtUtc = row.UpdatedAtUtc };
            await context.SaveChangesAsync(token);
        }
        var service = new InboxQueryService(new EfInboxQueryStore(fixture.Factory));
        var review = Assert.IsType<InboxMissingReview>(
            (await service.GetDetailsAsync(id, token))!.MissingReview);
        Assert.Equal(InboxMissingClearOutcome.HistoryRetained,
            await service.ClearReviewedMissingAsync(review, token));
        await using var reopened = await fixture.Factory.CreateDbContextAsync(token);
        Assert.True(await reopened.InboxItems.AnyAsync(item => item.Id == id, token));
        Assert.True(await reopened.ProcessingJobs.AnyAsync(job => job.InboxItemId == id, token));
    }

    private static async Task<string> SeedMissingAsync(
        InboxLookupSqliteFixture fixture, Guid id, CancellationToken token)
    {
        await using var context = await fixture.Factory.CreateDbContextAsync(token);
        var instant = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        string path = Path.Combine(Path.GetDirectoryName(context.Database.GetDbConnection().DataSource)!,
            $"{id:N}.jpg");
        await File.WriteAllTextAsync(path, "fixture only", token);
        context.InboxItems.Add(new InboxItemRow
        {
            Id = id,
            State = InboxItemState.SourceMissing,
            MediaKind = MediaKind.Image,
            ActualFilename = "same-name.jpg",
            GroupingRule = "single",
            CreatedAtUtc = instant,
            UpdatedAtUtc = instant,
            MetadataDraft = new MetadataDraftRow { DisplayName = "Draft", UpdatedAtUtc = instant },
            SourceFiles =
            {
                new SourceFileRow
                {
                    Id = Guid.NewGuid(),
                    NormalizedPath = path,
                    Filename = "same-name.jpg",
                    Extension = ".jpg",
                    LastWriteTimeUtc = instant,
                    FirstObservedAtUtc = instant,
                    IsPresent = false,
                    IsPrimary = true
                }
            }
        });
        await context.SaveChangesAsync(token);
        return path;
    }

    private static async Task<InboxViewModel> SelectMissingAsync(
        RecordingInboxQuery query,
        CancellationToken token,
        string language = "en-US",
        DesktopSpaceIdentityPresentation? spaceIdentity = null)
    {
        query.Cards[0] = query.Cards[0] with
        {
            State = InboxItemState.SourceMissing,
            AllowedActions = InboxAction.ClearMissing,
            CanIngest = false
        };
        var vm = CreateViewModel(query, CreateMetadata(),
            strings: UiStringTestData.FromResources(language),
            spaceIdentity: spaceIdentity);
        await vm.LoadAsync(token);
        query.NextDetails = details => details with
        {
            AllowedActions = InboxAction.ClearMissing,
            MissingReview = new InboxMissingReview(Guid.NewGuid(), details.Card.Id,
                details.Card.ActualFilename, DateTimeOffset.UtcNow, details.Card.MetadataVersion)
        };
        await vm.SelectManySafeAsync([vm.Items[0]], token);
        return vm;
    }

    private static DesktopSpaceIdentityPresentation ManagedIdentity(
        IUiStringProvider strings,
        SpaceId id,
        string displayName) =>
        new(new DesktopSpaceIdentity(new SpaceContext(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                $@"C:\spaces\{id}",
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64))), strings);
}
