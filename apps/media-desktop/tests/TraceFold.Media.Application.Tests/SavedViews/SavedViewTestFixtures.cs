using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Domain.Metadata;

namespace TraceFold.Media.Application.Tests.SavedViews;

/// <summary>One in-memory current-Host store per fixture; no DB/path/global current-space lookup.</summary>
internal sealed class SavedViewTestStore : ISavedViewStore
{
    internal readonly Dictionary<Guid, SavedLibraryView> Rows = [];
    internal int Writes;
    internal int Reads;
    internal int ReferenceRepairAttempts;
    internal Exception? ReadFailure, WriteFailure;
    internal Action? BeforeWrite;
    internal readonly HashSet<(SavedViewReferenceKind Kind, Guid Id)>
        ReferenceValidity = [];
    public Task<IReadOnlyList<SavedLibraryView>> ListAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Reads++;
        return ReadFailure is null ? Task.FromResult<IReadOnlyList<SavedLibraryView>>(Rows.Values.ToArray())
            : Task.FromException<IReadOnlyList<SavedLibraryView>>(ReadFailure);
    }
    public Task<SavedLibraryView?> FindAsync(Guid id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Reads++;
        return ReadFailure is null ? Task.FromResult(Rows.GetValueOrDefault(id)) : Task.FromException<SavedLibraryView?>(ReadFailure);
    }
    public Task<SavedLibraryView> CreateAsync(string name, int version, string json, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); BeforeWrite?.Invoke(); Writes++;
        if (WriteFailure is not null) return Task.FromException<SavedLibraryView>(WriteFailure);
        var row = new SavedLibraryView(Guid.NewGuid(), name, 1, version, json); Rows.Add(row.Id, row);
        return Task.FromResult(row);
    }
    public Task<SavedViewWriteResult> TryUpdateDefinitionAsync(Guid id, long revision, int schema, string json, CancellationToken token) =>
        Write(id, revision, row => row with { Version = checked(row.Version + 1), DefinitionVersion = schema, DefinitionJson = json }, false, token);
    public Task<SavedViewWriteResult> TryRenameAsync(Guid id, long revision, string name, CancellationToken token) =>
        Write(id, revision, row => row with { Version = checked(row.Version + 1), Name = name }, false, token);
    public Task<SavedViewWriteResult> TryDeleteAsync(Guid id, long revision, CancellationToken token) =>
        Write(id, revision, static row => row, true, token);
    public Task<SavedViewReferenceRepairWriteResult>
        TryRemoveInvalidReferenceAsync(
            Guid id,
            long revision,
            int expectedDefinitionVersion,
            string expectedDefinitionJson,
            SavedViewReference removed,
            int definitionVersion,
            string definitionJson,
            IReadOnlyList<SavedViewReference> remainingReferences,
            CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ReferenceRepairAttempts++;
        BeforeWrite?.Invoke();
        if (!Rows.TryGetValue(id, out SavedLibraryView? row))
        {
            return Task.FromResult(
                new SavedViewReferenceRepairWriteResult(
                    SavedViewReferenceRepairWriteStatus.NotFound,
                    null));
        }
        if (row.Version != revision
            || row.DefinitionVersion != expectedDefinitionVersion
            || row.DefinitionJson != expectedDefinitionJson)
        {
            return Task.FromResult(
                new SavedViewReferenceRepairWriteResult(
                    SavedViewReferenceRepairWriteStatus.VersionConflict,
                    row));
        }
        bool removedStillValid = ReferenceValidity.Contains(
            (removed.Kind, removed.Id));
        bool remainingValid = remainingReferences.All(reference =>
            ReferenceValidity.Contains(
                (reference.Kind, reference.Id)));
        if (removedStillValid || !remainingValid)
        {
            return Task.FromResult(
                new SavedViewReferenceRepairWriteResult(
                    SavedViewReferenceRepairWriteStatus.ReferenceChanged,
                    row));
        }
        SavedLibraryView next = row with
        {
            Version = checked(row.Version + 1),
            DefinitionVersion = definitionVersion,
            DefinitionJson = definitionJson
        };
        Rows[id] = next;
        Writes++;
        return Task.FromResult(
            new SavedViewReferenceRepairWriteResult(
                SavedViewReferenceRepairWriteStatus.Saved,
                next));
    }

    public Task<SavedViewReferenceRepairWriteResult>
        TryRemoveInvalidReferencesAsync(
            Guid id,
            long revision,
            int expectedDefinitionVersion,
            string expectedDefinitionJson,
            IReadOnlyList<SavedViewReference> expectedReferences,
            IReadOnlyList<SavedViewReference> invalidReferences,
            int definitionVersion,
            string definitionJson,
            IReadOnlyList<SavedViewReference> remainingReferences,
            CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ReferenceRepairAttempts++;
        BeforeWrite?.Invoke();
        if (!Rows.TryGetValue(id, out SavedLibraryView? row))
        {
            return Task.FromResult(
                new SavedViewReferenceRepairWriteResult(
                    SavedViewReferenceRepairWriteStatus.NotFound,
                    null));
        }
        if (row.Version != revision
            || row.DefinitionVersion != expectedDefinitionVersion
            || row.DefinitionJson != expectedDefinitionJson)
        {
            return Task.FromResult(
                new SavedViewReferenceRepairWriteResult(
                    SavedViewReferenceRepairWriteStatus.VersionConflict,
                    row));
        }
        bool selectedReferenceRecovered = invalidReferences.Any(
            reference => ReferenceValidity.Contains(
                (reference.Kind, reference.Id)));
        bool completeRemainingStateValid = remainingReferences.All(
            reference => ReferenceValidity.Contains(
                (reference.Kind, reference.Id)));
        bool completeSet =
            new HashSet<SavedViewReference>(invalidReferences)
                .Union(remainingReferences)
                .ToHashSet()
                .SetEquals(expectedReferences)
            && invalidReferences.Distinct().Count()
                == invalidReferences.Count
            && remainingReferences.Distinct().Count()
                == remainingReferences.Count
            && !invalidReferences.Intersect(remainingReferences).Any();
        if (selectedReferenceRecovered
            || !completeRemainingStateValid
            || !completeSet)
        {
            return Task.FromResult(
                new SavedViewReferenceRepairWriteResult(
                    SavedViewReferenceRepairWriteStatus.ReferenceChanged,
                    row));
        }
        SavedLibraryView next = row with
        {
            Version = checked(row.Version + 1),
            DefinitionVersion = definitionVersion,
            DefinitionJson = definitionJson
        };
        Rows[id] = next;
        Writes++;
        return Task.FromResult(
            new SavedViewReferenceRepairWriteResult(
                SavedViewReferenceRepairWriteStatus.Saved,
                next));
    }
    private Task<SavedViewWriteResult> Write(Guid id, long revision, Func<SavedLibraryView, SavedLibraryView> change, bool delete, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); BeforeWrite?.Invoke(); Writes++;
        if (WriteFailure is not null) return Task.FromException<SavedViewWriteResult>(WriteFailure);
        if (!Rows.TryGetValue(id, out SavedLibraryView? row)) return Task.FromResult(new SavedViewWriteResult(SavedViewWriteStatus.NotFound, null));
        if (row.Version != revision) return Task.FromResult(new SavedViewWriteResult(SavedViewWriteStatus.VersionConflict, row));
        if (delete) { Rows.Remove(id); return Task.FromResult(new SavedViewWriteResult(SavedViewWriteStatus.Saved, null)); }
        SavedLibraryView next = change(row); Rows[id] = next;
        return Task.FromResult(new SavedViewWriteResult(SavedViewWriteStatus.Saved, next));
    }
}

internal sealed class SavedViewTestTaxonomy : ITaxonomyLookup
{
    internal readonly HashSet<(TaxonomyKind Kind, Guid Id)> Terms = [];
    internal int Reads;
    internal int BatchReads;
    internal Exception? Failure;
    internal string? BatchErrorOverride;
    internal Action? OnRead;
    public Task<TaxonomyValidationResult> ValidateAsync(MetadataSelection selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); Reads++; OnRead?.Invoke();
        if (Failure is not null) return Task.FromException<TaxonomyValidationResult>(Failure);
        bool valid = selection.AuthorIds.All(id => Terms.Contains((TaxonomyKind.Author, id)))
            && (selection.SeriesId is not { } series || Terms.Contains((TaxonomyKind.Series, series)))
            && selection.TagIds.All(id => Terms.Contains((TaxonomyKind.Tag, id)));
        return Task.FromResult(valid ? TaxonomyValidationResult.Success : new TaxonomyValidationResult(false, "metadata.taxonomy_missing_or_wrong_kind"));
    }

    public Task<IReadOnlyList<TaxonomyReferenceValidationResult>>
        ValidateReferencesAsync(
            IReadOnlyList<(TaxonomyKind Kind, Guid Id)> references,
            CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Reads++;
        BatchReads++;
        OnRead?.Invoke();
        if (Failure is not null)
        {
            return Task.FromException<
                IReadOnlyList<TaxonomyReferenceValidationResult>>(
                Failure);
        }
        IReadOnlyList<TaxonomyReferenceValidationResult> results =
            Array.AsReadOnly(references
                .Select(reference =>
                    BatchErrorOverride is null
                    && Terms.Contains((reference.Kind, reference.Id))
                        ? new TaxonomyReferenceValidationResult(
                            reference.Kind,
                            reference.Id,
                            true,
                            null)
                        : BatchErrorOverride is null
                        && Terms.Any(term =>
                            term.Id == reference.Id)
                            ? new TaxonomyReferenceValidationResult(
                                reference.Kind,
                                reference.Id,
                                false,
                                "metadata.taxonomy_kind_mismatch")
                        : new TaxonomyReferenceValidationResult(
                            reference.Kind,
                            reference.Id,
                            false,
                            BatchErrorOverride
                                ?? "metadata.taxonomy_missing"))
                .ToArray());
        return Task.FromResult(results);
    }
}
