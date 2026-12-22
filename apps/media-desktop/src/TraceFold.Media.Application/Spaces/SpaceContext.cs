namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// Explicit immutable target. Construction does not open storage or grant a
/// writer lease. Callers must hold the coordinator lease before any writes.
/// </summary>
public sealed class SpaceContext
{
    public SpaceContext(
        SpaceDescriptor descriptor,
        RootIdentitySnapshot dataRoot,
        string descriptorSha256)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(dataRoot);
        Descriptor = descriptor;
        DataRoot = dataRoot;
        DescriptorSha256 = SpaceDescriptorContract.RequireSha256(descriptorSha256);
    }

    public SpaceDescriptor Descriptor { get; }
    public SpaceId SpaceId => Descriptor.SpaceId;
    public RootIdentitySnapshot DataRoot { get; }
    public string DescriptorSha256 { get; }
}
