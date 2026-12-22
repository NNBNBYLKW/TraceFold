using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class ManagedSpaceLaunchPathsTests
{
    [Fact]
    public void Ready_context_maps_to_the_fixed_managed_space_paths()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-managed-space",
            Guid.NewGuid().ToString("N"));
        var context = new SpaceContext(
            new SpaceDescriptor(
                SpaceId.Parse("11111111-2222-3333-4444-555555555555"),
                "Managed test space"),
            new RootIdentitySnapshot(
                new RootIdentity(1, "11111111111111111111111111111111"),
                root,
                [],
                ancestryVerified: true),
            new string('A', 64));

        var paths = ManagedSpaceLaunchPaths.FromReadyContext(context);

        Assert.Equal(root, paths.RootDirectory);
        Assert.Equal(
            Path.Combine(root, "database", "space.db"),
            paths.DatabasePath);
        Assert.Equal(
            Path.Combine(root, "logs"),
            paths.LogsDirectory);
        Assert.Equal(
            Path.Combine(root, "work"),
            paths.DefaultWorkDirectory);
    }

    [Fact]
    public void Ready_context_is_required()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(
            () => ManagedSpaceLaunchPaths.FromReadyContext(null!));

        Assert.Equal("context", exception.ParamName);
    }
}
