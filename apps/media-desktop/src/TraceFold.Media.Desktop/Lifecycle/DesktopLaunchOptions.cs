using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public enum DesktopLaunchOptionState
{
    Ready,
    Invalid
}

public enum DesktopLaunchOptionError
{
    None,
    SpaceIdMissing,
    SpaceIdInvalid,
    UnknownArgument,
    SpaceIdConflict,
    OwnedValidationMarkerMissing,
    OwnedValidationMarkerInvalid,
    OwnedValidationConflict
}

public sealed record DesktopLaunchOptions
{
    private DesktopLaunchOptions(
        SpaceId? managedSpaceId,
        string? ownedValidationMarker,
        Guid? ownedValidationScopeId)
    {
        if (managedSpaceId is SpaceId spaceId && !spaceId.IsAssigned)
        {
            throw new ArgumentException(
                "space.id_empty",
                nameof(managedSpaceId));
        }
        if (ownedValidationScopeId is Guid scopeId && scopeId == Guid.Empty)
        {
            throw new ArgumentException(
                "owned_validation.scope_empty",
                nameof(ownedValidationScopeId));
        }
        if (ownedValidationMarker is not null
            && (ownedValidationScopeId is not null || managedSpaceId is not null))
        {
            throw new ArgumentException(
                "owned_validation.unverified_request_shape",
                nameof(ownedValidationMarker));
        }

        ManagedSpaceId = managedSpaceId;
        OwnedValidationMarker = ownedValidationMarker;
        OwnedValidationScopeId = ownedValidationScopeId;
    }

    public SpaceId? ManagedSpaceId { get; }
    public string? OwnedValidationMarker { get; }
    public Guid? OwnedValidationScopeId { get; }

    public bool IsManaged => ManagedSpaceId.HasValue;
    public bool IsOwnedValidationRequest => OwnedValidationMarker is not null;
    public bool IsOwnedValidation => OwnedValidationScopeId.HasValue;

    public static DesktopLaunchOptions Legacy { get; } =
        new(
            managedSpaceId: null,
            ownedValidationMarker: null,
            ownedValidationScopeId: null);

    public static DesktopLaunchOptions Managed(SpaceId spaceId) =>
        spaceId.IsAssigned
            ? new(
                spaceId,
                ownedValidationMarker: null,
                ownedValidationScopeId: null)
            : throw new ArgumentException("space.id_empty", nameof(spaceId));

    public static DesktopLaunchOptions OwnedValidation(string marker) =>
        string.IsNullOrWhiteSpace(marker)
            ? throw new ArgumentException(
                "owned_validation.marker_empty",
                nameof(marker))
            : new(
                managedSpaceId: null,
                ownedValidationMarker: marker,
                ownedValidationScopeId: null);

    public DesktopLaunchOptions BindOwnedValidation(
        Guid scopeId,
        SpaceId? managedSpaceId)
    {
        if (OwnedValidationMarker is null)
        {
            throw new InvalidOperationException(
                "owned_validation.marker_request_required");
        }
        if (scopeId == Guid.Empty)
        {
            throw new ArgumentException(
                "owned_validation.scope_empty",
                nameof(scopeId));
        }
        if (managedSpaceId is SpaceId spaceId && !spaceId.IsAssigned)
        {
            throw new ArgumentException(
                "space.id_empty",
                nameof(managedSpaceId));
        }

        return new(managedSpaceId, null, scopeId);
    }
}

public sealed record DesktopLaunchOptionResult(
    DesktopLaunchOptionState State,
    DesktopLaunchOptions? Options,
    DesktopLaunchOptionError Error)
{
    public static DesktopLaunchOptionResult Ready(
        DesktopLaunchOptions options) =>
        new(DesktopLaunchOptionState.Ready, options, DesktopLaunchOptionError.None);

    public static DesktopLaunchOptionResult Invalid(
        DesktopLaunchOptionError error) =>
        new(DesktopLaunchOptionState.Invalid, null, error);
}

public static class DesktopLaunchOptionParser
{
    public const string ManagedSpaceIdArgument = "--managed-space-id";
    public const string OwnedValidationMarkerArgument =
        OwnedValidationMarkerCodec.MarkerArgument;

    public static DesktopLaunchOptionResult Parse(
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count == 0)
        {
            return DesktopLaunchOptionResult.Ready(
                DesktopLaunchOptions.Legacy);
        }

        bool ownedRequested = arguments.Any(argument =>
            StringComparer.Ordinal.Equals(
                argument,
                OwnedValidationMarkerArgument));
        if (ownedRequested)
        {
            if (arguments.Count == 1
                || string.IsNullOrWhiteSpace(arguments[1]))
            {
                return DesktopLaunchOptionResult.Invalid(
                    DesktopLaunchOptionError.OwnedValidationMarkerMissing);
            }
            if (!StringComparer.Ordinal.Equals(
                    arguments[0],
                    OwnedValidationMarkerArgument)
                || arguments.Skip(2).Any(argument =>
                    StringComparer.Ordinal.Equals(
                        argument,
                        OwnedValidationMarkerArgument)
                    || StringComparer.Ordinal.Equals(
                        argument,
                        ManagedSpaceIdArgument)))
            {
                return DesktopLaunchOptionResult.Invalid(
                    DesktopLaunchOptionError.OwnedValidationConflict);
            }
            if (arguments.Count != 2)
            {
                return DesktopLaunchOptionResult.Invalid(
                    DesktopLaunchOptionError.UnknownArgument);
            }

            return DesktopLaunchOptionResult.Ready(
                DesktopLaunchOptions.OwnedValidation(arguments[1]));
        }

        if (!StringComparer.Ordinal.Equals(
                arguments[0],
                ManagedSpaceIdArgument))
        {
            return DesktopLaunchOptionResult.Invalid(
                DesktopLaunchOptionError.UnknownArgument);
        }

        if (arguments.Count == 1
            || string.IsNullOrWhiteSpace(arguments[1]))
        {
            return DesktopLaunchOptionResult.Invalid(
                DesktopLaunchOptionError.SpaceIdMissing);
        }

        if (arguments.Skip(2).Any(argument =>
                StringComparer.Ordinal.Equals(
                    argument,
                    ManagedSpaceIdArgument)))
        {
            return DesktopLaunchOptionResult.Invalid(
                DesktopLaunchOptionError.SpaceIdConflict);
        }

        if (arguments.Count != 2)
        {
            return DesktopLaunchOptionResult.Invalid(
                DesktopLaunchOptionError.UnknownArgument);
        }

        if (!SpaceId.TryParse(arguments[1], out SpaceId spaceId))
        {
            return DesktopLaunchOptionResult.Invalid(
                DesktopLaunchOptionError.SpaceIdInvalid);
        }

        return DesktopLaunchOptionResult.Ready(
            DesktopLaunchOptions.Managed(spaceId));
    }
}

public static class DesktopInstanceKeyPolicy
{
    public const string LegacyKey = "TraceFold.MediaDesktop";
    public const string RecoveryKey = "TraceFold.MediaDesktop.Recovery";
    public const string ManagedKeyPrefix =
        "TraceFold.MediaDesktop.Space.";
    public const string OwnedKeyPrefix =
        "TraceFold.MediaDesktop.Owned.";

    public static string For(DesktopLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.OwnedValidationScopeId is Guid ownedScopeId)
        {
            string scope = ownedScopeId.ToString("N");
            return options.ManagedSpaceId is SpaceId ownedManagedSpaceId
                ? OwnedKeyPrefix + scope + ".Space."
                    + ownedManagedSpaceId.Value.ToString("N")
                : OwnedKeyPrefix + scope;
        }
        if (options.ManagedSpaceId is not SpaceId spaceId)
        {
            return LegacyKey;
        }

        return spaceId.IsAssigned
            ? ManagedKeyPrefix + spaceId.Value.ToString("N")
            : throw new ArgumentException(
                "space.id_empty",
                nameof(options));
    }

    internal static string ForOwnedRecovery(
        DesktopLaunchOptions options,
        Guid scopeId,
        string namespaceName)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (scopeId == Guid.Empty)
        {
            throw new ArgumentException(
                "owned_validation.scope_empty",
                nameof(scopeId));
        }
        if (string.IsNullOrWhiteSpace(namespaceName))
        {
            throw new ArgumentException(
                "owned_validation.namespace_empty",
                nameof(namespaceName));
        }
        if (options.ManagedSpaceId is not SpaceId spaceId
            || !spaceId.IsAssigned)
        {
            throw new ArgumentException(
                "space.id_empty",
                nameof(options));
        }

        string material =
            $"{scopeId:N}:{namespaceName.Length}:{namespaceName}:{spaceId.Value:N}";
        byte[] digest = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(material));
        return OwnedKeyPrefix + "Recovery."
            + Convert.ToHexString(digest);
    }
}
