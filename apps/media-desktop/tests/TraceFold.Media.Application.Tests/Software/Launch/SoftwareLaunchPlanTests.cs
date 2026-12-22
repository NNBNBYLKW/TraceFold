using System.Text;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Launch;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Launch;

/// <summary>
/// Pure launch-plan values only. A plan is Software-root-relative historical
/// data; it is not a live root grant or evidence that a process can start.
/// </summary>
public sealed class SoftwareLaunchPlanTests
{
    private const string PublicationId = "0123456789ABCDEF0123456789ABCDEF";
    private const string PayloadPath =
        ".tracefold-software-publication-" + PublicationId + "/payload";
    private const string FileSha =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string IntentFingerprint =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    private static readonly Guid PackageId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid MediaAssetId =
        PackageId;
    private static readonly Guid ImportOperationId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid PublicationOperationId =
        Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

    [Fact]
    public void Explicit_ordinal_selects_requested_entry_not_default_first()
    {
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot(
            launches:
            [
                new(0, "bin/app.exe", ["--first"], "bin"),
                new(1, "bin/other.exe", ["--second"], "")
            ]);

        SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(
            snapshot,
            Request(launchOrdinal: 1));

        Assert.Equal(1, plan.LaunchOrdinal);
        Assert.Equal(PayloadPath + "/bin/other.exe", plan.RelativeExecutablePath);
        Assert.Equal(["--second"], plan.Arguments);
        Assert.Equal(PayloadPath, plan.RelativeWorkingDirectoryPath);
    }

    [Fact]
    public void Plan_preserves_identity_versions_and_committed_import_provenance()
    {
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot();
        SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(snapshot, Request());

        Assert.Equal(PackageId, plan.PackageId);
        Assert.Equal(MediaAssetId, plan.MediaAssetId);
        Assert.Equal(7, plan.MetadataVersion);
        Assert.Equal(11, plan.LifecycleVersion);
        Assert.Equal(ImportOperationId, plan.ImportOperationId);
        Assert.Equal(PublicationOperationId, plan.PublicationId);
        Assert.Equal(IntentFingerprint, plan.IntentFingerprint);
        Assert.Equal(PayloadPath, plan.RelativePayloadPath);
        Assert.Equal(snapshot.PayloadSha256, plan.PayloadSha256);
        Assert.Equal(3, plan.PayloadVersion);
    }

    [Fact]
    public void Plan_carries_selected_executable_length_and_sha_directly()
    {
        string executableSha = new('C', 64);
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot(
            manifest:
            [
                new(0, "bin", SoftwareEntryKind.Directory, 0, null),
                new(1, "bin/app.exe", SoftwareEntryKind.File, 42, executableSha)
            ],
            launches: [new(0, "bin/app.exe", [], "bin")]);

        SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(snapshot, Request());

        Assert.Equal(42, plan.ExecutableLength);
        Assert.Equal(executableSha, plan.ExecutableSha256);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Request_identity_mismatch_is_typed(bool packageMismatch)
    {
        Guid requestPackageId = packageMismatch
            ? Guid.Parse("99999999-9999-9999-9999-999999999999")
            : PackageId;
        Guid requestAssetId = packageMismatch
            ? MediaAssetId
            : Guid.Parse("88888888-8888-8888-8888-888888888888");

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(),
                Request(packageId: requestPackageId, mediaAssetId: requestAssetId)));

        Assert.Equal(SoftwareLaunchErrorCode.IdentityMismatch, error.Code);
    }

    [Fact]
    public void Package_and_media_asset_ids_must_be_the_same_stable_asset_id()
    {
        Guid packageId = Guid.Parse("55555555-5555-5555-5555-555555555555");
        Guid mediaAssetId = Guid.Parse("66666666-6666-6666-6666-666666666666");

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(packageId: packageId, mediaAssetId: mediaAssetId),
                Request(packageId: packageId, mediaAssetId: mediaAssetId)));

        Assert.Equal(SoftwareLaunchErrorCode.IdentityMismatch, error.Code);
    }

    [Fact]
    public void Payload_publication_must_match_snapshot_publication()
    {
        Guid differentPublicationId =
            Guid.Parse("77777777-7777-7777-7777-777777777777");

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(publicationId: differentPublicationId),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    [Fact]
    public void Payload_sha_must_match_the_complete_manifest()
    {
        SoftwareLaunchCatalogSnapshot valid = Snapshot();
        string wrongPayloadSha = (valid.PayloadSha256[0] == '0' ? "1" : "0")
            + valid.PayloadSha256[1..];

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(payloadShaOverride: wrongPayloadSha),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("metadata")]
    [InlineData("lifecycle")]
    public void Inactive_and_stale_snapshots_are_typed(string caseName)
    {
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot(
            isActive: caseName != "inactive",
            metadataVersion: caseName == "metadata" ? 8 : 7,
            lifecycleVersion: caseName == "lifecycle" ? 12 : 11);

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(snapshot, Request()));

        SoftwareLaunchErrorCode expected = caseName switch
        {
            "inactive" => SoftwareLaunchErrorCode.Inactive,
            "metadata" => SoftwareLaunchErrorCode.StaleMetadata,
            _ => SoftwareLaunchErrorCode.StaleLifecycle
        };
        Assert.Equal(expected, error.Code);
    }

    [Fact]
    public void Missing_snapshot_is_not_found()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(null, Request()));

        Assert.Equal(SoftwareLaunchErrorCode.NotFound, error.Code);
    }

    [Fact]
    public void Empty_launch_catalog_is_no_launch_config()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(launches: []),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.NoLaunchConfig, error.Code);
    }

    [Fact]
    public void Absent_explicit_ordinal_is_out_of_range()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(),
                Request(launchOrdinal: 1)));

        Assert.Equal(SoftwareLaunchErrorCode.LaunchOrdinalOutOfRange, error.Code);
    }

    [Fact]
    public void Launch_entry_must_reference_an_exact_manifest_file()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(launches: [new(0, "missing.exe", [], "")]),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.EntryNotFound, error.Code);
    }

    [Theory]
    [InlineData("fake.exe", SoftwareEntryKind.Directory,
        SoftwareLaunchErrorCode.EntryNotExecutable)]
    [InlineData("tool.dll", SoftwareEntryKind.File,
        SoftwareLaunchErrorCode.Unsupported)]
    public void Launch_target_must_be_a_regular_exe_file(
        string relativePath,
        SoftwareEntryKind kind,
        SoftwareLaunchErrorCode expected)
    {
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot(
            manifest: Manifest((relativePath, kind)),
            launches: [new(0, relativePath, [], "")]);

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(snapshot, Request()));

        Assert.Equal(expected, error.Code);
    }

    [Fact]
    public void Empty_workdir_maps_payload_root_and_explicit_directory_is_required()
    {
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot(
            launches:
            [
                new(0, "bin/app.exe", [], ""),
                new(1, "bin/other.exe", [], "bin"),
                new(2, "bin/other.exe", [], "empty")
            ]);

        SoftwareLaunchPlan root = SoftwareLaunchPlanner.Create(
            snapshot,
            Request(launchOrdinal: 0));
        SoftwareLaunchPlan bin = SoftwareLaunchPlanner.Create(
            snapshot,
            Request(launchOrdinal: 1));
        SoftwareLaunchPlan empty = SoftwareLaunchPlanner.Create(
            snapshot,
            Request(launchOrdinal: 2));

        Assert.Equal(PayloadPath, root.RelativeWorkingDirectoryPath);
        Assert.Equal(PayloadPath + "/bin", bin.RelativeWorkingDirectoryPath);
        Assert.Equal(PayloadPath + "/empty", empty.RelativeWorkingDirectoryPath);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("bin/app.exe")]
    public void Working_directory_must_be_an_existing_manifest_directory(
        string relativeWorkingDirectory)
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(
                    launches:
                    [
                        new(0, "bin/app.exe", [], relativeWorkingDirectory)
                    ]),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidWorkingDirectory, error.Code);
    }

    [Theory]
    [InlineData("../app.exe")]
    [InlineData("bin\\app.exe")]
    public void Malformed_manifest_path_is_rejected(string relativePath)
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(
                    manifest: Manifest((relativePath, SoftwareEntryKind.File)),
                    computePayloadSha: false),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    [Fact]
    public void Missing_implicit_parent_directory_is_rejected()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(
                    manifest:
                    [
                        new(0, "bin/app.exe", SoftwareEntryKind.File, 1, FileSha)
                    ],
                    computePayloadSha: false),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    [Fact]
    public void File_cannot_be_a_case_insensitive_implicit_parent_directory()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(
                    manifest: Manifest(
                        ("A", SoftwareEntryKind.File),
                        ("a/b", SoftwareEntryKind.File)),
                    computePayloadSha: false),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    [Theory]
    [InlineData("App.exe", "app.exe")]
    [InlineData("cafe\u0301.exe", "caf\u00e9.exe")]
    public void Case_and_nfc_collisions_are_rejected(string first, string second)
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(
                    manifest: Manifest(
                        (first, SoftwareEntryKind.File),
                        (second, SoftwareEntryKind.File)),
                    computePayloadSha: false),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    [Fact]
    public void Arguments_are_deep_copied_and_read_only()
    {
        var mutableArguments = new List<string> { "--name", "two words" };
        var catalogEntry = new SoftwareLaunchCatalogEntry(
            0,
            "bin/app.exe",
            mutableArguments,
            "bin");
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot(launches: [catalogEntry]);

        mutableArguments[0] = "changed";
        mutableArguments.Clear();
        SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(snapshot, Request());

        Assert.Equal(["--name", "two words"], plan.Arguments);
        Assert.NotSame(catalogEntry.Arguments, plan.Arguments);
        IList<string> arguments = Assert.IsAssignableFrom<IList<string>>(plan.Arguments);
        Assert.Throws<NotSupportedException>(() => arguments[0] = "changed");
    }

    [Fact]
    public void Argument_count_budget_is_enforced()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(launches: [new(0, "bin/app.exe", ["one", "two"], "bin")]),
                Request(),
                new SoftwareLaunchLimits { MaximumArgumentsPerEntry = 1 }));

        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, error.Code);
    }

    [Fact]
    public void Launch_entry_limit_is_still_enforced_after_bounded_snapshot_copy()
    {
        SoftwareLaunchCatalogSnapshot snapshot = Snapshot(
            launches:
            [
                new(0, "bin/app.exe", [], "bin"),
                new(1, "bin/other.exe", [], "bin")
            ]);

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                snapshot,
                Request(),
                new SoftwareLaunchLimits { MaximumLaunchEntries = 1 }));

        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, error.Code);
    }

    [Fact]
    public void Total_argument_character_budget_is_enforced()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(launches: [new(0, "bin/app.exe", ["ab", "cd"], "bin")]),
                Request(),
                new SoftwareLaunchLimits
                {
                    MaximumArgumentCharacters = 2,
                    MaximumTotalArgumentCharacters = 2
                }));

        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, error.Code);
    }

    [Fact]
    public void Manifest_entry_and_directory_budgets_are_enforced()
    {
        SoftwareLaunchException entryError = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(),
                Request(),
                new SoftwareLaunchLimits { MaximumManifestEntries = 1 }));
        SoftwareLaunchException directoryError = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(),
                Request(),
                new SoftwareLaunchLimits { MaximumDirectories = 0 }));

        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, entryError.Code);
        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, directoryError.Code);
    }

    [Fact]
    public void Snapshot_manifest_materialization_stops_at_hard_constructor_limit()
    {
        SoftwareLaunchManifestEntry repeated = StandardManifest()[0];
        var manifest = new CountingEnumerable<SoftwareLaunchManifestEntry>(
            65_536,
            _ => repeated);

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            Snapshot(
                manifest: manifest,
                launches: [new(0, "bin/app.exe", [], "bin")]));

        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, error.Code);
        Assert.Equal(65_535, manifest.EnumeratedCount);
    }

    [Fact]
    public void Snapshot_launch_materialization_stops_at_hard_constructor_limit()
    {
        var repeated = new SoftwareLaunchCatalogEntry(
            0,
            "bin/app.exe",
            [],
            "bin");
        var launches = new CountingEnumerable<SoftwareLaunchCatalogEntry>(
            130,
            _ => repeated);

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            Snapshot(
                launches: launches));

        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, error.Code);
        Assert.Equal(129, launches.EnumeratedCount);
    }

    [Fact]
    public void Catalog_argument_materialization_stops_at_hard_constructor_limit()
    {
        var arguments = new CountingEnumerable<string>(
            130,
            index => index.ToString());

        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            new SoftwareLaunchCatalogEntry(
                0,
                "bin/app.exe",
                arguments,
                "bin"));

        Assert.Equal(SoftwareLaunchErrorCode.BudgetExceeded, error.Code);
        Assert.Equal(129, arguments.EnumeratedCount);
    }

    [Fact]
    public void Manifest_member_name_budget_is_enforced()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(
                    manifest: Manifest(("long.exe", SoftwareEntryKind.File)),
                    launches: [new(0, "long.exe", [], "")]),
                Request(),
                new SoftwareLaunchLimits { MaximumMemberNameBytes = 4 }));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    [Fact]
    public void Raw_nfd_path_is_preserved_in_plan()
    {
        const string nfdPath = "cafe\u0301.exe";
        string nfcPath = nfdPath.Normalize(NormalizationForm.FormC);
        Assert.NotEqual(nfdPath, nfcPath, StringComparer.Ordinal);

        SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(
            Snapshot(
                manifest: Manifest((nfdPath, SoftwareEntryKind.File)),
                launches: [new(0, nfdPath, [], "")]),
            Request());

        Assert.Equal(PayloadPath + "/" + nfdPath, plan.RelativeExecutablePath);
        Assert.Contains(
            "\u0301",
            plan.RelativeExecutablePath,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            nfcPath,
            plan.RelativeExecutablePath,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_paths_are_software_relative_and_never_live_root_paths()
    {
        SoftwareLaunchPlan plan = SoftwareLaunchPlanner.Create(Snapshot(), Request());

        Assert.All(
            new[]
            {
                plan.RelativePayloadPath,
                plan.RelativeExecutablePath,
                plan.RelativeWorkingDirectoryPath
            },
            path =>
            {
                Assert.False(Path.IsPathRooted(path));
                Assert.DoesNotContain('\\', path);
            });
        Assert.StartsWith(PayloadPath + "/", plan.RelativeExecutablePath);
        Assert.StartsWith(PayloadPath + "/", plan.RelativeWorkingDirectoryPath);
        Assert.DoesNotContain(
            typeof(SoftwareLaunchPlan).GetProperties(),
            property => property.Name.Contains("Root", StringComparison.Ordinal));
    }

    [Fact]
    public void Invalid_request_identity_and_versions_are_rejected()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(),
                Request(
                    packageId: Guid.Empty,
                    expectedLifecycleVersion: 0)));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidRequest, error.Code);
    }

    [Fact]
    public void Null_manifest_element_is_invalid_manifest_before_directory_count()
    {
        SoftwareLaunchException error = Assert.Throws<SoftwareLaunchException>(() =>
            SoftwareLaunchPlanner.Create(
                Snapshot(
                    manifest: [null!],
                    launches: [new(0, "bin/app.exe", [], "bin")],
                    computePayloadSha: false),
                Request()));

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
    }

    private static SoftwareLaunchCatalogSnapshot Snapshot(
        IEnumerable<SoftwareLaunchManifestEntry>? manifest = null,
        IEnumerable<SoftwareLaunchCatalogEntry>? launches = null,
        bool isActive = true,
        long metadataVersion = 7,
        long lifecycleVersion = 11,
        Guid? packageId = null,
        Guid? mediaAssetId = null,
        Guid? publicationId = null,
        bool computePayloadSha = true,
        string? payloadShaOverride = null)
    {
        var provisional = new SoftwareLaunchCatalogSnapshot(
            packageId ?? PackageId,
            mediaAssetId ?? MediaAssetId,
            isActive,
            metadataVersion,
            lifecycleVersion,
            ImportOperationId,
            publicationId ?? PublicationOperationId,
            IntentFingerprint,
            PayloadPath,
            FileSha,
            3,
            manifest ?? StandardManifest(),
            launches ?? [new(0, "bin/app.exe", [], "bin")]);
        if (!computePayloadSha)
            return provisional;
        string payloadSha = payloadShaOverride
            ?? SoftwareTargetPayloadPlanner.ComputePayloadSha256(
                provisional.Manifest
                    .Select(entry => new SoftwareTargetPayloadEntry(
                        entry.RelativePath,
                        entry.Kind,
                        entry.Length,
                        entry.Sha256?.ToUpperInvariant()))
                    .ToArray());
        return new SoftwareLaunchCatalogSnapshot(
            provisional.PackageId,
            provisional.MediaAssetId,
            provisional.IsActive,
            provisional.MetadataVersion,
            provisional.LifecycleVersion,
            provisional.ImportOperationId,
            provisional.PublicationId,
            provisional.IntentFingerprint,
            provisional.RelativePayloadPath,
            payloadSha,
            provisional.PayloadVersion,
            provisional.Manifest,
            provisional.LaunchEntries);
    }

    private static SoftwareLaunchPlanRequest Request(
        int launchOrdinal = 0,
        Guid? packageId = null,
        Guid? mediaAssetId = null,
        long expectedMetadataVersion = 7,
        long expectedLifecycleVersion = 11)
    {
        return new SoftwareLaunchPlanRequest(
            packageId ?? PackageId,
            mediaAssetId ?? MediaAssetId,
            expectedMetadataVersion,
            expectedLifecycleVersion,
            launchOrdinal);
    }

    private static SoftwareLaunchManifestEntry[] StandardManifest() =>
        Manifest(
            ("bin", SoftwareEntryKind.Directory),
            ("bin/app.exe", SoftwareEntryKind.File),
            ("bin/other.exe", SoftwareEntryKind.File),
            ("empty", SoftwareEntryKind.Directory));

    private static SoftwareLaunchManifestEntry[] Manifest(
        params (string RelativePath, SoftwareEntryKind Kind)[] entries)
    {
        return entries
            .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal)
            .Select((entry, ordinal) => new SoftwareLaunchManifestEntry(
                ordinal,
                entry.RelativePath,
                entry.Kind,
                entry.Kind == SoftwareEntryKind.File ? 1 : 0,
                entry.Kind == SoftwareEntryKind.File ? FileSha : null))
            .ToArray();
    }

    private sealed class CountingEnumerable<T> : IEnumerable<T>
    {
        private readonly int available;
        private readonly Func<int, T> factory;

        public CountingEnumerable(int available, Func<int, T> factory)
        {
            this.available = available;
            this.factory = factory;
        }

        public int EnumeratedCount { get; private set; }

        public IEnumerator<T> GetEnumerator()
        {
            for (int index = 0; index < available; index++)
            {
                EnumeratedCount++;
                yield return factory(index);
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }
}
