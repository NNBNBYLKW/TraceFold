using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Import;

/// <summary>Pure values/hashes only. These path/identity observations are not OS authority.</summary>
public sealed class SoftwareImportIntentTests
{
    [Fact]
    public void Package_candidate_is_not_business_fingerprint_and_default_launch_is_empty()
    {
        SoftwarePackageImportRequest request = Request();
        SoftwareImportIntent first = SoftwareImportIntent.Create(request, Guid.Parse("11111111-1111-1111-1111-111111111111"));
        SoftwareImportIntent second = SoftwareImportIntent.Create(request, Guid.Parse("22222222-2222-2222-2222-222222222222"));
        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.NotEqual(first.ProposedPackageId, second.ProposedPackageId);
        Assert.Empty(first.LaunchEntries);
        Assert.Equal(new[] { "bin", "bin/app.exe", "empty" }, first.Entries.Select(entry => entry.RelativePath));
        Assert.Equal(new[] { 0, 1, 2 }, first.Entries.Select(entry => entry.RawOrdinal));
    }

    [Fact]
    public void Explicit_launch_order_arguments_and_working_directory_are_snapshotted_and_fingerprinted()
    {
        string[] args = ["--name", "two words"];
        var launches = new List<SoftwareLaunchEntry> { new("bin/app.exe", args, "bin"), new("bin/app.exe", [], "") };
        SoftwarePackageImportRequest request = Request() with { LaunchEntries = launches };
        SoftwareImportIntent intent = SoftwareImportIntent.Create(request, Guid.Parse("11111111-1111-1111-1111-111111111111"));
        args[0] = "changed";
        launches.Clear();
        Assert.Equal("--name", intent.LaunchEntries[0].Arguments[0]);
        Assert.Equal(2, intent.LaunchEntries.Count);
        SoftwareImportIntent reversed = SoftwareImportIntent.Create(Request() with
        { LaunchEntries = intent.LaunchEntries.Reverse().ToArray() }, intent.ProposedPackageId);
        Assert.NotEqual(intent.Fingerprint, reversed.Fingerprint);
        Assert.NotEqual(intent.Fingerprint, SoftwareImportIntent.Create(Request(), intent.ProposedPackageId).Fingerprint);
    }

    [Theory]
    [InlineData("../app.exe", "")]
    [InlineData("bin/app.exe", "../outside")]
    [InlineData("empty", "")]
    [InlineData("bin/APP.exe", "bin")]
    public void Launcher_must_explicitly_reference_exact_manifest_file_and_directory(string file, string directory)
    {
        SoftwareImportException error = Assert.Throws<SoftwareImportException>(() => SoftwareImportIntent.Create(
            Request() with { LaunchEntries = [new(file, [], directory)] }, Guid.Parse("11111111-1111-1111-1111-111111111111")));
        Assert.Equal(SoftwareImportCode.InvalidRequest, error.Code);
    }

    [Fact]
    public void Launch_count_is_rejected_before_untrusted_list_enumeration_or_indexing()
    {
        SoftwareImportException error = Assert.Throws<SoftwareImportException>(() => SoftwareImportIntent.Create(
            Request() with { LaunchEntries = new OversizedLaunches() }, Guid.Parse("11111111-1111-1111-1111-111111111111")));
        Assert.Equal(SoftwareImportCode.InvalidRequest, error.Code);
    }

    internal static SoftwarePackageImportRequest Request() => new(
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
        new(SoftwarePackageSourceKind.Directory,
            "T:/Windows/Documents/GitHub/TraceFold/.cache/tmp/software-pure-source-never-created", null, null,
            [new("bin", SoftwareEntryKind.Directory, 0), new("bin/app.exe", SoftwareEntryKind.File, 3, new string('A', 64)),
             new("empty", SoftwareEntryKind.Directory, 0)], 3, 0, new string('B', 64)), "Package", []);

    private sealed class OversizedLaunches : IReadOnlyList<SoftwareLaunchEntry>
    {
        public int Count => 33;
        public SoftwareLaunchEntry this[int index] => throw new InvalidOperationException("must not index");
        public IEnumerator<SoftwareLaunchEntry> GetEnumerator() => throw new InvalidOperationException("must not enumerate");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
