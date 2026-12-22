using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.PerformanceProbe;

internal sealed record CaseResult(IReadOnlyList<LibraryAssetDto>? Cards = null,
    LibraryAssetDetailsDto? Details = null, IReadOnlyList<LibraryAssetAvailability>? States = null)
{
    internal int Count => Cards?.Count ?? States?.Count ?? (Details is null ? 0 : 1);
}
internal sealed record ProbeCase(int Scale, string Name, string Description, Guid[] ExpectedIds,
    Func<CancellationToken, Task<CaseResult>> Execute, Action<CaseResult> Validate)
{
    internal object Expectation => new { Scale, Name, Description, expectedCount = ExpectedIds.Length,
        expectedOrderedIdsSha256 = BaselineCases.Fingerprint(ExpectedIds),
        selectedIds = new[] { ExpectedIds[0], ExpectedIds[ExpectedIds.Length / 2], ExpectedIds[^1] }.Distinct().ToArray(),
        pagination = "None. Every matching row is materialized; no Take/Skip/page size." };
}

internal static class BaselineCases
{
    internal static string Fingerprint(IEnumerable<Guid> ids) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join("\n", ids.Select(id => id.ToString("D")))))).ToLowerInvariant();

    internal static ProbeCase[] Create(PreparedDataset data)
    {
        var store = new EfLibraryQueryStore(data.ReadFactory);
        var probe = new LocalLibraryAvailabilityProbe();
        var service = new LibraryQueryService(store, new EfDirectorySettingsStore(data.ReadFactory), probe);
        var all = data.Rows;
        var relativePaths = all.Select(r => r.RelativePath).ToArray();
        var byNewest = all.OrderByDescending(r => r.Index).ToArray();
        var cases = new List<ProbeCase>();

        void Search(string name, string description, LibraryQuery query, SyntheticRow[] expected, int expectedCount, bool metadataOnly = false)
        {
            if (expected.Length != expectedCount) throw new InvalidDataException("Synthetic oracle count inconsistent: " + name);
            cases.Add(new(data.Scale, name, description, expected.Select(r => r.Id).ToArray(),
                async ct => new(Cards: metadataOnly ? await store.SearchAsync(query, ct) : await service.SearchAsync(query, ct)),
                result => ValidateCards(result.Cards ?? throw new InvalidDataException("Cards absent."), expected, !metadataOnly)));
        }
        Search("metadata-default", "Public EfLibraryQueryStore.SearchAsync; metadata only, no availability annotation",
            LibraryQuery.Default, byNewest, data.Scale, metadataOnly: true);
        cases.Add(new(data.Scale, "availability-all", "Public LocalLibraryAvailabilityProbe; all real placeholder files, original input order",
            all.Select(r => r.Id).ToArray(), async ct => new(States: await probe.ProbeAsync(data.Library, relativePaths, ct)),
            result =>
            {
                var states = result.States ?? throw new InvalidDataException("Availability states absent.");
                Require(states.Count == data.Scale && states.All(s => s == LibraryAssetAvailability.Available), "Availability must be Available for every owned file.");
            }));
        Search("library-default", "Public LibraryQueryService.SearchAsync including real settings load + file availability",
            LibraryQuery.Default, byNewest, data.Scale);
        Search("search-cjk", "CJK substring in customized display names, full matching result + availability",
            LibraryQuery.Default with { SearchText = "合成中文" }, byNewest.Where(r => r.Index % 4 == 0 && r.Index % 5 != 0).ToArray(), data.Scale / 5);
        Search("search-filename", "Exact unique filename substring + availability",
            LibraryQuery.Default with { SearchText = "synthetic-000001.bin" }, all.Where(r => r.Index == 1).ToArray(), 1);
        Search("authors-tags-and", "Two author IDs AND two tag IDs using public query semantics + availability",
            LibraryQuery.Default with { AuthorIds = new[] { DatasetBuilder.Identity(data.Scale, 2, 2), DatasetBuilder.Identity(data.Scale, 2, 10) },
                TagIds = new[] { DatasetBuilder.Identity(data.Scale, 4, 2), DatasetBuilder.Identity(data.Scale, 4, 8) } },
            byNewest.Where(r => r.Index % 10 == 2 && r.Index % 8 == 2 && r.Index % 3 == 0).ToArray(), data.Scale == 1000 ? 8 : 83);
        Search("series", "Selected series; rows with deliberately absent series stay excluded",
            LibraryQuery.Default with { SeriesId = DatasetBuilder.Identity(data.Scale, 3, 2) },
            byNewest.Where(r => r.Index % 4 == 2 && r.Index % 7 != 0).ToArray(), data.Scale == 1000 ? 214 : 2143);
        Search("sort-created-asc", "Full result sorted by CreatedAt ascending + availability",
            LibraryQuery.Default with { SortDirection = LibrarySortDirection.Ascending }, all, data.Scale);
        Search("sort-display-asc", "Full bilingual/fallback display-name NOCASE sort + availability; ASCII/CJK fixture alphabet only",
            LibraryQuery.Default with { SortField = LibrarySortField.DisplayName, SortDirection = LibrarySortDirection.Ascending },
            all.OrderBy(r => r.DisplayName ?? r.Filename, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Filename, StringComparer.OrdinalIgnoreCase).ToArray(), data.Scale);
        Search("sort-filename-desc", "Full filename descending sort + availability",
            LibraryQuery.Default with { SortField = LibrarySortField.ActualFilename },
            all.OrderByDescending(r => r.Filename, StringComparer.OrdinalIgnoreCase).ToArray(), data.Scale);

        foreach (var (name, index) in new[] { ("details-first", 1), ("details-middle", data.Scale / 2), ("details-last", data.Scale) })
        {
            var expected = all[index - 1];
            cases.Add(new(data.Scale, name, $"Public LibraryQueryService.GetDetailsAsync for dataset index {index}; metadata author/series/tag joins and availability",
                new[] { expected.Id }, async ct => new(Details: await service.GetDetailsAsync(expected.Id, ct)), result => ValidateDetails(result.Details, expected)));
        }
        return cases.ToArray();
    }

    private static void ValidateCards(IReadOnlyList<LibraryAssetDto> cards, SyntheticRow[] expected, bool annotated)
    {
        Require(cards.Count == expected.Length, $"Expected {expected.Length} cards; actual {cards.Count}.");
        for (var i = 0; i < expected.Length; i++) ValidateCard(cards[i], expected[i], annotated);
    }
    private static void ValidateCard(LibraryAssetDto card, SyntheticRow expected, bool annotated)
    {
        Require(card.Id == expected.Id && card.ActualFilename == expected.Filename && card.RelativePath == expected.RelativePath &&
            card.DisplayName == (expected.DisplayName ?? expected.Filename) && card.HasCustomDisplayName == (expected.DisplayName is not null) &&
            card.MediaKind == MediaKind.Image && card.MetadataVersion == 1 && card.CreatedAtUtc == expected.Created,
            "Card identity/order/metadata mismatch: " + expected.Id);
        Require(annotated ? card.Availability == LibraryAssetAvailability.Available : card.Availability is null,
            "Unexpected availability (Unknown/missing does not count as a passing fixture): " + expected.Id);
    }
    private static void ValidateDetails(LibraryAssetDetailsDto? details, SyntheticRow expected)
    {
        Require(details is not null, "Selected details missing: " + expected.Id);
        var actual = details!; ValidateCard(actual.Card, expected, annotated: true);
        Require(actual.Size == expected.Size && actual.Sha256 == expected.Sha256, "Details size/SHA mismatch.");
        var metadata = actual.Metadata;
        Require(metadata.Owner.Id == expected.Id && metadata.Owner.Kind == MetadataOwnerKind.MediaAsset &&
            metadata.DisplayName == expected.DisplayName && metadata.Version == 1, "Metadata owner/version mismatch.");
        Require(metadata.Authors.Select(t => t.Id).SequenceEqual(expected.Authors) && metadata.Tags.Select(t => t.Id).SequenceEqual(expected.Tags) &&
            metadata.Series?.Id == expected.Series, "Author/tag ordinal or series identity mismatch.");
        Require(metadata.Authors.All(t => t.Kind == TaxonomyKind.Author) && metadata.Tags.All(t => t.Kind == TaxonomyKind.Tag) &&
            (metadata.Series is null || metadata.Series.Kind == TaxonomyKind.Series), "Taxonomy kind mismatch.");
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidDataException(message); }
}
