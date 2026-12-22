using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed partial class InboxViewModelTests
{
    [Fact]
    public async Task Real_sqlite_inbox_details_load_alpha_beta_and_omega_from_the_bound_canonical_root()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using InboxLookupSqliteFixture fixture =
            await InboxLookupSqliteFixture.CreateAsync();
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-w1-inbox-details-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            SeededInboxDetails seeded = await SeedInboxDetailsRowsAsync(
                fixture,
                root,
                useAliasForBoundRoot: false,
                token);
            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");
            var service = new InboxQueryService(
                new EfInboxQueryStore(fixture.Factory));
            var metadata = new MetadataEditorViewModel(
                new MetadataEditorService(
                    new EfMetadataStore(fixture.Factory)),
                new ImmediateDebounceScheduler(),
                strings);
            InboxViewModel viewModel = CreateViewModel(
                service,
                metadata,
                strings: strings);

            await viewModel.LoadAsync(token);

            Assert.Equal(
                [seeded.OmegaId, seeded.BetaId, seeded.AlphaId],
                viewModel.Items.Select(item => item.Id));
            foreach ((Guid id, string displayName, InboxItemState state,
                bool hasPreview) in new[]
            {
                (seeded.OmegaId, "Omega Missing Draft",
                    InboxItemState.SourceMissing, false),
                (seeded.BetaId, "Beta Needs Processing",
                    InboxItemState.RequiresProcessing, true),
                (seeded.AlphaId, "Alpha Ready",
                    InboxItemState.ReadyToTag, true)
            })
            {
                InboxCardViewModel row = viewModel.Items.Single(
                    item => item.Id == id);
                await viewModel.SelectManySafeAsync([row], token);

                Assert.Equal(id, viewModel.SelectedItem?.Id);
                Assert.Equal(id, viewModel.Inspector.InboxItemId);
                Assert.Equal(state, viewModel.Inspector.State);
                Assert.Equal(displayName,
                    viewModel.Inspector.Metadata.DisplayName);
                Assert.Equal(hasPreview, viewModel.Inspector.Preview is not null);
                Assert.DoesNotContain(
                    strings.Get(UiTextKey.InboxDetailsReadFailed),
                    viewModel.InboxListStatus,
                    StringComparison.Ordinal);
            }

            await viewModel.SelectManySafeAsync(
                [viewModel.Items.Single(item => item.Id == seeded.BetaId)],
                token);
            Assert.Equal("ocr", viewModel.Inspector.RequiredCapability);
            Assert.Equal(string.Empty, viewModel.Inspector.ProcessorName);
            Assert.Equal(
                strings.Get(UiTextKey.InboxInspectorWaitingToStart),
                viewModel.Inspector.ProcessingStatusText);
            Assert.Equal(
                Microsoft.UI.Xaml.Visibility.Visible,
                viewModel.Inspector.ProcessingVisibility);

            await viewModel.SelectManySafeAsync(
                [viewModel.Items.Single(item => item.Id == seeded.OmegaId)],
                token);
            Assert.Equal(
                ["Beta Draft Author"],
                viewModel.Inspector.Metadata.Authors.Select(term => term.DisplayName));
            Assert.Equal(
                ["Beta Draft Tag"],
                viewModel.Inspector.Metadata.Tags.Select(term => term.DisplayName));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Inbox_detail_read_surfaces_bound_root_alias_mismatch_without_hiding_it()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using InboxLookupSqliteFixture fixture =
            await InboxLookupSqliteFixture.CreateAsync();
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-w1-inbox-alias-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            SeededInboxDetails seeded = await SeedInboxDetailsRowsAsync(
                fixture,
                root,
                useAliasForBoundRoot: true,
                token);
            var service = new InboxQueryService(
                new EfInboxQueryStore(fixture.Factory));
            IUiStringProvider strings =
                UiStringTestData.FromResources("zh-Hans");

            ControlledPathException direct = await Assert.ThrowsAsync<
                ControlledPathException>(() =>
                service.GetDetailsAsync(seeded.BetaId, token));
            Assert.Contains(
                "direct child",
                direct.Message,
                StringComparison.OrdinalIgnoreCase);

            var metadata = new MetadataEditorViewModel(
                new MetadataEditorService(
                    new EfMetadataStore(fixture.Factory)),
                new ImmediateDebounceScheduler(),
                strings);
            InboxViewModel viewModel = CreateViewModel(
                service,
                metadata,
                strings: strings);
            await viewModel.LoadAsync(token);
            InboxCardViewModel beta = viewModel.Items.Single(
                item => item.Id == seeded.BetaId);

            await viewModel.SelectManySafeAsync([beta], token);

            Assert.Equal(seeded.BetaId, viewModel.SelectedItem?.Id);
            Assert.Null(viewModel.Inspector.InboxItemId);
            Assert.Equal(
                strings.Get(UiTextKey.InboxDetailsReadFailed),
                viewModel.InboxListStatus);
            Assert.Equal(
                Microsoft.UI.Xaml.Visibility.Visible,
                viewModel.RetryInboxListVisibility);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<SeededInboxDetails> SeedInboxDetailsRowsAsync(
        InboxLookupSqliteFixture fixture,
        string root,
        bool useAliasForBoundRoot,
        CancellationToken cancellationToken)
    {
        string inboxRoot = Path.Combine(root, "inbox");
        Directory.CreateDirectory(inboxRoot);
        string alphaPath = Path.Combine(inboxRoot, "Alpha-Ready.png");
        string betaPath = Path.Combine(inboxRoot, "Beta-Process.png");
        byte[] sample = [1, 2, 3];
        await File.WriteAllBytesAsync(alphaPath, sample, cancellationToken);
        await File.WriteAllBytesAsync(betaPath, sample, cancellationToken);
        DateTimeOffset instant = DateTimeOffset.Parse(
            "2026-12-20T01:41:17Z");
        Guid alphaId = Guid.Parse("3a3adb04-3c35-43ce-b353-aea301fc0f97");
        Guid betaId = Guid.Parse("bbca7f7a-e7b1-4b11-9794-df51000e34ef");
        Guid omegaId = Guid.Parse("80603aad-d2b8-4d09-8190-ce7c42621c36");
        Guid authorId = Guid.Parse("c1000000-0000-0000-0000-000000000001");
        Guid tagId = Guid.Parse("c2000000-0000-0000-0000-000000000001");
        string canonicalRoot = Path.GetFullPath(inboxRoot);
        string boundRoot = useAliasForBoundRoot
            ? @"\\?\" + canonicalRoot
            : canonicalRoot;
        string alphaNormalized = Path.Combine(
            canonicalRoot, "Alpha-Ready.png").ToUpperInvariant();
        string betaNormalized = Path.Combine(
            canonicalRoot, "Beta-Process.png").ToUpperInvariant();
        string omegaNormalized = Path.Combine(
            canonicalRoot, "Omega-Missing.png").ToUpperInvariant();

        await using MediaDesktopDbContext context =
            await fixture.Factory.CreateDbContextAsync(cancellationToken);
        context.AppSettings.Add(new AppSettingsRow
        {
            Id = 1,
            InboxDirectory = boundRoot,
            LibraryDirectory = Path.Combine(root, "library"),
            WorkDirectory = Path.Combine(root, "work"),
            UpdatedAtUtc = instant
        });
        var author = new TaxonomyTermRow
        {
            Id = authorId,
            Kind = "author",
            DisplayName = "Beta Draft Author",
            NormalizedName = "BETA DRAFT AUTHOR",
            CreatedAtUtc = instant,
            UpdatedAtUtc = instant
        };
        var tag = new TaxonomyTermRow
        {
            Id = tagId,
            Kind = "tag",
            DisplayName = "Beta Draft Tag",
            NormalizedName = "BETA DRAFT TAG",
            CreatedAtUtc = instant,
            UpdatedAtUtc = instant
        };
        var alpha = new InboxItemRow
        {
            Id = alphaId,
            State = InboxItemState.ReadyToTag,
            MediaKind = MediaKind.Image,
            ActualFilename = "Alpha-Ready.png",
            GroupingRule = "image",
            CreatedAtUtc = instant,
            UpdatedAtUtc = instant
        };
        alpha.MetadataDraft = new MetadataDraftRow
        {
            InboxItemId = alphaId,
            DisplayName = "Alpha Ready",
            Version = 1,
            UpdatedAtUtc = instant
        };
        alpha.SourceFiles.Add(new SourceFileRow
        {
            Id = Guid.NewGuid(),
            InboxItemId = alphaId,
            NormalizedPath = alphaNormalized,
            ActivePathKey = alphaNormalized,
            Filename = "Alpha-Ready.png",
            Extension = ".png",
            Size = sample.Length,
            LastWriteTimeUtc = instant,
            FirstObservedAtUtc = instant,
            StableObservationCount = 2,
            Sha256 = new string('A', 64),
            IsPresent = true,
            IsPrimary = true
        });
        var beta = new InboxItemRow
        {
            Id = betaId,
            State = InboxItemState.RequiresProcessing,
            MediaKind = MediaKind.Image,
            ActualFilename = "Beta-Process.png",
            GroupingRule = "image",
            RequiredCapability = "ocr",
            CreatedAtUtc = instant,
            UpdatedAtUtc = instant
        };
        beta.MetadataDraft = new MetadataDraftRow
        {
            InboxItemId = betaId,
            DisplayName = "Beta Needs Processing",
            Version = 1,
            UpdatedAtUtc = instant
        };
        beta.SourceFiles.Add(new SourceFileRow
        {
            Id = Guid.NewGuid(),
            InboxItemId = betaId,
            NormalizedPath = betaNormalized,
            ActivePathKey = betaNormalized,
            Filename = "Beta-Process.png",
            Extension = ".png",
            Size = sample.Length,
            LastWriteTimeUtc = instant,
            FirstObservedAtUtc = instant,
            StableObservationCount = 2,
            Sha256 = new string('B', 64),
            IsPresent = true,
            IsPrimary = true
        });
        var omega = new InboxItemRow
        {
            Id = omegaId,
            State = InboxItemState.SourceMissing,
            MediaKind = MediaKind.Image,
            ActualFilename = "Omega-Missing.png",
            GroupingRule = "image",
            CreatedAtUtc = instant,
            UpdatedAtUtc = instant
        };
        omega.MetadataDraft = new MetadataDraftRow
        {
            InboxItemId = omegaId,
            DisplayName = "Omega Missing Draft",
            Version = 1,
            UpdatedAtUtc = instant
        };
        omega.SourceFiles.Add(new SourceFileRow
        {
            Id = Guid.NewGuid(),
            InboxItemId = omegaId,
            NormalizedPath = omegaNormalized,
            ActivePathKey = null,
            Filename = "Omega-Missing.png",
            Extension = ".png",
            Size = sample.Length,
            LastWriteTimeUtc = instant,
            FirstObservedAtUtc = instant,
            StableObservationCount = 2,
            Sha256 = new string('C', 64),
            IsPresent = false,
            IsPrimary = true
        });
        omega.DraftAuthors.Add(new InboxDraftAuthorRow
        {
            InboxItemId = omegaId,
            AuthorId = authorId,
            Author = author,
            Ordinal = 0
        });
        omega.DraftTags.Add(new InboxDraftTagRow
        {
            InboxItemId = omegaId,
            TagId = tagId,
            Tag = tag,
            Ordinal = 0
        });
        context.TaxonomyTerms.AddRange(author, tag);
        context.InboxItems.AddRange(alpha, beta, omega);
        await context.SaveChangesAsync(cancellationToken);
        return new SeededInboxDetails(alphaId, betaId, omegaId);
    }

    private sealed record SeededInboxDetails(
        Guid AlphaId,
        Guid BetaId,
        Guid OmegaId);
}
