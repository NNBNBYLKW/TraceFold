using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed record OwnedLegacyTestProvisionRequest(
    string RunId,
    string Phase);

public sealed record OwnedLegacyTestProvisionResult(
    string Schema,
    int SchemaVersion,
    string RunId,
    string Phase,
    bool Resumed,
    string ScopeId,
    string NamespaceName,
    string SandboxRootLocator,
    RootIdentity SandboxRootIdentity,
    RootIdentity NamespaceRootIdentity,
    string LegacyDataRoot,
    RootIdentity LegacyDataRootIdentity,
    string TempRoot,
    string BindingPath,
    string ResultPath,
    string EncodedMarker);

/// <summary>
/// Headless provisioning for an isolated owned Legacy manual-test sandbox.
/// It does not create a Host, UI, database, production user coordinator or
/// child product process. The caller owns the per-phase secret.
/// </summary>
public static class OwnedLegacyTestProvisioner
{
    private const string BindingSchema =
        "tracefold-owned-legacy-test-binding";
    private const string ResultSchema =
        "tracefold-owned-legacy-test-provision-result";
    private const int SchemaVersion = 1;
    private const int MaximumBindingBytes = 16 * 1024;
    private const string BindingFileName = "owned-legacy-binding.json";
    private const string ResultFileName = "provision-result.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static async ValueTask<OwnedLegacyTestProvisionResult>
        PrepareAsync(
            OwnedLegacyTestProvisionRequest request,
            string token,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireSafeIdentifier(request.RunId, "owned.prepare.run_id");
        RequireSafeIdentifier(request.Phase, "owned.prepare.phase");
        ValidateTokenFormat(token);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new SpaceClaimException(
                "owned.prepare_windows_required");
        }

        string workspace = FindWorkspace();
        var resolver = new Win32RootIdentityResolver();
        string cacheRoot = Path.Combine(workspace, ".cache", "tmp");
        using IRootIdentityHandle workspaceHandle =
            resolver.Resolve(workspace);
        using IRootIdentityHandle cacheHandle =
            resolver.Resolve(cacheRoot);
        EnsureAncestry(
            workspaceHandle,
            cacheHandle,
            "owned.prepare_cache_outside_workspace");

        string sandboxRoot = Path.Combine(
            cacheHandle.Snapshot.CanonicalPath,
            "tracefold-owned-legacy-" + request.RunId);
        string bindingPath = Path.Combine(
            sandboxRoot,
            BindingFileName);
        bool initial = request.Phase == "initial";
        bool sandboxEntryExists = PathEntryExists(sandboxRoot);
        bool bindingEntryExists = PathEntryExists(bindingPath);
        if (initial)
        {
            if (sandboxEntryExists || bindingEntryExists)
            {
                throw new SpaceClaimException(
                    "owned.prepare_initial_target_exists");
            }
        }
        else if (!Directory.Exists(sandboxRoot)
                 || !File.Exists(bindingPath))
        {
            throw new SpaceClaimException(
                "owned.prepare_resume_target_missing");
        }
        bool resumed = !initial;
        OwnedLegacyBinding binding;
        RootIdentity sandboxRootIdentity;
        RootIdentity namespaceRootIdentity;
        RootIdentity legacyDataRootIdentity;
        string legacyDataRoot;
        string tempRoot;
        string encodedMarker;

        if (initial)
        {
            var knownPaths = new List<string>
            {
                workspaceHandle.Snapshot.CanonicalPath,
                cacheHandle.Snapshot.CanonicalPath
            };
            if (!OwnedSpaceDirectory.TryCreate(sandboxRoot, knownPaths))
            {
                throw new SpaceClaimException(
                    "owned.prepare_initial_target_exists");
            }

            using IRootIdentityHandle sandboxHandle =
                resolver.Resolve(sandboxRoot);
            EnsureAncestry(
                cacheHandle,
                sandboxHandle,
                "owned.prepare_sandbox_outside_cache");
            sandboxRootIdentity = sandboxHandle.Snapshot.Identity;
            string sid = CurrentSid();
            Guid scopeId = Guid.NewGuid();
            string scopeText = scopeId.ToString("N");
            string namespaceName =
                "ownedlegacy" + scopeText[..24];
            var marker = new OwnedValidationMarker(
                scopeId,
                namespaceName,
                sandboxHandle.Snapshot.CanonicalPath,
                sandboxRootIdentity,
                sid,
                OwnedValidationLaunchMode.Legacy,
                ManagedSpaceId: null);
            encodedMarker =
                OwnedValidationMarkerCodec.EncodeForOwnedFixture(
                    marker,
                    token);
            await InitializeLegacyAsync(
                encodedMarker,
                token,
                cancellationToken);
            (
                legacyDataRoot,
                namespaceRootIdentity,
                legacyDataRootIdentity
            ) = VerifyInitializedLegacy(
                resolver,
                sandboxRoot,
                sandboxRootIdentity,
                namespaceName);
            tempRoot = EnsureContainedDirectory(
                resolver,
                sandboxRoot,
                sandboxRootIdentity,
                "temp");
            binding = new OwnedLegacyBinding(
                BindingSchema,
                SchemaVersion,
                request.RunId,
                scopeText,
                namespaceName,
                sandboxRoot,
                ToBindingIdentity(sandboxRootIdentity),
                ToBindingIdentity(namespaceRootIdentity),
                sid,
                OwnedValidationLaunchMode.Legacy.ToString(),
                legacyDataRoot,
                ToBindingIdentity(legacyDataRootIdentity),
                DateTimeOffset.UtcNow.ToString("o"));
            await WriteJsonCreateNewAsync(
                bindingPath,
                binding,
                cancellationToken);
        }
        else
        {
            using IRootIdentityHandle resumeSandbox =
                resolver.Resolve(sandboxRoot);
            EnsureAncestry(
                cacheHandle,
                resumeSandbox,
                "owned.prepare_sandbox_outside_cache");
            string canonicalSandbox =
                resumeSandbox.Snapshot.CanonicalPath;
            bindingPath = Path.Combine(
                canonicalSandbox,
                BindingFileName);
            binding = await ReadBindingAsync(
                bindingPath,
                cancellationToken);
            ValidateBinding(
                binding,
                request.RunId,
                resumeSandbox,
                resolver,
                cacheHandle.Snapshot.Identity);
            sandboxRootIdentity =
                resumeSandbox.Snapshot.Identity;
            namespaceRootIdentity =
                ToRootIdentity(binding.NamespaceRootIdentity);
            legacyDataRootIdentity =
                ToRootIdentity(binding.LegacyDataRootIdentity);
            legacyDataRoot = binding.LegacyDataRoot;
            tempRoot = VerifyContainedDirectory(
                resolver,
                sandboxRoot,
                sandboxRootIdentity,
                "temp");
            var marker = new OwnedValidationMarker(
                Guid.ParseExact(binding.ScopeId, "N"),
                binding.NamespaceName,
                binding.SandboxRootLocator,
                sandboxRootIdentity,
                binding.Sid,
                OwnedValidationLaunchMode.Legacy,
                ManagedSpaceId: null);
            encodedMarker =
                OwnedValidationMarkerCodec.EncodeForOwnedFixture(
                    marker,
                    token);
            await VerifyExistingOwnedScopeAsync(
                encodedMarker,
                token,
                cancellationToken);
        }

        using IRootIdentityHandle finalSandboxGuard =
            resolver.Resolve(sandboxRoot);
        EnsureAncestry(
            cacheHandle,
            finalSandboxGuard,
            "owned.prepare_sandbox_outside_cache");
        if (finalSandboxGuard.Snapshot.Identity
            != sandboxRootIdentity)
        {
            throw new SpaceClaimException(
                "owned.prepare_sandbox_identity_mismatch");
        }

        string phaseDirectory = CreatePhaseDirectory(
            resolver,
            sandboxRoot,
            sandboxRootIdentity,
            request.Phase);
        string resultPath = Path.Combine(
            phaseDirectory,
            ResultFileName);
        var result = new OwnedLegacyTestProvisionResult(
            ResultSchema,
            SchemaVersion,
            request.RunId,
            request.Phase,
            resumed,
            binding.ScopeId,
            binding.NamespaceName,
            binding.SandboxRootLocator,
            sandboxRootIdentity,
            namespaceRootIdentity,
            legacyDataRoot,
            legacyDataRootIdentity,
            tempRoot,
            bindingPath,
            resultPath,
            encodedMarker);
        using IRootIdentityHandle resultDirectoryGuard =
            resolver.Resolve(phaseDirectory);
        EnsureAncestry(
            finalSandboxGuard,
            resultDirectoryGuard,
            "owned.prepare_phase_identity");
        await WriteJsonCreateNewAsync(
            resultPath,
            result,
            cancellationToken);
        return result;
    }

    public static string StableCode(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            SpaceClaimException claim => claim.Code,
            LegacyStartupException legacy => legacy.Code,
            UnauthorizedAccessException =>
                "owned.prepare_access_denied",
            IOException => "owned.prepare_io_failed",
            JsonException => "owned.prepare_json_failed",
            _ => "owned.prepare_failed"
        };
    }

    private static async Task InitializeLegacyAsync(
        string encodedMarker,
        string token,
        CancellationToken cancellationToken)
    {
        OwnedValidationLaunchEnvironment? scope = null;
        ILegacyStartupSession? session = null;
        Exception? primary = null;
        try
        {
            scope =
                await OwnedValidationSpaceServicesFactory
                    .CreateExplicitAsync(
                        encodedMarker,
                        token,
                        cancellationToken);
            if (scope.Mode != OwnedValidationLaunchMode.Legacy
                || scope.LegacyDataRoot is not string legacyDataRoot)
            {
                throw new SpaceClaimException(
                    "owned.prepare_legacy_scope_required");
            }
            session = await scope.Coordinator
                .BeginLegacyStartupAsync(
                    legacyDataRoot,
                    cancellationToken);
            await session.CompleteDrainAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            primary = exception;
        }

        var cleanup = new List<Exception>();
        if (session is not null)
        {
            try
            {
                await session.DisposeAsync();
            }
            catch (Exception exception)
            {
                cleanup.Add(exception);
            }
        }
        if (scope is not null)
        {
            try
            {
                scope.Dispose();
            }
            catch (Exception exception)
            {
                cleanup.Add(exception);
            }
        }

        if (cleanup.Count != 0)
        {
            var failures = new List<Exception>(cleanup);
            if (primary is not null)
            {
                failures.Insert(0, primary);
            }
            throw new SpaceClaimException(
                "owned.prepare_cleanup_unknown",
                new AggregateException(failures));
        }
        if (primary is not null)
        {
            System.Runtime.ExceptionServices
                .ExceptionDispatchInfo
                .Capture(primary)
                .Throw();
        }
    }

    private static async Task VerifyExistingOwnedScopeAsync(
        string encodedMarker,
        string token,
        CancellationToken cancellationToken)
    {
        OwnedValidationLaunchEnvironment? scope = null;
        Exception? primary = null;
        try
        {
            scope =
                await OwnedValidationSpaceServicesFactory
                    .CreateExplicitAsync(
                        encodedMarker,
                        token,
                        cancellationToken);
            if (scope.Mode != OwnedValidationLaunchMode.Legacy)
            {
                throw new SpaceClaimException(
                    "owned.prepare_legacy_scope_required");
            }
        }
        catch (Exception exception)
        {
            primary = exception;
        }

        Exception? cleanup = null;
        if (scope is not null)
        {
            try
            {
                scope.Dispose();
            }
            catch (Exception exception)
            {
                cleanup = exception;
            }
        }

        if (cleanup is not null)
        {
            var failures = new List<Exception>
            {
                cleanup
            };
            if (primary is not null)
            {
                failures.Insert(0, primary);
            }
            throw new SpaceClaimException(
                "owned.prepare_cleanup_unknown",
                new AggregateException(failures));
        }
        if (primary is not null)
        {
            System.Runtime.ExceptionServices
                .ExceptionDispatchInfo
                .Capture(primary)
                .Throw();
        }
    }

    private static (
        string LegacyDataRoot,
        RootIdentity NamespaceRootIdentity,
        RootIdentity LegacyDataRootIdentity)
        VerifyInitializedLegacy(
            Win32RootIdentityResolver resolver,
            string sandboxRoot,
            RootIdentity sandboxRootIdentity,
            string namespaceName)
    {
        string legacyDataRoot = Path.Combine(
            sandboxRoot,
            "legacy");
        RootIdentity namespaceIdentity = ObserveDirectChild(
            resolver,
            sandboxRoot,
            sandboxRootIdentity,
            namespaceName,
            "owned.prepare_namespace_unavailable");
        RootIdentity legacyIdentity = ObserveDirectChild(
            resolver,
            sandboxRoot,
            sandboxRootIdentity,
            "legacy",
            "owned.prepare_legacy_root_unavailable");
        return (
            legacyDataRoot,
            namespaceIdentity,
            legacyIdentity);
    }

    private static string EnsureContainedDirectory(
        Win32RootIdentityResolver resolver,
        string sandboxRoot,
        RootIdentity sandboxRootIdentity,
        string leaf)
    {
        string path = Path.Combine(sandboxRoot, leaf);
        if (!Directory.Exists(path))
        {
            var knownPaths = new List<string>
            {
                sandboxRoot
            };
            if (!OwnedSpaceDirectory.TryCreate(path, knownPaths))
            {
                throw new SpaceClaimException(
                    "owned.prepare_directory_exists");
            }
        }
        _ = ObserveDirectChild(
            resolver,
            sandboxRoot,
            sandboxRootIdentity,
            leaf,
            "owned.prepare_directory_unavailable");
        return path;
    }

    private static string VerifyContainedDirectory(
        Win32RootIdentityResolver resolver,
        string sandboxRoot,
        RootIdentity sandboxRootIdentity,
        string leaf)
    {
        _ = ObserveDirectChild(
            resolver,
            sandboxRoot,
            sandboxRootIdentity,
            leaf,
            "owned.prepare_directory_unavailable");
        return Path.Combine(sandboxRoot, leaf);
    }

    private static string CreatePhaseDirectory(
        Win32RootIdentityResolver resolver,
        string sandboxRoot,
        RootIdentity sandboxRootIdentity,
        string phase)
    {
        string phasesRoot = EnsureContainedDirectory(
            resolver,
            sandboxRoot,
            sandboxRootIdentity,
            "phases");
        using IRootIdentityHandle phasesHandle =
            resolver.Resolve(phasesRoot);
        string phaseRoot = Path.Combine(phasesRoot, phase);
        var knownPaths = new List<string>
        {
            sandboxRoot,
            phasesRoot
        };
        if (!OwnedSpaceDirectory.TryCreate(phaseRoot, knownPaths))
        {
            throw new SpaceClaimException(
                "owned.prepare_phase_exists");
        }
        using IRootIdentityHandle phaseHandle =
            resolver.Resolve(phaseRoot);
        EnsureAncestry(
            phasesHandle,
            phaseHandle,
            "owned.prepare_phase_identity");
        return phaseHandle.Snapshot.CanonicalPath;
    }

    private static RootIdentity ObserveDirectChild(
        Win32RootIdentityResolver resolver,
        string parentRoot,
        RootIdentity parentIdentity,
        string leaf,
        string errorCode)
    {
        string path = Path.Combine(parentRoot, leaf);
        try
        {
            using IRootIdentityHandle child = resolver.Resolve(path);
            using IRootIdentityHandle parent =
                resolver.Resolve(parentRoot);
            if (!child.Snapshot.AncestryVerified
                || parent.Snapshot.Identity != parentIdentity
                || !child.Snapshot.AncestorIdentities.Contains(
                    parentIdentity)
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    Path.GetFileName(child.Snapshot.CanonicalPath),
                    leaf))
            {
                throw new SpaceClaimException(errorCode);
            }
            return child.Snapshot.Identity;
        }
        catch (SpaceClaimException exception)
            when (exception.Code
                == "space.requested_directory_not_found")
        {
            throw new SpaceClaimException(errorCode, exception);
        }
        catch (SpaceClaimException)
        {
            throw;
        }
        catch (Exception exception)
            when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or PlatformNotSupportedException)
        {
            throw new SpaceClaimException(errorCode, exception);
        }
    }

    private static void ValidateBinding(
        OwnedLegacyBinding binding,
        string runId,
        IRootIdentityHandle sandbox,
        Win32RootIdentityResolver resolver,
        RootIdentity cacheIdentity)
    {
        if (binding.Schema != BindingSchema
            || binding.SchemaVersion != SchemaVersion
            || binding.RunId != runId
            || binding.Mode !=
                OwnedValidationLaunchMode.Legacy.ToString()
            || string.IsNullOrWhiteSpace(
                binding.NamespaceName)
            || string.IsNullOrWhiteSpace(
                binding.SandboxRootLocator)
            || string.IsNullOrWhiteSpace(binding.Sid)
            || binding.SandboxRootIdentity is null
            || binding.NamespaceRootIdentity is null
            || binding.LegacyDataRootIdentity is null
            || !Guid.TryParseExact(
                binding.ScopeId,
                "N",
                out Guid scopeId)
            || scopeId == Guid.Empty
            || binding.ScopeId != scopeId.ToString("N")
            || binding.NamespaceName
                != "ownedlegacy"
                    + binding.ScopeId[..24]
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(binding.SandboxRootLocator)),
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(
                        sandbox.Snapshot.CanonicalPath)))
            || !StringComparer.OrdinalIgnoreCase.Equals(
                binding.LegacyDataRoot,
                Path.Combine(binding.SandboxRootLocator, "legacy"))
            || !IsSafeIdentifier(binding.NamespaceName))
        {
            throw new SpaceClaimException(
                "owned.prepare_binding_invalid");
        }

        if (CurrentSid() != binding.Sid)
        {
            throw new SpaceClaimException(
                "owned.prepare_sid_mismatch");
        }

        RootIdentity expectedSandbox =
            ToRootIdentity(binding.SandboxRootIdentity);
        if (!sandbox.Snapshot.AncestryVerified
            || !sandbox.Snapshot.AncestorIdentities.Contains(
                cacheIdentity)
            || sandbox.Snapshot.Identity != expectedSandbox)
        {
            throw new SpaceClaimException(
                "owned.prepare_sandbox_identity_mismatch");
        }

        RootIdentity observedNamespace = ObserveDirectChild(
            resolver,
            sandbox.Snapshot.CanonicalPath,
            expectedSandbox,
            binding.NamespaceName,
            "owned.prepare_namespace_identity_mismatch");
        if (observedNamespace
            != ToRootIdentity(binding.NamespaceRootIdentity))
        {
            throw new SpaceClaimException(
                "owned.prepare_namespace_identity_mismatch");
        }

        RootIdentity observedLegacy = ObserveDirectChild(
            resolver,
            sandbox.Snapshot.CanonicalPath,
            expectedSandbox,
            "legacy",
            "owned.prepare_legacy_root_missing");
        if (observedLegacy
            != ToRootIdentity(binding.LegacyDataRootIdentity))
        {
            throw new SpaceClaimException(
                "owned.prepare_legacy_root_identity_mismatch");
        }
    }

    private static async Task<OwnedLegacyBinding> ReadBindingAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var input = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous
                    | FileOptions.SequentialScan
            });
        Win32RootIdentityResolver.RequireExactRegularFile(
            input,
            path);
        if (input.Length is < 2 or > MaximumBindingBytes)
        {
            throw new SpaceClaimException(
                "owned.prepare_binding_missing");
        }
        byte[] bytes = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(bytes, cancellationToken);
        OwnedLegacyBinding? binding =
            JsonSerializer.Deserialize<OwnedLegacyBinding>(
                bytes,
                JsonOptions);
        if (binding is null)
        {
            throw new SpaceClaimException(
                "owned.prepare_binding_invalid");
        }
        return binding;
    }

    private static async Task WriteJsonCreateNewAsync<T>(
        string path,
        T value,
        CancellationToken cancellationToken)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
            value,
            JsonOptions);
        await using var output = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous
                    | FileOptions.WriteThrough
            });
        await output.WriteAsync(bytes, cancellationToken);
        await output.FlushAsync(cancellationToken);
        output.Flush(flushToDisk: true);
    }

    private static void EnsureAncestry(
        IRootIdentityHandle parent,
        IRootIdentityHandle child,
        string errorCode)
    {
        if (!parent.Snapshot.AncestryVerified
            || !child.Snapshot.AncestryVerified
            || !child.Snapshot.AncestorIdentities.Contains(
                parent.Snapshot.Identity))
        {
            throw new SpaceClaimException(errorCode);
        }
    }

    private static string CurrentSid()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new SpaceClaimException(
                "owned.prepare_windows_required");
        }
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        return user.User?.Value
            ?? throw new SpaceClaimException(
                "owned.prepare_current_sid_missing");
    }

    private static void ValidateTokenFormat(string? token)
    {
        if (token is null
            || token.Length != 43
            || token.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not ('-' or '_')))
        {
            throw new SpaceClaimException(
                "owned.prepare_token_invalid");
        }

        byte[] bytes;
        try
        {
            string base64 = token.Replace('-', '+')
                .Replace('_', '/');
            base64 += new string(
                '=',
                (4 - base64.Length % 4) % 4);
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new SpaceClaimException(
                "owned.prepare_token_invalid");
        }

        try
        {
            if (bytes.Length != 32
                || !StringComparer.Ordinal.Equals(
                    ToBase64Url(bytes),
                    token))
            {
                throw new SpaceClaimException(
                    "owned.prepare_token_invalid");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static bool PathEntryExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static string FindWorkspace()
    {
        for (DirectoryInfo? directory =
                 new(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            try
            {
                _ = File.GetAttributes(
                    Path.Combine(directory.FullName, ".git"));
                return directory.FullName;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        throw new SpaceClaimException(
            "owned.prepare_workspace_required");
    }

    private static void RequireSafeIdentifier(
        string value,
        string errorCode)
    {
        if (!IsSafeIdentifier(value))
        {
            throw new SpaceClaimException(errorCode);
        }
    }

    private static bool IsSafeIdentifier(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 64
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character == '-')
        && !IsWindowsDeviceName(value);

    private static bool IsWindowsDeviceName(string value)
    {
        string stem = value.ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4
                && (stem.StartsWith("COM", StringComparison.Ordinal)
                    || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] is >= '1' and <= '9');
    }

    private static OwnedLegacyBindingIdentity ToBindingIdentity(
        RootIdentity identity) =>
        new(identity.VolumeSerialNumber, identity.FileId);

    private static RootIdentity ToRootIdentity(
        OwnedLegacyBindingIdentity? identity)
    {
        if (identity is null
            || string.IsNullOrWhiteSpace(identity.FileId)
            || identity.FileId
                != identity.FileId.ToUpperInvariant())
        {
            throw new SpaceClaimException(
                "owned.prepare_binding_identity_invalid");
        }
        try
        {
            return new RootIdentity(
                identity.VolumeSerialNumber,
                identity.FileId);
        }
        catch (ArgumentException exception)
        {
            throw new SpaceClaimException(
                "owned.prepare_binding_identity_invalid",
                exception);
        }
    }

    private sealed record OwnedLegacyBinding(
        string Schema,
        int SchemaVersion,
        string RunId,
        string ScopeId,
        string NamespaceName,
        string SandboxRootLocator,
        OwnedLegacyBindingIdentity SandboxRootIdentity,
        OwnedLegacyBindingIdentity NamespaceRootIdentity,
        string Sid,
        string Mode,
        string LegacyDataRoot,
        OwnedLegacyBindingIdentity LegacyDataRootIdentity,
        string CreatedUtc);

    private sealed record OwnedLegacyBindingIdentity(
        ulong VolumeSerialNumber,
        string FileId);
}
