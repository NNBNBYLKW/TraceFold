using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261115140000_D6LibraryFavorites")]
public partial class D6LibraryFavorites : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "library_favorites",
            columns: table => new
            {
                asset_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                is_favorite = table.Column<bool>(
                    type: "INTEGER",
                    nullable: false),
                favorite_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_library_favorites",
                    row => row.asset_id);
                table.CheckConstraint(
                    "CK_library_favorites_observation",
                    "\"is_favorite\" IN (0, 1)"
                    + " AND \"favorite_version\" > 0");
                table.ForeignKey(
                    name: "FK_library_favorites_media_assets_asset_id",
                    column: row => row.asset_id,
                    principalTable: "media_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "library_favorites");
    }
}
