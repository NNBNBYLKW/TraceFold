using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    public partial class P2P3AComicManifest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "retained_for_reconciliation_id",
                table: "ingest_cleanup_entries",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "retained_at_utc",
                table: "ingest_cleanup_entries",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "comic_volumes",
                columns: table => new
                {
                    asset_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    active_source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: true),
                    volume_state = table.Column<string>(
                        type: "TEXT",
                        maxLength: 32,
                        nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_comic_volumes", x => x.asset_id);
                    table.ForeignKey(
                        name: "FK_comic_volumes_media_assets_asset_id",
                        column: x => x.asset_id,
                        principalTable: "media_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_source_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    comic_asset_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    source_sha256 = table.Column<string>(
                        type: "TEXT",
                        maxLength: 64,
                        nullable: false),
                    source_length = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    manifest_version = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    order_version = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    history_version = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    current_order_snapshot_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false),
                    retired_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_comic_source_versions",
                        x => x.id);
                    table.ForeignKey(
                        name: "FK_comic_source_versions_comic_volumes_comic_asset_id",
                        column: x => x.comic_asset_id,
                        principalTable: "comic_volumes",
                        principalColumn: "asset_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_pages",
                columns: table => new
                {
                    source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    entry_index = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    entry_name = table.Column<string>(
                        type: "TEXT",
                        maxLength: 4096,
                        nullable: false),
                    source_order = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    display_order = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    image_format = table.Column<string>(
                        type: "TEXT",
                        maxLength: 32,
                        nullable: false),
                    length = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    compressed_length = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    crc32 = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    width = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    height = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    content_sha256 = table.Column<string>(
                        type: "TEXT",
                        maxLength: 64,
                        nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_comic_pages",
                        x => new { x.source_version_id, x.id });
                    table.ForeignKey(
                        name: "FK_comic_pages_comic_source_versions_source_version_id",
                        column: x => x.source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_order_snapshots",
                columns: table => new
                {
                    id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    sequence = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    display_page_ids_json = table.Column<string>(
                        type: "TEXT",
                        nullable: false),
                    order_kind = table.Column<string>(
                        type: "TEXT",
                        maxLength: 32,
                        nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false),
                    superseded_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_comic_order_snapshots",
                        x => x.id);
                    table.ForeignKey(
                        name: "FK_comic_order_snapshots_comic_source_versions_source_version_id",
                        column: x => x.source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_reading_progress",
                columns: table => new
                {
                    source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    current_page_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: true),
                    page_offset = table.Column<double>(
                        type: "REAL",
                        nullable: false),
                    is_completed = table.Column<bool>(
                        type: "INTEGER",
                        nullable: false),
                    progress_version = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_comic_reading_progress",
                        x => x.source_version_id);
                    table.ForeignKey(
                        name: "FK_comic_reading_progress_comic_pages_source_version_id_current_page_id",
                        columns: x => new
                        {
                            x.source_version_id,
                            x.current_page_id
                        },
                        principalTable: "comic_pages",
                        principalColumns: new[] { "source_version_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_comic_reading_progress_comic_source_versions_source_version_id",
                        column: x => x.source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_bookmarks",
                columns: table => new
                {
                    id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    page_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    page_offset = table.Column<double>(
                        type: "REAL",
                        nullable: false),
                    label = table.Column<string>(
                        type: "TEXT",
                        maxLength: 512,
                        nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_comic_bookmarks", x => x.id);
                    table.ForeignKey(
                        name: "FK_comic_bookmarks_comic_pages_source_version_id_page_id",
                        columns: x => new { x.source_version_id, x.page_id },
                        principalTable: "comic_pages",
                        principalColumns: new[] { "source_version_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_comic_bookmarks_comic_source_versions_source_version_id",
                        column: x => x.source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_reconciliations",
                columns: table => new
                {
                    id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    comic_asset_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    previous_source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    current_source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    ingest_operation_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: true),
                    state = table.Column<string>(
                        type: "TEXT",
                        maxLength: 32,
                        nullable: false),
                    decision_version = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    retained_backup_relative_path = table.Column<string>(
                        type: "TEXT",
                        maxLength: 4096,
                        nullable: true),
                    retained_backup_size = table.Column<long>(
                        type: "INTEGER",
                        nullable: true),
                    retained_backup_sha256 = table.Column<string>(
                        type: "TEXT",
                        maxLength: 64,
                        nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false),
                    resolved_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_comic_reconciliations",
                        x => x.id);
                    table.ForeignKey(
                        name: "FK_comic_reconciliations_comic_source_versions_current_source_version_id",
                        column: x => x.current_source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.NoAction);
                    table.ForeignKey(
                        name: "FK_comic_reconciliations_comic_source_versions_previous_source_version_id",
                        column: x => x.previous_source_version_id,
                        principalTable: "comic_source_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.NoAction);
                    table.ForeignKey(
                        name: "FK_comic_reconciliations_comic_volumes_comic_asset_id",
                        column: x => x.comic_asset_id,
                        principalTable: "comic_volumes",
                        principalColumn: "asset_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_comic_reconciliations_ingest_operations_ingest_operation_id",
                        column: x => x.ingest_operation_id,
                        principalTable: "ingest_operations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.NoAction);
                });

            migrationBuilder.CreateTable(
                name: "comic_page_mappings",
                columns: table => new
                {
                    reconciliation_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    previous_page_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    previous_source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    selected_current_page_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: true),
                    current_source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    match_kind = table.Column<string>(
                        type: "TEXT",
                        maxLength: 32,
                        nullable: false),
                    confidence = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    review_state = table.Column<string>(
                        type: "TEXT",
                        maxLength: 32,
                        nullable: false),
                    candidates_truncated = table.Column<bool>(
                        type: "INTEGER",
                        nullable: false,
                        defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_comic_page_mappings",
                        x => new
                        {
                            x.reconciliation_id,
                            x.previous_page_id
                        });
                    table.ForeignKey(
                        name: "FK_comic_page_mappings_comic_pages_current_source_version_id_selected_current_page_id",
                        columns: x => new
                        {
                            x.current_source_version_id,
                            x.selected_current_page_id
                        },
                        principalTable: "comic_pages",
                        principalColumns: new[] { "source_version_id", "id" },
                        onDelete: ReferentialAction.NoAction);
                    table.ForeignKey(
                        name: "FK_comic_page_mappings_comic_pages_previous_source_version_id_previous_page_id",
                        columns: x => new
                        {
                            x.previous_source_version_id,
                            x.previous_page_id
                        },
                        principalTable: "comic_pages",
                        principalColumns: new[] { "source_version_id", "id" },
                        onDelete: ReferentialAction.NoAction);
                    table.ForeignKey(
                        name: "FK_comic_page_mappings_comic_reconciliations_reconciliation_id",
                        column: x => x.reconciliation_id,
                        principalTable: "comic_reconciliations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "comic_page_mapping_candidates",
                columns: table => new
                {
                    reconciliation_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    previous_page_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    current_page_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    current_source_version_id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    rank = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    match_kind = table.Column<string>(
                        type: "TEXT",
                        maxLength: 32,
                        nullable: false),
                    confidence = table.Column<int>(
                        type: "INTEGER",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_comic_page_mapping_candidates",
                        x => new
                        {
                            x.reconciliation_id,
                            x.previous_page_id,
                            x.current_page_id
                        });
                    table.ForeignKey(
                        name: "FK_comic_page_mapping_candidates_comic_page_mappings_reconciliation_id_previous_page_id",
                        columns: x => new
                        {
                            x.reconciliation_id,
                            x.previous_page_id
                        },
                        principalTable: "comic_page_mappings",
                        principalColumns: new[]
                        {
                            "reconciliation_id",
                            "previous_page_id"
                        },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_comic_page_mapping_candidates_comic_pages_current_source_version_id_current_page_id",
                        columns: x => new
                        {
                            x.current_source_version_id,
                            x.current_page_id
                        },
                        principalTable: "comic_pages",
                        principalColumns: new[] { "source_version_id", "id" },
                        onDelete: ReferentialAction.NoAction);
                });

            migrationBuilder.CreateIndex(
                name: "IX_comic_volumes_active_source_version_id",
                table: "comic_volumes",
                column: "active_source_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_comic_source_versions_comic_asset_id_source_sha256_source_length_manifest_version",
                table: "comic_source_versions",
                columns: new[]
                {
                    "comic_asset_id",
                    "source_sha256",
                    "source_length",
                    "manifest_version"
                },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_source_versions_current_order_snapshot_id",
                table: "comic_source_versions",
                column: "current_order_snapshot_id");

            migrationBuilder.CreateIndex(
                name: "IX_comic_pages_source_version_id_display_order",
                table: "comic_pages",
                columns: new[] { "source_version_id", "display_order" });

            migrationBuilder.CreateIndex(
                name: "IX_comic_pages_source_version_id_entry_index",
                table: "comic_pages",
                columns: new[] { "source_version_id", "entry_index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_pages_source_version_id_source_order",
                table: "comic_pages",
                columns: new[] { "source_version_id", "source_order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_order_snapshots_source_version_id_sequence",
                table: "comic_order_snapshots",
                columns: new[] { "source_version_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_reading_progress_current_page_id_source_version_id",
                table: "comic_reading_progress",
                columns: new[] { "current_page_id", "source_version_id" });

            migrationBuilder.CreateIndex(
                name: "IX_comic_reading_progress_source_version_id_current_page_id",
                table: "comic_reading_progress",
                columns: new[] { "source_version_id", "current_page_id" });

            migrationBuilder.CreateIndex(
                name: "IX_comic_bookmarks_source_version_id_page_id",
                table: "comic_bookmarks",
                columns: new[] { "source_version_id", "page_id" });

            migrationBuilder.CreateIndex(
                name: "IX_comic_reconciliations_comic_asset_id_previous_source_version_id_current_source_version_id_ingest_operation_id",
                table: "comic_reconciliations",
                columns: new[]
                {
                    "comic_asset_id",
                    "previous_source_version_id",
                    "current_source_version_id",
                    "ingest_operation_id"
                },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_comic_reconciliations_ingest_operation_id",
                table: "comic_reconciliations",
                column: "ingest_operation_id");

            migrationBuilder.CreateIndex(
                name: "IX_comic_reconciliations_current_source_version_id",
                table: "comic_reconciliations",
                column: "current_source_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_comic_reconciliations_previous_source_version_id",
                table: "comic_reconciliations",
                column: "previous_source_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_comic_page_mappings_previous_source_version_id_previous_page_id",
                table: "comic_page_mappings",
                columns: new[]
                {
                    "previous_source_version_id",
                    "previous_page_id"
                });

            migrationBuilder.CreateIndex(
                name: "IX_comic_page_mappings_current_source_version_id_selected_current_page_id",
                table: "comic_page_mappings",
                columns: new[]
                {
                    "current_source_version_id",
                    "selected_current_page_id"
                });

            migrationBuilder.CreateIndex(
                name: "IX_comic_page_mapping_candidates_current_source_version_id_current_page_id",
                table: "comic_page_mapping_candidates",
                columns: new[] { "current_source_version_id", "current_page_id" });

            migrationBuilder.CreateIndex(
                name: "IX_comic_page_mapping_candidates_reconciliation_id_previous_page_id_rank",
                table: "comic_page_mapping_candidates",
                columns: new[]
                {
                    "reconciliation_id",
                    "previous_page_id",
                    "rank"
                },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ingest_cleanup_entries_retained_for_reconciliation_id",
                table: "ingest_cleanup_entries",
                column: "retained_for_reconciliation_id");

            migrationBuilder.AddForeignKey(
                name: "FK_comic_volumes_comic_source_versions_active_source_version_id",
                table: "comic_volumes",
                column: "active_source_version_id",
                principalTable: "comic_source_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: "FK_ingest_cleanup_entries_comic_reconciliations_retained_for_reconciliation_id",
                table: "ingest_cleanup_entries",
                column: "retained_for_reconciliation_id",
                principalTable: "comic_reconciliations",
                principalColumn: "id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_volumes_active_source_same_asset_insert"
                BEFORE INSERT ON "comic_volumes"
                WHEN NEW."active_source_version_id" IS NOT NULL
                    AND NOT EXISTS (
                        SELECT 1
                        FROM "comic_source_versions"
                        WHERE "id" = NEW."active_source_version_id"
                            AND "comic_asset_id" = NEW."asset_id"
                    )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic volume active source version belongs to another asset');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_volumes_active_source_same_asset_update"
                BEFORE UPDATE OF
                    "asset_id",
                    "active_source_version_id"
                ON "comic_volumes"
                WHEN NEW."active_source_version_id" IS NOT NULL
                    AND NOT EXISTS (
                        SELECT 1
                        FROM "comic_source_versions"
                        WHERE "id" = NEW."active_source_version_id"
                            AND "comic_asset_id" = NEW."asset_id"
                    )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic volume active source version belongs to another asset');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_source_versions_current_order_same_version_insert"
                BEFORE INSERT ON "comic_source_versions"
                WHEN NEW."current_order_snapshot_id" IS NOT NULL
                    AND NOT EXISTS (
                        SELECT 1
                        FROM "comic_order_snapshots"
                        WHERE "id" = NEW."current_order_snapshot_id"
                            AND "source_version_id" = NEW."id"
                    )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic source version current order belongs to another source version');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_source_versions_current_order_same_version_update"
                BEFORE UPDATE OF
                    "id",
                    "current_order_snapshot_id"
                ON "comic_source_versions"
                WHEN NEW."current_order_snapshot_id" IS NOT NULL
                    AND NOT EXISTS (
                        SELECT 1
                        FROM "comic_order_snapshots"
                        WHERE "id" = NEW."current_order_snapshot_id"
                            AND "source_version_id" = NEW."id"
                    )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic source version current order belongs to another source version');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_reconciliations_same_asset_insert"
                BEFORE INSERT ON "comic_reconciliations"
                WHEN NEW."previous_source_version_id" =
                        NEW."current_source_version_id"
                    OR (
                        SELECT COUNT(*)
                        FROM "comic_source_versions"
                        WHERE "id" IN (
                            NEW."previous_source_version_id",
                            NEW."current_source_version_id")
                            AND "comic_asset_id" = NEW."comic_asset_id"
                    ) <> 2
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic reconciliation versions must differ and belong to the same asset');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_reconciliations_same_asset_update"
                BEFORE UPDATE OF
                    "comic_asset_id",
                    "previous_source_version_id",
                    "current_source_version_id"
                ON "comic_reconciliations"
                WHEN NEW."previous_source_version_id" =
                        NEW."current_source_version_id"
                    OR (
                        SELECT COUNT(*)
                        FROM "comic_source_versions"
                        WHERE "id" IN (
                            NEW."previous_source_version_id",
                            NEW."current_source_version_id")
                            AND "comic_asset_id" = NEW."comic_asset_id"
                    ) <> 2
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic reconciliation versions must differ and belong to the same asset');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_page_mappings_reconcile_versions_insert"
                BEFORE INSERT ON "comic_page_mappings"
                WHEN NOT EXISTS (
                    SELECT 1
                    FROM "comic_reconciliations"
                    WHERE "id" = NEW."reconciliation_id"
                        AND "previous_source_version_id" =
                            NEW."previous_source_version_id"
                        AND "current_source_version_id" =
                            NEW."current_source_version_id"
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic page mapping differs from its reconciliation versions');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_page_mappings_reconcile_versions_update"
                BEFORE UPDATE OF
                    "reconciliation_id",
                    "previous_source_version_id",
                    "current_source_version_id"
                ON "comic_page_mappings"
                WHEN NOT EXISTS (
                    SELECT 1
                    FROM "comic_reconciliations"
                    WHERE "id" = NEW."reconciliation_id"
                        AND "previous_source_version_id" =
                            NEW."previous_source_version_id"
                        AND "current_source_version_id" =
                            NEW."current_source_version_id"
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic page mapping differs from its reconciliation versions');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_page_mapping_candidates_reconcile_versions_insert"
                BEFORE INSERT ON "comic_page_mapping_candidates"
                WHEN NOT EXISTS (
                    SELECT 1
                    FROM "comic_reconciliations"
                    WHERE "id" = NEW."reconciliation_id"
                        AND "current_source_version_id" =
                            NEW."current_source_version_id"
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic page mapping candidate differs from its reconciliation source version');
                END;
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "TR_comic_page_mapping_candidates_reconcile_versions_update"
                BEFORE UPDATE OF
                    "reconciliation_id",
                    "current_source_version_id",
                    "current_page_id"
                ON "comic_page_mapping_candidates"
                WHEN NOT EXISTS (
                    SELECT 1
                    FROM "comic_reconciliations"
                    WHERE "id" = NEW."reconciliation_id"
                        AND "current_source_version_id" =
                            NEW."current_source_version_id"
                )
                BEGIN
                    SELECT RAISE(
                        ABORT,
                        'comic page mapping candidate differs from its reconciliation source version');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_page_mapping_candidates_reconcile_versions_update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_page_mapping_candidates_reconcile_versions_insert\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_page_mappings_reconcile_versions_update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_page_mappings_reconcile_versions_insert\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_reconciliations_same_asset_update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_reconciliations_same_asset_insert\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_source_versions_current_order_same_version_update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_source_versions_current_order_same_version_insert\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_volumes_active_source_same_asset_update\";");
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS " +
                "\"TR_comic_volumes_active_source_same_asset_insert\";");

            migrationBuilder.DropForeignKey(
                name: "FK_comic_volumes_comic_source_versions_active_source_version_id",
                table: "comic_volumes");

            migrationBuilder.DropForeignKey(
                name: "FK_ingest_cleanup_entries_comic_reconciliations_retained_for_reconciliation_id",
                table: "ingest_cleanup_entries");

            migrationBuilder.DropTable(name: "comic_bookmarks");
            migrationBuilder.DropTable(name: "comic_page_mapping_candidates");
            migrationBuilder.DropTable(name: "comic_page_mappings");
            migrationBuilder.DropTable(name: "comic_reading_progress");
            migrationBuilder.DropTable(name: "comic_order_snapshots");
            migrationBuilder.DropTable(name: "comic_reconciliations");
            migrationBuilder.DropTable(name: "comic_pages");
            migrationBuilder.DropTable(name: "comic_source_versions");
            migrationBuilder.DropTable(name: "comic_volumes");

            migrationBuilder.DropIndex(
                name: "IX_ingest_cleanup_entries_retained_for_reconciliation_id",
                table: "ingest_cleanup_entries");

            migrationBuilder.DropColumn(
                name: "retained_for_reconciliation_id",
                table: "ingest_cleanup_entries");

            migrationBuilder.DropColumn(
                name: "retained_at_utc",
                table: "ingest_cleanup_entries");
        }
    }
}
