using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Localization;

public sealed class InboxStateTextPresenterTests
{
    [Fact]
    public void Known_states_use_real_english_status_text()
    {
        IUiStringProvider strings = TextResources("en-US");
        var expected = new Dictionary<InboxItemState, string>
        {
            [InboxItemState.WaitingForStability] =
                "Waiting for file to stabilize",
            [InboxItemState.Analyzing] = "Analyzing",
            [InboxItemState.ReadyToTag] = "Ready to ingest",
            [InboxItemState.RequiresProcessing] = "Requires preprocessing",
            [InboxItemState.Ingesting] = "Ingesting",
            [InboxItemState.ConflictBlocked] = "Conflict",
            [InboxItemState.CleanupPending] = "Cleanup pending",
            [InboxItemState.Completed] = "Completed",
            [InboxItemState.Failed] = "Processing failed",
            [InboxItemState.SourceMissing] = "Source file missing",
            [InboxItemState.ProcessingQueued] = "Queued",
            [InboxItemState.Processing] = "Processing",
            [InboxItemState.ProcessingInterrupted] = "Interrupted",
            [InboxItemState.RecoveryBlocked] = "Recovery blocked"
        };

        foreach ((InboxItemState state, string text) in expected)
        {
            InboxStateTextProjection projection =
                InboxStateTextPresenter.Project(state, null, strings);

            Assert.Equal(text, projection.StatusText);
        }
    }

    [Fact]
    public void Known_steps_and_processing_status_use_real_english_resources()
    {
        IUiStringProvider strings = TextResources("en-US");
        var expected = new Dictionary<string, string>
        {
            ["check_sources"] = "Check source files",
            ["merge"] = "Merge audio and video",
            ["verify_output"] = "Verify output"
        };

        foreach ((string stepKey, string stepText) in expected)
        {
            InboxStateTextProjection projection =
                InboxStateTextPresenter.Project(
                    InboxItemState.Processing,
                    new InboxProcessingTextFacts(
                        ProcessingJobStatus.Running,
                        stepKey,
                        63),
                    strings);

            Assert.Equal("Processing", projection.StatusText);
            Assert.Equal("Processing", projection.ProcessingStatusText);
            Assert.Equal(stepText, projection.ProcessingStepText);
            Assert.Equal(stepText + " 63%", projection.ProgressText);
        }

        InboxStateTextProjection queued = InboxStateTextPresenter.Project(
            InboxItemState.ProcessingQueued,
            new InboxProcessingTextFacts(
                ProcessingJobStatus.Queued,
                null,
                0),
            strings);
        Assert.Equal("Queued", queued.ProgressText);
        Assert.Equal("Waiting to start", queued.ProcessingStepText);
    }

    [Fact]
    public void Same_typed_facts_use_real_chinese_resources()
    {
        IUiStringProvider strings = TextResources("zh-Hans");

        InboxStateTextProjection projection =
            InboxStateTextPresenter.Project(
                InboxItemState.RequiresProcessing,
                new InboxProcessingTextFacts(
                    ProcessingJobStatus.Queued,
                    null,
                    0),
                strings);

        Assert.Equal("需要前置处理", projection.StatusText);
        Assert.Equal("等待开始", projection.ProcessingStatusText);
        Assert.Equal("等待开始", projection.ProcessingStepText);
        Assert.Equal("排队中", projection.ProgressText);
    }

    [Fact]
    public void Unknown_state_and_step_use_explicit_localized_fallbacks()
    {
        IUiStringProvider strings = TextResources("en-US");

        InboxStateTextProjection projection =
            InboxStateTextPresenter.Project(
                (InboxItemState)int.MaxValue,
                new InboxProcessingTextFacts(
                    (ProcessingJobStatus)int.MaxValue,
                    "future_step",
                    47),
                strings);

        Assert.Equal("Status unavailable", projection.StatusText);
        Assert.Equal("Processing step unavailable", projection.ProcessingStepText);
        Assert.Equal(
            "Processing step unavailable 47%",
            projection.ProgressText);
        Assert.DoesNotContain(
            nameof(InboxItemState),
            projection.StatusText,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "future_step",
            projection.ProcessingStepText,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Inbox_card_projects_typed_state_and_never_echoes_backend_status_text()
    {
        var card = new InboxCardDto(
            Guid.NewGuid(),
            "paired.mp4",
            "旅行记录",
            MediaKind.Video,
            InboxItemState.RequiresProcessing,
            "需要前置处理",
            false);
        var viewModel = new InboxCardViewModel(card, TextResources("en-US"));

        Assert.Equal("Requires preprocessing", viewModel.StatusText);
        Assert.Equal("旅行记录", viewModel.DisplayName);
        Assert.Equal("paired.mp4", viewModel.ActualFilename);
        Assert.Equal(
            "Inbox file 旅行记录, status Requires preprocessing",
            viewModel.AccessibleName);
    }

    [Fact]
    public void Inbox_card_uses_step_key_instead_of_backend_step_text()
    {
        var card = new InboxCardDto(
            Guid.NewGuid(),
            "paired.mp4",
            "paired.mp4",
            MediaKind.Video,
            InboxItemState.Processing,
            "处理中",
            false,
            new ProcessingSummaryDto(
                Guid.NewGuid(),
                ProcessingJobStatus.Running,
                "processor",
                "backend-step-text-should-not-render",
                47,
                null,
                false,
                "verify_output"));
        var viewModel = new InboxCardViewModel(card, TextResources("en-US"));

        Assert.Equal("Verify output 47%", viewModel.ProgressText);
        Assert.DoesNotContain(
            "backend-step-text",
            viewModel.ProgressText,
            StringComparison.Ordinal);
    }

    private static IUiStringProvider TextResources(string language) =>
        UiStringTestData.FromResources(
            language,
            UiTextKey.InboxStatusWaitingForStability,
            UiTextKey.InboxStatusAnalyzing,
            UiTextKey.InboxStatusReadyToIngest,
            UiTextKey.InboxStatusRequiresProcessing,
            UiTextKey.InboxStatusIngesting,
            UiTextKey.InboxStatusConflictBlocked,
            UiTextKey.InboxStatusCleanupPending,
            UiTextKey.InboxStatusCompleted,
            UiTextKey.InboxStatusFailed,
            UiTextKey.InboxStatusSourceMissing,
            UiTextKey.InboxStatusQueued,
            UiTextKey.InboxStatusProcessing,
            UiTextKey.InboxStatusInterrupted,
            UiTextKey.InboxStatusRecoveryBlocked,
            UiTextKey.InboxStatusUnknown,
            UiTextKey.InboxInspectorStateQueued,
            UiTextKey.InboxInspectorStateProcessing,
            UiTextKey.InboxInspectorStateInterrupted,
            UiTextKey.InboxInspectorWaitingToStart,
            UiTextKey.InboxProcessingStepCheckSources,
            UiTextKey.InboxProcessingStepMerge,
            UiTextKey.InboxProcessingStepVerifyOutput,
            UiTextKey.InboxProcessingStepWaitingToStart,
            UiTextKey.InboxProcessingStepProcessing,
            UiTextKey.InboxProcessingStepUnavailable,
            UiTextKey.InboxCardAccessibleNameFormat,
            UiTextKey.InboxProcessingProgressFormat);
}
