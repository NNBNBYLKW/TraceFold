using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Grant row configuration only. It is not applied to the current context and
/// a stored grant remains historical evidence rather than live authority.
/// </summary>
internal sealed class AnalysisGrantPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisGrantPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisGrantPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable("analysis_grants");
        row.HasKey(item => new
        {
            item.SpaceId,
            item.GrantId
        });
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.GrantId)
            .HasColumnName("grant_id")
            .ValueGeneratedNever();
        row.Property(item => item.SpaceId)
            .HasColumnName("space_id")
            .ValueGeneratedNever();
        row.Property(item => item.AssetId)
            .HasColumnName("asset_id");
        row.Property(item => item.SourceSha256)
            .HasColumnName("source_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.MetadataVersion)
            .HasColumnName("metadata_version");
        row.Property(item => item.PageOrderVersion)
            .HasColumnName("page_order_version");
        row.Property(item => item.LifecycleVersion)
            .HasColumnName("lifecycle_version");
        row.Property(item => item.LocatorKind)
            .HasColumnName("locator_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisLocatorKind>(
                    value,
                    true))
            .HasMaxLength(32);
        row.Property(item => item.LocatorData)
            .HasColumnName("locator_data")
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.Capabilities)
            .HasColumnName("capabilities")
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.GrantSourceKind)
            .HasColumnName("grant_source_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisGrantSourceKind>(
                    value,
                    true))
            .HasMaxLength(32);
        row.Property(item => item.GrantSourceId)
            .HasColumnName("grant_source_id")
            .IsRequired()
            .HasMaxLength(256);
        row.Property(item => item.SourceRevision)
            .HasColumnName("source_revision");
        row.Property(item => item.AuthorizationRevision)
            .HasColumnName("authorization_revision");
        row.Property(item => item.RestoreGeneration)
            .HasColumnName("restore_generation");
        row.Property(item => item.RevocationGeneration)
            .HasColumnName("revocation_generation");
        row.Property(item => item.IssuedAtUtc)
            .HasColumnName("issued_at_utc");
        row.Property(item => item.ExpiresAtUtc)
            .HasColumnName("expires_at_utc");
        row.Property(item => item.CreatedAtUtc)
            .HasColumnName("created_at_utc");
        row.Property(item => item.RevokedAtUtc)
            .HasColumnName("revoked_at_utc");
        row.Property(item => item.RevocationId)
            .HasColumnName("revocation_id");
        row.HasIndex(item => new
        {
            item.SpaceId,
            item.RevocationId
        })
            .IsUnique();
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
    }
}
