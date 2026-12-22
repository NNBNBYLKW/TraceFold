using System.Security.Principal;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// One production definition, independent of dataRoot, legacy overrides,
/// installation directory and protocol/app version. Call explicitly once per
/// host and reuse the returned object as opener/claim/creator, preserving exact
/// initializer-lease ownership. No type initialization or constructor I/O.
/// </summary>
public static class CurrentUserSpaceServicesFactory
{
    public const string NamespaceDirectoryName = "TraceFold.SpaceRegistry";

    public static JsonRootClaimCoordinator CreateProduction()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new SpaceClaimException("space.production_windows_scope_required");
        }

        try
        {
            string path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            SpaceRegistryLocation location = LocationFromObservedValues(path, user.User?.Value);
            return new JsonRootClaimCoordinator(location, new Win32RootIdentityResolver(), Guid.NewGuid());
        }
        catch (Exception exception) when (exception is System.Security.SecurityException
            or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException
            or IOException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            throw new SpaceClaimException("space.production_user_scope_unavailable", exception);
        }
    }

    // Pure value seam for tests. Not a product option/environment override.
    // No SecurityIdentifier construction, directory check or OS query here.
    internal static SpaceRegistryLocation LocationFromObservedValues(string? localApplicationData, string? sid)
    {
        if (string.IsNullOrWhiteSpace(localApplicationData)
            || !Path.IsPathFullyQualified(localApplicationData) || localApplicationData.Contains('\0')
            || string.IsNullOrWhiteSpace(sid) || !sid.StartsWith("S-1-", StringComparison.Ordinal)
            || sid[2..].Split('-').Any(part => part.Length == 0 || part.Any(c => c is < '0' or > '9')))
        {
            throw new SpaceClaimException("space.production_user_scope_unavailable");
        }

        return new SpaceRegistryLocation(Path.Combine(localApplicationData, NamespaceDirectoryName), sid);
    }
}
