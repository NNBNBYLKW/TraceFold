using TraceFold.Media.Application.Software;
using TraceFold.Media.Infrastructure.Comics;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Narrowly reuses the existing bounded ZIP structure parser. It does not use
/// the Comic reader or infer an executable/page format.
/// </summary>
internal static class SoftwareZipPreflightAdapter
{
    internal static Task<IReadOnlyList<CbzZipMember>> ReadAsync(
        FileStream file,
        SoftwarePreviewLimits limits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        // CbzZipPreflight consumes only the structural ZIP budgets below.
        // The remaining Comic-specific fields are inert values required to
        // construct the reused record; its image validation is intentionally
        // not applied to software packages.
        var mapped = new CbzReadLimits
        {
            MaximumEntries = limits.MaximumEntries,
            MaximumArchiveBytes = limits.MaximumArchiveBytes,
            MaximumCentralDirectoryBytes = limits.MaximumCentralDirectoryBytes,
            MaximumMemberNameBytes = limits.MaximumMemberNameBytes,
            MaximumPageBytes = 33,
            MaximumTotalUncompressedBytes = limits.MaximumTotalFileBytes,
            MaximumCompressionRatio = limits.MaximumCompressionRatio,
            MaximumPageHeaderBytes = 33,
            MaximumTotalHeaderBytes = 33,
            MaximumDimension = 1,
            MaximumPixels = 1,
            MaximumOpenPages = 1
        };
        return CbzZipPreflight.ReadAsync(file, mapped, cancellationToken);
    }
}
