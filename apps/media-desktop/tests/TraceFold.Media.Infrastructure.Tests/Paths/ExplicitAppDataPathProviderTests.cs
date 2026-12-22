using TraceFold.Media.Application.Common;
using TraceFold.Media.Infrastructure.Paths;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Paths;

public sealed class ExplicitAppDataPathProviderTests
{
    [Fact]
    public void GetPaths_returns_the_supplied_record_without_rebuilding_paths()
    {
        string parent = Path.Combine(
            Path.GetTempPath(), "tracefold-explicit-paths", Guid.NewGuid().ToString("N"));
        var paths = new AppDataPaths(
            Path.Combine(parent, "space") + Path.DirectorySeparatorChar,
            Path.Combine(parent, "space", "database", "space.db"),
            Path.Combine(parent, "separate-logs"),
            Path.Combine(parent, "separate-work"));

        Assert.False(Directory.Exists(parent));
        var provider = new ExplicitAppDataPathProvider(paths);

        Assert.Same(paths, provider.GetPaths());
        Assert.Same(paths, provider.GetPaths());
        Assert.False(Directory.Exists(parent));
        Assert.False(File.Exists(paths.DatabasePath));
    }

    [Fact]
    public void Constructor_rejects_null_paths()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(
            () => new ExplicitAppDataPathProvider(null!));

        Assert.Equal("paths", exception.ParamName);
    }
}
