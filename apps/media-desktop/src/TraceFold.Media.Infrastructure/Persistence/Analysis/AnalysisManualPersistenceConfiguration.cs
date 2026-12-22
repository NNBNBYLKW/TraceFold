using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Dormant manual-head mapping. It is intentionally not registered in the
/// current context and does not activate an unmigrated model.
/// </summary>
internal sealed class AnalysisManualHeadPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisManualHeadPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisManualHeadPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_manual_heads",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_manual_heads_domain",
                    "\"schema_version\" = 1"
                    + " AND \"revision\" > 0"
                    + " AND \"artifact_kind\" IN"
                    + " ('metadatatagcandidates', 'ocrtext',"
                    + " 'audiotranscript', 'faceclusters')"
                    + " AND \"locator_kind\" IN"
                    + " ('wholeasset', 'pageregion', 'audiorange',"
                    + " 'faceregion')"
                    + " AND \"record_sha256\" IS NOT NULL"
                    + " AND length(\"record_sha256\") = 64"
                    + " AND \"record_sha256\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'");
            });
        row.HasKey(item => new
        {
            item.SpaceId,
            item.AssetId,
            item.ArtifactKind,
            item.LocatorKind,
            item.LocatorData
        });
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.SpaceId)
            .HasColumnName("space_id")
            .ValueGeneratedNever();
        row.Property(item => item.AssetId)
            .HasColumnName("asset_id");
        row.Property(item => item.ArtifactKind)
            .HasColumnName("artifact_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisArtifactKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.LocatorKind)
            .HasColumnName("locator_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisLocatorKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.LocatorData)
            .HasColumnName("locator_data")
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.Revision)
            .HasColumnName("revision")
            .IsConcurrencyToken();
        row.Property(item => item.RevisionId)
            .HasColumnName("revision_id");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasOne<AnalysisManualRevisionPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.RevisionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// Dormant immutable manual-revision mapping. It is intentionally not
/// registered in the current context and performs no I/O by itself.
/// </summary>
internal sealed class AnalysisManualRevisionPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisManualRevisionPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisManualRevisionPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_manual_revisions",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_manual_revisions_identity",
                    "\"schema_version\" = 1"
                    + " AND \"revision\" > 0"
                    + " AND \"scope_space_id\" = \"target_space_id\""
                    + " AND \"scope_asset_id\" = \"target_asset_id\""
                    + " AND \"target_metadata_version\" >= 0"
                    + " AND (\"target_page_order_version\" IS NULL"
                    + " OR \"target_page_order_version\" > 0)"
                    + " AND \"target_lifecycle_version\" > 0"
                    + " AND (\"supersedes_revision_id\" IS NULL"
                    + " OR \"supersedes_revision_id\" <> \"revision_id\")");
                table.HasCheckConstraint(
                    "CK_analysis_manual_revisions_domain",
                    "\"scope_kind\" IN"
                    + " ('metadatatagcandidates', 'ocrtext',"
                    + " 'audiotranscript', 'faceclusters')"
                    + " AND \"scope_locator_kind\" IN"
                    + " ('wholeasset', 'pageregion', 'audiorange',"
                    + " 'faceregion')"
                    + " AND \"revision_kind\" IN"
                    + " ('correction', 'confirmation', 'rejection',"
                    + " 'assignment', 'deletion')");
                table.HasCheckConstraint(
                    "CK_analysis_manual_revisions_value",
                    "\"canonical_value_json\" IS NOT NULL"
                    + " AND \"canonical_value_json\" <> ''"
                    + " AND \"value_utf8_bytes\" > 0"
                    + " AND \"value_sha256\" IS NOT NULL"
                    + " AND length(\"value_sha256\") = 64"
                    + " AND \"value_sha256\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND \"record_sha256\" IS NOT NULL"
                    + " AND length(\"record_sha256\") = 64"
                    + " AND \"record_sha256\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'");
            });
        row.HasKey(item => item.RevisionId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.RevisionId)
            .HasColumnName("revision_id")
            .ValueGeneratedNever();
        row.Property(item => item.ScopeSpaceId)
            .HasColumnName("scope_space_id");
        row.Property(item => item.ScopeAssetId)
            .HasColumnName("scope_asset_id");
        row.Property(item => item.ScopeKind)
            .HasColumnName("scope_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisArtifactKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.ScopeLocatorKind)
            .HasColumnName("scope_locator_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisLocatorKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.ScopeLocatorData)
            .HasColumnName("scope_locator_data")
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.TargetSpaceId)
            .HasColumnName("target_space_id");
        row.Property(item => item.TargetAssetId)
            .HasColumnName("target_asset_id");
        row.Property(item => item.TargetSourceSha256)
            .HasColumnName("target_source_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.TargetMetadataVersion)
            .HasColumnName("target_metadata_version");
        row.Property(item => item.TargetPageOrderVersion)
            .HasColumnName("target_page_order_version");
        row.Property(item => item.TargetLifecycleVersion)
            .HasColumnName("target_lifecycle_version");
        row.Property(item => item.RevisionKind)
            .HasColumnName("revision_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisManualRevisionKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.Revision)
            .HasColumnName("revision");
        row.Property(item => item.CanonicalValueJson)
            .HasColumnName("canonical_value_json")
            .IsRequired()
            .HasColumnType("TEXT");
        row.Property(item => item.ValueUtf8Bytes)
            .HasColumnName("value_utf8_bytes");
        row.Property(item => item.ValueSha256)
            .HasColumnName("value_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.SupersedesRevisionId)
            .HasColumnName("supersedes_revision_id");
        row.Property(item => item.ExcludesMachineResult)
            .HasColumnName("excludes_machine_result");
        row.Property(item => item.CreatedAtUtc)
            .HasColumnName("created_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => new
        {
            item.ScopeSpaceId,
            item.ScopeAssetId,
            item.ScopeKind,
            item.ScopeLocatorKind,
            item.ScopeLocatorData,
            item.Revision
        }).IsUnique();
        row.HasOne<AnalysisManualRevisionPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.SupersedesRevisionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
