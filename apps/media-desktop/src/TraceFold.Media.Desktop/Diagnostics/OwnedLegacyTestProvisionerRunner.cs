using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Diagnostics;

public static class OwnedLegacyTestProvisionerRunner
{
    public static int Run(
        OwnedLegacyTestProvisioningOptionResult parsed)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        if (parsed.State
                != OwnedLegacyTestProvisioningOptionState.Ready
            || parsed.Options is not
                OwnedLegacyTestProvisioningOptions options)
        {
            WriteFailure(
                "owned.prepare_invalid_request",
                exceptionType: null,
                hResult: null);
            return 2;
        }

        string? token = null;
        try
        {
            token = Environment.GetEnvironmentVariable(
                OwnedValidationMarkerCodec.TokenEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(token))
            {
                WriteFailure(
                    options.Operation switch
                    {
                        OwnedLegacyTestProvisioningOperation.ValidateStorage =>
                            "owned.storage_token_missing",
                        OwnedLegacyTestProvisioningOperation.ValidateComicRead =>
                            "owned.comic_token_missing",
                        OwnedLegacyTestProvisioningOperation.ValidateHostLifecycle =>
                            "owned.host_lifecycle_token_missing",
                        _ => "owned.prepare_token_missing"
                    },
                    exceptionType: null,
                    hResult: null);
                return 2;
            }

            return options.Operation switch
            {
                OwnedLegacyTestProvisioningOperation.Prepare =>
                    RunPrepare(options, token),
                OwnedLegacyTestProvisioningOperation.ValidateStorage =>
                    RunStorageValidation(options, token),
                OwnedLegacyTestProvisioningOperation.ValidateComicRead =>
                    RunComicReadValidation(options, token),
                OwnedLegacyTestProvisioningOperation.ValidateHostLifecycle =>
                    RunHostLifecycleValidation(options, token),
                _ => InvalidOperation()
            };
        }
        catch (Exception exception)
        {
            WriteFailure(
                options.Operation switch
                {
                    OwnedLegacyTestProvisioningOperation.ValidateStorage =>
                        OwnedLegacyStorageValidator.StableCode(exception),
                    OwnedLegacyTestProvisioningOperation.ValidateComicRead =>
                        OwnedLegacyComicReadScenario.StableCode(exception),
                    OwnedLegacyTestProvisioningOperation.ValidateHostLifecycle =>
                        OwnedLegacyComicReadScenario.StableCode(exception),
                    _ => OwnedLegacyTestProvisioner.StableCode(exception)
                },
                exception.GetType().FullName,
                exception.HResult);
            return 1;
        }
        finally
        {
            token = null;
        }
    }

    private static int RunPrepare(
        OwnedLegacyTestProvisioningOptions options,
        string token)
    {
        OwnedLegacyTestProvisionResult result =
            OwnedLegacyTestProvisioner
                .PrepareAsync(
                    new OwnedLegacyTestProvisionRequest(
                        options.RunId,
                        options.Phase),
                    token,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        WriteResultPath(
            "OWNED-LEGACY-PROVISION-RESULT",
            result.ResultPath);
        return 0;
    }

    private static int RunStorageValidation(
        OwnedLegacyTestProvisioningOptions options,
        string token)
    {
        OwnedLegacyStorageValidationOutcome outcome =
            OwnedLegacyStorageValidator
                .ValidateAsync(
                    new OwnedLegacyStorageValidationRequest(
                        options.RunId,
                        options.Phase),
                    token,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        WriteResultPath(
            "OWNED-LEGACY-STORAGE-VALIDATION-RESULT",
            outcome.ResultPath);
        if (!outcome.Ready)
        {
            WriteFailure(
                outcome.ErrorCode ?? "owned.storage_failed",
                outcome.ExceptionType,
                outcome.HResult);
            return 1;
        }

        return 0;
    }

    private static int RunComicReadValidation(
        OwnedLegacyTestProvisioningOptions options,
        string token)
    {
        OwnedLegacyComicReadOutcome outcome =
            OwnedLegacyComicReadScenario
                .ValidateAsync(
                    new OwnedLegacyComicReadRequest(
                        options.RunId,
                        options.Phase),
                    token,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        WriteResultPath(
            "OWNED-LEGACY-COMIC-READ-RESULT",
            outcome.ResultPath);
        if (!outcome.Ready)
        {
            WriteFailure(
                outcome.ErrorCode ?? "owned.comic_failed",
                outcome.ExceptionType,
                outcome.HResult);
            return 1;
        }

        return 0;
    }

    private static int RunHostLifecycleValidation(
        OwnedLegacyTestProvisioningOptions options,
        string token)
    {
        OwnedLegacyStorageValidationOutcome outcome =
            OwnedLegacyStorageValidator
                .ValidateHostLifecycleAsync(
                    new OwnedLegacyHostLifecycleRequest(
                        options.RunId,
                        options.Phase),
                    token,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        WriteResultPath(
            "OWNED-LEGACY-HOST-LIFECYCLE-RESULT",
            outcome.ResultPath);
        if (!outcome.Ready)
        {
            WriteFailure(
                outcome.ErrorCode
                    ?? "owned.host_lifecycle_failed",
                outcome.ExceptionType,
                outcome.HResult);
            return 1;
        }

        return 0;
    }

    private static int InvalidOperation()
    {
        WriteFailure(
            "owned.prepare_invalid_operation",
            exceptionType: null,
            hResult: null);
        return 2;
    }

    private static void WriteResultPath(
        string name,
        string resultPath)
    {
        try
        {
            Console.Out.WriteLine(name + "=" + resultPath);
            Console.Out.Flush();
        }
        catch
        {
        }
    }

    private static void WriteFailure(
        string code,
        string? exceptionType,
        int? hResult)
    {
        try
        {
            Console.Error.WriteLine(
                "OwnedLegacyTestProvisionFailure"
                + " Code=" + code
                + " ExceptionType=" + (exceptionType ?? "none")
                + " HResult="
                + (hResult is int value
                    ? "0x" + value.ToString("X8")
                    : "none"));
            Console.Error.Flush();
        }
        catch
        {
        }
    }
}
