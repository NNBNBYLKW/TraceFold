using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Interop;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Interop;

public sealed class ReadOnlyIpcProviderTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Context_request_uses_the_same_bound_host_identity()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        string token = harness.ConnectionToken();

        InteropResponse response = await harness.InvokeAsync(
            harness.ContextRequest(token));

        Assert.Null(response.Error);
        InteropContext context = Assert.IsType<InteropContext>(
            response.Context);
        Assert.Equal(
            harness.Target.Identity.InstanceId,
            context.InstanceId);
        Assert.Equal(
            harness.Target.Identity.SessionId,
            context.SessionId);
        Assert.Equal(
            harness.Target.Space!.SpaceId.Value,
            context.SpaceId);
        FakeListener listener = Assert.IsType<FakeListener>(
            harness.Listeners.Listener);
        Assert.Equal(
            InteropProtocol.Endpoint(harness.Target.Identity.InstanceId),
            listener.Endpoint);
        Assert.Equal(1, listener.StartCount);
        Assert.Equal(0, harness.Search.Calls);
        Assert.Equal(2, harness.HostUses.CreatedCount);
        Assert.Equal(2, harness.HostUses.ClosedCount);
        Assert.True(harness.HostUses.LastUse!.CloseConfirmed);
    }

    [Fact]
    public async Task Search_calls_the_host_service_and_keeps_hasmore_and_failures()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        string token = harness.ConnectionToken();
        harness.Search.OnSubmit = () =>
            Assert.Equal(
                1,
                harness.HostUses.CreatedCount
                    - harness.HostUses.ClosedCount);

        InteropResponse response = await harness.InvokeAsync(
            harness.SearchRequest(token, limit: 1));

        Assert.Null(response.Error);
        InteropSearchResult search = Assert.IsType<InteropSearchResult>(
            response.Search);
        Assert.Equal(1, harness.Search.Calls);
        Assert.Equal(1, search.ProjectionLimitPerGroup);
        InteropSearchGroup library = search.Groups.Single(
            group => group.Kind == "Library");
        Assert.True(library.HasMore == true);
        Assert.True(library.ProjectionTruncated);
        Assert.Single(library.Items);
        InteropSearchGroup inbox = search.Groups.Single(
            group => group.Kind == "Inbox");
        Assert.Equal("Failed", inbox.Status);
        Assert.Null(inbox.HasMore);
        Assert.Empty(inbox.Items);
        Assert.Equal(UnifiedSearchErrorCode.InboxFailed, inbox.ErrorCode);
        Assert.Equal(2, harness.HostUses.CreatedCount);
        Assert.Equal(2, harness.HostUses.ClosedCount);
    }

    [Fact]
    public async Task Processing_job_lookup_uses_the_same_host_service_and_closes_exact_use()
    {
        Guid jobId =
            Guid.Parse("83AFC0DE-1111-4222-8333-ABCDEF123456");
        DateTimeOffset queued =
            new(2026, 10, 30, 12, 59, 0, TimeSpan.Zero);
        var history = new FakeProcessingHistoryService
        {
            Row = new(
                jobId,
                jobId.ToString("D").ToUpperInvariant(),
                Guid.Parse(
                    "44444444-4444-4444-4444-444444444444"),
                "private-media.mp4",
                PreprocessingHistoryState.Running,
                1,
                "extract_audio",
                45,
                null,
                null,
                "2026-10-30 12:59:00+00:00",
                queued.UtcTicks,
                queued,
                queued.AddSeconds(1),
                null,
                null,
                [])
        };
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed(
                processingHistory: history);
        await harness.EnableAsync();

        InteropResponse response = await harness.InvokeAsync(
            harness.ProcessingJobRequest(
                harness.ConnectionToken(),
                jobId));

        Assert.Null(response.Error);
        Assert.Equal(1, history.Calls);
        Assert.Equal(jobId, history.RequestedJobId);
        InteropProcessingJobResult result =
            Assert.IsType<InteropProcessingJobResult>(
                response.ProcessingJob);
        Assert.Equal(InteropProcessingJobResult.Found, result.Status);
        Assert.Equal("Running", result.Job?.State);
        string json = System.Text.Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(
            "private-media.mp4",
            json,
            StringComparison.Ordinal);
        Assert.Equal(2, harness.HostUses.CreatedCount);
        Assert.Equal(2, harness.HostUses.ClosedCount);
    }

    [Fact]
    public async Task Wrong_instance_and_space_are_rejected_before_a_session()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        string token = harness.ConnectionToken();
        InteropRequest wrongInstance = harness.ContextRequest(token);
        wrongInstance = new InteropRequest
        {
            Version = wrongInstance.Version,
            RequestId = wrongInstance.RequestId,
            Method = wrongInstance.Method,
            InstanceId = Guid.NewGuid(),
            SessionId = wrongInstance.SessionId,
            SpaceId = wrongInstance.SpaceId,
            Token = wrongInstance.Token
        };
        InteropResponse instanceResponse =
            await harness.InvokeAsync(wrongInstance);
        Assert.Equal(
            InteropErrorCode.WrongInstance,
            instanceResponse.Error?.Code);

        InteropRequest wrongSpace = harness.ContextRequest(token);
        wrongSpace = new InteropRequest
        {
            Version = wrongSpace.Version,
            RequestId = wrongSpace.RequestId,
            Method = wrongSpace.Method,
            InstanceId = wrongSpace.InstanceId,
            SessionId = wrongSpace.SessionId,
            SpaceId = Guid.NewGuid(),
            Token = wrongSpace.Token
        };
        InteropResponse spaceResponse = await harness.InvokeAsync(wrongSpace);
        Assert.Equal(InteropErrorCode.WrongSpace, spaceResponse.Error?.Code);
    }

    [Fact]
    public async Task Wrong_token_is_rejected_without_an_echo()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        string token = harness.ConnectionToken();
        InteropRequest request = harness.ContextRequest(InteropToken.Create());

        InteropResponse response = await harness.InvokeAsync(request);

        Assert.Equal(InteropErrorCode.Unauthorized, response.Error?.Code);
        string responseJson = System.Text.Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(token, responseJson, StringComparison.Ordinal);
        Assert.DoesNotContain(
            request.Token,
            responseJson,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provider_session_exposes_the_same_host_search_instance()
    {
        var recent = new FakeRecentSoftwareImportService();
        var processingHistory =
            new FakeProcessingHistoryService();
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed(
                recentImports: recent,
                processingHistory: processingHistory);
        await harness.EnableAsync();
        InteropRequest request = harness.ContextRequest(
            harness.ConnectionToken());

        IInteropReadSession session = await harness.Service.AcquireAsync(
            request,
            CancellationToken.None);
        Assert.Same(harness.Search, session.SearchService);
        Assert.Same(recent, session.RecentSoftwareImports);
        Assert.Same(
            processingHistory,
            session.ProcessingHistory);
        Assert.Equal(
            [
                InteropProtocol.ContextGet,
                InteropProtocol.SearchQuery
            ],
            session.Context.ReadCapabilities);
        Assert.Equal(
            request.InstanceId,
            session.Context.InstanceId);
        Assert.Equal(request.SessionId, session.Context.SessionId);
        Assert.Equal(request.SpaceId, session.Context.SpaceId);

        await session.DisposeAsync();
        ReadOnlyIpcActionState stopped =
            await harness.Service.DisableAsync(CancellationToken.None);
        Assert.True(stopped.Succeeded);
    }

    [Fact]
    public async Task Software_imports_use_the_same_host_service_and_never_return_paths()
    {
        var recent = new FakeRecentSoftwareImportService
        {
            Snapshot = new(
                [
                    new(
                        Guid.NewGuid().ToString("D"),
                        Guid.Parse(
                            "11111111-2222-3333-4444-555555555555"),
                        Guid.Parse(
                            "11111111-2222-3333-4444-555555555555"),
                        Now,
                        Now.AddMinutes(1),
                        SoftwareImportState.Committed,
                        SoftwareImportCommitKnowledge.Confirmed,
                        RecentSoftwareImportResultState
                            .CommittedConfirmed,
                        null,
                        [],
                        "S1-Directory-Keep",
                        Guid.Parse(
                            "11111111-2222-3333-4444-555555555555"))
                ],
                HasMore: false)
        };
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed(
                recentImports: recent);
        await harness.EnableAsync();
        string token = harness.ConnectionToken();

        InteropResponse response = await harness.InvokeAsync(
            harness.SoftwareImportsRequest(token, limit: 1));

        Assert.Null(response.Error);
        InteropSoftwareImportResult result =
            Assert.IsType<InteropSoftwareImportResult>(
                response.SoftwareImports);
        InteropSoftwareImportRow row = Assert.Single(result.Rows);
        Assert.Equal(
            "CommittedConfirmed",
            row.ResultState);
        Assert.Equal("S1-Directory-Keep", row.RegisteredDisplayName);
        Assert.Equal(1, recent.Calls);
        string json = System.Text.Encoding.UTF8.GetString(
            InteropWireCodec.EncodeResponse(response));
        Assert.DoesNotContain(token, json, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "path",
            json,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Software_imports_wrong_space_and_revocation_do_not_call_the_service()
    {
        var recent = new FakeRecentSoftwareImportService();
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed(
                recentImports: recent);
        await harness.EnableAsync();
        string token = harness.ConnectionToken();
        InteropRequest wrongSpace =
            harness.SoftwareImportsRequest(token);
        wrongSpace = new InteropRequest
        {
            Version = wrongSpace.Version,
            RequestId = wrongSpace.RequestId,
            Method = wrongSpace.Method,
            InstanceId = wrongSpace.InstanceId,
            SessionId = wrongSpace.SessionId,
            SpaceId = Guid.NewGuid(),
            Token = wrongSpace.Token,
            Limit = wrongSpace.Limit
        };

        InteropResponse wrong = await harness.InvokeAsync(wrongSpace);

        Assert.Equal(
            InteropErrorCode.WrongSpace,
            wrong.Error?.Code);
        Assert.Equal(0, recent.Calls);
        ReadOnlyIpcActionState revoked =
            await harness.Service.DisableAsync(
                CancellationToken.None);
        Assert.True(revoked.Succeeded);
        InteropException afterRevoke =
            await Assert.ThrowsAsync<InteropException>(
                async () => await harness.Service.AcquireAsync(
                    harness.SoftwareImportsRequest(token),
                    CancellationToken.None));
        Assert.Contains(
            afterRevoke.Code,
            new[]
            {
                InteropErrorCode.Revoked,
                InteropErrorCode.Unavailable,
                InteropErrorCode.Closing
            });
        Assert.Equal(0, recent.Calls);
    }

    [Fact]
    public async Task Software_imports_no_rows_are_a_successful_empty_result()
    {
        var recent = new FakeRecentSoftwareImportService();
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed(
                recentImports: recent);
        await harness.EnableAsync();

        InteropResponse response = await harness.InvokeAsync(
            harness.SoftwareImportsRequest(
                harness.ConnectionToken()));

        Assert.Null(response.Error);
        InteropSoftwareImportResult result =
            Assert.IsType<InteropSoftwareImportResult>(
                response.SoftwareImports);
        Assert.Empty(result.Rows);
        Assert.False(result.HasMore);
        Assert.False(result.ProjectionTruncated);
        Assert.Equal(1, recent.Calls);
    }

    [Fact]
    public async Task Revocation_during_software_imports_cancels_the_read()
    {
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var recent = new FakeRecentSoftwareImportService
        {
            OnRead = async cancellationToken =>
            {
                entered.TrySetResult();
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);
                return new([], false);
            }
        };
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed(
                recentImports: recent);
        await harness.EnableAsync();

        Task<InteropResponse> request = harness.InvokeAsync(
            harness.SoftwareImportsRequest(
                harness.ConnectionToken()));
        await entered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Task<ReadOnlyIpcActionState> revoke =
            harness.Service.DisableAsync(CancellationToken.None);
        InteropResponse response = await request;
        ReadOnlyIpcActionState revoked = await revoke;

        Assert.Equal(InteropErrorCode.Revoked, response.Error?.Code);
        Assert.Null(response.SoftwareImports);
        Assert.True(revoked.Succeeded);
        Assert.Equal(1, recent.Calls);
        Assert.True(recent.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Legacy_space_is_explicitly_unavailable()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Legacy();

        ReadOnlyIpcEnableResult result =
            await harness.Service.EnableAsync(CancellationToken.None);

        Assert.Equal(ReadOnlyIpcEnableState.Unavailable, result.State);
        Assert.Equal(InteropErrorCode.Unavailable, result.ErrorCode);
        Assert.Null(harness.Listeners.Listener);
        Assert.Equal(
            ReadOnlyIpcAvailability.LegacyUnavailable,
            harness.Service.Status.Availability);
    }

    [Fact]
    public async Task Host_not_started_cannot_be_enabled()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed(markReady: false);

        ReadOnlyIpcEnableResult result =
            await harness.Service.EnableAsync(CancellationToken.None);

        Assert.Equal(ReadOnlyIpcEnableState.Unavailable, result.State);
        Assert.Equal(
            ReadOnlyIpcAvailability.HostNotReady,
            harness.Service.Status.Availability);
        Assert.Equal(0, harness.HostUses.CreatedCount);
        Assert.Null(harness.Listeners.Listener);

        harness.Service.MarkHostReady();
        await harness.EnableAsync();
        Assert.True(harness.Service.Status.Enabled);
        Assert.Equal(1, harness.HostUses.CreatedCount);
        Assert.Equal(1, harness.HostUses.ClosedCount);
        Assert.NotNull(harness.Listeners.Listener);
    }

    [Fact]
    public async Task Enable_requires_confirmed_host_use_close()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        harness.HostUses.CloseFailuresRemaining = 1;
        harness.HostUses.ResolveFailedCloseOnRetry = true;

        ReadOnlyIpcEnableResult failed =
            await harness.Service.EnableAsync(CancellationToken.None);

        Assert.Equal(ReadOnlyIpcEnableState.Failed, failed.State);
        Assert.Equal(InteropErrorCode.CloseUnknown, failed.ErrorCode);
        Assert.Null(harness.Listeners.Listener);
        Assert.Equal(1, harness.HostUses.CreatedCount);
        Assert.Equal(0, harness.HostUses.ClosedCount);

        Assert.True(await harness.Service.CloseForShutdownAsync(
            CancellationToken.None));
        Assert.Equal(1, harness.HostUses.ClosedCount);
    }

    [Fact]
    public async Task Request_rejects_a_changed_private_host_binding()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        InteropReadHostBinding changed = harness.HostUses.Binding with
        {
            SpaceId = new SpaceId(Guid.NewGuid())
        };
        harness.HostUses.NextBindingOverride = changed;

        InteropResponse response = await harness.InvokeAsync(
            harness.ContextRequest(harness.ConnectionToken()));

        Assert.Equal(InteropErrorCode.Unavailable, response.Error?.Code);
        Assert.Equal(2, harness.HostUses.CreatedCount);
        Assert.Equal(2, harness.HostUses.ClosedCount);
        Assert.True(harness.HostUses.LastUse!.CloseConfirmed);
    }

    [Fact]
    public async Task Revoke_cancels_and_waits_for_the_exact_active_session()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        InteropRequest request = harness.ContextRequest(
            harness.ConnectionToken());
        IInteropReadSession session = await harness.Service.AcquireAsync(
            request,
            CancellationToken.None);

        Task<ReadOnlyIpcActionState> revoke =
            harness.Service.DisableAsync(CancellationToken.None);
        await Task.Delay(
            25,
            TestContext.Current.CancellationToken);
        Assert.False(revoke.IsCompleted);
        Assert.True(session.Lifetime.IsCancellationRequested);

        await session.DisposeAsync();
        ReadOnlyIpcActionState result = await revoke;
        Assert.True(result.Succeeded);
        Assert.False(harness.Service.Status.Enabled);
        FakeListener listener = Assert.IsType<FakeListener>(
            harness.Listeners.Listener);
        Assert.Equal(1, listener.StopCount);
    }

    [Fact]
    public async Task Expiry_rejects_the_old_token_and_close_is_terminal()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        string expiredToken = harness.ConnectionToken();
        harness.Advance(InteropProtocol.MaximumGrantLifetime);

        InteropResponse expired = await harness.InvokeAsync(
            harness.ContextRequest(expiredToken));
        Assert.Equal(InteropErrorCode.Expired, expired.Error?.Code);

        Assert.True(await harness.Service.CloseForShutdownAsync(
            CancellationToken.None));
        ReadOnlyIpcEnableResult afterClose =
            await harness.Service.EnableAsync(CancellationToken.None);
        Assert.Equal(ReadOnlyIpcEnableState.Unavailable, afterClose.State);
        Assert.Equal(InteropErrorCode.Closing, afterClose.ErrorCode);
        InteropException oldToken = await Assert.ThrowsAsync<InteropException>(
            async () => await harness.Service.AcquireAsync(
                harness.ContextRequest(expiredToken),
                CancellationToken.None));
        Assert.Equal(InteropErrorCode.Closing, oldToken.Code);
    }

    [Fact]
    public async Task Failed_dispose_keeps_the_same_service_retryable()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        FakeListener listener = Assert.IsType<FakeListener>(
            harness.Listeners.Listener);
        listener.StopFailuresRemaining = 2;

        InteropException failure =
            await Assert.ThrowsAsync<InteropException>(
                async () => await harness.Service.DisposeAsync());
        Assert.Equal(InteropErrorCode.CloseUnknown, failure.Code);
        Assert.Equal(2, listener.StopCount);

        listener.StopFailuresRemaining = 0;
        bool retry =
            await harness.Service.CloseForShutdownAsync(
                CancellationToken.None);
        Assert.True(retry);
        Assert.Equal(3, listener.StopCount);
    }

    [Fact]
    public async Task Concurrent_dispose_calls_join_the_same_attempt()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        FakeListener listener = Assert.IsType<FakeListener>(
            harness.Listeners.Listener);
        var stopGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        listener.StopGate = stopGate;

        ValueTask first = harness.Service.DisposeAsync();
        ValueTask second = harness.Service.DisposeAsync();
        await Task.Delay(
            25,
            TestContext.Current.CancellationToken);
        Assert.Equal(1, listener.StopCount);

        stopGate.SetResult();
        await first;
        await second;
        Assert.Equal(1, listener.StopCount);
    }

    [Fact]
    public async Task Request_close_unknown_keeps_the_same_host_use_until_retry()
    {
        await using ReadOnlyIpcTestHarness harness =
            ReadOnlyIpcTestHarness.Managed();
        await harness.EnableAsync();
        harness.HostUses.CloseFailuresRemaining = 1;

        InteropResponse first = await harness.InvokeAsync(
            harness.ContextRequest(harness.ConnectionToken()));

        Assert.Equal(InteropErrorCode.CloseUnknown, first.Error?.Code);
        FakeInteropReadHostUse failed =
            Assert.IsType<FakeInteropReadHostUse>(
                harness.HostUses.LastUse);
        Assert.False(failed.CloseConfirmed);
        Assert.Equal(2, harness.HostUses.CreatedCount);
        Assert.Equal(1, harness.HostUses.ClosedCount);

        ReadOnlyIpcActionState blocked =
            await harness.Service.DisableAsync(CancellationToken.None);
        Assert.False(blocked.Succeeded);
        Assert.Same(failed, harness.HostUses.LastUse);

        harness.HostUses.ResolveFailedCloseOnRetry = true;
        ReadOnlyIpcActionState retry =
            await harness.Service.DisableAsync(CancellationToken.None);
        Assert.True(retry.Succeeded);
        Assert.True(failed.CloseConfirmed);
        Assert.Equal(2, harness.HostUses.CreatedCount);
        Assert.Equal(2, harness.HostUses.ClosedCount);
    }
}
