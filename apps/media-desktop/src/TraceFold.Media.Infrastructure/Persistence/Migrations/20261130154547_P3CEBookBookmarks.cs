using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P3CEBookBookmarks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ebook_bookmarks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "TEXT", nullable: false),
                    asset_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    source_length = table.Column<long>(type: "INTEGER", nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    format = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    position_index0 = table.Column<int>(type: "INTEGER", nullable: false),
                    position_count = table.Column<int>(type: "INTEGER", nullable: false),
                    label = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ebook_bookmarks", x => x.id);
                    table.CheckConstraint("CK_ebook_bookmarks_format", "\"format\" IN ('pdf', 'epub')");
                    table.CheckConstraint("CK_ebook_bookmarks_label", "length(trim(\"label\")) > 0 AND length(\"label\") <= 120");
                    table.CheckConstraint("CK_ebook_bookmarks_position", "\"position_count\" > 0 AND \"position_index0\" >= 0 AND \"position_index0\" < \"position_count\"");
                    table.CheckConstraint("CK_ebook_bookmarks_source", "\"source_length\" > 0 AND length(\"source_sha256\") = 64");
                    table.ForeignKey(
                        name: "FK_ebook_bookmarks_media_assets_asset_id",
                        column: x => x.asset_id,
                        principalTable: "media_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ebook_bookmarks_asset_id_source_length_source_sha256_format_created_at_utc_ticks",
                table: "ebook_bookmarks",
                columns: new[] { "asset_id", "source_length", "source_sha256", "format", "created_at_utc_ticks" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ebook_bookmarks");
        }
    }
}
