using System.IO.Compression;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Software;

public sealed class SoftwarePackageInspectorUnicodePathTests
{
    [Fact]
    public async Task Directory_rejects_members_that_collide_only_by_unicode_normalization()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("fixture.windows_unicode_fs_required");
        using TestDirectory testRoot = TestDirectory.Create();
        string nfc = "caf\u00e9.bin";
        string nfd = "cafe\u0301.bin";
        Assert.NotEqual(nfc, nfd);
        await WriteNewAsync(Path.Combine(testRoot.Path, nfc), [1]);
        await WriteNewAsync(Path.Combine(testRoot.Path, nfd), [2]);

        SoftwarePreviewException failure =
            await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                new SoftwarePackageInspector().InspectAsync(
                    new SoftwarePreviewRequest(
                        testRoot.Path, SoftwarePackageSourceKind.Directory),
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, failure.Code);
    }

    [Fact]
    public async Task Zip_rejects_members_that_collide_only_by_unicode_normalization()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        string archivePath = Path.Combine(testRoot.Path, "unicode-collision.zip");
        await using (var stream = new FileStream(archivePath, FileMode.CreateNew,
                         FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create,
                   leaveOpen: false))
        {
            byte[] first = [1];
            byte[] second = [2];
            ZipArchiveEntry nfc =
                archive.CreateEntry("caf\u00e9.bin", CompressionLevel.NoCompression);
            await using (Stream output = nfc.Open())
                await output.WriteAsync(
                    first, TestContext.Current.CancellationToken);
            ZipArchiveEntry nfd =
                archive.CreateEntry("cafe\u0301.bin", CompressionLevel.NoCompression);
            await using (Stream output = nfd.Open())
                await output.WriteAsync(
                    second, TestContext.Current.CancellationToken);
        }

        SoftwarePreviewException failure =
            await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                new SoftwarePackageInspector().InspectAsync(
                    new SoftwarePreviewRequest(
                        archivePath, SoftwarePackageSourceKind.ZipArchive),
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwarePreviewErrorCode.MemberAmbiguous, failure.Code);
    }

    private static async Task WriteNewAsync(string path, byte[] content)
    {
        await using var output = new FileStream(path, FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await output.WriteAsync(content,
            TestContext.Current.CancellationToken);
    }
}
