namespace TraceFold.Media.Desktop.Reading;

public sealed record EBookReaderOpenTicket(
    Guid AssetId,
    long Generation)
{
    public bool IsCurrent(
        long currentGeneration,
        Guid? currentAssetId) =>
        Generation == currentGeneration
        && AssetId == currentAssetId;
}
