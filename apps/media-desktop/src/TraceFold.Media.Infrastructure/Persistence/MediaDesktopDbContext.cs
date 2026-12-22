using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Infrastructure.Persistence.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence;

public sealed class MediaDesktopDbContext(
    DbContextOptions<MediaDesktopDbContext> options) : DbContext(options)
{
    internal DbSet<AppSettingsRow> AppSettings => Set<AppSettingsRow>();

    internal DbSet<InboxItemRow> InboxItems => Set<InboxItemRow>();

    internal DbSet<SourceFileRow> SourceFiles => Set<SourceFileRow>();

    internal DbSet<MetadataDraftRow> MetadataDrafts => Set<MetadataDraftRow>();

    internal DbSet<TaxonomyTermRow> TaxonomyTerms => Set<TaxonomyTermRow>();

    internal DbSet<InboxDraftAuthorRow> InboxDraftAuthors => Set<InboxDraftAuthorRow>();

    internal DbSet<InboxDraftTagRow> InboxDraftTags => Set<InboxDraftTagRow>();

    internal DbSet<MediaAssetRow> MediaAssets => Set<MediaAssetRow>();

    internal DbSet<LibraryFavoriteRow> LibraryFavorites =>
        Set<LibraryFavoriteRow>();

    internal DbSet<MediaAssetAuthorRow> MediaAssetAuthors => Set<MediaAssetAuthorRow>();

    internal DbSet<MediaAssetTagRow> MediaAssetTags => Set<MediaAssetTagRow>();

    internal DbSet<AudioMetadataRow> AudioMetadata => Set<AudioMetadataRow>();

    internal DbSet<AudioSessionStateRow> AudioSessionState =>
        Set<AudioSessionStateRow>();

    internal DbSet<EBookBookmarkRow> EBookBookmarks =>
        Set<EBookBookmarkRow>();

    internal DbSet<EBookReaderProgressRow> EBookReaderProgress =>
        Set<EBookReaderProgressRow>();

    internal DbSet<ComicVolumeRow> ComicVolumes => Set<ComicVolumeRow>();

    internal DbSet<ComicSourceVersionRow> ComicSourceVersions =>
        Set<ComicSourceVersionRow>();

    internal DbSet<ComicSourceFileRow> ComicSourceFiles =>
        Set<ComicSourceFileRow>();

    internal DbSet<ComicSourceDirectoryRow> ComicSourceDirectories =>
        Set<ComicSourceDirectoryRow>();

    internal DbSet<ComicPageRow> ComicPages => Set<ComicPageRow>();

    internal DbSet<ComicReadingProgressRow> ComicReadingProgress =>
        Set<ComicReadingProgressRow>();

    internal DbSet<ComicBookmarkRow> ComicBookmarks => Set<ComicBookmarkRow>();

    internal DbSet<ComicOrderSnapshotRow> ComicOrderSnapshots =>
        Set<ComicOrderSnapshotRow>();

    internal DbSet<ComicReconciliationRow> ComicReconciliations =>
        Set<ComicReconciliationRow>();

    internal DbSet<ComicPageMappingRow> ComicPageMappings =>
        Set<ComicPageMappingRow>();

    internal DbSet<ComicPageMappingCandidateRow> ComicPageMappingCandidates =>
        Set<ComicPageMappingCandidateRow>();

    internal DbSet<IngestOperationRow> IngestOperations => Set<IngestOperationRow>();

    internal DbSet<ConflictCaseRow> ConflictCases => Set<ConflictCaseRow>();

    internal DbSet<ConflictMatchRow> ConflictMatches => Set<ConflictMatchRow>();

    internal DbSet<ProcessingPlanRow> ProcessingPlans => Set<ProcessingPlanRow>();

    internal DbSet<ProcessingPlanInputRow> ProcessingPlanInputs =>
        Set<ProcessingPlanInputRow>();

    internal DbSet<ProcessingJobRow> ProcessingJobs => Set<ProcessingJobRow>();

    internal DbSet<ProcessedOutputRow> ProcessedOutputs => Set<ProcessedOutputRow>();

    internal DbSet<IngestCleanupEntryRow> IngestCleanupEntries =>
        Set<IngestCleanupEntryRow>();

    internal DbSet<NamingPresetRow> NamingPresets => Set<NamingPresetRow>();

    internal DbSet<SavedViewRow> SavedViews => Set<SavedViewRow>();

    internal DbSet<LibraryLifecycleOperationRow> LibraryLifecycleOperations =>
        Set<LibraryLifecycleOperationRow>();

    internal DbSet<LibraryMissingReassociationOperationRow>
        LibraryMissingReassociationOperations =>
            Set<LibraryMissingReassociationOperationRow>();

    internal DbSet<SoftwareImportOperationRow> SoftwareImportOperations =>
        Set<SoftwareImportOperationRow>();

    internal DbSet<SoftwarePackageRow> SoftwarePackages =>
        Set<SoftwarePackageRow>();

    internal DbSet<SoftwarePackageEntryRow> SoftwarePackageEntries =>
        Set<SoftwarePackageEntryRow>();

    internal DbSet<SoftwareLaunchEntryRow> SoftwareLaunchEntries =>
        Set<SoftwareLaunchEntryRow>();

    internal DbSet<SoftwareLaunchOperationRow> SoftwareLaunchOperations =>
        Set<SoftwareLaunchOperationRow>();

    internal DbSet<SoftwareLaunchTransitionRow> SoftwareLaunchTransitions =>
        Set<SoftwareLaunchTransitionRow>();

    internal DbSet<AnalysisConsentSourceHeadPersistenceRow>
        AnalysisConsentSourceHeads =>
            Set<AnalysisConsentSourceHeadPersistenceRow>();

    internal DbSet<AnalysisConsentSourceOperationPersistenceRow>
        AnalysisConsentSourceOperations =>
            Set<AnalysisConsentSourceOperationPersistenceRow>();

    internal DbSet<AnalysisJobPersistenceRow> AnalysisJobs =>
        Set<AnalysisJobPersistenceRow>();

    internal DbSet<AnalysisJobTransitionPersistenceRow>
        AnalysisJobTransitions =>
            Set<AnalysisJobTransitionPersistenceRow>();

    internal DbSet<AnalysisJobAcknowledgementPersistenceRow>
        AnalysisJobAcknowledgements =>
            Set<AnalysisJobAcknowledgementPersistenceRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureAppSettings(modelBuilder.Entity<AppSettingsRow>());
        ConfigureInboxItem(modelBuilder.Entity<InboxItemRow>());
        ConfigureSourceFile(modelBuilder.Entity<SourceFileRow>());
        ConfigureMetadataDraft(modelBuilder.Entity<MetadataDraftRow>());
        ConfigureTaxonomyTerm(modelBuilder.Entity<TaxonomyTermRow>());
        ConfigureInboxDraftAuthor(modelBuilder.Entity<InboxDraftAuthorRow>());
        ConfigureInboxDraftTag(modelBuilder.Entity<InboxDraftTagRow>());
        ConfigureMediaAsset(modelBuilder.Entity<MediaAssetRow>());
        ConfigureLibraryFavorite(
            modelBuilder.Entity<LibraryFavoriteRow>());
        ConfigureMediaAssetAuthor(modelBuilder.Entity<MediaAssetAuthorRow>());
        ConfigureMediaAssetTag(modelBuilder.Entity<MediaAssetTagRow>());
        ConfigureAudioMetadata(modelBuilder.Entity<AudioMetadataRow>());
        ConfigureAudioSessionState(
            modelBuilder.Entity<AudioSessionStateRow>());
        ConfigureEBookBookmark(
            modelBuilder.Entity<EBookBookmarkRow>());
        ConfigureEBookReaderProgress(
            modelBuilder.Entity<EBookReaderProgressRow>());
        ConfigureComicVolume(modelBuilder.Entity<ComicVolumeRow>());
        ConfigureComicSourceVersion(
            modelBuilder.Entity<ComicSourceVersionRow>());
        ConfigureComicSourceFile(
            modelBuilder.Entity<ComicSourceFileRow>());
        ConfigureComicSourceDirectory(
            modelBuilder.Entity<ComicSourceDirectoryRow>());
        ConfigureComicPage(modelBuilder.Entity<ComicPageRow>());
        ConfigureComicReadingProgress(
            modelBuilder.Entity<ComicReadingProgressRow>());
        ConfigureComicBookmark(modelBuilder.Entity<ComicBookmarkRow>());
        ConfigureComicOrderSnapshot(
            modelBuilder.Entity<ComicOrderSnapshotRow>());
        ConfigureComicReconciliation(
            modelBuilder.Entity<ComicReconciliationRow>());
        ConfigureComicPageMapping(
            modelBuilder.Entity<ComicPageMappingRow>());
        ConfigureComicPageMappingCandidate(
            modelBuilder.Entity<ComicPageMappingCandidateRow>());
        ConfigureIngestOperation(modelBuilder.Entity<IngestOperationRow>());
        ConfigureConflictCase(modelBuilder.Entity<ConflictCaseRow>());
        ConfigureConflictMatch(modelBuilder.Entity<ConflictMatchRow>());
        ConfigureProcessingPlan(modelBuilder.Entity<ProcessingPlanRow>());
        ConfigureProcessingPlanInput(modelBuilder.Entity<ProcessingPlanInputRow>());
        ConfigureProcessingJob(modelBuilder.Entity<ProcessingJobRow>());
        ConfigureProcessedOutput(modelBuilder.Entity<ProcessedOutputRow>());
        ConfigureIngestCleanupEntry(modelBuilder.Entity<IngestCleanupEntryRow>());
        ConfigureNamingPreset(modelBuilder.Entity<NamingPresetRow>());
        ConfigureSavedView(modelBuilder.Entity<SavedViewRow>());
        ConfigureLibraryLifecycleOperation(
            modelBuilder.Entity<LibraryLifecycleOperationRow>());
        ConfigureLibraryMissingReassociationOperation(
            modelBuilder.Entity<
                LibraryMissingReassociationOperationRow>());
        ConfigureSoftwareImportOperation(
            modelBuilder.Entity<SoftwareImportOperationRow>());
        ConfigureSoftwarePackage(
            modelBuilder.Entity<SoftwarePackageRow>());
        ConfigureSoftwarePackageEntry(
            modelBuilder.Entity<SoftwarePackageEntryRow>());
        ConfigureSoftwareLaunchEntry(
            modelBuilder.Entity<SoftwareLaunchEntryRow>());
        ConfigureSoftwareLaunchOperation(
            modelBuilder.Entity<SoftwareLaunchOperationRow>());
        ConfigureSoftwareLaunchTransition(
            modelBuilder.Entity<SoftwareLaunchTransitionRow>());
        modelBuilder.ApplyConfiguration(
            new AnalysisSourceGenerationPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisGenerationControlPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisGrantPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisGrantRevokeAckPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisConsentSourceHeadPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisConsentSourceOperationPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisJobPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisJobTransitionPersistenceConfiguration());
        modelBuilder.ApplyConfiguration(
            new AnalysisJobAcknowledgementPersistenceConfiguration());
        modelBuilder.HasDbFunction(
                typeof(AlbumTrackSortSqlite).GetMethod(
                    nameof(AlbumTrackSortSqlite.ParseOrdinal))!)
            .HasName(AlbumTrackSortSqlite.FunctionName);
        modelBuilder.HasDbFunction(
                typeof(AudioTitleSearchSqlite).GetMethod(
                    nameof(AudioTitleSearchSqlite.IsSearchable))!)
            .HasName(AudioTitleSearchSqlite.FunctionName);
        modelBuilder.HasDbFunction(
                typeof(SqliteTextFunctions).GetMethod(
                    nameof(SqliteTextFunctions.Instr))!)
            .HasName(SqliteTextFunctions.InstrFunctionName);
        modelBuilder.HasDbFunction(
                typeof(SqliteTextFunctions).GetMethod(
                    nameof(SqliteTextFunctions.Char))!)
            .HasName(SqliteTextFunctions.CharFunctionName);
    }

    private static void ConfigureAppSettings(EntityTypeBuilder<AppSettingsRow> row)
    {
        row.ToTable("app_settings");
        row.HasKey(item => item.Id);
        row.Property(item => item.InboxDirectory)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.LibraryDirectory)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.WorkDirectory)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.AutoScanEnabled)
            .HasDefaultValue(false);
        row.Property(item => item.AutoScanIntervalSeconds)
            .HasColumnName("auto_scan_interval_seconds")
            .HasDefaultValue(RefreshSchedule.DefaultIntervalSeconds);
        row.Property(item => item.PageRefreshEnabled)
            .HasColumnName("page_refresh_enabled")
            .HasDefaultValue(false);
        row.Property(item => item.PageRefreshIntervalSeconds)
            .HasColumnName("page_refresh_interval_seconds")
            .HasDefaultValue(RefreshSchedule.DefaultIntervalSeconds);
        row.Property(item => item.LastScanSummary)
            .HasMaxLength(1024);
        row.Property(item => item.LibrarySortField)
            .HasColumnName("library_sort_field")
            .IsRequired()
            .HasMaxLength(32)
            .HasDefaultValue("created_at");
        row.Property(item => item.LibrarySortDescending)
            .HasColumnName("library_sort_descending")
            .HasDefaultValue(true);
    }

    private static void ConfigureInboxItem(EntityTypeBuilder<InboxItemRow> row)
    {
        row.ToTable("inbox_items");
        row.HasKey(item => item.Id);
        row.Property(item => item.State)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<InboxItemState>(value, true))
            .HasMaxLength(64);
        row.Property(item => item.MediaKind)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<MediaKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.ActualFilename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.GroupingRule).IsRequired().HasMaxLength(128);
        row.Property(item => item.RequiredCapability).HasMaxLength(128);
        row.Property(item => item.ErrorCode).HasMaxLength(128);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSourceFile(EntityTypeBuilder<SourceFileRow> row)
    {
        row.ToTable("source_files");
        row.HasKey(item => item.Id);
        row.Property(item => item.NormalizedPath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.ActivePathKey).HasMaxLength(4096);
        row.Property(item => item.Filename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.Extension).IsRequired().HasMaxLength(32);
        row.Property(item => item.Sha256).HasMaxLength(64);
        row.HasIndex(item => item.ActivePathKey).IsUnique();
        row.HasOne(item => item.InboxItem)
            .WithMany(item => item.SourceFiles)
            .HasForeignKey(item => item.InboxItemId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureMetadataDraft(EntityTypeBuilder<MetadataDraftRow> row)
    {
        row.ToTable("metadata_drafts");
        row.HasKey(item => item.InboxItemId);
        row.Property(item => item.DisplayName).HasMaxLength(1024);
        row.HasOne(item => item.InboxItem)
            .WithOne(item => item.MetadataDraft)
            .HasForeignKey<MetadataDraftRow>(item => item.InboxItemId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.Series)
            .WithMany()
            .HasForeignKey(item => item.SeriesId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureTaxonomyTerm(EntityTypeBuilder<TaxonomyTermRow> row)
    {
        row.ToTable("taxonomy_terms");
        row.HasKey(item => item.Id);
        row.Property(item => item.Kind).IsRequired().HasMaxLength(32);
        row.Property(item => item.DisplayName).IsRequired().HasMaxLength(512);
        row.Property(item => item.NormalizedName).IsRequired().HasMaxLength(512);
        row.HasIndex(item => new { item.Kind, item.NormalizedName }).IsUnique();
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureInboxDraftAuthor(EntityTypeBuilder<InboxDraftAuthorRow> row)
    {
        row.ToTable("inbox_draft_authors");
        row.HasKey(item => new { item.InboxItemId, item.AuthorId });
        row.HasOne(item => item.InboxItem)
            .WithMany(item => item.DraftAuthors)
            .HasForeignKey(item => item.InboxItemId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.Author)
            .WithMany()
            .HasForeignKey(item => item.AuthorId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureInboxDraftTag(EntityTypeBuilder<InboxDraftTagRow> row)
    {
        row.ToTable("inbox_draft_tags");
        row.HasKey(item => new { item.InboxItemId, item.TagId });
        row.HasOne(item => item.InboxItem)
            .WithMany(item => item.DraftTags)
            .HasForeignKey(item => item.InboxItemId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.Tag)
            .WithMany()
            .HasForeignKey(item => item.TagId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureMediaAsset(EntityTypeBuilder<MediaAssetRow> row)
    {
        row.ToTable("media_assets", table =>
        {
            table.HasCheckConstraint(
                "CK_media_assets_lifecycle_state_version",
                "\"lifecycle_state\" IN ('active', 'archived', 'removed')"
                + " AND \"lifecycle_version\" > 0");
        });
        row.HasKey(item => item.Id);
        row.Property(item => item.MediaKind)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<MediaKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.ActualFilename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.RelativePath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.NormalizedRelativePath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.StorageRoot)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<LibraryStorageRoot>(value, true))
            .HasMaxLength(16)
            .HasDefaultValue(LibraryStorageRoot.Library);
        row.Property(item => item.DisplayName).HasMaxLength(1024);
        row.Property(item => item.Sha256).IsRequired().HasMaxLength(64);
        row.Property(item => item.LifecycleState)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<LibraryLifecycleState>(value, true))
            .HasMaxLength(16)
            .HasDefaultValue(LibraryLifecycleState.Active);
        row.Property(item => item.LifecycleVersion).HasDefaultValue(1L);
        row.HasIndex(item => new
        {
            item.StorageRoot,
            item.NormalizedRelativePath
        }).IsUnique();
        row.HasIndex(item => item.Sha256).IsUnique(false);
        row.HasOne(item => item.Series)
            .WithMany()
            .HasForeignKey(item => item.SeriesId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureLibraryFavorite(
        EntityTypeBuilder<LibraryFavoriteRow> row)
    {
        row.ToTable("library_favorites", table =>
        {
            table.HasCheckConstraint(
                "CK_library_favorites_observation",
                "\"is_favorite\" IN (0, 1)"
                + " AND \"favorite_version\" > 0");
        });
        row.HasKey(item => item.AssetId);
        row.Property(item => item.AssetId).ValueGeneratedNever();
        row.HasOne<MediaAssetRow>()
            .WithMany()
            .HasForeignKey(item => item.AssetId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureMediaAssetAuthor(EntityTypeBuilder<MediaAssetAuthorRow> row)
    {
        row.ToTable("media_asset_authors");
        row.HasKey(item => new { item.MediaAssetId, item.AuthorId });
        row.HasOne(item => item.MediaAsset)
            .WithMany(item => item.Authors)
            .HasForeignKey(item => item.MediaAssetId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.Author)
            .WithMany()
            .HasForeignKey(item => item.AuthorId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureMediaAssetTag(EntityTypeBuilder<MediaAssetTagRow> row)
    {
        row.ToTable("media_asset_tags");
        row.HasKey(item => new { item.MediaAssetId, item.TagId });
        row.HasOne(item => item.MediaAsset)
            .WithMany(item => item.Tags)
            .HasForeignKey(item => item.MediaAssetId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.Tag)
            .WithMany()
            .HasForeignKey(item => item.TagId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureAudioMetadata(
        EntityTypeBuilder<AudioMetadataRow> row)
    {
        row.ToTable("audio_metadata");
        row.HasKey(item => item.MediaAssetId);
        row.Property(item => item.Album).HasMaxLength(2048);
        row.Property(item => item.AlbumArtist).HasMaxLength(2048);
        row.Property(item => item.Artist).HasMaxLength(2048);
        row.Property(item => item.Track).HasMaxLength(64);
        row.Property(item => item.Disc).HasMaxLength(64);
        row.Property(item => item.Year).HasMaxLength(64);
        row.Property(item => item.Title)
            .HasMaxLength(AudioTagMetadata.MaximumTitleLength);
        row.Property(item => item.CodecName).HasMaxLength(64);
        foreach (string property in new[]
        {
            nameof(AudioMetadataRow.AlbumOrigin),
            nameof(AudioMetadataRow.AlbumArtistOrigin),
            nameof(AudioMetadataRow.ArtistOrigin),
            nameof(AudioMetadataRow.TrackOrigin),
            nameof(AudioMetadataRow.DiscOrigin),
            nameof(AudioMetadataRow.YearOrigin)
        })
        {
            row.Property<AudioMetadataOrigin>(property)
                .HasConversion(
                    value => value.ToString().ToLowerInvariant(),
                    value => Enum.Parse<AudioMetadataOrigin>(value, true))
                .HasMaxLength(32);
        }
        row.Property(item => item.TitleOrigin)
            .HasConversion(
                value => ToStoredTitleOrigin(value),
                value => FromStoredTitleOrigin(value))
            .HasDefaultValue(AudioMetadataOrigin.Unknown)
            .HasSentinel(AudioMetadataOrigin.Unknown)
            .HasMaxLength(32);
        row.HasOne(item => item.MediaAsset)
            .WithOne(item => item.AudioMetadata)
            .HasForeignKey<AudioMetadataRow>(item => item.MediaAssetId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static string ToStoredTitleOrigin(
        AudioMetadataOrigin value) =>
        value switch
        {
            AudioMetadataOrigin.FfprobeStreamTags =>
                "ffprobestreamtags",
            AudioMetadataOrigin.FfprobeFormatTags =>
                "ffprobeformattags",
            _ => "unknown"
        };

    private static AudioMetadataOrigin FromStoredTitleOrigin(
        string value) =>
        value switch
        {
            "ffprobestreamtags" =>
                AudioMetadataOrigin.FfprobeStreamTags,
            "ffprobeformattags" =>
                AudioMetadataOrigin.FfprobeFormatTags,
            _ => AudioMetadataOrigin.Unknown
        };

    private static void ConfigureAudioSessionState(
        EntityTypeBuilder<AudioSessionStateRow> row)
    {
        row.ToTable("audio_session_state");
        row.HasKey(item => item.Id);
        row.Property(item => item.Id).ValueGeneratedNever();
        row.Property(item => item.PayloadJson)
            .IsRequired()
            .HasMaxLength(512 * 1024);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureEBookBookmark(
        EntityTypeBuilder<EBookBookmarkRow> row)
    {
        row.ToTable("ebook_bookmarks", table =>
        {
            table.HasCheckConstraint(
                "CK_ebook_bookmarks_source",
                "\"source_length\" > 0"
                + " AND length(\"source_sha256\") = 64");
            table.HasCheckConstraint(
                "CK_ebook_bookmarks_position",
                "\"position_count\" > 0"
                + " AND \"position_index0\" >= 0"
                + " AND \"position_index0\" < \"position_count\"");
            table.HasCheckConstraint(
                "CK_ebook_bookmarks_label",
                "length(trim(\"label\")) > 0"
                + " AND length(\"label\") <= 120");
            table.HasCheckConstraint(
                "CK_ebook_bookmarks_format",
                "\"format\" IN ('pdf', 'epub')");
            table.HasCheckConstraint(
                "CK_ebook_bookmarks_selection",
                "(\"selection_start0\" IS NULL"
                + " AND \"selection_length\" IS NULL"
                + " AND \"selection_digest\" IS NULL)"
                + " OR (\"format\" = 'epub'"
                + " AND \"selection_start0\" >= 0"
                + " AND \"selection_length\" > 0"
                + " AND \"selection_start0\" < 2147483647 - \"selection_length\""
                + " AND length(\"selection_digest\") = 64"
                + " AND \"selection_digest\" NOT GLOB '*[^0-9A-Fa-f]*')");
        });
        row.HasKey(item => item.Id);
        row.Property(item => item.Id).ValueGeneratedNever();
        row.Property(item => item.SourceSha256)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.Format)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<EBookFormat>(value, true))
            .HasMaxLength(8);
        row.Property(item => item.Label)
            .IsRequired()
            .HasMaxLength(
                EBookReaderLimits.MaximumBookmarkLabelCharacters);
        row.Property(item => item.SelectionDigest)
            .HasMaxLength(64);
        row.HasIndex(item => new
        {
            item.AssetId,
            item.SourceLength,
            item.SourceSha256,
            item.Format,
            item.CreatedAtUtcTicks
        });
        row.HasOne<MediaAssetRow>()
            .WithMany()
            .HasForeignKey(item => item.AssetId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureEBookReaderProgress(
        EntityTypeBuilder<EBookReaderProgressRow> row)
    {
        row.ToTable("ebook_reading_progress", table =>
        {
            table.HasCheckConstraint(
                "CK_ebook_reading_progress_source",
                "\"source_length\" > 0"
                + " AND length(\"source_sha256\") = 64");
            table.HasCheckConstraint(
                "CK_ebook_reading_progress_position",
                "\"position_count\" > 0"
                + " AND \"position_index0\" >= 0"
                + " AND \"position_index0\" < \"position_count\"");
            table.HasCheckConstraint(
                "CK_ebook_reading_progress_format",
                "\"format\" IN ('pdf', 'epub')");
        });
        row.HasKey(item => item.Id);
        row.Property(item => item.Id).ValueGeneratedNever();
        row.Property(item => item.SourceSha256)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.Format)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<EBookFormat>(value, true))
            .HasMaxLength(8);
        row.HasIndex(item => new
            {
                item.AssetId,
                item.SourceLength,
                item.SourceSha256,
                item.Format
            })
            .IsUnique();
        row.HasOne<MediaAssetRow>()
            .WithMany()
            .HasForeignKey(item => item.AssetId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicVolume(
        EntityTypeBuilder<ComicVolumeRow> row)
    {
        row.ToTable("comic_volumes");
        row.HasKey(item => item.AssetId);
        row.Property(item => item.VolumeState).IsRequired().HasMaxLength(32);
        row.HasIndex(item => item.ActiveSourceVersionId);
        row.HasOne(item => item.Asset)
            .WithOne()
            .HasForeignKey<ComicVolumeRow>(item => item.AssetId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.ActiveSourceVersion)
            .WithMany()
            .HasForeignKey(item => item.ActiveSourceVersionId)
            .OnDelete(DeleteBehavior.NoAction);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicSourceVersion(
        EntityTypeBuilder<ComicSourceVersionRow> row)
    {
        row.ToTable("comic_source_versions");
        row.HasKey(item => item.Id);
        row.Property(item => item.SourceSha256).IsRequired().HasMaxLength(64);
        row.Property(item => item.SourceKind).IsRequired().HasMaxLength(32);
        row.HasIndex(item => new
        {
            item.ComicAssetId,
            item.SourceKind,
            item.SourceSha256,
            item.SourceLength,
            item.ManifestVersion
        }).IsUnique();
        row.HasIndex(item => item.CurrentOrderSnapshotId);
        row.HasOne(item => item.ComicVolume)
            .WithMany(item => item.SourceVersions)
            .HasForeignKey(item => item.ComicAssetId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicSourceFile(
        EntityTypeBuilder<ComicSourceFileRow> row)
    {
        row.ToTable("comic_source_files");
        row.HasKey(item => new
        {
            item.SourceVersionId,
            item.RelativePath
        });
        row.Property(item => item.RelativePath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.Sha256).IsRequired().HasMaxLength(64);
        row.HasOne(item => item.SourceVersion)
            .WithMany(version => version.SourceFiles)
            .HasForeignKey(item => item.SourceVersionId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicSourceDirectory(
        EntityTypeBuilder<ComicSourceDirectoryRow> row)
    {
        row.ToTable("comic_source_directories");
        row.HasKey(item => new
        {
            item.SourceVersionId,
            item.RelativePath
        });
        row.Property(item => item.RelativePath).IsRequired().HasMaxLength(4096);
        row.HasOne(item => item.SourceVersion)
            .WithMany(version => version.SourceDirectories)
            .HasForeignKey(item => item.SourceVersionId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicPage(
        EntityTypeBuilder<ComicPageRow> row)
    {
        row.ToTable("comic_pages");
        row.HasKey(item => new { item.SourceVersionId, item.Id });
        row.Property(item => item.EntryName).IsRequired().HasMaxLength(4096);
        row.Property(item => item.ImageFormat).IsRequired().HasMaxLength(32);
        row.Property(item => item.ContentSha256).HasMaxLength(64);
        row.Property(item => item.SourceTimeOrigin).HasMaxLength(64);
        row.Property(item => item.SourceTimeQuality).HasMaxLength(64);
        row.Property(item => item.SourceTimeZoneConfidence).HasMaxLength(64);
        row.HasIndex(item => new { item.SourceVersionId, item.EntryIndex });
        row.HasIndex(item => new
            {
                item.SourceVersionId,
                item.ArchiveEntryIndex
            })
            .IsUnique();
        row.HasIndex(item => new { item.SourceVersionId, item.SourceOrder })
            .IsUnique();
        row.HasIndex(item => new { item.SourceVersionId, item.DisplayOrder });
        row.HasOne(item => item.SourceVersion)
            .WithMany(item => item.Pages)
            .HasForeignKey(item => item.SourceVersionId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicReadingProgress(
        EntityTypeBuilder<ComicReadingProgressRow> row)
    {
        row.ToTable("comic_reading_progress");
        row.HasKey(item => item.SourceVersionId);
        row.HasOne(item => item.SourceVersion)
            .WithOne(item => item.Progress)
            .HasForeignKey<ComicReadingProgressRow>(
                item => item.SourceVersionId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.CurrentPage)
            .WithMany()
            .HasForeignKey(item => new
            {
                item.SourceVersionId,
                item.CurrentPageId
            })
            .OnDelete(DeleteBehavior.Cascade);
        row.HasIndex(item => new { item.CurrentPageId, item.SourceVersionId });
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicBookmark(
        EntityTypeBuilder<ComicBookmarkRow> row)
    {
        row.ToTable("comic_bookmarks");
        row.HasKey(item => item.Id);
        row.Property(item => item.Label).HasMaxLength(512);
        row.HasIndex(item => new { item.SourceVersionId, item.PageId });
        row.HasOne(item => item.SourceVersion)
            .WithMany(item => item.Bookmarks)
            .HasForeignKey(item => item.SourceVersionId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.Page)
            .WithMany()
            .HasForeignKey(item => new
            {
                item.SourceVersionId,
                item.PageId
            })
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicOrderSnapshot(
        EntityTypeBuilder<ComicOrderSnapshotRow> row)
    {
        row.ToTable("comic_order_snapshots");
        row.HasKey(item => item.Id);
        row.Property(item => item.DisplayPageIdsJson).IsRequired();
        row.Property(item => item.OrderKind).IsRequired().HasMaxLength(32);
        row.HasIndex(item => new { item.SourceVersionId, item.Sequence })
            .IsUnique();
        row.HasOne(item => item.SourceVersion)
            .WithMany(item => item.OrderSnapshots)
            .HasForeignKey(item => item.SourceVersionId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicReconciliation(
        EntityTypeBuilder<ComicReconciliationRow> row)
    {
        row.ToTable("comic_reconciliations");
        row.HasKey(item => item.Id);
        row.Property(item => item.State).IsRequired().HasMaxLength(32);
        row.Property(item => item.RetainedBackupRelativePath).HasMaxLength(4096);
        row.Property(item => item.RetainedBackupSha256).HasMaxLength(64);
        row.HasIndex(item => new
        {
            item.ComicAssetId,
            item.PreviousSourceVersionId,
            item.CurrentSourceVersionId,
            item.IngestOperationId
        }).IsUnique();
        row.HasIndex(item => item.IngestOperationId);
        row.HasOne(item => item.ComicVolume)
            .WithMany(item => item.Reconciliations)
            .HasForeignKey(item => item.ComicAssetId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.PreviousSourceVersion)
            .WithMany()
            .HasForeignKey(item => item.PreviousSourceVersionId)
            .OnDelete(DeleteBehavior.NoAction);
        row.HasOne(item => item.CurrentSourceVersion)
            .WithMany()
            .HasForeignKey(item => item.CurrentSourceVersionId)
            .OnDelete(DeleteBehavior.NoAction);
        row.HasOne(item => item.IngestOperation)
            .WithMany()
            .HasForeignKey(item => item.IngestOperationId)
            .OnDelete(DeleteBehavior.NoAction);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicPageMapping(
        EntityTypeBuilder<ComicPageMappingRow> row)
    {
        row.ToTable("comic_page_mappings");
        row.HasKey(item => new
        {
            item.ReconciliationId,
            item.PreviousPageId
        });
        row.Property(item => item.MatchKind).IsRequired().HasMaxLength(32);
        row.Property(item => item.ReviewState).IsRequired().HasMaxLength(32);
        row.Property(item => item.CandidatesTruncated)
            .HasDefaultValue(false);
        row.HasIndex(item => new
        {
            item.PreviousSourceVersionId,
            item.PreviousPageId
        });
        row.HasIndex(item => new
        {
            item.CurrentSourceVersionId,
            item.SelectedCurrentPageId
        });
        row.HasOne(item => item.Reconciliation)
            .WithMany(item => item.PageMappings)
            .HasForeignKey(item => item.ReconciliationId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.PreviousPage)
            .WithMany()
            .HasForeignKey(item => new
            {
                item.PreviousSourceVersionId,
                item.PreviousPageId
            })
            .OnDelete(DeleteBehavior.NoAction);
        row.HasOne(item => item.SelectedCurrentPage)
            .WithMany()
            .HasForeignKey(item => new
            {
                item.CurrentSourceVersionId,
                item.SelectedCurrentPageId
            })
            .OnDelete(DeleteBehavior.NoAction);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureComicPageMappingCandidate(
        EntityTypeBuilder<ComicPageMappingCandidateRow> row)
    {
        row.ToTable("comic_page_mapping_candidates");
        row.HasKey(item => new
        {
            item.ReconciliationId,
            item.PreviousPageId,
            item.CurrentPageId
        });
        row.HasIndex(item => new
        {
            item.ReconciliationId,
            item.PreviousPageId,
            item.Rank
        }).IsUnique();
        row.Property(item => item.MatchKind).IsRequired().HasMaxLength(32);
        row.HasOne<ComicPageMappingRow>()
            .WithMany(item => item.Candidates)
            .HasForeignKey(item => new
            {
                item.ReconciliationId,
                item.PreviousPageId
            })
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.CurrentPage)
            .WithMany()
            .HasForeignKey(item => new
            {
                item.CurrentSourceVersionId,
                item.CurrentPageId
            })
            .OnDelete(DeleteBehavior.NoAction);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureIngestOperation(EntityTypeBuilder<IngestOperationRow> row)
    {
        row.ToTable("ingest_operations");
        row.HasKey(item => item.Id);
        row.Property(item => item.Stage)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<IngestOperationStage>(value, true))
            .HasMaxLength(64);
        row.Property(item => item.Disposition)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<IngestDisposition>(value, true))
            .HasMaxLength(64)
            .HasDefaultValue(IngestDisposition.Create);
        row.Property(item => item.SourcePath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.SourceSha256).IsRequired().HasMaxLength(64);
        row.Property(item => item.TargetFilename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.StagedPath).HasMaxLength(4096);
        row.Property(item => item.ExpectedTargetRelativePath).HasMaxLength(4096);
        row.Property(item => item.ExpectedTargetSha256).HasMaxLength(64);
        row.Property(item => item.BackupState)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<IngestBackupState>(value, true))
            .HasMaxLength(64)
            .HasDefaultValue(IngestBackupState.NotRequired);
        row.Property(item => item.BackupRelativePath).HasMaxLength(4096);
        row.Property(item => item.BackupSha256).HasMaxLength(64);
        row.Property(item => item.RecoveryBlockedFromStage)
            .HasConversion(
                value => value.HasValue
                    ? value.Value.ToString().ToLowerInvariant()
                    : null,
                value => string.IsNullOrWhiteSpace(value)
                    ? null
                    : Enum.Parse<IngestOperationStage>(value, true))
            .HasMaxLength(64);
        row.Property(item => item.TargetTemporaryPath).HasMaxLength(4096);
        row.Property(item => item.MetadataSnapshotJson).IsRequired();
        row.Property(item => item.ErrorCode).HasMaxLength(128);
        row.Property(item => item.CleanupAttemptCount).HasDefaultValue(0);
        row.HasIndex(item => item.ActiveInboxItemId).IsUnique();
        row.HasIndex(item => item.ConflictCaseId).IsUnique();
        row.HasIndex(item => item.NextCleanupAttemptAtUtc);
        row.HasOne(item => item.InboxItem)
            .WithMany(item => item.IngestOperations)
            .HasForeignKey(item => item.InboxItemId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasOne<MediaAssetRow>()
            .WithMany()
            .HasForeignKey(item => item.AssetId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasOne<MediaAssetRow>()
            .WithMany()
            .HasForeignKey(item => item.ReplacementAssetId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureConflictCase(EntityTypeBuilder<ConflictCaseRow> row)
    {
        row.ToTable("conflict_cases");
        row.HasKey(item => item.Id);
        row.Property(item => item.Status)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<ConflictCaseStatus>(value, true))
            .HasMaxLength(64);
        row.Property(item => item.InputPath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.InputSha256).IsRequired().HasMaxLength(64);
        row.Property(item => item.TargetFilename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.Resolution)
            .HasConversion(
                value => value.HasValue
                    ? value.Value.ToString().ToLowerInvariant()
                    : null,
                value => string.IsNullOrWhiteSpace(value)
                    ? null
                    : Enum.Parse<ConflictResolution>(value, true))
            .HasMaxLength(64);
        row.Property(item => item.InvalidationReason).HasMaxLength(128);
        row.HasIndex(item => item.ActiveInboxItemId).IsUnique();
        row.HasIndex(item => item.InputSha256);
        row.HasIndex(item => item.OperationId).IsUnique();
        row.HasOne(item => item.InboxItem)
            .WithMany()
            .HasForeignKey(item => item.InboxItemId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasMany(item => item.Matches)
            .WithOne(item => item.ConflictCase)
            .HasForeignKey(item => item.ConflictCaseId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureConflictMatch(EntityTypeBuilder<ConflictMatchRow> row)
    {
        row.ToTable("conflict_matches");
        row.HasKey(item => item.Id);
        row.Property(item => item.Reason).HasConversion<int>();
        row.Property(item => item.RelativePath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.ActualFilename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.DisplayName).HasMaxLength(1024);
        row.Property(item => item.MediaKind)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<MediaKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.Sha256).IsRequired().HasMaxLength(64);
        row.Property(item => item.MetadataSnapshotJson).IsRequired();
        row.Property(item => item.TechnicalSnapshotJson).IsRequired();
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureProcessingPlan(EntityTypeBuilder<ProcessingPlanRow> row)
    {
        row.ToTable("processing_plans");
        row.HasKey(item => item.Id);
        row.Property(item => item.ProcessorKey).IsRequired().HasMaxLength(128);
        row.Property(item => item.ProcessorVersion).IsRequired().HasMaxLength(128);
        row.Property(item => item.ProcessorDisplayName).IsRequired().HasMaxLength(1024);
        row.Property(item => item.Capability).IsRequired().HasMaxLength(128);
        row.Property(item => item.OutputFilename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.WorkDirectoryRelativePath)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.StepKeysJson).IsRequired();
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureProcessingPlanInput(
        EntityTypeBuilder<ProcessingPlanInputRow> row)
    {
        row.ToTable("processing_plan_inputs");
        row.HasKey(item => item.Id);
        row.Property(item => item.Role).IsRequired().HasMaxLength(128);
        row.Property(item => item.FullPath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.Filename).IsRequired().HasMaxLength(1024);
        row.Property(item => item.Sha256).IsRequired().HasMaxLength(64);
        row.HasIndex(item => new { item.PlanId, item.Role }).IsUnique();
        row.HasOne(item => item.Plan)
            .WithMany(item => item.Inputs)
            .HasForeignKey(item => item.PlanId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureProcessingJob(EntityTypeBuilder<ProcessingJobRow> row)
    {
        row.ToTable("processing_jobs");
        row.HasKey(item => item.Id);
        row.Property(item => item.Status)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<ProcessingJobStatus>(value, true))
            .HasMaxLength(64);
        row.Property(item => item.CurrentStepKey).HasMaxLength(128);
        row.Property(item => item.ErrorCode).HasMaxLength(128);
        row.Property(item => item.CorrelationId).IsRequired().HasMaxLength(64);
        row.HasIndex(item => item.ActiveInboxItemId).IsUnique();
        row.HasOne(item => item.Plan)
            .WithOne(item => item.Job)
            .HasForeignKey<ProcessingJobRow>(item => item.PlanId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne(item => item.InboxItem)
            .WithMany(item => item.ProcessingJobs)
            .HasForeignKey(item => item.InboxItemId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureProcessedOutput(EntityTypeBuilder<ProcessedOutputRow> row)
    {
        row.ToTable("processed_outputs");
        row.HasKey(item => item.JobId);
        row.Property(item => item.RelativePath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.Sha256).IsRequired().HasMaxLength(64);
        row.HasIndex(item => item.ActiveInboxItemId).IsUnique();
        row.HasOne(item => item.Job)
            .WithOne(item => item.Output)
            .HasForeignKey<ProcessedOutputRow>(item => item.JobId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureIngestCleanupEntry(
        EntityTypeBuilder<IngestCleanupEntryRow> row)
    {
        row.ToTable("ingest_cleanup_entries");
        row.HasKey(item => item.Id);
        row.Property(item => item.CleanupKind).IsRequired().HasMaxLength(128);
        row.Property(item => item.ControlledPath).IsRequired().HasMaxLength(4096);
        row.Property(item => item.Sha256).IsRequired().HasMaxLength(64);
        row.Property(item => item.LastErrorCode).HasMaxLength(128);
        row.HasIndex(item => item.RetainedForReconciliationId);
        row.HasIndex(item => new { item.OperationId, item.Ordinal }).IsUnique();
        row.HasOne(item => item.Operation)
            .WithMany(item => item.CleanupEntries)
            .HasForeignKey(item => item.OperationId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne<ComicReconciliationRow>()
            .WithMany()
            .HasForeignKey(item => item.RetainedForReconciliationId)
            .OnDelete(DeleteBehavior.NoAction);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureNamingPreset(
        EntityTypeBuilder<NamingPresetRow> row)
    {
        row.ToTable("naming_presets");
        row.HasKey(item => item.Id);
        row.Property(item => item.DisplayName).IsRequired().HasMaxLength(512);
        row.Property(item => item.NormalizedName).IsRequired().HasMaxLength(512);
        row.Property(item => item.Source).IsRequired().HasMaxLength(32);
        row.Property(item => item.RulesJson).IsRequired();
        row.HasIndex(item => item.NormalizedName).IsUnique();
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSavedView(
        EntityTypeBuilder<SavedViewRow> row)
    {
        row.ToTable("saved_views", table =>
        {
            table.HasCheckConstraint(
                "CK_saved_views_name_length",
                "length(\"name\") BETWEEN 1 AND 128");
            table.HasCheckConstraint(
                "CK_saved_views_version",
                "\"version\" >= 1");
            table.HasCheckConstraint(
                "CK_saved_views_definition_version",
                "\"definition_version\" >= 1");
            table.HasCheckConstraint(
                "CK_saved_views_definition_bytes",
                "length(CAST(\"definition_json\" AS BLOB)) <= 16384");
        });
        row.HasKey(item => item.Id);
        row.Property(item => item.Name)
            .IsRequired()
            .HasMaxLength(SavedViewLimits.MaximumNameLength);
        row.Property(item => item.DefinitionJson)
            .IsRequired()
            .HasMaxLength(SavedViewLimits.MaximumDefinitionBytes);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureLibraryLifecycleOperation(
        EntityTypeBuilder<LibraryLifecycleOperationRow> row)
    {
        row.ToTable("library_lifecycle_operations", table =>
        {
            table.HasCheckConstraint(
                "CK_library_lifecycle_operations_payload_version",
                "\"payload_version\" >= 1");
        });
        row.HasKey(item => item.OperationId);
        row.Property(item => item.OperationId).ValueGeneratedNever();
        row.Property(item => item.PayloadVersion).HasDefaultValue(1);
        row.Property(item => item.IntentJson).IsRequired();
        row.Property(item => item.ResultJson).IsRequired();
        row.HasIndex(item => item.AssetId);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureLibraryMissingReassociationOperation(
        EntityTypeBuilder<LibraryMissingReassociationOperationRow> row)
    {
        row.ToTable(
            "library_missing_reassociation_operations",
            table =>
            {
                table.HasCheckConstraint(
                    "CK_library_missing_reassociation_payload_version",
                    "\"payload_version\" >= 1");
                table.HasCheckConstraint(
                    "CK_library_missing_reassociation_versions",
                    "\"previous_metadata_version\" >= 0"
                    + " AND \"new_metadata_version\""
                    + " = \"previous_metadata_version\" + 1");
                table.HasCheckConstraint(
                    "CK_library_missing_reassociation_size",
                    "\"size\" >= 0");
            });
        row.HasKey(item => item.OperationId);
        row.Property(item => item.OperationId).ValueGeneratedNever();
        row.Property(item => item.PersistentSpaceId);
        row.Property(item => item.LibraryRootFileId)
            .IsRequired()
            .HasMaxLength(32);
        row.Property(item => item.PayloadVersion).HasDefaultValue(1);
        row.Property(item => item.IntentSha256)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.OldActualFilename)
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.OldRelativePath)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.NewActualFilename)
            .IsRequired()
            .HasMaxLength(1024);
        row.Property(item => item.NewRelativePath)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.NewNormalizedRelativePath)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.Sha256)
            .IsRequired()
            .HasMaxLength(64);
        row.HasIndex(item => item.AssetId);
        row.HasIndex(item => new
        {
            item.PersistentSpaceId,
            item.NewNormalizedRelativePath
        });
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSoftwareImportOperation(
        EntityTypeBuilder<SoftwareImportOperationRow> row)
    {
        row.ToTable("software_import_operations", table =>
        {
            table.HasCheckConstraint(
                "CK_software_import_operations_payload_version",
                "\"payload_version\" >= 1");
        });
        row.HasKey(item => item.ImportOperationId);
        row.Property(item => item.ImportOperationId).ValueGeneratedNever();
        row.Property(item => item.IntentFingerprint)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.IntentJson).IsRequired();
        row.Property(item => item.State)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwareImportState>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.CommitKnowledge)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwareImportCommitKnowledge>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.StageOperationRootJson);
        row.Property(item => item.StagePayloadVolumeSerialNumber).HasMaxLength(16);
        row.Property(item => item.StagePayloadFileId).HasMaxLength(32);
        row.Property(item => item.StagePayloadPath).HasMaxLength(4096);
        row.Property(item => item.ObservedContainerVolumeSerialNumber).HasMaxLength(16);
        row.Property(item => item.ObservedContainerFileId).HasMaxLength(32);
        row.Property(item => item.ExpectedPayloadVolumeSerialNumber).HasMaxLength(16);
        row.Property(item => item.ExpectedPayloadFileId).HasMaxLength(32);
        row.Property(item => item.ContainerRelativePath).HasMaxLength(4096);
        row.Property(item => item.PlannedPayloadRelativePath).HasMaxLength(4096);
        row.Property(item => item.NormalizedPayloadRelativePath).HasMaxLength(4096);
        row.Property(item => item.PayloadSha256).HasMaxLength(64);
        row.Property(item => item.ObservedTargetPayloadVolumeSerialNumber).HasMaxLength(16);
        row.Property(item => item.ObservedTargetPayloadFileId).HasMaxLength(32);
        row.Property(item => item.ObservedPayloadRelativePath).HasMaxLength(4096);
        row.Property(item => item.SourceCleanupState)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwareSourceCleanupState>(value, true))
            .HasMaxLength(16)
            .HasDefaultValue(SoftwareSourceCleanupState.Kept);
        row.Property(item => item.ErrorCode).HasMaxLength(128);
        row.Property(item => item.PayloadVersion).HasDefaultValue(1);
        row.HasIndex(item => item.PackageId).IsUnique();
        row.HasIndex(item => item.StageOperationId).IsUnique();
        row.HasIndex(item => item.PublicationId).IsUnique();
        row.HasIndex(item => item.NormalizedPayloadRelativePath).IsUnique();
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSoftwarePackage(
        EntityTypeBuilder<SoftwarePackageRow> row)
    {
        row.ToTable("software_packages");
        row.HasKey(item => item.AssetId);
        row.Property(item => item.AssetId).ValueGeneratedNever();
        row.Property(item => item.SourceKind)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwarePackageSourceKind>(value, true))
            .HasMaxLength(32);
        row.Property(item => item.SourceFullPath)
            .IsRequired()
            .HasMaxLength(32767);
        row.Property(item => item.SourceSha256).HasMaxLength(64);
        row.Property(item => item.SourceInventorySha256)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.RelativePayloadPath)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.NormalizedRelativePath)
            .IsRequired()
            .HasMaxLength(4096);
        row.Property(item => item.PayloadSha256)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ContainerVolumeSerialNumber)
            .IsRequired()
            .HasMaxLength(16);
        row.Property(item => item.ContainerFileId)
            .IsRequired()
            .HasMaxLength(32);
        row.Property(item => item.TargetPayloadVolumeSerialNumber)
            .IsRequired()
            .HasMaxLength(16);
        row.Property(item => item.TargetPayloadFileId)
            .IsRequired()
            .HasMaxLength(32);
        row.HasIndex(item => item.ImportOperationId).IsUnique();
        row.HasIndex(item => item.PublicationId).IsUnique();
        row.HasIndex(item => item.StageOperationId);
        row.HasOne(item => item.Asset)
            .WithOne(item => item.SoftwarePackage)
            .HasForeignKey<SoftwarePackageRow>(item => item.AssetId)
            .OnDelete(DeleteBehavior.Cascade);
        row.HasOne<SoftwareImportOperationRow>()
            .WithOne()
            .HasForeignKey<SoftwarePackageRow>(item => item.ImportOperationId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSoftwarePackageEntry(
        EntityTypeBuilder<SoftwarePackageEntryRow> row)
    {
        row.ToTable("software_entries");
        row.HasKey(item => new { item.AssetId, item.RawOrdinal });
        row.Property(item => item.RelativePath)
            .IsRequired()
            .HasMaxLength(32767);
        row.Property(item => item.CollisionKey)
            .IsRequired()
            .HasMaxLength(32767);
        row.Property(item => item.Kind)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwareEntryKind>(value, true))
            .HasMaxLength(16);
        row.Property(item => item.Sha256).HasMaxLength(64);
        row.HasIndex(item => new { item.AssetId, item.CollisionKey }).IsUnique();
        row.HasOne(item => item.SoftwarePackage)
            .WithMany(item => item.Entries)
            .HasForeignKey(item => item.AssetId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSoftwareLaunchEntry(
        EntityTypeBuilder<SoftwareLaunchEntryRow> row)
    {
        row.ToTable("software_launch_entries");
        row.HasKey(item => new { item.AssetId, item.Ordinal });
        row.Property(item => item.RelativeFile)
            .IsRequired()
            .HasMaxLength(32767);
        row.Property(item => item.ArgumentsJson).IsRequired();
        row.Property(item => item.RelativeWorkingDirectory)
            .IsRequired()
            .HasMaxLength(32767);
        row.HasOne(item => item.SoftwarePackage)
            .WithMany(item => item.LaunchEntries)
            .HasForeignKey(item => item.AssetId)
            .OnDelete(DeleteBehavior.Cascade);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSoftwareLaunchOperation(
        EntityTypeBuilder<SoftwareLaunchOperationRow> row)
    {
        row.ToTable("software_launch_operations", table =>
        {
            table.HasCheckConstraint(
                "CK_software_launch_operations_identity",
                "\"package_id\" = \"media_asset_id\"");
            table.HasCheckConstraint(
                "CK_software_launch_operations_state",
                "\"state\" IN ('starting', 'createdsuspended', 'running', "
                + "'unknown', "
                + "'exited', 'notstarted')"
                + " AND \"revision\" >= 0");
            table.HasCheckConstraint(
                "CK_software_launch_operations_versions",
                "\"launch_ordinal\" >= 0 AND \"metadata_version\" >= 0"
                + " AND \"lifecycle_version\" >= 1"
                + " AND \"payload_version\" >= 1"
                + " AND \"executable_length\" >= 0");
            table.HasCheckConstraint(
                "CK_software_launch_operations_fingerprints",
                "length(\"config_fingerprint\") = 64"
                + " AND \"config_fingerprint\" NOT GLOB '*[^0-9A-Fa-f]*'"
                + " AND length(\"import_fingerprint\") = 64"
                + " AND \"import_fingerprint\" NOT GLOB '*[^0-9A-Fa-f]*'"
                + " AND length(\"payload_sha256\") = 64"
                + " AND \"payload_sha256\" NOT GLOB '*[^0-9A-Fa-f]*'"
                + " AND length(\"executable_sha256\") = 64"
                + " AND \"executable_sha256\" NOT GLOB '*[^0-9A-Fa-f]*'");
            table.HasCheckConstraint(
                "CK_software_launch_operations_evidence",
                "(\"state\" = 'starting' AND \"revision\" = 0"
                + " AND \"reason_code\" IS NULL"
                + " AND \"process_id\" IS NULL"
                + " AND \"process_creation_time_utc_file_time\" IS NULL"
                + " AND \"job_reference\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"state\" = 'createdsuspended'"
                + " AND \"revision\" = 1"
                + " AND \"reason_code\" IS NULL"
                + " AND \"process_id\" IS NOT NULL"
                + " AND \"process_id\" > 0"
                + " AND \"process_creation_time_utc_file_time\" IS NOT NULL"
                + " AND \"process_creation_time_utc_file_time\" > 0"
                + " AND \"job_reference\" IS NOT NULL"
                + " AND \"job_reference\" <> ''"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"state\" = 'running' AND \"revision\" >= 1"
                + " AND \"reason_code\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"state\" = 'unknown' AND \"revision\" >= 1"
                + " AND \"reason_code\" IS NOT NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"state\" = 'exited' AND \"revision\" >= 1"
                + " AND \"reason_code\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NOT NULL"
                + " AND \"tree_exit_evidence_launch_id\" = \"launch_id\""
                + " AND \"tree_exit_evidence_config_fingerprint\""
                + " = \"config_fingerprint\""
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"state\" = 'notstarted' AND \"revision\" >= 1"
                + " AND \"reason_code\" IS NULL"
                + " AND \"process_id\" IS NULL"
                + " AND \"process_creation_time_utc_file_time\" IS NULL"
                + " AND \"job_reference\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NOT NULL"
                + " AND \"no_process_evidence_launch_id\" = \"launch_id\""
                + " AND \"no_process_evidence_config_fingerprint\""
                + " = \"config_fingerprint\""
                + " AND \"no_process_reason\" IS NOT NULL)");
        });
        row.HasKey(item => item.LaunchId);
        row.Property(item => item.LaunchId).ValueGeneratedNever();
        row.Property(item => item.ConfigFingerprint)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.ImportFingerprint)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.RelativePayloadPath)
            .IsRequired()
            .HasMaxLength(32767);
        row.Property(item => item.PayloadSha256)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.RelativeExecutablePath)
            .IsRequired()
            .HasMaxLength(32767);
        row.Property(item => item.ExecutableSha256)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.Revision).IsConcurrencyToken();
        row.Property(item => item.TreeExitEvidenceConfigFingerprint)
            .HasMaxLength(64);
        row.Property(item => item.NoProcessEvidenceConfigFingerprint)
            .HasMaxLength(64);
        row.Property(item => item.State)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwareLaunchLedgerState>(
                    value,
                    true))
            .HasMaxLength(16);
        row.Property(item => item.ReasonCode).HasMaxLength(96);
        row.Property(item => item.JobReference).HasMaxLength(256);
        row.Property(item => item.NoProcessReason)
            .HasConversion(
                value => value == null
                    ? null
                    : value.Value.ToString().ToLowerInvariant(),
                value => value == null
                    ? null
                    : Enum.Parse<SoftwareLaunchNotStartedReason>(
                        value,
                        true))
            .HasMaxLength(48);
        row.HasIndex(item => new
        {
            item.PackageId,
            item.State
        });
        row.HasIndex(item => new
        {
            item.PackageId,
            item.LaunchOrdinal,
            item.ConfigFingerprint
        });
        row.HasOne<MediaAssetRow>()
            .WithMany()
            .HasForeignKey(item => item.PackageId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasOne<SoftwarePackageRow>()
            .WithMany()
            .HasForeignKey(item => item.PackageId)
            .OnDelete(DeleteBehavior.Restrict);
        row.HasOne<SoftwareImportOperationRow>()
            .WithMany()
            .HasForeignKey(item => item.ImportOperationId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void ConfigureSoftwareLaunchTransition(
        EntityTypeBuilder<SoftwareLaunchTransitionRow> row)
    {
        row.ToTable("software_launch_transitions", table =>
        {
            table.HasCheckConstraint(
                "CK_software_launch_transitions_state",
                "\"previous_state\" IN "
                + "('starting', 'createdsuspended', 'running', "
                + "'unknown', 'exited', 'notstarted')"
                + " AND \"target_state\" IN "
                + "('starting', 'createdsuspended', 'running', "
                + "'unknown', 'exited', 'notstarted')"
                + " AND \"expected_revision\" >= -1"
                + " AND \"result_revision\" = \"expected_revision\" + 1");
            table.HasCheckConstraint(
                "CK_software_launch_transitions_fingerprint",
                "length(\"config_fingerprint\") = 64"
                + " AND \"config_fingerprint\" NOT GLOB '*[^0-9A-Fa-f]*'");
            table.HasCheckConstraint(
                "CK_software_launch_transitions_shape",
                "(\"previous_state\" = 'starting'"
                + " AND \"target_state\" = 'starting'"
                + " AND \"expected_revision\" = -1"
                + " AND \"reason_code\" IS NULL"
                + " AND \"process_id\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"target_state\" = 'createdsuspended'"
                + " AND \"previous_state\" = 'starting'"
                + " AND \"expected_revision\" = 0"
                + " AND \"reason_code\" IS NULL"
                + " AND \"process_id\" IS NOT NULL"
                + " AND \"process_id\" > 0"
                + " AND \"process_creation_time_utc_file_time\" IS NOT NULL"
                + " AND \"process_creation_time_utc_file_time\" > 0"
                + " AND \"job_reference\" IS NOT NULL"
                + " AND \"job_reference\" <> ''"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"target_state\" = 'running'"
                + " AND \"previous_state\" = 'createdsuspended'"
                + " AND \"reason_code\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"target_state\" = 'unknown'"
                + " AND \"previous_state\" IN"
                + " ('starting', 'createdsuspended', 'running')"
                + " AND \"reason_code\" IS NOT NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"target_state\" = 'exited'"
                + " AND \"previous_state\" IN"
                + " ('starting', 'createdsuspended', 'running', 'unknown')"
                + " AND \"reason_code\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NOT NULL"
                + " AND \"tree_exit_evidence_launch_id\" = \"launch_id\""
                + " AND \"tree_exit_evidence_config_fingerprint\""
                + " = \"config_fingerprint\""
                + " AND \"no_process_evidence_id\" IS NULL"
                + " AND \"no_process_evidence_launch_id\" IS NULL"
                + " AND \"no_process_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_reason\" IS NULL)"
                + " OR (\"target_state\" = 'notstarted'"
                + " AND \"previous_state\" = 'starting'"
                + " AND \"reason_code\" IS NULL"
                + " AND \"process_id\" IS NULL"
                + " AND \"process_creation_time_utc_file_time\" IS NULL"
                + " AND \"job_reference\" IS NULL"
                + " AND \"tree_exit_evidence_id\" IS NULL"
                + " AND \"tree_exit_evidence_launch_id\" IS NULL"
                + " AND \"tree_exit_evidence_config_fingerprint\" IS NULL"
                + " AND \"no_process_evidence_id\" IS NOT NULL"
                + " AND \"no_process_evidence_launch_id\" = \"launch_id\""
                + " AND \"no_process_evidence_config_fingerprint\""
                + " = \"config_fingerprint\""
                + " AND \"no_process_reason\" IS NOT NULL)");
        });
        row.HasKey(item => item.TransitionId);
        row.Property(item => item.TransitionId).ValueGeneratedNever();
        row.Property(item => item.PreviousState)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwareLaunchLedgerState>(
                    value,
                    true))
            .HasMaxLength(16);
        row.Property(item => item.TargetState)
            .HasConversion(
                value => value.ToString().ToLowerInvariant(),
                value => Enum.Parse<SoftwareLaunchLedgerState>(
                    value,
                    true))
            .HasMaxLength(16);
        row.Property(item => item.ConfigFingerprint)
            .IsRequired()
            .HasMaxLength(64);
        row.Property(item => item.TreeExitEvidenceConfigFingerprint)
            .HasMaxLength(64);
        row.Property(item => item.NoProcessEvidenceConfigFingerprint)
            .HasMaxLength(64);
        row.Property(item => item.ReasonCode).HasMaxLength(96);
        row.Property(item => item.JobReference).HasMaxLength(256);
        row.Property(item => item.NoProcessReason)
            .HasConversion(
                value => value == null
                    ? null
                    : value.Value.ToString().ToLowerInvariant(),
                value => value == null
                    ? null
                    : Enum.Parse<SoftwareLaunchNotStartedReason>(
                        value,
                        true))
            .HasMaxLength(48);
        row.HasIndex(item => item.LaunchId);
        row.HasIndex(item => new
        {
            item.LaunchId,
            item.RecordedAtUtc
        });
        row.HasOne(item => item.Launch)
            .WithMany(item => item.Transitions)
            .HasForeignKey(item => item.LaunchId)
            .OnDelete(DeleteBehavior.Restrict);
        UseSnakeCaseColumns(row);
    }

    private static void UseSnakeCaseColumns<TEntity>(EntityTypeBuilder<TEntity> row)
        where TEntity : class
    {
        foreach (var property in row.Metadata.GetProperties())
        {
            property.SetColumnName(ToSnakeCase(property.Name));
        }
    }

    private static string ToSnakeCase(string value)
    {
        var result = new StringBuilder(value.Length + 8);
        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (index > 0 && char.IsUpper(character))
            {
                result.Append('_');
            }

            result.Append(char.ToLowerInvariant(character));
        }

        return result.ToString();
    }
}
