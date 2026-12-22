using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Search;
using Xunit;

namespace TraceFold.Media.Application.Tests.Interop;

/// <summary>Literal discovery, memory streams only. No real pipe/Host/lease/DB/native proof.</summary>
public sealed class InteropWireCodecTests
{
    private const string Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    [Fact]
    public async Task Request_roundtrip_is_one_big_endian_frame_and_never_logs_secret_in_ToString()
    {
        InteropRequest request = Request();
        using var stream = new MemoryStream();
        await InteropWireCodec.WriteRequestAsync(stream, request, CancellationToken.None);
        byte[] bytes = stream.ToArray();
        Assert.Equal(bytes.Length - 4, (int)BinaryPrimitives.ReadUInt32BigEndian(bytes));
        Assert.DoesNotContain(Token, request.ToString(), StringComparison.Ordinal);
        stream.Position = 0;
        InteropRequest read = await InteropWireCodec.ReadRequestAsync(stream, CancellationToken.None);
        Assert.Equal(request.RequestId, read.RequestId);
        Assert.Equal(request.SpaceId, read.SpaceId);
        Assert.Equal(Token, read.Token);
        Assert.Equal(stream.Length, stream.Position);
    }

    [Fact]
    public async Task Software_import_request_roundtrips_without_query()
    {
        InteropRequest original = Request();
        InteropRequest request = new()
        {
            RequestId = original.RequestId,
            InstanceId = original.InstanceId,
            SessionId = original.SessionId,
            SpaceId = original.SpaceId,
            Method = InteropProtocol.SoftwareImportsRecent,
            Token = original.Token,
            Limit = 20
        };
        using var stream = new MemoryStream();

        await InteropWireCodec.WriteRequestAsync(
            stream,
            request,
            CancellationToken.None);
        stream.Position = 0;
        InteropRequest read = await InteropWireCodec.ReadRequestAsync(
            stream,
            CancellationToken.None);

        Assert.Equal(
            InteropProtocol.SoftwareImportsRecent,
            read.Method);
        Assert.Null(read.Query);
        Assert.Equal(20, read.Limit);
        Assert.DoesNotContain(
            "\"query\"",
            Encoding.UTF8.GetString(stream.ToArray()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Processing_job_request_roundtrips_one_exact_job_id_only()
    {
        InteropRequest original = Request();
        InteropRequest request = new()
        {
            RequestId = original.RequestId,
            InstanceId = original.InstanceId,
            SessionId = original.SessionId,
            SpaceId = original.SpaceId,
            Method = InteropProtocol.ProcessingJobGet,
            Token = original.Token,
            JobId = Guid.Parse(
                "83AFC0DE-1111-4222-8333-ABCDEF123456")
        };
        using var stream = new MemoryStream();

        await InteropWireCodec.WriteRequestAsync(
            stream,
            request,
            CancellationToken.None);
        stream.Position = 0;
        InteropRequest read = await InteropWireCodec.ReadRequestAsync(
            stream,
            CancellationToken.None);

        Assert.Equal(InteropProtocol.ProcessingJobGet, read.Method);
        Assert.Equal(request.JobId, read.JobId);
        Assert.Null(read.Query);
        Assert.Null(read.Limit);
    }

    [Fact]
    public async Task Processing_job_request_requires_nonempty_id_and_rejects_other_business_fields()
    {
        InteropRequest original = Request();
        InteropRequest[] invalid =
        [
            new()
            {
                RequestId = original.RequestId,
                InstanceId = original.InstanceId,
                SessionId = original.SessionId,
                SpaceId = original.SpaceId,
                Method = InteropProtocol.ProcessingJobGet,
                Token = original.Token
            },
            new()
            {
                RequestId = original.RequestId,
                InstanceId = original.InstanceId,
                SessionId = original.SessionId,
                SpaceId = original.SpaceId,
                Method = InteropProtocol.ProcessingJobGet,
                Token = original.Token,
                JobId = Guid.Empty
            },
            new()
            {
                RequestId = original.RequestId,
                InstanceId = original.InstanceId,
                SessionId = original.SessionId,
                SpaceId = original.SpaceId,
                Method = InteropProtocol.ProcessingJobGet,
                Token = original.Token,
                JobId = Guid.NewGuid(),
                Limit = 1
            }
        ];

        foreach (InteropRequest request in invalid)
        {
            InteropException error = Assert.Throws<InteropException>(
                () => InteropWireCodec.ValidateRequest(request));
            Assert.Equal(
                InteropErrorCode.InvalidRequest,
                error.Code);
        }
    }

    [Fact]
    public async Task Legacy_context_request_with_null_optional_fields_remains_accepted()
    {
        const string json =
            "{\"version\":1,"
            + "\"requestId\":\"11111111-1111-1111-1111-111111111111\","
            + "\"method\":\"context.get\","
            + "\"instanceId\":\"22222222-2222-2222-2222-222222222222\","
            + "\"sessionId\":\"33333333-3333-3333-3333-333333333333\","
            + "\"spaceId\":\"44444444-4444-4444-4444-444444444444\","
            + "\"token\":\"" + Token + "\","
            + "\"query\":null,\"limit\":null}";
        using var stream = Frame(json);

        InteropRequest request =
            await InteropWireCodec.ReadRequestAsync(
                stream,
                CancellationToken.None);

        Assert.Equal(InteropProtocol.ContextGet, request.Method);
        Assert.Null(request.Query);
        Assert.Null(request.Limit);
    }

    [Fact]
    public async Task Legacy_context_request_still_rejects_non_null_business_fields()
    {
        const string json =
            "{\"version\":1,"
            + "\"requestId\":\"11111111-1111-1111-1111-111111111111\","
            + "\"method\":\"context.get\","
            + "\"instanceId\":\"22222222-2222-2222-2222-222222222222\","
            + "\"sessionId\":\"33333333-3333-3333-3333-333333333333\","
            + "\"spaceId\":\"44444444-4444-4444-4444-444444444444\","
            + "\"token\":\"" + Token + "\","
            + "\"query\":\"unexpected\",\"limit\":null}";
        using var stream = Frame(json);

        InteropException error =
            await Assert.ThrowsAsync<InteropException>(() =>
                InteropWireCodec.ReadRequestAsync(
                    stream,
                    CancellationToken.None));

        Assert.Equal(InteropErrorCode.InvalidRequest, error.Code);
    }

    [Theory]
    [InlineData(0u, InteropErrorCode.InvalidRequest)]
    [InlineData(16385u, InteropErrorCode.FrameTooLarge)]
    [InlineData(uint.MaxValue, InteropErrorCode.FrameTooLarge)]
    public async Task Header_budget_is_checked_before_any_body_read(uint length, string expected)
    {
        byte[] header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, length);
        using var stream = new HeaderOnlyStream(header);
        InteropException error = await Assert.ThrowsAsync<InteropException>(() =>
            InteropWireCodec.ReadRequestAsync(stream, CancellationToken.None));
        Assert.Equal(expected, error.Code);
        Assert.Equal(1, stream.ReadCalls);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("missing")]
    [InlineData("depth")]
    [InlineData("truncated")]
    public async Task Ambiguous_or_malformed_JSON_is_a_stable_error_without_secret(string mutation)
    {
        string json = "{\"version\":1,\"requestId\":\"11111111-1111-1111-1111-111111111111\","
            + "\"instanceId\":\"22222222-2222-2222-2222-222222222222\","
            + "\"sessionId\":\"33333333-3333-3333-3333-333333333333\","
            + "\"spaceId\":\"44444444-4444-4444-4444-444444444444\","
            + "\"method\":\"context.get\",\"token\":\"" + Token + "\"}";
        json = mutation switch
        {
            "duplicate" => json.Replace("\"version\":1", "\"version\":1,\"version\":1", StringComparison.Ordinal),
            "unknown" => json[..^1] + ",\"unexpected\":true}",
            "missing" => json.Replace("\"version\":1,", "", StringComparison.Ordinal),
            "depth" => json[..^1] + ",\"unexpected\":[[[[[[[[[[]]]]]]]]]]}",
            _ => json[..^1],
        };
        using var stream = Frame(json);
        InteropException error = await Assert.ThrowsAsync<InteropException>(() =>
            InteropWireCodec.ReadRequestAsync(stream, CancellationToken.None));
        Assert.Equal(InteropErrorCode.InvalidRequest, error.Code);
        Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task Secret_is_read_from_bounded_stdin_with_explicit_EOF(string ending)
    {
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(Token + ending));
        Assert.Equal(Token, await InteropToken.ReadFromStandardInputAsync(input, CancellationToken.None));
        Assert.Equal(input.Length, input.Position);
    }

    [Fact]
    public async Task Extra_stdin_content_and_noncanonical_token_are_rejected()
    {
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(Token + "xxx"));
        InteropException error = await Assert.ThrowsAsync<InteropException>(() =>
            InteropToken.ReadFromStandardInputAsync(input, CancellationToken.None));
        Assert.Equal(InteropErrorCode.Unauthorized, error.Code);
        Assert.False(InteropToken.IsValid(Token[..^1] + "B"));
        Assert.True(InteropToken.Matches(Token, Token));
        Assert.False(InteropToken.Matches(Token, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBA"));
    }

    [Fact]
    public async Task Response_roundtrip_keeps_primary_error_and_cleanup_unknown_without_credentials()
    {
        var response = InteropResponse.Failure(Guid.Parse("11111111-1111-1111-1111-111111111111"),
            InteropErrorCode.QueryFailed, cleanupUnknown: true);
        using var stream = new MemoryStream();
        await InteropWireCodec.WriteResponseAsync(stream, response, CancellationToken.None);
        stream.Position = 0;
        Assert.Equal(response, await InteropWireCodec.ReadResponseAsync(stream, CancellationToken.None));
        string json = Encoding.UTF8.GetString(InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
        Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Software_import_response_roundtrips_exact_public_fields()
    {
        var response = new InteropResponse(
            InteropProtocol.Version,
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            SoftwareImports: new(
                [
                    new(
                        Guid.Parse(
                            "22222222-2222-2222-2222-222222222222"),
                        Guid.Parse(
                            "33333333-3333-3333-3333-333333333333"),
                        Guid.Parse(
                            "33333333-3333-3333-3333-333333333333"),
                        new DateTimeOffset(
                            2026,
                            11,
                            25,
                            12,
                            0,
                            0,
                            TimeSpan.Zero),
                        new DateTimeOffset(
                            2026,
                            11,
                            25,
                            12,
                            1,
                            0,
                            TimeSpan.Zero),
                        "CommittedConfirmed",
                        null,
                        ["activity.software_import.invalid_created_at"],
                        "Imported package",
                        false,
                        false)
                ],
                HasMore: true,
                ProjectionLimit: 20,
                ProjectionTruncated: false));
        using var stream = new MemoryStream();

        await InteropWireCodec.WriteResponseAsync(
            stream,
            response,
            CancellationToken.None);
        stream.Position = 0;
        InteropResponse read =
            await InteropWireCodec.ReadResponseAsync(
                stream,
                CancellationToken.None);

        Assert.Equal(response.Version, read.Version);
        Assert.Equal(response.RequestId, read.RequestId);
        Assert.Null(read.Context);
        Assert.Null(read.Search);
        Assert.Null(read.Error);
        InteropSoftwareImportResult expectedImports =
            Assert.IsType<InteropSoftwareImportResult>(
                response.SoftwareImports);
        InteropSoftwareImportResult actualImports =
            Assert.IsType<InteropSoftwareImportResult>(
                read.SoftwareImports);
        Assert.Equal(
            expectedImports.HasMore,
            actualImports.HasMore);
        Assert.Equal(
            expectedImports.ProjectionLimit,
            actualImports.ProjectionLimit);
        Assert.Equal(
            expectedImports.ProjectionTruncated,
            actualImports.ProjectionTruncated);
        InteropSoftwareImportRow expectedRow =
            Assert.Single(expectedImports.Rows);
        InteropSoftwareImportRow actualRow =
            Assert.Single(actualImports.Rows);
        Assert.Equal(
            expectedRow.ImportOperationId,
            actualRow.ImportOperationId);
        Assert.Equal(expectedRow.PackageId, actualRow.PackageId);
        Assert.Equal(expectedRow.AssetId, actualRow.AssetId);
        Assert.Equal(
            expectedRow.CreatedAtUtc,
            actualRow.CreatedAtUtc);
        Assert.Equal(
            expectedRow.CommittedAtUtc,
            actualRow.CommittedAtUtc);
        Assert.Equal(expectedRow.ResultState, actualRow.ResultState);
        Assert.Equal(expectedRow.ErrorCode, actualRow.ErrorCode);
        Assert.Equal(expectedRow.IssueCodes, actualRow.IssueCodes);
        Assert.Equal(
            expectedRow.RegisteredDisplayName,
            actualRow.RegisteredDisplayName);
        Assert.Equal(
            expectedRow.DisplayNameTruncated,
            actualRow.DisplayNameTruncated);
        Assert.Equal(
            expectedRow.ErrorCodeTruncated,
            actualRow.ErrorCodeTruncated);
        string json = Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
        Assert.DoesNotContain("path", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("exception", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Processing_job_response_roundtrips_bounded_facts_without_paths_or_raw_details()
    {
        Guid requestId =
            Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid jobId =
            Guid.Parse("83AFC0DE-1111-4222-8333-ABCDEF123456");
        var response = new InteropResponse(
            InteropProtocol.Version,
            requestId,
            ProcessingJob: new(
                InteropProcessingJobResult.Found,
                new(
                    jobId,
                    "Failed",
                    2,
                    61)));
        using var stream = new MemoryStream();

        await InteropWireCodec.WriteResponseAsync(
            stream,
            response,
            CancellationToken.None);
        stream.Position = 0;
        InteropResponse read =
            await InteropWireCodec.ReadResponseAsync(
                stream,
                CancellationToken.None);

        InteropProcessingJobResult result =
            Assert.IsType<InteropProcessingJobResult>(
                read.ProcessingJob);
        Assert.Equal(InteropProcessingJobResult.Found, result.Status);
        InteropProcessingJob job =
            Assert.IsType<InteropProcessingJob>(result.Job);
        Assert.Equal(jobId, job.JobId);
        Assert.Equal("Failed", job.State);
        Assert.Equal(2, job.Attempt);
        Assert.Equal(61, job.ProgressPercent);
        string json = Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain("path", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "exception",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "\"displayName\"",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "\"currentStepKey\"",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "\"errorCode\"",
            json,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "\"issueCodes\"",
            json,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Legacy_v1_response_shape_remains_strictly_consumable()
    {
        Guid requestId =
            Guid.Parse("11111111-1111-1111-1111-111111111111");
        InteropContext context = Context(requestId);
        InteropResponse[] responses =
        [
            new(
                InteropProtocol.Version,
                requestId,
                Context: context),
            new(
                InteropProtocol.Version,
                requestId,
                Search: new(
                    "EmptyQuery",
                    Enum.GetValues<UnifiedSearchGroupKind>()
                        .Select(kind => new InteropSearchGroup(
                            kind.ToString(),
                            "NotRequested",
                            [],
                            null,
                            null,
                            false))
                        .ToArray(),
                    null,
                    20,
                    false)),
            InteropResponse.Failure(
                requestId,
                InteropErrorCode.QueryFailed)
        ];
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow
        };

        foreach (InteropResponse response in responses)
        {
            string json = Encoding.UTF8.GetString(
                InteropWireCodec.EncodeResponse(response));
            Assert.DoesNotContain(
                "\"softwareImports\"",
                json,
                StringComparison.Ordinal);
            LegacyResponse? legacy =
                JsonSerializer.Deserialize<LegacyResponse>(
                    json,
                    options);
            Assert.NotNull(legacy);
            Assert.Equal(2, legacy.Context?.ReadCapabilities.Count ?? 2);
        }
    }

    [Fact]
    public void Encoded_response_is_bounded_even_when_non_ASCII_names_expand_during_JSON_escape()
    {
        var groups = new[] { "Library", "Inbox", "Authors", "Series", "Tags" }.Select(kind =>
            new InteropSearchGroup(kind, "Succeeded", Enumerable.Range(0, 100).Select(index =>
                new InteropSearchItem(kind, Guid.Parse($"11111111-1111-1111-1111-{index + 1:000000000000}"),
                    new string('图', 512), null, null, null, null, null, null, null, false)).ToArray(),
                false, null, false)).ToArray();
        var response = new InteropResponse(1, Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Search: new("Completed", groups, null, 100, false));
        InteropException error = Assert.Throws<InteropException>(() => InteropWireCodec.EncodeResponse(response));
        Assert.Equal(InteropErrorCode.ResponseTooLarge, error.Code);
    }

    [Fact]
    public async Task Precancelled_reads_do_not_consume_stream_bytes()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        using var stream = Frame("{}");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InteropWireCodec.ReadRequestAsync(stream, source.Token));
        Assert.Equal(0, stream.Position);
    }

    private static InteropRequest Request() => new()
    {
        RequestId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        InstanceId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        SessionId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        SpaceId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
        Method = InteropProtocol.ContextGet, Token = Token,
    };

    private static MemoryStream Frame(string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[bytes.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)bytes.Length);
        bytes.CopyTo(frame, 4);
        return new(frame, writable: false);
    }

    private static InteropContext Context(Guid requestId) =>
        new(
            InteropProtocol.Version,
            "fixture-version",
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            new DateTimeOffset(
                2026,
                11,
                25,
                12,
                15,
                0,
                TimeSpan.Zero),
            [
                InteropProtocol.ContextGet,
                InteropProtocol.SearchQuery
            ]);

    private sealed record LegacyResponse(
        int Version,
        Guid RequestId,
        InteropContext? Context = null,
        InteropSearchResult? Search = null,
        InteropError? Error = null);

    private sealed class HeaderOnlyStream(byte[] header) : MemoryStream(header, writable: false)
    {
        public int ReadCalls { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (ReadCalls > 1) throw new InvalidOperationException("body must not be read");
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
