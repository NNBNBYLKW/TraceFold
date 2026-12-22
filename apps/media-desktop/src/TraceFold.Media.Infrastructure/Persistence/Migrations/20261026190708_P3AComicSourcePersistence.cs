using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P3AComicSourcePersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "source_kind",
                table: "comic_source_versions",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "CbzArchive");

            migrationBuilder.AddColumn<long>(
                name: "archive_compressed_length",
                table: "comic_pages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "archive_crc32",
                table: "comic_pages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "archive_entry_index",
                table: "comic_pages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_time_origin",
                table: "comic_pages",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_time_quality",
                table: "comic_pages",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "source_time_resolution_seconds",
                table: "comic_pages",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_time_zone_confidence",
                table: "comic_pages",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "source_utc_instant",
                table: "comic_pages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "source_wall_time",
                table: "comic_pages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "comic_source_directories",
                columns: table => new
                {
                    source_version_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    relative_path = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_comic_source_directories", x => new { x.source_version_id, x.relative_path });
                    table.ForeignKey(
                        name: "FK_comic_source_directories_comic_source_versions_source_version_id",
                        column: x => x.source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_source_files",
                columns: table => new
                {
                    source_version_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    relative_path = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    length = table.Column<long>(type: "INTEGER", nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_comic_source_files", x => new { x.source_version_id, x.relative_path });
                    table.ForeignKey(
                        name: "FK_comic_source_files_comic_source_versions_source_version_id",
                        column: x => x.source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql(
                """
                UPDATE "comic_pages"
                SET
                    "archive_entry_index" = "entry_index",
                    "archive_compressed_length" = "compressed_length",
                    "archive_crc32" = "crc32";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "comic_source_directories");

            migrationBuilder.DropTable(
                name: "comic_source_files");

            migrationBuilder.DropColumn(
                name: "source_kind",
                table: "comic_source_versions");

            migrationBuilder.DropColumn(
                name: "archive_compressed_length",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "archive_crc32",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "archive_entry_index",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "source_time_origin",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "source_time_quality",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "source_time_resolution_seconds",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "source_time_zone_confidence",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "source_utc_instant",
                table: "comic_pages");

            migrationBuilder.DropColumn(
                name: "source_wall_time",
                table: "comic_pages");
        }
    }
}
