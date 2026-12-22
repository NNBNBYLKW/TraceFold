using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public static class ManagedSpaceLaunchPaths
{
    public static AppDataPaths FromReadyContext(SpaceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string root = context.DataRoot.CanonicalPath;
        return new AppDataPaths(
            root,
            Path.Combine(
                root,
                SpaceDescriptorContract.DatabaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)),
            Path.Combine(root, SpaceDescriptorContract.LogsDirectory),
            Path.Combine(root, SpaceDescriptorContract.WorkDirectory));
    }
}
