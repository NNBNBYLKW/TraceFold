using System.Security.Cryptography;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class OwnedValidationManagedPreflightTests
{
    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Managed_owned_validation_accepts_signed_transport_and_rejects_wrong_token()
    {
        string? statePath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_MANAGED_PREFLIGHT_STATE");
        string? token = Environment.GetEnvironmentVariable(
            "TRACEFOLD_S1_MANAGED_PREFLIGHT_TOKEN");
        if (string.IsNullOrWhiteSpace(statePath)
            || string.IsNullOrWhiteSpace(token))
        {
            Assert.Skip(
                "Prepared managed state and its process-local token are required.");
        }
        Assert.True(Path.IsPathFullyQualified(statePath));
        Assert.True(File.Exists(statePath));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);

        using JsonDocument state = JsonDocument.Parse(
            await File.ReadAllTextAsync(
                statePath,
                TestContext.Current.CancellationToken));
        string encodedMarker = state.RootElement
            .GetProperty("managedMarker")
            .GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no signed marker.");
        Guid expectedSpaceId = Guid.Parse(
            state.RootElement.GetProperty("managedSpaceId").GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no managed space id."));
        string expectedRoot = state.RootElement
            .GetProperty("managedRoot")
            .GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no managed root.");
        string expectedSandboxRoot = state.RootElement
            .GetProperty("sandboxRoot")
            .GetString()
            ?? throw new InvalidOperationException(
                "Prepared state has no sandbox root.");
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        OwnedValidationMarker marker =
            OwnedValidationMarkerCodec.DecodeAndVerify(
                encodedMarker,
                token);
        Assert.Equal(OwnedValidationLaunchMode.Managed, marker.Mode);
        Assert.Equal(expectedSpaceId, marker.ManagedSpaceId?.Value);

        DesktopLaunchOptionResult parsed =
            DesktopLaunchOptionParser.Parse(
                [
                    OwnedValidationMarkerCodec.MarkerArgument,
                    encodedMarker
                ]);
        Assert.Equal(DesktopLaunchOptionState.Ready, parsed.State);
        Assert.True(parsed.Options?.IsOwnedValidationRequest);
        Assert.Equal(
            encodedMarker,
            parsed.Options?.OwnedValidationMarker);

        OwnedValidationLaunchEnvironment environment =
            await OwnedValidationSpaceServicesFactory
                .CreateExplicitForRecoveryAsync(
                    encodedMarker,
                    token,
                    cancellationToken);
        DesktopOwnedValidationLaunch? launch = null;
        try
        {
            Assert.Equal(
                OwnedValidationLaunchMode.Managed,
                environment.Mode);
            Assert.Equal(
                expectedSpaceId,
                environment.ManagedSpaceId?.Value);
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(expectedSandboxRoot),
                Path.TrimEndingDirectorySeparator(
                    environment.VerifiedSandboxRoot),
                ignoreCase: true);

            SpaceContext context =
                await environment.Coordinator
                    .ResolveRegisteredReadyAsync(
                        environment.ManagedSpaceId!.Value,
                        cancellationToken);
            Assert.Equal(expectedSpaceId, context.SpaceId.Value);
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(expectedRoot),
                Path.TrimEndingDirectorySeparator(
                    context.DataRoot.CanonicalPath),
                ignoreCase: true);

            launch = new DesktopOwnedValidationLaunch(
                environment,
                token);
            launch.BindVerifiedManagedContext(context);
            Assert.Same(
                context,
                launch.VerifiedManagedContext);

            byte[] wrongBytes =
                RandomNumberGenerator.GetBytes(32);
            string wrongToken = Convert.ToBase64String(wrongBytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            CryptographicOperations.ZeroMemory(wrongBytes);
            Assert.NotEqual(token, wrongToken);
            SpaceClaimException rejected =
                Assert.Throws<SpaceClaimException>(() =>
                    OwnedValidationMarkerCodec.DecodeAndVerify(
                        encodedMarker,
                        wrongToken));
            Assert.Equal(
                "space.owned_validation_proof_mismatch",
                rejected.Code);
        }
        finally
        {
            if (launch is not null)
            {
                launch.Dispose();
            }
            else
            {
                environment.Dispose();
            }
        }
    }
}
