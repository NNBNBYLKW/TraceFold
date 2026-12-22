using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    public partial class D3LibraryLifecyclePersistence : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "lifecycle_state",
                table: "media_assets",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "active");

            migrationBuilder.AddColumn<long>(
                name: "lifecycle_version",
                table: "media_assets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddCheckConstraint(
                name: "CK_media_assets_lifecycle_state_version",
                table: "media_assets",
                sql: "\"lifecycle_state\" IN ('active', 'archived', 'removed')"
                    + " AND \"lifecycle_version\" > 0");

            migrationBuilder.CreateTable(
                name: "library_lifecycle_operations",
                columns: table => new
                {
                    operation_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    asset_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    payload_version = table.Column<int>(
                        type: "INTEGER",
                        nullable: false,
                        defaultValue: 1),
                    intent_json = table.Column<string>(
                        type: "TEXT",
                        nullable: false),
                    result_json = table.Column<string>(
                        type: "TEXT",
                        nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_library_lifecycle_operations",
                        row => row.operation_id);
                    table.CheckConstraint(
                        "CK_library_lifecycle_operations_payload_version",
                        "\"payload_version\" >= 1");
                });

            migrationBuilder.CreateIndex(
                name: "IX_library_lifecycle_operations_asset_id",
                table: "library_lifecycle_operations",
                column: "asset_id");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "library_lifecycle_operations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_media_assets_lifecycle_state_version",
                table: "media_assets");

            migrationBuilder.DropColumn(
                name: "lifecycle_version",
                table: "media_assets");

            migrationBuilder.DropColumn(
                name: "lifecycle_state",
                table: "media_assets");
        }
    }
}
