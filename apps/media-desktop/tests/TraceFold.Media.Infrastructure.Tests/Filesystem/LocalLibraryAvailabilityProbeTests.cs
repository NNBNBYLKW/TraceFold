using System.Diagnostics;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Filesystem;

public sealed class LocalLibraryAvailabilityProbeTests
{
    [Fact]
    public async Task ProbeAsync_distinguishes_available_and_confirmed_missing()
    {
        using TestDirectory root = TestDirectory.Create();
        await File.WriteAllTextAsync(
            Path.Combine(root.Path, "present.jpg"),
            "present",
            TestContext.Current.CancellationToken);
        var probe = new LocalLibraryAvailabilityProbe();

        IReadOnlyList<LibraryAssetAvailability> result = await probe.ProbeAsync(
            root.Path,
            ["present.jpg", "missing.jpg"],
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                LibraryAssetAvailability.Available,
                LibraryAssetAvailability.ConfirmedMissing
            ],
            result);
    }

    [Fact]
    public async Task ProbeAsync_handles_directory_assets_by_explicit_kind()
    {
        using TestDirectory root = TestDirectory.Create();
        Directory.CreateDirectory(
            Path.Combine(root.Path, "present-comic"));
        await File.WriteAllTextAsync(
            Path.Combine(root.Path, "not-a-directory"),
            "file",
            TestContext.Current.CancellationToken);
        var probe = new LocalLibraryAvailabilityProbe();

        IReadOnlyList<LibraryAssetAvailability> result =
            await probe.ProbeAsync(
                root.Path,
                [
                    new LibraryAvailabilityEntry(
                        "present-comic",
                        LibraryAssetEntryKind.ImageDirectory),
                    new LibraryAvailabilityEntry(
                        "missing-comic",
                        LibraryAssetEntryKind.ImageDirectory),
                    new LibraryAvailabilityEntry(
                        "not-a-directory",
                        LibraryAssetEntryKind.ImageDirectory)
                ],
                TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                LibraryAssetAvailability.Available,
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.InvalidPath
            ],
            result);
    }

    [Fact]
    public async Task ProbeAsync_retains_records_when_root_is_missing()
    {
        using TestDirectory parent = TestDirectory.Create();
        string missingRoot = Path.Combine(parent.Path, "missing-library");
        var probe = new LocalLibraryAvailabilityProbe();

        IReadOnlyList<LibraryAssetAvailability> result = await probe.ProbeAsync(
            missingRoot,
            ["photo.jpg", "video.mp4"],
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                LibraryAssetAvailability.RootMissing,
                LibraryAssetAvailability.RootMissing
            ],
            result);
    }

    [Theory]
    [InlineData("../outside.jpg")]
    [InlineData(@"C:\outside.jpg")]
    [InlineData("")]
    public async Task ProbeAsync_refuses_relative_paths_outside_the_root(
        string relativePath)
    {
        using TestDirectory root = TestDirectory.Create();
        var probe = new LocalLibraryAvailabilityProbe();

        LibraryAssetAvailability result = Assert.Single(
            await probe.ProbeAsync(
                root.Path,
                [relativePath],
                TestContext.Current.CancellationToken));

        Assert.Equal(LibraryAssetAvailability.InvalidPath, result);
    }

    [Fact]
    public async Task ProbeAsync_never_confirms_missing_through_a_broken_directory_link()
    {
        using TestDirectory parent = TestDirectory.Create();
        string target = Path.Combine(parent.Path, "target");
        string link = Path.Combine(parent.Path, "library-link");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(
            Path.Combine(target, "photo.jpg"),
            "present",
            TestContext.Current.CancellationToken);
        await CreateJunctionAsync(
            link,
            target,
            TestContext.Current.CancellationToken);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        var probe = new LocalLibraryAvailabilityProbe();

        try
        {
            LibraryAssetAvailability online = Assert.Single(
                await probe.ProbeAsync(
                    link,
                    ["photo.jpg"],
                    TestContext.Current.CancellationToken));
            Assert.Equal(LibraryAssetAvailability.Unknown, online);

            DeleteOwnedTree(parent.Path, target);
            LibraryAssetAvailability broken = Assert.Single(
                await probe.ProbeAsync(
                    link,
                    ["photo.jpg"],
                    TestContext.Current.CancellationToken));

            Assert.Equal(LibraryAssetAvailability.Unknown, broken);
        }
        finally
        {
            try
            {
                Directory.Delete(link);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    [Fact]
    public async Task ProbeAsync_fails_closed_for_a_higher_linked_ancestor()
    {
        using TestDirectory parent = TestDirectory.Create();
        string library = Path.Combine(parent.Path, "library");
        string target = Path.Combine(parent.Path, "asset-target");
        string linkedAncestor = Path.Combine(library, "linked-parent");
        Directory.CreateDirectory(library);
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(Path.Combine(target, "nested"));
        await File.WriteAllTextAsync(
            Path.Combine(target, "nested", "photo.jpg"),
            "present",
            TestContext.Current.CancellationToken);
        await CreateJunctionAsync(
            linkedAncestor,
            target,
            TestContext.Current.CancellationToken);
        Assert.True(File.GetAttributes(linkedAncestor).HasFlag(
            FileAttributes.ReparsePoint));
        var probe = new LocalLibraryAvailabilityProbe();
        string relativePath = "linked-parent/nested/photo.jpg";

        try
        {
            LibraryAssetAvailability online = Assert.Single(
                await probe.ProbeAsync(
                    library,
                    [relativePath],
                    TestContext.Current.CancellationToken));
            Assert.Equal(LibraryAssetAvailability.Unknown, online);

            DeleteOwnedTree(parent.Path, target);
            LibraryAssetAvailability broken = Assert.Single(
                await probe.ProbeAsync(
                    library,
                    [relativePath],
                    TestContext.Current.CancellationToken));

            Assert.Equal(LibraryAssetAvailability.Unknown, broken);
        }
        finally
        {
            try
            {
                Directory.Delete(linkedAncestor);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    [Fact]
    public async Task Batch_candidates_never_enumerate_through_a_higher_linked_ancestor_online_or_broken()
    {
        using TestDirectory parent = TestDirectory.Create();
        string library = Path.Combine(parent.Path, "library");
        string target = Path.Combine(parent.Path, "batch-target");
        string link = Path.Combine(library, "linked-parent");
        Directory.CreateDirectory(library);
        Directory.CreateDirectory(Path.Combine(target, "nested"));
        string[] paths = Enumerable.Range(0, LibraryAvailabilityMetadataBatch.MinimumCandidatesPerDirectory)
            .Select(i => $"linked-parent/nested/p{i}.bin").ToArray();
        foreach (string path in paths)
            await File.WriteAllTextAsync(Path.Combine(target, "nested", Path.GetFileName(path)), "owned", TestContext.Current.CancellationToken);
        await CreateJunctionAsync(link, target, TestContext.Current.CancellationToken);
        int enumerations = 0;
        var probe = new LocalLibraryAvailabilityProbe(directory =>
        { enumerations++; return LibraryAvailabilityMetadataBatch.Enumerate(directory); });
        try
        {
            Assert.All(await probe.ProbeAsync(library, paths, TestContext.Current.CancellationToken),
                state => Assert.Equal(LibraryAssetAvailability.Unknown, state));
            DeleteOwnedTree(parent.Path, target);
            Assert.All(await probe.ProbeAsync(library, paths, TestContext.Current.CancellationToken),
                state => Assert.Equal(LibraryAssetAvailability.Unknown, state));
            Assert.Equal(0, enumerations);
        }
        finally
        {
            try { Directory.Delete(link); }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task CreateJunctionAsync(
        string link,
        string target,
        CancellationToken cancellationToken)
    {
        string command = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "cmd.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(link);
        startInfo.ArgumentList.Add(target);
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "The junction helper process could not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync(
            cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(
            cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        string standardOutput = await output;
        string standardError = await error;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The directory junction could not be created: "
                + $"{standardOutput} {standardError}".Trim());
        }
    }

    private static void DeleteOwnedTree(string ownedRoot, string target)
    {
        string root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(ownedRoot)) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(target);
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The test cleanup target is outside its owned root.");
        }

        Directory.Delete(candidate, recursive: true);
    }
}
