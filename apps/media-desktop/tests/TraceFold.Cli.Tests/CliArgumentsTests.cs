using TraceFold.Media.Application.Interop;
using Xunit;

namespace TraceFold.Cli.Tests;

/// <summary>Pure JSON/argv parsing. No stdin, named pipe, Host, or database.</summary>
public sealed class CliArgumentsTests
{
    [Fact]
    public void Context_request_binds_exact_nonsecret_wire_fields()
    {
        ParsedRequest parsed = CliArguments.Parse(
            ["--request", ContextJson],
            out string raw);

        Assert.Equal(ContextJson, raw);
        Assert.Equal(InteropProtocol.ContextGet, parsed.Method);
        Assert.Equal(RequestId, parsed.RequestId);
        Assert.Equal(InstanceId, parsed.InstanceId);
        Assert.Equal(SessionId, parsed.SessionId);
        Assert.Equal(SpaceId, parsed.SpaceId);
        Assert.Null(parsed.Query);
        Assert.Null(parsed.Limit);
        Assert.Null(parsed.JobId);

        InteropRequest request = parsed.WithToken(Token);
        Assert.Equal(Token, request.Token);
        InteropWireCodec.ValidateRequest(request);
    }

    [Fact]
    public void Search_request_preserves_empty_query_and_optional_limit()
    {
        string json = ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"search.query\",\"query\":\"\",\"limit\":100",
            StringComparison.Ordinal);

        ParsedRequest parsed = CliArguments.Parse(["--request", json], out _);

        Assert.Equal(InteropProtocol.SearchQuery, parsed.Method);
        Assert.Equal(string.Empty, parsed.Query);
        Assert.Equal(100, parsed.Limit);
    }

    [Fact]
    public void Software_import_request_is_query_free_and_limited_to_twenty()
    {
        string json = SoftwareImportsJson(20);

        ParsedRequest parsed = CliArguments.Parse(
            ["--request", json],
            out _);

        Assert.Equal(
            InteropProtocol.SoftwareImportsRecent,
            parsed.Method);
        Assert.Null(parsed.Query);
        Assert.Equal(20, parsed.Limit);
        InteropWireCodec.ValidateRequest(parsed.WithToken(Token));
    }

    [Fact]
    public void Processing_job_request_binds_one_exact_nonsecret_job_id()
    {
        Guid jobId =
            Guid.Parse("83AFC0DE-1111-4222-8333-ABCDEF123456");
        string json = ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"processingJobs.get\",\"jobId\":\""
            + jobId.ToString("D")
            + "\"",
            StringComparison.Ordinal);

        ParsedRequest parsed = CliArguments.Parse(
            ["--request", json],
            out _);

        Assert.Equal(InteropProtocol.ProcessingJobGet, parsed.Method);
        Assert.Equal(jobId, parsed.JobId);
        Assert.Null(parsed.Query);
        Assert.Null(parsed.Limit);
        InteropWireCodec.ValidateRequest(parsed.WithToken(Token));
    }

    [Theory]
    [InlineData("token")]
    [InlineData("endpoint")]
    [InlineData("query")]
    [InlineData("limit")]
    [InlineData("jobId")]
    [InlineData("query-null")]
    [InlineData("limit-null")]
    public void Context_rejects_secret_and_search_only_members(string member)
    {
        string json = member switch
        {
            "token" => ContextJson[..^1] + ",\"token\":\"" + Token + "\"}",
            "endpoint" => ContextJson[..^1] + ",\"endpoint\":\"pipe\"}",
            "query" => ContextJson[..^1] + ",\"query\":\"text\"}",
            "limit" => ContextJson[..^1] + ",\"limit\":1}",
            "jobId" =>
                ContextJson[..^1]
                + ",\"jobId\":\"83afc0de-1111-4222-8333-abcdef123456\"}",
            "query-null" => ContextJson[..^1] + ",\"query\":null}",
            _ => ContextJson[..^1] + ",\"limit\":null}",
        };

        AssertRejected(
            () => CliArguments.Parse(["--request", json], out _),
            InteropErrorCode.InvalidRequest);
    }

    [Fact]
    public void Duplicate_unknown_missing_and_invalid_guid_are_rejected()
    {
        AssertRejected(
            () => CliArguments.Parse(
                ["--request", ContextJson.Replace(
                    "\"version\":1",
                    "\"version\":1,\"version\":1",
                    StringComparison.Ordinal)],
                out _),
            InteropErrorCode.InvalidRequest);
        AssertRejected(
            () => CliArguments.Parse(
                ["--request", ContextJson[..^1] + ",\"extra\":true}"],
                out _),
            InteropErrorCode.InvalidRequest);
        AssertRejected(
            () => CliArguments.Parse(
                ["--request", ContextJson.Replace(
                    "\"version\":1,",
                    string.Empty,
                    StringComparison.Ordinal)],
                out _),
            InteropErrorCode.InvalidRequest);
        AssertRejected(
            () => CliArguments.Parse(
                ["--request", ContextJson.Replace(
                    RequestId.ToString("D"),
                    Guid.Empty.ToString("D"),
                    StringComparison.Ordinal)],
                out _),
            InteropErrorCode.InvalidRequest);
    }

    [Theory]
    [InlineData("unsupported", InteropErrorCode.UnsupportedMethod)]
    [InlineData("version", InteropErrorCode.UnsupportedVersion)]
    [InlineData("limit0", InteropErrorCode.InvalidRequest)]
    [InlineData("limit101", InteropErrorCode.InvalidRequest)]
    [InlineData("software-limit0", InteropErrorCode.InvalidRequest)]
    [InlineData("software-limit21", InteropErrorCode.InvalidRequest)]
    [InlineData("software-query", InteropErrorCode.InvalidRequest)]
    [InlineData("processing-missing", InteropErrorCode.InvalidRequest)]
    [InlineData("processing-empty", InteropErrorCode.InvalidRequest)]
    [InlineData("processing-query", InteropErrorCode.InvalidRequest)]
    [InlineData("processing-limit", InteropErrorCode.InvalidRequest)]
    [InlineData("query257", InteropErrorCode.InvalidRequest)]
    public void Method_query_and_limit_are_bounded(
        string fault,
        string expected)
    {
        string json = fault switch
        {
            "unsupported" => ContextJson.Replace(
                "context.get",
                "host.open",
                StringComparison.Ordinal),
            "version" => ContextJson.Replace(
                "\"version\":1",
                "\"version\":2",
                StringComparison.Ordinal),
            "limit0" => SearchJson("x", 0),
            "limit101" => SearchJson("x", 101),
            "software-limit0" => SoftwareImportsJson(0),
            "software-limit21" => SoftwareImportsJson(21),
            "software-query" => SoftwareImportsJson(20, query: "x"),
            "processing-missing" => ProcessingJobJson(
                includeJobId: false),
            "processing-empty" => ProcessingJobJson(
                jobId: Guid.Empty),
            "processing-query" => ProcessingJobJson(
                query: "x"),
            "processing-limit" => ProcessingJobJson(limit: 1),
            _ => SearchJson(new string('x', 257), 1),
        };

        AssertRejected(
            () => CliArguments.Parse(["--request", json], out _),
            expected);
    }

    [Fact]
    public void Invalid_argument_shape_never_falls_back_to_another_input()
    {
        foreach (string[] arguments in new[]
                 {
                     Array.Empty<string>(),
                     new[] { "--request" },
                     new[] { "--request", " " },
                     new[] { "--request", "{}", "extra" },
                 })
        {
            AssertRejected(
                () => CliArguments.Parse(arguments, out _),
                InteropErrorCode.InvalidRequest);
        }
    }

    private static void AssertRejected(
        Action action,
        string expectedCode)
    {
        CliUsageException error =
            Assert.Throws<CliUsageException>(action);
        Assert.Equal(expectedCode, error.Code);
        Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
    }

    private static string SearchJson(string query, int limit) =>
        ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"search.query\",\"query\":\""
            + query
            + "\",\"limit\":"
            + limit,
            StringComparison.Ordinal);

    private static string SoftwareImportsJson(
        int limit,
        string? query = null) =>
        ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"softwareImports.recent\""
            + (query is null
                ? string.Empty
                : ",\"query\":\"" + query + "\"")
            + ",\"limit\":"
            + limit,
            StringComparison.Ordinal);

    private static string ProcessingJobJson(
        bool includeJobId = true,
        Guid? jobId = null,
        string? query = null,
        int? limit = null) =>
        ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"processingJobs.get\""
            + (includeJobId
                ? ",\"jobId\":\""
                    + (jobId
                        ?? Guid.Parse(
                            "83AFC0DE-1111-4222-8333-ABCDEF123456"))
                    .ToString("D")
                    + "\""
                : string.Empty)
            + (query is null
                ? string.Empty
                : ",\"query\":\"" + query + "\"")
            + (limit is null
                ? string.Empty
                : ",\"limit\":" + limit),
            StringComparison.Ordinal);

    private static readonly Guid RequestId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid InstanceId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SessionId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid SpaceId =
        Guid.Parse("44444444-4444-4444-4444-444444444444");
    private const string Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ContextJson =
        "{\"version\":1,\"requestId\":\"11111111-1111-1111-1111-111111111111\","
        + "\"method\":\"context.get\","
        + "\"instanceId\":\"22222222-2222-2222-2222-222222222222\","
        + "\"sessionId\":\"33333333-3333-3333-3333-333333333333\","
        + "\"spaceId\":\"44444444-4444-4444-4444-444444444444\"}";
}
