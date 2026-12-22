using System.Reflection;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Injected values only. Never calls CreateProduction or reads real SID/folders.</summary>
public sealed class CurrentUserSpaceServicesFactoryPureTests
{
    [Fact]
    public void Observed_values_map_to_the_single_unversioned_leaf_without_io()
    {
        SpaceRegistryLocation location = Invoke(@"T:\observed\Local", "S-1-5-21-1-2-3-1001");
        Assert.Equal(@"T:\observed\Local\TraceFold.SpaceRegistry", location.NamespaceDirectory);
        Assert.Equal("S-1-5-21-1-2-3-1001", location.UserScope);
    }

    [Theory]
    [InlineData(null, "S-1-5-21-1-2-3-1001")]
    [InlineData("", "S-1-5-21-1-2-3-1001")]
    [InlineData("relative", "S-1-5-21-1-2-3-1001")]
    [InlineData("T:relative", "S-1-5-21-1-2-3-1001")]
    [InlineData("T:\\observed\\Local", null)]
    [InlineData("T:\\observed\\Local", "S-1-x")]
    public void Missing_relative_or_invalid_scope_is_typed_failure(string? path, string? sid)
    {
        TargetInvocationException wrapper = Assert.Throws<TargetInvocationException>(() => Invoke(path, sid));
        SpaceClaimException failure = Assert.IsType<SpaceClaimException>(wrapper.InnerException);
        Assert.Equal("space.production_user_scope_unavailable", failure.Code);
    }

    private static SpaceRegistryLocation Invoke(string? path, string? sid)
    {
        MethodInfo method = typeof(CurrentUserSpaceServicesFactory).GetMethod("LocationFromObservedValues",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("test.pure_scope_seam_missing");
        return (SpaceRegistryLocation)(method.Invoke(null, [path, sid])
            ?? throw new InvalidOperationException("test.scope_result_missing"));
    }
}
