using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TraceFold.Media.Infrastructure.Persistence.Migrations;

[DbContext(typeof(MediaDesktopDbContext))]
[Migration("20261109160000_I0AnalysisJobPersistence")]
public partial class I0AnalysisJobPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "analysis_jobs",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                job_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                request_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                intent_space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                intent_asset_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                intent_source_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                intent_metadata_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                intent_page_order_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: true),
                intent_lifecycle_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                processor_key = table.Column<string>(
                    type: "TEXT",
                    maxLength: 128,
                    nullable: false),
                processor_version = table.Column<string>(
                    type: "TEXT",
                    maxLength: 128,
                    nullable: false),
                capability = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                input_dependencies = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                model_key = table.Column<string>(
                    type: "TEXT",
                    maxLength: 128,
                    nullable: true),
                model_version = table.Column<string>(
                    type: "TEXT",
                    maxLength: 128,
                    nullable: true),
                intent_locator_kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                intent_locator_data = table.Column<string>(
                    type: "TEXT",
                    maxLength: 1024,
                    nullable: false),
                parameter_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                intent_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                request_mode = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                retry_of_job_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                request_payload_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                requested_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                job_state = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                job_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                attempt = table.Column<int>(
                    type: "INTEGER",
                    nullable: false),
                claim_owner_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                claim_ownership_token = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                claim_claimed_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                claim_expires_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                selected_artifact_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                reason_code = table.Column<string>(
                    type: "TEXT",
                    maxLength: 512,
                    nullable: true),
                job_created_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                job_updated_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                authorization_grant_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                authorization_space_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                authorization_asset_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                authorization_source_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                authorization_metadata_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                authorization_page_order_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: true),
                authorization_lifecycle_version = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                authorization_source_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                authorization_restore_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                authorization_revocation_generation = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                authorized_effect_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                snapshot_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_analysis_jobs", row => row.job_id);
                table.CheckConstraint(
                    "CK_analysis_jobs_identity",
                    "\"schema_version\" = 1"
                    + " AND \"job_revision\" >= 0"
                    + " AND \"attempt\" > 0"
                    + " AND \"authorization_space_id\" = \"intent_space_id\""
                    + " AND \"authorization_asset_id\" = \"intent_asset_id\""
                    + " AND \"intent_metadata_version\" >= 0"
                    + " AND (\"intent_page_order_version\" IS NULL"
                    + " OR \"intent_page_order_version\" > 0)"
                    + " AND \"intent_lifecycle_version\" > 0"
                    + " AND \"authorization_metadata_version\" >= 0"
                    + " AND (\"authorization_page_order_version\" IS NULL"
                    + " OR \"authorization_page_order_version\" > 0)"
                    + " AND \"authorization_lifecycle_version\" > 0"
                    + " AND \"authorization_source_revision\" >= 0"
                    + " AND \"authorization_restore_generation\" > 0"
                    + " AND \"authorization_revocation_generation\" >= 0");
                table.CheckConstraint(
                    "CK_analysis_jobs_domain",
                    "\"capability\" IN"
                    + " ('metadatarulecandidates', 'ocr', 'transcription',"
                    + " 'faceclustering')"
                    + " AND \"input_dependencies\" IN"
                    + " ('contentsha256',"
                    + " 'contentsha256,metadataversion',"
                    + " 'contentsha256,pageorderversion',"
                    + " 'contentsha256,metadataversion,pageorderversion')"
                    + " AND \"intent_locator_kind\" IN"
                    + " ('wholeasset', 'pageregion', 'audiorange',"
                    + " 'faceregion')"
                    + " AND \"request_mode\" IN"
                    + " ('newrequestonly', 'coalesceactive')"
                    + " AND \"job_state\" IN"
                    + " ('queued', 'claimed', 'running', 'cancelling',"
                    + " 'interrupted', 'cancelled', 'completed', 'failed',"
                    + " 'unknown', 'stale')");
                table.CheckConstraint(
                    "CK_analysis_jobs_claim",
                    "((\"claim_owner_id\" IS NULL"
                    + " AND \"claim_ownership_token\" IS NULL"
                    + " AND \"claim_claimed_at_utc\" IS NULL"
                    + " AND \"claim_expires_at_utc\" IS NULL)"
                    + " OR (\"claim_owner_id\" IS NOT NULL"
                    + " AND \"claim_ownership_token\" IS NOT NULL"
                    + " AND \"claim_claimed_at_utc\" IS NOT NULL"
                    + " AND \"claim_expires_at_utc\" IS NOT NULL"
                    + " AND \"claim_expires_at_utc\""
                    + " > \"claim_claimed_at_utc\"))");
                table.CheckConstraint(
                    "CK_analysis_jobs_artifact",
                    "((\"job_state\" = 'completed'"
                    + " AND \"selected_artifact_id\" IS NOT NULL)"
                    + " OR (\"job_state\" <> 'completed'"
                    + " AND \"selected_artifact_id\" IS NULL))");
                table.CheckConstraint(
                    "CK_analysis_jobs_hashes",
                    Hash("intent_source_sha256")
                    + " AND " + Hash("parameter_fingerprint")
                    + " AND " + Hash("intent_fingerprint")
                    + " AND " + Hash("request_payload_fingerprint")
                    + " AND " + Hash("authorization_source_sha256")
                    + " AND " + Hash("authorized_effect_fingerprint")
                    + " AND " + Hash("snapshot_sha256"));
            });

        migrationBuilder.CreateIndex(
            name: "IX_analysis_jobs_request_id",
            table: "analysis_jobs",
            column: "request_id",
            unique: true);

        migrationBuilder.CreateTable(
            name: "analysis_job_acknowledgements",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                operation_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                operation_family = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                payload_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                job_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                result_status = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                reason_code = table.Column<string>(
                    type: "TEXT",
                    maxLength: 512,
                    nullable: true),
                snapshot_json = table.Column<string>(
                    type: "TEXT",
                    nullable: true),
                snapshot_utf8_bytes = table.Column<int>(
                    type: "INTEGER",
                    nullable: true),
                snapshot_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: true),
                publication_json = table.Column<string>(
                    type: "TEXT",
                    nullable: true),
                publication_utf8_bytes = table.Column<int>(
                    type: "INTEGER",
                    nullable: true),
                publication_sha256 = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(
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
                    "PK_analysis_job_acknowledgements",
                    row => row.operation_id);
                table.CheckConstraint(
                    "CK_analysis_job_acknowledgements_domain",
                    "\"schema_version\" = 1"
                    + " AND \"operation_family\" IN"
                    + " ('request', 'claim', 'renewclaim', 'transition',"
                    + " 'publication')"
                    + " AND \"result_status\" IN"
                    + " ('Created', 'Idempotent', 'Coalesced', 'Conflict',"
                    + " 'BindingConflict', 'NotFound', 'Unauthorized',"
                    + " 'Unknown', 'Claimed', 'ClaimReplayed',"
                    + " 'NoEligibleQueuedJob', 'LeaseConflict', 'Renewed',"
                    + " 'Replayed', 'RevisionConflict', 'ClaimMismatch',"
                    + " 'LeaseExpired', 'Applied', 'DuplicateConflict',"
                    + " 'InvalidTransition', 'PublishedAndCompleted',"
                    + " 'ExistingSameTuple')");
                table.CheckConstraint(
                    "CK_analysis_job_acknowledgements_snapshot",
                    "((\"snapshot_json\" IS NULL"
                    + " AND \"snapshot_utf8_bytes\" IS NULL"
                    + " AND \"snapshot_sha256\" IS NULL)"
                    + " OR (\"snapshot_json\" IS NOT NULL"
                    + " AND \"snapshot_json\" <> ''"
                    + " AND \"snapshot_utf8_bytes\" IS NOT NULL"
                    + " AND \"snapshot_utf8_bytes\" > 0"
                    + " AND " + Hash("snapshot_sha256") + "))");
                table.CheckConstraint(
                    "CK_analysis_job_acknowledgements_publication",
                    "((\"publication_json\" IS NULL"
                    + " AND \"publication_utf8_bytes\" IS NULL"
                    + " AND \"publication_sha256\" IS NULL)"
                    + " OR (\"publication_json\" IS NOT NULL"
                    + " AND \"publication_json\" <> ''"
                    + " AND \"publication_utf8_bytes\" IS NOT NULL"
                    + " AND \"publication_utf8_bytes\" > 0"
                    + " AND " + Hash("publication_sha256") + "))");
                table.CheckConstraint(
                    "CK_analysis_job_acknowledgements_hashes",
                    Hash("payload_fingerprint")
                    + " AND " + Hash("record_sha256"));
                table.ForeignKey(
                    name: "FK_analysis_job_acknowledgements_analysis_jobs_job_id",
                    column: row => row.job_id,
                    principalTable: "analysis_jobs",
                    principalColumn: "job_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_analysis_job_acknowledgements_job_id",
            table: "analysis_job_acknowledgements",
            column: "job_id");

        migrationBuilder.CreateTable(
            name: "analysis_job_transitions",
            columns: table => new
            {
                schema_version = table.Column<int>(
                    type: "INTEGER",
                    nullable: false,
                    defaultValue: 1),
                transition_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                job_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: false),
                expected_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                applied_revision = table.Column<long>(
                    type: "INTEGER",
                    nullable: false),
                kind = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                recorded_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: false),
                new_claim_owner_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                new_claim_ownership_token = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                new_claim_claimed_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                new_claim_expires_at_utc = table.Column<DateTimeOffset>(
                    type: "TEXT",
                    nullable: true),
                claim_owner_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                ownership_token = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                artifact_id = table.Column<Guid>(
                    type: "TEXT",
                    nullable: true),
                reason_code = table.Column<string>(
                    type: "TEXT",
                    maxLength: 512,
                    nullable: true),
                operation_fingerprint = table.Column<string>(
                    type: "TEXT",
                    maxLength: 64,
                    nullable: false),
                result_status = table.Column<string>(
                    type: "TEXT",
                    maxLength: 32,
                    nullable: false),
                result_reason_code = table.Column<string>(
                    type: "TEXT",
                    maxLength: 512,
                    nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(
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
                    "PK_analysis_job_transitions",
                    row => row.transition_id);
                table.CheckConstraint(
                    "CK_analysis_job_transitions_revision",
                    "\"schema_version\" = 1"
                    + " AND \"expected_revision\" >= 0"
                    + " AND \"applied_revision\" = \"expected_revision\" + 1");
                table.CheckConstraint(
                    "CK_analysis_job_transitions_domain",
                    "\"kind\" IN"
                    + " ('claim', 'start', 'cancelqueued',"
                    + " 'cancelinterrupted', 'requestcancellation',"
                    + " 'confirmcancellation', 'interrupt', 'resume',"
                    + " 'complete', 'fail', 'reconcileafterrestart',"
                    + " 'renewclaim', 'markstale')"
                    + " AND \"result_status\" IN"
                    + " ('Applied', 'Replayed', 'DuplicateConflict',"
                    + " 'RevisionConflict', 'ClaimMismatch',"
                    + " 'InvalidTransition', 'Unauthorized', 'Unknown')");
                table.CheckConstraint(
                    "CK_analysis_job_transitions_new_claim",
                    "((\"new_claim_owner_id\" IS NULL"
                    + " AND \"new_claim_ownership_token\" IS NULL"
                    + " AND \"new_claim_claimed_at_utc\" IS NULL"
                    + " AND \"new_claim_expires_at_utc\" IS NULL)"
                    + " OR (\"new_claim_owner_id\" IS NOT NULL"
                    + " AND \"new_claim_ownership_token\" IS NOT NULL"
                    + " AND \"new_claim_claimed_at_utc\" IS NOT NULL"
                    + " AND \"new_claim_expires_at_utc\" IS NOT NULL"
                    + " AND \"new_claim_expires_at_utc\""
                    + " > \"new_claim_claimed_at_utc\"))");
                table.CheckConstraint(
                    "CK_analysis_job_transitions_claim_authority",
                    "((\"claim_owner_id\" IS NULL"
                    + " AND \"ownership_token\" IS NULL)"
                    + " OR (\"claim_owner_id\" IS NOT NULL"
                    + " AND \"ownership_token\" IS NOT NULL))");
                table.CheckConstraint(
                    "CK_analysis_job_transitions_hashes",
                    Hash("operation_fingerprint")
                    + " AND " + Hash("record_sha256"));
                table.ForeignKey(
                    name: "FK_analysis_job_transitions_analysis_jobs_job_id",
                    column: row => row.job_id,
                    principalTable: "analysis_jobs",
                    principalColumn: "job_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_analysis_job_transitions_job_id_applied_revision",
            table: "analysis_job_transitions",
            columns: new[] { "job_id", "applied_revision" },
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "analysis_job_acknowledgements");

        migrationBuilder.DropTable(
            name: "analysis_job_transitions");

        migrationBuilder.DropTable(
            name: "analysis_jobs");
    }

    private static string Hash(string column) =>
        $"\"{column}\" IS NOT NULL"
        + $" AND length(\"{column}\") = 64"
        + $" AND \"{column}\" NOT GLOB '*[^0-9A-Fa-f]*'";
}
