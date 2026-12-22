using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Dormant Artifact-row mappings. They are intentionally not registered by
/// MediaDesktopDbContext and do not activate an unmigrated model.
/// </summary>
internal sealed class AnalysisArtifactPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisArtifactPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisArtifactPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_artifacts",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_artifacts_identity",
                    "\"schema_version\" = 1"
                    + " AND \"artifact_revision\" > 0"
                    + " AND \"artifact_schema_version\" > 0"
                    + " AND \"intent_metadata_version\" >= 0"
                    + " AND (\"intent_page_order_version\" IS NULL"
                    + " OR \"intent_page_order_version\" > 0)"
                    + " AND \"intent_lifecycle_version\" > 0"
                    + " AND \"payload_utf8_bytes\" > 0"
                    + " AND \"updated_at_utc\" >= \"generated_at_utc\"");
                table.HasCheckConstraint(
                    "CK_analysis_artifacts_domain",
                    "\"capability\" IN"
                    + " ('metadatarulecandidates', 'ocr', 'transcription',"
                    + " 'faceclustering')"
                    + " AND \"input_dependencies\" IN"
                    + " ('contentsha256',"
                    + " 'contentsha256,metadataversion',"
                    + " 'contentsha256,pageorderversion',"
                    + " 'contentsha256,metadataversion,pageorderversion')"
                    + " AND \"intent_locator_kind\" IN"
                    + " ('wholeasset', 'pageregion', 'audiorange',"
                    + " 'faceregion')"
                    + " AND \"artifact_kind\" IN"
                    + " ('metadatatagcandidates', 'ocrtext',"
                    + " 'audiotranscript', 'faceclusters')"
                    + " AND \"artifact_state\" IN"
                    + " ('fresh', 'stale', 'invalidated')"
                    + " AND ((\"artifact_state\" = 'fresh'"
                    + " AND \"invalidation_reason\" IS NULL)"
                    + " OR (\"artifact_state\" <> 'fresh'"
                    + " AND \"invalidation_reason\" IS NOT NULL"
                    + " AND \"invalidation_reason\" <> ''))"
                    + " AND ((\"capability\" = 'metadatarulecandidates'"
                    + " AND \"artifact_kind\" = 'metadatatagcandidates')"
                    + " OR (\"capability\" = 'ocr'"
                    + " AND \"artifact_kind\" = 'ocrtext')"
                    + " OR (\"capability\" = 'transcription'"
                    + " AND \"artifact_kind\" = 'audiotranscript')"
                    + " OR (\"capability\" = 'faceclustering'"
                    + " AND \"artifact_kind\" = 'faceclusters'))");
                table.HasCheckConstraint(
                    "CK_analysis_artifacts_hashes",
                    Hash("intent_source_sha256")
                    + " AND " + Hash("parameter_fingerprint")
                    + " AND " + Hash("intent_fingerprint")
                    + " AND " + Hash("payload_sha256")
                    + " AND " + Hash("record_sha256"));
            });
        row.HasKey(item => item.ArtifactId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.ArtifactId)
            .HasColumnName("artifact_id")
            .ValueGeneratedNever();
        row.Property(item => item.CreatorJobId)
            .HasColumnName("creator_job_id")
            .ValueGeneratedNever();
        row.Property(item => item.IntentSpaceId)
            .HasColumnName("intent_space_id")
            .ValueGeneratedNever();
        row.Property(item => item.IntentAssetId)
            .HasColumnName("intent_asset_id")
            .ValueGeneratedNever();
        row.Property(item => item.IntentSourceSha256)
            .HasColumnName("intent_source_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.IntentMetadataVersion)
            .HasColumnName("intent_metadata_version");
        row.Property(item => item.IntentPageOrderVersion)
            .HasColumnName("intent_page_order_version");
        row.Property(item => item.IntentLifecycleVersion)
            .HasColumnName("intent_lifecycle_version");
        row.Property(item => item.ProcessorKey)
            .HasColumnName("processor_key")
            .IsRequired()
            .HasMaxLength(128);
        row.Property(item => item.ProcessorVersion)
            .HasColumnName("processor_version")
            .IsRequired()
            .HasMaxLength(128);
        row.Property(item => item.Capability)
            .HasColumnName("capability")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisCapability>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.InputDependencies)
            .HasColumnName("input_dependencies")
            .HasConversion(
                value => ToStorage(value),
                value => FromStorage(value))
            .HasMaxLength(64);
        row.Property(item => item.ModelKey)
            .HasColumnName("model_key")
            .HasMaxLength(128);
        row.Property(item => item.ModelVersion)
            .HasColumnName("model_version")
            .HasMaxLength(128);
        row.Property(item => item.IntentLocatorKind)
            .HasColumnName("intent_locator_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisLocatorKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.IntentLocatorData)
            .HasColumnName("intent_locator_data")
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.ParameterFingerprint)
            .HasColumnName("parameter_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.IntentFingerprint)
            .HasColumnName("intent_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ArtifactSchemaVersion)
            .HasColumnName("artifact_schema_version");
        row.Property(item => item.ArtifactSchemaKey)
            .HasColumnName("artifact_schema_key")
            .IsRequired()
            .HasMaxLength(128);
        row.Property(item => item.ArtifactKind)
            .HasColumnName("artifact_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisArtifactKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.CanonicalPayloadJson)
            .HasColumnName("canonical_payload_json")
            .IsRequired()
            .HasColumnType("TEXT");
        row.Property(item => item.PayloadUtf8Bytes)
            .HasColumnName("payload_utf8_bytes");
        row.Property(item => item.PayloadSha256)
            .HasColumnName("payload_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ParentArtifactIds)
            .HasColumnName("parent_artifact_ids")
            .IsRequired()
            .HasColumnType("TEXT");
        row.Property(item => item.SupersedesArtifactId)
            .HasColumnName("supersedes_artifact_id");
        row.Property(item => item.ArtifactState)
            .HasColumnName("artifact_state")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisArtifactState>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.InvalidationReason)
            .HasColumnName("invalidation_reason")
            .HasMaxLength(512);
        row.Property(item => item.ArtifactRevision)
            .HasColumnName("artifact_revision")
            .IsConcurrencyToken();
        row.Property(item => item.GeneratedAtUtc)
            .HasColumnName("generated_at_utc");
        row.Property(item => item.UpdatedAtUtc)
            .HasColumnName("updated_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => new
        {
            item.IntentFingerprint,
            item.ArtifactKind
        });
        row.HasOne<AnalysisJobPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.CreatorJobId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasOne<AnalysisArtifactPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.SupersedesArtifactId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static string ToStorage(AnalysisInputDependency value)
    {
        AnalysisInputDependency[] dependencies =
        [
            AnalysisInputDependency.ContentSha256,
            AnalysisInputDependency.MetadataVersion,
            AnalysisInputDependency.PageOrderVersion
        ];
        string[] active = dependencies
            .Where(dependency => value.HasFlag(dependency))
            .Select(item => item.ToString().ToLowerInvariant())
            .ToArray();
        return active.Length == 0 ? "none" : string.Join(',', active);
    }

    private static AnalysisInputDependency FromStorage(string value) =>
        Enum.Parse<AnalysisInputDependency>(value, true);

    private static string Hash(string column) =>
        $"\"{column}\" IS NOT NULL"
        + $" AND length(\"{column}\") = 64"
        + $" AND \"{column}\" NOT GLOB '*[^0-9A-Fa-f]*'";
}

internal sealed class AnalysisArtifactPublicationPersistenceConfiguration
    : IEntityTypeConfiguration<
        AnalysisArtifactPublicationPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisArtifactPublicationPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_artifact_publications",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_artifact_publications_identity",
                    "\"schema_version\" = 1"
                    + " AND \"artifact_schema_version\" > 0");
                table.HasCheckConstraint(
                    "CK_analysis_artifact_publications_domain",
                    "\"artifact_kind\" IN"
                    + " ('metadatatagcandidates', 'ocrtext',"
                    + " 'audiotranscript', 'faceclusters')");
                table.HasCheckConstraint(
                    "CK_analysis_artifact_publications_hashes",
                    Hash("intent_fingerprint")
                    + " AND " + Hash("payload_sha256")
                    + " AND " + Hash("publication_key_fingerprint")
                    + " AND " + Hash("manual_state_fingerprint")
                    + " AND " + Hash("record_sha256"));
            });
        row.HasKey(item => item.ArtifactId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.ArtifactId)
            .HasColumnName("artifact_id")
            .ValueGeneratedNever();
        row.Property(item => item.CreatorJobId)
            .HasColumnName("creator_job_id")
            .ValueGeneratedNever();
        row.Property(item => item.IntentFingerprint)
            .HasColumnName("intent_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ArtifactSchemaVersion)
            .HasColumnName("artifact_schema_version");
        row.Property(item => item.ArtifactSchemaKey)
            .HasColumnName("artifact_schema_key")
            .IsRequired()
            .HasMaxLength(128);
        row.Property(item => item.ArtifactKind)
            .HasColumnName("artifact_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisArtifactKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.PayloadSha256)
            .HasColumnName("payload_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ParentArtifactIds)
            .HasColumnName("parent_artifact_ids")
            .IsRequired()
            .HasColumnType("TEXT");
        row.Property(item => item.SupersedesArtifactId)
            .HasColumnName("supersedes_artifact_id");
        row.Property(item => item.PublicationKeyFingerprint)
            .HasColumnName("publication_key_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ManualStateFingerprint)
            .HasColumnName("manual_state_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.PublishedAtUtc)
            .HasColumnName("published_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => item.PublicationKeyFingerprint)
            .HasDatabaseName(
                "IX_analysis_artifact_publications_key_fingerprint")
            .IsUnique();
        row.HasIndex(item => new
            {
                item.IntentFingerprint,
                item.ArtifactSchemaVersion,
                item.ArtifactSchemaKey,
                item.ArtifactKind,
                item.PayloadSha256,
                item.ParentArtifactIds
            })
            .HasDatabaseName(
                "IX_analysis_artifact_publications_tuple_no_supersedes")
            .HasFilter("\"supersedes_artifact_id\" IS NULL")
            .IsUnique();
        row.HasIndex(item => new
            {
                item.IntentFingerprint,
                item.ArtifactSchemaVersion,
                item.ArtifactSchemaKey,
                item.ArtifactKind,
                item.PayloadSha256,
                item.ParentArtifactIds,
                item.SupersedesArtifactId
            })
            .HasDatabaseName(
                "IX_analysis_artifact_publications_tuple_with_supersedes")
            .HasFilter("\"supersedes_artifact_id\" IS NOT NULL")
            .IsUnique();
        row.HasOne<AnalysisArtifactPersistenceRow>()
            .WithOne()
            .HasForeignKey<AnalysisArtifactPublicationPersistenceRow>(
                item => item.ArtifactId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasOne<AnalysisJobPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.CreatorJobId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static string Hash(string column) =>
        $"\"{column}\" IS NOT NULL"
        + $" AND length(\"{column}\") = 64"
        + $" AND \"{column}\" NOT GLOB '*[^0-9A-Fa-f]*'";
}

internal sealed class AnalysisArtifactSelectionPersistenceConfiguration
    : IEntityTypeConfiguration<
        AnalysisArtifactSelectionPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisArtifactSelectionPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_artifact_selections",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_artifact_selections_identity",
                    "\"schema_version\" = 1"
                    + " AND \"artifact_kind\" IN"
                    + " ('metadatatagcandidates', 'ocrtext',"
                    + " 'audiotranscript', 'faceclusters')"
                    + " AND \"intent_fingerprint\" IS NOT NULL"
                    + " AND length(\"intent_fingerprint\") = 64"
                    + " AND \"intent_fingerprint\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND \"record_sha256\" IS NOT NULL"
                    + " AND length(\"record_sha256\") = 64"
                    + " AND \"record_sha256\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'");
            });
        row.HasKey(item => item.JobId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.JobId)
            .HasColumnName("job_id")
            .ValueGeneratedNever();
        row.Property(item => item.ArtifactId)
            .HasColumnName("artifact_id")
            .ValueGeneratedNever();
        row.Property(item => item.ArtifactKind)
            .HasColumnName("artifact_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisArtifactKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.IntentFingerprint)
            .HasColumnName("intent_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.SelectedAtUtc)
            .HasColumnName("selected_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => item.ArtifactId);
        row.HasIndex(item => new
        {
            item.IntentFingerprint,
            item.ArtifactKind
        });
        row.HasOne<AnalysisJobPersistenceRow>()
            .WithOne()
            .HasForeignKey<AnalysisArtifactSelectionPersistenceRow>(
                item => item.JobId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasOne<AnalysisArtifactPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.ArtifactId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal static class AnalysisArtifactPersistenceConfigurationExtensions
{
    public static ModelBuilder ApplyAnalysisArtifactPersistenceConfiguration(
        this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfiguration(
            new AnalysisArtifactPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisArtifactPublicationPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisArtifactSelectionPersistenceConfiguration());
        return modelBuilder;
    }
}
