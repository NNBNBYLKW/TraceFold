using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.LibraryLifecycle;

public sealed class LibraryLifecycleOperationCodecTests
{
    [Fact]
    public void Roundtrip_preserves_one_historical_scope_reference()
    {
        LibraryLifecyclePreview preview = Preview();
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(
                preview,
                preview.Binding with { LifecycleVersion = 2 });
        var row = Row(preview, encoded);
        LibraryLifecycleHostScope current = new(
            preview.Request.ExpectedScope.IdentityState,
            preview.Request.ExpectedScope.SpaceId,
            preview.Request.ExpectedScope.SessionEpoch);

        LibraryLifecycleRecordedOperation decoded =
            LibraryLifecycleOperationCodec.Decode(row);

        Assert.NotSame(current, decoded.Intent.Request.ExpectedScope);
        Assert.Same(
            decoded.Intent.Request.ExpectedScope,
            decoded.Intent.Binding.Scope);
        Assert.Same(
            decoded.Intent.Request.ExpectedScope,
            decoded.ResultBinding.Scope);
        Assert.Equal(
            current.SessionEpoch,
            decoded.Intent.Request.ExpectedScope.SessionEpoch);
        Assert.Equal(
            preview.Request.OperationId,
            decoded.Intent.Request.OperationId);
        Assert.Equal(
            preview.Binding.Content,
            decoded.ResultBinding.Content);
        Assert.Equal(
            LibraryStorageRoot.Library,
            decoded.Intent.Binding.StorageRoot);
        Assert.Equal(
            LibraryStorageRoot.Library,
            decoded.ResultBinding.StorageRoot);
        Assert.Equal(2, decoded.ResultBinding.LifecycleVersion);
    }

    [Fact]
    public void Software_root_roundtrips_explicitly_in_current_payload()
    {
        LibraryLifecyclePreview preview = Preview(
            LibraryStorageRoot.Software,
            MediaKind.Software,
            LibraryAssetEntryKind.SoftwarePackage);

        LibraryLifecycleRecordedOperation decoded =
            LibraryLifecycleOperationCodec.Decode(
                Row(
                    preview,
                    LibraryLifecycleOperationCodec.Encode(
                        preview,
                        preview.Binding with
                        {
                            LifecycleVersion = 2
                        })));

        Assert.Equal(
            LibraryStorageRoot.Software,
            decoded.Intent.Binding.StorageRoot);
        Assert.Equal(
            LibraryStorageRoot.Software,
            decoded.ResultBinding.StorageRoot);
    }

    [Fact]
    public void Legacy_v1_payload_backfills_only_library_root()
    {
        LibraryLifecyclePreview preview = Preview();
        EncodedLibraryLifecycleOperation legacy = Legacy(
            LibraryLifecycleOperationCodec.Encode(
                preview,
                preview.Binding with { LifecycleVersion = 2 }));

        LibraryLifecycleRecordedOperation decoded =
            LibraryLifecycleOperationCodec.Decode(
                Row(preview, legacy, payloadVersion: 1));

        Assert.Equal(
            LibraryStorageRoot.Library,
            decoded.Intent.Binding.StorageRoot);
        Assert.Equal(
            LibraryStorageRoot.Library,
            decoded.ResultBinding.StorageRoot);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void Storage_root_shape_is_strict_for_each_payload_version(
        int payloadVersion,
        bool keepRoot)
    {
        LibraryLifecyclePreview preview = Preview();
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(
                preview,
                preview.Binding with { LifecycleVersion = 2 });
        encoded = WithPayloadVersion(encoded, payloadVersion);
        if (!keepRoot) encoded = WithoutStorageRoot(encoded);
        LibraryLifecycleOperationRow row =
            Row(preview, encoded, payloadVersion);

        Assert.Throws<InvalidDataException>(
            () => LibraryLifecycleOperationCodec.Decode(row));
    }

    [Fact]
    public void Historical_scope_is_never_replaced_by_live_scope()
    {
        LibraryLifecyclePreview preview = Preview();
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(
                preview,
                preview.Binding with { LifecycleVersion = 2 });
        LibraryLifecycleHostScope current = new(
            preview.Request.ExpectedScope.IdentityState,
            preview.Request.ExpectedScope.SpaceId,
            Guid.NewGuid());

        LibraryLifecycleRecordedOperation decoded =
            LibraryLifecycleOperationCodec.Decode(
                Row(preview, encoded));

        Assert.NotSame(
            current,
            decoded.Intent.Request.ExpectedScope);
        Assert.Equal(
            preview.Request.ExpectedScope.SessionEpoch,
            decoded.Intent.Request.ExpectedScope.SessionEpoch);
    }

    [Fact]
    public void Payload_version_must_match_exactly()
    {
        LibraryLifecyclePreview preview = Preview();
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(
                preview,
                preview.Binding with { LifecycleVersion = 2 });
        LibraryLifecycleOperationRow row = Row(preview, encoded);
        row.PayloadVersion =
            LibraryLifecycleOperationCodec.CurrentPayloadVersion + 1;

        Assert.Throws<InvalidDataException>(
            () => LibraryLifecycleOperationCodec.Decode(row));
    }

    [Fact]
    public void Operation_and_asset_identity_must_match_receipt_columns()
    {
        LibraryLifecyclePreview preview = Preview();
        EncodedLibraryLifecycleOperation encoded =
            LibraryLifecycleOperationCodec.Encode(
                preview,
                preview.Binding with { LifecycleVersion = 2 });
        LibraryLifecycleOperationRow row = Row(preview, encoded);
        row.AssetId = Guid.NewGuid();

        Assert.Throws<InvalidDataException>(
            () => LibraryLifecycleOperationCodec.Decode(row));
    }

    private static LibraryLifecycleOperationRow Row(
        LibraryLifecyclePreview preview,
        EncodedLibraryLifecycleOperation encoded,
        int? payloadVersion = null) =>
        new()
        {
            OperationId = preview.Request.OperationId,
            AssetId = preview.Request.AssetId,
            PayloadVersion =
                payloadVersion
                    ?? LibraryLifecycleOperationCodec
                        .CurrentPayloadVersion,
            IntentJson = encoded.IntentJson,
            ResultJson = encoded.ResultJson,
            RecordedAtUtc =
                DateTimeOffset.Parse("2026-10-29T12:00:00Z")
        };

    private static EncodedLibraryLifecycleOperation Legacy(
        EncodedLibraryLifecycleOperation encoded) =>
        WithoutStorageRoot(
            WithPayloadVersion(encoded, payloadVersion: 1));

    private static EncodedLibraryLifecycleOperation WithPayloadVersion(
        EncodedLibraryLifecycleOperation encoded,
        int payloadVersion) =>
        new(
            encoded.IntentJson.Replace(
                "\"payloadVersion\":2",
                "\"payloadVersion\":" + payloadVersion,
                StringComparison.Ordinal),
            encoded.ResultJson.Replace(
                "\"payloadVersion\":2",
                "\"payloadVersion\":" + payloadVersion,
                StringComparison.Ordinal));

    private static EncodedLibraryLifecycleOperation WithoutStorageRoot(
        EncodedLibraryLifecycleOperation encoded) =>
        new(
            encoded.IntentJson.Replace(
                ",\"storageRoot\":\"library\"",
                string.Empty,
                StringComparison.Ordinal),
            encoded.ResultJson.Replace(
                ",\"storageRoot\":\"library\"",
                string.Empty,
                StringComparison.Ordinal));

    private static LibraryLifecyclePreview Preview(
        LibraryStorageRoot storageRoot =
            LibraryStorageRoot.Library,
        MediaKind mediaKind = MediaKind.Image,
        LibraryAssetEntryKind entryKind =
            LibraryAssetEntryKind.File)
    {
        var scope = new LibraryLifecycleHostScope(
            SpaceIdentityState.Assigned,
            new SpaceId(Guid.NewGuid()),
            Guid.NewGuid());
        Guid assetId = Guid.NewGuid();
        var request = new LibraryLifecycleRequest(
            scope,
            Guid.NewGuid(),
            assetId,
            LibraryLifecycleAction.Archive,
            ExpectedMetadataVersion: 7,
            ExpectedLifecycleVersion: 1);
        var binding = new LibraryLifecycleBinding(
            scope,
            assetId,
            MetadataVersion: 7,
            LifecycleVersion: 1,
            new LibraryLifecycleContentIdentity(
                MediaKind.Image,
                entryKind,
                new string('A', 64),
                Length: 7),
            NormalizedRelativePath: "ALBUM/IMAGE.JPG",
            StorageRoot: storageRoot) with
        {
            Content = new LibraryLifecycleContentIdentity(
                mediaKind,
                entryKind,
                new string('A', 64),
                Length: 7)
        };
        return new(
            request,
            binding,
            LibraryLifecycleState.Active,
            LibraryLifecycleState.Archived);
    }
}
