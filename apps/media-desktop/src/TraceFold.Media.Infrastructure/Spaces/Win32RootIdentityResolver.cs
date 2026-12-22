using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// No constructor/static OS work. Resolve explicitly opens existing directories,
/// resolves aliases to volume-GUID paths and reads FILE_ID_INFO. NTFS/ReFS local
/// volumes only; unsupported/unknown identities fail closed without path hashes.
/// Handles deny delete/rename while held, but SHARE_WRITE remains allowed: they
/// are identity/rename guards, NOT writer locks. Exclusive lease files supply the
/// separate cooperative writer exclusion. No cross-account sandbox guarantee.
/// </summary>
public sealed class Win32RootIdentityResolver : ISpaceRootIdentityResolver, IRootIdentityProbe
{
    public RootIdentityProbeResult Probe(string directoryPath)
    {
        try
        {
            return new RootIdentityProbeResult(Resolve(directoryPath));
        }
        catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found")
        {
            return new RootIdentityProbeResult(RootIdentityProbeState.NotFound, exception);
        }
        catch (Exception exception) when (exception is SpaceClaimException or IOException
            or UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException
            or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            return new RootIdentityProbeResult(RootIdentityProbeState.Unknown, exception);
        }
    }

    public IRootIdentityHandle Resolve(string directoryPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("space.windows_identity_required");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        bool localDrive = directoryPath.Length >= 3 && char.IsAsciiLetter(directoryPath[0])
            && directoryPath[1] == ':' && directoryPath[2] is '\\' or '/';
        bool volumePath = directoryPath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase);
        if (!Path.IsPathFullyQualified(directoryPath) || directoryPath.Contains('\0')
            || (!localDrive && !volumePath))
        {
            throw new ArgumentException("space.absolute_root_required", nameof(directoryPath));
        }

        var handles = new List<SafeFileHandle>();
        try
        {
            SafeFileHandle target = OpenDirectory(directoryPath, requestedTarget: true);
            handles.Add(target);
            string canonicalPath = FinalPath(target);
            int volumeEnd = canonicalPath.IndexOf('}');
            if (!canonicalPath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)
                || volumeEnd < 0 || volumeEnd + 1 >= canonicalPath.Length
                || canonicalPath[volumeEnd + 1] != '\\'
                || !Guid.TryParse(canonicalPath[11..volumeEnd], out _))
            {
                throw new SpaceClaimException("space.nonlocal_or_unknown_volume");
            }

            string volumeRoot = canonicalPath[..(volumeEnd + 2)];
            canonicalPath = canonicalPath.Length == volumeRoot.Length
                ? volumeRoot : canonicalPath.TrimEnd('\\');
            RequireSupportedFileSystem(target);
            RootIdentity identity = ReadIdentity(target);
            var ancestors = new List<RootIdentity>();
            string current = canonicalPath;
            while (current.Length > volumeRoot.Length)
            {
                int separator = current.LastIndexOf('\\');
                current = separator < volumeRoot.Length
                    ? volumeRoot : current[..separator];
                SafeFileHandle parent = OpenDirectory(current);
                handles.Add(parent);
                if (!StringComparer.OrdinalIgnoreCase.Equals(
                    FinalPath(parent).TrimEnd('\\'), current.TrimEnd('\\')))
                {
                    throw new SpaceClaimException("space.ancestor_changed");
                }

                ancestors.Add(ReadIdentity(parent));
            }

            // Re-open through the original alias after pinning the whole chain.
            // Any changed target/alias fails closed, rather than trusting the text.
            using SafeFileHandle verification = OpenDirectory(directoryPath);
            if (ReadIdentity(verification) != identity
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    FinalPath(verification).TrimEnd('\\'), canonicalPath.TrimEnd('\\')))
            {
                throw new SpaceClaimException("space.root_changed");
            }

            var snapshot = new RootIdentitySnapshot(identity, canonicalPath, ancestors, true);
            return new IdentityHandle(snapshot, handles);
        }
        catch
        {
            foreach (SafeFileHandle handle in handles)
            {
                handle.Dispose();
            }

            throw;
        }
    }

    private static SafeFileHandle OpenDirectory(string path, bool requestedTarget = false)
    {
        SafeFileHandle handle = CreateFileW(path, 0x80, 0x1 | 0x2,
            IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (requestedTarget && error is 2 or 3)
            {
                throw new SpaceClaimException("space.requested_directory_not_found", new Win32Exception(error));
            }

            throw new SpaceClaimException("space.identity_open", new Win32Exception(error));
        }

        if (!GetAttributeInformation(handle, 9, out AttributeTagInfo info, 8)
            || (info.Attributes & 0x10) == 0)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new SpaceClaimException("space.identity_directory", new Win32Exception(error));
        }

        return handle;
    }

    internal static void RequireExactRegularFile(FileStream stream, string expectedCanonicalPath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("space.windows_identity_required");
        SafeFileHandle handle = stream.SafeFileHandle;
        if (handle.IsClosed || handle.IsInvalid
            || !GetAttributeInformation(handle, 9, out AttributeTagInfo info, 8)
            || (info.Attributes & (0x10u | 0x400u)) != 0
            || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(FinalPath(handle)),
                Path.GetFullPath(expectedCanonicalPath)))
            throw new SpaceClaimException("migration.file_handle_or_path_changed");
    }

    internal static RootIdentity ReadExactRegularFileIdentity(FileStream stream, string expectedCanonicalPath)
    {
        RequireExactRegularFile(stream, expectedCanonicalPath);
        return ReadIdentity(stream.SafeFileHandle); // Same actual retained handle, never a path-derived ID.
    }

    private static RootIdentity ReadIdentity(SafeFileHandle handle)
    {
        if (!GetIdentityInformation(handle, 18, out FileIdInfo info, 24))
        {
            throw new SpaceClaimException("space.identity_unknown", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        Span<byte> id = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(id, info.FileIdLow);
        BinaryPrimitives.WriteUInt64LittleEndian(id[8..], info.FileIdHigh);
        return new RootIdentity(info.VolumeSerialNumber, Convert.ToHexString(id));
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 1);
        if (length == 0 || length >= buffer.Capacity)
        {
            throw new SpaceClaimException("space.canonical_path_unknown", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        return buffer.ToString();
    }

    private static void RequireSupportedFileSystem(SafeFileHandle handle)
    {
        var name = new StringBuilder(64);
        if (!GetVolumeInformationByHandleW(handle, null, 0, out _, out _, out _, name, (uint)name.Capacity)
            || name.ToString() is not ("NTFS" or "ReFS"))
        {
            throw new SpaceClaimException("space.filesystem_unsupported");
        }
    }

    private sealed class IdentityHandle(RootIdentitySnapshot snapshot, List<SafeFileHandle> handles) : IRootIdentityHandle
    {
        public RootIdentitySnapshot Snapshot { get; } = snapshot;
        public void Dispose()
        {
            foreach (SafeFileHandle handle in handles)
            {
                handle.Dispose();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTagInfo
    {
        public uint Attributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIdentityInformation(SafeFileHandle handle, int informationClass, out FileIdInfo info, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetAttributeInformation(SafeFileHandle handle, int informationClass, out AttributeTagInfo info, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle handle, StringBuilder? volumeName, uint volumeNameLength,
        out uint serial, out uint maximumComponentLength, out uint flags, StringBuilder fileSystemName, uint fileSystemNameLength);
}
