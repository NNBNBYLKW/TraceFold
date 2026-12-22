using System.Security.Cryptography;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Software;

public sealed class SoftwarePackageInspectorDirectoryTests
{
    [Fact]
    public void Construction_does_not_invoke_the_file_opener()
    {
        int calls = 0;

        _ = new SoftwarePackageInspector(_ =>
        {
            calls++;
            throw new InvalidOperationException("fixture.opener_not_expected");
        });

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Mixed_folder_inventory_includes_files_and_empty_directories()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                fixture.Root,
                SoftwarePackageSourceKind.Directory),
            TestContext.Current.CancellationToken);

        Assert.Equal(SoftwarePackageSourceKind.Directory, preview.SourceKind);
        Assert.Equal(Path.GetFullPath(fixture.Root), preview.SourceFullPath);
        Assert.Null(preview.SourceLength);
        Assert.Null(preview.SourceSha256);
        Assert.Equal(4, preview.FileCount);
        Assert.Equal(4, preview.DirectoryCount);
        Assert.Equal(
            [
                "assets",
                "assets/sample.png",
                "empty",
                "library.dll",
                "nested",
                "nested/deeper",
                "nested/deeper/values.dat",
                "tool.exe"
            ],
            preview.Entries.Select(item => item.RelativePath));

        AssertInventoryEntry(
            preview,
            "tool.exe",
            SoftwarePreviewFixtures.ExecutableBytes);
        AssertInventoryEntry(
            preview,
            "library.dll",
            SoftwarePreviewFixtures.LibraryBytes);
        AssertInventoryEntry(
            preview,
            "assets/sample.png",
            SoftwarePreviewFixtures.PngBytes);
        AssertInventoryEntry(
            preview,
            "nested/deeper/values.dat",
            SoftwarePreviewFixtures.DataBytes);
        Assert.Contains(
            preview.Entries,
            item => item.Kind == SoftwareEntryKind.Directory
                && item.RelativePath == "empty");
        Assert.Equal(
            SoftwarePreviewFixtures.ExecutableBytes.LongLength
                + SoftwarePreviewFixtures.LibraryBytes.LongLength
                + SoftwarePreviewFixtures.PngBytes.LongLength
                + SoftwarePreviewFixtures.DataBytes.LongLength,
            preview.TotalFileBytes);
        Assert.Equal(0, preview.TotalCompressedBytes);
        Assert.Matches("^[0-9A-F]{64}$", preview.InventorySha256);
    }

    [Fact]
    public async Task Empty_folder_is_a_complete_zero_entry_observation()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateEmptyDirectoryPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                fixture.Root,
                SoftwarePackageSourceKind.Directory),
            TestContext.Current.CancellationToken);

        Assert.Empty(preview.Entries);
        Assert.Equal(0, preview.FileCount);
        Assert.Equal(0, preview.DirectoryCount);
        Assert.Equal(0, preview.TotalFileBytes);
        Assert.Equal(0, preview.TotalCompressedBytes);
        Assert.Matches("^[0-9A-F]{64}$", preview.InventorySha256);
    }

    [Fact]
    public async Task Zero_and_one_byte_files_are_valid_under_matching_budgets()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateSmallFileDirectoryPackage(testRoot);
        var inspector = new SoftwarePackageInspector();
        var request = new SoftwarePreviewRequest(
            fixture.Root,
            SoftwarePackageSourceKind.Directory)
        {
            Limits = new SoftwarePreviewLimits
            {
                MaximumEntries = 2,
                MaximumDirectories = 0,
                MaximumSingleFileBytes = 1,
                MaximumTotalFileBytes = 1
            }
        };

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, preview.FileCount);
        Assert.Equal(1, preview.TotalFileBytes);
        Assert.Equal(
            SoftwarePreviewFixtures.Sha256Hex(Array.Empty<byte>()),
            Assert.Single(
                preview.Entries,
                item => item.RelativePath == "empty.bin").Sha256);
        Assert.Equal(
            SoftwarePreviewFixtures.Sha256Hex(new byte[] { 1 }),
            Assert.Single(
                preview.Entries,
                item => item.RelativePath == "tiny.bin").Sha256);
    }

    [Fact]
    public async Task Folder_entry_total_depth_and_name_limits_fail_closed()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        var inspector = new SoftwarePackageInspector();

        foreach (SoftwarePreviewLimits limits in new[]
                 {
                     new SoftwarePreviewLimits { MaximumEntries = 1 },
                     new SoftwarePreviewLimits { MaximumDirectories = 1 },
                     new SoftwarePreviewLimits { MaximumDepth = 1 },
                     new SoftwarePreviewLimits { MaximumMemberNameBytes = 4 },
                     new SoftwarePreviewLimits { MaximumRelativePathBytes = 4 },
                     new SoftwarePreviewLimits
                     {
                         MaximumSingleFileBytes = 4,
                         MaximumTotalFileBytes = 4
                     }
                 })
        {
            SoftwarePreviewException error =
                await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                    inspector.InspectAsync(
                        new SoftwarePreviewRequest(
                            fixture.Root,
                            SoftwarePackageSourceKind.Directory)
                        {
                            Limits = limits
                        },
                        TestContext.Current.CancellationToken));
            Assert.Equal(SoftwarePreviewErrorCode.PackageLimit, error.Code);
        }
    }

    [Fact]
    public async Task Folder_inspection_is_read_only_and_does_not_create_or_extract_files()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        string[] before = SoftwarePreviewFixtures.SnapshotTree(testRoot);
        var inspector = new SoftwarePackageInspector();

        await inspector.InspectAsync(
            new SoftwarePreviewRequest(
                fixture.Root,
                SoftwarePackageSourceKind.Directory),
            TestContext.Current.CancellationToken);

        Assert.Equal(before, SoftwarePreviewFixtures.SnapshotTree(testRoot));
    }

    [Fact]
    public async Task Folder_inspection_is_deterministic_across_enumeration_runs()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        var inspector = new SoftwarePackageInspector();
        var request = new SoftwarePreviewRequest(
            fixture.Root,
            SoftwarePackageSourceKind.Directory);

        SoftwarePackagePreview first = await inspector.InspectAsync(
            request,
            TestContext.Current.CancellationToken);
        SoftwarePackagePreview second = await inspector.InspectAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(first.InventorySha256, second.InventorySha256);
        Assert.Equal(
            first.Entries.Select(item => item.RelativePath),
            second.Entries.Select(item => item.RelativePath));
        Assert.Equal(
            first.Entries.Select(item => item.Sha256),
            second.Entries.Select(item => item.Sha256));
    }

    [Fact]
    public async Task File_hash_mismatch_caused_by_observation_is_not_partial_success()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        string target = Path.Combine(fixture.Root, "tool.exe");
        bool mutated = false;
        var inspector = new SoftwarePackageInspector(path =>
        {
            if (!mutated && StringComparer.OrdinalIgnoreCase.Equals(
                    path,
                    target))
            {
                File.AppendAllText(path, "changed");
                mutated = true;
            }
            return OpenRead(path);
        });

        SoftwarePreviewException error = await Assert.ThrowsAsync<SoftwarePreviewException>(
            () => inspector.InspectAsync(
                new SoftwarePreviewRequest(
                    fixture.Root,
                    SoftwarePackageSourceKind.Directory),
                TestContext.Current.CancellationToken));

        Assert.Equal(SoftwarePreviewErrorCode.SourceChanged, error.Code);
        Assert.True(mutated);
    }

    [Fact]
    public async Task Post_await_read_failure_is_mapped_and_returns_no_partial_inventory()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        int calls = 0;
        var inspector = new SoftwarePackageInspector(path =>
        {
            calls++;
            return calls == 2
                ? new ThrowingReadStream(1)
                : OpenRead(path);
        });

        SoftwarePreviewException error =
            await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                inspector.InspectAsync(
                    new SoftwarePreviewRequest(
                        fixture.Root,
                        SoftwarePackageSourceKind.Directory),
                    TestContext.Current.CancellationToken));

        Assert.Equal(SoftwarePreviewErrorCode.SourceUnavailable, error.Code);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Post_await_cancellation_preserves_the_same_canceled_token()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        using var source = new CancellationTokenSource();
        var inspector = new SoftwarePackageInspector(
            _ => new CancelingReadStream(source));

        OperationCanceledException error =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                inspector.InspectAsync(
                    new SoftwarePreviewRequest(
                        fixture.Root,
                        SoftwarePackageSourceKind.Directory),
                    source.Token));

        Assert.Equal(source.Token, error.CancellationToken);
        Assert.True(source.IsCancellationRequested);
    }

    [Fact]
    public async Task File_growth_after_metadata_scan_obeys_the_actual_read_budget()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        using var source = new CancellationTokenSource();
        string root = Directory.CreateDirectory(
            Path.Combine(testRoot.Path, "growing-folder")).FullName;
        string file = Path.Combine(root, "data.dat");
        File.WriteAllBytes(file, [1, 2, 3, 4]);
        var growingStream = new GrowingFileReadStream(
            file,
            initialLength: 4,
            appendedBytes: [5, 6, 7, 8]);
        var inspector = new SoftwarePackageInspector(_ => growingStream);

        SoftwarePreviewException error =
            await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                inspector.InspectAsync(
                    new SoftwarePreviewRequest(
                        root,
                        SoftwarePackageSourceKind.Directory)
                    {
                        Limits = new SoftwarePreviewLimits
                        {
                            MaximumSingleFileBytes = 4,
                            MaximumTotalFileBytes = 4
                        }
                    },
                    source.Token));

        Assert.Equal(SoftwarePreviewErrorCode.PackageLimit, error.Code);
        Assert.True(growingStream.Grew);
        Assert.Equal([5], growingStream.ReadRequests);
        Assert.Equal(5L, growingStream.BytesReturned);
        Assert.Equal(source.Token, growingStream.LastReadToken);
    }

    [Fact]
    public async Task Read_budget_uses_per_file_limit_and_decreasing_total_remaining()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        using var source = new CancellationTokenSource();
        string root = Directory.CreateDirectory(
            Path.Combine(testRoot.Path, "budget-folder")).FullName;
        string firstPath = Path.Combine(root, "a.dat");
        string secondPath = Path.Combine(root, "b.dat");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(secondPath, [4, 5]);
        Dictionary<string, RecordingReadStream> streams =
            new(StringComparer.OrdinalIgnoreCase);
        var inspector = new SoftwarePackageInspector(path =>
        {
            var stream = new RecordingReadStream(OpenRead(path));
            streams.Add(path, stream);
            return stream;
        });
        var request = new SoftwarePreviewRequest(
            root,
            SoftwarePackageSourceKind.Directory)
        {
            Limits = new SoftwarePreviewLimits
            {
                MaximumSingleFileBytes = 3,
                MaximumTotalFileBytes = 5
            }
        };

        SoftwarePackagePreview preview = await inspector.InspectAsync(
            request,
            source.Token);

        Assert.Equal(5, preview.TotalFileBytes);
        Assert.Equal([4, 1], streams[firstPath].ReadRequests);
        Assert.Equal([3, 1], streams[secondPath].ReadRequests);
        Assert.Equal(source.Token, streams[firstPath].LastReadToken);
        Assert.Equal(source.Token, streams[secondPath].LastReadToken);
    }

    [Fact]
    public async Task Cancellation_is_observed_before_fixture_reads()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        int calls = 0;
        var inspector = new SoftwarePackageInspector(path =>
        {
            calls++;
            return OpenRead(path);
        });
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            inspector.InspectAsync(
                new SoftwarePreviewRequest(
                    fixture.Root,
                    SoftwarePackageSourceKind.Directory),
                source.Token));

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Missing_source_and_wrong_source_kind_have_stable_codes()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        string missing = Path.Combine(testRoot.Path, "missing");
        var inspector = new SoftwarePackageInspector();

        SoftwarePreviewException absent = await Assert.ThrowsAsync<SoftwarePreviewException>(
            () => inspector.InspectAsync(
                new SoftwarePreviewRequest(
                    missing,
                    SoftwarePackageSourceKind.Directory),
                TestContext.Current.CancellationToken));
        Assert.Equal(SoftwarePreviewErrorCode.SourceMissing, absent.Code);

        string file = Path.Combine(testRoot.Path, "not-a-folder");
        File.WriteAllBytes(file, [1, 2, 3]);
        SoftwarePreviewException wrongKind = await Assert.ThrowsAsync<SoftwarePreviewException>(
            () => inspector.InspectAsync(
                new SoftwarePreviewRequest(
                    file,
                    SoftwarePackageSourceKind.Directory),
                TestContext.Current.CancellationToken));
        Assert.Equal(SoftwarePreviewErrorCode.InvalidRequest, wrongKind.Code);
    }

    [Fact]
    public async Task Folder_reparse_entry_is_rejected_without_following_it()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        string outside = Path.Combine(testRoot.Path, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "external.txt"), "outside");
        string link = Path.Combine(fixture.Root, "linked");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception error) when (error is
            UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Assert.Skip(
                "This host does not allow creating a directory symlink: "
                + error.GetType().Name);
        }
        try
        {
            var inspector = new SoftwarePackageInspector();
            SoftwarePreviewException failure =
                await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                    inspector.InspectAsync(
                        new SoftwarePreviewRequest(
                            fixture.Root,
                            SoftwarePackageSourceKind.Directory),
                        TestContext.Current.CancellationToken));

            Assert.Equal(SoftwarePreviewErrorCode.MemberPathInvalid, failure.Code);
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }
        }
    }

    [Fact]
    public async Task Folder_file_symlink_is_rejected_without_hashing_its_target()
    {
        using TestDirectory testRoot = TestDirectory.Create();
        DirectoryFixture fixture =
            SoftwarePreviewFixtures.CreateDirectoryPackage(testRoot);
        string outside = Path.Combine(testRoot.Path, "outside.bin");
        File.WriteAllBytes(outside, [7, 8, 9]);
        string link = Path.Combine(fixture.Root, "linked.bin");
        try
        {
            File.CreateSymbolicLink(link, outside);
        }
        catch (Exception error) when (error is
            UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Assert.Skip(
                "This host does not allow creating a file symlink: "
                + error.GetType().Name);
        }
        try
        {
            int openCalls = 0;
            var inspector = new SoftwarePackageInspector(path =>
            {
                openCalls++;
                return OpenRead(path);
            });

            SoftwarePreviewException failure =
                await Assert.ThrowsAsync<SoftwarePreviewException>(() =>
                    inspector.InspectAsync(
                        new SoftwarePreviewRequest(
                            fixture.Root,
                            SoftwarePackageSourceKind.Directory),
                        TestContext.Current.CancellationToken));

            Assert.Equal(SoftwarePreviewErrorCode.MemberPathInvalid, failure.Code);
            Assert.Equal(0, openCalls);
        }
        finally
        {
            if (File.Exists(link))
            {
                File.Delete(link);
            }
        }
    }

    private static void AssertInventoryEntry(
        SoftwarePackagePreview preview,
        string relativePath,
        byte[] bytes)
    {
        SoftwarePackageEntry entry = Assert.Single(
            preview.Entries,
            item => item.RelativePath == relativePath);
        Assert.Equal(SoftwareEntryKind.File, entry.Kind);
        Assert.Equal(bytes.LongLength, entry.Length);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(bytes)),
            entry.Sha256);
        Assert.Null(entry.CompressedLength);
        Assert.Null(entry.Crc32);
        Assert.Null(entry.ZipDosLastWrite);
        Assert.NotNull(entry.LastWriteTimeUtc);
    }

    private static Stream OpenRead(string path)
    {
        return new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private sealed class ThrowingReadStream(long length) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new IOException("fixture.read_failure");
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            return Task.FromException<int>(
                new IOException("fixture.read_failure"));
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromException<int>(
                new IOException("fixture.read_failure"));
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) =>
            throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class CancelingReadStream(
        CancellationTokenSource source) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 1;
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            source.Cancel();
            throw new OperationCanceledException(source.Token);
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            source.Cancel();
            return Task.FromException<int>(
                new OperationCanceledException(source.Token));
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            source.Cancel();
            return ValueTask.FromException<int>(
                new OperationCanceledException(source.Token));
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) =>
            throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class GrowingFileReadStream : Stream
    {
        private readonly string _path;
        private readonly long _initialLength;
        private readonly byte[] _appendedBytes;
        private readonly FileStream _inner;
        private bool _grew;

        public GrowingFileReadStream(
            string path,
            long initialLength,
            byte[] appendedBytes)
        {
            _path = path;
            _initialLength = initialLength;
            _appendedBytes = appendedBytes;
            _inner = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }

        public bool Grew => _grew;
        public List<int> ReadRequests { get; } = [];
        public long BytesReturned { get; private set; }
        public CancellationToken LastReadToken { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _initialLength;
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (!_grew)
            {
                await using (FileStream append = new(
                               _path,
                               FileMode.Append,
                               FileAccess.Write,
                               FileShare.ReadWrite,
                               4096,
                               FileOptions.Asynchronous))
                {
                    await append.WriteAsync(
                        _appendedBytes,
                        cancellationToken);
                }
                _grew = true;
            }
            ReadRequests.Add(buffer.Length);
            LastReadToken = cancellationToken;
            int read = await _inner.ReadAsync(buffer, cancellationToken);
            BytesReturned += read;
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            return ReadAsync(
                    buffer.AsMemory(offset, count),
                    cancellationToken)
                .AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return _inner.Read(buffer, offset, count);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) =>
            _inner.Seek(offset, origin);
        public override void SetLength(long value) =>
            throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync();
            GC.SuppressFinalize(this);
        }
    }

    private sealed class RecordingReadStream(Stream inner) : Stream
    {
        public List<int> ReadRequests { get; } = [];
        public CancellationToken LastReadToken { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            ReadRequests.Add(buffer.Length);
            LastReadToken = cancellationToken;
            return await inner.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            return ReadAsync(
                    buffer.AsMemory(offset, count),
                    cancellationToken)
                .AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) =>
            inner.Seek(offset, origin);
        public override void SetLength(long value) =>
            throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            GC.SuppressFinalize(this);
        }
    }
}
