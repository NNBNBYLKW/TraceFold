using System.Security.Principal;
using System.Text;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

/// <summary>
/// Definitions only. Requires a separately authorized real private-session scope:
/// current SID, fresh isolated control-plane files/leases, Win32 identities and
/// owned work mkdir/copy/rename/drain. No production namespace, DB, Host or GUI.
/// </summary>
[Trait("Effects", "OwnedNativePrivateSpaceOperationPublish")]
public sealed class ComicDirectoryPrivateLeasePublishTests
{
    [Fact]
    public async Task Private_legacy_operation_stages_and_publishes_the_same_owned_payload_on_one_volume()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("fixture.windows_private_session_required");
        CancellationToken token = TestContext.Current.CancellationToken;
        string root = ComicFixtures.DirectoryPath();
        string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        string inbox = Directory.CreateDirectory(Path.Combine(data, "inbox")).FullName;
        string library = Directory.CreateDirectory(Path.Combine(data, "library")).FullName;
        string work = Directory.CreateDirectory(Path.Combine(data, "work")).FullName;
        string source = Directory.CreateDirectory(Path.Combine(root, "original")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        byte[] png = ComicFixtures.Png(), note = Encoding.UTF8.GetBytes("retained inventory");
        await WriteNewAsync(Path.Combine(source, "10.png"), png, token);
        await WriteNewAsync(Path.Combine(source, "2.png"), png, token);
        await WriteNewAsync(Path.Combine(source, "notes.txt"), note, token);
        var reader = new DirectoryComicSourceReader();
        ComicSourceManifest expected = await reader.IndexOriginalAsync(source, ["10.png", "2.png"], token);
        var resolver = new Win32RootIdentityResolver();
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("fixture.current_sid_required");
        // All registry/lease files are under this retained fresh GUID, never the
        // configured production namespace. This is the real private coordinator.
        var coordinator = new JsonRootClaimCoordinator(
            new SpaceRegistryLocation(Path.Combine(root, "control"), sid), resolver, Guid.NewGuid());
        await using ILegacyWriterSession session = await coordinator.BeginLegacyAsync([data], token);
        var stager = ComicDirectoryStager.ForLegacy(session, reader);
        Guid ingestId = Guid.NewGuid();
        ComicDirectoryStagingLease stage = await stager.StageAsync(
            new(ComicSourceKind.ImageDirectory, source, expected.SourceSha256, expected.SourceLength,
                expected.Pages.Select(page => page.RelativePath).ToArray()), expected, token);
        string operationRoot = stage.OuterRoot;
        RootIdentity originalPayload = ReadIdentity(resolver, stage.PayloadPath);
        Assert.Equal(ReadIdentity(resolver, library).VolumeSerialNumber, originalPayload.VolumeSerialNumber);
        Assert.NotEqual(ingestId, stage.OperationId);
        Assert.Same(stage.Staged, stage.Staged);
        CommittedComicSource committed;
        await using (stage)
        {
            // No FakeCap, fixed operation, or held test payload probe crosses
            // this call. The production use/lease owns the scoped callback.
            committed = await new ControlledMediaStorage(new UnusedHasher()).PublishDirectoryAsync(
                ingestId, new LibraryFolders(inbox, library, work), stage, "published-volume", token);
            Assert.Equal(stage.OperationId, committed.StageOperationId);
            Assert.False(Directory.Exists(stage.PayloadPath));
            Assert.Equal(originalPayload, ReadIdentity(resolver, committed.FullPath));
            Assert.Same(expected, committed.ExpectedManifest);
            ComicSourceManifest target = await reader.IndexAsync(committed.FullPath,
                expected.Pages.Select(page => page.RelativePath).ToArray(), token);
            Assert.Equal(expected.Pages, target.Pages);
            Assert.Equal(expected.DirectoryFiles, target.DirectoryFiles);
            Assert.Equal(expected.Directories, target.Directories);
            Assert.Equal(expected.SourceSha256, target.SourceSha256);
            Assert.Equal(expected.PageTimes, committed.ExpectedManifest.PageTimes);
        }
        Assert.Equal(true, stage.OperationReleased);
        Assert.Equal(true, stage.ChildrenCleaned);
        Assert.True(Directory.Exists(operationRoot)); // Pinned outer root is retained.
        await session.CompleteDrainAsync(token);
        Assert.Equal(originalPayload, ReadIdentity(resolver, committed.FullPath));
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(source, "10.png"), token));
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(source, "2.png"), token));
        Assert.Equal(note, await File.ReadAllBytesAsync(Path.Combine(source, "notes.txt"), token));
        ComicSourceManifest originalAfter = await reader.IndexOriginalAsync(source, ["10.png", "2.png"], token);
        Assert.Equal(expected.SourceSha256, originalAfter.SourceSha256);
        Assert.Equal(expected.PageTimes, originalAfter.PageTimes);
        // Retain all fixture trees and control-plane facts; no recursive sweep.
    }

    private static RootIdentity ReadIdentity(Win32RootIdentityResolver resolver, string path)
    {
        using IRootIdentityHandle handle = resolver.Resolve(path);
        return handle.Snapshot.Identity; // Dispose before any payload rename.
    }
    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await output.WriteAsync(bytes, token);
    }
    private sealed class UnusedHasher : IFileHasher
    {
        public Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("fixture.directory_publish_must_not_use_file_hasher");
    }
}

