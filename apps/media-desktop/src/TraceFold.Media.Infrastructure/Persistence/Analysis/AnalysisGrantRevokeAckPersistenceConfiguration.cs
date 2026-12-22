using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Immutable grant-revocation ACK configuration only. It is not applied to the
/// current context and does not activate an unmigrated model.
/// </summary>
internal sealed class AnalysisGrantRevokeAckPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisGrantRevokeAckPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisGrantRevokeAckPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable("analysis_grant_revoke_acks");
        row.HasKey(item => new
        {
            item.SpaceId,
            item.RevocationId
        });
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.SpaceId)
            .HasColumnName("space_id")
            .ValueGeneratedNever();
        row.Property(item => item.RevocationId)
            .HasColumnName("revocation_id")
            .ValueGeneratedNever();
        row.Property(item => item.GrantId)
            .HasColumnName("grant_id");
        row.Property(item => item.ExpectedAuthorizationRevision)
            .HasColumnName("expected_authorization_revision");
        row.Property(item => item.ExpectedSpaceId)
            .HasColumnName("expected_space_id");
        row.Property(item => item.ExpectedSourceRevision)
            .HasColumnName("expected_source_revision");
        row.Property(item => item.ExpectedRestoreGeneration)
            .HasColumnName("expected_restore_generation");
        row.Property(item => item.ExpectedRevocationGeneration)
            .HasColumnName("expected_revocation_generation");
        row.Property(item => item.NextSpaceId)
            .HasColumnName("next_space_id");
        row.Property(item => item.NextSourceRevision)
            .HasColumnName("next_source_revision");
        row.Property(item => item.NextRestoreGeneration)
            .HasColumnName("next_restore_generation");
        row.Property(item => item.NextRevocationGeneration)
            .HasColumnName("next_revocation_generation");
        row.Property(item => item.RevokedAtUtc)
            .HasColumnName("revoked_at_utc");
        row.Property(item => item.PostGrantRecordSha256)
            .HasColumnName("post_grant_record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
    }
}
