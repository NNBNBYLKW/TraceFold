using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopLaunchOptionsTests
{
    private const string SpaceIdText =
        "11111111-2222-3333-4444-555555555555";

    [Fact]
    public void No_arguments_preserve_legacy_launch_and_instance_key()
    {
        DesktopLaunchOptionResult result =
            DesktopLaunchOptionParser.Parse([]);

        Assert.Equal(DesktopLaunchOptionState.Ready, result.State);
        Assert.Equal(DesktopLaunchOptionError.None, result.Error);
        DesktopLaunchOptions options =
            Assert.IsType<DesktopLaunchOptions>(result.Options);
        Assert.False(options.IsManaged);
        Assert.Equal(
            "TraceFold.MediaDesktop",
            DesktopInstanceKeyPolicy.For(options));
    }

    [Fact]
    public void Canonical_space_id_enables_deterministic_managed_key()
    {
        DesktopLaunchOptionResult result = DesktopLaunchOptionParser.Parse(
            ["--managed-space-id", SpaceIdText]);

        Assert.Equal(DesktopLaunchOptionState.Ready, result.State);
        Assert.Equal(DesktopLaunchOptionError.None, result.Error);
        DesktopLaunchOptions options =
            Assert.IsType<DesktopLaunchOptions>(result.Options);
        Assert.True(options.IsManaged);
        Assert.Equal(
            SpaceIdText,
            options.ManagedSpaceId.GetValueOrDefault().ToString());
        string key = DesktopInstanceKeyPolicy.For(options);
        Assert.Equal(
            "TraceFold.MediaDesktop.Space."
            + "11111111222233334444555555555555",
            key);
        Assert.Equal(
            key,
            DesktopInstanceKeyPolicy.For(DesktopLaunchOptions.Managed(
                SpaceId.Parse(SpaceIdText))));
    }

    [Fact]
    public void Different_space_ids_use_different_instance_keys()
    {
        string first = DesktopInstanceKeyPolicy.For(
            DesktopLaunchOptions.Managed(SpaceId.Parse(SpaceIdText)));
        string second = DesktopInstanceKeyPolicy.For(
            DesktopLaunchOptions.Managed(SpaceId.Parse(
                "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));

        Assert.NotEqual(first, second);
        Assert.NotEqual(DesktopInstanceKeyPolicy.LegacyKey, first);
        Assert.NotEqual(DesktopInstanceKeyPolicy.LegacyKey, second);
    }

    [Fact]
    public void Owned_validation_scope_is_required_before_instance_keys()
    {
        DesktopLaunchOptionResult result = DesktopLaunchOptionParser.Parse(
            ["--owned-validation-marker", "signed-marker"]);
        DesktopLaunchOptions request =
            Assert.IsType<DesktopLaunchOptions>(result.Options);

        Assert.True(request.IsOwnedValidationRequest);
        Assert.False(request.IsOwnedValidation);

        Guid scopeId = Guid.Parse(
            "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
        DesktopLaunchOptions legacy =
            request.BindOwnedValidation(scopeId, managedSpaceId: null);
        DesktopLaunchOptions managed = request.BindOwnedValidation(
            scopeId,
            SpaceId.Parse(SpaceIdText));

        Assert.True(legacy.IsOwnedValidation);
        Assert.False(legacy.IsManaged);
        Assert.Equal(
            "TraceFold.MediaDesktop.Owned."
            + "aaaaaaaabbbb4ccc8dddeeeeeeeeeeee",
            DesktopInstanceKeyPolicy.For(legacy));
        Assert.True(managed.IsOwnedValidation);
        Assert.True(managed.IsManaged);
        Assert.Equal(
            "TraceFold.MediaDesktop.Owned."
            + "aaaaaaaabbbb4ccc8dddeeeeeeeeeeee.Space."
            + "11111111222233334444555555555555",
            DesktopInstanceKeyPolicy.For(managed));
        Assert.NotEqual(
            DesktopInstanceKeyPolicy.LegacyKey,
            DesktopInstanceKeyPolicy.For(legacy));
        Assert.NotEqual(
            "TraceFold.MediaDesktop.Space."
            + "11111111222233334444555555555555",
            DesktopInstanceKeyPolicy.For(managed));
        DesktopLaunchOptions siblingScope = request.BindOwnedValidation(
            Guid.Parse("bbbbbbbb-cccc-4ddd-8eee-ffffffffffff"),
            managedSpaceId: null);
        Assert.NotEqual(
            DesktopInstanceKeyPolicy.For(legacy),
            DesktopInstanceKeyPolicy.For(siblingScope));
    }

    [Fact]
    public void Unassigned_space_id_cannot_create_a_managed_key()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => DesktopLaunchOptions.Managed(default));

        Assert.Equal("spaceId", error.ParamName);
    }

    [Fact]
    public void Owned_recovery_key_is_isolated_by_scope_namespace_and_space()
    {
        DesktopLaunchOptions request =
            Assert.IsType<DesktopLaunchOptions>(
                DesktopLaunchOptionParser.Parse(
                    ["--owned-validation-marker", "signed-marker"])
                    .Options);
        Guid scopeId = Guid.Parse(
            "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
        SpaceId spaceId = SpaceId.Parse(SpaceIdText);
        DesktopLaunchOptions options =
            request.BindOwnedValidation(scopeId, spaceId);

        string first = DesktopInstanceKeyPolicy.ForOwnedRecovery(
            options,
            scopeId,
            "namespace-one");
        string same = DesktopInstanceKeyPolicy.ForOwnedRecovery(
            options,
            scopeId,
            "namespace-one");
        string otherNamespace =
            DesktopInstanceKeyPolicy.ForOwnedRecovery(
                options,
                scopeId,
                "namespace-two");
        string otherScope =
            DesktopInstanceKeyPolicy.ForOwnedRecovery(
                options,
                Guid.Parse(
                    "bbbbbbbb-cccc-4ddd-8eee-ffffffffffff"),
                "namespace-one");
        DesktopLaunchOptions otherSpace = request.BindOwnedValidation(
            scopeId,
            SpaceId.Parse(
                "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
        string otherSpaceKey = DesktopInstanceKeyPolicy.ForOwnedRecovery(
            otherSpace,
            scopeId,
            "namespace-one");

        Assert.Equal(first, same);
        Assert.NotEqual(DesktopInstanceKeyPolicy.RecoveryKey, first);
        Assert.NotEqual(first, otherNamespace);
        Assert.NotEqual(first, otherScope);
        Assert.NotEqual(first, otherSpaceKey);
        Assert.StartsWith(
            DesktopInstanceKeyPolicy.OwnedKeyPrefix + "Recovery.",
            first,
            StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(
            () => DesktopInstanceKeyPolicy.ForOwnedRecovery(
                request,
                scopeId,
                "namespace-one"));
        Assert.Throws<ArgumentException>(
            () => DesktopInstanceKeyPolicy.ForOwnedRecovery(
                options,
                scopeId,
                " "));
        Assert.Throws<ArgumentException>(
            () => DesktopInstanceKeyPolicy.ForOwnedRecovery(
                options,
                Guid.Empty,
                "namespace-one"));
    }

    [Theory]
    [InlineData(
        new[] { "--managed-space-id" },
        DesktopLaunchOptionError.SpaceIdMissing)]
    [InlineData(
        new[] { "--managed-space-id", "" },
        DesktopLaunchOptionError.SpaceIdMissing)]
    [InlineData(
        new[] { "--managed-space-id", "../relative-space" },
        DesktopLaunchOptionError.SpaceIdInvalid)]
    [InlineData(
        new[] { "--managed-space-id", "00000000-0000-0000-0000-000000000000" },
        DesktopLaunchOptionError.SpaceIdInvalid)]
    [InlineData(
        new[] { "--managed-space-id", "11111111-2222-3333-4444-55555555555A" },
        DesktopLaunchOptionError.SpaceIdInvalid)]
    [InlineData(
        new[] { "--managed-space-id", SpaceIdText, "--managed-root", "relative" },
        DesktopLaunchOptionError.UnknownArgument)]
    [InlineData(
        new[]
        {
            "--managed-space-id",
            SpaceIdText,
            "--managed-space-id",
            "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
        },
        DesktopLaunchOptionError.SpaceIdConflict)]
    [InlineData(
        new[] { "--owned-validation-marker" },
        DesktopLaunchOptionError.OwnedValidationMarkerMissing)]
    [InlineData(
        new[] { "--owned-validation-marker", "" },
        DesktopLaunchOptionError.OwnedValidationMarkerMissing)]
    [InlineData(
        new[]
        {
            "--owned-validation-marker",
            "signed-marker",
            "--managed-space-id",
            SpaceIdText
        },
        DesktopLaunchOptionError.OwnedValidationConflict)]
    [InlineData(
        new[]
        {
            "--managed-space-id",
            SpaceIdText,
            "--owned-validation-marker",
            "signed-marker"
        },
        DesktopLaunchOptionError.OwnedValidationConflict)]
    [InlineData(
        new[]
        {
            "--owned-validation-marker",
            "signed-marker",
            "--owned-validation-marker",
            "different-marker"
        },
        DesktopLaunchOptionError.OwnedValidationConflict)]
    [InlineData(
        new[]
        {
            "--owned-validation-marker",
            "signed-marker",
            "unexpected"
        },
        DesktopLaunchOptionError.UnknownArgument)]
    public void Invalid_launch_arguments_are_typed(
        string[] arguments,
        DesktopLaunchOptionError expected)
    {
        DesktopLaunchOptionResult result =
            DesktopLaunchOptionParser.Parse(arguments);

        Assert.Equal(DesktopLaunchOptionState.Invalid, result.State);
        Assert.Equal(expected, result.Error);
        Assert.Null(result.Options);
    }

    [Fact]
    public void Non_managed_unknown_arguments_do_not_fall_back_to_legacy()
    {
        DesktopLaunchOptionResult result =
            DesktopLaunchOptionParser.Parse(["--unknown"]);

        Assert.Equal(DesktopLaunchOptionState.Invalid, result.State);
        Assert.Equal(
            DesktopLaunchOptionError.UnknownArgument,
            result.Error);
        Assert.Null(result.Options);
    }
}
