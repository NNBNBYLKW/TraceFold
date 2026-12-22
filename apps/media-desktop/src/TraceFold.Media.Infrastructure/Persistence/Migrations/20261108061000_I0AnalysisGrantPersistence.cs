using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261108061000_I0AnalysisGrantPersistence")]
public partial class I0AnalysisGrantPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "analysis_grants",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                grant_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                asset_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                source_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                metadata_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                page_order_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: true),
                lifecycle_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                locator_kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                locator_data = table.Column<string>(
                    type: "TEXT",
                    maxLength: 1024,
                    nullable: false),
                capabilities = table.Column<string>(
                    type: "TEXT",
                    maxLength: 1024,
                    nullable: false),
                grant_source_kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                grant_source_id = table.Column<string>(
                    type: "TEXT",
                    maxLength: 256,
                    nullable: false),
                source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                authorization_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                issued_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                expires_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                revoked_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                revocation_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                record_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_analysis_grants",
                    row => new
                    {
                        row.space_id,
                        row.grant_id
                    });
            });

        migrationBuilder.CreateIndex(
            name: "IX_analysis_grants_space_id_revocation_id",
            table: "analysis_grants",
            columns: new[] { "space_id", "revocation_id" },
            unique: true);

        migrationBuilder.CreateTable(
            name: "analysis_grant_revoke_acks",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                revocation_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                grant_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                expected_authorization_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                expected_space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                expected_source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                expected_restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                expected_revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                next_space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                next_source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                next_restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                next_revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                revoked_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                post_grant_record_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                record_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_analysis_grant_revoke_acks",
                    row => new
                    {
                        row.space_id,
                        row.revocation_id
                    });
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "analysis_grant_revoke_acks");

        migrationBuilder.DropTable(
            name: "analysis_grants");
    }
}
