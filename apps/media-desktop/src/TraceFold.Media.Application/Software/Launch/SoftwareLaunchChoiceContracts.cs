namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Display-only choice. Ordinal is the explicit launch ordinal; SafeLabel is
/// never parsed back into launch configuration. Labels are not unique when
/// different entries share a basename; selection always uses Ordinal.
/// </summary>
public sealed record SoftwareLaunchChoice(int Ordinal, string SafeLabel);

public sealed record SoftwareLaunchChoices(
    Guid AssetId,
    long MetadataVersion,
    long LifecycleVersion,
    IReadOnlyList<SoftwareLaunchChoice> Entries);

public interface ISoftwareLaunchChoiceReader
{
    ValueTask<SoftwareLaunchChoices> ReadAsync(
        Guid assetId,
        long expectedMetadataVersion,
        long expectedLifecycleVersion,
        CancellationToken cancellationToken);
}
