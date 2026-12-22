using System.Text;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Application.SavedViews;

/// <summary>One immutable-current-Host store and taxonomy lookup; no result cache or mutable global space.</summary>
public sealed class SavedViewService : ISavedViewService
{
    private readonly ISavedViewStore _store;
    private readonly ITaxonomyLookup _taxonomy;
    public SavedViewService(ISavedViewStore store, ITaxonomyLookup taxonomyLookup)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _taxonomy = taxonomyLookup ?? throw new ArgumentNullException(nameof(taxonomyLookup));
    }

    public async Task<IReadOnlyList<SavedViewSummary>> ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<SavedLibraryView> rows = await Read(() => _store.ListAsync(cancellationToken), cancellationToken);
        ArgumentNullException.ThrowIfNull(rows);
        var ids = new HashSet<Guid>();
        var result = new List<SavedViewSummary>();
        foreach (SavedLibraryView row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireRow(row);
            if (!ids.Add(row.Id)) throw StoreContractFailure();
            SavedViewDefinitionResult definition = await Evaluate(row, cancellationToken);
            result.Add(new(row, definition.State, definition.Issues));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Array.AsReadOnly(result.OrderBy(item => item.View.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.View.Name, StringComparer.Ordinal).ThenBy(item => item.View.Id).ToArray());
    }

    public async Task<SavedViewCommandResult> CreateAsync(string name, LibraryQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? title = Name(name);
        if (title is null) return Blocked(SavedViewIssueCode.InvalidName);
        (string? json, SavedViewDefinitionResult definition) = await Prepare(query, cancellationToken);
        if (json is null || definition.State != SavedViewDefinitionState.Supported)
            return new(SavedViewCommandStatus.Blocked, null, definition.Issues);
        SavedLibraryView row = await Write(() => _store.CreateAsync(title, SavedViewLimits.DefinitionVersion, json, cancellationToken), cancellationToken);
        RequireRow(row);
        if (row.Version != 1 || row.Name != title || row.DefinitionVersion != SavedViewLimits.DefinitionVersion || row.DefinitionJson != json)
            throw StoreContractFailure();
        return new(SavedViewCommandStatus.Saved, row, Array.Empty<SavedViewIssue>());
    }

    public async Task<SavedViewCommandResult> UpdateAsync(Guid id, long expectedVersion, LibraryQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidSelection(id, expectedVersion)) return Blocked(SavedViewIssueCode.InvalidIdentity);
        SavedLibraryView? current = await Find(id, cancellationToken);
        if (current is null) return CommandState(SavedViewCommandStatus.NotFound, null, SavedViewIssueCode.NotFound);
        if (current.Version != expectedVersion) return CommandState(SavedViewCommandStatus.VersionConflict, current, SavedViewIssueCode.VersionConflict);
        if (current.DefinitionVersion
                != SavedViewLimits.LegacyDefinitionVersion
            && current.DefinitionVersion
                != SavedViewLimits.PreviousDefinitionVersion
            && current.DefinitionVersion
                != SavedViewLimits.FavoriteFilterDefinitionVersion
            && current.DefinitionVersion
                != SavedViewLimits.ReadingProgressDefinitionVersion
            && current.DefinitionVersion
                != SavedViewLimits.DefinitionVersion)
            return CommandState(SavedViewCommandStatus.Blocked, current, SavedViewIssueCode.UnknownDefinitionVersion);
        (string? json, SavedViewDefinitionResult definition) = await Prepare(query, cancellationToken);
        if (json is null || definition.State != SavedViewDefinitionState.Supported)
            return new(SavedViewCommandStatus.Blocked, current, definition.Issues);
        SavedViewWriteResult result = await Write(() => _store.TryUpdateDefinitionAsync(id, expectedVersion,
            SavedViewLimits.DefinitionVersion, json, cancellationToken), cancellationToken);
        SavedViewCommandResult mapped = MapWrite(result, id, expectedVersion, false);
        if (mapped.Status == SavedViewCommandStatus.Saved
            && (mapped.View!.Name != current.Name || mapped.View.DefinitionVersion != SavedViewLimits.DefinitionVersion || mapped.View.DefinitionJson != json))
            throw StoreContractFailure();
        return mapped;
    }

    public async Task<SavedViewCommandResult> RenameAsync(Guid id, long expectedVersion, string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidSelection(id, expectedVersion)) return Blocked(SavedViewIssueCode.InvalidIdentity);
        string? title = Name(name);
        if (title is null) return Blocked(SavedViewIssueCode.InvalidName);
        // Read no definition semantics here: unknown payloads can be renamed,
        // but their exact bytes and definition version must remain unchanged.
        SavedLibraryView? current = await Find(id, cancellationToken);
        if (current is null) return CommandState(SavedViewCommandStatus.NotFound, null, SavedViewIssueCode.NotFound);
        if (current.Version != expectedVersion) return CommandState(SavedViewCommandStatus.VersionConflict, current, SavedViewIssueCode.VersionConflict);
        SavedViewWriteResult result = await Write(() => _store.TryRenameAsync(id, expectedVersion, title, cancellationToken), cancellationToken);
        SavedViewCommandResult mapped = MapWrite(result, id, expectedVersion, false);
        if (mapped.Status == SavedViewCommandStatus.Saved && (mapped.View!.Name != title
            || mapped.View.DefinitionVersion != current.DefinitionVersion || mapped.View.DefinitionJson != current.DefinitionJson))
            throw StoreContractFailure();
        return mapped;
    }

    public async Task<SavedViewCommandResult> DeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidSelection(id, expectedVersion)) return Blocked(SavedViewIssueCode.InvalidIdentity);
        SavedViewWriteResult result = await Write(() => _store.TryDeleteAsync(id, expectedVersion, cancellationToken), cancellationToken);
        return MapWrite(result, id, expectedVersion, true);
    }

    public async Task<SavedViewCommandResult> RemoveInvalidReferenceAsync(
        Guid id,
        long expectedVersion,
        SavedViewReference reference,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidSelection(id, expectedVersion)
            || reference is null
            || !Enum.IsDefined(reference.Kind)
            || reference.Id == Guid.Empty)
        {
            return Blocked(SavedViewIssueCode.InvalidIdentity);
        }

        SavedViewReferenceInspectionResult inspection =
            await InspectInvalidReferencesAsync(
                id,
                expectedVersion,
                cancellationToken);
        if (inspection.Status ==
            SavedViewReferenceInspectionStatus.NotFound)
        {
            return CommandState(
                SavedViewCommandStatus.NotFound,
                null,
                SavedViewIssueCode.NotFound);
        }
        if (inspection.Status ==
            SavedViewReferenceInspectionStatus.VersionConflict)
        {
            return CommandState(
                SavedViewCommandStatus.VersionConflict,
                inspection.View,
                SavedViewIssueCode.VersionConflict);
        }
        if (inspection.Status !=
            SavedViewReferenceInspectionStatus.Ready
            || inspection.View is not { } current)
        {
            return CommandBlocked(inspection.View, inspection.Issues);
        }

        SavedViewIssue? selectedIssue = inspection.Issues
            .SingleOrDefault(issue =>
                issue.Code ==
                    SavedViewIssueCode.MissingOrWrongKindReferences
                && issue.ReferenceKind == reference.Kind
                && issue.ReferenceId == reference.Id);
        if (selectedIssue is null)
        {
            return CommandBlocked(
                current,
                [new SavedViewIssue(
                    SavedViewIssueCode.ReferenceNotInvalid)]);
        }

        SavedViewDefinitionResult parsed = SavedViewDefinitionCodec.Decode(
            current.DefinitionVersion,
            current.DefinitionJson);
        if (parsed.Query is not { } query)
            return CommandBlocked(current, parsed.Issues);

        LibraryQuery remaining = reference.Kind switch
        {
            SavedViewReferenceKind.Author => query with
            {
                AuthorIds = Array.AsReadOnly(
                    query.AuthorIds
                        .Where(candidate => candidate != reference.Id)
                        .ToArray())
            },
            SavedViewReferenceKind.Series => query.SeriesId == reference.Id
                ? query with { SeriesId = null }
                : query,
            SavedViewReferenceKind.Tag => query with
            {
                TagIds = Array.AsReadOnly(
                    query.TagIds
                        .Where(candidate => candidate != reference.Id)
                        .ToArray())
            },
            _ => throw new InvalidOperationException(SavedViewIssueCode.InvalidIdentity)
        };

        string json;
        try
        {
            json = SavedViewDefinitionCodec.Encode(remaining);
        }
        catch (SavedViewDefinitionException error)
        {
            return CommandBlocked(current, [new SavedViewIssue(error.Code)]);
        }

        SavedViewReferenceRepairWriteResult result = await Write(
            () => _store.TryRemoveInvalidReferenceAsync(
                id,
                expectedVersion,
                current.DefinitionVersion,
                current.DefinitionJson,
                reference,
                SavedViewLimits.DefinitionVersion,
                json,
                References(remaining),
                cancellationToken),
            cancellationToken);
        if (result is null || !Enum.IsDefined(result.Status))
        {
            throw StoreContractFailure();
        }
        return result.Status switch
        {
            SavedViewReferenceRepairWriteStatus.NotFound =>
                CommandState(
                    SavedViewCommandStatus.NotFound,
                    null,
                    SavedViewIssueCode.NotFound),
            SavedViewReferenceRepairWriteStatus.VersionConflict =>
                CommandState(
                    SavedViewCommandStatus.VersionConflict,
                    result.View,
                    SavedViewIssueCode.VersionConflict),
            SavedViewReferenceRepairWriteStatus.ReferenceChanged =>
                CommandBlocked(
                    result.View ?? current,
                    [new SavedViewIssue(
                        SavedViewIssueCode.ReferenceStateChanged)]),
            SavedViewReferenceRepairWriteStatus.Saved
                when result.View is { } saved
                    && saved.Id == id
                    && saved.Version == checked(expectedVersion + 1)
                    && saved.Name == current.Name
                    && saved.DefinitionVersion
                        == SavedViewLimits.DefinitionVersion
                    && saved.DefinitionJson == json =>
                new(
                    SavedViewCommandStatus.Saved,
                    saved,
                    Array.Empty<SavedViewIssue>()),
            _ => throw StoreContractFailure()
        };
    }

    public async Task<SavedViewCommandResult> RemoveInvalidReferencesAsync(
        Guid id,
        long expectedVersion,
        IReadOnlyList<SavedViewReference> references,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SavedViewReference[] requested = references?.ToArray() ?? [];
        if (!ValidSelection(id, expectedVersion)
            || requested.Length == 0
            || requested.Any(reference =>
                reference is null
                || !Enum.IsDefined(reference.Kind)
                || reference.Id == Guid.Empty)
            || requested.Distinct().Count() != requested.Length)
        {
            return Blocked(SavedViewIssueCode.InvalidIdentity);
        }

        SavedViewReferenceInspectionResult inspection =
            await InspectInvalidReferencesAsync(
                id,
                expectedVersion,
                cancellationToken);
        if (inspection.Status
            == SavedViewReferenceInspectionStatus.NotFound)
        {
            return CommandState(
                SavedViewCommandStatus.NotFound,
                null,
                SavedViewIssueCode.NotFound);
        }
        if (inspection.Status
            == SavedViewReferenceInspectionStatus.VersionConflict)
        {
            return CommandState(
                SavedViewCommandStatus.VersionConflict,
                inspection.View,
                SavedViewIssueCode.VersionConflict);
        }
        if (inspection.Status
                != SavedViewReferenceInspectionStatus.Ready
            || inspection.View is not { } current)
        {
            return CommandBlocked(inspection.View, inspection.Issues);
        }

        SavedViewReference[] currentInvalid = inspection.Issues
            .Where(issue =>
                issue.Code
                    == SavedViewIssueCode
                        .MissingOrWrongKindReferences
                && issue.ReferenceKind is not null
                && issue.ReferenceId is not null)
            .Select(issue => new SavedViewReference(
                issue.ReferenceKind!.Value,
                issue.ReferenceId!.Value))
            .Distinct()
            .ToArray();
        if (!new HashSet<SavedViewReference>(requested)
            .SetEquals(currentInvalid))
        {
            return CommandBlocked(
                current,
                [new SavedViewIssue(
                    SavedViewIssueCode.ReferenceStateChanged)]);
        }

        SavedViewDefinitionResult parsed =
            SavedViewDefinitionCodec.Decode(
                current.DefinitionVersion,
                current.DefinitionJson);
        if (parsed.Query is not { } query)
        {
            return CommandBlocked(current, parsed.Issues);
        }
        LibraryQuery remaining = RemoveReferences(
            query,
            currentInvalid);
        SavedViewReference[] expectedReferences = References(query);
        SavedViewReference[] remainingReferences = References(remaining);
        string json;
        try
        {
            json = SavedViewDefinitionCodec.Encode(remaining);
        }
        catch (SavedViewDefinitionException error)
        {
            return CommandBlocked(current, [new SavedViewIssue(error.Code)]);
        }

        SavedViewReferenceRepairWriteResult result = await Write(
            () => _store.TryRemoveInvalidReferencesAsync(
                id,
                expectedVersion,
                current.DefinitionVersion,
                current.DefinitionJson,
                expectedReferences,
                currentInvalid,
                SavedViewLimits.DefinitionVersion,
                json,
                remainingReferences,
                cancellationToken),
            cancellationToken);
        if (result is null || !Enum.IsDefined(result.Status))
        {
            throw StoreContractFailure();
        }
        return result.Status switch
        {
            SavedViewReferenceRepairWriteStatus.NotFound =>
                CommandState(
                    SavedViewCommandStatus.NotFound,
                    null,
                    SavedViewIssueCode.NotFound),
            SavedViewReferenceRepairWriteStatus.VersionConflict =>
                CommandState(
                    SavedViewCommandStatus.VersionConflict,
                    result.View,
                    SavedViewIssueCode.VersionConflict),
            SavedViewReferenceRepairWriteStatus.ReferenceChanged =>
                CommandBlocked(
                    result.View ?? current,
                    [new SavedViewIssue(
                        SavedViewIssueCode.ReferenceStateChanged)]),
            SavedViewReferenceRepairWriteStatus.Saved
                when result.View is { } saved
                    && saved.Id == id
                    && saved.Version == checked(expectedVersion + 1)
                    && saved.Name == current.Name
                    && saved.DefinitionVersion
                        == SavedViewLimits.DefinitionVersion
                    && saved.DefinitionJson == json =>
                new(
                    SavedViewCommandStatus.Saved,
                    saved,
                    Array.Empty<SavedViewIssue>()),
            _ => throw StoreContractFailure()
        };
    }

    public async Task<SavedViewReferenceInspectionResult>
        InspectInvalidReferencesAsync(
            Guid id,
            long expectedVersion,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidSelection(id, expectedVersion))
        {
            return new(
                SavedViewReferenceInspectionStatus.Blocked,
                null,
                [new SavedViewIssue(
                    SavedViewIssueCode.InvalidIdentity)]);
        }
        SavedLibraryView? row = await Find(id, cancellationToken);
        if (row is null)
        {
            return new(
                SavedViewReferenceInspectionStatus.NotFound,
                null,
                [new SavedViewIssue(
                    SavedViewIssueCode.NotFound)]);
        }
        if (row.Version != expectedVersion)
        {
            return new(
                SavedViewReferenceInspectionStatus.VersionConflict,
                row,
                [new SavedViewIssue(
                    SavedViewIssueCode.VersionConflict)]);
        }
        SavedViewDefinitionResult parsed =
            SavedViewDefinitionCodec.Decode(
                row.DefinitionVersion,
                row.DefinitionJson);
        if (parsed.Query is not { } query)
        {
            return new(
                SavedViewReferenceInspectionStatus.Blocked,
                row,
                parsed.Issues);
        }
        SavedViewReference[] references = References(query);
        if (references.Length == 0)
        {
            return new(
                SavedViewReferenceInspectionStatus.Ready,
                row,
                Array.Empty<SavedViewIssue>());
        }

        try
        {
            IReadOnlyList<TaxonomyReferenceValidationResult> results =
                await _taxonomy.ValidateReferencesAsync(
                    references.Select(reference =>
                        (TaxonomyKind: reference.Kind switch
                        {
                            SavedViewReferenceKind.Author =>
                                TaxonomyKind.Author,
                            SavedViewReferenceKind.Series =>
                                TaxonomyKind.Series,
                            SavedViewReferenceKind.Tag =>
                                TaxonomyKind.Tag,
                            _ => throw new InvalidOperationException()
                        },
                        reference.Id)).ToArray(),
                    cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (results is null)
                return InspectionFailure(row);

            Dictionary<(SavedViewReferenceKind, Guid),
                TaxonomyReferenceValidationResult> byReference = new();
            foreach (TaxonomyReferenceValidationResult result in results)
            {
                SavedViewReferenceKind kind = result.Kind switch
                {
                    TaxonomyKind.Author =>
                        SavedViewReferenceKind.Author,
                    TaxonomyKind.Series =>
                        SavedViewReferenceKind.Series,
                    TaxonomyKind.Tag =>
                        SavedViewReferenceKind.Tag,
                    _ => throw new InvalidOperationException()
                };
                if (result.Id == Guid.Empty
                    || !byReference.TryAdd((kind, result.Id), result))
                {
                    return InspectionFailure(row);
                }
            }
            if (byReference.Count != references.Length)
                return InspectionFailure(row);

            var issues = new List<SavedViewIssue>();
            foreach (SavedViewReference item in references)
            {
                if (!byReference.TryGetValue(
                        (item.Kind, item.Id),
                        out TaxonomyReferenceValidationResult? result))
                {
                    return InspectionFailure(row);
                }
                if (result.Succeeded)
                    continue;
                if (result.ErrorCode is not (
                        "metadata.taxonomy_missing"
                        or "metadata.taxonomy_kind_mismatch"))
                {
                    return InspectionFailure(row);
                }
                issues.Add(new SavedViewIssue(
                    SavedViewIssueCode
                        .MissingOrWrongKindReferences,
                    result.ErrorCode,
                    item.Kind,
                    item.Id));
            }
            return new(
                SavedViewReferenceInspectionStatus.Ready,
                row,
                Array.AsReadOnly(issues.ToArray()));
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return InspectionFailure(row);
        }
    }

    public async Task<SavedViewApplyResult> ResolveForApplyAsync(Guid id, long expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidSelection(id, expectedVersion)) return ApplyState(SavedViewApplyStatus.Blocked, null, SavedViewIssueCode.InvalidIdentity);
        SavedLibraryView? row = await Find(id, cancellationToken);
        if (row is null) return ApplyState(SavedViewApplyStatus.NotFound, null, SavedViewIssueCode.NotFound);
        if (row.Version != expectedVersion) return ApplyState(SavedViewApplyStatus.VersionConflict, row, SavedViewIssueCode.VersionConflict);
        SavedViewDefinitionResult definition = await Evaluate(row, cancellationToken);
        if (definition.State != SavedViewDefinitionState.Supported || definition.Query is null)
            return new(SavedViewApplyStatus.Blocked, row, null, definition.Issues);
        // References were awaited. Re-read the row so a changed definition is
        // not applied from an old List/read observation. No asset results are
        // captured; Library later evaluates this exact query against live data.
        SavedLibraryView? latest = await Find(id, cancellationToken);
        if (latest is null) return ApplyState(SavedViewApplyStatus.NotFound, null, SavedViewIssueCode.NotFound);
        if (latest.Version != expectedVersion || latest.DefinitionVersion != row.DefinitionVersion || latest.DefinitionJson != row.DefinitionJson)
            return ApplyState(SavedViewApplyStatus.VersionConflict, latest, SavedViewIssueCode.VersionConflict);
        cancellationToken.ThrowIfCancellationRequested();
        return new(SavedViewApplyStatus.Ready, latest, definition.Query, Array.Empty<SavedViewIssue>());
    }

    private async Task<(string? Json, SavedViewDefinitionResult Definition)> Prepare(LibraryQuery query, CancellationToken token)
    {
        string json;
        try { json = SavedViewDefinitionCodec.Encode(query); }
        catch (SavedViewDefinitionException error)
        { return (null, DefinitionBlocked(SavedViewDefinitionState.InvalidDefinition, error.Code)); }
        SavedViewDefinitionResult parsed = SavedViewDefinitionCodec.Decode(SavedViewLimits.DefinitionVersion, json);
        if (parsed.Query is null) return (null, parsed);
        return (json, await References(parsed.Query, token));
    }

    private async Task<SavedViewDefinitionResult> Evaluate(SavedLibraryView view, CancellationToken token)
    {
        SavedViewDefinitionResult parsed = SavedViewDefinitionCodec.Decode(view.DefinitionVersion, view.DefinitionJson);
        return parsed.Query is null ? parsed : await References(parsed.Query, token);
    }

    private async Task<SavedViewDefinitionResult> References(LibraryQuery query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (query.AuthorIds.Count == 0 && query.SeriesId is null && query.TagIds.Count == 0)
            return new(SavedViewDefinitionState.Supported, query, Array.Empty<SavedViewIssue>());
        try
        {
            TaxonomyValidationResult result = await _taxonomy.ValidateAsync(
                MetadataSelection.Create(null, query.AuthorIds, query.SeriesId, query.TagIds), token);
            token.ThrowIfCancellationRequested();
            if (result is null) return DefinitionBlocked(SavedViewDefinitionState.ReferenceValidationFailed, SavedViewIssueCode.ReferenceValidationFailed);
            if (result.Succeeded)
                return new(SavedViewDefinitionState.Supported, query, Array.Empty<SavedViewIssue>());
            return DefinitionBlocked(
                SavedViewDefinitionState.MissingOrWrongKindReferences,
                SavedViewIssueCode.MissingOrWrongKindReferences,
                result.ErrorCode);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return DefinitionBlocked(SavedViewDefinitionState.ReferenceValidationFailed, SavedViewIssueCode.ReferenceValidationFailed); }
    }

    private static SavedViewReference[]
        References(LibraryQuery query)
    {
        var references = new List<SavedViewReference>(
            query.AuthorIds.Count
            + query.TagIds.Count
            + (query.SeriesId.HasValue ? 1 : 0));
        references.AddRange(query.AuthorIds.Select(id =>
            new SavedViewReference(
                SavedViewReferenceKind.Author,
                id)));
        if (query.SeriesId is Guid series)
        {
            references.Add(new SavedViewReference(
                SavedViewReferenceKind.Series,
                series));
        }
        references.AddRange(query.TagIds.Select(id =>
            new SavedViewReference(
                SavedViewReferenceKind.Tag,
                id)));
        return references.ToArray();
    }

    private static LibraryQuery RemoveReferences(
        LibraryQuery query,
        IReadOnlyList<SavedViewReference> references)
    {
        var authors = new HashSet<Guid>(
            references
                .Where(reference =>
                    reference.Kind == SavedViewReferenceKind.Author)
                .Select(reference => reference.Id));
        var tags = new HashSet<Guid>(
            references
                .Where(reference =>
                    reference.Kind == SavedViewReferenceKind.Tag)
                .Select(reference => reference.Id));
        Guid? series = references.Any(reference =>
            reference.Kind == SavedViewReferenceKind.Series)
            ? null
            : query.SeriesId;
        return query with
        {
            AuthorIds = Array.AsReadOnly(
                query.AuthorIds
                    .Where(id => !authors.Contains(id))
                    .ToArray()),
            SeriesId = series,
            TagIds = Array.AsReadOnly(
                query.TagIds
                    .Where(id => !tags.Contains(id))
                    .ToArray())
        };
    }

    private async Task<SavedLibraryView?> Find(Guid id, CancellationToken token)
    {
        SavedLibraryView? row = await Read(() => _store.FindAsync(id, token), token);
        if (row is not null) { RequireRow(row); if (row.Id != id) throw StoreContractFailure(); }
        return row;
    }

    private static async Task<T> Read<T>(Func<Task<T>> action, CancellationToken token)
    {
        try { T result = await action(); token.ThrowIfCancellationRequested(); return result; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (SavedViewServiceException) { throw; }
        catch (Exception error) { throw new SavedViewServiceException(SavedViewIssueCode.StoreFailed, error); }
    }

    private static async Task<T> Write<T>(Func<Task<T>> action, CancellationToken token)
    {
        try { return await action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (SavedViewServiceException) { throw; }
        catch (Exception error) { throw new SavedViewServiceException(SavedViewIssueCode.StoreFailed, error); }
    }

    private static SavedViewCommandResult MapWrite(SavedViewWriteResult result, Guid id, long version, bool delete)
    {
        if (result is null || !Enum.IsDefined(result.Status)) throw StoreContractFailure();
        if (result.View is { } row) { RequireRow(row); if (row.Id != id) throw StoreContractFailure(); }
        return result.Status switch
        {
            SavedViewWriteStatus.NotFound => CommandState(SavedViewCommandStatus.NotFound, null, SavedViewIssueCode.NotFound),
            SavedViewWriteStatus.VersionConflict => CommandState(SavedViewCommandStatus.VersionConflict, result.View, SavedViewIssueCode.VersionConflict),
            SavedViewWriteStatus.Saved when delete => new(SavedViewCommandStatus.Saved, result.View, Array.Empty<SavedViewIssue>()),
            SavedViewWriteStatus.Saved when result.View is { } saved && saved.Version == checked(version + 1) =>
                new(SavedViewCommandStatus.Saved, saved, Array.Empty<SavedViewIssue>()),
            _ => throw StoreContractFailure()
        };
    }

    private static bool ValidSelection(Guid id, long revision) => id != Guid.Empty && revision is > 0 and < long.MaxValue;
    private static void RequireRow(SavedLibraryView row)
    {
        if (row is null || row.Id == Guid.Empty || row.Version < 1 || row.Name is null || row.DefinitionJson is null)
            throw StoreContractFailure();
    }
    private static string? Name(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string trimmed = name.Trim();
        if (trimmed.Length > SavedViewLimits.MaximumNameLength || trimmed.Any(char.IsControl)) return null;
        try { _ = new UTF8Encoding(false, true).GetByteCount(trimmed); return trimmed; }
        catch (EncoderFallbackException) { return null; }
    }
    private static SavedViewServiceException StoreContractFailure() =>
        new(SavedViewIssueCode.StoreFailed, new InvalidOperationException("saved_view.store_contract"));
    private static SavedViewCommandResult Blocked(string code) => CommandState(SavedViewCommandStatus.Blocked, null, code);
    private static SavedViewCommandResult CommandBlocked(
        SavedLibraryView? row,
        IReadOnlyList<SavedViewIssue> issues) =>
        new(
            SavedViewCommandStatus.Blocked,
            row,
            Array.AsReadOnly(issues.ToArray()));
    private static SavedViewReferenceInspectionResult InspectionFailure(
        SavedLibraryView row) =>
        new(
            SavedViewReferenceInspectionStatus.Blocked,
            row,
            [new SavedViewIssue(
                SavedViewIssueCode.ReferenceValidationFailed)]);
    private static SavedViewCommandResult CommandState(SavedViewCommandStatus status, SavedLibraryView? row, string code) =>
        new(status, row, Array.AsReadOnly(new[] { new SavedViewIssue(code) }));
    private static SavedViewApplyResult ApplyState(SavedViewApplyStatus status, SavedLibraryView? row, string code) =>
        new(status, row, null, Array.AsReadOnly(new[] { new SavedViewIssue(code) }));
    private static SavedViewDefinitionResult DefinitionBlocked(SavedViewDefinitionState state, string code, string? dependency = null) =>
        new(state, null, Array.AsReadOnly(new[] { new SavedViewIssue(code, dependency) }));
}
