using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

[Trait("Effects", "OwnedSourceTimeFilesystem")]
public sealed class ComicSourceTimeCaptureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Raw_zip_record_is_captured_without_default_1980_or_machine_zone(bool invalid)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.CreateEntry("1.png");
            entry.LastWriteTime = new DateTimeOffset(2020, 6, 7, 12, 34, 56, TimeSpan.Zero);
            using Stream payload = entry.Open(); payload.Write(ComicFixtures.Png());
        }
        byte[] bytes = memory.ToArray();
        if (invalid)
        {
            int central = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 22 + 16, 4)));
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(central + 12, 4), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10, 4), 0);
        }
        string path = Path.Combine(ComicFixtures.DirectoryPath(), "times.cbz");
        await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await output.WriteAsync(bytes, TestContext.Current.CancellationToken);
        ComicArchiveManifest manifest = await new CbzArchiveReader().IndexAsync(path,
            Convert.ToHexString(SHA256.HashData(bytes)), bytes.LongLength, TestContext.Current.CancellationToken);
        ComicSourceTimeFacts time = manifest.GetPageTime(manifest.Pages[0].PageId);
        if (invalid) Assert.Equal(ComicSourceTimeFacts.Unknown, time);
        else
        {
            Assert.Equal(new DateTime(2020, 6, 7, 12, 34, 56, DateTimeKind.Unspecified), time.WallTime);
            Assert.Null(time.UtcInstant); Assert.Equal(ComicTimeZoneConfidence.UnspecifiedWallTime, time.ZoneConfidence);
        }
    }

    [Fact]
    public async Task Directory_original_time_survives_copy_verification_and_open_without_target_backfill()
    {
        string root = ComicFixtures.DirectoryPath();
        string original = Directory.CreateDirectory(Path.Combine(root, "original")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        byte[] png = ComicFixtures.Png();
        foreach (string folder in new[] { original, target })
        {
            await using var output = new FileStream(Path.Combine(folder, "1.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await output.WriteAsync(png, TestContext.Current.CancellationToken);
        }
        DateTime originalUtc = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(original, "1.png"), originalUtc);
        File.SetLastWriteTimeUtc(Path.Combine(target, "1.png"), new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc));
        var directory = new DirectoryComicSourceReader();
        var dispatcher = new ComicSourceReader(new CbzArchiveReader(), directory);
        ComicSourceManifest expected = await dispatcher.IndexAsync(new(ComicSourceKind.ImageDirectory, original,
            TimeCapture: ComicSourceTimeCapture.OriginalSource), TestContext.Current.CancellationToken);
        ComicSourceManifest verify = await directory.IndexAsync(target, null, TestContext.Current.CancellationToken);
        Assert.Empty(verify.PageTimes);
        Assert.Equal(expected.SourceSha256, verify.SourceSha256); Assert.Equal(expected.Pages, verify.Pages);

        await using IComicSourceSession opened = await directory.OpenAsync(target, expected, TestContext.Current.CancellationToken);

        ComicSourceTimeFacts facts = opened.Manifest.GetPageTime(expected.Pages[0].PageId);
        Assert.Equal(new DateTimeOffset(originalUtc), facts.UtcInstant);
        Assert.Equal(ComicSourceTimeOrigin.OriginalDirectoryLastWriteUtc, facts.Origin);
        Assert.Equal(ComicTimeZoneConfidence.ReportedUtc, facts.ZoneConfidence);
        Assert.Equal(expected.PageTimes, opened.Manifest.PageTimes);
    }
}
