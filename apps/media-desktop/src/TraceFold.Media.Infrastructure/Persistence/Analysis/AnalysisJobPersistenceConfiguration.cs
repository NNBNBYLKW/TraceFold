using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisJobPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisJobPersistenceRow>
{
    public void Configure(EntityTypeBuilder<AnalysisJobPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_jobs",
            table =>
            {
                table.HasCheckConstraint(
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
                table.HasCheckConstraint(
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
                table.HasCheckConstraint(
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
                table.HasCheckConstraint(
                    "CK_analysis_jobs_artifact",
                    "((\"job_state\" = 'completed'"
                    + " AND \"selected_artifact_id\" IS NOT NULL)"
                    + " OR (\"job_state\" <> 'completed'"
                    + " AND \"selected_artifact_id\" IS NULL))");
                table.HasCheckConstraint(
                    "CK_analysis_jobs_hashes",
                    Hash("intent_source_sha256")
                    + " AND " + Hash("parameter_fingerprint")
                    + " AND " + Hash("intent_fingerprint")
                    + " AND " + Hash("request_payload_fingerprint")
                    + " AND " + Hash("authorization_source_sha256")
                    + " AND " + Hash("authorized_effect_fingerprint")
                    + " AND " + Hash("snapshot_sha256"));
            });
        row.HasKey(item => item.JobId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.JobId)
            .HasColumnName("job_id")
            .ValueGeneratedNever();
        row.Property(item => item.RequestId)
            .HasColumnName("request_id");
        row.Property(item => item.IntentSpaceId)
            .HasColumnName("intent_space_id");
        row.Property(item => item.IntentAssetId)
            .HasColumnName("intent_asset_id");
        row.Property(item => item.IntentSourceSha256)
            .HasColumnName("intent_source_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.IntentMetadataVersion)
            .HasColumnName("intent_metadata_version");
        row.Property(item => item.IntentPageOrderVersion)
            .HasColumnName("intent_page_order_version");
        row.Property(item => item.IntentLifecycleVersion)
            .HasColumnName("intent_lifecycle_version");
        row.Property(item => item.ProcessorKey)
            .HasColumnName("processor_key")
            .IsRequired()
            .HasMaxLength(128);
        row.Property(item => item.ProcessorVersion)
            .HasColumnName("processor_version")
            .IsRequired()
            .HasMaxLength(128);
        row.Property(item => item.Capability)
            .HasColumnName("capability")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisCapability>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.InputDependencies)
            .HasColumnName("input_dependencies")
            .HasConversion(
                value => ToStorage(value),
                value => FromStorage(value))
            .HasMaxLength(64);
        row.Property(item => item.ModelKey)
            .HasColumnName("model_key")
            .HasMaxLength(128);
        row.Property(item => item.ModelVersion)
            .HasColumnName("model_version")
            .HasMaxLength(128);
        row.Property(item => item.IntentLocatorKind)
            .HasColumnName("intent_locator_kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisLocatorKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.IntentLocatorData)
            .HasColumnName("intent_locator_data")
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.ParameterFingerprint)
            .HasColumnName("parameter_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.IntentFingerprint)
            .HasColumnName("intent_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.RequestMode)
            .HasColumnName("request_mode")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisRequestMode>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.RetryOfJobId)
            .HasColumnName("retry_of_job_id");
        row.Property(item => item.RequestPayloadFingerprint)
            .HasColumnName("request_payload_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.RequestedAtUtc)
            .HasColumnName("requested_at_utc");
        row.Property(item => item.JobState)
            .HasColumnName("job_state")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisJobState>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.JobRevision)
            .HasColumnName("job_revision")
            .IsConcurrencyToken();
        row.Property(item => item.Attempt)
            .HasColumnName("attempt");
        row.Property(item => item.ClaimOwnerId)
            .HasColumnName("claim_owner_id");
        row.Property(item => item.ClaimOwnershipToken)
            .HasColumnName("claim_ownership_token");
        row.Property(item => item.ClaimClaimedAtUtc)
            .HasColumnName("claim_claimed_at_utc");
        row.Property(item => item.ClaimExpiresAtUtc)
            .HasColumnName("claim_expires_at_utc");
        row.Property(item => item.SelectedArtifactId)
            .HasColumnName("selected_artifact_id");
        row.Property(item => item.ReasonCode)
            .HasColumnName("reason_code")
            .HasMaxLength(512);
        row.Property(item => item.JobCreatedAtUtc)
            .HasColumnName("job_created_at_utc");
        row.Property(item => item.JobUpdatedAtUtc)
            .HasColumnName("job_updated_at_utc");
        row.Property(item => item.AuthorizationGrantId)
            .HasColumnName("authorization_grant_id");
        row.Property(item => item.AuthorizationSpaceId)
            .HasColumnName("authorization_space_id");
        row.Property(item => item.AuthorizationAssetId)
            .HasColumnName("authorization_asset_id");
        row.Property(item => item.AuthorizationSourceSha256)
            .HasColumnName("authorization_source_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.AuthorizationMetadataVersion)
            .HasColumnName("authorization_metadata_version");
        row.Property(item => item.AuthorizationPageOrderVersion)
            .HasColumnName("authorization_page_order_version");
        row.Property(item => item.AuthorizationLifecycleVersion)
            .HasColumnName("authorization_lifecycle_version");
        row.Property(item => item.AuthorizationSourceRevision)
            .HasColumnName("authorization_source_revision");
        row.Property(item => item.AuthorizationRestoreGeneration)
            .HasColumnName("authorization_restore_generation");
        row.Property(item => item.AuthorizationRevocationGeneration)
            .HasColumnName("authorization_revocation_generation");
        row.Property(item => item.AuthorizedEffectFingerprint)
            .HasColumnName("authorized_effect_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.SnapshotSha256)
            .HasColumnName("snapshot_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => item.RequestId).IsUnique();
    }

    private static string ToStorage(AnalysisInputDependency value)
    {
        AnalysisInputDependency[] dependencies =
        [
            AnalysisInputDependency.ContentSha256,
            AnalysisInputDependency.MetadataVersion,
            AnalysisInputDependency.PageOrderVersion
        ];
        string[] active = dependencies
            .Where(dependency => value.HasFlag(dependency))
            .Select(item => item.ToString().ToLowerInvariant())
            .ToArray();
        return active.Length == 0 ? "none" : string.Join(',', active);
    }

    private static AnalysisInputDependency FromStorage(string value) =>
        Enum.Parse<AnalysisInputDependency>(value, true);

    private static string Hash(string column) =>
        $"\"{column}\" IS NOT NULL"
        + $" AND length(\"{column}\") = 64"
        + $" AND \"{column}\" NOT GLOB '*[^0-9A-Fa-f]*'";
}

internal sealed class AnalysisJobTransitionPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisJobTransitionPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisJobTransitionPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_job_transitions",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_analysis_job_transitions_revision",
                    "\"schema_version\" = 1"
                    + " AND \"expected_revision\" >= 0"
                    + " AND \"applied_revision\" = \"expected_revision\" + 1");
                table.HasCheckConstraint(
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
                table.HasCheckConstraint(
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
                table.HasCheckConstraint(
                    "CK_analysis_job_transitions_claim_authority",
                    "((\"claim_owner_id\" IS NULL"
                    + " AND \"ownership_token\" IS NULL)"
                    + " OR (\"claim_owner_id\" IS NOT NULL"
                    + " AND \"ownership_token\" IS NOT NULL))");
                table.HasCheckConstraint(
                    "CK_analysis_job_transitions_hashes",
                    Hash("operation_fingerprint")
                    + " AND " + Hash("record_sha256"));
            });
        row.HasKey(item => item.TransitionId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.TransitionId)
            .HasColumnName("transition_id")
            .ValueGeneratedNever();
        row.Property(item => item.JobId)
            .HasColumnName("job_id");
        row.Property(item => item.ExpectedRevision)
            .HasColumnName("expected_revision");
        row.Property(item => item.AppliedRevision)
            .HasColumnName("applied_revision");
        row.Property(item => item.Kind)
            .HasColumnName("kind")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisJobTransitionKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.RecordedAtUtc)
            .HasColumnName("recorded_at_utc");
        row.Property(item => item.NewClaimOwnerId)
            .HasColumnName("new_claim_owner_id");
        row.Property(item => item.NewClaimOwnershipToken)
            .HasColumnName("new_claim_ownership_token");
        row.Property(item => item.NewClaimClaimedAtUtc)
            .HasColumnName("new_claim_claimed_at_utc");
        row.Property(item => item.NewClaimExpiresAtUtc)
            .HasColumnName("new_claim_expires_at_utc");
        row.Property(item => item.ClaimOwnerId)
            .HasColumnName("claim_owner_id");
        row.Property(item => item.OwnershipToken)
            .HasColumnName("ownership_token");
        row.Property(item => item.ArtifactId)
            .HasColumnName("artifact_id");
        row.Property(item => item.ReasonCode)
            .HasColumnName("reason_code")
            .HasMaxLength(512);
        row.Property(item => item.OperationFingerprint)
            .HasColumnName("operation_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ResultStatus)
            .HasColumnName("result_status")
            .IsRequired()
            .HasMaxLength(32);
        row.Property(item => item.ResultReasonCode)
            .HasColumnName("result_reason_code")
            .HasMaxLength(512);
        row.Property(item => item.CreatedAtUtc)
            .HasColumnName("created_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => new
        {
            item.JobId,
            item.AppliedRevision
        }).IsUnique();
        row.HasOne<AnalysisJobPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.JobId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static string Hash(string column) =>
        $"\"{column}\" IS NOT NULL"
        + $" AND length(\"{column}\") = 64"
        + $" AND \"{column}\" NOT GLOB '*[^0-9A-Fa-f]*'";
}

internal sealed class AnalysisJobAcknowledgementPersistenceConfiguration
    : IEntityTypeConfiguration<AnalysisJobAcknowledgementPersistenceRow>
{
    public void Configure(
        EntityTypeBuilder<AnalysisJobAcknowledgementPersistenceRow> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.ToTable(
            "analysis_job_acknowledgements",
            table =>
            {
                table.HasCheckConstraint(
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
                table.HasCheckConstraint(
                    "CK_analysis_job_acknowledgements_snapshot",
                    "((\"snapshot_json\" IS NULL"
                    + " AND \"snapshot_utf8_bytes\" IS NULL"
                    + " AND \"snapshot_sha256\" IS NULL)"
                    + " OR (\"snapshot_json\" IS NOT NULL"
                    + " AND \"snapshot_json\" <> ''"
                    + " AND \"snapshot_utf8_bytes\" IS NOT NULL"
                    + " AND \"snapshot_utf8_bytes\" > 0"
                    + " AND " + Hash("snapshot_sha256") + "))");
                table.HasCheckConstraint(
                    "CK_analysis_job_acknowledgements_publication",
                    "((\"publication_json\" IS NULL"
                    + " AND \"publication_utf8_bytes\" IS NULL"
                    + " AND \"publication_sha256\" IS NULL)"
                    + " OR (\"publication_json\" IS NOT NULL"
                    + " AND \"publication_json\" <> ''"
                    + " AND \"publication_utf8_bytes\" IS NOT NULL"
                    + " AND \"publication_utf8_bytes\" > 0"
                    + " AND " + Hash("publication_sha256") + "))");
                table.HasCheckConstraint(
                    "CK_analysis_job_acknowledgements_hashes",
                    Hash("payload_fingerprint")
                    + " AND " + Hash("record_sha256"));
            });
        row.HasKey(item => item.OperationId);
        row.Property(item => item.SchemaVersion)
            .HasColumnName("schema_version")
            .HasDefaultValue(
                AnalysisPersistenceRowCodec.CurrentSchemaVersion);
        row.Property(item => item.OperationId)
            .HasColumnName("operation_id")
            .ValueGeneratedNever();
        row.Property(item => item.OperationFamily)
            .HasColumnName("operation_family")
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<AnalysisJobOperationFamily>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.PayloadFingerprint)
            .HasColumnName("payload_fingerprint")
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.JobId)
            .HasColumnName("job_id");
        row.Property(item => item.ResultStatus)
            .HasColumnName("result_status")
            .IsRequired()
            .HasMaxLength(32);
        row.Property(item => item.ReasonCode)
            .HasColumnName("reason_code")
            .HasMaxLength(512);
        row.Property(item => item.SnapshotJson)
            .HasColumnName("snapshot_json")
            .HasColumnType("TEXT");
        row.Property(item => item.SnapshotUtf8Bytes)
            .HasColumnName("snapshot_utf8_bytes");
        row.Property(item => item.SnapshotSha256)
            .HasColumnName("snapshot_sha256")
            .HasMaxLength(64);
        row.Property(item => item.PublicationJson)
            .HasColumnName("publication_json")
            .HasColumnType("TEXT");
        row.Property(item => item.PublicationUtf8Bytes)
            .HasColumnName("publication_utf8_bytes");
        row.Property(item => item.PublicationSha256)
            .HasColumnName("publication_sha256")
            .HasMaxLength(64);
        row.Property(item => item.CreatedAtUtc)
            .HasColumnName("created_at_utc");
        row.Property(item => item.RecordSha256)
            .HasColumnName("record_sha256")
            .IsRequired()
            .HasMaxLength(64);
        row.HasOne<AnalysisJobPersistenceRow>()
            .WithMany()
            .HasForeignKey(item => item.JobId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    private static string Hash(string column) =>
        $"\"{column}\" IS NOT NULL"
        + $" AND length(\"{column}\") = 64"
        + $" AND \"{column}\" NOT GLOB '*[^0-9A-Fa-f]*'";
}
