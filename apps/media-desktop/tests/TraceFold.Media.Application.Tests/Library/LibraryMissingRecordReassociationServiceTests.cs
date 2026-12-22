using TraceFold.Media.Application.Library;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibraryMissingRecordReassociationServiceTests
{
    [Fact]
    public async Task Successful_reassociation_publishes_same_asset_metadata_change()
    {
        var store = new RecordingStore();
        var notifier = new RecordingNotifier();
        var service = new LibraryMissingRecordReassociationService(
            store,
            notifier);
        LibraryMissingRecordReassociationRequest request = Request();

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            result.Status);
        Assert.Equal(1, store.Calls);
        Assert.Same(request, store.LastRequest);
        Assert.Equal(
            LibraryActivityKind.SingleMetadataChanged,
            notifier.Kind);
        Assert.Equal(
            request.AssetId,
            Assert.Single(notifier.AssetIds));
    }

    [Fact]
    public async Task Rejected_store_result_does_not_publish()
    {
        var store = new RecordingStore
        {
            Result = new LibraryMissingReassociationResult(
                LibraryMissingReassociationStatus.Rejected,
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Guid.Parse("22222222-2222-2222-2222-222222222222"),
                "missing.png",
                "expected.png",
                null,
                CleanupComplete: true,
                LibraryMissingReassociationErrorCodes.TargetOccupied)
        };
        var notifier = new RecordingNotifier();
        var service = new LibraryMissingRecordReassociationService(
            store,
            notifier);

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                Request(),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            result.Status);
        Assert.Empty(notifier.AssetIds);
    }

    [Theory]
    [InlineData("nested/expected.png", "expected.png", "C:\\library\\expected.png")]
    [InlineData("missing.png", "expected.jpg", "C:\\library\\expected.jpg")]
    [InlineData("missing.png", "actual.png", "C:\\library\\Actual.png")]
    public async Task Invalid_direct_child_or_extension_is_rejected_before_store(
        string oldPath,
        string targetPath,
        string candidatePath)
    {
        var store = new RecordingStore();
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingRecordReassociationRequest request = Request() with
        {
            ExpectedRelativePath = oldPath,
            TargetRelativePath = targetPath,
            CandidatePath = candidatePath
        };

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            result.Status);
        Assert.Equal(0, store.Calls);
    }

    [Theory]
    [InlineData("missing.pdf", "renamed.pdf")]
    [InlineData("missing.epub", "renamed.EPUB")]
    public async Task Ebook_same_extension_reaches_store_unchanged(
        string oldPath,
        string targetPath)
    {
        var store = new RecordingStore();
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingRecordReassociationRequest request = Request() with
        {
            ExpectedActualFilename = oldPath,
            ExpectedRelativePath = oldPath,
            TargetRelativePath = targetPath,
            CandidatePath = Path.Combine(@"C:\library", targetPath)
        };

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            result.Status);
        Assert.Equal(1, store.Calls);
        Assert.Same(request, store.LastRequest);
    }

    [Theory]
    [InlineData("missing.wav", "renamed.wav")]
    [InlineData("missing.WAV", "renamed.wav")]
    [InlineData("missing.mp3", "renamed.MP3")]
    [InlineData("missing.flac", "renamed.FLAC")]
    [InlineData("missing.m4a", "renamed.m4a")]
    public async Task Audio_same_extension_reaches_store_unchanged(
        string oldPath,
        string targetPath)
    {
        var store = new RecordingStore();
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingRecordReassociationRequest request = Request() with
        {
            ExpectedActualFilename = oldPath,
            ExpectedRelativePath = oldPath,
            TargetRelativePath = targetPath,
            CandidatePath = Path.Combine(@"C:\library", targetPath)
        };

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            result.Status);
        Assert.Equal(1, store.Calls);
        Assert.Same(request, store.LastRequest);
    }

    [Theory]
    [InlineData("missing.mp4", "renamed.mp4")]
    [InlineData("missing.MP4", "renamed.mp4")]
    [InlineData("missing.mov", "renamed.MOV")]
    [InlineData("missing.mkv", "renamed.MKV")]
    [InlineData("missing.webm", "renamed.webm")]
    public async Task Video_same_extension_reaches_store_unchanged(
        string oldPath,
        string targetPath)
    {
        var store = new RecordingStore();
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingRecordReassociationRequest request = Request() with
        {
            ExpectedActualFilename = oldPath,
            ExpectedRelativePath = oldPath,
            TargetRelativePath = targetPath,
            CandidatePath = Path.Combine(@"C:\library", targetPath)
        };

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            result.Status);
        Assert.Equal(1, store.Calls);
        Assert.Same(request, store.LastRequest);
    }

    [Theory]
    [InlineData("missing.pdf", "renamed.epub")]
    [InlineData("missing.epub", "renamed.pdf")]
    public async Task Ebook_cross_extension_is_rejected_before_store(
        string oldPath,
        string targetPath)
    {
        var store = new RecordingStore();
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingRecordReassociationRequest request = Request() with
        {
            ExpectedActualFilename = oldPath,
            ExpectedRelativePath = oldPath,
            TargetRelativePath = targetPath,
            CandidatePath = Path.Combine(@"C:\library", targetPath)
        };

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            result.ErrorCode);
        Assert.Equal(0, store.Calls);
    }

    [Theory]
    [InlineData("missing.wav", "renamed.mp3")]
    [InlineData("missing.mp3", "renamed.flac")]
    [InlineData("missing.flac", "renamed.m4a")]
    [InlineData("missing.m4a", "renamed.wav")]
    public async Task Audio_cross_extension_is_rejected_before_store(
        string oldPath,
        string targetPath)
    {
        var store = new RecordingStore();
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingRecordReassociationRequest request = Request() with
        {
            ExpectedActualFilename = oldPath,
            ExpectedRelativePath = oldPath,
            TargetRelativePath = targetPath,
            CandidatePath = Path.Combine(@"C:\library", targetPath)
        };

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            result.ErrorCode);
        Assert.Equal(0, store.Calls);
    }

    [Theory]
    [InlineData("missing.mp4", "renamed.mov")]
    [InlineData("missing.mov", "renamed.mkv")]
    [InlineData("missing.mkv", "renamed.webm")]
    [InlineData("missing.webm", "renamed.mp4")]
    public async Task Video_cross_extension_is_rejected_before_store(
        string oldPath,
        string targetPath)
    {
        var store = new RecordingStore();
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingRecordReassociationRequest request = Request() with
        {
            ExpectedActualFilename = oldPath,
            ExpectedRelativePath = oldPath,
            TargetRelativePath = targetPath,
            CandidatePath = Path.Combine(@"C:\library", targetPath)
        };

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            result.ErrorCode);
        Assert.Equal(0, store.Calls);
    }

    private static LibraryMissingRecordReassociationRequest Request() =>
        new(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            "missing.png",
            "Expected",
            @"C:\library",
            "missing.png",
            "expected.png",
            ExpectedMetadataVersion: 4,
            ExpectedLifecycleVersion: 2,
            ExpectedSize: 68,
            ExpectedSha256: new string('A', 64),
            CandidatePath: @"C:\library\expected.png");

    private sealed class RecordingStore :
        ILibraryMissingRecordReassociationStore
    {
        public int Calls { get; private set; }

        public LibraryMissingRecordReassociationRequest? LastRequest
        {
            get;
            private set;
        }

        public LibraryMissingReassociationResult? Result { get; init; }

        public Task<LibraryMissingReassociationResult> ReassociateAsync(
            LibraryMissingRecordReassociationRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            LastRequest = request;
            return Task.FromResult(
                Result
                ?? new LibraryMissingReassociationResult(
                    LibraryMissingReassociationStatus.Reassociated,
                    request.OperationId,
                    request.AssetId,
                    request.ExpectedRelativePath,
                    request.TargetRelativePath,
                    request.ExpectedMetadataVersion + 1,
                    CleanupComplete: true,
                    ErrorCode: null));
        }
    }

    private sealed class RecordingNotifier : ILibraryActivityNotifier
    {
        public event EventHandler<LibraryActivityEventArgs>? Changed;

        public LibraryActivityKind Kind { get; private set; }

        public IReadOnlyList<Guid> AssetIds { get; private set; } = [];

        public void Publish(
            LibraryActivityKind kind,
            IReadOnlyList<Guid> assetIds)
        {
            Kind = kind;
            AssetIds = assetIds.ToArray();
            Changed?.Invoke(
                this,
                new LibraryActivityEventArgs(kind, assetIds));
        }
    }
}
