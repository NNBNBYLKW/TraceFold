using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(MediaDesktopDbContext))]
    [Migration("20261130170000_P3CEBookBookmarksRestrictDelete")]
    public partial class P3CEBookBookmarksRestrictDelete : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE "ebook_bookmarks_restrict" (
                    "id" TEXT NOT NULL CONSTRAINT "PK_ebook_bookmarks" PRIMARY KEY,
                    "asset_id" TEXT NOT NULL,
                    "source_length" INTEGER NOT NULL,
                    "source_sha256" TEXT NOT NULL,
                    "format" TEXT NOT NULL,
                    "position_index0" INTEGER NOT NULL,
                    "position_count" INTEGER NOT NULL,
                    "label" TEXT NOT NULL,
                    "created_at_utc" TEXT NOT NULL,
                    "created_at_utc_ticks" INTEGER NOT NULL,
                    CONSTRAINT "CK_ebook_bookmarks_format"
                        CHECK ("format" IN ('pdf', 'epub')),
                    CONSTRAINT "CK_ebook_bookmarks_label"
                        CHECK (length(trim("label")) > 0 AND length("label") <= 120),
                    CONSTRAINT "CK_ebook_bookmarks_position"
                        CHECK ("position_count" > 0
                            AND "position_index0" >= 0
                            AND "position_index0" < "position_count"),
                    CONSTRAINT "CK_ebook_bookmarks_source"
                        CHECK ("source_length" > 0
                            AND length("source_sha256") = 64),
                    CONSTRAINT "FK_ebook_bookmarks_media_assets_asset_id"
                        FOREIGN KEY ("asset_id")
                        REFERENCES "media_assets" ("id")
                        ON DELETE RESTRICT
                );

                INSERT INTO "ebook_bookmarks_restrict" (
                    "id",
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format",
                    "position_index0",
                    "position_count",
                    "label",
                    "created_at_utc",
                    "created_at_utc_ticks")
                SELECT
                    "id",
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format",
                    "position_index0",
                    "position_count",
                    "label",
                    "created_at_utc",
                    "created_at_utc_ticks"
                FROM "ebook_bookmarks";

                DROP TABLE "ebook_bookmarks";
                ALTER TABLE "ebook_bookmarks_restrict"
                    RENAME TO "ebook_bookmarks";

                CREATE INDEX
                    "IX_ebook_bookmarks_asset_id_source_length_source_sha256_format_created_at_utc_ticks"
                ON "ebook_bookmarks" (
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format",
                    "created_at_utc_ticks");
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE "ebook_bookmarks_cascade" (
                    "id" TEXT NOT NULL CONSTRAINT "PK_ebook_bookmarks" PRIMARY KEY,
                    "asset_id" TEXT NOT NULL,
                    "source_length" INTEGER NOT NULL,
                    "source_sha256" TEXT NOT NULL,
                    "format" TEXT NOT NULL,
                    "position_index0" INTEGER NOT NULL,
                    "position_count" INTEGER NOT NULL,
                    "label" TEXT NOT NULL,
                    "created_at_utc" TEXT NOT NULL,
                    "created_at_utc_ticks" INTEGER NOT NULL,
                    CONSTRAINT "CK_ebook_bookmarks_format"
                        CHECK ("format" IN ('pdf', 'epub')),
                    CONSTRAINT "CK_ebook_bookmarks_label"
                        CHECK (length(trim("label")) > 0 AND length("label") <= 120),
                    CONSTRAINT "CK_ebook_bookmarks_position"
                        CHECK ("position_count" > 0
                            AND "position_index0" >= 0
                            AND "position_index0" < "position_count"),
                    CONSTRAINT "CK_ebook_bookmarks_source"
                        CHECK ("source_length" > 0
                            AND length("source_sha256") = 64),
                    CONSTRAINT "FK_ebook_bookmarks_media_assets_asset_id"
                        FOREIGN KEY ("asset_id")
                        REFERENCES "media_assets" ("id")
                        ON DELETE CASCADE
                );

                INSERT INTO "ebook_bookmarks_cascade" (
                    "id",
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format",
                    "position_index0",
                    "position_count",
                    "label",
                    "created_at_utc",
                    "created_at_utc_ticks")
                SELECT
                    "id",
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format",
                    "position_index0",
                    "position_count",
                    "label",
                    "created_at_utc",
                    "created_at_utc_ticks"
                FROM "ebook_bookmarks";

                DROP TABLE "ebook_bookmarks";
                ALTER TABLE "ebook_bookmarks_cascade"
                    RENAME TO "ebook_bookmarks";

                CREATE INDEX
                    "IX_ebook_bookmarks_asset_id_source_length_source_sha256_format_created_at_utc_ticks"
                ON "ebook_bookmarks" (
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format",
                    "created_at_utc_ticks");
                """);
        }
    }
}
