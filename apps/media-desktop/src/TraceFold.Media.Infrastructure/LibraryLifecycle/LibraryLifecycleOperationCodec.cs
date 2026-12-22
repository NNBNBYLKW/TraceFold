using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.LibraryLifecycle;

/// <summary>
/// Versioned durable acknowledgement payload. Decoded values describe historical
/// data only and never grant a Host, session, root or database.
/// </summary>
internal static class LibraryLifecycleOperationCodec
{
    public const int CurrentPayloadVersion = 2;
    private const int LegacyPayloadVersion = 1;
    public const int MaximumPayloadBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static EncodedLibraryLifecycleOperation Encode(
        LibraryLifecyclePreview preview,
        LibraryLifecycleBinding resultBinding)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(resultBinding);
        LibraryLifecycleRecordedOperation operation = new(preview, resultBinding);
        Validate(operation);
        string intentJson = JsonSerializer.Serialize(
            new IntentEnvelope(CurrentPayloadVersion, ToPayload(preview)),
            Options);
        string resultJson = JsonSerializer.Serialize(
            new ResultEnvelope(CurrentPayloadVersion, ToPayload(resultBinding)),
            Options);
        RequirePayloadSize(intentJson);
        RequirePayloadSize(resultJson);
        return new(intentJson, resultJson);
    }

    public static LibraryLifecycleRecordedOperation Decode(
        LibraryLifecycleOperationRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.PayloadVersion is not (
                LegacyPayloadVersion or CurrentPayloadVersion)
            || row.OperationId == Guid.Empty
            || row.AssetId == Guid.Empty
            || string.IsNullOrWhiteSpace(row.IntentJson)
            || string.IsNullOrWhiteSpace(row.ResultJson))
        {
            throw InvalidPayload();
        }

        RequirePayloadSize(row.IntentJson);
        RequirePayloadSize(row.ResultJson);
        try
        {
            IntentEnvelope? intent = JsonSerializer.Deserialize<IntentEnvelope>(
                row.IntentJson,
                Options);
            ResultEnvelope? result = JsonSerializer.Deserialize<ResultEnvelope>(
                row.ResultJson,
                Options);
            if (intent is null || result is null
                || intent.PayloadVersion != row.PayloadVersion
                || result.PayloadVersion != row.PayloadVersion
                || intent.Preview is null
                || intent.Preview.Binding is null
                || result.Binding is null)
            {
                throw InvalidPayload();
            }

            if (intent.Preview.Scope is null
                || intent.Preview.Binding.Scope is null
                || result.Binding.Scope is null)
            {
                throw InvalidPayload();
            }
            ScopePayload scopePayload = intent.Preview.Scope;
            if (!ScopePayloadEquals(
                    scopePayload,
                    intent.Preview.Binding.Scope)
                || !ScopePayloadEquals(
                    scopePayload,
                    result.Binding.Scope))
            {
                throw InvalidPayload();
            }
            LibraryLifecycleHostScope historicalScope =
                FromPayload(scopePayload);
            LibraryLifecyclePreview preview = FromPayload(
                intent.Preview,
                historicalScope,
                row.PayloadVersion);
            LibraryLifecycleBinding resultBinding = FromPayload(
                result.Binding,
                historicalScope,
                row.PayloadVersion);
            var operation = new LibraryLifecycleRecordedOperation(
                preview,
                resultBinding);
            Validate(operation);
            if (preview.Request.OperationId != row.OperationId
                || preview.Request.AssetId != row.AssetId
                || resultBinding.AssetId != row.AssetId)
            {
                throw InvalidPayload();
            }

            return operation;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception error) when (error is JsonException
            or ArgumentException
            or FormatException
            or NotSupportedException
            or InvalidOperationException)
        {
            throw new InvalidDataException(
                "library.lifecycle.receipt_invalid",
                error);
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = false
        };
        options.Converters.Add(
            new JsonStringEnumConverter(
                JsonNamingPolicy.CamelCase,
                allowIntegerValues: false));
        return options;
    }

    private static void RequirePayloadSize(string payload)
    {
        if (Encoding.UTF8.GetByteCount(payload) > MaximumPayloadBytes)
        {
            throw InvalidPayload();
        }
    }

    private static PreviewPayload ToPayload(LibraryLifecyclePreview preview)
    {
        LibraryLifecycleRequest request = preview.Request;
        return new(
            ToPayload(request.ExpectedScope),
            request.OperationId,
            request.AssetId,
            request.Action,
            request.ExpectedMetadataVersion,
            request.ExpectedLifecycleVersion,
            ToPayload(preview.Binding),
            preview.FromState,
            preview.TargetState);
    }

    private static BindingPayload ToPayload(LibraryLifecycleBinding binding) =>
        new(
            ToPayload(binding.Scope),
            binding.AssetId,
            binding.MetadataVersion,
            binding.LifecycleVersion,
            binding.Content is null ? null : ToPayload(binding.Content),
            binding.NormalizedRelativePath,
            binding.StorageRoot);

    private static ContentPayload ToPayload(
        LibraryLifecycleContentIdentity content) =>
        new(
            content.MediaKind,
            content.EntryKind,
            content.Sha256,
            content.Length,
            content.SourceVersionId);

    private static ScopePayload ToPayload(LibraryLifecycleHostScope scope) =>
        new(
            scope.IdentityState,
            scope.IdentityState == SpaceIdentityState.Assigned
                ? scope.SpaceId.Value
                : null,
            scope.SessionEpoch);

    private static LibraryLifecyclePreview FromPayload(
        PreviewPayload payload,
        LibraryLifecycleHostScope? knownScope,
        int payloadVersion)
    {
        ArgumentNullException.ThrowIfNull(payload);
        LibraryLifecycleHostScope scope =
            knownScope ?? FromPayload(payload.Scope);
        LibraryLifecycleBinding binding = FromPayload(
            payload.Binding,
            scope,
            payloadVersion);
        return new(
            new(
                scope,
                payload.OperationId,
                payload.AssetId,
                payload.Action,
                payload.ExpectedMetadataVersion,
                payload.ExpectedLifecycleVersion),
            binding,
            payload.FromState,
            payload.TargetState);
    }

    private static LibraryLifecycleBinding FromPayload(
        BindingPayload payload,
        LibraryLifecycleHostScope knownScope,
        int payloadVersion)
    {
        ArgumentNullException.ThrowIfNull(payload);
        LibraryLifecycleHostScope scope = knownScope;
        LibraryStorageRoot root = payloadVersion switch
        {
            LegacyPayloadVersion when payload.StorageRoot is null =>
                LibraryStorageRoot.Library,
            LegacyPayloadVersion => throw InvalidPayload(),
            CurrentPayloadVersion when payload.StorageRoot is { } value
                && Enum.IsDefined(value) => value,
            _ => throw InvalidPayload()
        };
        return new(
            scope,
            payload.AssetId,
            payload.MetadataVersion,
            payload.LifecycleVersion,
            payload.Content is null
                ? null
                : FromPayload(payload.Content),
            payload.NormalizedRelativePath,
            root);
    }

    private static LibraryLifecycleContentIdentity FromPayload(
        ContentPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return new(
            payload.MediaKind,
            payload.EntryKind,
            payload.Sha256,
            payload.Length,
            payload.SourceVersionId);
    }

    private static LibraryLifecycleHostScope FromPayload(
        ScopePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        SpaceId spaceId = payload.SpaceId is Guid id
            ? new SpaceId(id)
            : default;
        return new(payload.IdentityState, spaceId, payload.SessionEpoch);
    }

    private static bool ScopePayloadEquals(
        ScopePayload first,
        ScopePayload second) =>
        first.IdentityState == second.IdentityState
        && first.SpaceId == second.SpaceId
        && first.SessionEpoch == second.SessionEpoch;

    private static void Validate(
        LibraryLifecycleRecordedOperation operation)
    {
        LibraryLifecyclePreview intent = operation.Intent;
        LibraryLifecycleRequest request = intent.Request;
        LibraryLifecycleBinding binding = intent.Binding;
        LibraryLifecycleBinding result = operation.ResultBinding;
        if (request.OperationId == Guid.Empty
            || request.AssetId == Guid.Empty
            || !Enum.IsDefined(request.Action)
            || !Enum.IsDefined(intent.FromState)
            || !Enum.IsDefined(intent.TargetState)
            || request.ExpectedMetadataVersion < 0
            || request.ExpectedLifecycleVersion <= 0
            || request.ExpectedLifecycleVersion == long.MaxValue
            || binding.AssetId != request.AssetId
            || !ReferenceEquals(
                request.ExpectedScope,
                binding.Scope)
            || binding.MetadataVersion != request.ExpectedMetadataVersion
            || binding.LifecycleVersion != request.ExpectedLifecycleVersion
            || binding.Content is null
            || !Enum.IsDefined(binding.StorageRoot)
            || string.IsNullOrWhiteSpace(binding.NormalizedRelativePath)
            || result.AssetId != binding.AssetId
            || !ReferenceEquals(result.Scope, binding.Scope)
            || result.MetadataVersion != binding.MetadataVersion
            || result.LifecycleVersion != binding.LifecycleVersion + 1
            || result.Content != binding.Content
            || result.StorageRoot != binding.StorageRoot
            || !StringComparer.Ordinal.Equals(
                result.NormalizedRelativePath,
                binding.NormalizedRelativePath)
            || intent.TargetState != Target(request.Action)
            || !Allowed(intent.FromState, request.Action))
        {
            throw InvalidPayload();
        }

        ValidateContent(binding.Content, binding.StorageRoot);
    }

    private static void ValidateContent(
        LibraryLifecycleContentIdentity content,
        LibraryStorageRoot root)
    {
        if (!Enum.IsDefined(content.MediaKind)
            || !Enum.IsDefined(content.EntryKind)
            || content.Length < 0
            || content.Sha256 is not { Length: 64 }
            || !content.Sha256.All(Uri.IsHexDigit)
            || (root == LibraryStorageRoot.Software
                ? content.MediaKind != MediaKind.Software
                    || content.EntryKind
                        != LibraryAssetEntryKind.SoftwarePackage
                : content.MediaKind == MediaKind.Software
                    || content.EntryKind
                        == LibraryAssetEntryKind.SoftwarePackage)
            || (content.EntryKind == LibraryAssetEntryKind.ImageDirectory
                && content.MediaKind != MediaKind.Comic)
            || (content.MediaKind == MediaKind.Comic)
                != (content.SourceVersionId is Guid id && id != Guid.Empty))
        {
            throw InvalidPayload();
        }
    }

    private static LibraryLifecycleState Target(
        LibraryLifecycleAction action) =>
        action switch
        {
            LibraryLifecycleAction.Archive =>
                LibraryLifecycleState.Archived,
            LibraryLifecycleAction.Remove =>
                LibraryLifecycleState.Removed,
            LibraryLifecycleAction.Restore =>
                LibraryLifecycleState.Active,
            _ => throw InvalidPayload()
        };

    private static bool Allowed(
        LibraryLifecycleState state,
        LibraryLifecycleAction action) =>
        action switch
        {
            LibraryLifecycleAction.Archive =>
                state == LibraryLifecycleState.Active,
            LibraryLifecycleAction.Remove =>
                state is LibraryLifecycleState.Active
                    or LibraryLifecycleState.Archived,
            LibraryLifecycleAction.Restore =>
                state is LibraryLifecycleState.Archived
                    or LibraryLifecycleState.Removed,
            _ => false
        };

    private static InvalidDataException InvalidPayload() =>
        new("library.lifecycle.receipt_invalid");

    private sealed record IntentEnvelope(
        int PayloadVersion,
        PreviewPayload Preview);

    private sealed record ResultEnvelope(
        int PayloadVersion,
        BindingPayload Binding);

    private sealed record PreviewPayload(
        ScopePayload Scope,
        Guid OperationId,
        Guid AssetId,
        LibraryLifecycleAction Action,
        long ExpectedMetadataVersion,
        long ExpectedLifecycleVersion,
        BindingPayload Binding,
        LibraryLifecycleState FromState,
        LibraryLifecycleState TargetState);

    private sealed record BindingPayload(
        ScopePayload Scope,
        Guid AssetId,
        long MetadataVersion,
        long LifecycleVersion,
        ContentPayload? Content,
        string NormalizedRelativePath,
        LibraryStorageRoot? StorageRoot = null);

    private sealed record ContentPayload(
        MediaKind MediaKind,
        LibraryAssetEntryKind EntryKind,
        string Sha256,
        long Length,
        Guid? SourceVersionId);

    private sealed record ScopePayload(
        SpaceIdentityState IdentityState,
        Guid? SpaceId,
        Guid SessionEpoch);
}

internal sealed record EncodedLibraryLifecycleOperation(
    string IntentJson,
    string ResultJson);
