using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TraceFold.Media.Application.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Row configuration only. It is not applied to the current context and does
/// not activate an unmigrated model.
/// </summary>
internal sealed class AnalysisSourceGenerationPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisSourceGenerationPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisSourceGenerationPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable("analysis_source_generations");
        row.HasKey(item => item.SpaceId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.SpaceId)
            .HasColumnName("space_id")
            .ValueGeneratedNever();
        row.Property(item => item.SourceRevision)
            .HasColumnName("source_revision");
        row.Property(item => item.RestoreGeneration)
            .HasColumnName("restore_generation");
        row.Property(item => item.RevocationGeneration)
            .HasColumnName("revocation_generation");
        row.Property(item => item.UpdatedAtUtc)
            .HasColumnName("updated_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
    }
}

/// <summary>
/// Immutable operation-acknowledgement row configuration only. It retains
/// historical data and does not grant generation authority.
/// </summary>
internal sealed class AnalysisGenerationControlPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisGenerationControlPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisGenerationControlPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable("analysis_generation_control_operations");
        row.HasKey(item => item.OperationId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.OperationId)
            .HasColumnName("operation_id")
            .ValueGeneratedNever();
        row.Property(item => item.Kind)
            .HasColumnName("kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisGenerationControlKind>(
                    value,
                    true))
            .HasMaxLength(16);
        row.Property(item => item.SpaceId)
            .HasColumnName("space_id");
        row.Property(item => item.Dimension)
            .HasColumnName("dimension")
            .HasConversion(
                value => ToStorage(value),
                value => FromStorage(value))
            .HasMaxLength(32);
        row.Property(item => item.PreviousSpaceId)
            .HasColumnName("previous_space_id");
        row.Property(item => item.PreviousSourceRevision)
            .HasColumnName("previous_source_revision");
        row.Property(item => item.PreviousRestoreGeneration)
            .HasColumnName("previous_restore_generation");
        row.Property(item => item.PreviousRevocationGeneration)
            .HasColumnName("previous_revocation_generation");
        row.Property(item => item.NextSpaceId)
            .HasColumnName("next_space_id");
        row.Property(item => item.NextSourceRevision)
            .HasColumnName("next_source_revision");
        row.Property(item => item.NextRestoreGeneration)
            .HasColumnName("next_restore_generation");
        row.Property(item => item.NextRevocationGeneration)
            .HasColumnName("next_revocation_generation");
        row.Property(item => item.EventId)
            .HasColumnName("event_id");
        row.Property(item => item.EventKind)
            .HasColumnName("event_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisGenerationEventKind>(
                    value,
                    true))
            .HasMaxLength(32);
        row.Property(item => item.EventSpaceId)
            .HasColumnName("event_space_id");
        row.Property(item => item.EventSequence)
            .HasColumnName("event_sequence");
        row.Property(item => item.EventRecordedAtUtc)
            .HasColumnName("event_recorded_at_utc");
        row.Property(item => item.EffectFingerprint)
            .HasColumnName("effect_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.AppliedAtUtc)
            .HasColumnName("applied_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
    }

    private static string? ToStorage(
        AnalysisGenerationDimension? value) =>
        value is AnalysisGenerationDimension dimension
            ? dimension.ToString().ToLowerInvariant()
            : null;

    private static AnalysisGenerationDimension? FromStorage(
        string? value) =>
        value == null
            ? null
            : Enum.Parse<AnalysisGenerationDimension>(value, true);
}
