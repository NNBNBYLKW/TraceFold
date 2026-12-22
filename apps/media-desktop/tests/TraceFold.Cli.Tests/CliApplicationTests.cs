using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Interop;
using Xunit;

namespace TraceFold.Cli.Tests;

/// <summary>Memory streams and a recording transport; no real pipe or Host.</summary>
public sealed class CliApplicationTests
{
    [Fact]
    public async Task Context_success_writes_only_protocol_json_and_never_echoes_token()
    {
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                RequestId,
                Context: Context()),
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ContextJson],
            Input(Token + "\n"),
            output,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(1, transport.Calls);
        Assert.Equal(Token, transport.Request!.Token);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.TryGetProperty("context", out _));
    }

    [Fact]
    public async Task Protocol_error_retains_stable_code_and_cleanup_unknown_without_exception_text()
    {
        var transport = new Transport
        {
            Response = InteropResponse.Failure(
                RequestId,
                InteropErrorCode.QueryFailed,
                cleanupUnknown: true),
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", SearchJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(1, exitCode);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains(InteropErrorCode.QueryFailed, json, StringComparison.Ordinal);
        Assert.Contains("\"cleanupUnknown\":true", json, StringComparison.Ordinal);
        Assert.DoesNotContain("exception", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_response_is_not_rewritten_to_success_empty_or_no_more()
    {
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                RequestId,
                Search: SearchResult()),
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", SearchJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("\"status\":\"PartiallyFailed\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"Inbox\",\"status\":\"Failed\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"Library\",\"status\":\"Succeeded\"", json, StringComparison.Ordinal);
        Assert.Contains("\"hasMore\":false", json, StringComparison.Ordinal);
        Assert.Contains("\"projectionTruncated\":true", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Software_import_success_writes_only_bounded_public_result()
    {
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                RequestId,
                SoftwareImports: new(
                    [
                        new(
                            Guid.Parse(
                                "55555555-5555-5555-5555-555555555555"),
                            Guid.Parse(
                                "66666666-6666-6666-6666-666666666666"),
                            Guid.Parse(
                                "66666666-6666-6666-6666-666666666666"),
                            new DateTimeOffset(
                                2026,
                                11,
                                25,
                                12,
                                0,
                                0,
                                TimeSpan.Zero),
                            null,
                            "NonTerminal",
                            null,
                            [],
                            "Imported package",
                            false,
                            false)
                    ],
                    HasMore: false,
                    ProjectionLimit: 20,
                    ProjectionTruncated: false))
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", SoftwareImportsJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains(
            "\"softwareImports\"",
            json,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"resultState\":\"NonTerminal\"",
            json,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            Token,
            json,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "path",
            json,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Processing_job_success_writes_only_bounded_public_result()
    {
        Guid jobId =
            Guid.Parse("83AFC0DE-1111-4222-8333-ABCDEF123456");
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                RequestId,
                ProcessingJob: new(
                    InteropProcessingJobResult.Found,
                    new(
                        jobId,
                        "Failed",
                        2,
                        61)))
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ProcessingJobJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains(
            "\"processingJob\"",
            json,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"status\":\"Found\"",
            json,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"state\":\"Failed\"",
            json,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "path",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "displayName",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "currentStepKey",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "errorCode",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "issueCodes",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Processing_job_response_must_match_the_requested_id()
    {
        InteropProcessingJobResult result = ProcessingJobResult();
        InteropProcessingJob job =
            Assert.IsType<InteropProcessingJob>(result.Job);
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                RequestId,
                ProcessingJob: result with
                {
                    Job = job with { JobId = Guid.NewGuid() }
                })
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ProcessingJobJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains(
            InteropErrorCode.InvalidRequest,
            Encoding.UTF8.GetString(output.ToArray()),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("context", "search")]
    [InlineData("search", "context")]
    [InlineData("context", "software")]
    [InlineData("software", "context")]
    [InlineData("software", "search")]
    [InlineData("search", "software")]
    [InlineData("processing", "context")]
    [InlineData("context", "processing")]
    [InlineData("processing", "search")]
    [InlineData("search", "processing")]
    [InlineData("processing", "software")]
    [InlineData("software", "processing")]
    public async Task Success_payload_must_match_the_request_method(
        string requestKind,
        string responseKind)
    {
        var transport = new Transport
        {
            Response = responseKind switch
            {
                "context" => new InteropResponse(
                    InteropProtocol.Version,
                    RequestId,
                    Context: Context()),
                "search" => new InteropResponse(
                    InteropProtocol.Version,
                    RequestId,
                    Search: SearchResult()),
                "processing" => new InteropResponse(
                    InteropProtocol.Version,
                    RequestId,
                    ProcessingJob: ProcessingJobResult()),
                _ => new InteropResponse(
                    InteropProtocol.Version,
                    RequestId,
                    SoftwareImports: new([], false, 20, false)),
            },
        };
        var output = new MemoryStream();
        string requestJson = requestKind switch
        {
            "context" => ContextJson,
            "search" => SearchJson,
            "software" => SoftwareImportsJson,
            _ => ProcessingJobJson,
        };

        int exitCode = await Application(transport).RunAsync(
            ["--request", requestJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains(
            InteropErrorCode.InvalidRequest,
            json,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Software_import_payload_cannot_satisfy_a_context_request()
    {
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                RequestId,
                SoftwareImports: new(
                    [],
                    HasMore: false,
                    ProjectionLimit: 20,
                    ProjectionTruncated: false))
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ContextJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains(
            InteropErrorCode.InvalidRequest,
            Encoding.UTF8.GetString(output.ToArray()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malicious_response_echo_is_rejected_before_stdout()
    {
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                RequestId,
                Context: Context() with { ApplicationVersion = Token }),
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ContextJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains(InteropErrorCode.Unauthorized, json, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("instance", InteropErrorCode.WrongInstance)]
    [InlineData("space", InteropErrorCode.WrongSpace)]
    [InlineData("session", InteropErrorCode.Revoked)]
    [InlineData("request", InteropErrorCode.InvalidRequest)]
    public async Task Response_binding_mismatch_is_rejected_before_stdout(
        string member,
        string expected)
    {
        InteropContext context = Context();
        Guid responseRequestId = RequestId;
        if (member == "instance")
        {
            context = context with
            {
                InstanceId =
                    Guid.Parse("99999999-9999-9999-9999-999999999999"),
            };
        }
        else if (member == "space")
        {
            context = context with
            {
                SpaceId =
                    Guid.Parse("99999999-9999-9999-9999-999999999999"),
            };
        }
        else if (member == "session")
        {
            context = context with
            {
                SessionId =
                    Guid.Parse("99999999-9999-9999-9999-999999999999"),
            };
        }
        else
        {
            responseRequestId =
                Guid.Parse("99999999-9999-9999-9999-999999999999");
        }
        var transport = new Transport
        {
            Response = new(
                InteropProtocol.Version,
                responseRequestId,
                Context: context),
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ContextJson],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains(
            expected,
            Encoding.UTF8.GetString(output.ToArray()),
            StringComparison.Ordinal);
        Assert.DoesNotContain(Token, Encoding.UTF8.GetString(output.ToArray()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Token_in_request_argument_is_rejected_without_opening_transport()
    {
        var transport = new Transport();
        var output = new MemoryStream();
        string unsafeJson = ContextJson[..^1] + ",\"token\":\"" + Token + "\"}";

        int exitCode = await Application(transport).RunAsync(
            ["--request", unsafeJson],
            new NeverReadStream(),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(0, transport.Calls);
        Assert.DoesNotContain(
            Token,
            Encoding.UTF8.GetString(output.ToArray()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Token_in_decoded_query_is_rejected_without_opening_transport()
    {
        var transport = new Transport();
        var output = new MemoryStream();
        string json = ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"search.query\",\"query\":\"" + Token + "\"",
            StringComparison.Ordinal);

        int exitCode = await Application(transport).RunAsync(
            ["--request", json],
            Input(Token),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(0, transport.Calls);
        Assert.DoesNotContain(
            Token,
            Encoding.UTF8.GetString(output.ToArray()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stdin_token_requires_exact_bounded_ending()
    {
        var transport = new Transport();
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ContextJson],
            Input(Token + "x"),
            output,
            CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(0, transport.Calls);
        Assert.Contains(
            InteropErrorCode.Unauthorized,
            Encoding.UTF8.GetString(output.ToArray()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelled_transport_maps_to_stable_cancelled_code()
    {
        using var cancellation = new CancellationTokenSource();
        var transport = new Transport
        {
            CancellationToTrigger = cancellation,
        };
        var output = new MemoryStream();

        int exitCode = await Application(transport).RunAsync(
            ["--request", ContextJson],
            Input(Token),
            output,
            cancellation.Token);

        Assert.Equal(2, exitCode);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains(InteropErrorCode.Cancelled, json, StringComparison.Ordinal);
        Assert.DoesNotContain("must-not-leak", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Blocked_error_output_uses_cancelable_budget_and_never_echoes_token()
    {
        var transport = new Transport
        {
            Failure = new InteropException(InteropErrorCode.QueryFailed),
        };
        var output = new BlockingWriteStream();
        Task<int> run = Application(
                transport,
                TimeSpan.FromMilliseconds(25))
            .RunAsync(
                ["--request", ContextJson],
                Input(Token),
                output,
                CancellationToken.None);

        int exitCode = await run;

        Assert.True(run.IsCompletedSuccessfully);
        Assert.Equal(2, exitCode);
        Assert.Equal(1, output.WriteCalls);
        Assert.True(output.ObservedToken.CanBeCanceled);
        Assert.True(output.ObservedToken.IsCancellationRequested);
        Assert.NotEmpty(output.AttemptedBytes);
        Assert.DoesNotContain(
            Token,
            Encoding.UTF8.GetString(output.AttemptedBytes),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Blocked_flush_after_one_error_json_does_not_write_a_second_json()
    {
        var transport = new Transport
        {
            Failure = new InteropException(InteropErrorCode.QueryFailed),
        };
        var output = new BlockingFlushStream();
        Task<int> run = Application(
                transport,
                TimeSpan.FromMilliseconds(25))
            .RunAsync(
                ["--request", ContextJson],
                Input(Token),
                output,
                CancellationToken.None);

        int exitCode = await run;

        Assert.True(run.IsCompletedSuccessfully);
        Assert.Equal(2, exitCode);
        Assert.Equal(1, output.WriteCalls);
        Assert.True(output.FlushToken.CanBeCanceled);
        Assert.True(output.FlushToken.IsCancellationRequested);
        string json = Encoding.UTF8.GetString(output.ToArray());
        Assert.Equal(1, json.Split("\"version\":", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
    }

    private static CliApplication Application(
        Transport transport,
        TimeSpan? outputTimeout = null) =>
        new(transport, outputTimeout);
    private static MemoryStream Input(string value) =>
        new(Encoding.ASCII.GetBytes(value), writable: false);

    private static InteropContext Context() => new(
        InteropProtocol.Version,
        "fixture-version",
        InstanceId,
        SessionId,
        SpaceId,
        new DateTimeOffset(2026, 10, 30, 12, 15, 0, TimeSpan.Zero),
        [InteropProtocol.ContextGet, InteropProtocol.SearchQuery]);

    private static InteropSearchResult SearchResult()
    {
        InteropSearchItem item = new(
            "Library",
            Guid.Parse("55555555-5555-5555-5555-555555555555"),
            "first",
            MetadataVersion: 3,
            MediaKind: "Image",
            Availability: "Available",
            InboxState: null,
            TaxonomyKind: null,
            ReferenceCount: 1,
            EntryKind: null,
            DisplayNameTruncated: false);
        InteropSearchGroup[] groups =
        [
            new("Library", "Succeeded", [item], false, null, true),
            new("Inbox", "Failed", [], null, "inbox.failed", false),
            new("Authors", "NotRequested", [], null, null, false),
            new("Series", "NotRequested", [], null, null, false),
            new("Tags", "Succeeded", [], true, null, false),
        ];
        return new(
            "PartiallyFailed",
            groups,
            "library.failed",
            ProjectionLimitPerGroup: 20,
            ProjectionTruncated: true);
    }

    private static InteropProcessingJobResult ProcessingJobResult() =>
        new(
            InteropProcessingJobResult.Found,
            new(
                Guid.Parse(
                    "83AFC0DE-1111-4222-8333-ABCDEF123456"),
                "Failed",
                2,
                61));

    private sealed class Transport : IReadOnlyIpcClient
    {
        public InteropResponse Response { get; init; } = new(
            InteropProtocol.Version,
            RequestId,
            Context: Context());
        public Exception? Failure { get; init; }
        public CancellationTokenSource? CancellationToTrigger { get; init; }
        public int Calls { get; private set; }
        public InteropRequest? Request { get; private set; }

        public Task<InteropResponse> SendAsync(
            InteropRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            if (Failure is not null) throw Failure;
            if (CancellationToTrigger is not null)
            {
                CancellationToTrigger.Cancel();
                throw new OperationCanceledException("must-not-leak");
            }
            return Task.FromResult(Response);
        }
    }

    private sealed class NeverReadStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("stdin must not be read");
    }

    private sealed class BlockingWriteStream : MemoryStream
    {
        public int WriteCalls { get; private set; }
        public CancellationToken ObservedToken { get; private set; }
        public byte[] AttemptedBytes { get; private set; } = [];

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            WriteCalls++;
            ObservedToken = cancellationToken;
            AttemptedBytes = buffer.ToArray();
            return new ValueTask(
                Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken));
        }

        public override Task FlushAsync(
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class BlockingFlushStream : MemoryStream
    {
        public int WriteCalls { get; private set; }
        public CancellationToken FlushToken { get; private set; }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            WriteCalls++;
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override Task FlushAsync(
            CancellationToken cancellationToken)
        {
            FlushToken = cancellationToken;
            return Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);
        }
    }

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
    private static readonly string SearchJson =
        ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"search.query\",\"query\":\"needle\",\"limit\":20",
            StringComparison.Ordinal);
    private static readonly string SoftwareImportsJson =
        ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"softwareImports.recent\",\"limit\":20",
            StringComparison.Ordinal);
    private static readonly string ProcessingJobJson =
        ContextJson.Replace(
            "\"method\":\"context.get\"",
            "\"method\":\"processingJobs.get\","
            + "\"jobId\":\"83afc0de-1111-4222-8333-abcdef123456\"",
            StringComparison.Ordinal);
}
