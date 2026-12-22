using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Diagnostics;

public sealed record OwnedLegacyComicReadRequest(string RunId, string Phase);

public sealed record OwnedLegacyComicReadOutcome(
    bool Ready,
    string ResultPath,
    string? ErrorCode,
    string? ExceptionType,
    int? HResult);

public sealed record OwnedLegacyComicReadCleanupFailure(
    string Stage,
    string Code,
    string ExceptionType,
    int HResult);

public sealed record OwnedLegacyComicRootFact(
    string DosPath,
    string CanonicalPath,
    ulong VolumeSerialNumber,
    string FileId);

public sealed record OwnedLegacyComicScanFacts(
    string InitialOutcome,
    int InitialObservedFiles,
    int InitialCreatedItems,
    string StabilityOutcome,
    int StabilityObservedFiles,
    int StabilityUpdatedItems,
    string? InboxState,
    Guid? InboxItemId);

public sealed record OwnedLegacyComicReadFacts(
    string FixtureSourcePath,
    long FixtureSourceBytes,
    string FixtureSourceSha256,
    Guid? OperationId,
    Guid? AssetId,
    Guid? SourceVersionId,
    IReadOnlyList<Guid> SourcePageIds,
    IReadOnlyList<Guid> NaturalPageIds,
    IReadOnlyList<Guid> DisplayPageIds,
    Guid? OpenedPageId,
    string? OpenedPageEntryName,
    string? OpenedPageFormat,
    int? OpenedPageWidth,
    int? OpenedPageHeight,
    long? OpenedPageBytes,
    string? OpenedPageSha256);

public sealed record OwnedLegacyComicReleaseFacts(
    bool PageReleased,
    bool ReadSessionReleased,
    bool ReaderFactoryReleased,
    bool HostStarted,
    bool WorkerStarted,
    bool HostDisposed,
    bool LegacyDrainCompleted,
    bool DrainSkippedForUnknown,
    bool ShutdownAdmissionAttempted,
    string ShutdownAdmissionState,
    string ShutdownLedgerState,
    string? ShutdownAdmissionErrorCode,
    int ShutdownBlockerCount,
    bool HostReleaseAllowed,
    bool ProvesWindowClose);

public sealed record OwnedLegacyComicReadResult(
    string Schema,
    int SchemaVersion,
    string CapturedUtc,
    string RunId,
    string Phase,
    bool Ready,
    string ScopeId,
    string SandboxRootCanonical,
    string SandboxRootDos,
    string LegacyDataRootCanonical,
    string LegacyDataRootDos,
    string DatabasePath,
    string StartupStateBeforeDosSettings,
    string StartupStateAfterDosSettings,
    OwnedLegacyComicRootFact InboxRoot,
    OwnedLegacyComicRootFact LibraryRoot,
    string DatabaseLibraryDirectory,
    string ReaderLibraryRoot,
    bool LibraryPhysicalIdentityMatched,
    OwnedLegacyComicScanFacts Scan,
    OwnedLegacyComicReadFacts Read,
    OwnedLegacyComicReleaseFacts Release,
    string? PrimaryErrorCode,
    string? PrimaryExceptionType,
    int? PrimaryHResult,
    bool CleanupCompleted,
    IReadOnlyList<OwnedLegacyComicReadCleanupFailure>
        CleanupFailures,
    string LogPath,
    long LogBytes,
    string LogSha256,
    string ResultPath);

public sealed class OwnedLegacyComicReadException(
    string code,
    Exception? innerException = null)
    : InvalidOperationException(code, innerException)
{
    public string Code { get; } = code;
}

internal sealed class OwnedLegacyComicReadCapture
{
    public string InitialScanOutcome { get; set; } = "NotRun";
    public int InitialObservedFiles { get; set; }
    public int InitialCreatedItems { get; set; }
    public string StabilityScanOutcome { get; set; } = "NotRun";
    public int StabilityObservedFiles { get; set; }
    public int StabilityUpdatedItems { get; set; }
    public string? InboxState { get; set; }
    public Guid? InboxItemId { get; set; }
    public string FixtureSourcePath { get; set; } = string.Empty;
    public long FixtureSourceBytes { get; set; }
    public string FixtureSourceSha256 { get; set; } = string.Empty;
    public Guid? OperationId { get; set; }
    public Guid? AssetId { get; set; }
    public Guid? SourceVersionId { get; set; }
    public IReadOnlyList<Guid> SourcePageIds { get; set; } = [];
    public IReadOnlyList<Guid> NaturalPageIds { get; set; } = [];
    public IReadOnlyList<Guid> DisplayPageIds { get; set; } = [];
    public Guid? OpenedPageId { get; set; }
    public string? OpenedPageEntryName { get; set; }
    public string? OpenedPageFormat { get; set; }
    public int? OpenedPageWidth { get; set; }
    public int? OpenedPageHeight { get; set; }
    public long? OpenedPageBytes { get; set; }
    public string? OpenedPageSha256 { get; set; }
    public string ReaderLibraryRoot { get; set; } = string.Empty;
    public bool LibraryPhysicalIdentityMatched { get; set; }
    public bool PageReleased { get; set; } = true;
    public bool ReadSessionReleased { get; set; } = true;
    public bool ReaderFactoryReleased { get; set; }
    public bool HostStarted { get; } = false;
    public bool WorkerStarted { get; } = false;
    public bool HostDisposed { get; set; }
    public bool LegacyDrainCompleted { get; set; }
    public bool DrainSkippedForUnknown { get; set; }
    public bool ShutdownAdmissionAttempted { get; set; }
    public string ShutdownAdmissionState { get; set; } = "NotRun";
    public string ShutdownLedgerState { get; set; } = "NotRun";
    public string? ShutdownAdmissionErrorCode { get; set; }
    public int ShutdownBlockerCount { get; set; }
    public bool HostReleaseAllowed { get; set; }
    public OwnedLegacyComicReadOutcome? Outcome { get; set; }
}

internal static class OwnedLegacyComicReadScenario
{
    internal const string ResultSchema =
        "tracefold-owned-legacy-comic-read-result";
    internal const int SchemaVersion = 2;
    internal const string ResultFileName =
        "comic-read-result.json";
    internal const string LogFileName =
        "comic-read.log";
    private const string FixtureFileName =
        "TraceFold-CBZ-Order-1-2-10.cbz";
    private const long FixtureBytes = 39051;
    internal const string FixtureSha256 =
        "1B09263173078DACB4EBAC453C6EB1E70EE150112D3DAF797731D98FA02B00FD";
    private const string FirstPage = "page1.png";
    private const long FirstPageBytes = 11586;
    private const string FirstPageSha256 =
        "1EB0F69340E4A47139A4DDFC96CF46F41E71C74238D32B676025EC3FEDFCC446";
    private const int PageWidth = 540;
    private const int PageHeight = 810;
    private const int StabilityAttempts = 3;
    private static readonly TimeSpan StabilityDelay =
        TimeSpan.FromSeconds(2.2);
    private static readonly FixedPage[] FixedPages =
    [
        new(0, "page10.png", 17045, 15200, 1012167060u),
        new(1, "page2.png", 15440, 13612, 1967753710u),
        new(2, "page1.png", 11586, 9933, 1700915351u)
    ];

    internal static ValueTask<OwnedLegacyComicReadOutcome>
        ValidateAsync(
            OwnedLegacyComicReadRequest request,
            string token,
            CancellationToken cancellationToken) =>
        OwnedLegacyStorageValidator.ValidateComicReadAsync(
            request,
            token,
            cancellationToken);

    internal static async Task ExecuteAsync(
        IHost host,
        OwnedLegacyComicReadCapture capture,
        string fixtureSourcePath,
        string canonicalInbox,
        string canonicalWork,
        string canonicalLibrary,
        string databaseLibraryDirectory,
        IRootIdentityProbe probe,
        ICollection<OwnedLegacyStorageValidationCleanupFailure>
            cleanupFailures,
        Action<string> writeLog,
        CancellationToken cancellationToken)
    {
        capture.FixtureSourcePath = fixtureSourcePath;
        capture.FixtureSourceBytes =
            new FileInfo(fixtureSourcePath).Length;
        capture.FixtureSourceSha256 =
            ComputeSha256(fixtureSourcePath);
        if (capture.FixtureSourceBytes != FixtureBytes
            || !StringComparer.Ordinal.Equals(
                capture.FixtureSourceSha256,
                FixtureSha256))
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_fixture_identity_mismatch");
        }

        string staging = Path.Combine(
            canonicalWork,
            ".comic-read-fixture-copying");
        string target = Path.Combine(
            canonicalInbox,
            FixtureFileName);
        File.Copy(
            fixtureSourcePath,
            staging,
            overwrite: false);
        File.SetLastWriteTimeUtc(
            staging,
            File.GetLastWriteTimeUtc(fixtureSourcePath));
        if (!StringComparer.Ordinal.Equals(
                ComputeSha256(staging),
                FixtureSha256))
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_inbox_copy_mismatch");
        }
        File.Move(staging, target, overwrite: false);

        IInboxScanner scanner =
            host.Services.GetRequiredService<IInboxScanner>();
        IInboxQueryService inbox =
            host.Services.GetRequiredService<IInboxQueryService>();
        IIngestService ingest =
            host.Services.GetRequiredService<IIngestService>();

        ScanResult first = await scanner.ScanAsync(
            ScanTrigger.Manual,
            cancellationToken);
        RequireCompleted(
            first,
            "owned.comic_initial_scan_failed");
        capture.InitialScanOutcome = first.Outcome.ToString();
        capture.InitialObservedFiles = first.ObservedFiles;
        capture.InitialCreatedItems = first.CreatedItems;

        InboxCardDto? card = null;
        ScanResult? stable = null;
        for (int attempt = 1;
             attempt <= StabilityAttempts;
             attempt++)
        {
            await Task.Delay(
                StabilityDelay,
                cancellationToken);
            stable = await scanner.ScanAsync(
                ScanTrigger.StabilityCheck,
                cancellationToken);
            RequireCompleted(
                stable,
                "owned.comic_stability_scan_failed");
            IReadOnlyList<InboxCardDto> cards =
                await inbox.SearchAsync(
                    new InboxQuery(
                        FixtureFileName,
                        State: null),
                    cancellationToken);
            if (cards.Count > 1)
            {
                throw new OwnedLegacyComicReadException(
                    "owned.comic_fixture_card_not_unique");
            }
            card = cards.Count == 1 ? cards[0] : null;
            if (card?.State == InboxItemState.ReadyToTag)
            {
                break;
            }
        }
        capture.StabilityScanOutcome =
            stable?.Outcome.ToString() ?? "NotRun";
        capture.StabilityObservedFiles =
            stable?.ObservedFiles ?? 0;
        capture.StabilityUpdatedItems =
            stable?.UpdatedItems ?? 0;
        capture.InboxState = card?.State.ToString();
        capture.InboxItemId = card?.Id;
        if (card is null
            || card.State != InboxItemState.ReadyToTag
            || !card.ActualFilename.Equals(
                FixtureFileName,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_fixture_not_ready");
        }

        IngestResult ingested = await ingest.IngestAsync(
            card.Id,
            cancellationToken);
        capture.OperationId = ingested.OperationId;
        capture.AssetId = ingested.AssetId;
        if (ingested.Outcome != IngestOutcome.Completed
            || capture.OperationId is null
            || capture.AssetId is null)
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_ingest_"
                + ingested.Outcome.ToString().ToLowerInvariant());
        }

        IComicReadingServiceFactory? factory = null;
        ComicReadSession? session = null;
        ComicPageContent? page = null;
        Exception? primary = null;
        try
        {
            factory = host.Services.GetRequiredService<
                IComicReadingServiceFactory>();
            ComicReadingService reading =
                await factory.CreateAsync(cancellationToken);
            ComicVolumeState state =
                await reading.LoadAsync(
                    capture.AssetId.Value,
                    cancellationToken)
                ?? throw new OwnedLegacyComicReadException(
                    "owned.comic_volume_not_found");
            RequireVolume(
                state,
                reading.Binding.LibraryRoot,
                canonicalLibrary);
            capture.SourceVersionId =
                state.SourceVersionId;
            Guid[] sourceIds =
                state.SourceManifest.Pages
                    .Select(value => value.PageId)
                    .ToArray();
            Guid[] naturalIds =
                state.SourceManifest.NaturalPageIds.ToArray();
            Guid[] displayIds =
                state.DisplayPageIds.ToArray();
            Guid expectedPage10 = ComicPageIdentity.Create(
                FixtureSha256, 0, "page10.png");
            Guid expectedPage2 = ComicPageIdentity.Create(
                FixtureSha256, 1, "page2.png");
            Guid expectedPage1 = ComicPageIdentity.Create(
                FixtureSha256, 2, FirstPage);
            Guid[] expectedSourceIds =
                [expectedPage10, expectedPage2, expectedPage1];
            Guid[] expectedNaturalIds =
                [expectedPage1, expectedPage2, expectedPage10];
            if (sourceIds.Length != expectedSourceIds.Length
                || naturalIds.Length
                    != expectedNaturalIds.Length
                || displayIds.Length
                    != expectedNaturalIds.Length
                || !sourceIds.SequenceEqual(expectedSourceIds)
                || !naturalIds.SequenceEqual(expectedNaturalIds)
                || !displayIds.SequenceEqual(expectedNaturalIds))
            {
                throw new OwnedLegacyComicReadException(
                    "owned.comic_page_order_mismatch");
            }
            capture.SourcePageIds =
                Array.AsReadOnly(sourceIds);
            capture.NaturalPageIds =
                Array.AsReadOnly(naturalIds);
            capture.DisplayPageIds =
                Array.AsReadOnly(displayIds);
            capture.ReaderLibraryRoot =
                reading.Binding.LibraryRoot;
            capture.LibraryPhysicalIdentityMatched =
                !OwnedLegacyStorageValidator.SamePath(
                    databaseLibraryDirectory,
                    capture.ReaderLibraryRoot)
                && SameDirectoryIdentity(
                    probe,
                    databaseLibraryDirectory,
                    capture.ReaderLibraryRoot);
            if (!capture.LibraryPhysicalIdentityMatched)
            {
                throw new OwnedLegacyComicReadException(
                    "owned.comic_library_alias_mismatch");
            }

            session = await reading.OpenAsync(
                capture.AssetId.Value,
                cancellationToken);
            capture.ReadSessionReleased = false;
            Guid pageId = naturalIds[0];
            ComicContentPage manifest =
                session.Volume.SourceManifest.Pages
                    .Single(value => value.PageId == pageId);
            if (manifest.Zip is not ComicZipEntryDetails zip
                || zip.EntryIndex != 2
                || !StringComparer.Ordinal.Equals(
                    manifest.RelativePath,
                    FirstPage)
                || manifest.Format != ComicImageFormat.Png
                || manifest.ContentLength != FirstPageBytes
                || manifest.Width != PageWidth
                || manifest.Height != PageHeight)
            {
                throw new OwnedLegacyComicReadException(
                    "owned.comic_page_manifest_mismatch");
            }

            page = await session.Pages.OpenPageAsync(
                pageId,
                cancellationToken);
            capture.PageReleased = false;
            byte[] encoded = await ReadToEofAsync(
                page.Content,
                cancellationToken);
            string encodedSha = Convert.ToHexString(
                SHA256.HashData(encoded));
            if (encoded.LongLength != FirstPageBytes
                || !StringComparer.Ordinal.Equals(
                    encodedSha,
                    FirstPageSha256)
                || page.Format != ComicImageFormat.Png
                || page.Width != PageWidth
                || page.Height != PageHeight)
            {
                throw new OwnedLegacyComicReadException(
                    "owned.comic_page_content_mismatch");
            }
            capture.OpenedPageId = pageId;
            capture.OpenedPageEntryName = manifest.RelativePath;
            capture.OpenedPageFormat = page.Format.ToString();
            capture.OpenedPageWidth = page.Width;
            capture.OpenedPageHeight = page.Height;
            capture.OpenedPageBytes = encoded.LongLength;
            capture.OpenedPageSha256 = encodedSha;
            writeLog(
                "reader=loaded;pages=3;opened="
                + pageId.ToString("N")
                + ";bytes=" + encoded.LongLength
                + ";sha256=" + encodedSha);
        }
        catch (Exception exception)
        {
            primary = exception;
        }

        if (page is not null)
        {
            if (await CaptureAsync(
                    "page-content-dispose",
                    page.DisposeAsync,
                    cleanupFailures))
                capture.PageReleased = true;
        }
        if (session is not null)
        {
            if (await CaptureAsync(
                    "read-session-dispose",
                    session.DisposeAsync,
                    cleanupFailures))
                capture.ReadSessionReleased = true;
        }
        if (factory is IAsyncDisposable disposable)
        {
            if (await CaptureAsync(
                    "reader-factory-dispose",
                    disposable.DisposeAsync,
                    cleanupFailures))
            {
                capture.ReaderFactoryReleased = true;
            }
        }
        else if (factory is not null)
        {
            cleanupFailures.Add(new(
                "reader-factory-dispose",
                "owned.comic_provider_not_async_disposable",
                "OwnedLegacyComicReadException",
                new OwnedLegacyComicReadException(
                    "owned.comic_provider_not_async_disposable")
                    .HResult));
        }
        if (primary is null
            && capture.PageReleased
            && capture.ReadSessionReleased
            && capture.ReaderFactoryReleased)
        {
            capture.ShutdownAdmissionAttempted = true;
            SoftwareLaunchAdmissionSealObservation? observation = null;
            try
            {
                ISoftwareLaunchAdmissionGate admission =
                    host.Services.GetRequiredService<
                        ISoftwareLaunchAdmissionGate>();
                observation = await admission.SealForShutdownAsync(
                    CancellationToken.None);
                capture.ShutdownAdmissionState =
                    observation.State.ToString();
                capture.ShutdownLedgerState =
                    observation.Ledger.State.ToString();
                capture.ShutdownAdmissionErrorCode =
                    observation.ErrorCode;
                capture.ShutdownBlockerCount =
                    observation.Ledger.Blockers.Count;
                bool admissionReady = observation.IsReady
                    && observation.Ledger.State
                        == SoftwareLaunchLedgerActivityState.Clear
                    && observation.Ledger.Blockers.Count == 0
                    && observation.ErrorCode is null;
                capture.HostReleaseAllowed = admissionReady;
                if (!admissionReady)
                {
                    bool blocked =
                        observation.State
                            == SoftwareLaunchAdmissionState.Blocked
                        || observation.Ledger.State
                            == SoftwareLaunchLedgerActivityState.Blocked;
                    primary = new OwnedLegacyComicReadException(
                        blocked
                            ? "owned.comic_launch_admission_blocked"
                            : "owned.comic_launch_admission_unknown");
                }
            }
            catch (Exception exception)
            {
                primary = exception;
                capture.HostReleaseAllowed = false;
                if (exception
                    is SoftwareLaunchAdmissionException admission)
                {
                    observation = admission.Observation;
                    capture.ShutdownAdmissionState =
                        observation?.State.ToString() ?? "Unknown";
                    capture.ShutdownLedgerState =
                        observation?.Ledger.State.ToString()
                        ?? "Unknown";
                    capture.ShutdownAdmissionErrorCode =
                        observation?.ErrorCode ?? StableCode(admission);
                    capture.ShutdownBlockerCount =
                        observation?.Ledger.Blockers.Count ?? 0;
                }
                else
                {
                    capture.ShutdownAdmissionState = "Unknown";
                    capture.ShutdownLedgerState = "Unknown";
                    capture.ShutdownAdmissionErrorCode =
                        StableCode(exception);
                }
            }
        }
        if (primary is not null)
            ExceptionDispatchInfo.Capture(primary).Throw();
    }

    internal static string ResolveFixturePath(string workspace)
    {
        string candidate = Path.Combine(
            workspace,
            "artifacts",
            "candidates",
            "TraceFold-CBZ-Order-Manual-20261101-03",
            "fixture",
            FixtureFileName);
        if (!File.Exists(candidate))
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_fixture_missing");
        }
        if (new FileInfo(candidate).Length != FixtureBytes
            || !StringComparer.Ordinal.Equals(
                ComputeSha256(candidate),
                FixtureSha256))
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_fixture_identity_mismatch");
        }
        return Path.GetFullPath(candidate);
    }

    internal static string StableCode(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            OwnedLegacyComicReadException comic => comic.Code,
            ComicException comic => comic.Code,
            SoftwareLaunchAdmissionException admission =>
                admission.Code switch
                {
                    SoftwareLaunchAdmissionErrorCode.InvalidRequest =>
                        "owned.comic_launch_admission_invalid_request",
                    SoftwareLaunchAdmissionErrorCode.Rejected =>
                        "owned.comic_launch_admission_rejected",
                    SoftwareLaunchAdmissionErrorCode.AlreadySealed =>
                        "owned.comic_launch_admission_already_sealed",
                    SoftwareLaunchAdmissionErrorCode.DuplicateLaunch =>
                        "owned.comic_launch_admission_duplicate_launch",
                    SoftwareLaunchAdmissionErrorCode.LedgerBlocked =>
                        "owned.comic_launch_admission_ledger_blocked",
                    SoftwareLaunchAdmissionErrorCode.LedgerUnknown =>
                        "owned.comic_launch_admission_ledger_unknown",
                    _ => "owned.comic_launch_admission_unknown"
                },
            OwnedLegacyStorageValidationException storage =>
                storage.Code,
            SpaceClaimException claim => claim.Code,
            LegacyStartupException startup => startup.Code,
            UnauthorizedAccessException =>
                "owned.comic_access_denied",
            OperationCanceledException =>
                "owned.comic_cancelled",
            IOException => "owned.comic_io_failed",
            _ => "owned.comic_failed"
        };
    }

    internal static bool IsComplete(
        OwnedLegacyComicReadCapture capture) =>
        capture.InboxItemId is not null
        && capture.OperationId is not null
        && capture.AssetId is not null
        && capture.SourceVersionId is not null
        && capture.SourcePageIds.Count == 3
        && capture.NaturalPageIds.Count == 3
        && capture.DisplayPageIds.Count == 3
        && capture.OpenedPageId is not null
        && capture.OpenedPageBytes
            == FirstPageBytes
        && StringComparer.Ordinal.Equals(
            capture.OpenedPageSha256,
            FirstPageSha256)
        && capture.LibraryPhysicalIdentityMatched
        && capture.PageReleased
        && capture.ReadSessionReleased
        && capture.ReaderFactoryReleased
        && !capture.HostStarted
        && !capture.WorkerStarted
        && capture.HostDisposed
        && capture.ShutdownAdmissionAttempted
        && StringComparer.Ordinal.Equals(
            capture.ShutdownAdmissionState,
            "Ready")
        && StringComparer.Ordinal.Equals(
            capture.ShutdownLedgerState,
            "Clear")
        && capture.ShutdownAdmissionErrorCode is null
        && capture.ShutdownBlockerCount == 0
        && capture.HostReleaseAllowed;

    private static void RequireVolume(
        ComicVolumeState state,
        string readerLibrary,
        string canonicalLibrary)
    {
        if (state.Status != ComicVolumeStatus.Active
            || state.SourceManifest.Pages.Count
                != FixedPages.Length
            || !StringComparer.Ordinal.Equals(
                state.SourceManifest.SourceSha256,
                FixtureSha256)
            || !OwnedLegacyStorageValidator.SamePath(
                readerLibrary,
                canonicalLibrary))
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_volume_contract_mismatch");
        }
        for (int index = 0;
             index < FixedPages.Length;
             index++)
        {
            ComicContentPage actual =
                state.SourceManifest.Pages[index];
            FixedPage expected = FixedPages[index];
            if (actual.Zip is not ComicZipEntryDetails zip
                || zip.EntryIndex != expected.EntryIndex
                || !StringComparer.Ordinal.Equals(
                    actual.RelativePath,
                    expected.EntryName)
                || actual.Format != ComicImageFormat.Png
                || actual.ContentLength != expected.Length
                || zip.CompressedLength
                    != expected.CompressedLength
                || zip.Crc32 != expected.Crc32
                || actual.Width != PageWidth
                || actual.Height != PageHeight)
            {
                throw new OwnedLegacyComicReadException(
                    "owned.comic_fixture_pages_mismatch");
            }
        }
    }

    internal static bool SameDirectoryIdentity(
        IRootIdentityProbe probe,
        string left,
        string right)
    {
        using RootIdentityProbeResult first = probe.Probe(left);
        using RootIdentityProbeResult second = probe.Probe(right);
        return first.State
                == RootIdentityProbeState.VerifiedExistingDirectory
            && second.State
                == RootIdentityProbeState.VerifiedExistingDirectory
            && first.Handle is
                { Snapshot.AncestryVerified: true } firstHandle
            && second.Handle is
                { Snapshot.AncestryVerified: true } secondHandle
            && firstHandle.Snapshot.Identity
                == secondHandle.Snapshot.Identity;
    }

    internal static RootIdentity RequireSameDirectory(
        IRootIdentityProbe probe,
        string dosPath,
        string canonicalPath,
        string errorCode)
    {
        using RootIdentityProbeResult dos = probe.Probe(dosPath);
        using RootIdentityProbeResult canonical =
            probe.Probe(canonicalPath);
        if (dos.State
                != RootIdentityProbeState.VerifiedExistingDirectory
            || canonical.State
                != RootIdentityProbeState.VerifiedExistingDirectory
            || dos.Handle is not
                { Snapshot.AncestryVerified: true } dosHandle
            || canonical.Handle is not
                { Snapshot.AncestryVerified: true } canonicalHandle
            || !OwnedLegacyStorageValidator.SamePath(
                canonicalHandle.Snapshot.CanonicalPath,
                canonicalPath)
            || dosHandle.Snapshot.Identity
                != canonicalHandle.Snapshot.Identity)
        {
            throw new OwnedLegacyComicReadException(errorCode);
        }
        return dosHandle.Snapshot.Identity;
    }

    internal static string FindWorkspace()
    {
        for (DirectoryInfo? directory =
                 new(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            try
            {
                _ = File.GetAttributes(
                    Path.Combine(directory.FullName, ".git"));
                return directory.FullName;
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
        throw new OwnedLegacyComicReadException(
            "owned.comic_workspace_required");
    }

    private static async Task<bool> CaptureAsync(
        string stage,
        Func<ValueTask> action,
        ICollection<OwnedLegacyStorageValidationCleanupFailure>
            cleanupFailures)
    {
        try
        {
            await action();
            return true;
        }
        catch (Exception exception)
        {
            cleanupFailures.Add(new(
                stage,
                StableCode(exception),
                exception.GetType().FullName ?? "Unknown",
                exception.HResult));
            return false;
        }
    }

    private static async Task<byte[]> ReadToEofAsync(
        Stream input,
        CancellationToken cancellationToken)
    {
        if (input.Length is < 0 or > int.MaxValue)
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_page_size_invalid");
        }
        using var output =
            new MemoryStream(checked((int)input.Length));
        await input.CopyToAsync(
            output,
            81920,
            cancellationToken);
        byte[] bytes = output.ToArray();
        byte[] overflow = new byte[1];
        if (await input.ReadAsync(
                overflow,
                cancellationToken) != 0)
        {
            throw new OwnedLegacyComicReadException(
                "owned.comic_page_eof_mismatch");
        }
        return bytes;
    }

    private static void RequireCompleted(
        ScanResult result,
        string code)
    {
        if (result.Outcome != ScanOutcome.Completed)
            throw new OwnedLegacyComicReadException(code);
    }

    private static string ComputeSha256(string path)
    {
        using FileStream input = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        return Convert.ToHexString(
            SHA256.HashData(input));
    }

    private sealed record FixedPage(
        int EntryIndex,
        string EntryName,
        long Length,
        long CompressedLength,
        uint Crc32);
}
