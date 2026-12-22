using System.Text.Json.Serialization;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Search;

namespace TraceFold.Media.Application.Interop;

public static class InteropProtocol
{
    public const int Version = 1;
    public const string ContextGet = "context.get";
    public const string SearchQuery = "search.query";
    public const string SoftwareImportsRecent = "softwareImports.recent";
    public const string ProcessingJobGet = "processingJobs.get";
    public const int MaximumRequestBytes = 16 * 1024;
    public const int MaximumResponseBytes = 256 * 1024;
    public const int MaximumJsonDepth = 8;
    public const int MaximumResultsPerGroup = 100;
    public const int MaximumSoftwareImportRows = 20;
    public const int MaximumDisplayNameLength = 512;
    public const int MaximumSoftwareImportIssueCount = 16;
    public const int MaximumSoftwareImportCodeLength = 96;
    public const int MaximumConcurrentRequests = 1;
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaximumGrantLifetime = TimeSpan.FromMinutes(15);

    // An explicitly selected local endpoint is an address, never a grant.
    public static string Endpoint(Guid instanceId) => instanceId == Guid.Empty
        ? throw new ArgumentException("interop.invalid_target", nameof(instanceId))
        : $"tracefold-read-v1-{instanceId:N}";

    public static bool IsEndpoint(string? endpoint) => endpoint is { Length: 50 }
        && endpoint.StartsWith("tracefold-read-v1-", StringComparison.Ordinal)
        && Guid.TryParseExact(endpoint.AsSpan(18), "N", out Guid id) && id != Guid.Empty;
}

public static class InteropErrorCode
{
    public const string InvalidRequest = "interop.invalid_request";
    public const string UnsupportedVersion = "interop.unsupported_version";
    public const string UnsupportedMethod = "interop.unsupported_method";
    public const string FrameTooLarge = "interop.frame_too_large";
    public const string Unavailable = "interop.unavailable";
    public const string Unauthorized = "interop.unauthorized";
    public const string WrongInstance = "interop.wrong_instance";
    public const string WrongSpace = "interop.wrong_space";
    public const string Expired = "interop.expired";
    public const string Revoked = "interop.revoked";
    public const string Closing = "interop.closing";
    public const string Busy = "interop.busy";
    public const string Cancelled = "interop.cancelled";
    public const string TimedOut = "interop.timed_out";
    public const string QueryFailed = "interop.query_failed";
    public const string ResponseTooLarge = "interop.response_too_large";
    public const string CloseUnknown = "interop.close_unknown";
}

/// <summary>Untrusted wire input. Never log/record this object or its Token.</summary>
public sealed class InteropRequest
{
    public int Version { get; init; } = InteropProtocol.Version;
    public Guid RequestId { get; init; }
    public string Method { get; init; } = string.Empty;
    public Guid InstanceId { get; init; }
    public Guid SessionId { get; init; }
    public Guid SpaceId { get; init; }
    public string Token { get; init; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Query { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Limit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? JobId { get; init; }
    public override string ToString() => "InteropRequest [redacted]";
}

/// <summary>No paths, physical identities, grant tokens or disposable leases are exported.</summary>
public sealed record InteropContext(int ProtocolVersion, string ApplicationVersion, Guid InstanceId,
    Guid SessionId, Guid SpaceId, DateTimeOffset ExpiresAtUtc, IReadOnlyList<string> ReadCapabilities);

public sealed record InteropSearchItem(string Group, Guid Id, string DisplayName, long? MetadataVersion,
    string? MediaKind, string? Availability, string? InboxState, string? TaxonomyKind,
    int? ReferenceCount, string? EntryKind, bool DisplayNameTruncated);

public sealed record InteropSearchGroup(string Kind, string Status, IReadOnlyList<InteropSearchItem> Items,
    bool? HasMore, string? ErrorCode, bool ProjectionTruncated);

public sealed record InteropSearchResult(string Status, IReadOnlyList<InteropSearchGroup> Groups,
    string? ErrorCode, int ProjectionLimitPerGroup, bool ProjectionTruncated);

public sealed record InteropSoftwareImportRow(
    Guid? ImportOperationId,
    Guid? PackageId,
    Guid? AssetId,
    DateTimeOffset? CreatedAtUtc,
    DateTimeOffset? CommittedAtUtc,
    string ResultState,
    string? ErrorCode,
    IReadOnlyList<string> IssueCodes,
    string? RegisteredDisplayName,
    bool DisplayNameTruncated,
    bool ErrorCodeTruncated);

public sealed record InteropSoftwareImportResult(
    IReadOnlyList<InteropSoftwareImportRow> Rows,
    bool HasMore,
    int ProjectionLimit,
    bool ProjectionTruncated);

public sealed record InteropProcessingJob(
    Guid JobId,
    string State,
    int? Attempt,
    int? ProgressPercent);

public sealed record InteropProcessingJobResult(
    string Status,
    InteropProcessingJob? Job)
{
    public const string Found = "Found";
    public const string NotFound = "NotFound";
}

public sealed record InteropError(string Code, bool CleanupUnknown = false);
public sealed record InteropResponse(
    int Version,
    Guid RequestId,
    InteropContext? Context = null,
    InteropSearchResult? Search = null,
    InteropError? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    InteropSoftwareImportResult? SoftwareImports = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    InteropProcessingJobResult? ProcessingJob = null)
{
    public static InteropResponse Failure(Guid requestId, string code, bool cleanupUnknown = false) =>
        new(InteropProtocol.Version, requestId, Error: new(code, cleanupUnknown));
}

/// <summary>Stable public code only; never attach credentials or underlying exception messages.</summary>
public sealed class InteropException : Exception
{
    public InteropException(string code) : base(code) { Code = code; }
    public string Code { get; }
}

/// <summary>
/// Implemented by the current live managed Host, disabled by default. Acquire must
/// authenticate in constant time, validate the exact instance/session/space and
/// genuine retained managed lease/root/descriptor/DB identity, expiry and admission.
/// Legacy/unassigned is Unavailable. DTOs/paths/pipe ACLs do not grant access.
/// </summary>
public interface IInteropReadSessionProvider
{
    ValueTask<IInteropReadSession> AcquireAsync(InteropRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// A per-request owned use of that same Host. Context is an observation; SearchService
/// is that Host's DI service. Revocation/expiry/close cancel Lifetime; disposal must
/// really join the request before releasing its retained use. Unknown close remains
/// retained by its provider for retry, never declared drained by a timeout.
/// </summary>
public interface IInteropReadSession : IAsyncDisposable
{
    InteropContext Context { get; }
    IUnifiedSearchService SearchService { get; }
    IRecentSoftwareImportService? RecentSoftwareImports { get; }
    IPreprocessingHistoryService? ProcessingHistory { get; }
    CancellationToken Lifetime { get; }
    void EnsureActive();
}
