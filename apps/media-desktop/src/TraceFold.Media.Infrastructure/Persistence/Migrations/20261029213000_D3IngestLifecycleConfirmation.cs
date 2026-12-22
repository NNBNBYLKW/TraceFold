using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261029213000_D3IngestLifecycleConfirmation")]
public partial class D3IngestLifecycleConfirmation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long?>(
            name: "asset_lifecycle_version",
            table: "conflict_matches",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<long?>(
            name: "replacement_asset_lifecycle_version",
            table: "ingest_operations",
            type: "INTEGER",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "replacement_asset_lifecycle_version",
            table: "ingest_operations");

        migrationBuilder.DropColumn(
            name: "asset_lifecycle_version",
            table: "conflict_matches");
    }
}
