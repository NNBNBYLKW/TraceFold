using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class MigrationSnapshotModelTests
{
    [Fact]
    public void Production_snapshot_builds_software_package_inverse()
    {
        Assembly assembly = typeof(DatabaseInitializer).Assembly;
        Type snapshotType = assembly.GetType(
            "TraceFold.Media.Infrastructure.Persistence.Migrations."
            + "MediaDesktopDbContextModelSnapshot",
            throwOnError: true)!;
        ModelSnapshot snapshot = Assert.IsAssignableFrom<ModelSnapshot>(
            Activator.CreateInstance(
                snapshotType,
                nonPublic: true));

        IModel model = snapshot.Model;
        IEntityType asset = FindEntity(
            model,
            "TraceFold.Media.Infrastructure.Persistence.MediaAssetRow");
        IEntityType package = FindEntity(
            model,
            "TraceFold.Media.Infrastructure.Persistence.SoftwarePackageRow");
        INavigation inverse = Assert.IsAssignableFrom<INavigation>(
            asset.FindNavigation("SoftwarePackage"));
        INavigation dependent = Assert.IsAssignableFrom<INavigation>(
            package.FindNavigation("Asset"));

        Assert.Same(package, inverse.TargetEntityType);
        Assert.Same(asset, dependent.TargetEntityType);
        Assert.Same(dependent, inverse.Inverse);
        Assert.Same(inverse, dependent.Inverse);

        IForeignKey relationship = Assert.Single(
            package.GetForeignKeys(),
            foreignKey => ReferenceEquals(
                foreignKey.PrincipalEntityType,
                asset));
        Assert.True(relationship.IsUnique);
        Assert.Same(dependent, relationship.DependentToPrincipal);
        Assert.Same(inverse, relationship.PrincipalToDependent);
        Assert.Equal(
            new[] { "AssetId" },
            relationship.Properties.Select(property => property.Name));
        Assert.Equal(
            new[] { "Id" },
            relationship.PrincipalKey.Properties.Select(
                property => property.Name));
    }

    [Fact]
    public void Production_snapshot_models_ebook_progress_identity_and_restrict_fk()
    {
        Assembly assembly = typeof(DatabaseInitializer).Assembly;
        Type snapshotType = assembly.GetType(
            "TraceFold.Media.Infrastructure.Persistence.Migrations."
            + "MediaDesktopDbContextModelSnapshot",
            throwOnError: true)!;
        ModelSnapshot snapshot = Assert.IsAssignableFrom<ModelSnapshot>(
            Activator.CreateInstance(
                snapshotType,
                nonPublic: true));
        IModel model = snapshot.Model;
        IEntityType progress = FindEntity(
            model,
            "TraceFold.Media.Infrastructure.Persistence.EBookReaderProgressRow");
        IEntityType asset = FindEntity(
            model,
            "TraceFold.Media.Infrastructure.Persistence.MediaAssetRow");

        Assert.Equal("ebook_reading_progress", progress.GetTableName());
        IKey primaryKey = Assert.IsAssignableFrom<IKey>(
            progress.FindPrimaryKey());
        Assert.Equal(
            ["Id"],
            primaryKey.Properties.Select(property => property.Name));
        IIndex uniqueIdentity = Assert.Single(
            progress.GetIndexes(),
            index => index.IsUnique);
        Assert.Equal(
            ["AssetId", "SourceLength", "SourceSha256", "Format"],
            uniqueIdentity.Properties.Select(property => property.Name));
        IForeignKey foreignKey = Assert.Single(
            progress.GetForeignKeys(),
            key => ReferenceEquals(
                key.PrincipalEntityType,
                asset));
        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
        Assert.Contains(
            progress.GetCheckConstraints(),
            constraint =>
                constraint.Name
                    == "CK_ebook_reading_progress_position");
    }

    private static IEntityType FindEntity(
        IModel model,
        string name) =>
        model.FindEntityType(name)
        ?? throw new Xunit.Sdk.XunitException(
            "Production model entity was not found: " + name);
}
