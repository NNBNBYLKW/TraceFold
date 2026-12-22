using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceFold.Media.Application.Interop;

/// <summary>One bounded length-prefixed UTF8 JSON frame; does not open/own a pipe or stream.</summary>
public static class InteropWireCodec
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = InteropProtocol.MaximumJsonDepth,
    };

    public static async Task<InteropRequest> ReadRequestAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] frame = await ReadFrameAsync(stream, InteropProtocol.MaximumRequestBytes, cancellationToken);
        try
        {
            using JsonDocument doc = Parse(frame);
            foreach (string name in new[] { "version", "requestId", "method", "instanceId", "sessionId", "spaceId", "token" })
                if (!doc.RootElement.TryGetProperty(name, out _)) throw Invalid();
            InteropRequest request = doc.Deserialize<InteropRequest>(Options) ?? throw Invalid();
            bool hasJobId = doc.RootElement.TryGetProperty(
                "jobId",
                out JsonElement jobId);
            if (request.Method == InteropProtocol.SoftwareImportsRecent
                && doc.RootElement.TryGetProperty("query", out _))
                throw Invalid();
            if (request.Method == InteropProtocol.SoftwareImportsRecent
                && hasJobId)
                throw Invalid();
            if (request.Method == InteropProtocol.ContextGet
                && ((doc.RootElement.TryGetProperty(
                        "query",
                        out JsonElement query)
                    && query.ValueKind != JsonValueKind.Null)
                || (doc.RootElement.TryGetProperty(
                        "limit",
                        out JsonElement limit)
                    && limit.ValueKind != JsonValueKind.Null)
                || hasJobId))
                throw Invalid();
            if (request.Method == InteropProtocol.SearchQuery
                && hasJobId)
                throw Invalid();
            if (request.Method == InteropProtocol.ProcessingJobGet
                && (!hasJobId
                    || jobId.ValueKind == JsonValueKind.Null))
                throw Invalid();
            ValidateRequest(request);
            return request;
        }
        catch (JsonException) { throw Invalid(); }
        finally { CryptographicOperations.ZeroMemory(frame); }
    }

    public static Task WriteRequestAsync(Stream stream, InteropRequest request, CancellationToken cancellationToken)
    {
        ValidateRequest(request);
        return WriteAsync(stream, request, InteropProtocol.MaximumRequestBytes, cancellationToken);
    }

    public static async Task<InteropResponse> ReadResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] frame = await ReadFrameAsync(stream, InteropProtocol.MaximumResponseBytes, cancellationToken);
        try
        {
            using JsonDocument doc = Parse(frame);
            InteropResponse response = doc.Deserialize<InteropResponse>(Options) ?? throw Invalid();
            ValidateResponse(response);
            return response;
        }
        catch (JsonException) { throw Invalid(); }
        finally { CryptographicOperations.ZeroMemory(frame); }
    }

    public static Task WriteResponseAsync(Stream stream, InteropResponse response, CancellationToken cancellationToken)
    {
        ValidateResponse(response);
        return WriteAsync(stream, response, InteropProtocol.MaximumResponseBytes, cancellationToken);
    }

    /// <summary>For the CLI's sole JSON stdout object, without the pipe's binary prefix.</summary>
    public static byte[] EncodeResponse(InteropResponse response)
    {
        ValidateResponse(response);
        return Encode(response, InteropProtocol.MaximumResponseBytes);
    }

    public static void ValidateRequest(InteropRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Version != InteropProtocol.Version) throw new InteropException(InteropErrorCode.UnsupportedVersion);
        if (request.RequestId == Guid.Empty || request.InstanceId == Guid.Empty || request.SessionId == Guid.Empty
            || request.SpaceId == Guid.Empty || !InteropToken.IsValid(request.Token)) throw Invalid();
        if (request.Method is not (
                InteropProtocol.ContextGet
                or InteropProtocol.SearchQuery
                or InteropProtocol.SoftwareImportsRecent
                or InteropProtocol.ProcessingJobGet))
            throw new InteropException(InteropErrorCode.UnsupportedMethod);
        if (request.Method == InteropProtocol.ProcessingJobGet)
        {
            if (request.JobId is not Guid jobId
                || jobId == Guid.Empty
                || request.Query is not null
                || request.Limit is not null)
            {
                throw Invalid();
            }
        }
        else if (request.JobId is not null)
        {
            throw Invalid();
        }
        if (request.Method == InteropProtocol.SoftwareImportsRecent
            && request.Query is not null)
            throw Invalid();
        if (request.Method == InteropProtocol.ContextGet
            && request.Limit is not null)
            throw Invalid();
        int maximumLimit = request.Method switch
        {
            InteropProtocol.SearchQuery =>
                InteropProtocol.MaximumResultsPerGroup,
            InteropProtocol.SoftwareImportsRecent =>
                InteropProtocol.MaximumSoftwareImportRows,
            _ => 0,
        };
        if (request.Query?.Length > Search.UnifiedSearchLimits.MaximumTextLength
            || request.Limit is int limit
                && (maximumLimit == 0
                    || limit < 1
                    || limit > maximumLimit))
            throw Invalid();
    }

    public static void ValidateResponse(InteropResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Version != InteropProtocol.Version) throw new InteropException(InteropErrorCode.UnsupportedVersion);
        if ((response.Context is null ? 0 : 1)
            + (response.Search is null ? 0 : 1)
            + (response.SoftwareImports is null ? 0 : 1)
            + (response.ProcessingJob is null ? 0 : 1)
            + (response.Error is null ? 0 : 1) != 1)
            throw Invalid();
        if (response.Error is { } error && !IsErrorCode(error.Code)) throw Invalid();
        if (response.Context is { } context)
        {
            if (context.ProtocolVersion != InteropProtocol.Version || context.InstanceId == Guid.Empty
                || context.SessionId == Guid.Empty || context.SpaceId == Guid.Empty
                || string.IsNullOrWhiteSpace(context.ApplicationVersion) || context.ApplicationVersion.Length > 128
                || context.ReadCapabilities is null || context.ReadCapabilities.Count != 2
                || !context.ReadCapabilities.Contains(InteropProtocol.ContextGet)
                || !context.ReadCapabilities.Contains(InteropProtocol.SearchQuery)) throw Invalid();
        }
        if (response.SoftwareImports is { } imports)
        {
            if (imports.Rows is null
                || imports.ProjectionLimit is < 1
                    or > InteropProtocol.MaximumSoftwareImportRows
                || imports.Rows.Count > imports.ProjectionLimit
                || imports.ProjectionTruncated && !imports.HasMore)
                throw Invalid();
            foreach (InteropSoftwareImportRow row in imports.Rows)
            {
                if (row is null
                    || row.ResultState is not (
                        "CommittedConfirmed"
                        or "NonTerminal"
                        or "Blocked"
                        or "Unconfirmed")
                    || (row.ImportOperationId is Guid importId
                        && importId == Guid.Empty)
                    || (row.PackageId is Guid packageId
                        && packageId == Guid.Empty)
                    || (row.AssetId is Guid assetId
                        && assetId == Guid.Empty)
                    || row.ErrorCode?.Length
                        > InteropProtocol.MaximumSoftwareImportCodeLength
                    || row.RegisteredDisplayName?.Length
                        > InteropProtocol.MaximumDisplayNameLength
                    || row.IssueCodes is null
                    || row.IssueCodes.Count
                        > InteropProtocol.MaximumSoftwareImportIssueCount
                    || row.IssueCodes.Any(code =>
                        string.IsNullOrWhiteSpace(code)
                        || code.Length
                            > InteropProtocol.MaximumSoftwareImportCodeLength))
                {
                    throw Invalid();
                }
            }
            return;
        }
        if (response.ProcessingJob is { } processingJob)
        {
            if (processingJob.Status is not (
                    InteropProcessingJobResult.Found
                    or InteropProcessingJobResult.NotFound)
                || (processingJob.Status
                        == InteropProcessingJobResult.Found)
                    != (processingJob.Job is not null))
            {
                throw Invalid();
            }
            if (processingJob.Job is { } job)
            {
                if (job.JobId == Guid.Empty
                    || job.State is not (
                        "Queued"
                        or "Running"
                        or "Succeeded"
                        or "Failed"
                        or "Cancelled"
                        or "Interrupted"
                        or "Unknown")
                    || job.Attempt is int attempt
                        && attempt < 0
                    || job.ProgressPercent is int progress
                        && progress is < 0 or > 100)
                {
                    throw Invalid();
                }
            }
            return;
        }
        if (response.Search is not { } search) return;
        if (search.Status is not ("EmptyQuery" or "InvalidQuery" or "Completed" or "PartiallyFailed" or "Failed")
            || search.ProjectionLimitPerGroup is < 1 or > InteropProtocol.MaximumResultsPerGroup
            || search.Groups is null || search.Groups.Count != 5 || search.ErrorCode?.Length > 96) throw Invalid();
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (InteropSearchGroup group in search.Groups)
        {
            if (group is null || group.Kind is not ("Library" or "Inbox" or "Authors" or "Series" or "Tags")
                || !kinds.Add(group.Kind) || group.Status is not ("NotRequested" or "Succeeded" or "Failed")
                || group.Items is null || group.Items.Count > search.ProjectionLimitPerGroup
                || group.ErrorCode?.Length > 96) throw Invalid();
            if (group.Status != "Succeeded" && (group.Items.Count != 0 || group.HasMore is not null || group.ProjectionTruncated))
                throw Invalid();
            foreach (InteropSearchItem item in group.Items)
            {
                if (item is null || item.Group != group.Kind || item.Id == Guid.Empty || item.MetadataVersion < 0
                    || item.DisplayName is null || item.DisplayName.Length > InteropProtocol.MaximumDisplayNameLength
                    || item.MediaKind?.Length > 64 || item.Availability?.Length > 64 || item.InboxState?.Length > 64
                    || item.TaxonomyKind?.Length > 64 || item.EntryKind?.Length > 64) throw Invalid();
            }
        }
    }

    public static bool IsErrorCode(string? code) => code is InteropErrorCode.InvalidRequest or InteropErrorCode.UnsupportedVersion
        or InteropErrorCode.UnsupportedMethod or InteropErrorCode.FrameTooLarge or InteropErrorCode.Unavailable
        or InteropErrorCode.Unauthorized or InteropErrorCode.WrongInstance or InteropErrorCode.WrongSpace
        or InteropErrorCode.Expired or InteropErrorCode.Revoked or InteropErrorCode.Closing or InteropErrorCode.Busy
        or InteropErrorCode.Cancelled or InteropErrorCode.TimedOut or InteropErrorCode.QueryFailed
        or InteropErrorCode.ResponseTooLarge or InteropErrorCode.CloseUnknown;

    private static JsonDocument Parse(byte[] frame)
    {
        JsonDocument doc = JsonDocument.Parse(frame, new() { MaxDepth = InteropProtocol.MaximumJsonDepth });
        try
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
            int nodes = 0;
            CheckMembers(doc.RootElement, ref nodes);
            return doc;
        }
        catch { doc.Dispose(); throw; }
    }

    private static void CheckMembers(JsonElement value, ref int nodes)
    {
        if (++nodes > 12000) throw Invalid();
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (names.Count >= 32 || !names.Add(property.Name)) throw Invalid();
                CheckMembers(property.Value, ref nodes);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() > 500) throw Invalid();
            foreach (JsonElement item in value.EnumerateArray()) CheckMembers(item, ref nodes);
        }
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(InteropProtocol.RequestTimeout);
        byte[] header = new byte[4];
        try
        {
            await stream.ReadExactlyAsync(header, timeout.Token);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (length == 0) throw Invalid();
            if (length > limit) throw new InteropException(InteropErrorCode.FrameTooLarge);
            byte[] frame = new byte[(int)length];
            try { await stream.ReadExactlyAsync(frame, timeout.Token); return frame; }
            catch { CryptographicOperations.ZeroMemory(frame); throw; }
        }
        catch (EndOfStreamException) { throw Invalid(); }
    }

    private static async Task WriteAsync<T>(Stream stream, T value, int limit, CancellationToken cancellationToken)
    {
        byte[] frame = Encode(value, limit);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(InteropProtocol.RequestTimeout);
        try
        {
            byte[] header = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)frame.Length);
            await stream.WriteAsync(header, timeout.Token);
            await stream.WriteAsync(frame, timeout.Token);
            await stream.FlushAsync(timeout.Token);
        }
        finally { CryptographicOperations.ZeroMemory(frame); }
    }

    private static byte[] Encode<T>(T value, int limit)
    {
        // Fixed-capacity backing storage bounds serialization allocation as well as the frame.
        byte[] backing = new byte[limit];
        try
        {
            using var stream = new MemoryStream(backing, 0, backing.Length, writable: true, publiclyVisible: false);
            stream.SetLength(0);
            try { JsonSerializer.Serialize(stream, value, Options); }
            catch (NotSupportedException) { throw new InteropException(InteropErrorCode.ResponseTooLarge); }
            return backing.AsSpan(0, checked((int)stream.Length)).ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(backing); }
    }

    private static InteropException Invalid() => new(InteropErrorCode.InvalidRequest);
}
