using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// Atomic leaf mkdir only, not another identity resolver. Never recursively
/// creates parents or treats an existing/unknown directory as newly owned.
/// No OS call until the explicit method invocation; constructors are inert.
/// </summary>
internal static class OwnedSpaceDirectory
{
    internal static void RequireLeaf(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _ = new UTF8Encoding(false, true).GetByteCount(name);
        string stem = name.Split('.')[0].ToUpperInvariant();
        if (name.Length > 128 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')
            || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c))
            || stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9'))
        {
            throw new ArgumentException("space.new_directory_leaf", nameof(name));
        }
    }

    internal static bool TryCreate(string absolutePath, ICollection<string> knownOwnedPaths)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("space.windows_directory_creation_required");
        }

        if (CreateDirectoryW(absolutePath, IntPtr.Zero))
        {
            knownOwnedPaths.Add(absolutePath);
            return true;
        }

        int error = Marshal.GetLastWin32Error();
        return error is 183 or 80 ? false
            : throw new SpaceClaimException("space.directory_create_failed", new Win32Exception(error));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);
}
