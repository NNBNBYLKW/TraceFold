using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Services;

/// <summary>
/// Owns one explicit, read-only candidate comparison for the selected missing
/// Library row. Selection generation and the caller's currentness predicate
/// withdraw publication rights after every await.
/// </summary>
public sealed class LibraryMissingRecordComparisonCoordinator(
    ILibraryMissingRecordComparisonService comparison,
    IFilePathPicker filePicker,
    IUiStringProvider strings)
{
    private long _generation;

    public void Invalidate() =>
        Interlocked.Increment(ref _generation);

    public async Task CompareSelectedAsync(
        LibraryMissingRecordsViewModel target,
        Func<bool> isHostCurrent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(isHostCurrent);
        cancellationToken.ThrowIfCancellationRequested();

        LibraryMissingRecordViewModel? selected = target.SelectedItem;
        string? expectedLibraryDirectory = target.ExpectedLibraryDirectory;
        long? expectedLifecycleVersion = selected?.ExpectedLifecycleVersion;
        if (selected is null
            || expectedLifecycleVersion is not long lifecycleVersion
            || lifecycleVersion <= 0
            || string.IsNullOrWhiteSpace(expectedLibraryDirectory)
            || !isHostCurrent())
        {
            return;
        }

        long generation = Interlocked.Increment(ref _generation);
        target.BeginCandidateComparison();
        try
        {
            string? candidatePath = await filePicker.PickFileAsync(
                strings.Get(UiTextKey.LibraryMissingRecordChooseCandidateTitle),
                ["*"],
                cancellationToken);
            if (!IsCurrent(
                    target,
                    selected,
                    expectedLibraryDirectory,
                    generation,
                    isHostCurrent,
                    cancellationToken))
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(candidatePath))
            {
                target.CancelCandidateComparison();
                return;
            }

            var request = new LibraryMissingRecordComparisonRequest(
                selected.AssetId,
                selected.ActualFilename,
                selected.DisplayName,
                selected.RelativePath,
                selected.ExpectedMetadataVersion,
                selected.Record.CreatedAtUtc,
                lifecycleVersion,
                expectedLibraryDirectory,
                candidatePath);
            LibraryMissingRecordComparisonResult result =
                await comparison.CompareAsync(request, cancellationToken);
            if (!IsCurrent(
                    target,
                    selected,
                    expectedLibraryDirectory,
                    generation,
                    isHostCurrent,
                    cancellationToken))
            {
                return;
            }

            target.ApplyCandidateComparison(result);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            if (IsSelectionCurrent(
                    target,
                    selected,
                    expectedLibraryDirectory,
                    generation,
                    isHostCurrent))
            {
                target.CancelCandidateComparison();
            }
        }
        catch (Exception)
        {
            if (IsCurrent(
                    target,
                    selected,
                    expectedLibraryDirectory,
                    generation,
                    isHostCurrent,
                    cancellationToken))
            {
                target.FailCandidateComparison();
            }
        }
        finally
        {
            if (generation == Volatile.Read(ref _generation))
            {
                if (!IsHostCurrent(isHostCurrent))
                {
                    target.ClearCandidateComparisonState();
                }
                target.EndCandidateComparison();
            }
        }
    }

    private bool IsCurrent(
        LibraryMissingRecordsViewModel target,
        LibraryMissingRecordViewModel selected,
        string expectedLibraryDirectory,
        long generation,
        Func<bool> isHostCurrent,
        CancellationToken cancellationToken) =>
        IsSelectionCurrent(
            target,
            selected,
            expectedLibraryDirectory,
            generation,
            isHostCurrent)
        && !cancellationToken.IsCancellationRequested;

    private bool IsSelectionCurrent(
        LibraryMissingRecordsViewModel target,
        LibraryMissingRecordViewModel selected,
        string expectedLibraryDirectory,
        long generation,
        Func<bool> isHostCurrent) =>
        generation == Volatile.Read(ref _generation)
        && ReferenceEquals(target.SelectedItem, selected)
        && StringComparer.OrdinalIgnoreCase.Equals(
            target.ExpectedLibraryDirectory,
            expectedLibraryDirectory)
        && IsHostCurrent(isHostCurrent);

    private static bool IsHostCurrent(Func<bool> isHostCurrent)
    {
        try
        {
            return isHostCurrent();
        }
        catch
        {
            return false;
        }
    }
}
