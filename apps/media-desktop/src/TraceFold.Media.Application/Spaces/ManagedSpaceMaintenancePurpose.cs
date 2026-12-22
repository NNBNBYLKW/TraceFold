namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// Purpose of a new-protocol maintenance lease. This is intentionally separate
/// from <see cref="WriterRootPurpose"/> so legacy readers that use
/// Enum.IsDefined over that enum cannot accidentally accept a v3 operation.
/// The v3 registry/journal codec must maintain its own explicit allowlist.
/// </summary>
public enum ManagedSpaceMaintenancePurpose
{
    Unknown = 0,
    Relocate = 1
}
