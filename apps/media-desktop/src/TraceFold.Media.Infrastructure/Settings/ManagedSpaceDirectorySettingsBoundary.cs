using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Settings;

/// <summary>
/// Managed-v1 uses only the physical fixed inbox/library/work roles. Construction
/// performs value checks only. Check explicitly reads identity evidence through
/// the existing probe and retains its handles through the caller's operation.
/// The caller must already hold a genuine coordinator lease for the entire
/// consumer lifetime; an interface instance is not proof of OS exclusion.
/// </summary>
public sealed class ManagedSpaceDirectorySettingsBoundary : IDirectorySettingsBoundary
{
    private readonly IRootClaimLease _managedLease;
    private readonly IRootIdentityProbe _identityProbe;

    public ManagedSpaceDirectorySettingsBoundary(IRootClaimLease managedLease, IRootIdentityProbe identityProbe)
    {
        _ = RequireContext(managedLease);
        ArgumentNullException.ThrowIfNull(identityProbe);
        _managedLease = managedLease;
        _identityProbe = identityProbe;
    }

    /// <summary>Pure registration preflight. Does not acquire or inspect a live lease or storage.</summary>
    public static void RequireMatchingPaths(AppDataPaths paths, IRootClaimLease managedLease)
    {
        ArgumentNullException.ThrowIfNull(paths);
        SpaceContext context = RequireContext(managedLease);
        string root = context.DataRoot.CanonicalPath;
        (string Field, string Actual, string Expected)[] values =
        [
            ("root", paths.RootDirectory, root),
            ("database", paths.DatabasePath, Path.Combine(root,
                SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar))),
            ("logs", paths.LogsDirectory, Path.Combine(root, SpaceDescriptorContract.LogsDirectory)),
            ("work", paths.DefaultWorkDirectory, Path.Combine(root, SpaceDescriptorContract.WorkDirectory))
        ];
        foreach ((string field, string actual, string expected) in values)
        {
            if (!SamePath(actual, expected))
            {
                throw new ManagedDirectorySettingsException(Error("directory.managed_paths_mismatch", field));
            }
        }
    }

    public DirectorySettingsBoundaryCheck Check(LibraryFolders folders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folders);
        cancellationToken.ThrowIfCancellationRequested();
        SpaceContext context = RequireContext(_managedLease);
        (string Field, string Path, string Role)[] fields =
        [
            ("inbox", folders.InboxDirectory, SpaceDescriptorContract.InboxDirectory),
            ("library", folders.LibraryDirectory, SpaceDescriptorContract.LibraryDirectory),
            ("work", folders.WorkDirectory, SpaceDescriptorContract.WorkDirectory)
        ];
        foreach (var (field, path, _) in fields)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return Failure("directory.required", field);
            }
            if (Normalize(path) is null)
            {
                return Failure("directory.not_absolute", field);
            }
        }

        var guards = new IdentityGuards();
        bool transferred = false;
        try
        {
            RootIdentitySnapshot? root = Probe(context.DataRoot.CanonicalPath, guards);
            if (root is null)
            {
                return Failure("directory.managed_identity_unknown", "root");
            }
            if (root.Identity != context.DataRoot.Identity
                || !SamePath(root.CanonicalPath, context.DataRoot.CanonicalPath))
            {
                return Failure("directory.managed_scope", "root");
            }

            var canonical = new List<string>();
            foreach ((string field, string path, string role) in fields)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string expectedPath = Path.Combine(root.CanonicalPath, role);
                RootIdentitySnapshot? expected = Probe(expectedPath, guards);
                if (expected is null)
                {
                    return Failure("directory.managed_identity_unknown", field);
                }
                if (!IsFixedRole(root, expected, expectedPath))
                {
                    return Failure("directory.managed_scope", field);
                }

                RootIdentitySnapshot? candidate = Probe(Normalize(path)!, guards);
                if (candidate is null)
                {
                    return Failure("directory.managed_identity_unknown", field);
                }
                if (candidate.Identity != expected.Identity
                    || !IsFixedRole(root, candidate, expected.CanonicalPath))
                {
                    return Failure("directory.managed_scope", field);
                }
                canonical.Add(expected.CanonicalPath);
            }

            var result = new DirectorySettingsResult(true,
                new LibraryFolders(canonical[0], canonical[1], canonical[2]), []);
            var check = new DirectorySettingsBoundaryCheck(result, guards);
            transferred = true;
            return check;
        }
        finally
        {
            if (!transferred)
            {
                guards.Dispose();
            }
        }
    }

    private RootIdentitySnapshot? Probe(string path, IdentityGuards guards)
    {
        RootIdentityProbeResult result;
        try
        {
            result = _identityProbe.Probe(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or SpaceClaimException
            or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        guards.Results.Add(result);
        return result.State == RootIdentityProbeState.VerifiedExistingDirectory
            && result.Handle is { Snapshot.AncestryVerified: true } handle
                ? handle.Snapshot : null;
    }

    private static bool IsFixedRole(RootIdentitySnapshot root, RootIdentitySnapshot role, string path) =>
        role.AncestryVerified && role.Identity != root.Identity
        && role.AncestorIdentities.Contains(root.Identity)
        && SamePath(role.CanonicalPath, path);

    private static SpaceContext RequireContext(IRootClaimLease managedLease)
    {
        ArgumentNullException.ThrowIfNull(managedLease);
        SpaceContext? context = managedLease.Context;
        RootClaimLeaseReference? reference = managedLease.Reference;
        if (context is null || reference is null || !context.DataRoot.AncestryVerified
            || context.Descriptor.LayoutKind != SpaceDescriptorContract.LayoutKind
            || context.Descriptor.SchemaVersion != SpaceDescriptorContract.SchemaVersion
            || context.Descriptor.WriterProtocolVersion != SpaceDescriptorContract.WriterProtocolVersion
            || reference.SpaceId != context.SpaceId || reference.RootIdentity != context.DataRoot.Identity)
        {
            throw new ManagedDirectorySettingsException(Error("directory.managed_lease_mismatch", "root"));
        }
        return context;
    }

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return null;
        }
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool SamePath(string? first, string? second) =>
        Normalize(first) is { } left && Normalize(second) is { } right
        && StringComparer.OrdinalIgnoreCase.Equals(left, right);

    private static SettingsError Error(string code, string field) => new(code, field,
        "托管空间目录必须与当前空间的固定目录及物理身份一致。");

    private static DirectorySettingsBoundaryCheck Failure(string code, string field) =>
        new(new DirectorySettingsResult(false, null, [Error(code, field)]));

    private sealed class IdentityGuards : IDisposable
    {
        public List<RootIdentityProbeResult> Results { get; } = [];
        public void Dispose()
        {
            for (int index = Results.Count - 1; index >= 0; index--)
            {
                Results[index].Dispose();
            }
            Results.Clear();
        }
    }
}
