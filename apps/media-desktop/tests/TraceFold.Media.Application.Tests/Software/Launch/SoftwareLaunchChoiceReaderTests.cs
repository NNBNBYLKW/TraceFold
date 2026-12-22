using System.Text;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using Xunit;

namespace TraceFold.Media.Application.Tests.Software.Launch;

/// <summary>
/// Pure in-memory checks for the display-only launch-choice projection. These
/// choices carry no path, executable, process, root or filesystem capability.
/// </summary>
public sealed class SoftwareLaunchChoiceReaderTests
{
    private const string PublicationId =
        "0123456789ABCDEF0123456789ABCDEF";
    private const string PayloadPath =
        ".tracefold-software-publication-" + PublicationId + "/payload";
    private const string FileSha =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string IntentFingerprint =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    private static readonly Guid AssetId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherAssetId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ImportOperationId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid PublicationOperationId =
        Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

    [Fact]
    public async Task Constructor_is_inert_and_read_uses_one_exact_catalog_identity()
    {
        var catalog = new FakeCatalog
        {
            Snapshot = Snapshot(
                launches:
                [
                    new(0, "bin/first.exe", [], ""),
                    new(1, "bin/second.exe", ["--ignored"], "")
                ])
        };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        Assert.Equal(0, catalog.Calls);
        Assert.Throws<ArgumentNullException>(
            () => new SoftwareLaunchChoiceReader(null!));

        SoftwareLaunchChoices result = await reader.ReadAsync(
            AssetId,
            7,
            11,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, catalog.Calls);
        (Guid PackageId, Guid MediaAssetId) request =
            Assert.Single(catalog.Requests);
        Assert.Equal(AssetId, request.PackageId);
        Assert.Equal(AssetId, request.MediaAssetId);
        Assert.Equal(AssetId, result.AssetId);
        Assert.Equal(7, result.MetadataVersion);
        Assert.Equal(11, result.LifecycleVersion);
        Assert.Equal(
            new[] { 0, 1 },
            result.Entries.Select(choice => choice.Ordinal).ToArray());
        Assert.Equal(
            new[] { "first.exe", "second.exe" },
            result.Entries.Select(choice => choice.SafeLabel).ToArray());
    }

    [Theory]
    [InlineData("asset")]
    [InlineData("metadata")]
    [InlineData("lifecycle")]
    public async Task Invalid_request_is_rejected_before_catalog_read(
        string invalidField)
    {
        var catalog = new FakeCatalog
        {
            Snapshot = Snapshot()
        };
        var reader = new SoftwareLaunchChoiceReader(catalog);
        Guid assetId = invalidField == "asset" ? Guid.Empty : AssetId;
        long metadataVersion = invalidField == "metadata" ? -1 : 7;
        long lifecycleVersion = invalidField == "lifecycle" ? 0 : 11;

        SoftwareLaunchException error =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                () => reader.ReadAsync(
                    assetId,
                    metadataVersion,
                    lifecycleVersion,
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(SoftwareLaunchErrorCode.InvalidRequest, error.Code);
        Assert.Equal(0, catalog.Calls);
    }

    [Theory]
    [InlineData("not-found", SoftwareLaunchErrorCode.NotFound)]
    [InlineData("inactive", SoftwareLaunchErrorCode.Inactive)]
    [InlineData("package", SoftwareLaunchErrorCode.IdentityMismatch)]
    [InlineData("asset", SoftwareLaunchErrorCode.IdentityMismatch)]
    [InlineData("metadata", SoftwareLaunchErrorCode.StaleMetadata)]
    [InlineData("lifecycle", SoftwareLaunchErrorCode.StaleLifecycle)]
    public async Task Missing_inactive_identity_and_stale_catalog_are_typed(
        string scenario,
        SoftwareLaunchErrorCode expected)
    {
        SoftwareLaunchCatalogSnapshot? snapshot = scenario switch
        {
            "not-found" => null,
            "inactive" => Snapshot(isActive: false),
            "package" => Snapshot(packageId: OtherAssetId),
            "asset" => Snapshot(mediaAssetId: OtherAssetId),
            "metadata" => Snapshot(metadataVersion: 8),
            "lifecycle" => Snapshot(lifecycleVersion: 12),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var catalog = new FakeCatalog { Snapshot = snapshot };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareLaunchException error =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                () => reader.ReadAsync(
                    AssetId,
                    7,
                    11,
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(expected, error.Code);
        Assert.Equal(1, catalog.Calls);
    }

    [Fact]
    public async Task Empty_launch_catalog_returns_no_default_choice()
    {
        var catalog = new FakeCatalog
        {
            Snapshot = Snapshot(launches: [])
        };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareLaunchChoices result = await reader.ReadAsync(
            AssetId,
            7,
            11,
            TestContext.Current.CancellationToken);

        Assert.Empty(result.Entries);
        Assert.Equal(1, catalog.Calls);
    }

    [Theory]
    [InlineData("negative")]
    [InlineData("duplicate")]
    [InlineData("skipped")]
    [InlineData("reversed")]
    public async Task Invalid_launch_ordinal_sequences_are_invalid_manifest(
        string scenario)
    {
        SoftwareLaunchCatalogEntry[] launches = scenario switch
        {
            "negative" =>
            [
                new(-1, "bin/first.exe", [], ""),
                new(0, "bin/second.exe", [], "")
            ],
            "duplicate" =>
            [
                new(0, "bin/first.exe", [], ""),
                new(0, "bin/second.exe", [], "")
            ],
            "skipped" =>
            [
                new(0, "bin/first.exe", [], ""),
                new(2, "bin/second.exe", [], "")
            ],
            "reversed" =>
            [
                new(1, "bin/first.exe", [], ""),
                new(0, "bin/second.exe", [], "")
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var catalog = new FakeCatalog
        {
            Snapshot = Snapshot(launches: launches)
        };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareLaunchException error =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                () => reader.ReadAsync(
                    AssetId,
                    7,
                    11,
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(SoftwareLaunchErrorCode.InvalidManifest, error.Code);
        Assert.Equal(1, catalog.Calls);
    }

    [Fact]
    public void Choice_projection_has_no_raw_or_capability_fields()
    {
        Assert.Equal(
            new[] { "Ordinal", "SafeLabel" },
            PublicPropertyNames<SoftwareLaunchChoice>());
        Assert.Equal(
            new[]
            {
                "AssetId", "Entries", "LifecycleVersion", "MetadataVersion"
            },
            PublicPropertyNames<SoftwareLaunchChoices>());
    }

    [Fact]
    public async Task Nested_legal_path_uses_sanitized_basename()
    {
        var catalog = new FakeCatalog
        {
            Snapshot = Snapshot(
                launches:
                [
                    new(0, "bin/  \u200Bcaf\u00E9.exe", [], "")
                ])
        };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareLaunchChoices result = await reader.ReadAsync(
            AssetId,
            7,
            11,
            TestContext.Current.CancellationToken);

        SoftwareLaunchChoice choice = Assert.Single(result.Entries);
        Assert.Equal(0, choice.Ordinal);
        Assert.Equal("caf\u00E9.exe", choice.SafeLabel);
        Assert.DoesNotContain("\u200B", choice.SafeLabel,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Safe_label_is_bounded_to_160_runes()
    {
        string filename = string.Concat(
                Enumerable.Repeat("\U0001F600", 80))
            + new string('a', 81)
            + ".exe";
        var catalog = new FakeCatalog
        {
            Snapshot = Snapshot(
                launches: [new(0, "bin/" + filename, [], "")])
        };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareLaunchChoices result = await reader.ReadAsync(
            AssetId,
            7,
            11,
            TestContext.Current.CancellationToken);

        string label = Assert.Single(result.Entries).SafeLabel;
        Assert.Equal(160, label.EnumerateRunes().Count());
    }

    [Fact]
    public async Task Same_basename_keeps_distinct_actual_ordinals()
    {
        var catalog = new FakeCatalog
        {
            Snapshot = Snapshot(
                launches:
                [
                    new(0, "first/tool.exe", [], ""),
                    new(1, "second/tool.exe", [], "")
                ])
        };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareLaunchChoices result = await reader.ReadAsync(
            AssetId,
            7,
            11,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { 0, 1 },
            result.Entries.Select(choice => choice.Ordinal).ToArray());
        Assert.Equal(
            new[] { "tool.exe", "tool.exe" },
            result.Entries.Select(choice => choice.SafeLabel).ToArray());
        Assert.NotEqual(result.Entries[0], result.Entries[1]);
    }

    [Fact]
    public async Task Typed_catalog_failure_is_rethrown_as_the_same_instance()
    {
        var failure = new SoftwareLaunchException(
            SoftwareLaunchErrorCode.BudgetExceeded);
        var catalog = new FakeCatalog { Error = failure };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareLaunchException actual =
            await Assert.ThrowsAsync<SoftwareLaunchException>(
                () => reader.ReadAsync(
                    AssetId,
                    7,
                    11,
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Same(failure, actual);
        Assert.Equal(1, catalog.Calls);
    }

    [Fact]
    public async Task Retained_primary_failure_is_rethrown_with_original_owner()
    {
        var retained = new FakeAsyncDisposable();
        var primary = new InvalidOperationException("catalog primary");
        var failure = new SoftwareImportException(
            SoftwareImportCode.CleanupUnknown,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown,
            primary,
            retainedResource: retained);
        var catalog = new FakeCatalog { Error = failure };
        var reader = new SoftwareLaunchChoiceReader(catalog);

        SoftwareImportException actual =
            await Assert.ThrowsAsync<SoftwareImportException>(
                () => reader.ReadAsync(
                    AssetId,
                    7,
                    11,
                    TestContext.Current.CancellationToken).AsTask());

        Assert.Same(failure, actual);
        Assert.Same(primary, actual.InnerException);
        Assert.Same(retained, actual.RetainedResource);
        Assert.Equal(1, catalog.Calls);
    }

    [Fact]
    public async Task Pre_cancelled_read_does_not_call_catalog()
    {
        var catalog = new FakeCatalog { Snapshot = Snapshot() };
        var reader = new SoftwareLaunchChoiceReader(catalog);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync(
                AssetId,
                7,
                11,
                cancellation.Token).AsTask());

        Assert.Equal(0, catalog.Calls);
    }

    private static string[] PublicPropertyNames<T>() =>
        typeof(T).GetProperties()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static SoftwareLaunchCatalogSnapshot Snapshot(
        IEnumerable<SoftwareLaunchCatalogEntry>? launches = null,
        IEnumerable<SoftwareLaunchManifestEntry>? manifest = null,
        bool isActive = true,
        long metadataVersion = 7,
        long lifecycleVersion = 11,
        Guid? packageId = null,
        Guid? mediaAssetId = null)
    {
        SoftwareLaunchCatalogEntry[] launchCopy = (launches
            ?? [new(0, "bin/app.exe", [], "bin")]).ToArray();
        SoftwareLaunchManifestEntry[] manifestCopy = (manifest
            ?? ManifestFor(launchCopy)).ToArray();
        var provisional = new SoftwareLaunchCatalogSnapshot(
            packageId ?? AssetId,
            mediaAssetId ?? AssetId,
            isActive,
            metadataVersion,
            lifecycleVersion,
            ImportOperationId,
            PublicationOperationId,
            IntentFingerprint,
            PayloadPath,
            FileSha,
            3,
            manifestCopy,
            launchCopy);
        string payloadSha = SoftwareTargetPayloadPlanner.ComputePayloadSha256(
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

    private static SoftwareLaunchManifestEntry[] ManifestFor(
        IEnumerable<SoftwareLaunchCatalogEntry> launches)
    {
        SortedDictionary<string, SoftwareEntryKind> entries =
            new(StringComparer.Ordinal);
        foreach (SoftwareLaunchCatalogEntry launch in launches)
        {
            AddPath(entries, launch.RelativeFile, SoftwareEntryKind.File);
            if (launch.RelativeWorkingDirectory.Length != 0)
            {
                AddPath(entries, launch.RelativeWorkingDirectory,
                    SoftwareEntryKind.Directory);
            }
        }

        return entries
            .Select((entry, ordinal) => new SoftwareLaunchManifestEntry(
                ordinal,
                entry.Key,
                entry.Value,
                entry.Value == SoftwareEntryKind.File ? 1 : 0,
                entry.Value == SoftwareEntryKind.File ? FileSha : null))
            .ToArray();
    }

    private static void AddPath(
        IDictionary<string, SoftwareEntryKind> entries,
        string path,
        SoftwareEntryKind kind)
    {
        string[] parts = path.Split('/');
        int directoryCount = kind == SoftwareEntryKind.Directory
            ? parts.Length
            : parts.Length - 1;
        for (int length = 1; length <= directoryCount; length++)
        {
            entries[string.Join('/', parts.Take(length))] =
                SoftwareEntryKind.Directory;
        }
        if (kind == SoftwareEntryKind.File)
            entries[path] = SoftwareEntryKind.File;
    }

    private sealed class FakeCatalog : ISoftwareLaunchCatalogReader
    {
        public SoftwareLaunchCatalogSnapshot? Snapshot { get; init; }
        public Exception? Error { get; init; }
        public int Calls { get; private set; }
        public List<(Guid PackageId, Guid MediaAssetId)> Requests { get; } =
            [];

        public ValueTask<SoftwareLaunchCatalogSnapshot?> ReadAsync(
            Guid packageId,
            Guid mediaAssetId,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            Calls++;
            Requests.Add((packageId, mediaAssetId));
            return Error is null
                ? ValueTask.FromResult(Snapshot)
                : ValueTask.FromException<SoftwareLaunchCatalogSnapshot?>(
                    Error);
        }
    }

    private sealed class FakeAsyncDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
