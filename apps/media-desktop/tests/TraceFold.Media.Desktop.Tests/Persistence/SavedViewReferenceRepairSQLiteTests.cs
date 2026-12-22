using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.SavedViews;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class SavedViewReferenceRepairSQLiteTests
{
    [Fact]
    public async Task Five_hundred_twelve_references_use_one_taxonomy_query()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using SqliteFixture fixture = await SqliteFixture.CreateAsync(
            token);
        Guid[] authorIds = Enumerable.Range(0, 256)
            .Select(_ => Guid.NewGuid())
            .ToArray();
        Guid[] tagIds = Enumerable.Range(0, 256)
            .Select(_ => Guid.NewGuid())
            .ToArray();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await using (MediaDesktopDbContext context =
            await fixture.Factory.CreateDbContextAsync(token))
        {
            context.TaxonomyTerms.AddRange(
                authorIds.Select((id, index) =>
                    Term(id, "author", $"Author {index:D3}")));
            context.TaxonomyTerms.AddRange(
                tagIds.Select((id, index) =>
                    Term(id, "tag", $"Tag {index:D3}")));
            await context.SaveChangesAsync(token);
        }
        (TaxonomyKind Kind, Guid Id)[] references =
        [
            .. authorIds.Select(id => (TaxonomyKind.Author, id)),
            .. tagIds.Select(id => (TaxonomyKind.Tag, id))
        ];
        fixture.Counter.Reset();

        IReadOnlyList<TaxonomyReferenceValidationResult> results =
            await new EfTaxonomyStore(fixture.Factory)
                .ValidateReferencesAsync(references, token);

        Assert.Equal(512, results.Count);
        Assert.All(results, result => Assert.True(result.Succeeded));
        Assert.Equal(512, references.Distinct().Count());
        Assert.Equal(1, fixture.Counter.TaxonomySelects);
    }

    [Fact]
    public async Task Repair_revalidates_in_the_transaction_and_preserves_remaining_conditions()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using SqliteFixture fixture = await SqliteFixture.CreateAsync(
            token);
        var taxonomy = new EfTaxonomyStore(fixture.Factory);
        TaxonomyTermDto author = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Author,
            TaxonomyName.Create("Author to remove"),
            token);
        TaxonomyTermDto tag = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("Tag to keep"),
            token);
        var store = new EfSavedViewStore(fixture.Factory);
        var service = new SavedViewService(store, taxonomy);
        LibraryQuery query = LibraryQuery.Default with
        {
            SearchText = "keep",
            Media = LibraryMediaFilter.Comic,
            AuthorIds = [author.Id],
            TagIds = [tag.Id],
            SortField = LibrarySortField.DisplayName,
            SortDirection = LibrarySortDirection.Descending
        };
        SavedLibraryView view = Assert.IsType<SavedLibraryView>(
            (await service.CreateAsync("repair", query, token)).View);
        await DeleteTermAsync(fixture.Factory, author.Id, token);

        LibrarySavedViewsViewModel viewModel = ViewModel(
            service,
            fixture.Factory);
        await viewModel.LoadAsync(token);
        viewModel.SelectedItem = Assert.Single(viewModel.Items);
        await viewModel.WaitForReferenceInspectionAsync();
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.ReferenceRepairVisibility);
        LibrarySavedViewInvalidReferenceViewModel invalid =
            Assert.Single(viewModel.SelectedInvalidReferences);
        Assert.Equal(SavedViewReferenceKind.Author, invalid.Kind);
        Assert.Equal(author.Id, invalid.ReferenceId);
        viewModel.SelectedInvalidReference = invalid;

        await viewModel.RemoveSelectedInvalidReferenceCommand
            .ExecuteAsync(null);

        SavedLibraryView repaired =
            Assert.IsType<SavedLibraryView>(
                await store.FindAsync(view.Id, token));
        Assert.Equal(view.Version + 1, repaired.Version);
        LibraryQuery decoded =
            Assert.IsType<LibraryQuery>(
                SavedViewDefinitionCodec.Decode(
                    repaired.DefinitionVersion,
                    repaired.DefinitionJson).Query);
        Assert.Empty(decoded.AuthorIds);
        Assert.Equal([tag.Id], decoded.TagIds);
        Assert.Equal("keep", decoded.SearchText);
        Assert.Equal(LibraryMediaFilter.Comic, decoded.Media);
        Assert.Equal(LibrarySortField.DisplayName, decoded.SortField);
        Assert.Equal(LibrarySortDirection.Descending, decoded.SortDirection);
    }

    [Fact]
    public async Task Batch_repair_removes_two_invalid_references_and_preserves_valid_conditions()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync(token);
        var taxonomy = new EfTaxonomyStore(fixture.Factory);
        TaxonomyTermDto missingAuthor =
            await taxonomy.CreateOrGetAsync(
                TaxonomyKind.Author,
                TaxonomyName.Create("Batch missing author"),
                token);
        TaxonomyTermDto missingTag =
            await taxonomy.CreateOrGetAsync(
                TaxonomyKind.Tag,
                TaxonomyName.Create("Batch missing tag"),
                token);
        TaxonomyTermDto validTag =
            await taxonomy.CreateOrGetAsync(
                TaxonomyKind.Tag,
                TaxonomyName.Create("Batch valid tag"),
                token);
        var store = new EfSavedViewStore(fixture.Factory);
        var service = new SavedViewService(store, taxonomy);
        LibraryQuery query = LibraryQuery.Default with
        {
            SearchText = "batch keep",
            Media = LibraryMediaFilter.EBook,
            AuthorIds = [missingAuthor.Id],
            TagIds = [missingTag.Id, validTag.Id],
            SortField = LibrarySortField.DisplayName,
            SortDirection = LibrarySortDirection.Descending
        };
        SavedLibraryView view = Assert.IsType<SavedLibraryView>(
            (await service.CreateAsync("batch", query, token)).View);
        await DeleteTermAsync(
            fixture.Factory,
            missingAuthor.Id,
            token);
        await DeleteTermAsync(
            fixture.Factory,
            missingTag.Id,
            token);
        SavedViewReference[] confirmed =
        [
            new(SavedViewReferenceKind.Author, missingAuthor.Id),
            new(SavedViewReferenceKind.Tag, missingTag.Id)
        ];

        SavedViewCommandResult result =
            await service.RemoveInvalidReferencesAsync(
                view.Id,
                view.Version,
                confirmed,
                token);

        Assert.Equal(SavedViewCommandStatus.Saved, result.Status);
        SavedLibraryView repaired = Assert.IsType<SavedLibraryView>(
            await store.FindAsync(view.Id, token));
        Assert.Equal(view.Version + 1, repaired.Version);
        LibraryQuery decoded = Assert.IsType<LibraryQuery>(
            SavedViewDefinitionCodec.Decode(
                repaired.DefinitionVersion,
                repaired.DefinitionJson).Query);
        Assert.Empty(decoded.AuthorIds);
        Assert.Equal([validTag.Id], decoded.TagIds);
        Assert.Equal("batch keep", decoded.SearchText);
        Assert.Equal(LibraryMediaFilter.EBook, decoded.Media);
        Assert.Equal(LibrarySortField.DisplayName, decoded.SortField);
        Assert.Equal(LibrarySortDirection.Descending, decoded.SortDirection);
    }

    [Fact]
    public async Task Batch_repair_rolls_back_when_selected_recovers_or_remaining_turns_invalid()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using SqliteFixture fixture =
            await SqliteFixture.CreateAsync(token);
        var taxonomy = new EfTaxonomyStore(fixture.Factory);
        var store = new EfSavedViewStore(fixture.Factory);
        var baseService = new SavedViewService(store, taxonomy);
        TaxonomyTermDto alreadyValidAuthor =
            await taxonomy.CreateOrGetAsync(
                TaxonomyKind.Author,
                TaxonomyName.Create("Recovered in transaction"),
                token);
        TaxonomyTermDto actuallyMissingTag =
            await taxonomy.CreateOrGetAsync(
                TaxonomyKind.Tag,
                TaxonomyName.Create("Still missing in transaction"),
                token);
        SavedLibraryView recoveredView = Assert.IsType<SavedLibraryView>(
            (await baseService.CreateAsync(
                "recovered batch",
                LibraryQuery.Default with
                {
                    AuthorIds = [alreadyValidAuthor.Id],
                    TagIds = [actuallyMissingTag.Id]
                },
                token)).View);
        await DeleteTermAsync(
            fixture.Factory,
            actuallyMissingTag.Id,
            token);
        var pretendingBothMissing = new ScriptedTaxonomyLookup(
            taxonomy,
            (kind, id) =>
                kind == TaxonomyKind.Author
                && id == alreadyValidAuthor.Id
                    ? new TaxonomyReferenceValidationResult(
                        kind,
                        id,
                        false,
                        "metadata.taxonomy_missing")
                    : null);
        SavedViewCommandResult recovered =
            await new SavedViewService(
                store,
                pretendingBothMissing)
                .RemoveInvalidReferencesAsync(
                    recoveredView.Id,
                    recoveredView.Version,
                    [
                        new(
                            SavedViewReferenceKind.Author,
                            alreadyValidAuthor.Id),
                        new(
                            SavedViewReferenceKind.Tag,
                            actuallyMissingTag.Id)
                    ],
                    token);
        Assert.Equal(SavedViewCommandStatus.Blocked, recovered.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceStateChanged,
            Assert.Single(recovered.Issues).Code);
        Assert.Equal(
            recoveredView,
            await store.FindAsync(recoveredView.Id, token));

        TaxonomyTermDto removeOne = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("Remove one"),
            token);
        TaxonomyTermDto removeTwo = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("Remove two"),
            token);
        TaxonomyTermDto becomesInvalid = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("Becomes invalid"),
            token);
        SavedLibraryView changedView = Assert.IsType<SavedLibraryView>(
            (await baseService.CreateAsync(
                "remaining becomes invalid",
                LibraryQuery.Default with
                {
                    TagIds =
                    [
                        removeOne.Id,
                        removeTwo.Id,
                        becomesInvalid.Id
                    ]
                },
                token)).View);
        await DeleteTermAsync(fixture.Factory, removeOne.Id, token);
        await DeleteTermAsync(fixture.Factory, removeTwo.Id, token);
        var deleteRemainingAfterInspection =
            new ScriptedTaxonomyLookup(
                taxonomy,
                (_, _) => null,
                afterValidation: () => DeleteTermAsync(
                    fixture.Factory,
                    becomesInvalid.Id,
                    token));
        SavedViewCommandResult changed =
            await new SavedViewService(
                store,
                deleteRemainingAfterInspection)
                .RemoveInvalidReferencesAsync(
                    changedView.Id,
                    changedView.Version,
                    [
                        new(SavedViewReferenceKind.Tag, removeOne.Id),
                        new(SavedViewReferenceKind.Tag, removeTwo.Id)
                    ],
                    token);
        Assert.Equal(SavedViewCommandStatus.Blocked, changed.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceStateChanged,
            Assert.Single(changed.Issues).Code);
        Assert.Equal(
            changedView,
            await store.FindAsync(changedView.Id, token));
    }

    [Fact]
    public async Task Transactional_validation_rejects_recovered_target_and_remaining_invalid_reference()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using SqliteFixture fixture = await SqliteFixture.CreateAsync(
            token);
        var taxonomy = new EfTaxonomyStore(fixture.Factory);
        var store = new EfSavedViewStore(fixture.Factory);
        TaxonomyTermDto recoveredAuthor =
            await taxonomy.CreateOrGetAsync(
                TaxonomyKind.Author,
                TaxonomyName.Create("Recovered author"),
                token);
        TaxonomyTermDto keptTag = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("Kept tag"),
            token);
        var baseService = new SavedViewService(store, taxonomy);
        SavedLibraryView recoveredView = Assert.IsType<SavedLibraryView>(
            (await baseService.CreateAsync(
                "recovered",
                LibraryQuery.Default with
                {
                    AuthorIds = [recoveredAuthor.Id],
                    TagIds = [keptTag.Id]
                },
                token)).View);
        var pretendingMissing = new ScriptedTaxonomyLookup(
            taxonomy,
            (kind, id) =>
                kind == TaxonomyKind.Author
                && id == recoveredAuthor.Id
                    ? new TaxonomyReferenceValidationResult(
                        kind,
                        id,
                        false,
                        "metadata.taxonomy_missing")
                    : null);
        var recoveredService = new SavedViewService(
            store,
            pretendingMissing);
        SavedViewCommandResult recovered =
            await recoveredService.RemoveInvalidReferenceAsync(
                recoveredView.Id,
                recoveredView.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    recoveredAuthor.Id),
                token);
        Assert.Equal(SavedViewCommandStatus.Blocked, recovered.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceStateChanged,
            Assert.Single(recovered.Issues).Code);
        Assert.Equal(
            recoveredView,
            await store.FindAsync(recoveredView.Id, token));

        TaxonomyTermDto removeTag = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("Remove tag"),
            token);
        TaxonomyTermDto remainingTag = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("Remaining tag"),
            token);
        SavedLibraryView remainingView = Assert.IsType<SavedLibraryView>(
            (await baseService.CreateAsync(
                "remaining invalid",
                LibraryQuery.Default with
                {
                    TagIds = [removeTag.Id, remainingTag.Id]
                },
                token)).View);
        await DeleteTermAsync(fixture.Factory, removeTag.Id, token);
        await DeleteTermAsync(fixture.Factory, remainingTag.Id, token);

        SavedViewCommandResult remaining =
            await baseService.RemoveInvalidReferenceAsync(
                remainingView.Id,
                remainingView.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Tag,
                    removeTag.Id),
                token);
        Assert.Equal(SavedViewCommandStatus.Blocked, remaining.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceStateChanged,
            Assert.Single(remaining.Issues).Code);
        Assert.Equal(
            remainingView,
            await store.FindAsync(remainingView.Id, token));
    }

    [Fact]
    public async Task Stale_confirmation_cas_and_unknown_lookup_write_nothing()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using SqliteFixture fixture = await SqliteFixture.CreateAsync(
            token);
        var taxonomy = new EfTaxonomyStore(fixture.Factory);
        var store = new EfSavedViewStore(fixture.Factory);
        var service = new SavedViewService(store, taxonomy);
        TaxonomyTermDto author = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Author,
            TaxonomyName.Create("CAS author"),
            token);
        TaxonomyTermDto tag = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("CAS tag"),
            token);
        SavedLibraryView staleView = Assert.IsType<SavedLibraryView>(
            (await service.CreateAsync(
                "stale",
                LibraryQuery.Default with
                {
                    AuthorIds = [author.Id],
                    TagIds = [tag.Id]
                },
                token)).View);
        var staleTaxonomy = new ScriptedTaxonomyLookup(
            taxonomy,
            (kind, id) =>
                kind == TaxonomyKind.Author
                && id == author.Id
                    ? new TaxonomyReferenceValidationResult(
                        kind,
                        id,
                        false,
                        "metadata.taxonomy_missing")
                    : null,
            afterValidation: async () =>
            {
                await using MediaDesktopDbContext context =
                    await fixture.Factory.CreateDbContextAsync(token);
                await context.SavedViews
                    .Where(row => row.Id == staleView.Id)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(
                            row => row.Version,
                            row => row.Version + 1),
                        token);
            });
        SavedViewCommandResult stale =
            await new SavedViewService(store, staleTaxonomy)
                .RemoveInvalidReferenceAsync(
                    staleView.Id,
                    staleView.Version,
                    new SavedViewReference(
                        SavedViewReferenceKind.Author,
                        author.Id),
                    token);
        Assert.Equal(
            SavedViewCommandStatus.VersionConflict,
            stale.Status);

        Guid unknownId = Guid.NewGuid();
        var unknownTaxonomy = new ScriptedTaxonomyLookup(
            taxonomy,
            (kind, id) =>
                kind == TaxonomyKind.Author
                    ? new TaxonomyReferenceValidationResult(
                        kind,
                        id,
                        false,
                        "metadata.taxonomy_unavailable")
                    : null);
        SavedViewCommandResult unknown =
            await new SavedViewService(store, unknownTaxonomy)
                .RemoveInvalidReferenceAsync(
                    staleView.Id,
                    staleView.Version + 1,
                    new SavedViewReference(
                        SavedViewReferenceKind.Author,
                        unknownId),
                    token);
        Assert.Equal(SavedViewCommandStatus.Blocked, unknown.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceValidationFailed,
            Assert.Single(unknown.Issues).Code);
        SavedLibraryView after = Assert.IsType<SavedLibraryView>(
            await store.FindAsync(staleView.Id, token));
        Assert.Equal(staleView.Version + 1, after.Version);
        Assert.Equal(staleView.DefinitionJson, after.DefinitionJson);
    }

    private static LibrarySavedViewsViewModel ViewModel(
        ISavedViewService service,
        IDbContextFactory<MediaDesktopDbContext> contexts)
    {
        _ = contexts;
        return new LibrarySavedViewsViewModel(
            service,
            new TestWriteGate(),
            UiStringTestData.FromResources("zh-Hans"),
            _ => Task.CompletedTask,
            () => LibraryQuery.Default,
            (_, _) => Task.CompletedTask);
    }

    private static async Task DeleteTermAsync(
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Guid id,
        CancellationToken token)
    {
        await using MediaDesktopDbContext context =
            await contexts.CreateDbContextAsync(token);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM taxonomy_terms WHERE id = {id.ToString("D").ToUpperInvariant()}",
            token);
    }

    private static TaxonomyTermRow Term(
        Guid id,
        string kind,
        string displayName) =>
        new()
        {
            Id = id,
            Kind = kind,
            DisplayName = displayName,
            NormalizedName = displayName.ToUpperInvariant(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

    private sealed class ScriptedTaxonomyLookup(
        ITaxonomyLookup inner,
        Func<TaxonomyKind, Guid, TaxonomyReferenceValidationResult?>
            scripted,
        Func<Task>? afterValidation = null) : ITaxonomyLookup
    {
        public Task<TaxonomyValidationResult> ValidateAsync(
            MetadataSelection selection,
            CancellationToken cancellationToken) =>
            inner.ValidateAsync(selection, cancellationToken);

        public async Task<IReadOnlyList<TaxonomyReferenceValidationResult>>
            ValidateReferencesAsync(
                IReadOnlyList<(TaxonomyKind Kind, Guid Id)> references,
                CancellationToken cancellationToken)
        {
            IReadOnlyList<TaxonomyReferenceValidationResult> actual =
                await inner.ValidateReferencesAsync(
                    references,
                    cancellationToken);
            var results = actual.Select(result =>
                scripted(result.Kind, result.Id) ?? result).ToArray();
            if (afterValidation is not null)
            {
                await afterValidation();
            }
            return Array.AsReadOnly(results);
        }
    }

    private sealed class TestWriteGate : IUiWriteGate
    {
        public IMediaOperationLease Begin(
            CancellationToken cancellationToken) =>
            new Lease(cancellationToken);

        public void StopAccepting()
        {
        }
    }

    private sealed class Lease(CancellationToken cancellationToken)
        : IMediaOperationLease
    {
        public CancellationToken CancellationToken { get; } =
            cancellationToken;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TaxonomyQueryCounter : DbCommandInterceptor
    {
        private int _taxonomySelects;
        public int TaxonomySelects =>
            Volatile.Read(ref _taxonomySelects);
        public void Reset() => Interlocked.Exchange(
            ref _taxonomySelects,
            0);
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }
        public override ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }
        private void Count(DbCommand command)
        {
            if (command.CommandText.Contains(
                    "taxonomy_terms",
                    StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _taxonomySelects);
            }
        }
    }

    private sealed class SqliteFixture : IAsyncDisposable
    {
        private SqliteFixture(
            string root,
            SqliteFactory factory,
            TaxonomyQueryCounter counter)
        {
            Root = root;
            Factory = factory;
            Counter = counter;
        }
        private string Root { get; }
        public SqliteFactory Factory { get; }
        public TaxonomyQueryCounter Counter { get; }
        public static async Task<SqliteFixture> CreateAsync(
            CancellationToken cancellationToken)
        {
            string root = Directory.CreateTempSubdirectory(
                "tracefold-saved-view-repair-").FullName;
            string database = Path.Combine(root, "saved-views.db");
            var counter = new TaxonomyQueryCounter();
            var options =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(new SqliteConnectionStringBuilder
                    {
                        DataSource = database,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false
                    }.ToString())
                    .AddInterceptors(counter)
                    .Options;
            var factory = new SqliteFactory(options);
            await using (MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(cancellationToken))
            {
                await context.Database.MigrateAsync(cancellationToken);
            }
            return new(root, factory, counter);
        }
        public ValueTask DisposeAsync()
        {
            Directory.Delete(Root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SqliteFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(options);
        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new MediaDesktopDbContext(options));
    }
}
