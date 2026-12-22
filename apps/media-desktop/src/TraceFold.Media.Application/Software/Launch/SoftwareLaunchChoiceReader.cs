using System.Globalization;
using System.Text;

namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Read-only display projection over the current launch catalog. Construction
/// performs no I/O.
/// </summary>
public sealed class SoftwareLaunchChoiceReader(
    ISoftwareLaunchCatalogReader catalog) : ISoftwareLaunchChoiceReader
{
    private const int MaximumLabelLength = 160;
    private readonly ISoftwareLaunchCatalogReader _catalog = catalog
        ?? throw new ArgumentNullException(nameof(catalog));

    public async ValueTask<SoftwareLaunchChoices> ReadAsync(
        Guid assetId,
        long expectedMetadataVersion,
        long expectedLifecycleVersion,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (assetId == Guid.Empty || expectedMetadataVersion < 0
            || expectedLifecycleVersion <= 0)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.InvalidRequest);

        SoftwareLaunchCatalogSnapshot? snapshot =
            await _catalog.ReadAsync(assetId, assetId, cancellationToken)
                .ConfigureAwait(false);
        if (snapshot is null)
            throw new SoftwareLaunchException(
                SoftwareLaunchErrorCode.NotFound);

        SoftwareLaunchPlanRequest request = new(assetId, assetId,
            expectedMetadataVersion, expectedLifecycleVersion, 0);
        if (snapshot.LaunchEntries.Count == 0)
        {
            try
            {
                _ = SoftwareLaunchPlanner.Create(snapshot, request);
            }
            catch (SoftwareLaunchException error)
                when (error.Code == SoftwareLaunchErrorCode.NoLaunchConfig)
            {
                return new(snapshot.PackageId, snapshot.MetadataVersion,
                    snapshot.LifecycleVersion,
                    Array.AsReadOnly(Array.Empty<SoftwareLaunchChoice>()));
            }
        }

        var choices =
            new SoftwareLaunchChoice[snapshot.LaunchEntries.Count];
        for (int ordinal = 0; ordinal < choices.Length; ordinal++)
        {
            _ = SoftwareLaunchPlanner.Create(snapshot,
                request with { LaunchOrdinal = ordinal });
            choices[ordinal] = new(ordinal, SafeLabel(
                snapshot.LaunchEntries[ordinal].RelativeFile, ordinal));
        }
        return new(snapshot.PackageId, snapshot.MetadataVersion,
            snapshot.LifecycleVersion, Array.AsReadOnly(choices));
    }

    private static string SafeLabel(string relativeFile, int ordinal)
    {
        int slash = relativeFile.LastIndexOf('/');
        string basename = slash < 0 ? relativeFile
            : relativeFile[(slash + 1)..];
        var label = new StringBuilder();
        int count = 0;
        foreach (Rune rune in basename.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.Surrogate
                or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator)
                continue;
            if (count++ >= MaximumLabelLength)
                break;
            label.Append(rune.ToString());
        }
        string result = label.ToString().Trim();
        return result.Length == 0
            ? "Entry " + (ordinal + 1).ToString(
                CultureInfo.InvariantCulture)
            : result;
    }
}
