using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Domain.Ingest;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class EfInboxQueryStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory) : IInboxQueryStore
{
    // A review from another space or a previous service instance cannot authorize a write.
    private readonly Guid _queryScopeId = Guid.NewGuid();

    public async Task<IReadOnlyList<InboxCardDto>> SearchAsync(
        InboxQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<InboxItemRow> rows = context.InboxItems
            .AsNoTracking()
            .Include(row => row.MetadataDraft)
            .Include(row => row.ProcessingJobs)
                .ThenInclude(job => job.Plan)
            .Where(row =>
                row.State != InboxItemState.Completed
                && row.GroupingRule
                    != ExplicitComicFolderImportIdentity.GroupingRule);
        if (query.State.HasValue)
        {
            rows = rows.Where(row => row.State == query.State.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            string pattern = $"%{EscapeLike(query.Search.Trim())}%";
            rows = rows.Where(row =>
                EF.Functions.Like(row.ActualFilename, pattern, "\\")
                || row.MetadataDraft != null
                    && row.MetadataDraft.DisplayName != null
                    && EF.Functions.Like(
                        row.MetadataDraft.DisplayName,
                        pattern,
                        "\\"));
        }

        InboxItemRow[] materialized = await rows.ToArrayAsync(cancellationToken);
        return materialized
            .OrderBy(row => StatePriority(row.State))
            .ThenBy(row => row.ActualFilename, StringComparer.OrdinalIgnoreCase)
            .Select(ToCard)
            .ToArray();
    }

    public async Task<InboxDetailsDto?> GetDetailsAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        InboxItemRow? item = await context.InboxItems
            .AsNoTracking()
            .Include(row => row.MetadataDraft)
            .Include(row => row.SourceFiles)
            .Include(row => row.ProcessingJobs)
                .ThenInclude(job => job.Plan)
            .Include(row => row.IngestOperations)
            .SingleOrDefaultAsync(
                row => row.Id == inboxItemId
                    && row.GroupingRule
                        != ExplicitComicFolderImportIdentity.GroupingRule,
                cancellationToken);
        if (item?.MetadataDraft is null)
        {
            return null;
        }

        var owner = new MetadataOwner(MetadataOwnerKind.InboxItem, inboxItemId);
        MetadataDocument? metadata = await new EfMetadataStore(contextFactory)
            .LoadAsync(owner, cancellationToken);
        if (metadata is null)
        {
            return null;
        }

        PreviewDescriptor? preview = null;
        PreviewPathRecord? path = await new EfPreviewPathStore(contextFactory)
            .FindAsync(owner, cancellationToken);
        if (path is not null
            && MediaPreviewPolicy.IsSupported(path.MediaKind))
        {
            preview = new PreviewDescriptor(
                path.MediaKind,
                path.TrustedFullPath,
                File.Exists(path.TrustedFullPath));
        }

        return new InboxDetailsDto(
            ToCard(item),
            item.SourceFiles
                .OrderByDescending(row => row.IsPrimary)
                .ThenBy(row => row.Filename, StringComparer.OrdinalIgnoreCase)
                .Select(row => new InboxSourceFileDto(
                    row.Filename,
                    row.Extension,
                    row.Size,
                    row.IsPresent,
                    row.IsPrimary))
                .ToArray(),
            preview,
            metadata,
            InboxActionPolicy.For(
                item.State,
                item.IsRetryable,
                item.RequiredCapability),
            item.ErrorCode,
            item.RequiredCapability,
            item.IsRetryable,
            ToProcessing(item),
            ToRecovery(item),
            item.State == InboxItemState.SourceMissing
                ? new InboxMissingReview(_queryScopeId, item.Id, item.ActualFilename,
                    item.UpdatedAtUtc, item.MetadataDraft.Version)
                : null);
    }

    public async Task<InboxMissingClearOutcome> ClearReviewedMissingAsync(
        InboxMissingReview review,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        cancellationToken.ThrowIfCancellationRequested();
        if (review.QueryScopeId != _queryScopeId)
            return InboxMissingClearOutcome.Changed;

        await using MediaDesktopDbContext context =
            await contextFactory.CreateDbContextAsync(cancellationToken);
        // Read and remove in one SQLite transaction. A stale or protected record is never a success.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var current = await context.InboxItems.AsNoTracking()
            .Where(item => item.Id == review.InboxItemId)
            .Select(item => new
            {
                item.State,
                item.ActualFilename,
                item.GroupingRule,
                item.UpdatedAtUtc,
                Version = item.MetadataDraft == null ? (long?)null : item.MetadataDraft.Version,
                HasHistory = item.IngestOperations.Any() || item.ProcessingJobs.Any()
                    || context.ConflictCases.Any(conflict => conflict.InboxItemId == item.Id)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
            return InboxMissingClearOutcome.AlreadyAbsent;
        if (current.State != InboxItemState.SourceMissing
            || current.GroupingRule == ExplicitComicFolderImportIdentity.GroupingRule
            || !string.Equals(current.ActualFilename, review.ActualFilename, StringComparison.Ordinal)
            || current.UpdatedAtUtc != review.ObservedVersion
            || current.Version != review.MetadataVersion)
        {
            return InboxMissingClearOutcome.Changed;
        }
        if (current.HasHistory)
            return InboxMissingClearOutcome.HistoryRetained;

        int removed = await context.InboxItems
            .Where(item => item.Id == review.InboxItemId && item.State == InboxItemState.SourceMissing)
            .ExecuteDeleteAsync(cancellationToken);
        if (removed != 1)
            return InboxMissingClearOutcome.Changed;
        await transaction.CommitAsync(cancellationToken);
        return InboxMissingClearOutcome.Cleared;
    }

    public Task ClearMissingAsync(
        Guid inboxItemId,
        CancellationToken cancellationToken) =>
        new EfInboxScanStore(contextFactory).ClearMissingAsync(
            inboxItemId,
            cancellationToken);

    private static InboxCardDto ToCard(InboxItemRow row) =>
        new(
            row.Id,
            row.ActualFilename,
            row.MetadataDraft?.DisplayName ?? row.ActualFilename,
            row.MediaKind,
            row.State,
            StatusText(row.State),
            row.State == InboxItemState.ReadyToTag,
            ToProcessing(row),
            row.MetadataDraft?.Version ?? 0,
            InboxActionPolicy.For(
                row.State,
                row.IsRetryable,
                row.RequiredCapability));

    private static ProcessingSummaryDto? ToProcessing(InboxItemRow row)
    {
        ProcessingJobRow? job = row.ProcessingJobs
            .OrderByDescending(item => item.Attempt)
            .ThenByDescending(item => item.QueuedAtUtc)
            .ThenByDescending(item => item.Id)
            .FirstOrDefault();
        return job is null
            ? null
            : new ProcessingSummaryDto(
                job.Id,
                job.Status,
                job.Plan.ProcessorDisplayName,
                ProcessingPresentationMapper.StepText(job.CurrentStepKey),
                job.ProgressPercent,
                job.ErrorCode,
                job.IsRetryable,
                job.CurrentStepKey);
    }

    private static RecoverySummaryDto? ToRecovery(InboxItemRow row)
    {
        IngestOperationRow? operation = row.IngestOperations
            .Where(candidate => candidate.Stage is
                IngestOperationStage.RecoveryBlocked
                or IngestOperationStage.CleanupPending)
            .OrderByDescending(candidate => candidate.ActiveInboxItemId.HasValue)
            .ThenByDescending(candidate => candidate.CreatedAtUtc)
            .FirstOrDefault();
        return operation is null
            ? null
            : new RecoverySummaryDto(
                operation.Id,
                operation.Stage,
                operation.RecoveryBlockedFromStage,
                operation.ErrorCode,
                operation.CleanupAttemptCount,
                operation.NextCleanupAttemptAtUtc);
    }

    private static int StatePriority(InboxItemState state) =>
        state switch
        {
            InboxItemState.WaitingForStability => 0,
            InboxItemState.Failed => 1,
            InboxItemState.ConflictBlocked => 2,
            InboxItemState.SourceMissing => 3,
            InboxItemState.CleanupPending => 4,
            InboxItemState.ProcessingInterrupted => 5,
            InboxItemState.RequiresProcessing => 6,
            InboxItemState.ProcessingQueued => 7,
            InboxItemState.Processing => 8,
            InboxItemState.Analyzing => 9,
            InboxItemState.Ingesting => 10,
            InboxItemState.ReadyToTag => 11,
            _ => 12
        };

    private static string StatusText(InboxItemState state) =>
        state switch
        {
            InboxItemState.WaitingForStability => "等待文件稳定",
            InboxItemState.Analyzing => "正在分析",
            InboxItemState.ReadyToTag => "待入库",
            InboxItemState.RequiresProcessing => "需要前置处理",
            InboxItemState.ProcessingQueued => "排队中",
            InboxItemState.Processing => "处理中",
            InboxItemState.ProcessingInterrupted => "已中断",
            InboxItemState.Ingesting => "正在入库",
            InboxItemState.ConflictBlocked => "存在冲突",
            InboxItemState.RecoveryBlocked => "无法自动恢复",
            InboxItemState.CleanupPending => "等待安全清理",
            InboxItemState.Failed => "处理失败",
            InboxItemState.SourceMissing => "源文件缺失",
            InboxItemState.Completed => "已完成",
            _ => state.ToString()
        };

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
