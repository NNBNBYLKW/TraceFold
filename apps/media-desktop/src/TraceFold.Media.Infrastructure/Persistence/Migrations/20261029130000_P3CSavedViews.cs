using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(MediaDesktopDbContext))]
    [Migration("20261029130000_P3CSavedViews")]
    public partial class P3CSavedViews : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "saved_views",
                columns: table => new
                {
                    id = table.Column<Guid>(
                        type: "TEXT",
                        nullable: false),
                    name = table.Column<string>(
                        type: "TEXT",
                        maxLength: 128,
                        nullable: false),
                    version = table.Column<long>(
                        type: "INTEGER",
                        nullable: false),
                    definition_version = table.Column<int>(
                        type: "INTEGER",
                        nullable: false),
                    definition_json = table.Column<string>(
                        type: "TEXT",
                        maxLength: 16384,
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_saved_views",
                        row => row.id);
                    table.CheckConstraint(
                        "CK_saved_views_name_length",
                        "length(\"name\") BETWEEN 1 AND 128");
                    table.CheckConstraint(
                        "CK_saved_views_version",
                        "\"version\" >= 1");
                    table.CheckConstraint(
                        "CK_saved_views_definition_version",
                        "\"definition_version\" >= 1");
                    table.CheckConstraint(
                        "CK_saved_views_definition_bytes",
                        "length(CAST(\"definition_json\" AS BLOB)) <= 16384");
                });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "saved_views");
        }
    }
}
