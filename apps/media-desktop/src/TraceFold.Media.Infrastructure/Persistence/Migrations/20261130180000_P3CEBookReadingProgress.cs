using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(MediaDesktopDbContext))]
    [Migration("20261130180000_P3CEBookReadingProgress")]
    public partial class P3CEBookReadingProgress : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE "ebook_reading_progress" (
                    "id" TEXT NOT NULL CONSTRAINT "PK_ebook_reading_progress" PRIMARY KEY,
                    "asset_id" TEXT NOT NULL,
                    "source_length" INTEGER NOT NULL,
                    "source_sha256" TEXT NOT NULL,
                    "format" TEXT NOT NULL,
                    "position_index0" INTEGER NOT NULL,
                    "position_count" INTEGER NOT NULL,
                    "updated_at_utc" TEXT NOT NULL,
                    "updated_at_utc_ticks" INTEGER NOT NULL,
                    CONSTRAINT "CK_ebook_reading_progress_format"
                        CHECK ("format" IN ('pdf', 'epub')),
                    CONSTRAINT "CK_ebook_reading_progress_position"
                        CHECK ("position_count" > 0
                            AND "position_index0" >= 0
                            AND "position_index0" < "position_count"),
                    CONSTRAINT "CK_ebook_reading_progress_source"
                        CHECK ("source_length" > 0
                            AND length("source_sha256") = 64),
                    CONSTRAINT "FK_ebook_reading_progress_media_assets_asset_id"
                        FOREIGN KEY ("asset_id")
                        REFERENCES "media_assets" ("id")
                        ON DELETE RESTRICT
                );

                CREATE UNIQUE INDEX
                    "IX_ebook_reading_progress_asset_id_source_length_source_sha256_format"
                ON "ebook_reading_progress" (
                    "asset_id",
                    "source_length",
                    "source_sha256",
                    "format");
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TABLE "ebook_reading_progress";
                """);
        }
    }
}
