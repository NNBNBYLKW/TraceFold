using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P3AComicSourceKindIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_comic_source_versions_comic_asset_id_source_sha256_source_length_manifest_version",
                table: "comic_source_versions");

            migrationBuilder.DropIndex(
                name: "IX_comic_pages_source_version_id_entry_index",
                table: "comic_pages");

            migrationBuilder.CreateIndex(
                name: "IX_comic_source_versions_comic_asset_id_source_kind_source_sha256_source_length_manifest_version",
                table: "comic_source_versions",
                columns: new[] { "comic_asset_id", "source_kind", "source_sha256", "source_length", "manifest_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_pages_source_version_id_archive_entry_index",
                table: "comic_pages",
                columns: new[] { "source_version_id", "archive_entry_index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_pages_source_version_id_entry_index",
                table: "comic_pages",
                columns: new[] { "source_version_id", "entry_index" });

            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_pages_source_kind_archive_fields_insert"
                BEFORE INSERT ON "comic_pages"
                WHEN (
                    (SELECT "source_kind"
                     FROM "comic_source_versions"
                     WHERE "id" = NEW."source_version_id") = 'CbzArchive'
                    AND (
                        NEW."archive_entry_index" IS NOT NULL
                        OR NEW."archive_compressed_length" IS NOT NULL
                        OR NEW."archive_crc32" IS NOT NULL
                    )
                    AND (
                        NEW."archive_entry_index" IS NULL
                        OR NEW."archive_compressed_length" IS NULL
                        OR NEW."archive_crc32" IS NULL
                    )
                ) OR (
                    (SELECT "source_kind"
                     FROM "comic_source_versions"
                     WHERE "id" = NEW."source_version_id") = 'ImageDirectory'
                    AND (
                        NEW."archive_entry_index" IS NOT NULL
                        OR NEW."archive_compressed_length" IS NOT NULL
                        OR NEW."archive_crc32" IS NOT NULL
                        OR NEW."content_sha256" IS NULL
                    )
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic page archive fields do not match source kind');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_pages_source_kind_archive_fields_update"
                BEFORE UPDATE OF
                    "source_version_id",
                    "archive_entry_index",
                    "archive_compressed_length",
                    "archive_crc32",
                    "content_sha256"
                ON "comic_pages"
                WHEN (
                    (SELECT "source_kind"
                     FROM "comic_source_versions"
                     WHERE "id" = NEW."source_version_id") = 'CbzArchive'
                    AND (
                        NEW."archive_entry_index" IS NOT NULL
                        OR NEW."archive_compressed_length" IS NOT NULL
                        OR NEW."archive_crc32" IS NOT NULL
                    )
                    AND (
                        NEW."archive_entry_index" IS NULL
                        OR NEW."archive_compressed_length" IS NULL
                        OR NEW."archive_crc32" IS NULL
                    )
                ) OR (
                    (SELECT "source_kind"
                     FROM "comic_source_versions"
                     WHERE "id" = NEW."source_version_id") = 'ImageDirectory'
                    AND (
                        NEW."archive_entry_index" IS NOT NULL
                        OR NEW."archive_compressed_length" IS NOT NULL
                        OR NEW."archive_crc32" IS NOT NULL
                        OR NEW."content_sha256" IS NULL
                    )
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic page archive fields do not match source kind');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_source_versions_kind_archive_pages_update"
                BEFORE UPDATE OF "source_kind" ON "comic_source_versions"
                WHEN (
                    NEW."source_kind" = 'CbzArchive'
                    AND EXISTS (
                        SELECT 1
                        FROM "comic_pages"
                        WHERE "source_version_id" = OLD."id"
                            AND (
                                "archive_entry_index" IS NOT NULL
                                OR "archive_compressed_length" IS NOT NULL
                                OR "archive_crc32" IS NOT NULL
                            )
                            AND (
                                "archive_entry_index" IS NULL
                                OR "archive_compressed_length" IS NULL
                                OR "archive_crc32" IS NULL
                            )
                    )
                ) OR (
                    NEW."source_kind" = 'ImageDirectory'
                    AND EXISTS (
                        SELECT 1
                        FROM "comic_pages"
                        WHERE "source_version_id" = OLD."id"
                            AND (
                                "archive_entry_index" IS NOT NULL
                                OR "archive_compressed_length" IS NOT NULL
                                OR "archive_crc32" IS NOT NULL
                                OR "content_sha256" IS NULL
                            )
                    )
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic source kind conflicts with existing page fields');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_source_versions_kind_archive_pages_update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_pages_source_kind_archive_fields_update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_pages_source_kind_archive_fields_insert\";");

            migrationBuilder.DropIndex(
                name: "IX_comic_source_versions_comic_asset_id_source_kind_source_sha256_source_length_manifest_version",
                table: "comic_source_versions");

            migrationBuilder.DropIndex(
                name: "IX_comic_pages_source_version_id_archive_entry_index",
                table: "comic_pages");

            migrationBuilder.DropIndex(
                name: "IX_comic_pages_source_version_id_entry_index",
                table: "comic_pages");

            migrationBuilder.CreateIndex(
                name: "IX_comic_source_versions_comic_asset_id_source_sha256_source_length_manifest_version",
                table: "comic_source_versions",
                columns: new[] { "comic_asset_id", "source_sha256", "source_length", "manifest_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_pages_source_version_id_entry_index",
                table: "comic_pages",
                columns: new[] { "source_version_id", "entry_index" },
                unique: true);
        }
    }
}
