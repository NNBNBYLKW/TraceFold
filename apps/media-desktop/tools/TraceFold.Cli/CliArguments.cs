using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Search;

namespace TraceFold.Cli;

internal sealed class CliUsageException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed record ParsedRequest(
    int Version,
    Guid RequestId,
    string Method,
    Guid InstanceId,
    Guid SessionId,
    Guid SpaceId,
    string? Query,
    int? Limit,
    Guid? JobId)
{
    public InteropRequest WithToken(string token) => new()
    {
        Version = Version,
        RequestId = RequestId,
        Method = Method,
        InstanceId = InstanceId,
        SessionId = SessionId,
        SpaceId = SpaceId,
        Token = token,
        Query = Query,
        Limit = Limit,
        JobId = JobId,
    };
}

internal static class CliArguments
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = InteropProtocol.MaximumJsonDepth,
    };

    public static ParsedRequest Parse(
        IReadOnlyList<string> arguments,
        out string requestJson)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count != 2
            || !StringComparer.Ordinal.Equals(arguments[0], "--request")
            || string.IsNullOrWhiteSpace(arguments[1]))
        {
            throw Invalid();
        }

        requestJson = arguments[1];
        if (Encoding.UTF8.GetByteCount(requestJson)
            > InteropProtocol.MaximumRequestBytes)
        {
            throw new CliUsageException(InteropErrorCode.FrameTooLarge);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(
                requestJson,
                new JsonDocumentOptions
                {
                    MaxDepth = InteropProtocol.MaximumJsonDepth,
                });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw Invalid();

            int nodes = 0;
            CheckShape(document.RootElement, ref nodes);
            foreach (string required in new[]
                     {
                         "version",
                         "requestId",
                         "method",
                         "instanceId",
                         "sessionId",
                         "spaceId",
                     })
            {
                if (!document.RootElement.TryGetProperty(required, out _))
                    throw Invalid();
            }

            RequestInput input =
                document.RootElement.Deserialize<RequestInput>(JsonOptions)
                ?? throw Invalid();
            if (input.RequestId == Guid.Empty
                || input.InstanceId == Guid.Empty
                || input.SessionId == Guid.Empty
                || input.SpaceId == Guid.Empty
                || string.IsNullOrWhiteSpace(input.Method))
            {
                throw Invalid();
            }
            if (input.Version != InteropProtocol.Version)
                throw new CliUsageException(
                    InteropErrorCode.UnsupportedVersion);
            if (input.Method is not (
                InteropProtocol.ContextGet
                or InteropProtocol.SearchQuery
                or InteropProtocol.SoftwareImportsRecent
                or InteropProtocol.ProcessingJobGet))
            {
                throw new CliUsageException(
                    InteropErrorCode.UnsupportedMethod);
            }
            if (input.Method == InteropProtocol.ContextGet
                && (document.RootElement.TryGetProperty("query", out _)
                    || document.RootElement.TryGetProperty("limit", out _)
                    || document.RootElement.TryGetProperty("jobId", out _)))
            {
                throw Invalid();
            }
            if (input.Method == InteropProtocol.SoftwareImportsRecent
                && (document.RootElement.TryGetProperty("query", out _)
                    || document.RootElement.TryGetProperty("jobId", out _)))
            {
                throw Invalid();
            }
            if (input.Method == InteropProtocol.SearchQuery
                && document.RootElement.TryGetProperty("jobId", out _))
            {
                throw Invalid();
            }
            if (input.Method == InteropProtocol.ProcessingJobGet
                && (input.JobId is not Guid jobId
                    || jobId == Guid.Empty
                    || document.RootElement.TryGetProperty("query", out _)
                    || document.RootElement.TryGetProperty("limit", out _)))
            {
                throw Invalid();
            }
            int maximumLimit = input.Method
                == InteropProtocol.SoftwareImportsRecent
                ? InteropProtocol.MaximumSoftwareImportRows
                : InteropProtocol.MaximumResultsPerGroup;
            if ((input.Method == InteropProtocol.SearchQuery
                    && input.Query?.Length
                        > UnifiedSearchLimits.MaximumTextLength)
                || (input.Method != InteropProtocol.ContextGet
                    && input.Limit is int limit
                    && (limit < 1 || limit > maximumLimit)))
            {
                throw Invalid();
            }

            return new(
                input.Version,
                input.RequestId,
                input.Method,
                input.InstanceId,
                input.SessionId,
                input.SpaceId,
                input.Query,
                input.Limit,
                input.JobId);
        }
        catch (JsonException)
        {
            throw Invalid();
        }
        catch (NotSupportedException)
        {
            throw Invalid();
        }
        catch (InvalidOperationException)
        {
            throw Invalid();
        }
    }

    private static void CheckShape(JsonElement value, ref int nodes)
    {
        if (++nodes > 12_000) throw Invalid();
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (names.Count >= 32 || !names.Add(property.Name))
                    throw Invalid();
                CheckShape(property.Value, ref nodes);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() > 500) throw Invalid();
            foreach (JsonElement item in value.EnumerateArray())
                CheckShape(item, ref nodes);
        }
    }

    private static CliUsageException Invalid() =>
        new(InteropErrorCode.InvalidRequest);

    internal sealed class RequestInput
    {
        public int Version { get; init; }
        public Guid RequestId { get; init; }
        public string? Method { get; init; }
        public Guid InstanceId { get; init; }
        public Guid SessionId { get; init; }
        public Guid SpaceId { get; init; }
        public string? Query { get; init; }
        public int? Limit { get; init; }
        public Guid? JobId { get; init; }
    }
}
