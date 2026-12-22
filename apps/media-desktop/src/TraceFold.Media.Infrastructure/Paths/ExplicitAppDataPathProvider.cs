using TraceFold.Media.Application.Common;

namespace TraceFold.Media.Infrastructure.Paths;

/// <summary>
/// Retains complete caller-supplied paths without environment lookup or filesystem access.
/// </summary>
public sealed class ExplicitAppDataPathProvider : IAppDataPathProvider
{
    private readonly AppDataPaths _paths;

    public ExplicitAppDataPathProvider(AppDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    public AppDataPaths GetPaths() => _paths;
}
