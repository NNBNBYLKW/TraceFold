using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class D2LibraryMissingReassociationPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "library_missing_reassociation_operations",
                columns: table => new
                {
                    operation_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    asset_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    persistent_space_id = table.Column<Guid>(type: "TEXT", nullable: true),
                    library_root_volume_serial_number = table.Column<long>(type: "INTEGER", nullable: false),
                    library_root_file_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    payload_version = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    intent_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    old_actual_filename = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    old_relative_path = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    new_actual_filename = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    new_relative_path = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    new_normalized_relative_path = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    previous_metadata_version = table.Column<long>(type: "INTEGER", nullable: false),
                    new_metadata_version = table.Column<long>(type: "INTEGER", nullable: false),
                    size = table.Column<long>(type: "INTEGER", nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_library_missing_reassociation_operations", x => x.operation_id);
                    table.CheckConstraint("CK_library_missing_reassociation_payload_version", "\"payload_version\" >= 1");
                    table.CheckConstraint("CK_library_missing_reassociation_size", "\"size\" >= 0");
                    table.CheckConstraint("CK_library_missing_reassociation_versions", "\"previous_metadata_version\" >= 0 AND \"new_metadata_version\" = \"previous_metadata_version\" + 1");
                });

            migrationBuilder.CreateIndex(
                name: "IX_library_missing_reassociation_operations_asset_id",
                table: "library_missing_reassociation_operations",
                column: "asset_id");

            migrationBuilder.CreateIndex(
                name: "IX_library_missing_reassociation_operations_persistent_space_id_new_normalized_relative_path",
                table: "library_missing_reassociation_operations",
                columns: new[] { "persistent_space_id", "new_normalized_relative_path" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "library_missing_reassociation_operations");
        }
    }
}
