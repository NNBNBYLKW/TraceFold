namespace TraceFold.Media.Desktop.Diagnostics;

public enum OwnedLegacyTestProvisioningOperation
{
    Prepare,
    ValidateStorage,
    ValidateComicRead,
    ValidateHostLifecycle
}

public enum OwnedLegacyTestProvisioningOptionState
{
    NotRequested,
    Ready,
    Invalid
}

public enum OwnedLegacyTestProvisioningOptionError
{
    None,
    InvalidShape,
    RunIdInvalid,
    StorageRunIdForbidden,
    PhaseInvalid
}

public sealed record OwnedLegacyTestProvisioningOptions(
    string RunId,
    string Phase,
    OwnedLegacyTestProvisioningOperation Operation =
        OwnedLegacyTestProvisioningOperation.Prepare);

public sealed record OwnedLegacyTestProvisioningOptionResult(
    OwnedLegacyTestProvisioningOptionState State,
    OwnedLegacyTestProvisioningOptions? Options,
    OwnedLegacyTestProvisioningOptionError Error)
{
    public bool Requested =>
        State != OwnedLegacyTestProvisioningOptionState.NotRequested;

    public static OwnedLegacyTestProvisioningOptionResult NotRequested() =>
        new(
            OwnedLegacyTestProvisioningOptionState.NotRequested,
            Options: null,
            OwnedLegacyTestProvisioningOptionError.None);

    public static OwnedLegacyTestProvisioningOptionResult Ready(
        OwnedLegacyTestProvisioningOptions options) =>
        new(
            OwnedLegacyTestProvisioningOptionState.Ready,
            options,
            OwnedLegacyTestProvisioningOptionError.None);

    public static OwnedLegacyTestProvisioningOptionResult Invalid(
        OwnedLegacyTestProvisioningOptionError error) =>
        new(
            OwnedLegacyTestProvisioningOptionState.Invalid,
            Options: null,
            error);
}

public static class OwnedLegacyTestProvisioningOptionParser
{
    public const string PrepareArgument = "--prepare-owned-legacy";
    public const string ValidateStorageArgument =
        "--validate-owned-legacy-storage";
    public const string ValidateComicReadArgument =
        "--validate-owned-legacy-comic-read";
    public const string ValidateHostLifecycleArgument =
        "--validate-owned-legacy-host-lifecycle";
    public const string RunIdArgument = "--run-id";
    public const string PhaseArgument = "--phase";

    public static OwnedLegacyTestProvisioningOptionResult Parse(
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        bool prepareRequested = arguments.Any(argument =>
            argument is not null
            && argument.StartsWith(PrepareArgument, StringComparison.Ordinal));
        bool storageRequested = arguments.Any(argument =>
            argument is not null
            && argument.StartsWith(
                ValidateStorageArgument,
                StringComparison.Ordinal));
        bool comicReadRequested = arguments.Any(argument =>
            argument is not null
            && argument.StartsWith(
                ValidateComicReadArgument,
                StringComparison.Ordinal));
        bool hostLifecycleRequested = arguments.Any(argument =>
            argument is not null
            && argument.StartsWith(
                ValidateHostLifecycleArgument,
                StringComparison.Ordinal));
        int requestedCount = (prepareRequested ? 1 : 0)
            + (storageRequested ? 1 : 0)
            + (comicReadRequested ? 1 : 0)
            + (hostLifecycleRequested ? 1 : 0);
        if (requestedCount == 0)
        {
            return OwnedLegacyTestProvisioningOptionResult.NotRequested();
        }

        if (requestedCount != 1)
        {
            return OwnedLegacyTestProvisioningOptionResult.Invalid(
                OwnedLegacyTestProvisioningOptionError.InvalidShape);
        }

        OwnedLegacyTestProvisioningOperation operation =
            hostLifecycleRequested
                ? OwnedLegacyTestProvisioningOperation.ValidateHostLifecycle
                : comicReadRequested
                    ? OwnedLegacyTestProvisioningOperation.ValidateComicRead
                    : storageRequested
                        ? OwnedLegacyTestProvisioningOperation.ValidateStorage
                        : OwnedLegacyTestProvisioningOperation.Prepare;
        string marker = operation switch
        {
            OwnedLegacyTestProvisioningOperation.ValidateHostLifecycle =>
                ValidateHostLifecycleArgument,
            OwnedLegacyTestProvisioningOperation.ValidateComicRead =>
                ValidateComicReadArgument,
            OwnedLegacyTestProvisioningOperation.ValidateStorage =>
                ValidateStorageArgument,
            _ => PrepareArgument
        };

        if (arguments.Count != 5
            || arguments.Any(argument => string.IsNullOrWhiteSpace(argument))
            || !StringComparer.Ordinal.Equals(arguments[0], marker)
            || !StringComparer.Ordinal.Equals(arguments[1], RunIdArgument)
            || !StringComparer.Ordinal.Equals(arguments[3], PhaseArgument)
            || IsControlArgument(arguments[2])
            || IsControlArgument(arguments[4]))
        {
            return OwnedLegacyTestProvisioningOptionResult.Invalid(
                OwnedLegacyTestProvisioningOptionError.InvalidShape);
        }

        if (!IsSafeIdentifier(arguments[2]))
        {
            return OwnedLegacyTestProvisioningOptionResult.Invalid(
                OwnedLegacyTestProvisioningOptionError.RunIdInvalid);
        }

        if (!IsSafeIdentifier(arguments[4])
            || operation != OwnedLegacyTestProvisioningOperation.Prepare
            && StringComparer.Ordinal.Equals(arguments[4], "initial"))
        {
            return OwnedLegacyTestProvisioningOptionResult.Invalid(
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid);
        }

        if (operation is
                OwnedLegacyTestProvisioningOperation.ValidateStorage
                or OwnedLegacyTestProvisioningOperation.ValidateComicRead
                or OwnedLegacyTestProvisioningOperation.ValidateHostLifecycle
            && StringComparer.Ordinal.Equals(arguments[2], "11"))
        {
            return OwnedLegacyTestProvisioningOptionResult.Invalid(
                OwnedLegacyTestProvisioningOptionError.StorageRunIdForbidden);
        }

        return OwnedLegacyTestProvisioningOptionResult.Ready(
            new OwnedLegacyTestProvisioningOptions(
                arguments[2],
                arguments[4],
                operation));
    }

    private static bool IsControlArgument(string value) =>
        value.StartsWith(PrepareArgument, StringComparison.Ordinal)
        || value.StartsWith(ValidateStorageArgument, StringComparison.Ordinal)
        || value.StartsWith(ValidateComicReadArgument, StringComparison.Ordinal)
        || value.StartsWith(ValidateHostLifecycleArgument, StringComparison.Ordinal)
        || StringComparer.Ordinal.Equals(value, RunIdArgument)
        || StringComparer.Ordinal.Equals(value, PhaseArgument);

    private static bool IsSafeIdentifier(string value) =>
        value.Length is >= 1 and <= 64
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character == '-')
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
}
