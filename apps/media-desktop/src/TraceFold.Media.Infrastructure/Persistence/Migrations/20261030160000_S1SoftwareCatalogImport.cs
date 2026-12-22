using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261030160000_S1SoftwareCatalogImport")]
public partial class S1SoftwareCatalogImport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "storage_root",
            table: "media_assets",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            defaultValue: "library");

        migrationBuilder.DropIndex(
            name: "IX_media_assets_normalized_relative_path",
            table: "media_assets");

        migrationBuilder.CreateTable(
            name: "software_import_operations",
            columns: table => new
            {
                import_operation_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                package_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                intent_fingerprint = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                intent_json = table.Column<string>(
                    type: "TEXT", nullable: false),
                state = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: false),
                commit_knowledge = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: false),
                stage_operation_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                stage_operation_root_json = table.Column<string>(
                    type: "TEXT", nullable: true),
                stage_payload_volume_serial_number = table.Column<string>(
                    type: "TEXT", maxLength: 16, nullable: true),
                stage_payload_file_id = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: true),
                stage_payload_path = table.Column<string>(
                    type: "TEXT", maxLength: 4096, nullable: true),
                publication_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                observed_container_volume_serial_number =
                    table.Column<string>(
                        type: "TEXT", maxLength: 16, nullable: true),
                observed_container_file_id = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: true),
                expected_payload_volume_serial_number =
                    table.Column<string>(
                        type: "TEXT", maxLength: 16, nullable: true),
                expected_payload_file_id = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: true),
                container_relative_path = table.Column<string>(
                    type: "TEXT", maxLength: 4096, nullable: true),
                planned_payload_relative_path = table.Column<string>(
                    type: "TEXT", maxLength: 4096, nullable: true),
                normalized_payload_relative_path = table.Column<string>(
                    type: "TEXT", maxLength: 4096, nullable: true),
                payload_sha256 = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: true),
                target_observed_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: true),
                payload_version = table.Column<int>(
                    type: "INTEGER", nullable: false, defaultValue: 1),
                observed_target_payload_volume_serial_number =
                    table.Column<string>(
                        type: "TEXT", maxLength: 16, nullable: true),
                observed_target_payload_file_id = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: true),
                observed_payload_relative_path = table.Column<string>(
                    type: "TEXT", maxLength: 4096, nullable: true),
                published_verified_at_utc =
                    table.Column<DateTimeOffset>(
                        type: "TEXT", nullable: true),
                source_cleanup_state = table.Column<string>(
                    type: "TEXT", maxLength: 16, nullable: false,
                    defaultValue: "kept"),
                error_code = table.Column<string>(
                    type: "TEXT", maxLength: 128, nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: false),
                committed_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_software_import_operations",
                    row => row.import_operation_id);
                table.CheckConstraint(
                    "CK_software_import_operations_payload_version",
                    "\"payload_version\" >= 1");
            });

        migrationBuilder.CreateTable(
            name: "software_packages",
            columns: table => new
            {
                asset_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                import_operation_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                stage_operation_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                publication_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                source_kind = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: false),
                source_full_path = table.Column<string>(
                    type: "TEXT", maxLength: 32767, nullable: false),
                source_length = table.Column<long>(
                    type: "INTEGER", nullable: true),
                source_sha256 = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: true),
                source_inventory_sha256 = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                total_compressed_bytes = table.Column<long>(
                    type: "INTEGER", nullable: false),
                relative_payload_path = table.Column<string>(
                    type: "TEXT", maxLength: 4096, nullable: false),
                normalized_relative_path = table.Column<string>(
                    type: "TEXT", maxLength: 4096, nullable: false),
                payload_sha256 = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                payload_version = table.Column<int>(
                    type: "INTEGER", nullable: false),
                total_file_bytes = table.Column<long>(
                    type: "INTEGER", nullable: false),
                file_count = table.Column<int>(
                    type: "INTEGER", nullable: false),
                directory_count = table.Column<int>(
                    type: "INTEGER", nullable: false),
                container_volume_serial_number = table.Column<string>(
                    type: "TEXT", maxLength: 16, nullable: false),
                container_file_id = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: false),
                target_payload_volume_serial_number =
                    table.Column<string>(
                        type: "TEXT", maxLength: 16, nullable: false),
                target_payload_file_id = table.Column<string>(
                    type: "TEXT", maxLength: 32, nullable: false),
                published_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_software_packages",
                    row => row.asset_id);
                table.ForeignKey(
                    "FK_software_packages_media_assets_asset_id",
                    row => row.asset_id,
                    principalTable: "media_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    "FK_software_packages_software_import_operations_import_operation_id",
                    row => row.import_operation_id,
                    principalTable: "software_import_operations",
                    principalColumn: "import_operation_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "software_entries",
            columns: table => new
            {
                asset_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                raw_ordinal = table.Column<int>(
                    type: "INTEGER", nullable: false),
                relative_path = table.Column<string>(
                    type: "TEXT", maxLength: 32767, nullable: false),
                collision_key = table.Column<string>(
                    type: "TEXT", maxLength: 32767, nullable: false),
                kind = table.Column<string>(
                    type: "TEXT", maxLength: 16, nullable: false),
                length = table.Column<long>(
                    type: "INTEGER", nullable: false),
                sha256 = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_software_entries",
                    row => new { row.asset_id, row.raw_ordinal });
                table.ForeignKey(
                    "FK_software_entries_software_packages_asset_id",
                    row => row.asset_id,
                    principalTable: "software_packages",
                    principalColumn: "asset_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "software_launch_entries",
            columns: table => new
            {
                asset_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                ordinal = table.Column<int>(
                    type: "INTEGER", nullable: false),
                relative_file = table.Column<string>(
                    type: "TEXT", maxLength: 32767, nullable: false),
                arguments_json = table.Column<string>(
                    type: "TEXT", nullable: false),
                relative_working_directory = table.Column<string>(
                    type: "TEXT", maxLength: 32767, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_software_launch_entries",
                    row => new { row.asset_id, row.ordinal });
                table.ForeignKey(
                    "FK_software_launch_entries_software_packages_asset_id",
                    row => row.asset_id,
                    principalTable: "software_packages",
                    principalColumn: "asset_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_media_assets_storage_root_normalized_relative_path",
            table: "media_assets",
            columns: new[] { "storage_root", "normalized_relative_path" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_software_import_operations_normalized_payload_relative_path",
            table: "software_import_operations",
            column: "normalized_payload_relative_path",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_software_import_operations_package_id",
            table: "software_import_operations",
            column: "package_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_software_import_operations_publication_id",
            table: "software_import_operations",
            column: "publication_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_software_import_operations_stage_operation_id",
            table: "software_import_operations",
            column: "stage_operation_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_software_packages_import_operation_id",
            table: "software_packages",
            column: "import_operation_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_software_packages_publication_id",
            table: "software_packages",
            column: "publication_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_software_packages_stage_operation_id",
            table: "software_packages",
            column: "stage_operation_id");

        migrationBuilder.CreateIndex(
            name: "IX_software_entries_asset_id_collision_key",
            table: "software_entries",
            columns: new[] { "asset_id", "collision_key" },
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "software_launch_entries");

        migrationBuilder.DropTable(
            name: "software_entries");

        migrationBuilder.DropTable(
            name: "software_packages");

        migrationBuilder.DropTable(
            name: "software_import_operations");

        migrationBuilder.DropIndex(
            name: "IX_media_assets_storage_root_normalized_relative_path",
            table: "media_assets");

        migrationBuilder.CreateIndex(
            name: "IX_media_assets_normalized_relative_path",
            table: "media_assets",
            column: "normalized_relative_path",
            unique: true);

        migrationBuilder.DropColumn(
            name: "storage_root",
            table: "media_assets");
    }
}
