using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    public partial class P3BAudioMetadata : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audio_session_state",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false),
                    revision = table.Column<long>(type: "INTEGER", nullable: false),
                    payload_json = table.Column<string>(
                        type: "TEXT",
                        maxLength: 524288,
                        nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(
                        type: "TEXT",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audio_session_state", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "audio_metadata",
                columns: table => new
                {
                    media_asset_id = table.Column<Guid>(type: "TEXT", nullable: false),
                    album = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    album_origin = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    album_artist = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    album_artist_origin = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    artist = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    artist_origin = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    track = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    track_origin = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    disc = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    disc_origin = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    year = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    year_origin = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    duration_ticks = table.Column<long>(type: "INTEGER", nullable: true),
                    bitrate = table.Column<long>(type: "INTEGER", nullable: true),
                    codec_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    sample_rate = table.Column<int>(type: "INTEGER", nullable: true),
                    channels = table.Column<int>(type: "INTEGER", nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audio_metadata", x => x.media_asset_id);
                    table.ForeignKey(
                        name: "FK_audio_metadata_media_assets_media_asset_id",
                        column: x => x.media_asset_id,
                        principalTable: "media_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "audio_metadata");
            migrationBuilder.DropTable(name: "audio_session_state");
        }
    }
}
