using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisConsentSourceHeadPersistenceConfiguration
    : IEntityTypeConfiguration<
        AnalysisConsentSourceHeadPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisConsentSourceHeadPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_consent_source_heads",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_heads_identity",
                    "\"schema_version\" = 1"
                    + " AND \"authorization_revision\" > 0"
                    + " AND \"source_revision\" >= 0"
                    + " AND \"restore_generation\" > 0"
                    + " AND \"revocation_generation\" >= 0");
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_heads_state",
                    "\"source_kind\" IN"
                    + " ('explicitassetselection', 'explicitspacepolicy')"
                    + " AND \"state\" IN ('active', 'revoked')");
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_heads_approval",
                    "\"approval_operation_id\" IS NOT NULL"
                    + " AND \"approval_group_fingerprint\" IS NOT NULL"
                    + " AND length(\"approval_group_fingerprint\") = 64"
                    + " AND \"approval_group_fingerprint\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND \"approval_group_schema_version\" > 0");
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_heads_shape",
                    "(\"state\" = 'active'"
                    + " AND \"withdrawal_id\" IS NULL"
                    + " AND \"scope_entries\" IS NOT NULL"
                    + " AND \"scope_entries\" <> ''"
                    + " AND \"scope_capabilities\" IS NOT NULL"
                    + " AND \"scope_capabilities\" <> ''"
                    + " AND \"scope_starts_at_utc\" IS NOT NULL"
                    + " AND \"scope_expires_at_utc\" IS NOT NULL)"
                    + " OR (\"state\" = 'revoked'"
                    + " AND \"withdrawal_id\" IS NOT NULL"
                    + " AND \"scope_entries\" IS NULL"
                    + " AND \"scope_capabilities\" IS NULL"
                    + " AND \"scope_starts_at_utc\" IS NULL"
                    + " AND \"scope_expires_at_utc\" IS NULL)");
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_heads_hash",
                    "\"record_sha256\" IS NOT NULL"
                    + " AND length(\"record_sha256\") = 64"
                    + " AND \"record_sha256\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'");
            });
        row.HasKey(item => new
        {
            item.SpaceId,
            item.SourceKind,
            item.SourceId
        });
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.SpaceId)
            .HasColumnName("space_id")
            .ValueGeneratedNever();
        row.Property(item => item.SourceKind)
            .HasColumnName("source_kind")
            .IsRequired()
            .HasMaxLength(32);
        row.Property(item => item.SourceId)
            .HasColumnName("source_id")
            .IsRequired()
            .HasMaxLength(256);
        row.Property(item => item.AuthorizationRevision)
            .HasColumnName("authorization_revision")
            .IsConcurrencyToken();
        row.Property(item => item.State)
            .HasColumnName("state")
            .IsRequired()
            .HasMaxLength(16);
        row.Property(item => item.SourceRevision)
            .HasColumnName("source_revision");
        row.Property(item => item.RestoreGeneration)
            .HasColumnName("restore_generation");
        row.Property(item => item.RevocationGeneration)
            .HasColumnName("revocation_generation");
        row.Property(item => item.ApprovalOperationId)
            .HasColumnName("approval_operation_id")
            .IsRequired();
        row.Property(item => item.ApprovalGroupFingerprint)
            .HasColumnName("approval_group_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ApprovalGroupSchemaVersion)
            .HasColumnName("approval_group_schema_version")
            .IsRequired();
        row.Property(item => item.WithdrawalId)
            .HasColumnName("withdrawal_id");
        row.Property(item => item.ScopeEntries)
            .HasColumnName("scope_entries");
        row.Property(item => item.ScopeCapabilities)
            .HasColumnName("scope_capabilities")
            .HasMaxLength(1024);
        row.Property(item => item.ScopeStartsAtUtc)
            .HasColumnName("scope_starts_at_utc");
        row.Property(item => item.ScopeExpiresAtUtc)
            .HasColumnName("scope_expires_at_utc");
        row.Property(item => item.ChangedAtUtc)
            .HasColumnName("changed_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => new
        {
            item.SpaceId,
            item.State
        });
    }
}

internal sealed class AnalysisConsentSourceOperationPersistenceConfiguration
    : IEntityTypeConfiguration<
        AnalysisConsentSourceOperationPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisConsentSourceOperationPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_consent_source_operations",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_operations_revision",
                    "\"schema_version\" = 1"
                    + " AND \"prior_authorization_revision\" >= 0"
                    + " AND \"result_authorization_revision\""
                    + " = \"prior_authorization_revision\" + 1");
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_operations_identity",
                    "\"source_kind\" IN"
                    + " ('explicitassetselection', 'explicitspacepolicy')"
                    + " AND \"operation_kind\" IN ('confirm', 'revoke')"
                    + " AND \"source_revision\" >= 0"
                    + " AND \"restore_generation\" > 0"
                    + " AND \"revocation_generation\" >= 0");
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_operations_hashes",
                    "\"effect_fingerprint\" IS NOT NULL"
                    + " AND length(\"effect_fingerprint\") = 64"
                    + " AND \"effect_fingerprint\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND \"group_fingerprint\" IS NOT NULL"
                    + " AND length(\"group_fingerprint\") = 64"
                    + " AND \"group_fingerprint\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND \"record_sha256\" IS NOT NULL"
                    + " AND length(\"record_sha256\") = 64"
                    + " AND \"record_sha256\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND \"group_schema_version\" IS NOT NULL"
                    + " AND \"group_schema_version\" > 0");
                table.HasCheckConstraint(
                    "CK_analysis_consent_source_operations_shape",
                    "(\"operation_kind\" = 'confirm'"
                    + " AND \"withdrawal_id\" IS NULL"
                    + " AND \"scope_entries\" IS NOT NULL"
                    + " AND \"scope_entries\" <> ''"
                    + " AND \"scope_capabilities\" IS NOT NULL"
                    + " AND \"scope_capabilities\" <> ''"
                    + " AND \"scope_starts_at_utc\" IS NOT NULL"
                    + " AND \"scope_expires_at_utc\" IS NOT NULL)"
                    + " OR (\"operation_kind\" = 'revoke'"
                    + " AND \"withdrawal_id\" IS NOT NULL"
                    + " AND \"scope_entries\" IS NULL"
                    + " AND \"scope_capabilities\" IS NULL"
                    + " AND \"scope_starts_at_utc\" IS NULL"
                    + " AND \"scope_expires_at_utc\" IS NULL)");
            });
        row.HasKey(item => item.OperationId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.OperationId)
            .HasColumnName("operation_id")
            .ValueGeneratedNever();
        row.Property(item => item.SpaceId)
            .HasColumnName("space_id");
        row.Property(item => item.SourceKind)
            .HasColumnName("source_kind")
            .IsRequired()
            .HasMaxLength(32);
        row.Property(item => item.SourceId)
            .HasColumnName("source_id")
            .IsRequired()
            .HasMaxLength(256);
        row.Property(item => item.OperationKind)
            .HasColumnName("operation_kind")
            .IsRequired()
            .HasMaxLength(16);
        row.Property(item => item.EffectFingerprint)
            .HasColumnName("effect_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.PriorAuthorizationRevision)
            .HasColumnName("prior_authorization_revision");
        row.Property(item => item.ResultAuthorizationRevision)
            .HasColumnName("result_authorization_revision");
        row.Property(item => item.SourceRevision)
            .HasColumnName("source_revision");
        row.Property(item => item.RestoreGeneration)
            .HasColumnName("restore_generation");
        row.Property(item => item.RevocationGeneration)
            .HasColumnName("revocation_generation");
        row.Property(item => item.WithdrawalId)
            .HasColumnName("withdrawal_id");
        row.Property(item => item.ScopeEntries)
            .HasColumnName("scope_entries");
        row.Property(item => item.ScopeCapabilities)
            .HasColumnName("scope_capabilities")
            .HasMaxLength(1024);
        row.Property(item => item.ScopeStartsAtUtc)
            .HasColumnName("scope_starts_at_utc");
        row.Property(item => item.ScopeExpiresAtUtc)
            .HasColumnName("scope_expires_at_utc");
        row.Property(item => item.GroupFingerprint)
            .HasColumnName("group_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.GroupSchemaVersion)
            .HasColumnName("group_schema_version")
            .IsRequired();
        row.Property(item => item.RecordedAtUtc)
            .HasColumnName("recorded_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => new
        {
            item.SpaceId,
            item.SourceKind,
            item.SourceId,
            item.ResultAuthorizationRevision
        }).IsUnique();
    }
}
