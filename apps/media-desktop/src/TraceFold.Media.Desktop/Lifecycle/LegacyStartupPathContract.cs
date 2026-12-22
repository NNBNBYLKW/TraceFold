using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

/// <summary>
/// Keeps startup consumers on the paths returned by the exact admitted legacy
/// session. Requested drive-letter paths are inputs only; they are not an
/// authority that may be lexically compared with native volume-GUID paths.
/// </summary>
public static class LegacyStartupPathContract
{
    public static AppDataPaths RequireAdmittedStartupPaths(
        ILegacyStartupSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.StartupPaths
            ?? throw new InvalidOperationException(
                "w1.legacy_startup_paths_missing");
    }

    public static void RequireBoundStartupPaths(
        ILegacyStartupSession session,
        AppDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(paths);
        if (RequireAdmittedStartupPaths(session) != paths)
        {
            throw new DesktopLaunchContractException(
                "w1.legacy_launch_paths_mismatch");
        }
    }
}
