using TraceFold.Media.Application.Comics;
using Xunit;

namespace TraceFold.Media.Application.Tests.Comics;

public sealed class ComicSourceTimeFactsTests
{
    [Fact]
    public void Zip_record_keeps_unspecified_wall_clock_and_invalid_record_is_unknown()
    {
        ushort date = (ushort)(((2020 - 1980) << 9) | (6 << 5) | 7);
        ushort time = (ushort)((12 << 11) | (34 << 5) | 28);
        ComicSourceTimeFacts value = ComicSourceTimeFacts.FromZipDos(date, time);
        Assert.Equal(new DateTime(2020, 6, 7, 12, 34, 56, DateTimeKind.Unspecified), value.WallTime);
        Assert.Null(value.UtcInstant);
        Assert.Equal(ComicTimeZoneConfidence.UnspecifiedWallTime, value.ZoneConfidence);
        Assert.Equal(ComicSourceTimeQuality.RecordedUnverified, value.Quality);
        Assert.Equal(2, value.ResolutionSeconds);
        Assert.Equal(ComicSourceTimeFacts.Unknown, ComicSourceTimeFacts.FromZipDos(0, 0));
    }

    [Fact]
    public void Missing_map_is_unknown_and_time_map_does_not_change_cbz_v1_identity_or_page_equality()
    {
        ComicArchiveManifest plain = Archive();
        Guid id = plain.Pages[0].PageId;
        var input = new Dictionary<Guid, ComicSourceTimeFacts> { [id] = Zip(2) };
        var captured = new ComicArchiveManifest(plain.SourceSha256, plain.SourceLength, plain.Pages, input);
        input[id] = Zip(3);
        Assert.Equal(ComicSourceTimeFacts.Unknown, plain.GetPageTime(id));
        Assert.Equal(Zip(2), captured.GetPageTime(id));
        Assert.Equal(plain.Pages, captured.Pages);
        Assert.Equal(plain.NaturalPageIds, captured.NaturalPageIds);
        Assert.Equal(plain.SourceSha256, captured.SourceSha256);
        Assert.Equal(id, ComicPageIdentity.Create(plain.SourceSha256, plain.Pages[0].EntryIndex, plain.Pages[0].EntryName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unknown_is_always_last_equal_time_is_natural_and_sort_does_not_mutate_manifest(bool descending)
    {
        ComicArchiveManifest archive = Archive();
        var facts = new Dictionary<Guid, ComicSourceTimeFacts>
        { [archive.Pages[0].PageId] = Zip(2), [archive.Pages[1].PageId] = Zip(2), [archive.Pages[2].PageId] = Zip(1) };
        ComicSourceManifest common = ComicSourceManifest.FromArchive(new(archive.SourceSha256,
            archive.SourceLength, archive.Pages, facts));

        ComicSourceTimeOrderResult result = ComicSourceTimeOrder.Create(common, descending);

        Guid[] expected = descending
            ? [archive.Pages[1].PageId, archive.Pages[0].PageId, archive.Pages[2].PageId, archive.Pages[3].PageId]
            : [archive.Pages[2].PageId, archive.Pages[1].PageId, archive.Pages[0].PageId, archive.Pages[3].PageId];
        Assert.Equal(expected, result.PageIds);
        Assert.True(result.HasUnknown); Assert.True(result.HasUncertainZone); Assert.False(result.HasIncomparable);
        Assert.Equal(archive.Pages.Select(page => page.PageId), common.Pages.Select(page => page.PageId));
    }

    [Fact]
    public void Mixed_origin_is_not_assumed_to_share_zip_timezone()
    {
        ComicArchiveManifest archive = Archive();
        var facts = new Dictionary<Guid, ComicSourceTimeFacts>
        {
            [archive.Pages[0].PageId] = Zip(2),
            [archive.Pages[1].PageId] = ComicSourceTimeFacts.FromOriginalDirectoryUtc(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc))
        };
        ComicSourceManifest manifest = ComicSourceManifest.FromArchive(new(archive.SourceSha256, archive.SourceLength, archive.Pages, facts));
        ComicSourceTimeOrderResult result = ComicSourceTimeOrder.Create(manifest, false);
        Assert.True(result.HasIncomparable); Assert.True(result.HasUnknown);
        Assert.Equal(archive.Pages[0].PageId, result.PageIds[0]);
        Assert.Equal(ComicSourceTimeFacts.Unknown, ComicSourceTimeFacts.FromOriginalDirectoryUtc(new DateTime(2020, 1, 1)));
    }

    private static ComicSourceTimeFacts Zip(int day) => ComicSourceTimeFacts.FromZipDos((ushort)(((2020 - 1980) << 9) | (1 << 5) | day), 0);
    private static ComicArchiveManifest Archive()
    {
        string sha = new('A', 64);
        ComicPageManifest[] pages = new[] { "10.png", "2.png", "1.png", "missing.png" }.Select((name, index) => new ComicPageManifest(
            ComicPageIdentity.Create(sha, index, name), index, index, name, ComicImageFormat.Png, 64, 64, 0, 1, 1)).ToArray();
        return new(sha, 300, pages);
    }
}
