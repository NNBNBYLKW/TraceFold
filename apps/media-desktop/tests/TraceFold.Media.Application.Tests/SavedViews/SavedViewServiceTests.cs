using System.Text.Json.Nodes;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Application.Tests.SavedViews;

/// <summary>One current-Host in-memory store per fixture; no DB, source access or real Library IO.</summary>
public sealed class SavedViewServiceTests
{
    [Theory]
    [InlineData(LibraryLifecycleState.Archived)]
    [InlineData(LibraryLifecycleState.Removed)]
    public async Task Nonactive_create_and_update_are_blocked_without_changing_the_stored_active_definition(LibraryLifecycleState state)
    {
        var store = new SavedViewTestStore();
        var service = new SavedViewService(store, new SavedViewTestTaxonomy());
        LibraryQuery query = LibraryQuery.Default with { LifecycleState = state };
        SavedViewCommandResult create = await service.CreateAsync("nonactive", query, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, create.Status);
        Assert.Equal(SavedViewIssueCode.ActiveOnly, Assert.Single(create.Issues).Code);
        Assert.Equal(0, store.Writes);
        SavedViewCommandResult saved = await service.CreateAsync("active", LibraryQuery.Default, TestContext.Current.CancellationToken);
        SavedLibraryView before = Assert.IsType<SavedLibraryView>(saved.View);
        SavedViewCommandResult update = await service.UpdateAsync(before.Id, before.Version, query, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, update.Status);
        Assert.Equal(SavedViewIssueCode.ActiveOnly, Assert.Single(update.Issues).Code);
        Assert.Equal(1, store.Writes);
        Assert.Equal(before, store.Rows[before.Id]);
    }
    [Fact]
    public void Construction_does_not_load_or_write()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        _ = new SavedViewService(store, taxonomy);
        Assert.Equal(0, store.Reads); Assert.Equal(0, store.Writes); Assert.Equal(0, taxonomy.Reads);
    }

    [Fact]
    public async Task Create_and_recreated_service_resolve_the_saved_query_with_stable_identity()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        LibraryQuery query = LibraryQuery.Create("  漫画 　volume  ", LibraryMediaFilter.Comic, [], null, [],
            false, false, true, LibraryDisplayNameFilter.Customized, LibrarySortField.ActualFilename, LibrarySortDirection.Ascending);
        var first = new SavedViewService(store, taxonomy);
        SavedViewCommandResult created = await first.CreateAsync("  My filter  ", query, TestContext.Current.CancellationToken);
        SavedLibraryView row = Assert.IsType<SavedLibraryView>(created.View);
        Assert.Equal(SavedViewCommandStatus.Saved, created.Status);
        Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(1, row.Version);
        Assert.Equal("My filter", row.Name);
        var restarted = new SavedViewService(store, taxonomy);
        SavedViewApplyResult resolved = await restarted.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.Ready, resolved.Status);
        Assert.Equal(row.Id, resolved.View!.Id);
        Assert.Equal("漫画 　volume", resolved.Query!.SearchText);
        Assert.Equal(query.Media, resolved.Query.Media);
        Assert.True(resolved.Query.MissingTags);
        Assert.Equal(query.SortField, resolved.Query.SortField);
        Assert.Equal(query.SortDirection, resolved.Query.SortDirection);
        Assert.DoesNotContain("assetIds", row.DefinitionJson);
        Assert.Equal(0, taxonomy.Reads);
    }

    [Fact]
    public async Task Update_keeps_id_and_name_but_changes_definition_under_row_cas()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        var service = new SavedViewService(store, taxonomy);
        SavedLibraryView original = await Save(service, LibraryQuery.Default, TestContext.Current.CancellationToken);
        LibraryQuery changed = LibraryQuery.Default with { SearchText = "new", Media = LibraryMediaFilter.Audio, SortField = LibrarySortField.MediaKind };
        SavedViewCommandResult updated = await service.UpdateAsync(original.Id, original.Version, changed, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Saved, updated.Status);
        Assert.Equal(original.Id, updated.View!.Id); Assert.Equal(original.Name, updated.View.Name);
        Assert.Equal(original.Version + 1, updated.View.Version);
        SavedViewCommandResult stale = await service.UpdateAsync(original.Id, original.Version, LibraryQuery.Default, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.VersionConflict, stale.Status);
        SavedViewApplyResult latest = await service.ResolveForApplyAsync(original.Id, updated.View.Version, TestContext.Current.CancellationToken);
        Assert.Equal(LibraryMediaFilter.Audio, latest.Query!.Media);
    }

    [Fact]
    public async Task Known_schema4_updates_to_schema5_with_music_tag_search_scope()
    {
        var store = new SavedViewTestStore();
        var service = new SavedViewService(
            store,
            new SavedViewTestTaxonomy());
        JsonObject schema4 = JsonNode.Parse(
            SavedViewDefinitionCodec.Encode(LibraryQuery.Default))!
            .AsObject();
        schema4.Remove("searchScope");
        SavedLibraryView row = new(
            Guid.NewGuid(),
            "legacy schema 4",
            1,
            SavedViewLimits.ReadingProgressDefinitionVersion,
            schema4.ToJsonString());
        store.Rows.Add(row.Id, row);

        SavedViewCommandResult updated = await service.UpdateAsync(
            row.Id,
            row.Version,
            LibraryQuery.Default with
            {
                SearchText = "Lantern",
                SearchScope = LibrarySearchScope.NamesAndMusicTags
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(SavedViewCommandStatus.Saved, updated.Status);
        Assert.Equal(
            SavedViewLimits.DefinitionVersion,
            updated.View!.DefinitionVersion);
        SavedViewApplyResult applied = await service.ResolveForApplyAsync(
            row.Id,
            updated.View.Version,
            TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.Ready, applied.Status);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            applied.Query!.SearchScope);
    }

    [Fact]
    public async Task Unknown_definition_can_be_renamed_and_deleted_without_rewriting_raw_payload()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        const string raw = "{ \"future\": [ 1, 2 ], \"opaque\": true }";
        var row = new SavedLibraryView(Guid.NewGuid(), "future", 7, 99, raw); store.Rows.Add(row.Id, row);
        var service = new SavedViewService(store, taxonomy);
        SavedViewSummary summary = Assert.Single(await service.ListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(SavedViewDefinitionState.UnknownDefinitionVersion, summary.DefinitionState);
        SavedViewApplyResult blocked = await service.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.Blocked, blocked.Status); Assert.Null(blocked.Query);
        SavedViewCommandResult update = await service.UpdateAsync(row.Id, row.Version, LibraryQuery.Default, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, update.Status);
        Assert.Equal(0, store.Writes);
        SavedViewCommandResult renamed = await service.RenameAsync(row.Id, row.Version, "renamed", TestContext.Current.CancellationToken);
        Assert.Equal(raw, renamed.View!.DefinitionJson); Assert.Equal(99, renamed.View.DefinitionVersion);
        Assert.Equal(row.Id, renamed.View.Id); Assert.Equal(8, renamed.View.Version);
        Assert.Equal(SavedViewCommandStatus.VersionConflict,
            (await service.DeleteAsync(row.Id, row.Version, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(SavedViewCommandStatus.Saved,
            (await service.DeleteAsync(row.Id, renamed.View.Version, TestContext.Current.CancellationToken)).Status);
        Assert.Empty(store.Rows);
        Assert.Equal(0, taxonomy.Reads);
    }

    [Fact]
    public async Task Removed_taxonomy_after_a_supported_list_blocks_apply_without_dropping_constraints()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        Guid tag = Guid.NewGuid(); taxonomy.Terms.Add((TaxonomyKind.Tag, tag));
        var service = new SavedViewService(store, taxonomy);
        SavedLibraryView row = await Save(service, LibraryQuery.Default with { TagIds = new[] { tag } }, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewDefinitionState.Supported, Assert.Single(await service.ListAsync(TestContext.Current.CancellationToken)).DefinitionState);
        taxonomy.Terms.Remove((TaxonomyKind.Tag, tag));
        SavedViewApplyResult applied = await service.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.Blocked, applied.Status); Assert.Null(applied.Query);
        Assert.Equal(SavedViewIssueCode.MissingOrWrongKindReferences, Assert.Single(applied.Issues).Code);
        Assert.Equal(row.DefinitionJson, store.Rows[row.Id].DefinitionJson);
        Assert.Equal(tag, Assert.Single(SavedViewDefinitionCodec.Decode(row.DefinitionVersion, row.DefinitionJson).Query!.TagIds));
    }

    [Fact]
    public async Task Invalid_references_are_identified_and_only_a_confirmed_single_reference_is_removed()
    {
        var store = new SavedViewTestStore();
        var taxonomy = new SavedViewTestTaxonomy();
        Guid validAuthor = Guid.NewGuid();
        Guid missingAuthor = Guid.NewGuid();
        Guid validTag = Guid.NewGuid();
        Guid missingTag = Guid.NewGuid();
        Guid wrongSeries = Guid.NewGuid();
        taxonomy.Terms.Add((TaxonomyKind.Author, validAuthor));
        taxonomy.Terms.Add((TaxonomyKind.Tag, validTag));
        taxonomy.Terms.Add((TaxonomyKind.Tag, wrongSeries));
        var service = new SavedViewService(store, taxonomy);
        LibraryQuery query = LibraryQuery.Default with
        {
            SearchText = "keep this",
            Media = LibraryMediaFilter.Audio,
            AuthorIds = [validAuthor, missingAuthor],
            SeriesId = wrongSeries,
            TagIds = [validTag, missingTag]
        };
        var row = new SavedLibraryView(
            Guid.NewGuid(),
            "repair me",
            4,
            SavedViewLimits.DefinitionVersion,
            SavedViewDefinitionCodec.Encode(query));
        store.Rows.Add(row.Id, row);

        SavedViewSummary summary =
            Assert.Single(await service.ListAsync(
                TestContext.Current.CancellationToken));
        Assert.Equal(
            SavedViewDefinitionState.MissingOrWrongKindReferences,
            summary.DefinitionState);
        Assert.Equal(0, taxonomy.BatchReads);
        SavedViewReferenceInspectionResult inspected =
            await service.InspectInvalidReferencesAsync(
                row.Id,
                row.Version,
                TestContext.Current.CancellationToken);
        Assert.Equal(1, taxonomy.BatchReads);
        Assert.Equal(
            SavedViewReferenceInspectionStatus.Ready,
            inspected.Status);
        Assert.Contains(
            inspected.Issues,
            issue =>
                issue.ReferenceKind == SavedViewReferenceKind.Author
                && issue.ReferenceId == missingAuthor);
        Assert.Contains(
            inspected.Issues,
            issue =>
                issue.ReferenceKind == SavedViewReferenceKind.Series
                && issue.ReferenceId == wrongSeries
                && issue.DependencyCode
                    == "metadata.taxonomy_kind_mismatch");
        Assert.Contains(
            inspected.Issues,
            issue =>
                issue.ReferenceKind == SavedViewReferenceKind.Tag
                && issue.ReferenceId == missingTag);

        SavedViewCommandResult remainingInvalid =
            await service.RemoveInvalidReferenceAsync(
                row.Id,
                row.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    missingAuthor),
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, remainingInvalid.Status);
        Assert.Equal(0, store.Writes);
        Assert.Equal(1, store.ReferenceRepairAttempts);
        Assert.Equal(row, store.Rows[row.Id]);

        LibraryQuery repairable = query with
        {
            SeriesId = null,
            TagIds = [validTag]
        };
        var repairableRow = row with
        {
            Id = Guid.NewGuid(),
            DefinitionJson = SavedViewDefinitionCodec.Encode(repairable)
        };
        store.Rows.Add(repairableRow.Id, repairableRow);
        store.ReferenceValidity.Add(
            (SavedViewReferenceKind.Author, validAuthor));
        store.ReferenceValidity.Add(
            (SavedViewReferenceKind.Tag, validTag));
        SavedViewCommandResult removed =
            await service.RemoveInvalidReferenceAsync(
                repairableRow.Id,
                repairableRow.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    missingAuthor),
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Saved, removed.Status);
        Assert.Equal(2, store.ReferenceRepairAttempts);
        Assert.Equal(1, store.Writes);
        SavedLibraryView stored = store.Rows[repairableRow.Id];
        Assert.Equal(repairableRow.Version + 1, stored.Version);
        LibraryQuery repaired = Assert.IsType<LibraryQuery>(
            SavedViewDefinitionCodec.Decode(
                stored.DefinitionVersion,
                stored.DefinitionJson).Query);
        Assert.Equal([validAuthor], repaired.AuthorIds);
        Assert.Equal([validTag], repaired.TagIds);
        Assert.Equal("keep this", repaired.SearchText);
        Assert.Equal(LibraryMediaFilter.Audio, repaired.Media);
        Assert.Null(repaired.SeriesId);
    }

    [Fact]
    public async Task Batch_repair_removes_all_confirmed_invalid_references_once()
    {
        var store = new SavedViewTestStore();
        var taxonomy = new SavedViewTestTaxonomy();
        Guid missingAuthor = Guid.NewGuid();
        Guid missingTag = Guid.NewGuid();
        Guid validTag = Guid.NewGuid();
        taxonomy.Terms.Add((TaxonomyKind.Tag, validTag));
        store.ReferenceValidity.Add(
            (SavedViewReferenceKind.Tag, validTag));
        var service = new SavedViewService(store, taxonomy);
        LibraryQuery query = LibraryQuery.Default with
        {
            SearchText = "keep batch",
            Media = LibraryMediaFilter.EBook,
            AuthorIds = [missingAuthor],
            TagIds = [missingTag, validTag]
        };
        var row = new SavedLibraryView(
            Guid.NewGuid(),
            "batch repair",
            6,
            SavedViewLimits.DefinitionVersion,
            SavedViewDefinitionCodec.Encode(query));
        store.Rows.Add(row.Id, row);
        SavedViewReference[] confirmed =
        [
            new(SavedViewReferenceKind.Author, missingAuthor),
            new(SavedViewReferenceKind.Tag, missingTag)
        ];

        SavedViewCommandResult stale =
            await service.RemoveInvalidReferencesAsync(
                row.Id,
                row.Version,
                [confirmed[0]],
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, stale.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceStateChanged,
            Assert.Single(stale.Issues).Code);
        Assert.Equal(0, store.Writes);
        Assert.Equal(row, store.Rows[row.Id]);

        taxonomy.BatchErrorOverride = "metadata.taxonomy_unavailable";
        SavedViewCommandResult unknown =
            await service.RemoveInvalidReferencesAsync(
                row.Id,
                row.Version,
                confirmed,
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, unknown.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceValidationFailed,
            Assert.Single(unknown.Issues).Code);
        Assert.Equal(0, store.Writes);
        taxonomy.BatchErrorOverride = null;

        SavedViewCommandResult repaired =
            await service.RemoveInvalidReferencesAsync(
                row.Id,
                row.Version,
                confirmed,
                TestContext.Current.CancellationToken);
        Assert.True(
            repaired.Status == SavedViewCommandStatus.Saved,
            string.Join(
                ",",
                repaired.Issues.Select(issue =>
                    issue.Code + ":" + issue.DependencyCode)));
        Assert.Equal(1, store.Writes);
        LibraryQuery decoded = Assert.IsType<LibraryQuery>(
            SavedViewDefinitionCodec.Decode(
                store.Rows[row.Id].DefinitionVersion,
                store.Rows[row.Id].DefinitionJson).Query);
        Assert.Empty(decoded.AuthorIds);
        Assert.Equal([validTag], decoded.TagIds);
        Assert.Equal("keep batch", decoded.SearchText);
        Assert.Equal(LibraryMediaFilter.EBook, decoded.Media);
    }

    [Fact]
    public async Task Reference_repair_refuses_valid_stale_unknown_and_ambiguous_states_without_writing()
    {
        var store = new SavedViewTestStore();
        var taxonomy = new SavedViewTestTaxonomy();
        Guid validAuthor = Guid.NewGuid();
        taxonomy.Terms.Add((TaxonomyKind.Author, validAuthor));
        var service = new SavedViewService(store, taxonomy);
        LibraryQuery validQuery = LibraryQuery.Default with
        {
            AuthorIds = [validAuthor]
        };
        var validRow = new SavedLibraryView(
            Guid.NewGuid(),
            "valid",
            2,
            SavedViewLimits.DefinitionVersion,
            SavedViewDefinitionCodec.Encode(validQuery));
        store.Rows.Add(validRow.Id, validRow);

        SavedViewCommandResult validResult =
            await service.RemoveInvalidReferenceAsync(
                validRow.Id,
                validRow.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    validAuthor),
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, validResult.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceNotInvalid,
            Assert.Single(validResult.Issues).Code);

        SavedViewCommandResult staleResult =
            await service.RemoveInvalidReferenceAsync(
                validRow.Id,
                validRow.Version + 1,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    validAuthor),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            SavedViewCommandStatus.VersionConflict,
            staleResult.Status);

        var unknownRow = new SavedLibraryView(
            Guid.NewGuid(),
            "future",
            1,
            99,
            "{ \"opaque\": true }");
        store.Rows.Add(unknownRow.Id, unknownRow);
        SavedViewCommandResult unknownResult =
            await service.RemoveInvalidReferenceAsync(
                unknownRow.Id,
                unknownRow.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    validAuthor),
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, unknownResult.Status);
        Assert.Equal(
            SavedViewIssueCode.UnknownDefinitionVersion,
            Assert.Single(unknownResult.Issues).Code);

        taxonomy.Failure = new IOException("lookup unavailable");
        SavedViewCommandResult lookupFailure =
            await service.RemoveInvalidReferenceAsync(
                validRow.Id,
                validRow.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    validAuthor),
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, lookupFailure.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceValidationFailed,
            Assert.Single(lookupFailure.Issues).Code);
        taxonomy.Failure = null;
        taxonomy.BatchErrorOverride = "metadata.taxonomy_unavailable";
        SavedViewCommandResult unknownLookup =
            await service.RemoveInvalidReferenceAsync(
                validRow.Id,
                validRow.Version,
                new SavedViewReference(
                    SavedViewReferenceKind.Author,
                    validAuthor),
                TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, unknownLookup.Status);
        Assert.Equal(
            SavedViewIssueCode.ReferenceValidationFailed,
            Assert.Single(unknownLookup.Issues).Code);
        Assert.Equal(0, store.Writes);
        Assert.Equal(0, store.ReferenceRepairAttempts);
    }

    [Fact]
    public async Task Wrong_kind_reference_is_blocked_before_create_or_update()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        Guid id = Guid.NewGuid(); taxonomy.Terms.Add((TaxonomyKind.Tag, id));
        var service = new SavedViewService(store, taxonomy);
        SavedViewCommandResult created = await service.CreateAsync("view", LibraryQuery.Default with { AuthorIds = new[] { id } }, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, created.Status); Assert.Equal(0, store.Writes);
        Assert.Equal(SavedViewIssueCode.MissingOrWrongKindReferences, Assert.Single(created.Issues).Code);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task Definition_changed_while_reference_validation_awaited_returns_conflict_not_old_query()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        Guid author = Guid.NewGuid(); taxonomy.Terms.Add((TaxonomyKind.Author, author));
        var service = new SavedViewService(store, taxonomy);
        SavedLibraryView row = await Save(service, LibraryQuery.Default with { AuthorIds = new[] { author } }, TestContext.Current.CancellationToken);
        taxonomy.OnRead = () => store.Rows[row.Id] = row with { Version = row.Version + 1,
            DefinitionJson = SavedViewDefinitionCodec.Encode(LibraryQuery.Default with { Media = LibraryMediaFilter.Video }) };
        SavedViewApplyResult result = await service.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.VersionConflict, result.Status); Assert.Null(result.Query);
    }

    [Fact]
    public async Task A_write_race_preserves_store_cas_and_does_not_overwrite_the_current_definition()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        var service = new SavedViewService(store, taxonomy);
        SavedLibraryView row = await Save(service, LibraryQuery.Default, TestContext.Current.CancellationToken);
        store.BeforeWrite = () => store.Rows[row.Id] = row with { Version = row.Version + 1 };
        SavedViewCommandResult result = await service.UpdateAsync(row.Id, row.Version,
            LibraryQuery.Default with { Media = LibraryMediaFilter.Audio }, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.VersionConflict, result.Status);
        Assert.Equal(row.DefinitionJson, store.Rows[row.Id].DefinitionJson);
    }

    [Fact]
    public async Task The_same_view_id_in_two_current_host_stores_does_not_select_another_database()
    {
        var first = new SavedViewTestStore(); var second = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        var serviceA = new SavedViewService(first, taxonomy); var serviceB = new SavedViewService(second, taxonomy);
        SavedLibraryView row = await Save(serviceA, LibraryQuery.Default with { SearchText = "alpha" }, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.NotFound, (await serviceB.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken)).Status);
        second.Rows.Add(row.Id, row with { DefinitionJson = SavedViewDefinitionCodec.Encode(LibraryQuery.Default with { SearchText = "beta" }) });
        Assert.Equal("alpha", (await serviceA.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken)).Query!.SearchText);
        Assert.Equal("beta", (await serviceB.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken)).Query!.SearchText);
    }

    [Fact]
    public async Task Read_or_write_storage_failure_is_not_an_empty_list_or_false_not_found()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        var primary = new IOException("supplied storage failure"); store.ReadFailure = primary;
        var service = new SavedViewService(store, taxonomy);
        SavedViewServiceException read = await Assert.ThrowsAsync<SavedViewServiceException>(() => service.ListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(SavedViewIssueCode.StoreFailed, read.Code); Assert.Same(primary, read.PrimaryFailure);
        store.ReadFailure = null; store.WriteFailure = primary;
        SavedViewServiceException write = await Assert.ThrowsAsync<SavedViewServiceException>(() =>
            service.CreateAsync("view", LibraryQuery.Default, TestContext.Current.CancellationToken));
        Assert.Same(primary, write.PrimaryFailure); Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task Reference_lookup_failure_is_explicit_and_never_applies_a_broader_query()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        Guid tag = Guid.NewGuid(); taxonomy.Terms.Add((TaxonomyKind.Tag, tag));
        var service = new SavedViewService(store, taxonomy);
        SavedLibraryView row = await Save(service, LibraryQuery.Default with { TagIds = new[] { tag } }, TestContext.Current.CancellationToken);
        taxonomy.Failure = new IOException("supplied lookup failure");
        Assert.Equal(SavedViewDefinitionState.ReferenceValidationFailed, Assert.Single(await service.ListAsync(TestContext.Current.CancellationToken)).DefinitionState);
        SavedViewApplyResult applied = await service.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.Blocked, applied.Status); Assert.Null(applied.Query);
        Assert.Equal(SavedViewIssueCode.ReferenceValidationFailed, Assert.Single(applied.Issues).Code);
        Assert.Equal(row.DefinitionJson, store.Rows[row.Id].DefinitionJson);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\0name")]
    public async Task Invalid_names_do_not_write(string name)
    {
        var store = new SavedViewTestStore(); var service = new SavedViewService(store, new SavedViewTestTaxonomy());
        SavedViewCommandResult result = await service.CreateAsync(name, LibraryQuery.Default, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewCommandStatus.Blocked, result.Status);
        Assert.Equal(SavedViewIssueCode.InvalidName, Assert.Single(result.Issues).Code); Assert.Equal(0, store.Writes);
    }

    [Fact]
    public async Task Malformed_known_definition_does_not_apply_all_and_is_kept_raw()
    {
        var store = new SavedViewTestStore(); var service = new SavedViewService(store, new SavedViewTestTaxonomy());
        var row = new SavedLibraryView(Guid.NewGuid(), "broken", 1, 1, "{}"); store.Rows.Add(row.Id, row);
        Assert.Equal(SavedViewDefinitionState.InvalidDefinition, Assert.Single(await service.ListAsync(TestContext.Current.CancellationToken)).DefinitionState);
        SavedViewApplyResult result = await service.ResolveForApplyAsync(row.Id, row.Version, TestContext.Current.CancellationToken);
        Assert.Equal(SavedViewApplyStatus.Blocked, result.Status); Assert.Null(result.Query);
        Assert.Equal("{}", store.Rows[row.Id].DefinitionJson);
    }

    [Fact]
    public async Task Caller_cancellation_during_lookup_is_propagated_without_writing()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Guid tag = Guid.NewGuid(); taxonomy.Terms.Add((TaxonomyKind.Tag, tag)); taxonomy.OnRead = cancel.Cancel;
        var service = new SavedViewService(store, taxonomy);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateAsync("view",
            LibraryQuery.Default with { TagIds = new[] { tag } }, cancel.Token));
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public async Task Same_names_are_not_identities_and_can_have_distinct_definitions()
    {
        var store = new SavedViewTestStore(); var taxonomy = new SavedViewTestTaxonomy(); var service = new SavedViewService(store, taxonomy);
        SavedLibraryView a = await Save(service, LibraryQuery.Default, TestContext.Current.CancellationToken);
        SavedLibraryView b = await Save(service, LibraryQuery.Default with { Media = LibraryMediaFilter.Comic }, TestContext.Current.CancellationToken);
        Assert.Equal(a.Name, b.Name); Assert.NotEqual(a.Id, b.Id);
    }

    private static async Task<SavedLibraryView> Save(SavedViewService service, LibraryQuery query, CancellationToken token) =>
        Assert.IsType<SavedLibraryView>((await service.CreateAsync("fixture view", query, token)).View);
}
