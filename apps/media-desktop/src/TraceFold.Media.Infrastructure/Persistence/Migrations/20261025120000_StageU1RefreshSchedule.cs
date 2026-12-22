using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StageU1RefreshSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "auto_scan_interval_seconds",
                table: "app_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 5);

            migrationBuilder.AddColumn<bool>(
                name: "page_refresh_enabled",
                table: "app_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "page_refresh_interval_seconds",
                table: "app_settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 5);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "auto_scan_interval_seconds",
                table: "app_settings");

            migrationBuilder.DropColumn(
                name: "page_refresh_enabled",
                table: "app_settings");

            migrationBuilder.DropColumn(
                name: "page_refresh_interval_seconds",
                table: "app_settings");
        }
    }
}
