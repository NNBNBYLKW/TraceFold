using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261030210000_S1SoftwareLaunchLedger")]
public partial class S1SoftwareLaunchLedger : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "software_launch_operations",
            columns: table => new
            {
                launch_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                package_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                media_asset_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                import_operation_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                publication_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                launch_ordinal = table.Column<int>(
                    type: "INTEGER", nullable: false),
                metadata_version = table.Column<long>(
                    type: "INTEGER", nullable: false),
                lifecycle_version = table.Column<long>(
                    type: "INTEGER", nullable: false),
                config_fingerprint = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                import_fingerprint = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                relative_payload_path = table.Column<string>(
                    type: "TEXT", maxLength: 32767, nullable: false),
                payload_sha256 = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                payload_version = table.Column<int>(
                    type: "INTEGER", nullable: false),
                relative_executable_path = table.Column<string>(
                    type: "TEXT", maxLength: 32767, nullable: false),
                executable_length = table.Column<long>(
                    type: "INTEGER", nullable: false),
                executable_sha256 = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                state = table.Column<string>(
                    type: "TEXT", maxLength: 16, nullable: false),
                revision = table.Column<long>(
                    type: "INTEGER", nullable: false),
                reason_code = table.Column<string>(
                    type: "TEXT", maxLength: 96, nullable: true),
                process_id = table.Column<int>(
                    type: "INTEGER", nullable: true),
                process_creation_time_utc_file_time =
                    table.Column<long>(
                        type: "INTEGER", nullable: true),
                job_reference = table.Column<string>(
                    type: "TEXT", maxLength: 256, nullable: true),
                tree_exit_evidence_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                tree_exit_evidence_launch_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                tree_exit_evidence_config_fingerprint =
                    table.Column<string>(
                        type: "TEXT", maxLength: 64, nullable: true),
                tree_exit_code = table.Column<int>(
                    type: "INTEGER", nullable: true),
                no_process_evidence_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                no_process_evidence_launch_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                no_process_evidence_config_fingerprint =
                    table.Column<string>(
                        type: "TEXT", maxLength: 64, nullable: true),
                no_process_reason = table.Column<string>(
                    type: "TEXT", maxLength: 48, nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_software_launch_operations",
                    row => row.launch_id);
                table.CheckConstraint(
                    "CK_software_launch_operations_identity",
                    "\"package_id\" = \"media_asset_id\"");
                table.CheckConstraint(
                    "CK_software_launch_operations_state",
                    "\"state\" IN ('starting', 'createdsuspended', 'running', "
                    + "'unknown', "
                    + "'exited', 'notstarted')"
                    + " AND \"revision\" >= 0");
                table.CheckConstraint(
                    "CK_software_launch_operations_versions",
                    "\"launch_ordinal\" >= 0"
                    + " AND \"metadata_version\" >= 0"
                    + " AND \"lifecycle_version\" >= 1"
                    + " AND \"payload_version\" >= 1"
                    + " AND \"executable_length\" >= 0");
                table.CheckConstraint(
                    "CK_software_launch_operations_fingerprints",
                    "length(\"config_fingerprint\") = 64"
                    + " AND \"config_fingerprint\" NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND length(\"import_fingerprint\") = 64"
                    + " AND \"import_fingerprint\" NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND length(\"payload_sha256\") = 64"
                    + " AND \"payload_sha256\" NOT GLOB '*[^0-9A-Fa-f]*'"
                    + " AND length(\"executable_sha256\") = 64"
                    + " AND \"executable_sha256\" NOT GLOB '*[^0-9A-Fa-f]*'");
                table.CheckConstraint(
                    "CK_software_launch_operations_evidence",
                    "(\"state\" = 'starting' AND \"revision\" = 0"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"process_id\" IS NULL"
                    + " AND \"process_creation_time_utc_file_time\" IS NULL"
                    + " AND \"job_reference\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"state\" = 'createdsuspended'"
                    + " AND \"revision\" = 1"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"process_id\" IS NOT NULL"
                    + " AND \"process_id\" > 0"
                    + " AND \"process_creation_time_utc_file_time\" IS NOT NULL"
                    + " AND \"process_creation_time_utc_file_time\" > 0"
                    + " AND \"job_reference\" IS NOT NULL"
                    + " AND \"job_reference\" <> ''"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"state\" = 'running' AND \"revision\" >= 1"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"state\" = 'unknown' AND \"revision\" >= 1"
                    + " AND \"reason_code\" IS NOT NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"state\" = 'exited' AND \"revision\" >= 1"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NOT NULL"
                    + " AND \"tree_exit_evidence_launch_id\" = \"launch_id\""
                    + " AND \"tree_exit_evidence_config_fingerprint\""
                    + " = \"config_fingerprint\""
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"state\" = 'notstarted' AND \"revision\" >= 1"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"process_id\" IS NULL"
                    + " AND \"process_creation_time_utc_file_time\" IS NULL"
                    + " AND \"job_reference\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NOT NULL"
                    + " AND \"no_process_evidence_launch_id\" = \"launch_id\""
                    + " AND \"no_process_evidence_config_fingerprint\""
                    + " = \"config_fingerprint\""
                    + " AND \"no_process_reason\" IS NOT NULL)");
                table.ForeignKey(
                    "FK_software_launch_operations_media_assets_package_id",
                    row => row.package_id,
                    principalTable: "media_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    "FK_software_launch_operations_software_packages_package_id",
                    row => row.package_id,
                    principalTable: "software_packages",
                    principalColumn: "asset_id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    "FK_software_launch_operations_import_import_operation_id",
                    row => row.import_operation_id,
                    principalTable: "software_import_operations",
                    principalColumn: "import_operation_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "software_launch_transitions",
            columns: table => new
            {
                transition_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                launch_id = table.Column<Guid>(
                    type: "TEXT", nullable: false),
                config_fingerprint = table.Column<string>(
                    type: "TEXT", maxLength: 64, nullable: false),
                previous_state = table.Column<string>(
                    type: "TEXT", maxLength: 16, nullable: false),
                target_state = table.Column<string>(
                    type: "TEXT", maxLength: 16, nullable: false),
                expected_revision = table.Column<long>(
                    type: "INTEGER", nullable: false),
                result_revision = table.Column<long>(
                    type: "INTEGER", nullable: false),
                recorded_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT", nullable: false),
                reason_code = table.Column<string>(
                    type: "TEXT", maxLength: 96, nullable: true),
                process_id = table.Column<int>(
                    type: "INTEGER", nullable: true),
                process_creation_time_utc_file_time =
                    table.Column<long>(
                        type: "INTEGER", nullable: true),
                job_reference = table.Column<string>(
                    type: "TEXT", maxLength: 256, nullable: true),
                tree_exit_evidence_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                tree_exit_evidence_launch_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                tree_exit_evidence_config_fingerprint =
                    table.Column<string>(
                        type: "TEXT", maxLength: 64, nullable: true),
                tree_exit_code = table.Column<int>(
                    type: "INTEGER", nullable: true),
                no_process_evidence_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                no_process_evidence_launch_id = table.Column<Guid>(
                    type: "TEXT", nullable: true),
                no_process_evidence_config_fingerprint =
                    table.Column<string>(
                        type: "TEXT", maxLength: 64, nullable: true),
                no_process_reason = table.Column<string>(
                    type: "TEXT", maxLength: 48, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_software_launch_transitions",
                    row => row.transition_id);
                table.CheckConstraint(
                    "CK_software_launch_transitions_state",
                    "\"previous_state\" IN "
                    + "('starting', 'createdsuspended', 'running', "
                    + "'unknown', 'exited', 'notstarted')"
                    + " AND \"target_state\" IN "
                    + "('starting', 'createdsuspended', 'running', "
                    + "'unknown', 'exited', 'notstarted')"
                    + " AND \"expected_revision\" >= -1"
                    + " AND \"result_revision\" = \"expected_revision\" + 1");
                table.CheckConstraint(
                    "CK_software_launch_transitions_fingerprint",
                    "length(\"config_fingerprint\") = 64"
                    + " AND \"config_fingerprint\""
                    + " NOT GLOB '*[^0-9A-Fa-f]*'");
                table.CheckConstraint(
                    "CK_software_launch_transitions_shape",
                    "(\"previous_state\" = 'starting'"
                    + " AND \"target_state\" = 'starting'"
                    + " AND \"expected_revision\" = -1"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"process_id\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"target_state\" = 'createdsuspended'"
                    + " AND \"previous_state\" = 'starting'"
                    + " AND \"expected_revision\" = 0"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"process_id\" IS NOT NULL"
                    + " AND \"process_id\" > 0"
                    + " AND \"process_creation_time_utc_file_time\" IS NOT NULL"
                    + " AND \"process_creation_time_utc_file_time\" > 0"
                    + " AND \"job_reference\" IS NOT NULL"
                    + " AND \"job_reference\" <> ''"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"target_state\" = 'running'"
                    + " AND \"previous_state\" = 'createdsuspended'"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"target_state\" = 'unknown'"
                    + " AND \"previous_state\" IN"
                    + " ('starting', 'createdsuspended', 'running')"
                    + " AND \"reason_code\" IS NOT NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"target_state\" = 'exited'"
                    + " AND \"previous_state\" IN "
                    + "('starting', 'createdsuspended', 'running', 'unknown')"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NOT NULL"
                    + " AND \"tree_exit_evidence_launch_id\" = \"launch_id\""
                    + " AND \"tree_exit_evidence_config_fingerprint\""
                    + " = \"config_fingerprint\""
                    + " AND \"no_process_evidence_id\" IS NULL"
                    + " AND \"no_process_evidence_launch_id\" IS NULL"
                    + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_reason\" IS NULL)"
                    + " OR (\"target_state\" = 'notstarted'"
                    + " AND \"previous_state\" = 'starting'"
                    + " AND \"reason_code\" IS NULL"
                    + " AND \"process_id\" IS NULL"
                    + " AND \"process_creation_time_utc_file_time\" IS NULL"
                    + " AND \"job_reference\" IS NULL"
                    + " AND \"tree_exit_evidence_id\" IS NULL"
                    + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                    + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                    + " AND \"no_process_evidence_id\" IS NOT NULL"
                    + " AND \"no_process_evidence_launch_id\" = \"launch_id\""
                    + " AND \"no_process_evidence_config_fingerprint\""
                    + " = \"config_fingerprint\""
                    + " AND \"no_process_reason\" IS NOT NULL)");
                table.ForeignKey(
                    "FK_software_launch_transitions_operations_launch_id",
                    row => row.launch_id,
                    principalTable: "software_launch_operations",
                    principalColumn: "launch_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_software_launch_operations_package_id_state",
            table: "software_launch_operations",
            columns: new[] { "package_id", "state" });

        migrationBuilder.CreateIndex(
            name: "IX_software_launch_operations_package_id_launch_ordinal_config_fingerprint",
            table: "software_launch_operations",
            columns: new[]
            {
                "package_id",
                "launch_ordinal",
                "config_fingerprint"
            });

        migrationBuilder.CreateIndex(
            name: "IX_software_launch_operations_import_operation_id",
            table: "software_launch_operations",
            column: "import_operation_id");

        migrationBuilder.CreateIndex(
            name: "IX_software_launch_transitions_launch_id",
            table: "software_launch_transitions",
            column: "launch_id");

        migrationBuilder.CreateIndex(
            name: "IX_software_launch_transitions_launch_id_recorded_at_utc",
            table: "software_launch_transitions",
            columns: new[] { "launch_id", "recorded_at_utc" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "software_launch_transitions");
        migrationBuilder.DropTable(
            name: "software_launch_operations");
    }
}
