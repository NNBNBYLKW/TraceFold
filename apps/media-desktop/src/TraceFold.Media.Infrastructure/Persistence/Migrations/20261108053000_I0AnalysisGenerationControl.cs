using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261108053000_I0AnalysisGenerationControl")]
public partial class I0AnalysisGenerationControl : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "analysis_source_generations",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                record_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_analysis_source_generations",
                    row => row.space_id);
            });

        migrationBuilder.CreateTable(
            name: "analysis_generation_control_operations",
            columns: table => new
            {
                operation_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 16,
                    nullable: false),
                space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                dimension = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: true),
                previous_space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                previous_source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: true),
                previous_restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: true),
                previous_revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: true),
                next_space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                next_source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                next_restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                next_revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                event_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                event_kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                event_space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                event_sequence = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                event_recorded_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                effect_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                applied_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                record_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_analysis_generation_control_operations",
                    row => row.operation_id);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "analysis_generation_control_operations");

        migrationBuilder.DropTable(
            name: "analysis_source_generations");
    }
}
