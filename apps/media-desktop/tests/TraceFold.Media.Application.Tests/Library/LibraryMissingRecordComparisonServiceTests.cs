using System.Security.Cryptography;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Settings;
using Xunit;

namespace TraceFold.Media.Application.Tests.Library;

public sealed class LibraryMissingRecordComparisonServiceTests
{
    [Fact]
    public async Task CompareAsync_matches_one_explicit_candidate_read_only()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.png");
        string sha256 = Hash(bytes);
        var query = new RecordingQueryStore(fixture.Details(sha256));
        var settings = new RecordingSettingsStore(fixture.Root);
        var probe = new RecordingProbe(
            LibraryAssetAvailability.ConfirmedMissing,
            LibraryAssetAvailability.ConfirmedMissing);
        var service = new LibraryMissingRecordComparisonService(
            query,
            settings,
            probe);

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request("candidate.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.Equal(bytes.Length, result.ExpectedSize);
        Assert.Equal(bytes.Length, result.CandidateSize);
        Assert.Equal(sha256, result.ExpectedSha256);
        Assert.Equal(sha256, result.CandidateSha256);
        Assert.Null(result.ErrorCode);
        Assert.Equal(2, query.Calls);
        Assert.Equal(2, settings.Calls);
        Assert.Equal(2, probe.Calls);
    }

    [Fact]
    public async Task CompareAsync_reports_same_length_content_mismatch()
    {
        using var fixture = new Fixture();
        byte[] expected = fixture.CreateCandidate("expected-source.png");
        byte[] candidate = expected.ToArray();
        candidate[^1] ^= 0x01;
        File.WriteAllBytes(
            Path.Combine(fixture.Root, "different.png"),
            candidate);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.Details(
                Hash(expected))),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request("different.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Mismatch,
            result.Status);
        Assert.Equal(result.ExpectedSize, result.CandidateSize);
        Assert.NotEqual(result.ExpectedSha256, result.CandidateSha256);
        Assert.Null(result.ErrorCode);
    }

    [Fact]
    public async Task CompareAsync_does_not_publish_when_record_changes_during_read()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.png");
        LibraryAssetDetailsDto original =
            fixture.Details(Hash(bytes));
        LibraryAssetDetailsDto changed = original with
        {
            Card = original.Card with
            {
                MetadataVersion = original.Card.MetadataVersion + 1
            }
        };
        var service = new LibraryMissingRecordComparisonService(
            new SequenceQueryStore(original, changed),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request("candidate.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Unverifiable,
            result.Status);
        Assert.Equal(
            LibraryMissingCandidateComparisonErrorCodes.RecordChanged,
            result.ErrorCode);
        Assert.Equal(bytes.Length, result.CandidateSize);
    }

    [Fact]
    public async Task CompareAsync_does_not_publish_when_media_kind_changes_during_read()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("actual.pdf");
        LibraryAssetDetailsDto original = fixture.Details(
            Hash(bytes),
            MediaKind.Image,
            "expected.pdf",
            "expected.pdf",
            "Expected",
            bytes.Length);
        LibraryAssetDetailsDto changed = original with
        {
            Card = original.Card with
            {
                MediaKind = MediaKind.EBook
            }
        };
        var service = new LibraryMissingRecordComparisonService(
            new SequenceQueryStore(original, changed),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                "actual.pdf",
                expectedRelativePath: "expected.pdf",
                expectedActualFilename: "expected.pdf"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Unverifiable,
            result.Status);
        Assert.Equal(
            LibraryMissingCandidateComparisonErrorCodes.RecordChanged,
            result.ErrorCode);
        Assert.False(result.ReassociationEligible);
        Assert.Equal(bytes.Length, result.CandidateSize);
    }

    [Fact]
    public async Task CompareAsync_does_not_publish_when_missing_file_reappears()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.png");
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.Details(
                Hash(bytes))),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.Available));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request("candidate.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Unverifiable,
            result.Status);
        Assert.Equal(
            LibraryMissingCandidateComparisonErrorCodes.NotConfirmedMissing,
            result.ErrorCode);
    }

    [Fact]
    public async Task CompareAsync_accepts_lowercase_persisted_sha256()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.png");
        string lowercase = Hash(bytes).ToLowerInvariant();
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.Details(lowercase)),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request("candidate.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.Equal(lowercase, result.ExpectedSha256);
        Assert.Equal(
            Hash(bytes),
            result.CandidateSha256);
    }

    [Fact]
    public async Task CompareAsync_exposes_only_a_direct_child_as_reassociation_eligible()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("actual.png");
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.DirectDetails(
                Hash(bytes))),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result =
            await service.CompareAsync(
                fixture.Request(
                    "actual.png",
                    expectedRelativePath: "expected.png"),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.True(result.ReassociationEligible);
        Assert.Equal("actual.png", result.CandidateRelativePath);
        Assert.Null(result.ReassociationErrorCode);
    }

    [Fact]
    public async Task CompareAsync_exposes_the_comparer_canonical_candidate_path()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("actual.png");
        string canonical = Path.Combine(
            @"\\?\Volume{11111111-2222-3333-4444-555555555555}",
            "actual.png");
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.DirectDetails(
                Hash(bytes))),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing),
            new FixedComparer(
                new(
                    true,
                    "actual.png",
                    ErrorCode: null,
                    canonical)));

        LibraryMissingRecordComparisonResult result =
            await service.CompareAsync(
                fixture.Request(
                    "actual.png",
                    expectedRelativePath: "expected.png"),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.True(result.ReassociationEligible);
        Assert.Equal(canonical, result.CandidatePath);
    }

    [Fact]
    public async Task CompareAsync_keeps_external_match_but_marks_it_ineligible()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        byte[] bytes = outside.CreateCandidate("actual.png");
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.DirectDetails(
                Hash(bytes))),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result =
            await service.CompareAsync(
                fixture.Request(
                    "actual.png",
                    expectedRelativePath: "expected.png",
                    candidatePath:
                        Path.Combine(outside.Root, "actual.png")),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.False(result.ReassociationEligible);
        Assert.Null(result.CandidateRelativePath);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.TargetOutsideRoot,
            result.ReassociationErrorCode);
    }

    [Fact]
    public async Task CompareAsync_does_not_guess_for_image_directory_record()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.png");
        LibraryAssetDetailsDto details = fixture.Details(Hash(bytes));
        details = details with
        {
            Card = details.Card with
            {
                EntryKind = LibraryAssetEntryKind.ImageDirectory
            }
        };
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request("candidate.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Unverifiable,
            result.Status);
        Assert.Equal(
            LibraryMissingCandidateComparisonErrorCodes.UnsupportedRecord,
            result.ErrorCode);
        Assert.Null(result.CandidateSize);
        Assert.Null(result.CandidateSha256);
    }

    [Fact]
    public async Task CompareAsync_does_not_guess_without_valid_persisted_sha()
    {
        using var fixture = new Fixture();
        _ = fixture.CreateCandidate("candidate.png");
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.Details("not-a-sha256")),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request("candidate.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Unverifiable,
            result.Status);
        Assert.Equal(
            LibraryMissingCandidateComparisonErrorCodes.RecordUnverifiable,
            result.ErrorCode);
        Assert.Null(result.ExpectedSha256);
        Assert.Null(result.CandidateSha256);
    }

    [Theory]
    [InlineData("expected.pdf", "actual.PDF")]
    [InlineData("expected.PDF", "actual.pdf")]
    [InlineData("expected.epub", "actual.EPUB")]
    [InlineData("expected.EPUB", "actual.epub")]
    public async Task CompareAsync_exposes_matching_single_file_ebook_as_reassociation_eligible(
        string expectedFilename,
        string candidateFilename)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate(candidateFilename);
        LibraryAssetDetailsDto details = fixture.Details(
            Hash(bytes),
            MediaKind.EBook,
            expectedFilename,
            expectedFilename,
            "Expected",
            bytes.Length);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                candidateFilename,
                expectedRelativePath: expectedFilename,
                expectedActualFilename: expectedFilename),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.True(result.ReassociationEligible);
        Assert.Null(result.ReassociationErrorCode);
        Assert.Equal(candidateFilename, result.CandidateRelativePath);
    }

    [Theory]
    [InlineData("expected.wav", "actual.wav")]
    [InlineData("expected.WAV", "actual.wav")]
    [InlineData("expected.mp3", "actual.MP3")]
    [InlineData("expected.flac", "actual.FLAC")]
    [InlineData("expected.m4a", "actual.m4a")]
    public async Task CompareAsync_exposes_matching_single_file_audio_as_reassociation_eligible(
        string expectedFilename,
        string candidateFilename)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate(candidateFilename);
        LibraryAssetDetailsDto details = fixture.Details(
            Hash(bytes),
            MediaKind.Audio,
            expectedFilename,
            expectedFilename,
            "Expected",
            bytes.Length);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                candidateFilename,
                expectedRelativePath: expectedFilename,
                expectedActualFilename: expectedFilename),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.True(result.ReassociationEligible);
        Assert.Null(result.ReassociationErrorCode);
        Assert.Equal(candidateFilename, result.CandidateRelativePath);
    }

    [Theory]
    [InlineData("expected.mp4", "actual.mp4")]
    [InlineData("expected.MP4", "actual.mp4")]
    [InlineData("expected.mov", "actual.MOV")]
    [InlineData("expected.mkv", "actual.MKV")]
    [InlineData("expected.webm", "actual.webm")]
    public async Task CompareAsync_exposes_matching_single_file_video_as_reassociation_eligible(
        string expectedFilename,
        string candidateFilename)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate(candidateFilename);
        LibraryAssetDetailsDto details = fixture.Details(
            Hash(bytes),
            MediaKind.Video,
            expectedFilename,
            expectedFilename,
            "Expected",
            bytes.Length);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                candidateFilename,
                expectedRelativePath: expectedFilename,
                expectedActualFilename: expectedFilename),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.True(result.ReassociationEligible);
        Assert.Null(result.ReassociationErrorCode);
        Assert.Equal(candidateFilename, result.CandidateRelativePath);
    }

    [Theory]
    [InlineData(MediaKind.Image, "expected.pdf")]
    [InlineData(MediaKind.Video, "expected.avi")]
    [InlineData(MediaKind.Video, "expected.wmv")]
    [InlineData(MediaKind.Video, "expected.mp4.bak")]
    [InlineData(MediaKind.Video, "expected.wav")]
    [InlineData(MediaKind.Audio, "expected.mp4")]
    [InlineData(MediaKind.Audio, "expected.pdf")]
    [InlineData(MediaKind.Audio, "expected.ogg")]
    [InlineData(MediaKind.Audio, "expected.wav.bak")]
    [InlineData(MediaKind.Image, "expected.wav")]
    [InlineData(MediaKind.Software, "expected.pdf")]
    [InlineData(MediaKind.EBook, "expected.png")]
    [InlineData(MediaKind.EBook, "expected.wav")]
    [InlineData(MediaKind.EBook, "expected.txt")]
    public async Task CompareAsync_keeps_content_match_but_marks_unsupported_scope_ineligible(
        MediaKind mediaKind,
        string filename)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate(filename);
        LibraryAssetDetailsDto details = fixture.Details(
            Hash(bytes),
            mediaKind,
            filename,
            filename,
            "Expected",
            bytes.Length);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                filename,
                expectedRelativePath: filename,
                expectedActualFilename: filename),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.Null(result.ErrorCode);
        Assert.False(result.ReassociationEligible);
        Assert.Null(result.CandidateRelativePath);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ReassociationErrorCode);
        Assert.Equal(Hash(bytes), result.CandidateSha256);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompareAsync_uses_comic_volume_probe_for_proposal_eligibility(
        bool eligible)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.cbz");
        string sha256 = Hash(bytes);
        var comicProbe = new RecordingComicVolumeProbe(eligible);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.Details(
                sha256,
                MediaKind.Comic,
                "expected.cbz",
                "expected.cbz",
                "Expected",
                bytes.Length)),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing),
            comicVolumeProbe: comicProbe);

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                "candidate.cbz",
                expectedRelativePath: "expected.cbz",
                expectedActualFilename: "expected.cbz"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.Equal(eligible, result.ReassociationEligible);
        Assert.Equal(
            eligible ? null : LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ReassociationErrorCode);
        Assert.Equal(1, comicProbe.Calls);
        Assert.Equal(fixture.AssetId, comicProbe.AssetId);
        Assert.Equal(MediaKind.Comic, comicProbe.MediaKind);
        Assert.Equal("expected.cbz", comicProbe.ActualFilename);
        Assert.Equal(bytes.Length, comicProbe.Size);
        Assert.Equal(sha256, comicProbe.Sha256);
    }

    [Fact]
    public async Task CompareAsync_probe_keeps_unexpected_volume_rows_out_of_non_comic_scope()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.png");
        string sha256 = Hash(bytes);
        var comicProbe = new RecordingComicVolumeProbe(false);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.Details(
                sha256,
                MediaKind.Image,
                "expected.png",
                "expected.png",
                "Expected",
                bytes.Length)),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing),
            comicVolumeProbe: comicProbe);

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                "candidate.png",
                expectedRelativePath: "expected.png",
                expectedActualFilename: "expected.png"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.False(result.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ReassociationErrorCode);
        Assert.Equal(1, comicProbe.Calls);
    }

    [Fact]
    public async Task CompareAsync_without_comic_probe_fails_closed_for_comic_records()
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate("candidate.cbz");
        string sha256 = Hash(bytes);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(fixture.Details(
                sha256,
                MediaKind.Comic,
                "expected.cbz",
                "expected.cbz",
                "Expected",
                bytes.Length)),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                "candidate.cbz",
                expectedRelativePath: "expected.cbz",
                expectedActualFilename: "expected.cbz"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.False(result.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ReassociationErrorCode);
    }

    [Theory]
    [InlineData("expected.pdf", "actual.epub")]
    [InlineData("expected.epub", "actual.pdf")]
    public async Task CompareAsync_reports_ebook_cross_extension_after_content_match(
        string expectedFilename,
        string candidateFilename)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate(candidateFilename);
        LibraryAssetDetailsDto details = fixture.Details(
            Hash(bytes),
            MediaKind.EBook,
            expectedFilename,
            expectedFilename,
            "Expected",
            bytes.Length);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                candidateFilename,
                expectedRelativePath: expectedFilename,
                expectedActualFilename: expectedFilename),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.False(result.ReassociationEligible);
        Assert.Null(result.CandidateRelativePath);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            result.ReassociationErrorCode);
    }

    [Theory]
    [InlineData("expected.wav", "actual.mp3")]
    [InlineData("expected.mp3", "actual.flac")]
    [InlineData("expected.flac", "actual.m4a")]
    [InlineData("expected.m4a", "actual.wav")]
    public async Task CompareAsync_reports_audio_cross_extension_after_content_match(
        string expectedFilename,
        string candidateFilename)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate(candidateFilename);
        LibraryAssetDetailsDto details = fixture.Details(
            Hash(bytes),
            MediaKind.Audio,
            expectedFilename,
            expectedFilename,
            "Expected",
            bytes.Length);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                candidateFilename,
                expectedRelativePath: expectedFilename,
                expectedActualFilename: expectedFilename),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.False(result.ReassociationEligible);
        Assert.Null(result.CandidateRelativePath);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            result.ReassociationErrorCode);
    }

    [Theory]
    [InlineData("expected.mp4", "actual.mov")]
    [InlineData("expected.mov", "actual.mkv")]
    [InlineData("expected.mkv", "actual.webm")]
    [InlineData("expected.webm", "actual.mp4")]
    public async Task CompareAsync_reports_video_cross_extension_after_content_match(
        string expectedFilename,
        string candidateFilename)
    {
        using var fixture = new Fixture();
        byte[] bytes = fixture.CreateCandidate(candidateFilename);
        LibraryAssetDetailsDto details = fixture.Details(
            Hash(bytes),
            MediaKind.Video,
            expectedFilename,
            expectedFilename,
            "Expected",
            bytes.Length);
        var service = new LibraryMissingRecordComparisonService(
            new RecordingQueryStore(details),
            new RecordingSettingsStore(fixture.Root),
            new RecordingProbe(
                LibraryAssetAvailability.ConfirmedMissing,
                LibraryAssetAvailability.ConfirmedMissing));

        LibraryMissingRecordComparisonResult result = await service.CompareAsync(
            fixture.Request(
                candidateFilename,
                expectedRelativePath: expectedFilename,
                expectedActualFilename: expectedFilename),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            result.Status);
        Assert.False(result.ReassociationEligible);
        Assert.Null(result.CandidateRelativePath);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            result.ReassociationErrorCode);
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    private sealed class Fixture : IDisposable
    {
        private static readonly DateTimeOffset CreatedAt =
            DateTimeOffset.Parse("2026-11-24T12:00:00Z");

        public Fixture()
        {
            Root = Directory.CreateTempSubdirectory(
                "tracefold-missing-comparison-").FullName;
            AssetId = Guid.NewGuid();
        }

        public string Root { get; }

        public Guid AssetId { get; }

        public byte[] CreateCandidate(string filename)
        {
            byte[] bytes = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            File.WriteAllBytes(Path.Combine(Root, filename), bytes);
            return bytes;
        }

        public LibraryMissingRecordComparisonRequest Request(
            string candidateFilename,
            string expectedRelativePath = "missing/expected.png",
            string? candidatePath = null,
            string expectedActualFilename = "expected.png",
            string expectedDisplayName = "Expected") =>
            new(
                AssetId,
                expectedActualFilename,
                expectedDisplayName,
                expectedRelativePath,
                9,
                CreatedAt,
                4,
                Root,
                candidatePath
                    ?? Path.Combine(Root, candidateFilename));

        public LibraryAssetDetailsDto Details(
            string sha256,
            MediaKind mediaKind = MediaKind.Image,
            string actualFilename = "expected.png",
            string relativePath = "missing/expected.png",
            string displayName = "Expected",
            long size = 68) =>
            new(
                new LibraryAssetDto(
                    AssetId,
                    actualFilename,
                    displayName,
                    mediaKind,
                    CreatedAt,
                    MetadataVersion: 9,
                    RelativePath: relativePath,
                    LifecycleVersion: 4,
                    LifecycleState: LibraryLifecycleState.Active),
                new MetadataDocument(
                    new MetadataOwner(MetadataOwnerKind.MediaAsset, AssetId),
                    null,
                    [],
                    null,
                    [],
                    1),
                size,
                sha256);

        public LibraryAssetDetailsDto DirectDetails(
            string sha256)
        {
            LibraryAssetDetailsDto details = Details(sha256);
            return details with
            {
                Card = details.Card with
                {
                    RelativePath = "expected.png"
                }
            };
        }

        public void Dispose()
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class RecordingQueryStore(
        LibraryAssetDetailsDto details) : ILibraryQueryStore
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult<LibraryAssetDetailsDto?>(
                assetId == details.Card.Id ? details : null);
        }
    }

    private sealed class SequenceQueryStore(
        LibraryAssetDetailsDto first,
        LibraryAssetDetailsDto second) : ILibraryQueryStore
    {
        private int _calls;

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int call = Interlocked.Increment(ref _calls);
            return Task.FromResult<LibraryAssetDetailsDto?>(
                call == 1 ? first : second);
        }
    }

    private sealed class RecordingSettingsStore(string libraryDirectory)
        : IDirectorySettingsStore
    {
        public int Calls { get; private set; }

        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult<LibraryFolders?>(new(
                Path.Combine(libraryDirectory, "inbox"),
                libraryDirectory,
                Path.Combine(libraryDirectory, "work")));
        }

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingProbe(
        params LibraryAssetAvailability[] states)
        : ILibraryAvailabilityProbe
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ValueTask<IReadOnlyList<LibraryAssetAvailability>> ProbeAsync(
            string libraryDirectory,
            IReadOnlyList<string> relativePaths,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = Interlocked.Increment(ref _calls) - 1;
            return ValueTask.FromResult<IReadOnlyList<
                LibraryAssetAvailability>>(
                [states[Math.Min(index, states.Length - 1)]]);
        }
    }

    private sealed class FixedComparer(LibraryPathIdentityResult result)
        : ILibraryPathIdentityComparer
    {
        public ValueTask<LibraryPathIdentityResult> CompareDirectChildAsync(
            string libraryDirectory,
            string candidatePath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class RecordingComicVolumeProbe(bool eligible)
        : ILibraryMissingRecordComicVolumeProbe
    {
        public int Calls { get; private set; }

        public Guid AssetId { get; private set; }

        public MediaKind MediaKind { get; private set; }

        public string ActualFilename { get; private set; } = string.Empty;

        public long Size { get; private set; }

        public string Sha256 { get; private set; } = string.Empty;

        public Task<bool> IsReassociationEligibleAsync(
            Guid assetId,
            MediaKind mediaKind,
            string actualFilename,
            long size,
            string sha256,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            AssetId = assetId;
            MediaKind = mediaKind;
            ActualFilename = actualFilename;
            Size = size;
            Sha256 = sha256;
            return Task.FromResult(eligible);
        }
    }
}
