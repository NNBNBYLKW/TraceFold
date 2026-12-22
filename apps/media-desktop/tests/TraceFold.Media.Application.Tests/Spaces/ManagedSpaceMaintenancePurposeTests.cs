using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Spaces;

public sealed class ManagedSpaceMaintenancePurposeTests
{
    [Fact]
    public void Maintenance_purpose_is_distinct_from_legacy_writer_root_purpose()
    {
        Assert.Equal(
            "Relocate",
            ManagedSpaceMaintenancePurpose.Relocate.ToString());
        Assert.DoesNotContain(
            "Relocate",
            Enum.GetNames<WriterRootPurpose>());
    }
}
