using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261108150000_I0AnalysisConsentSource")]
public partial class I0AnalysisConsentSource : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "analysis_consent_source_heads",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                source_kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                source_id = table.Column<string>(
                    type: "TEXT",
                    maxLength: 256,
                    nullable: false),
                authorization_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                state = table.Column<string>(
                    type: "TEXT",
                    maxLength: 16,
                    nullable: false),
                source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                approval_operation_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                approval_group_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                approval_group_schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false),
                withdrawal_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                scope_entries = table.Column<string>(
                    type: "TEXT",
                    nullable: true),
                scope_capabilities = table.Column<string>(
                    type: "TEXT",
                    maxLength: 1024,
                    nullable: true),
                scope_starts_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                scope_expires_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                changed_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                record_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_analysis_consent_source_heads",
                    row => new
                    {
                        row.space_id,
                        row.source_kind,
                        row.source_id
                    });
                table.CheckConstraint(
                    "CK_analysis_consent_source_heads_identity",
                    "\"schema_version\" = 1"
                    + " AND \"authorization_revision\" > 0"
                    + " AND \"source_revision\" >= 0"
                    + " AND \"restore_generation\" > 0"
                    + " AND \"revocation_generation\" >= 0");
                table.CheckConstraint(
                    "CK_analysis_consent_source_heads_state",
                    "\"source_kind\" IN"
                    + " ('explicitassetselection', 'explicitspacepolicy')"
                    + " AND \"state\" IN ('active', 'revoked')");
                table.CheckConstraint(
                    "CK_analysis_consent_source_heads_approval",
                    "\"approval_operation_id\" IS NOT NULL"
                    + " AND \"approval_group_fingerprint\" IS NOT NULL"
                    + " AND length(\"approval_group_fingerprint\") = 64"
                    + " AND \"approval_group_fingerprint\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND \"approval_group_schema_version\" > 0");
                table.CheckConstraint(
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
                table.CheckConstraint(
                    "CK_analysis_consent_source_heads_hash",
                    "\"record_sha256\" IS NOT NULL"
                    + " AND length(\"record_sha256\") = 64"
                    + " AND \"record_sha256\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'");
            });

        migrationBuilder.CreateTable(
            name: "analysis_consent_source_operations",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                operation_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                source_kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                source_id = table.Column<string>(
                    type: "TEXT",
                    maxLength: 256,
                    nullable: false),
                operation_kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 16,
                    nullable: false),
                effect_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                prior_authorization_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                result_authorization_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                withdrawal_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                scope_entries = table.Column<string>(
                    type: "TEXT",
                    nullable: true),
                scope_capabilities = table.Column<string>(
                    type: "TEXT",
                    maxLength: 1024,
                    nullable: true),
                scope_starts_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                scope_expires_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                group_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                group_schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false),
                recorded_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                record_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_analysis_consent_source_operations",
                    row => row.operation_id);
                table.CheckConstraint(
                    "CK_analysis_consent_source_operations_revision",
                    "\"schema_version\" = 1"
                    + " AND \"prior_authorization_revision\" >= 0"
                    + " AND \"result_authorization_revision\""
                    + " = \"prior_authorization_revision\" + 1");
                table.CheckConstraint(
                    "CK_analysis_consent_source_operations_identity",
                    "\"source_kind\" IN"
                    + " ('explicitassetselection', 'explicitspacepolicy')"
                    + " AND \"operation_kind\" IN ('confirm', 'revoke')"
                    + " AND \"source_revision\" >= 0"
                    + " AND \"restore_generation\" > 0"
                    + " AND \"revocation_generation\" >= 0");
                table.CheckConstraint(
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
                table.CheckConstraint(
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

        migrationBuilder.CreateIndex(
            name: "IX_analysis_consent_source_heads_space_id_state",
            table: "analysis_consent_source_heads",
            columns: new[] { "space_id", "state" });

        migrationBuilder.CreateIndex(
            name: "IX_analysis_consent_source_operations_source_revision",
            table: "analysis_consent_source_operations",
            columns: new[]
            {
                "space_id",
                "source_kind",
                "source_id",
                "result_authorization_revision"
            },
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "analysis_consent_source_operations");

        migrationBuilder.DropTable(
            name: "analysis_consent_source_heads");
    }
}
