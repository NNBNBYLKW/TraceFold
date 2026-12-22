using TraceFold.Media.Desktop.Diagnostics;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Diagnostics;

public sealed class OwnedLegacyTestProvisioningOptionsTests
{
    [Fact]
    public void No_owned_marker_preserves_the_normal_startup_parser_route()
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(
                ["--managed-space-id", "not-consumed-here"]);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.NotRequested,
            result.State);
        Assert.False(result.Requested);
        Assert.Null(result.Options);
        Assert.Equal(
            OwnedLegacyTestProvisioningOptionError.None,
            result.Error);
    }

    [Fact]
    public void Exact_headless_prepare_request_is_ready()
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(
            [
                "--prepare-owned-legacy",
                "--run-id",
                "saad03",
                "--phase",
                "initial"
            ]);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.Ready,
            result.State);
        Assert.True(result.Requested);
        Assert.Equal(
            new OwnedLegacyTestProvisioningOptions(
                "saad03",
                "initial"),
            result.Options);
        Assert.Equal(
            OwnedLegacyTestProvisioningOperation.Prepare,
            result.Options!.Operation);
        Assert.Equal(
            OwnedLegacyTestProvisioningOptionError.None,
            result.Error);
    }

    [Fact]
    public void Exact_storage_validation_request_is_ready()
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(
            [
                "--validate-owned-legacy-storage",
                "--run-id",
                "saad04",
                "--phase",
                "storage-01"
            ]);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.Ready,
            result.State);
        Assert.True(result.Requested);
        Assert.Equal(
            new OwnedLegacyTestProvisioningOptions(
                "saad04",
                "storage-01",
                OwnedLegacyTestProvisioningOperation.ValidateStorage),
            result.Options);
        Assert.Equal(
            OwnedLegacyTestProvisioningOptionError.None,
            result.Error);
    }

    [Fact]
    public void Exact_comic_read_request_is_ready()
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(
            [
                "--validate-owned-legacy-comic-read",
                "--run-id",
                "freshsafe",
                "--phase",
                "comic-read-01"
            ]);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.Ready,
            result.State);
        Assert.True(result.Requested);
        Assert.Equal(
            new OwnedLegacyTestProvisioningOptions(
                "freshsafe",
                "comic-read-01",
                OwnedLegacyTestProvisioningOperation.ValidateComicRead),
            result.Options);
        Assert.Equal(
            OwnedLegacyTestProvisioningOptionError.None,
            result.Error);
    }

    [Fact]
    public void Exact_host_lifecycle_request_is_ready()
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(
            [
                "--validate-owned-legacy-host-lifecycle",
                "--run-id",
                "freshhost",
                "--phase",
                "host-lifecycle-01"
            ]);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.Ready,
            result.State);
        Assert.True(result.Requested);
        Assert.Equal(
            new OwnedLegacyTestProvisioningOptions(
                "freshhost",
                "host-lifecycle-01",
                OwnedLegacyTestProvisioningOperation.ValidateHostLifecycle),
            result.Options);
        Assert.Equal(
            OwnedLegacyTestProvisioningOptionError.None,
            result.Error);
    }

    [Theory]
    [MemberData(nameof(ComicReadInvalidRequests))]
    public void Comic_read_request_fails_closed(
        string[] arguments,
        OwnedLegacyTestProvisioningOptionError expected)
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(arguments);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.Invalid,
            result.State);
        Assert.True(result.Requested);
        Assert.Null(result.Options);
        Assert.Equal(expected, result.Error);
    }

    public static TheoryData<
        string[],
        OwnedLegacyTestProvisioningOptionError>
        ComicReadInvalidRequests =>
        new()
        {
            {
                new[]
                {
                    "--validate-owned-legacy-comic-read",
                    "--run-id",
                    "freshsafe",
                    "--phase",
                    "initial"
                },
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-comic-read",
                    "--run-id",
                    "11",
                    "--phase",
                    "comic-read-01"
                },
                OwnedLegacyTestProvisioningOptionError.StorageRunIdForbidden
            },
            {
                new[]
                {
                    "--validate-owned-legacy-comic-read",
                    "--run-id",
                    "../freshsafe",
                    "--phase",
                    "comic-read-01"
                },
                OwnedLegacyTestProvisioningOptionError.RunIdInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-comic-read",
                    "--run-id",
                    "freshsafe",
                    "--phase",
                    "../comic-read-01"
                },
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-comic-read-extra",
                    "--run-id",
                    "freshsafe",
                    "--phase",
                    "comic-read-01"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--validate-owned-legacy-comic-read",
                    "--run-id",
                    "freshsafe",
                    "--phase",
                    "comic-read-01",
                    "--validate-owned-legacy-storage"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            }
        };

    [Theory]
    [MemberData(nameof(HostLifecycleInvalidRequests))]
    public void Host_lifecycle_request_fails_closed(
        string[] arguments,
        OwnedLegacyTestProvisioningOptionError expected)
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(arguments);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.Invalid,
            result.State);
        Assert.True(result.Requested);
        Assert.Null(result.Options);
        Assert.Equal(expected, result.Error);
    }

    public static TheoryData<
        string[],
        OwnedLegacyTestProvisioningOptionError>
        HostLifecycleInvalidRequests =>
        new()
        {
            {
                new[]
                {
                    "--validate-owned-legacy-host-lifecycle",
                    "--run-id",
                    "freshhost",
                    "--phase",
                    "initial"
                },
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-host-lifecycle",
                    "--run-id",
                    "11",
                    "--phase",
                    "host-lifecycle-01"
                },
                OwnedLegacyTestProvisioningOptionError.StorageRunIdForbidden
            },
            {
                new[]
                {
                    "--validate-owned-legacy-host-lifecycle",
                    "--run-id",
                    "../freshhost",
                    "--phase",
                    "host-lifecycle-01"
                },
                OwnedLegacyTestProvisioningOptionError.RunIdInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-host-lifecycle",
                    "--run-id",
                    "freshhost",
                    "--phase",
                    "../host-lifecycle-01"
                },
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-host-lifecycle-extra",
                    "--run-id",
                    "freshhost",
                    "--phase",
                    "host-lifecycle-01"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--validate-owned-legacy-host-lifecycle",
                    "--run-id",
                    "freshhost",
                    "--phase",
                    "host-lifecycle-01",
                    "--validate-owned-legacy-comic-read"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            }
        };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public void Any_owned_request_fails_closed(
        string[] arguments,
        OwnedLegacyTestProvisioningOptionError expected)
    {
        OwnedLegacyTestProvisioningOptionResult result =
            OwnedLegacyTestProvisioningOptionParser.Parse(arguments);

        Assert.Equal(
            OwnedLegacyTestProvisioningOptionState.Invalid,
            result.State);
        Assert.True(result.Requested);
        Assert.Null(result.Options);
        Assert.Equal(expected, result.Error);
    }

    public static TheoryData<
        string[],
        OwnedLegacyTestProvisioningOptionError> InvalidRequests =>
        new()
        {
            {
                new[] { "--prepare-owned-legacy" },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--validate-owned-legacy-storage",
                    "--run-id",
                    "saad04",
                    "--phase",
                    "initial"
                },
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-storage",
                    "--run-id",
                    "11",
                    "--phase",
                    "storage-01"
                },
                OwnedLegacyTestProvisioningOptionError.StorageRunIdForbidden
            },
            {
                new[]
                {
                    "--validate-owned-legacy-storage",
                    "--run-id",
                    "../saad04",
                    "--phase",
                    "storage-01"
                },
                OwnedLegacyTestProvisioningOptionError.RunIdInvalid
            },
            {
                new[]
                {
                    "--validate-owned-legacy-storage",
                    "--run-id",
                    "saad04",
                    "--phase",
                    "../storage-01"
                },
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid
            },
            {
                new[]
                {
                    "--prepare-owned-legacy",
                    "--run-id",
                    "saad03",
                    "--phase"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--validate-owned-legacy-storage-extra",
                    "--run-id",
                    "saad04",
                    "--phase",
                    "storage-01"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--validate-owned-legacy-storage",
                    "--run-id",
                    "saad04",
                    "--phase",
                    "--run-id"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--validate-owned-legacy-storage",
                    "--run-id",
                    "saad04",
                    "--phase",
                    "storage-01",
                    "--prepare-owned-legacy"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--prepare-owned-legacy",
                    "--phase",
                    "initial",
                    "--run-id",
                    "saad03"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            },
            {
                new[]
                {
                    "--prepare-owned-legacy",
                    "--run-id",
                    "../saad03",
                    "--phase",
                    "initial"
                },
                OwnedLegacyTestProvisioningOptionError.RunIdInvalid
            },
            {
                new[]
                {
                    "--prepare-owned-legacy",
                    "--run-id",
                    "saad03",
                    "--phase",
                    "../initial"
                },
                OwnedLegacyTestProvisioningOptionError.PhaseInvalid
            },
            {
                new[]
                {
                    "--prepare-owned-legacy",
                    "--run-id",
                    "CON",
                    "--phase",
                    "initial"
                },
                OwnedLegacyTestProvisioningOptionError.RunIdInvalid
            },
            {
                new[]
                {
                    "--prepare-owned-legacy-extra",
                    "--run-id",
                    "saad03",
                    "--phase",
                    "initial"
                },
                OwnedLegacyTestProvisioningOptionError.InvalidShape
            }
        };
}
