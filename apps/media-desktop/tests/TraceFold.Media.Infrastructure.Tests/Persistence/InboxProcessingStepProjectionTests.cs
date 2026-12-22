using TraceFold.Media.Application.Intake;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

public sealed class InboxProcessingStepProjectionTests
{
    [Theory]
    [InlineData("merge")]
    [InlineData("unmapped_future_step_key")]
    [InlineData(null)]
    public async Task Details_project_current_step_key_verbatim(string? currentStepKey)
    {
        await using TestMediaDatabase database = await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid itemId = await database.SeedInboxItemAsync(
            InboxItemState.Processing,
            metadataVersion: 1,
            mediaKind: MediaKind.Video);
        await InsertProcessingJobAsync(database, itemId, currentStepKey);
        var store = new EfInboxQueryStore(database.CreateContextFactory());

        InboxDetailsDto details = (await store.GetDetailsAsync(
            itemId,
            TestContext.Current.CancellationToken))!;

        Assert.Equal(currentStepKey, details.Processing!.StepKey);
        Assert.Equal(
            currentStepKey == "merge" ? "合并音视频" : "正在处理",
            details.Processing.StepText);
        Assert.Equal(ProcessingJobStatus.Running, details.Processing.Status);
        Assert.Equal(63, details.Processing.ProgressPercent);
    }

    [Fact]
    public void Legacy_constructor_defaults_step_key_to_null()
    {
        var summary = new ProcessingSummaryDto(
            Guid.NewGuid(),
            ProcessingJobStatus.Running,
            "processor",
            "正在处理",
            25,
            null,
            false);

        Assert.Null(summary.StepKey);
    }

    private static Task InsertProcessingJobAsync(
        TestMediaDatabase database,
        Guid itemId,
        string? currentStepKey)
    {
        Guid planId = Guid.NewGuid();
        Guid jobId = Guid.NewGuid();
        string item = itemId.ToString().ToUpperInvariant();
        string plan = planId.ToString().ToUpperInvariant();
        string job = jobId.ToString().ToUpperInvariant();
        string stepKey = currentStepKey is null
            ? "NULL"
            : $"'{currentStepKey}'";
        const string now = "2026-10-25T00:00:00+00:00";
        return database.ExecuteSqlAsync(
            $"""
            INSERT INTO processing_plans
                (id, inbox_item_id, processor_key, processor_version,
                 processor_display_name, capability, output_filename,
                 work_directory_relative_path, step_keys_json, created_at_utc)
            VALUES
                ('{plan}', '{item}', 'mp4_m4a_merge', '1', '合并视频和音频',
                 'mp4_m4a_merge', 'clip.mp4', '.tracefold/processing/{jobId:N}',
                 '["check_sources","merge","verify_output"]', '{now}')
            """,
            $"""
            INSERT INTO processing_jobs
                (id, plan_id, inbox_item_id, active_inbox_item_id, attempt, status,
                 current_step_key, progress_percent, error_code, is_retryable,
                 correlation_id, queued_at_utc, started_at_utc, finished_at_utc,
                 updated_at_utc)
            VALUES
                ('{job}', '{plan}', '{item}', '{item}', 1, 'running',
                 {stepKey}, 63, NULL, 0, 'step-projection-test',
                 '{now}', '{now}', NULL, '{now}')
            """);
    }
}
