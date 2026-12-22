using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Reading;

public sealed class EBookReaderService(
    ILibraryQueryService library,
    IMediaPreviewResolver previewResolver,
    ILibraryPathIdentityComparer pathIdentityComparer,
    IEBookReaderFileVerifier fileVerifier,
    IEBookReaderBookmarkStore? bookmarkStore = null,
    IEBookReaderProgressStore? progressStore = null)
    : IEBookReaderService,
      IEBookReaderBookmarkSelectionPreviewService
{
    private readonly SemaphoreSlim _openGate = new(1, 1);
    private readonly object _sessionOwner = new();
    private readonly IEBookReaderBookmarkStore _bookmarkStore =
        bookmarkStore ?? EmptyEBookReaderBookmarkStore.Instance;
    private readonly IEBookReaderProgressStore _progressStore =
        progressStore ?? EmptyEBookReaderProgressStore.Instance;
    private IPreviewReadLease? _pendingCleanup;
    private EBookReaderSession? _pendingPreviewCleanup;

    private static ReadOnlySpan<byte> PdfHeader => "%PDF-"u8;

    public async Task<EBookReaderSession> OpenAsync(
        EBookReaderOpenRequest request,
        CancellationToken cancellationToken)
    {
        ValidateOpenRequest(request);

        await _openGate.WaitAsync(cancellationToken);
        try
        {
            return await OpenUnderGateAsync(
                request,
                cancellationToken);
        }
        finally
        {
            _openGate.Release();
        }
    }

    public async Task<EBookReaderChapterText> ReadChapterTextAsync(
        EBookReaderSession session,
        int spineIndex0,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        EnsureOwned(session);
        if (session.Document.Format != EBookFormat.Epub)
        {
            throw new EBookReaderException(
                "ebook.reader.chapter_requires_epub");
        }
        if ((uint)spineIndex0 >= (uint)session.SpineItems.Count)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_chapter");
        }

        EBookReaderSpineItem spineItem =
            session.SpineItems[spineIndex0];
        EBookReaderChapterText result = await Task.Run(
            () => EpubChapterTextExtractor.Extract(
                session.Content,
                spineItem,
                session.SpineItems.Count,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOwned(session);
        return result;
    }

    public async Task<EBookReaderTextSearchResult> SearchEpubTextAsync(
        EBookReaderSession session,
        string query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(query);
        EnsureOwned(session);
        if (session.Document.Format != EBookFormat.Epub)
        {
            throw new EBookReaderException(
                "ebook.reader.search_requires_epub");
        }
        if (string.IsNullOrWhiteSpace(query)
            || query.Length > EBookReaderLimits.MaximumSearchQueryCharacters)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_search_query");
        }

        EBookReaderTextSearchResult result = await Task.Run(
            () => SearchEpubTextCore(
                session,
                query,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOwned(session);
        return result;
    }

    public async Task<IReadOnlyList<EBookReaderBookmark>> ListBookmarksAsync(
        EBookReaderSession session,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        EnsureOwned(session);
        EBookReaderDocument document = session.Document;
        IReadOnlyList<EBookReaderBookmark> bookmarks =
            await _bookmarkStore.ListAsync(
                document.AssetId,
                document.Length,
                document.Sha256,
                document.Format,
                cancellationToken);
        EnsureOwned(session);
        return bookmarks;
    }

    public async Task<EBookReaderBookmarkSelectionPreview>
        ReadSelectionPreviewAsync(
        EBookReaderBookmarkSearchHit expected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        EBookReaderBookmark expectedBookmark = expected.Bookmark;
        EBookReaderBookmarkSelection? expectedSelection =
            expectedBookmark.Selection;
        if (expected.AssetId == Guid.Empty
            || expected.Format != EBookFormat.Epub
            || expectedBookmark.Id == Guid.Empty
            || expectedBookmark.PositionCount <= 0
            || expectedBookmark.PositionIndex0 < 0
            || expectedBookmark.PositionIndex0
                >= expectedBookmark.PositionCount
            || !EBookReaderBookmarkSelectionRules.IsValidStored(
                expectedSelection))
        {
            throw new EBookReaderException(
                "ebook.bookmark_preview.invalid");
        }

        LibraryAssetDetailsDto? details = await library.GetDetailsAsync(
            expected.AssetId,
            cancellationToken);
        if (details is null || details.Card.Id != expected.AssetId)
        {
            throw new EBookReaderException(
                "ebook.bookmark_preview.unavailable");
        }

        LibraryAssetDto card = details.Card;
        if (card.LifecycleState is not (
                null or LibraryLifecycleState.Active)
            || card.MediaKind != Intake.MediaKind.EBook
            || card.EntryKind != LibraryAssetEntryKind.File
            || card.StorageRoot != LibraryStorageRoot.Library
            || details.Metadata.Owner
                != new MetadataOwner(
                    MetadataOwnerKind.MediaAsset,
                    expected.AssetId)
            || card.MetadataVersion != details.Metadata.Version
            || string.IsNullOrWhiteSpace(card.ActualFilename)
            || !Path.GetExtension(card.ActualFilename).Equals(
                EBookReaderLimits.RequiredExtension(EBookFormat.Epub),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new EBookReaderException(
                "ebook.bookmark_preview.unavailable");
        }
        if (details.Size != expected.SourceLength
            || !StringComparer.OrdinalIgnoreCase.Equals(
                details.Sha256,
                expected.SourceSha256))
        {
            throw new EBookReaderException(
                "ebook.bookmark_preview.stale");
        }

        await _openGate.WaitAsync(cancellationToken);
        try
        {
            EBookReaderSession? session = null;
            bool releaseAttempted = false;
            try
            {
                var request = new EBookReaderOpenRequest(
                    expected.AssetId,
                    EBookFormat.Epub,
                    card.MetadataVersion);
                ValidateOpenRequest(request);
                session = await OpenUnderGateAsync(
                    request,
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (session.Document.AssetId != expected.AssetId
                    || session.Document.Format != EBookFormat.Epub
                    || session.Document.Length != expected.SourceLength
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        session.Document.Sha256,
                        expected.SourceSha256))
                {
                    throw new EBookReaderException(
                        "ebook.bookmark_preview.stale");
                }

                EBookReaderBookmark before =
                    await FindPreviewBookmarkAsync(
                        session,
                        expectedBookmark,
                        cancellationToken);
                EBookReaderChapterText chapter =
                    await ReadChapterTextAsync(
                        session,
                        before.PositionIndex0,
                        cancellationToken);
                EBookReaderBookmark after =
                    await FindPreviewBookmarkAsync(
                        session,
                        before,
                        cancellationToken);
                session.EnsureActive();
                if (chapter.Status
                        != EBookReaderChapterStatus.Readable
                    || !chapter.HasReadableText
                    || chapter.SpineIndex0 != after.PositionIndex0
                    || after.PositionCount
                        != session.SpineItems.Count
                    || !EBookReaderBookmarkSelectionRules.Matches(
                        chapter.Text,
                        after.Selection!))
                {
                    throw new EBookReaderException(
                        "ebook.bookmark_preview.unavailable");
                }

                EBookReaderBookmarkSelection selection =
                    after.Selection!;
                string selectedText = chapter.Text.Substring(
                    selection.Start0,
                    selection.Length);
                EBookReaderBookmarkSelectionPreview result;
                if (selectedText.Length
                    <= EBookReaderLimits
                        .MaximumBookmarkSelectionPreviewCharacters)
                {
                    result =
                        new EBookReaderBookmarkSelectionPreview(
                            selectedText,
                            IsTruncated: false);
                }
                else
                {
                    int contentLength =
                        EBookReaderLimits
                            .MaximumBookmarkSelectionPreviewCharacters
                        - 1;
                    if (contentLength > 0
                        && char.IsHighSurrogate(
                            selectedText[contentLength - 1]))
                    {
                        contentLength -= 1;
                    }
                    result =
                        new EBookReaderBookmarkSelectionPreview(
                            selectedText[..contentLength]
                                + "\u2026",
                            IsTruncated: true);
                }

                releaseAttempted = true;
                await ReleasePreviewSessionAsync(session);
                session = null;
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }
            catch (Exception primary)
            {
                if (session is not null && !releaseAttempted)
                {
                    try
                    {
                        await session.DisposeAsync();
                    }
                    catch (Exception cleanupFailure)
                    {
                        _pendingPreviewCleanup = session;
                        throw new EBookReaderException(
                            "ebook.reader.close_unknown",
                            new AggregateException(
                                primary,
                                cleanupFailure));
                    }
                }
                throw;
            }
        }
        finally
        {
            _openGate.Release();
        }
    }

    public Task<EBookReaderBookmarkAddResult> AddBookmarkAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        string label,
        CancellationToken cancellationToken) =>
        AddBookmarkCoreAsync(
            session,
            positionIndex0,
            positionCount,
            label,
            selection: null,
            cancellationToken);

    public Task<EBookReaderBookmarkAddResult> AddSelectionBookmarkAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        string label,
        string chapterText,
        int selectionStart0,
        int selectionLength,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        EnsureOwned(session);
        if (session.Document.Format != EBookFormat.Epub
            || !EBookReaderBookmarkSelectionRules.TryCreate(
                chapterText,
                selectionStart0,
                selectionLength,
                out EBookReaderBookmarkSelection? selection))
        {
            return Task.FromResult(
                new EBookReaderBookmarkAddResult(
                    EBookReaderBookmarkAddStatus.Unavailable,
                    null));
        }

        return AddBookmarkCoreAsync(
            session,
            positionIndex0,
            positionCount,
            label,
            selection,
            cancellationToken);
    }

    private async Task<EBookReaderBookmarkAddResult> AddBookmarkCoreAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        string label,
        EBookReaderBookmarkSelection? selection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        EnsureOwned(session);
        string normalizedLabel = label?.Trim() ?? string.Empty;
        if (positionIndex0 < 0
            || positionCount <= 0
            || positionIndex0 >= positionCount
            || (session.Document.Format == EBookFormat.Epub
                && positionCount != session.SpineItems.Count)
            || (selection is not null
                && (session.Document.Format != EBookFormat.Epub
                    || !EBookReaderBookmarkSelectionRules.IsValidStored(
                        selection)))
            || normalizedLabel.Length == 0
            || normalizedLabel.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters)
        {
            return new EBookReaderBookmarkAddResult(
                EBookReaderBookmarkAddStatus.Unavailable,
                null);
        }

        EBookReaderBookmarkAddResult result = selection is null
            ? await _bookmarkStore.AddAsync(
                session.Document.AssetId,
                session.Document.Length,
                session.Document.Sha256,
                session.Document.Format,
                positionIndex0,
                positionCount,
                normalizedLabel,
                cancellationToken)
            : await _bookmarkStore.AddSelectionAsync(
                session.Document.AssetId,
                session.Document.Length,
                session.Document.Sha256,
                session.Document.Format,
                positionIndex0,
                positionCount,
                normalizedLabel,
                selection,
                cancellationToken);
        EnsureOwned(session);
        return result;
    }

    public async Task<EBookReaderBookmarkRenameResult>
        RenameBookmarkAsync(
            EBookReaderSession session,
            EBookReaderBookmark selected,
            string label,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(selected);
        EnsureOwned(session);
        string normalizedLabel = label?.Trim() ?? string.Empty;
        if (selected.Id == Guid.Empty
            || selected.PositionCount <= 0
            || selected.PositionIndex0 < 0
            || selected.PositionIndex0 >= selected.PositionCount
            || selected.Label.Length == 0
            || selected.Label.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters
            || (selected.Selection is not null
                && (session.Document.Format != EBookFormat.Epub
                    || !EBookReaderBookmarkSelectionRules.IsValidStored(
                        selected.Selection)))
            || normalizedLabel.Length == 0
            || normalizedLabel.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters)
        {
            return new EBookReaderBookmarkRenameResult(
                EBookReaderBookmarkRenameStatus.Unavailable,
                null);
        }

        EBookReaderBookmarkRenameResult result =
            await _bookmarkStore.RenameWithSelectionAsync(
                session.Document.AssetId,
                session.Document.Length,
                session.Document.Sha256,
                session.Document.Format,
                selected.Id,
                selected.PositionIndex0,
                selected.PositionCount,
                selected.Selection,
                selected.Label,
                normalizedLabel,
                cancellationToken);
        EnsureOwned(session);
        return result;
    }

    public async Task<EBookReaderBookmarkDeleteResult> DeleteBookmarkAsync(
        EBookReaderSession session,
        EBookReaderBookmark selected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(selected);
        EnsureOwned(session);
        if (selected.Id == Guid.Empty
            || selected.PositionCount <= 0
            || selected.PositionIndex0 < 0
            || selected.PositionIndex0 >= selected.PositionCount
            || selected.Label.Length == 0
            || selected.Label.Length
                > EBookReaderLimits.MaximumBookmarkLabelCharacters
            || (selected.Selection is not null
                && (session.Document.Format != EBookFormat.Epub
                    || !EBookReaderBookmarkSelectionRules.IsValidStored(
                        selected.Selection))))
        {
            return new EBookReaderBookmarkDeleteResult(
                EBookReaderBookmarkDeleteStatus.Unavailable);
        }

        EBookReaderBookmarkDeleteResult result =
            await _bookmarkStore.DeleteWithSelectionAsync(
            session.Document.AssetId,
            session.Document.Length,
            session.Document.Sha256,
            session.Document.Format,
            selected.Id,
            selected.PositionIndex0,
            selected.PositionCount,
            selected.Selection,
            selected.Label,
            cancellationToken);
        EnsureOwned(session);
        return result;
    }

    public async Task<EBookReaderProgress?> GetProgressAsync(
        EBookReaderSession session,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        EnsureOwned(session);
        EBookReaderProgress? progress = await _progressStore.GetAsync(
            session.Document.AssetId,
            session.Document.Length,
            session.Document.Sha256,
            session.Document.Format,
            cancellationToken);
        EnsureOwned(session);
        return progress;
    }

    public async Task<EBookReaderProgressSaveResult> SaveProgressAsync(
        EBookReaderSession session,
        int positionIndex0,
        int positionCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        EnsureOwned(session);
        if (positionIndex0 < 0
            || positionCount <= 0
            || positionIndex0 >= positionCount)
        {
            return new EBookReaderProgressSaveResult(
                EBookReaderProgressSaveStatus.Unavailable,
                null);
        }

        EBookReaderProgressSaveResult result =
            await _progressStore.SaveAsync(
                session.Document.AssetId,
                session.Document.Length,
                session.Document.Sha256,
                session.Document.Format,
                positionIndex0,
                positionCount,
                cancellationToken);
        EnsureOwned(session);
        return result;
    }

    private async Task<EBookReaderBookmark> FindPreviewBookmarkAsync(
        EBookReaderSession session,
        EBookReaderBookmark expected,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<EBookReaderBookmark> bookmarks =
            await ListBookmarksAsync(session, cancellationToken);
        EBookReaderBookmark? match = null;
        foreach (EBookReaderBookmark bookmark in bookmarks)
        {
            if (bookmark.Id != expected.Id)
                continue;
            if (match is not null)
            {
                throw new EBookReaderException(
                    "ebook.bookmark_preview.stale");
            }
            match = bookmark;
        }
        if (match is null
            || match.PositionIndex0 != expected.PositionIndex0
            || match.PositionCount != expected.PositionCount
            || !StringComparer.Ordinal.Equals(
                match.Label,
                expected.Label)
            || !SelectionEquals(
                match.Selection,
                expected.Selection))
        {
            throw new EBookReaderException(
                "ebook.bookmark_preview.stale");
        }
        return match;
    }

    private static bool SelectionEquals(
        EBookReaderBookmarkSelection? left,
        EBookReaderBookmarkSelection? right) =>
        left is null
            ? right is null
            : right is not null
                && left.Start0 == right.Start0
                && left.Length == right.Length
                && StringComparer.Ordinal.Equals(
                    left.Digest,
                    right.Digest);

    private void EnsureOwned(EBookReaderSession session)
    {
        session.EnsureActive();
        session.EnsureOwnedBy(_sessionOwner);
    }

    public async ValueTask RetryRetainedCleanupAsync(
        CancellationToken cancellationToken)
    {
        await _openGate.WaitAsync(cancellationToken);
        try
        {
            await RetryPendingCleanupAsync();
        }
        finally
        {
            _openGate.Release();
        }
    }

    private static void ValidateOpenRequest(
        EBookReaderOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AssetId == Guid.Empty
            || request.ExpectedMetadataVersion < 0
            || !Enum.IsDefined(request.Format))
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_request");
        }
    }

    private async Task<EBookReaderSession> OpenUnderGateAsync(
        EBookReaderOpenRequest request,
        CancellationToken cancellationToken)
    {
        await RetryPendingCleanupAsync();
        return await OpenBoundAsync(
            request,
            cancellationToken);
    }

    private async Task<EBookReaderSession> OpenBoundAsync(
        EBookReaderOpenRequest request,
        CancellationToken cancellationToken)
    {
        IPreviewReadLease? lease = null;
        OpenedBoundContent? opened = null;
        try
        {
            lease = await previewResolver.ResolveForEBookReaderAsync(
                new MetadataOwner(
                    MetadataOwnerKind.MediaAsset,
                    request.AssetId),
                cancellationToken);
            lease.EnsureActive();

            EBookReaderDocument before = await ReadCurrentDocumentAsync(
                request,
                lease,
                cancellationToken);
            string canonicalPath = await ResolveCanonicalBoundPathAsync(
                lease,
                cancellationToken);
            opened = await OpenBoundContentAsync(
                canonicalPath,
                before,
                cancellationToken);
            lease.EnsureActive();

            LibraryAssetDetailsDto? current =
                await library.GetDetailsAsync(
                    request.AssetId,
                    cancellationToken);
            EBookReaderDocument after = ValidateDetails(
                current,
                request,
                lease);
            if (before != after)
            {
                throw new EBookReaderException(
                    "ebook.reader.binding_changed");
            }
            string canonicalAfter =
                await ResolveCanonicalBoundPathAsync(
                    lease,
                    cancellationToken);
            if (!StringComparer.OrdinalIgnoreCase.Equals(
                    canonicalPath,
                    canonicalAfter))
            {
                throw new EBookReaderException(
                    "ebook.reader.binding_changed");
            }

            byte[] content = opened.Content;
            IReadOnlyList<EBookReaderSpineItem> spineItems =
                opened.SpineItems;
            EBookReaderTableOfContents tableOfContents =
                opened.TableOfContents;
            await opened.DisposeAsync();
            opened = null;
            lease.EnsureActive();

            var result = new EBookReaderSession(
                before,
                content,
                lease,
                _sessionOwner,
                spineItems,
                tableOfContents);
            lease = null;
            return result;
        }
        catch (Exception primary)
        {
            if (opened is not null)
            {
                try
                {
                    await opened.DisposeAsync();
                }
                catch (Exception cleanupFailure)
                {
                    primary = new AggregateException(
                        primary,
                        cleanupFailure);
                }
                opened = null;
            }

            if (lease is null)
            {
                ExceptionDispatchInfo.Capture(primary).Throw();
                throw;
            }

            try
            {
                await lease.DisposeAsync();
            }
            catch (Exception cleanupFailure)
            {
                _pendingCleanup = lease;
                throw new EBookReaderException(
                    "ebook.reader.close_unknown",
                    new AggregateException(primary, cleanupFailure));
            }

            ExceptionDispatchInfo.Capture(primary).Throw();
            throw;
        }
    }

    private async ValueTask ReleasePreviewSessionAsync(
        EBookReaderSession session)
    {
        try
        {
            await session.DisposeAsync();
        }
        catch (Exception cleanupFailure)
        {
            _pendingPreviewCleanup = session;
            throw new EBookReaderException(
                "ebook.reader.close_unknown",
                cleanupFailure);
        }
    }

    private async ValueTask RetryPendingCleanupAsync()
    {
        if (_pendingPreviewCleanup is { } pendingPreview)
        {
            try
            {
                await pendingPreview.DisposeAsync();
                _pendingPreviewCleanup = null;
            }
            catch (Exception cleanupFailure)
            {
                throw new EBookReaderException(
                    "ebook.reader.close_unknown",
                    cleanupFailure);
            }
        }

        if (_pendingCleanup is not IPreviewReadLease pendingLease)
            return;

        try
        {
            await pendingLease.DisposeAsync();
            _pendingCleanup = null;
        }
        catch (Exception cleanupFailure)
        {
            throw new EBookReaderException(
                "ebook.reader.close_unknown",
                cleanupFailure);
        }
    }

    private async Task<EBookReaderDocument> ReadCurrentDocumentAsync(
        EBookReaderOpenRequest request,
        IPreviewReadLease lease,
        CancellationToken cancellationToken)
    {
        LibraryAssetDetailsDto? details = await library.GetDetailsAsync(
            request.AssetId,
            cancellationToken);
        return ValidateDetails(details, request, lease);
    }

    private static EBookReaderDocument ValidateDetails(
        LibraryAssetDetailsDto? details,
        EBookReaderOpenRequest request,
        IPreviewReadLease lease)
    {
        if (details is null || details.Card.Id != request.AssetId)
            throw new EBookReaderException("ebook.reader.not_found");

        LibraryAssetDto card = details.Card;
        if (card.LifecycleState is not (
                null or LibraryLifecycleState.Active))
        {
            throw new EBookReaderException("ebook.reader.not_active");
        }
        if (card.MediaKind != Intake.MediaKind.EBook
            || card.EntryKind != LibraryAssetEntryKind.File
            || card.StorageRoot != LibraryStorageRoot.Library
            || details.Metadata.Owner
                != new MetadataOwner(
                    MetadataOwnerKind.MediaAsset,
                    request.AssetId))
        {
            throw new EBookReaderException(
                "ebook.reader.kind_mismatch");
        }
        if (string.IsNullOrWhiteSpace(card.ActualFilename)
            || !Path.GetExtension(card.ActualFilename).Equals(
                EBookReaderLimits.RequiredExtension(request.Format),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new EBookReaderException(
                "ebook.reader.format_mismatch");
        }
        if (card.MetadataVersion != request.ExpectedMetadataVersion
            || details.Metadata.Version != card.MetadataVersion)
        {
            throw new EBookReaderException(
                "ebook.reader.binding_changed");
        }

        ILibraryLifecycleReadUse readUse = lease.ReadUse;
        readUse.EnsureActive();
        if (string.IsNullOrWhiteSpace(card.RelativePath))
            throw new EBookReaderException(
                "ebook.reader.binding_changed");
        string relativePath = card.RelativePath;
        string normalizedRelativePath =
            NormalizeLibraryRelativePath(relativePath);
        string normalizedActualFilename =
            NormalizeLibraryRelativePath(
                card.ActualFilename);
        if (readUse.AssetId != request.AssetId
            || lease.Descriptor.AssetId != request.AssetId
            || !lease.Descriptor.Exists
            || !IsPlainDirectChildPath(relativePath)
            || !IsPlainDirectChildPath(card.ActualFilename)
            || !StringComparer.Ordinal.Equals(
                readUse.NormalizedRelativePath,
                normalizedRelativePath)
            || !StringComparer.Ordinal.Equals(
                lease.Descriptor.NormalizedRelativePath,
                normalizedRelativePath)
            || !StringComparer.Ordinal.Equals(
                normalizedActualFilename,
                normalizedRelativePath))
        {
            throw new EBookReaderException(
                "ebook.reader.binding_changed");
        }
        if (readUse.LibraryRoot is not
            {
                AncestryVerified: true
            })
        {
            throw new EBookReaderException(
                "ebook.reader.binding_changed");
        }

        Guid? spaceId =
            readUse.Scope.IdentityState == SpaceIdentityState.Assigned
                ? readUse.Scope.SpaceId.Value
                : null;
        if (spaceId == Guid.Empty)
            throw new EBookReaderException(
                "ebook.reader.binding_changed");

        return new EBookReaderDocument(
            card.Id,
            spaceId,
            card.MetadataVersion,
            card.ActualFilename,
            card.DisplayName,
            details.Size,
            details.Sha256,
            request.Format);
    }

    private async Task<string> ResolveCanonicalBoundPathAsync(
        IPreviewReadLease lease,
        CancellationToken cancellationToken)
    {
        ILibraryLifecycleReadUse readUse = lease.ReadUse;
        if (readUse.LibraryRoot is not
            {
                AncestryVerified: true
            } libraryRoot)
        {
            throw new EBookReaderException(
                "ebook.reader.binding_changed");
        }

        LibraryPathIdentityResult identity =
            await pathIdentityComparer.CompareDirectChildAsync(
                libraryRoot.CanonicalPath,
                lease.Descriptor.TrustedFullPath,
                cancellationToken);
        lease.EnsureActive();
        if (!identity.IsDirectChild
            || string.IsNullOrWhiteSpace(
                identity.CanonicalCandidatePath))
        {
            throw new EBookReaderException(
                "ebook.reader.binding_changed");
        }
        return identity.CanonicalCandidatePath;
    }

    private async Task<OpenedBoundContent> OpenBoundContentAsync(
        string canonicalPath,
        EBookReaderDocument document,
        CancellationToken cancellationToken)
    {
        if (document.Length <= 0
            || document.Length > EBookReaderLimits.MaximumDocumentBytes
            || document.Length > int.MaxValue)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_length");
        }

        FileStream stream;
        try
        {
            stream = new FileStream(
                canonicalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception error) when (
            error is FileNotFoundException
                or DirectoryNotFoundException)
        {
            throw new EBookReaderException(
                "ebook.reader.source_missing",
                error);
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException)
        {
            throw new EBookReaderException(
                "ebook.reader.source_unavailable",
                error);
        }

        try
        {
            EnsureExactFileHandle(
                stream,
                canonicalPath);
            if (stream.Length != document.Length)
            {
                throw new EBookReaderException(
                    "ebook.reader.source_changed");
            }

            byte[] content = GC.AllocateUninitializedArray<byte>(
                checked((int)document.Length));
            try
            {
                await stream.ReadExactlyAsync(
                    content,
                    cancellationToken);
            }
            catch (Exception error) when (
                error is EndOfStreamException or IOException)
            {
                throw new EBookReaderException(
                    "ebook.reader.source_changed",
                    error);
            }

            if (stream.Length != document.Length
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    Convert.ToHexString(
                        SHA256.HashData(content)),
                    document.Sha256))
            {
                throw new EBookReaderException(
                    "ebook.reader.source_changed");
            }
            ValidatedContainer validated =
                ValidateContainer(
                    document.Format,
                    content,
                    cancellationToken);
            EnsureExactFileHandle(
                stream,
                canonicalPath);
            return new OpenedBoundContent(
                stream,
                content,
                validated.SpineItems,
                validated.TableOfContents);
        }
        catch (Exception primary)
        {
            try
            {
                await stream.DisposeAsync();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(primary, cleanupFailure);
            }

            ExceptionDispatchInfo.Capture(primary).Throw();
            throw;
        }
    }

    private void EnsureExactFileHandle(
        FileStream stream,
        string canonicalPath)
    {
        try
        {
            fileVerifier.EnsureExactRegularFile(
                stream,
                canonicalPath);
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or NotSupportedException
                or ArgumentException
                or System.ComponentModel.Win32Exception
                or DllNotFoundException
                or EntryPointNotFoundException)
        {
            throw new EBookReaderException(
                "ebook.reader.binding_changed",
                error);
        }
    }

    private static EBookReaderTextSearchResult SearchEpubTextCore(
        EBookReaderSession session,
        string query,
        CancellationToken cancellationToken)
    {
        if (!MemoryMarshal.TryGetArray(
                session.Content,
                out ArraySegment<byte> contentSegment)
            || contentSegment.Array is null)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_content");
        }

        try
        {
            using var source = new MemoryStream(
                contentSegment.Array,
                contentSegment.Offset,
                contentSegment.Count,
                writable: false);
            using var archive = new ZipArchive(
                source,
                ZipArchiveMode.Read,
                leaveOpen: false);
            var entriesByName =
                new Dictionary<string, ZipArchiveEntry>(
                    archive.Entries.Count,
                    StringComparer.Ordinal);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entriesByName.TryAdd(entry.FullName, entry))
                {
                    throw new EBookReaderException(
                        "ebook.reader.invalid_content");
                }
            }

            var hits = new List<EBookReaderTextSearchHit>(
                EBookReaderLimits.MaximumSearchHits);
            int scannedChapterCount = 0;
            int unavailableChapterCount = 0;
            int scannedCharacterCount = 0;
            long scannedInputBytes = 0;
            bool limited = false;

            foreach (EBookReaderSpineItem spineItem in session.SpineItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entriesByName.TryGetValue(
                        spineItem.ArchivePath,
                        out ZipArchiveEntry? entry))
                {
                    scannedChapterCount += 1;
                    unavailableChapterCount += 1;
                    continue;
                }

                bool readsChapterBytes =
                    StringComparer.OrdinalIgnoreCase.Equals(
                        spineItem.MediaType,
                        "application/xhtml+xml")
                    && entry.Length is > 0
                    && entry.Length
                        <= EBookReaderLimits.MaximumChapterBytes;
                if (readsChapterBytes
                    && entry.Length
                        > EBookReaderLimits.MaximumSearchInputBytes
                            - scannedInputBytes)
                {
                    limited = true;
                    break;
                }
                if (readsChapterBytes)
                    scannedInputBytes += entry.Length;

                EBookReaderChapterText chapter =
                    EpubChapterTextExtractor.ExtractFromOpenArchive(
                        entriesByName,
                        spineItem,
                        session.SpineItems.Count,
                        cancellationToken);
                if (!chapter.HasReadableText)
                {
                    scannedChapterCount += 1;
                    unavailableChapterCount += 1;
                    continue;
                }
                if (chapter.Text.Length
                    > EBookReaderLimits.MaximumSearchScannedCharacters
                        - scannedCharacterCount)
                {
                    limited = true;
                    break;
                }

                scannedChapterCount += 1;
                scannedCharacterCount += chapter.Text.Length;
                int searchStart = 0;
                while (searchStart <= chapter.Text.Length - query.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int found = chapter.Text.IndexOf(
                        query,
                        searchStart,
                        StringComparison.OrdinalIgnoreCase);
                    if (found < 0)
                        break;
                    if (hits.Count >= EBookReaderLimits.MaximumSearchHits)
                    {
                        limited = true;
                        break;
                    }

                    hits.Add(new EBookReaderTextSearchHit(
                        chapter.SpineIndex0,
                        ChapterLabel(chapter),
                        found,
                        query.Length,
                        chapter.Text.Substring(found, query.Length),
                        CreateSearchSnippet(
                            chapter.Text,
                            found,
                            query.Length)));
                    searchStart = found + 1;
                }
                if (limited)
                    break;
            }

            return new EBookReaderTextSearchResult(
                hits.AsReadOnly(),
                scannedChapterCount,
                unavailableChapterCount,
                scannedCharacterCount,
                scannedInputBytes,
                limited);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (EBookReaderException)
        {
            throw;
        }
        catch (Exception error) when (
            error is InvalidDataException
                or IOException
                or ArgumentException
                or NotSupportedException
                or OverflowException)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_content",
                error);
        }
    }

    private static string ChapterLabel(EBookReaderChapterText chapter)
    {
        if (!string.IsNullOrWhiteSpace(chapter.Heading))
            return chapter.Heading.Trim();
        string filename = Path.GetFileNameWithoutExtension(
            chapter.ArchivePath);
        return string.IsNullOrWhiteSpace(filename)
            ? chapter.IdRef
            : filename;
    }

    private static string CreateSearchSnippet(
        string text,
        int start0,
        int length)
    {
        const int ContextCharacters = 48;
        int contextStart = Math.Max(0, start0 - ContextCharacters);
        if (contextStart > 0
            && char.IsHighSurrogate(text[contextStart - 1])
            && char.IsLowSurrogate(text[contextStart]))
        {
            contextStart -= 1;
        }

        int contextEnd = Math.Min(
            text.Length,
            start0 + length + ContextCharacters);
        if (contextEnd < text.Length
            && char.IsHighSurrogate(text[contextEnd - 1])
            && char.IsLowSurrogate(text[contextEnd]))
        {
            contextEnd += 1;
        }

        var snippet = new StringBuilder(contextEnd - contextStart + 2);
        if (contextStart > 0)
            snippet.Append('\u2026');
        for (int index = contextStart; index < contextEnd; index += 1)
        {
            char value = text[index];
            snippet.Append(char.IsWhiteSpace(value) ? ' ' : value);
        }
        if (contextEnd < text.Length)
            snippet.Append('\u2026');
        return snippet.ToString().Trim();
    }

    private static string NormalizeLibraryRelativePath(string path) =>
        path.Replace('\\', '/').ToUpperInvariant();

    private static bool IsPlainDirectChildPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || Path.IsPathRooted(path)
            || path.Contains(':'))
        {
            return false;
        }

        string[] components = path.Split(['/', '\\']);
        return components.Length == 1
            && components[0] is not ("" or "." or "..");
    }

    private static ValidatedContainer ValidateContainer(
        EBookFormat format,
        byte[] content,
        CancellationToken cancellationToken) =>
        format switch
        {
            EBookFormat.Pdf =>
                IndexOfHeader(content.AsSpan(
                    0,
                    Math.Min(content.Length, 1024)),
                    PdfHeader) >= 0
                    ? new ValidatedContainer(
                        Array.Empty<EBookReaderSpineItem>(),
                        EBookReaderTableOfContents.Empty(
                            EBookReaderTableOfContentsStatus.Missing))
                    : throw new EBookReaderException(
                        "ebook.reader.invalid_content"),
            EBookFormat.Epub =>
                new ValidatedContainer(
                    EpubPackageValidator.Validate(
                        content,
                        cancellationToken)),
            _ => throw new EBookReaderException(
                "ebook.reader.invalid_content")
        };

    private static int IndexOfHeader(
        ReadOnlySpan<byte> content,
        ReadOnlySpan<byte> header) =>
        content.IndexOf(header);

    private sealed class OpenedBoundContent(
        FileStream stream,
        byte[] content,
        IReadOnlyList<EBookReaderSpineItem> spineItems,
        EBookReaderTableOfContents tableOfContents)
        : IAsyncDisposable
    {
        private int _disposed;

        public byte[] Content { get; } = content;

        public IReadOnlyList<EBookReaderSpineItem> SpineItems { get; } =
            spineItems;

        public EBookReaderTableOfContents TableOfContents { get; } =
            tableOfContents;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try
            {
                await stream.DisposeAsync();
            }
            catch
            {
                Volatile.Write(ref _disposed, 0);
                throw;
            }
        }
    }

    private sealed record ValidatedContainer(
        IReadOnlyList<EBookReaderSpineItem> SpineItems,
        EBookReaderTableOfContents TableOfContents)
    {
        public ValidatedContainer(
            EpubPackageValidationResult result)
            : this(
                result.SpineItems,
                result.TableOfContents)
        {
        }
    }

    private sealed class EmptyEBookReaderBookmarkStore
        : IEBookReaderBookmarkStore
    {
        public static EmptyEBookReaderBookmarkStore Instance { get; } =
            new();

        public Task<IReadOnlyList<EBookReaderBookmark>> ListAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<EBookReaderBookmark>>(
                Array.Empty<EBookReaderBookmark>());
        }

        public Task<EBookReaderBookmarkAddResult> AddAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new EBookReaderBookmarkAddResult(
                EBookReaderBookmarkAddStatus.Unavailable,
                null));
        }

        public Task<EBookReaderBookmarkAddResult> AddSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            EBookReaderBookmarkSelection selection,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new EBookReaderBookmarkAddResult(
                EBookReaderBookmarkAddStatus.Unavailable,
                null));
        }

        public Task<EBookReaderBookmarkRenameResult> RenameAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            Guid bookmarkId,
            int expectedPositionIndex0,
            int expectedPositionCount,
            string expectedLabel,
            string label,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new EBookReaderBookmarkRenameResult(
                    EBookReaderBookmarkRenameStatus.Unavailable,
                    null));
        }

        public Task<EBookReaderBookmarkRenameResult>
            RenameWithSelectionAsync(
                Guid assetId,
                long sourceLength,
                string sourceSha256,
                EBookFormat format,
                Guid bookmarkId,
                int expectedPositionIndex0,
                int expectedPositionCount,
                EBookReaderBookmarkSelection? expectedSelection,
                string expectedLabel,
                string label,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new EBookReaderBookmarkRenameResult(
                    EBookReaderBookmarkRenameStatus.Unavailable,
                    null));
        }

        public Task<EBookReaderBookmarkDeleteResult>
            DeleteWithSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            Guid bookmarkId,
            int expectedPositionIndex0,
            int expectedPositionCount,
            EBookReaderBookmarkSelection? expectedSelection,
            string expectedLabel,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new EBookReaderBookmarkDeleteResult(
                    EBookReaderBookmarkDeleteStatus.Unavailable));
        }
    }

    private sealed class EmptyEBookReaderProgressStore
        : IEBookReaderProgressStore
    {
        public static EmptyEBookReaderProgressStore Instance { get; } =
            new();

        public Task<EBookReaderProgress?> GetAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<EBookReaderProgress?>(null);
        }

        public Task<EBookReaderProgressSaveResult> SaveAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new EBookReaderProgressSaveResult(
                EBookReaderProgressSaveStatus.Unavailable,
                null));
        }
    }
}
