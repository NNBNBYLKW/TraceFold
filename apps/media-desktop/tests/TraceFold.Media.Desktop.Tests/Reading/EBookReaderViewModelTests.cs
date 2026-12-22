using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookReaderViewModelTests
{
    private static readonly Guid AssetId =
        Guid.Parse("71717171-7171-4171-8171-717171717171");
    private static readonly Guid SecondAssetId =
        Guid.Parse("74747474-7474-4474-8474-747474747474");
    private static readonly Guid SpaceId =
        Guid.Parse("72727272-7272-4272-8272-727272727272");
    private static readonly Guid SessionEpoch =
        Guid.Parse("73737373-7373-4373-8373-737373737373");

    [Fact]
    public async Task Epub_view_navigates_across_svg_no_text_and_readable_chapters()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken);

        EBookReaderOpenTicket? ticket = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);

        Assert.NotNull(ticket);
        Assert.True(fixture.ViewModel.IsOpen);
        Assert.Equal(EBookFormat.Epub, fixture.ViewModel.ActiveFormat);
        Assert.Equal(Visibility.Collapsed, fixture.ViewModel.PageVisibility);
        Assert.Equal(Visibility.Visible, fixture.ViewModel.ChapterVisibility);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(3, fixture.ViewModel.PageCount);
        Assert.Equal("Chapter 1 of 3", fixture.ViewModel.PagePositionText);
        Assert.Contains("SVG", fixture.ViewModel.ChapterNotice);
        Assert.True(fixture.ViewModel.NextEnabled);

        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Contains("no readable text", fixture.ViewModel.ChapterNotice);
        Assert.True(fixture.ViewModel.PreviousEnabled);
        Assert.True(fixture.ViewModel.NextEnabled);

        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal("Chapter 3 of 3", fixture.ViewModel.PagePositionText);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
        Assert.Contains("你好，世界", fixture.ViewModel.ChapterText);
        Assert.Equal(string.Empty, fixture.ViewModel.ChapterNotice);

        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Empty(fixture.ViewModel.ChapterText);
        Assert.Contains("no readable text", fixture.ViewModel.ChapterNotice);
    }

    [Fact]
    public async Task Pdf_first_rendered_frame_is_published_while_collapsed_and_reappears_when_visible()
    {
        byte[] content = PdfBytes();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            content,
            TestContext.Current.CancellationToken);
        bool sawCollapsedImage = false;
        bool sawVisibleImage = false;
        ImageSource? firstImage = null;
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(EBookPdfReaderViewModel.PageImage)
                && fixture.ViewModel.PageImage is { } image)
            {
                if (firstImage is null)
                {
                    firstImage = image;
                    sawCollapsedImage = true;
                    Assert.True(fixture.ViewModel.IsLoading);
                    Assert.Equal(
                        Visibility.Collapsed,
                        fixture.ViewModel.PageVisibility);
                }
                return;
            }
            if (args.PropertyName == nameof(EBookPdfReaderViewModel.PageVisibility)
                && fixture.ViewModel.PageVisibility == Visibility.Visible)
            {
                Assert.False(fixture.ViewModel.IsLoading);
                Assert.Same(firstImage, fixture.ViewModel.PageImage);
                sawVisibleImage = true;
            }
        };
        fixture.ViewModel.PropertyChanged += handler;
        try
        {
            Assert.NotNull(await fixture.ViewModel.OpenAsync(
                AssetId,
                7,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
        }
        finally
        {
            fixture.ViewModel.PropertyChanged -= handler;
        }

        Assert.True(sawCollapsedImage);
        Assert.True(sawVisibleImage);
        Assert.Same(firstImage, fixture.ViewModel.PageImage);
        Assert.False(fixture.ViewModel.IsLoading);
        Assert.Equal(Visibility.Visible, fixture.ViewModel.PageVisibility);
    }

    [Fact]
    public async Task Epub_bookmarks_survive_host_reopen_and_bind_source_identity()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken,
                store);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Opening";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Assert.Single(fixture.ViewModel.Bookmarks);
        Assert.False(string.IsNullOrWhiteSpace(
            fixture.ViewModel.BookmarkNotice));

        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Chapter three";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.Bookmarks.Count);

        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Opening");
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(0, fixture.ViewModel.PageIndex);

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, fixture.ViewModel.Bookmarks.Count);

        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Chapter three");
        await fixture.ViewModel.DeleteBookmarkCommand.ExecuteAsync(null);
        Assert.Single(fixture.ViewModel.Bookmarks);

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Empty(fixture.ViewModel.Bookmarks);
    }

    [Fact]
    public async Task Delete_bookmark_requires_confirmation_and_deletes_only_the_selected_book()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var store = new InMemoryBookmarkStore();
        var confirmation = new TestBookmarkDeleteConfirmation
        {
            Confirm = false
        };
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken,
                bookmarkStore: store,
                deleteConfirmation: confirmation);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Shared marker";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmark first = Assert.Single(
            fixture.ViewModel.Bookmarks).Bookmark;

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Shared marker";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmark second = Assert.Single(
            fixture.ViewModel.Bookmarks).Bookmark;

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.SelectedBookmark =
            Assert.Single(fixture.ViewModel.Bookmarks);
        await fixture.ViewModel.DeleteBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(1, confirmation.CallCount);
        Assert.Equal("Book", confirmation.LastPrompt?.BookTitle);
        Assert.Equal("Shared marker", confirmation.LastPrompt?.BookmarkLabel);
        Assert.False(string.IsNullOrWhiteSpace(
            confirmation.LastPrompt?.PositionText));
        Assert.Single(await store.ListAsync(
            AssetId,
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Single(await store.ListAsync(
            SecondAssetId,
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        confirmation.Confirm = true;
        await fixture.ViewModel.DeleteBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(2, confirmation.CallCount);
        Assert.Empty(await store.ListAsync(
            AssetId,
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        EBookReaderBookmark remaining = Assert.Single(
            await store.ListAsync(
                SecondAssetId,
                content.LongLength,
                Convert.ToHexString(SHA256.HashData(content)),
                EBookFormat.Epub,
                TestContext.Current.CancellationToken));
        Assert.Equal(second.Id, remaining.Id);
        Assert.NotEqual(first.Id, remaining.Id);
    }

    [Fact]
    public async Task Delete_bookmark_does_not_submit_after_selection_changes_during_confirmation()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var store = new InMemoryBookmarkStore();
        var confirmation = new TestBookmarkDeleteConfirmation
        {
            Hold = true
        };
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            deleteConfirmation: confirmation);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "First target";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Second target";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);

        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "First target");
        Task delete = fixture.ViewModel.DeleteBookmarkCommand.ExecuteAsync(null);
        await confirmation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Second target");
        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "First target");
        confirmation.Release.TrySetResult();
        await delete;

        Assert.Equal(2, store.Count);
        Assert.Equal("First target", fixture.ViewModel.SelectedBookmark?.Label);
    }

    [Fact]
    public async Task Delete_bookmark_reports_conflict_after_external_rename()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var store = new InMemoryBookmarkStore();
        var confirmation = new TestBookmarkDeleteConfirmation
        {
            Hold = true
        };
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            deleteConfirmation: confirmation);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Original name";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmark bookmark = Assert.Single(
            fixture.ViewModel.Bookmarks).Bookmark;
        fixture.ViewModel.SelectedBookmark = Assert.Single(
            fixture.ViewModel.Bookmarks);

        Task delete = fixture.ViewModel.DeleteBookmarkCommand.ExecuteAsync(null);
        await confirmation.Started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Assert.True(store.RenameDirect(bookmark.Id, "Renamed elsewhere"));
        confirmation.Release.TrySetResult();
        await delete;

        EBookReaderBookmark current = Assert.Single(
            await store.ListAsync(
                AssetId,
                content.LongLength,
                Convert.ToHexString(SHA256.HashData(content)),
                EBookFormat.Epub,
                TestContext.Current.CancellationToken));
        Assert.Equal("Renamed elsewhere", current.Label);
        Assert.Contains(
            "Nothing was deleted",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cross_book_bookmark_target_opens_exact_id_and_rejects_renamed_hit()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken,
                store);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Shared marker";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmark first = Assert.Single(
            fixture.ViewModel.Bookmarks,
            item => item.Label == "Shared marker").Bookmark;

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Shared marker";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmark second = Assert.Single(
            fixture.ViewModel.Bookmarks,
            item => item.Label == "Shared marker").Bookmark;
        Assert.NotEqual(first.Id, second.Id);

        string sourceSha256 = Convert.ToHexString(
            SHA256.HashData(content));
        var hit = new EBookReaderBookmarkSearchHit(
            AssetId,
            "Book",
            EBookFormat.Epub,
            content.LongLength,
            sourceSha256,
            first,
            BookTitleMatch: false,
            BookmarkLabelMatch: true);

        EBookReaderBookmarkOpenResult opened =
            await fixture.ViewModel.OpenAtBookmarkAsync(
                AssetId,
                7,
                EBookFormat.Epub,
                hit,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReaderBookmarkOpenStatus.OpenedBookmark,
            opened.Status);
        Assert.True(opened.BookmarkApplied);
        Assert.Equal(first.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(first.PositionIndex0, fixture.ViewModel.PageIndex);

        EBookReaderBookmarkRenameResult renamed =
            await store.RenameAsync(
                AssetId,
                content.LongLength,
                sourceSha256,
                EBookFormat.Epub,
                first.Id,
                first.PositionIndex0,
                first.PositionCount,
                first.Label,
                "Renamed marker",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Renamed,
            renamed.Status);

        EBookReaderBookmarkOpenResult stale =
            await fixture.ViewModel.OpenAtBookmarkAsync(
                AssetId,
                7,
                EBookFormat.Epub,
                hit,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReaderBookmarkOpenStatus.OpenedBook,
            stale.Status);
        Assert.False(stale.BookmarkApplied);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        Assert.Equal(
            "That bookmark or source position is no longer available.",
            fixture.ViewModel.BookmarkNotice);
    }

    [Fact]
    public async Task Disposing_bookmark_open_scope_keeps_opened_pdf_session_usable()
    {
        byte[] content = PdfBytes();
        var store = new InMemoryBookmarkStore();
        string sourceSha256 = Convert.ToHexString(
            SHA256.HashData(content));
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            content,
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            pageCount: 5);
        EBookReaderBookmarkAddResult seeded = await store.AddAsync(
            AssetId,
            content.LongLength,
            sourceSha256,
            EBookFormat.Pdf,
            positionIndex0: 1,
            positionCount: 5,
            "Request target",
            TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, seeded.Status);
        EBookReaderBookmark target =
            Assert.IsType<EBookReaderBookmark>(seeded.Bookmark);
        var hit = new EBookReaderBookmarkSearchHit(
            AssetId,
            "PDF Book",
            EBookFormat.Pdf,
            content.LongLength,
            sourceSha256,
            target,
            BookTitleMatch: false,
            BookmarkLabelMatch: true);

        EBookReaderBookmarkOpenResult opened;
        using (var requestScope =
               new EBookBookmarkOpenScope(CancellationToken.None))
        {
            CancellationToken readerToken =
                requestScope.BeginReaderOpen();
            opened = await fixture.ViewModel.OpenAtBookmarkAsync(
                AssetId,
                7,
                EBookFormat.Pdf,
                hit,
                readerToken);
            Assert.Equal(
                EBookReaderBookmarkOpenStatus.OpenedBookmark,
                opened.Status);
            Assert.NotNull(opened.Ticket);
            Assert.Equal(1, fixture.ViewModel.PageIndex);
            Assert.NotNull(fixture.ViewModel.PageImage);
        }

        // Scope disposal models LibraryPage.EndOpen and cancels only the
        // completed request, not the established reader session.
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.NotNull(fixture.ViewModel.PageImage);

        fixture.ViewModel.BookmarkLabel = "After request";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel added = Assert.Single(
            fixture.ViewModel.Bookmarks,
            item => item.Label == "After request");
        Assert.Equal(2, added.Bookmark.PositionIndex0);

        fixture.ViewModel.SelectedBookmark = added;
        fixture.ViewModel.BookmarkRenameLabel = "After request renamed";
        await fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmark renamed = Assert.Single(
            await store.ListAsync(
                AssetId,
                content.LongLength,
                sourceSha256,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken),
            item => item.Id == added.Bookmark.Id);
        Assert.Equal("After request renamed", renamed.Label);
    }

    [Fact]
    public async Task Epub_selection_bookmark_restores_the_selected_duplicate_occurrence()
    {
        const string duplicate = "same phrase";
        string textXhtml =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>"
            + "<h1>Selection chapter</h1>"
            + "<p>first " + duplicate + " here</p>"
            + "<p>second " + duplicate + " here</p>"
            + "</body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: textXhtml),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);

        int first = fixture.ViewModel.ChapterText.IndexOf(
            duplicate,
            StringComparison.Ordinal);
        int second = fixture.ViewModel.ChapterText.IndexOf(
            duplicate,
            first + duplicate.Length,
            StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.True(second > first);
        fixture.ViewModel.ObserveChapterTextSelection(
            second,
            duplicate.Length);
        Assert.True(fixture.ViewModel.HasChapterTextSelection);
        fixture.ViewModel.BookmarkLabel = "Second duplicate";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);

        EBookReaderBookmarkViewModel saved = Assert.Single(
            fixture.ViewModel.Bookmarks,
            item => item.Label == "Second duplicate");
        Assert.NotNull(saved.Bookmark.Selection);
        Assert.Equal(second, saved.Bookmark.Selection.Start0);
        Assert.Equal(duplicate.Length, saved.Bookmark.Selection.Length);

        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        fixture.ViewModel.SelectedBookmark = saved;
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(second, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(
            duplicate.Length,
            fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            duplicate,
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Contains(
            "restored",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.SelectedBookmark = Assert.Single(
            fixture.ViewModel.Bookmarks,
            item => item.Label == "Second duplicate");
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(second, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(
            duplicate.Length,
            fixture.ViewModel.ChapterSelectionLength);
    }

    [Fact]
    public async Task Epub_delayed_selection_add_preserves_a_newer_selection_and_label()
    {
        const string firstPhrase = "first selection";
        const string secondPhrase = "second selection";
        string textXhtml =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>"
            + "<h1>Selection chapter</h1>"
            + "<p>" + firstPhrase + "</p>"
            + "<p>" + secondPhrase + "</p>"
            + "</body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: textXhtml),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);

        int first = fixture.ViewModel.ChapterText.IndexOf(
            firstPhrase,
            StringComparison.Ordinal);
        int second = fixture.ViewModel.ChapterText.IndexOf(
            secondPhrase,
            StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.True(second > first);
        fixture.ViewModel.ObserveChapterTextSelection(
            first,
            firstPhrase.Length);
        fixture.ViewModel.BookmarkLabel = "Selection A";
        fixture.Reader.HoldNextSelectionAdd = true;
        Task addA =
            fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.Reader.SelectionAddStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        fixture.ViewModel.ObserveChapterTextSelection(
            second,
            secondPhrase.Length);
        fixture.ViewModel.BookmarkLabel = "Selection B";
        fixture.Reader.ReleaseSelectionAdd.TrySetResult();
        await addA;

        Assert.Equal("Selection B", fixture.ViewModel.BookmarkLabel);
        Assert.True(fixture.ViewModel.HasChapterTextSelection);
        Assert.True(
            fixture.ViewModel.AddBookmarkCommand.CanExecute(null));
        EBookReaderBookmarkViewModel savedA = Assert.Single(
            fixture.ViewModel.Bookmarks);
        Assert.Equal("Selection A", savedA.Label);
        Assert.Equal(
            first,
            Assert.IsType<EBookReaderBookmarkSelection>(
                savedA.Bookmark.Selection).Start0);
        Assert.Contains(
            "saved",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "failed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);

        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(2, fixture.ViewModel.Bookmarks.Count);
        EBookReaderBookmarkViewModel savedB =
            fixture.ViewModel.Bookmarks.Single(
                item => item.Label == "Selection B");
        EBookReaderBookmarkSelection selectionB =
            Assert.IsType<EBookReaderBookmarkSelection>(
                savedB.Bookmark.Selection);
        Assert.Equal(second, selectionB.Start0);
        Assert.Equal(
            secondPhrase.Length,
            selectionB.Length);
    }

    [Fact]
    public async Task Epub_selection_bookmark_rejects_whitespace_and_reports_digest_mismatch()
    {
        const string duplicate = "repeat";
        string textXhtml =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>"
            + "<h1>Selection chapter</h1>"
            + "<p>left    right</p>"
            + "<p>" + duplicate + "</p><p>" + duplicate + "</p>"
            + "</body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: textXhtml),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);

        int spaces = fixture.ViewModel.ChapterText.IndexOf('\n');
        Assert.True(spaces > 0);
        fixture.ViewModel.ObserveChapterTextSelection(spaces, 1);
        Assert.True(fixture.ViewModel.HasChapterTextSelection);
        fixture.ViewModel.BookmarkLabel = "Whitespace";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Assert.Empty(fixture.ViewModel.Bookmarks);
        Assert.Contains(
            "cannot be saved",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);

        int first = fixture.ViewModel.ChapterText.IndexOf(
            duplicate,
            StringComparison.Ordinal);
        int second = fixture.ViewModel.ChapterText.IndexOf(
            duplicate,
            first + duplicate.Length,
            StringComparison.Ordinal);
        fixture.ViewModel.ObserveChapterTextSelection(
            second,
            duplicate.Length);
        fixture.ViewModel.BookmarkLabel = "Digest mismatch";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel saved = Assert.Single(
            fixture.ViewModel.Bookmarks);
        Assert.True(store.CorruptSelectionDigest(saved.Bookmark.Id));

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.SelectedBookmark = Assert.Single(
            fixture.ViewModel.Bookmarks);
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Contains(
            "no longer matches",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Bookmark_rename_keeps_identity_position_and_order()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Opening";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Chapter three";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);

        EBookReaderBookmarkViewModel selected =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Opening");
        Guid originalId = selected.Bookmark.Id;
        int originalPosition = selected.Bookmark.PositionIndex0;
        int originalCount = selected.Bookmark.PositionCount;
        fixture.ViewModel.SelectedBookmark = selected;

        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.BookmarkRenameVisibility);
        Assert.Equal("Opening", fixture.ViewModel.BookmarkRenameLabel);
        Assert.False(
            fixture.ViewModel.RenameBookmarkCommand.CanExecute(null));

        fixture.ViewModel.BookmarkRenameLabel = "Opening renamed";
        Assert.True(
            fixture.ViewModel.RenameBookmarkCommand.CanExecute(null));
        await fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(2, fixture.ViewModel.Bookmarks.Count);
        Assert.Equal(
            new[] { "Opening renamed", "Chapter three" },
            fixture.ViewModel.Bookmarks.Select(item => item.Label));
        EBookReaderBookmarkViewModel renamed =
            fixture.ViewModel.Bookmarks[0];
        Assert.Equal(originalId, renamed.Bookmark.Id);
        Assert.Equal(originalPosition, renamed.Bookmark.PositionIndex0);
        Assert.Equal(originalCount, renamed.Bookmark.PositionCount);
        Assert.Same(renamed, fixture.ViewModel.SelectedBookmark);
        Assert.Equal(
            "Opening renamed",
            fixture.ViewModel.BookmarkRenameLabel);
        Assert.Contains(
            "position",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            originalId,
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Opening renamed").Bookmark.Id);
    }

    [Fact]
    public async Task Bookmark_rename_stale_label_conflicts_without_rewriting_row()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Original";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel stale =
            Assert.Single(fixture.ViewModel.Bookmarks);
        fixture.ViewModel.SelectedBookmark = stale;

        EBookReaderSession session =
            fixture.Reader.LastSession
            ?? throw new InvalidOperationException("Missing session.");
        EBookReaderBookmarkRenameResult firstRename =
            await store.RenameAsync(
                session.Document.AssetId,
                session.Document.Length,
                session.Document.Sha256,
                session.Document.Format,
                stale.Bookmark.Id,
                stale.Bookmark.PositionIndex0,
                stale.Bookmark.PositionCount,
                stale.Bookmark.Label,
                "Changed elsewhere",
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderBookmarkRenameStatus.Renamed,
            firstRename.Status);

        fixture.ViewModel.BookmarkRenameLabel = "VM stale update";
        await fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);

        Assert.Contains(
            "another window",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            "Original",
            Assert.Single(fixture.ViewModel.Bookmarks).Label);

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        EBookReaderBookmarkViewModel reloaded =
            Assert.Single(fixture.ViewModel.Bookmarks);
        Assert.Equal("Changed elsewhere", reloaded.Label);
        Assert.Equal(stale.Bookmark.Id, reloaded.Bookmark.Id);
        Assert.Equal(
            stale.Bookmark.PositionIndex0,
            reloaded.Bookmark.PositionIndex0);
    }

    [Fact]
    public async Task Bookmark_rename_failure_keeps_original_row_and_text()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Keep me";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        fixture.ViewModel.SelectedBookmark =
            Assert.Single(fixture.ViewModel.Bookmarks);
        store.RenameThrowsOnce = true;
        fixture.ViewModel.BookmarkRenameLabel = "Do not apply";

        await fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);

        Assert.Contains(
            "could not be completed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            "Keep me",
            Assert.Single(fixture.ViewModel.Bookmarks).Label);
        Assert.Equal(
            "Do not apply",
            fixture.ViewModel.BookmarkRenameLabel);
    }

    [Fact]
    public async Task Bookmark_rename_refresh_failure_reports_committed_operation()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Before refresh";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        fixture.ViewModel.SelectedBookmark =
            Assert.Single(fixture.ViewModel.Bookmarks);
        fixture.Reader.AfterNextListBookmarksAsync =
            () => fixture.ReadUse.DisposeAsync().AsTask();
        fixture.ViewModel.BookmarkRenameLabel = "Committed rename";

        Exception? failure = await Record.ExceptionAsync(
            () => fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null));

        Assert.Null(failure);
        Assert.Equal("Committed rename", Assert.Single(
            await store.ListAsync(
                AssetId,
                content.LongLength,
                Convert.ToHexString(SHA256.HashData(content)),
                EBookFormat.Epub,
                TestContext.Current.CancellationToken)).Label);
        Assert.Contains(
            "completed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "could not be refreshed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Delayed_bookmark_rename_does_not_reclaim_new_selection()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "A";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "B";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel bookmarkA =
            fixture.ViewModel.Bookmarks.Single(item => item.Label == "A");
        EBookReaderBookmarkViewModel bookmarkB =
            fixture.ViewModel.Bookmarks.Single(item => item.Label == "B");
        fixture.ViewModel.SelectedBookmark = bookmarkA;
        fixture.ViewModel.BookmarkRenameLabel = "A committed";
        fixture.Reader.HoldNextRename = true;

        Task rename =
            fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await fixture.Reader.RenameStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        fixture.ViewModel.SelectedBookmark = bookmarkB;
        fixture.ViewModel.BookmarkRenameLabel = "B unsaved";
        fixture.Reader.ReleaseRename.TrySetResult();
        await rename.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            "A committed",
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == bookmarkA.Bookmark.Id).Label);
        Assert.Equal(
            "B",
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == bookmarkB.Bookmark.Id).Label);
        Assert.Equal(bookmarkB.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal("B unsaved", fixture.ViewModel.BookmarkRenameLabel);
        Assert.DoesNotContain(
            "another window",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Delayed_bookmark_refresh_preserves_same_row_new_draft()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Original";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel selected =
            Assert.Single(fixture.ViewModel.Bookmarks);
        fixture.ViewModel.SelectedBookmark = selected;
        fixture.ViewModel.BookmarkRenameLabel = "Committed rename";
        var listStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseList = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.AfterNextListBookmarksAsync = async () =>
        {
            listStarted.TrySetResult();
            await releaseList.Task;
        };

        Task rename =
            fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await listStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        fixture.ViewModel.BookmarkRenameLabel = "Next unsaved draft";
        releaseList.TrySetResult();
        await rename.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(selected.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(
            "Committed rename",
            Assert.Single(fixture.ViewModel.Bookmarks).Label);
        Assert.Equal(
            "Next unsaved draft",
            fixture.ViewModel.BookmarkRenameLabel);
        Assert.DoesNotContain(
            "renamed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Bookmark_filter_keeps_complete_list_and_hidden_same_row_draft()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Same label";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Other";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Same label";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(3, fixture.ViewModel.Bookmarks.Count);
        EBookReaderBookmarkViewModel[] sameRows =
            fixture.ViewModel.Bookmarks
                .Where(item => item.Label == "Same label")
                .ToArray();
        Assert.Equal(2, sameRows.Length);
        int pageBeforeFilter = fixture.ViewModel.PageIndex;

        fixture.ViewModel.BookmarkFilterText =
            "  same LABEL  ";

        Assert.Equal(3, fixture.ViewModel.Bookmarks.Count);
        Assert.Equal(
            sameRows.Select(item => item.Bookmark.Id),
            fixture.ViewModel.VisibleBookmarks.Select(item =>
                item.Bookmark.Id));
        Assert.Equal(2, fixture.ViewModel.BookmarkMatchCount);
        Assert.Equal(3, fixture.ViewModel.BookmarkTotalCount);
        Assert.False(string.IsNullOrWhiteSpace(
            fixture.ViewModel.BookmarkMatchSummary));
        fixture.ViewModel.SelectedVisibleBookmark = sameRows[1];
        Assert.Equal(
            sameRows[1].Bookmark.Id,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(pageBeforeFilter, fixture.ViewModel.PageIndex);
        fixture.ViewModel.BookmarkRenameLabel = "Unsaved same-row draft";
        fixture.ViewModel.SelectedVisibleBookmark = null;
        Assert.Equal(
            sameRows[1].Bookmark.Id,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Same(
            sameRows[1],
            fixture.ViewModel.SelectedVisibleBookmark);

        fixture.ViewModel.BookmarkFilterText = "Other";

        Assert.Single(fixture.ViewModel.VisibleBookmarks);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        Assert.Null(fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.BookmarkRenameLabel);
        Assert.False(fixture.ViewModel.JumpToBookmarkCommand.CanExecute(null));
        Assert.False(fixture.ViewModel.RenameBookmarkCommand.CanExecute(null));
        Assert.False(fixture.ViewModel.DeleteBookmarkCommand.CanExecute(null));
        Assert.Equal(pageBeforeFilter, fixture.ViewModel.PageIndex);

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);

        Assert.Equal(string.Empty, fixture.ViewModel.BookmarkFilterText);
        Assert.Equal(3, fixture.ViewModel.VisibleBookmarks.Count);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        fixture.ViewModel.SelectedVisibleBookmark = sameRows[1];
        Assert.Equal(
            sameRows[1].Bookmark.Id,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(
            "Unsaved same-row draft",
            fixture.ViewModel.BookmarkRenameLabel);
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
    }

    [Fact]
    public async Task Bookmark_filter_reapplies_after_rename_and_rejects_stale_row_writeback()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Match A";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Other";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel staleSelection =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Match A");
        fixture.ViewModel.BookmarkFilterText = "match";
        fixture.ViewModel.SelectedVisibleBookmark = staleSelection;
        fixture.ViewModel.BookmarkRenameLabel = "Renamed";

        await fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);

        EBookReaderBookmarkViewModel current =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == staleSelection.Bookmark.Id);
        Assert.Equal("Renamed", current.Label);
        Assert.Empty(fixture.ViewModel.VisibleBookmarks);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        Assert.Null(fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.BookmarkNoMatchesVisibility);
        Assert.Contains(
            "renamed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        Assert.Equal(2, fixture.ViewModel.VisibleBookmarks.Count);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        EBookReaderBookmarkViewModel currentVisible =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == staleSelection.Bookmark.Id);
        fixture.ViewModel.SelectedVisibleBookmark = currentVisible;
        Assert.Same(
            current,
            fixture.ViewModel.SelectedBookmark);
        Assert.Same(
            currentVisible,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal("Renamed", fixture.ViewModel.BookmarkRenameLabel);

        fixture.ViewModel.SelectedVisibleBookmark = staleSelection;
        Assert.Same(
            currentVisible,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Same(
            currentVisible,
            fixture.ViewModel.SelectedBookmark);
        fixture.ViewModel.SelectedVisibleBookmark = null;
        Assert.Same(
            currentVisible,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Same(
            currentVisible,
            fixture.ViewModel.SelectedBookmark);
    }

    [Fact]
    public async Task Bookmark_filter_preserves_each_hidden_draft_by_stable_id()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Alpha";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Beta";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel alpha =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Alpha");
        EBookReaderBookmarkViewModel beta =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Beta");

        fixture.ViewModel.SelectedVisibleBookmark = alpha;
        fixture.ViewModel.BookmarkRenameLabel = "Alpha draft";
        fixture.ViewModel.BookmarkFilterText = "bet";
        Assert.Same(
            beta,
            Assert.Single(fixture.ViewModel.VisibleBookmarks));
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        fixture.ViewModel.SelectedVisibleBookmark = beta;
        fixture.ViewModel.BookmarkRenameLabel = "Beta draft";

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        Assert.Equal(
            beta.Bookmark.Id,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);

        fixture.ViewModel.SelectedVisibleBookmark =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == alpha.Bookmark.Id);
        Assert.Equal(
            "Alpha draft",
            fixture.ViewModel.BookmarkRenameLabel);
        fixture.ViewModel.SelectedVisibleBookmark =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == beta.Bookmark.Id);
        Assert.Equal(
            "Beta draft",
            fixture.ViewModel.BookmarkRenameLabel);
    }

    [Fact]
    public async Task Delayed_bookmark_refresh_keeps_latest_filter_selection_and_drafts()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Alpha";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Beta";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel alpha =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Alpha");
        EBookReaderBookmarkViewModel beta =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Label == "Beta");
        fixture.ViewModel.SelectedVisibleBookmark = beta;
        fixture.ViewModel.BookmarkRenameLabel = "Beta draft";
        var listStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseList = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.AfterNextListBookmarksAsync = async () =>
        {
            listStarted.TrySetResult();
            await releaseList.Task;
        };
        fixture.ViewModel.BookmarkLabel = "Gamma";

        Task add =
            fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await listStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        fixture.ViewModel.BookmarkFilterText = "alp";
        fixture.ViewModel.SelectedVisibleBookmark =
            Assert.Single(fixture.ViewModel.VisibleBookmarks);
        fixture.ViewModel.BookmarkRenameLabel = "Alpha newer draft";
        releaseList.TrySetResult();
        await add.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            "alp",
            fixture.ViewModel.BookmarkFilterText);
        EBookReaderBookmarkViewModel currentAlpha =
            Assert.Single(fixture.ViewModel.VisibleBookmarks);
        Assert.Equal(alpha.Bookmark.Id, currentAlpha.Bookmark.Id);
        Assert.Same(
            currentAlpha,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Same(
            currentAlpha,
            fixture.ViewModel.SelectedBookmark);
        Assert.Equal(
            "Alpha newer draft",
            fixture.ViewModel.BookmarkRenameLabel);

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        Assert.Equal(3, fixture.ViewModel.VisibleBookmarks.Count);
        Assert.Equal(
            currentAlpha.Bookmark.Id,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        fixture.ViewModel.SelectedVisibleBookmark =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == beta.Bookmark.Id);
        Assert.Equal(
            "Beta draft",
            fixture.ViewModel.BookmarkRenameLabel);
    }

    [Fact]
    public async Task Equal_row_refresh_rejects_empty_writeback_and_keeps_drafts_by_id()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel pageOne =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.PositionIndex0 == 0);
        EBookReaderBookmarkViewModel pageThree =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.PositionIndex0 == 2);
        fixture.ViewModel.SelectedVisibleBookmark = pageThree;
        fixture.ViewModel.BookmarkRenameLabel = "Cobalt";
        var listStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseList = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.AfterNextListBookmarksAsync = async () =>
        {
            listStarted.TrySetResult();
            await releaseList.Task;
        };

        Task rename =
            fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await listStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        fixture.ViewModel.BookmarkRenameLabel = "Sea";
        releaseList.TrySetResult();
        await rename.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        EBookReaderBookmarkViewModel currentPageThree =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == pageThree.Bookmark.Id);
        EBookReaderBookmarkViewModel currentPageOne =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == pageOne.Bookmark.Id);
        Assert.Equal("Cobalt", currentPageThree.Label);
        Assert.Same(
            currentPageThree,
            fixture.ViewModel.SelectedBookmark);
        Assert.Same(
            currentPageThree,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.NotSame(pageThree, fixture.ViewModel.SelectedBookmark);

        fixture.ViewModel.SelectedVisibleBookmark = null;
        Assert.Same(
            currentPageThree,
            fixture.ViewModel.SelectedBookmark);
        Assert.Same(
            currentPageThree,
            fixture.ViewModel.SelectedVisibleBookmark);

        fixture.ViewModel.SelectedVisibleBookmark = currentPageOne;
        Assert.Equal(
            "Blue",
            fixture.ViewModel.BookmarkRenameLabel);
        fixture.ViewModel.SelectedVisibleBookmark =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == currentPageThree.Bookmark.Id);
        Assert.Equal(
            "Sea",
            fixture.ViewModel.BookmarkRenameLabel);
    }

    [Fact]
    public async Task Delayed_rename_refresh_cannot_override_new_filter_selection()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            PdfBytes(),
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            pageCount: 3);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Alpha";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel pageThreeBlue =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.PositionIndex0 == 2);
        fixture.ViewModel.SelectedVisibleBookmark = pageThreeBlue;
        fixture.ViewModel.BookmarkRenameLabel = "Cobalt";
        var listStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseList = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.AfterNextListBookmarksAsync = async () =>
        {
            listStarted.TrySetResult();
            await releaseList.Task;
        };

        Task rename =
            fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);
        await listStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        fixture.ViewModel.BookmarkFilterText = "Alpha";
        EBookReaderBookmarkViewModel alpha =
            Assert.Single(fixture.ViewModel.VisibleBookmarks);
        fixture.ViewModel.SelectedVisibleBookmark = alpha;
        releaseList.TrySetResult();
        await rename.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        EBookReaderBookmarkViewModel currentAlpha =
            Assert.Single(fixture.ViewModel.VisibleBookmarks);
        Assert.Equal(alpha.Bookmark.Id, currentAlpha.Bookmark.Id);
        Assert.Equal(1, currentAlpha.Bookmark.PositionIndex0);
        Assert.Same(
            currentAlpha,
            fixture.ViewModel.SelectedBookmark);
        Assert.Same(
            currentAlpha,
            fixture.ViewModel.SelectedVisibleBookmark);
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.ViewModel.PageIndex);

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        EBookReaderBookmarkViewModel currentCobalt =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == pageThreeBlue.Bookmark.Id);
        Assert.Equal("Cobalt", currentCobalt.Label);
        fixture.ViewModel.SelectedVisibleBookmark = currentCobalt;
        Assert.Equal(
            "Cobalt",
            fixture.ViewModel.BookmarkRenameLabel);
    }

    [Fact]
    public async Task Delete_confirmation_is_rejected_after_filter_hide_and_reselect()
    {
        var store = new InMemoryBookmarkStore();
        var confirmation = new TestBookmarkDeleteConfirmation
        {
            Hold = true
        };
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            deleteConfirmation: confirmation);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Alpha";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel pageThreeBlue =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.PositionIndex0 == 2);
        fixture.ViewModel.SelectedVisibleBookmark = pageThreeBlue;

        Task delete =
            fixture.ViewModel.DeleteBookmarkCommand.ExecuteAsync(null);
        await confirmation.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        fixture.ViewModel.BookmarkFilterText = "Alpha";
        Assert.Single(fixture.ViewModel.VisibleBookmarks);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        fixture.ViewModel.SelectedVisibleBookmark =
            fixture.ViewModel.VisibleBookmarks.Single(item =>
                item.Bookmark.Id == pageThreeBlue.Bookmark.Id);
        confirmation.Release.TrySetResult();
        await delete.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(3, store.Count);
        Assert.Equal(
            pageThreeBlue.Bookmark.Id,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
    }

    [Fact]
    public async Task Bookmark_filter_rejects_overlong_text_without_matching()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = new string('a', 120);
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        string tooLong = string.Concat(
            new string('a', 128),
            "x");

        fixture.ViewModel.BookmarkFilterText = tooLong;

        Assert.True(fixture.ViewModel.IsBookmarkFilterTooLong);
        Assert.Empty(fixture.ViewModel.VisibleBookmarks);
        Assert.Equal(0, fixture.ViewModel.BookmarkMatchCount);
        Assert.Equal(1, fixture.ViewModel.BookmarkTotalCount);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.BookmarkNoMatchesVisibility);
        Assert.Contains(
            "128",
            fixture.ViewModel.BookmarkFilterNoMatchesText,
            StringComparison.Ordinal);

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        Assert.False(fixture.ViewModel.IsBookmarkFilterTooLong);
        Assert.Single(fixture.ViewModel.VisibleBookmarks);
    }

    [Fact]
    public async Task Pdf_bookmark_filter_uses_the_same_name_only_selection_contract()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            PdfBytes(),
            TestContext.Current.CancellationToken,
            bookmarkStore: store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Page One";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Page Two";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        int pageBeforeFilter = fixture.ViewModel.PageIndex;

        fixture.ViewModel.BookmarkFilterText = "page";
        Assert.Equal(2, fixture.ViewModel.VisibleBookmarks.Count);
        fixture.ViewModel.BookmarkFilterText = "two";
        EBookReaderBookmarkViewModel match =
            Assert.Single(fixture.ViewModel.VisibleBookmarks);
        Assert.Equal("Page Two", match.Label);
        Assert.Equal(pageBeforeFilter, fixture.ViewModel.PageIndex);
        fixture.ViewModel.SelectedVisibleBookmark = match;
        Assert.Equal(match.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(pageBeforeFilter, fixture.ViewModel.PageIndex);
    }

    [Fact]
    public async Task Pdf_bookmark_navigation_uses_physical_page_order_and_does_not_wrap()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            PdfBytes(),
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            pageCount: 5);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        await JumpToPositionAsync(fixture.ViewModel, 4);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await JumpToPositionAsync(fixture.ViewModel, 2);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel[] sourceRows =
            fixture.ViewModel.Bookmarks.ToArray();
        Assert.Equal(
            new[] { 3, 0, 1, 1 },
            sourceRows.Select(item => item.Bookmark.PositionIndex0));
        EBookReaderBookmarkViewModel[] expected = sourceRows
            .OrderBy(item => item.Bookmark.PositionIndex0)
            .ThenBy(item => item.Bookmark.Id)
            .ToArray();
        Assert.Equal(
            expected.Select(item => item.Bookmark.Id),
            fixture.ViewModel.VisibleBookmarks
                .Select(item => item.Bookmark.Id));
        EBookReaderBookmarkViewModel first = expected[0];
        EBookReaderBookmarkViewModel last = expected[^1];

        fixture.ViewModel.SelectedBookmark = null;
        Assert.Equal(
            Visibility.Collapsed,
            fixture.ViewModel.SelectedBookmarkPositionVisibility);
        Assert.True(fixture.ViewModel.CanGoToNextBookmark);
        Assert.True(fixture.ViewModel.CanGoToPreviousBookmark);

        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);

        Assert.Same(first, fixture.ViewModel.SelectedBookmark);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.False(fixture.ViewModel.CanGoToPreviousBookmark);
        Assert.True(fixture.ViewModel.CanGoToNextBookmark);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.SelectedBookmarkPositionVisibility);
        Assert.Contains(
            "1 of 4",
            fixture.ViewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        fixture.ViewModel.SelectedBookmark = null;
        await fixture.ViewModel.PreviousBookmarkCommand.ExecuteAsync(null);

        Assert.Same(last, fixture.ViewModel.SelectedBookmark);
        Assert.Equal(last.Bookmark.PositionIndex0, fixture.ViewModel.PageIndex);
        Assert.False(fixture.ViewModel.CanGoToNextBookmark);
        Assert.True(fixture.ViewModel.CanGoToPreviousBookmark);
        Assert.Contains(
            "4 of 4",
            fixture.ViewModel.SelectedBookmarkPositionText,
            StringComparison.Ordinal);

        EBookReaderBookmarkViewModel[] samePage = expected
            .Where(item => item.Bookmark.PositionIndex0 == 1)
            .ToArray();
        Assert.Equal(2, samePage.Length);
        fixture.ViewModel.SelectedBookmark = samePage[0];
        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(samePage[1].Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Equal(
            "Same",
            fixture.ViewModel.SelectedBookmark?.Label);
    }

    [Fact]
    public async Task Pdf_bookmark_navigation_walks_only_filtered_rows_without_auto_selection()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            PdfBytes(),
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            pageCount: 4);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.BookmarkLabel = "Alpha";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel alphaOne =
            Assert.Single(fixture.ViewModel.Bookmarks);
        await JumpToPositionAsync(fixture.ViewModel, 2);
        fixture.ViewModel.BookmarkLabel = "Beta";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel beta =
            Assert.Single(
                fixture.ViewModel.Bookmarks,
                item => item.Label == "Beta");
        await JumpToPositionAsync(fixture.ViewModel, 3);
        fixture.ViewModel.BookmarkLabel = "Alpha";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel alphaThree =
            Assert.Single(
                fixture.ViewModel.Bookmarks,
                item => item.Bookmark.PositionIndex0 == 2);

        fixture.ViewModel.SelectedBookmark = alphaOne;
        fixture.ViewModel.BookmarkFilterText = "Alpha";
        Assert.Equal(
            new[] { alphaOne.Bookmark.Id, alphaThree.Bookmark.Id },
            fixture.ViewModel.VisibleBookmarks.Select(
                item => item.Bookmark.Id));
        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(alphaThree.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.False(fixture.ViewModel.CanGoToNextBookmark);

        fixture.ViewModel.BookmarkFilterText = "Beta";
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        Assert.Null(fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            beta.Bookmark.Id,
            Assert.Single(fixture.ViewModel.VisibleBookmarks).Bookmark.Id);

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        Assert.Equal(3, fixture.ViewModel.VisibleBookmarks.Count);
        Assert.Equal(2, fixture.ViewModel.PageIndex);

        fixture.ViewModel.BookmarkFilterText = "Beta";
        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(beta.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(1, fixture.ViewModel.PageIndex);

        fixture.ViewModel.ClearBookmarkFilterCommand.Execute(null);
        Assert.Equal(beta.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
    }

    [Fact]
    public async Task Epub_bookmark_order_uses_spine_order_then_chapter_level_then_start_and_id()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>春🌱风，春🌱风。</p></body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        await JumpToPositionAsync(fixture.ViewModel, 3);
        fixture.ViewModel.ObserveChapterTextSelection(0, 0);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel chapterThree =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing chapter three bookmark.");

        await JumpToPositionAsync(fixture.ViewModel, 2);
        int first = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            StringComparison.Ordinal);
        int second = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            first + "春🌱风".Length,
            StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.True(second > first);
        fixture.ViewModel.ObserveChapterTextSelection(
            second,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel laterOne =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing first later bookmark.");

        fixture.ViewModel.ObserveChapterTextSelection(0, 0);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel chapterTwoLevel =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing chapter two bookmark.");

        fixture.ViewModel.ObserveChapterTextSelection(
            first,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel early =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing early bookmark.");

        fixture.ViewModel.ObserveChapterTextSelection(
            second,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel laterTwo =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing second later bookmark.");

        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.ObserveChapterTextSelection(0, 0);
        fixture.ViewModel.BookmarkLabel = "Other";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel chapterOne =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing chapter one bookmark.");

        await JumpToPositionAsync(fixture.ViewModel, 2);
        fixture.ViewModel.ObserveChapterTextSelection(0, 0);
        fixture.ViewModel.BookmarkLabel = "Same";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel lastAddedLevel =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing later chapter-level bookmark.");
        _ = lastAddedLevel;

        EBookReaderBookmarkViewModel[] sourceRows =
            fixture.ViewModel.Bookmarks.ToArray();
        Assert.Equal(
            new[]
            {
                chapterThree.Bookmark.Id,
                laterOne.Bookmark.Id,
                chapterTwoLevel.Bookmark.Id,
                early.Bookmark.Id,
                laterTwo.Bookmark.Id,
                chapterOne.Bookmark.Id,
                lastAddedLevel.Bookmark.Id
            },
            sourceRows.Select(item => item.Bookmark.Id));
        EBookReaderBookmarkViewModel[] levels =
            new[] { chapterTwoLevel, lastAddedLevel }
                .OrderBy(item => item.Bookmark.Id)
                .ToArray();
        EBookReaderBookmarkViewModel[] later = new[] { laterOne, laterTwo }
            .OrderBy(item => item.Bookmark.Id)
            .ToArray();
        Assert.Equal(
            new[]
            {
                chapterOne.Bookmark.Id,
                levels[0].Bookmark.Id,
                levels[1].Bookmark.Id,
                early.Bookmark.Id,
                later[0].Bookmark.Id,
                later[1].Bookmark.Id,
                chapterThree.Bookmark.Id
            },
            fixture.ViewModel.VisibleBookmarks.Select(
                item => item.Bookmark.Id));

        fixture.ViewModel.BookmarkFilterText = "Same";
        Assert.Equal(
            new[]
            {
                levels[0].Bookmark.Id,
                levels[1].Bookmark.Id,
                early.Bookmark.Id,
                later[0].Bookmark.Id,
                later[1].Bookmark.Id,
                chapterThree.Bookmark.Id
            },
            fixture.ViewModel.VisibleBookmarks.Select(
                item => item.Bookmark.Id));
    }

    [Fact]
    public async Task Epub_adjacent_bookmarks_keep_draft_and_highlight_without_writing()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>春🌱风，春🌱风。</p></body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await JumpToPositionAsync(fixture.ViewModel, 2);
        int first = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            StringComparison.Ordinal);
        int second = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            first + "春🌱风".Length,
            StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.True(second > first);

        fixture.ViewModel.ObserveChapterTextSelection(
            first,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel earlier =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing earlier selection bookmark.");
        fixture.ViewModel.ObserveChapterTextSelection(
            second,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel later =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing later selection bookmark.");

        fixture.ViewModel.ObserveChapterTextSelection(0, 0);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel chapterLevel =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing chapter-level bookmark.");
        Guid earlierId = earlier.Bookmark.Id;
        Guid laterId = later.Bookmark.Id;
        Guid chapterLevelId = chapterLevel.Bookmark.Id;
        earlier = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == earlierId);
        later = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == laterId);
        chapterLevel = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == chapterLevelId);
        EBookReaderBookmarkViewModel earlierBeforeRefresh = earlier;
        EBookReaderBookmarkViewModel laterBeforeRefresh = later;
        fixture.ViewModel.SelectedBookmark = earlier;
        fixture.ViewModel.BookmarkRenameLabel = "Green";
        fixture.ViewModel.BookmarkFilterText = "Blue";
        Assert.Equal(3, fixture.ViewModel.VisibleBookmarks.Count);
        fixture.ViewModel.SelectedBookmark = chapterLevel;
        fixture.ViewModel.BookmarkRenameLabel = "Muted";
        await fixture.ViewModel.RenameBookmarkCommand.ExecuteAsync(null);

        Assert.Equal("Blue", fixture.ViewModel.BookmarkFilterText);
        Assert.Equal(2, fixture.ViewModel.VisibleBookmarks.Count);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        earlier = fixture.ViewModel.VisibleBookmarks.Single(
            item => item.Bookmark.Id == earlierId);
        later = fixture.ViewModel.VisibleBookmarks.Single(
            item => item.Bookmark.Id == laterId);
        Assert.NotSame(earlierBeforeRefresh, earlier);
        Assert.NotSame(laterBeforeRefresh, later);
        fixture.ViewModel.SelectedBookmark = earlier;
        Assert.Equal("Green", fixture.ViewModel.BookmarkRenameLabel);
        int writesBefore =
            store.RenameCallCount + store.DeleteCallCount;
        Assert.True(fixture.ViewModel.NextBookmarkCommand.CanExecute(null));

        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(later.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Same(later, fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal(second, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal("春🌱风".Length, fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal("Blue", fixture.ViewModel.BookmarkRenameLabel);
        Assert.Contains(
            "restored",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.True(
            fixture.ViewModel.PreviousBookmarkCommand.CanExecute(null));

        await fixture.ViewModel.PreviousBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(earlier.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Same(earlier, fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal(first, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal("春🌱风".Length, fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal("Green", fixture.ViewModel.BookmarkRenameLabel);
        Assert.Equal(2, fixture.ViewModel.VisibleBookmarks.Count);
        Assert.Equal(
            "Blue",
            fixture.ViewModel.Bookmarks.Single(
                item => item.Bookmark.Id == earlierId).Label);
        Assert.Equal(
            "Blue",
            fixture.ViewModel.Bookmarks.Single(
                item => item.Bookmark.Id == laterId).Label);
        Assert.Equal(
            "Muted",
            fixture.ViewModel.Bookmarks.Single(
                item => item.Bookmark.Id == chapterLevelId).Label);
        Assert.Equal(
            writesBefore,
            store.RenameCallCount + store.DeleteCallCount);
        Assert.Equal(3, store.Count);
    }

    [Fact]
    public async Task Epub_same_start_different_length_bookmarks_restore_exact_ranges()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>春🌱风，春🌱风。</p></body></html>";
        const string shorter = "春🌱风";
        const string longer = "春🌱风，";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await JumpToPositionAsync(fixture.ViewModel, 2);
        int start = fixture.ViewModel.ChapterText.IndexOf(
            shorter,
            StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Equal(
            longer,
            fixture.ViewModel.ChapterText.Substring(start, longer.Length));

        fixture.ViewModel.ObserveChapterTextSelection(
            start,
            shorter.Length);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel shortBookmark =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing short selection bookmark.");
        fixture.ViewModel.ObserveChapterTextSelection(
            start,
            longer.Length);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel longBookmark =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing long selection bookmark.");
        shortBookmark = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == shortBookmark.Bookmark.Id);
        longBookmark = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == longBookmark.Bookmark.Id);
        EBookReaderBookmarkViewModel[] ordered =
            new[] { shortBookmark, longBookmark }
                .OrderBy(item => item.Bookmark.Id)
                .ToArray();
        Assert.Equal(
            ordered.Select(item => item.Bookmark.Id),
            fixture.ViewModel.VisibleBookmarks.Select(
                item => item.Bookmark.Id));
        fixture.ViewModel.SelectedBookmark = ordered[0];

        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);

        EBookReaderBookmarkSelection firstTarget =
            Assert.IsType<EBookReaderBookmarkSelection>(
                ordered[1].Bookmark.Selection);
        Assert.Same(ordered[1], fixture.ViewModel.SelectedBookmark);
        Assert.Equal(start, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(firstTarget.Length, fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            firstTarget.Length == shorter.Length ? shorter : longer,
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.False(fixture.ViewModel.CanGoToNextBookmark);

        await fixture.ViewModel.PreviousBookmarkCommand.ExecuteAsync(null);

        EBookReaderBookmarkSelection secondTarget =
            Assert.IsType<EBookReaderBookmarkSelection>(
                ordered[0].Bookmark.Selection);
        Assert.Same(ordered[0], fixture.ViewModel.SelectedBookmark);
        Assert.Equal(start, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(secondTarget.Length, fixture.ViewModel.ChapterSelectionLength);
        Assert.NotEqual(shortBookmark.Bookmark.Selection!.Length,
            longBookmark.Bookmark.Selection!.Length);
        Assert.Equal(
            secondTarget.Length == shorter.Length ? shorter : longer,
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.False(fixture.ViewModel.CanGoToPreviousBookmark);
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public async Task Epub_adjacent_navigation_clears_old_selection_and_stops_on_invalid_selection()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>春🌱风，春🌱风。</p></body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await JumpToPositionAsync(fixture.ViewModel, 2);
        int first = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            StringComparison.Ordinal);
        int second = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            first + "春🌱风".Length,
            StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.True(second > first);

        fixture.ViewModel.ObserveChapterTextSelection(0, 0);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel level =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing chapter-level bookmark.");
        fixture.ViewModel.ObserveChapterTextSelection(
            first,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel early =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing valid selection bookmark.");
        fixture.ViewModel.ObserveChapterTextSelection(
            second,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel invalid =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing invalid selection bookmark.");
        await JumpToPositionAsync(fixture.ViewModel, 3);
        fixture.ViewModel.ObserveChapterTextSelection(0, 0);
        fixture.ViewModel.BookmarkLabel = "Blue";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel tail =
            fixture.ViewModel.SelectedBookmark
            ?? throw new InvalidOperationException("Missing tail bookmark.");
        Assert.True(store.CorruptSelectionDigest(invalid.Bookmark.Id));
        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        level = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == level.Bookmark.Id);
        early = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == early.Bookmark.Id);
        invalid = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == invalid.Bookmark.Id);
        tail = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == tail.Bookmark.Id);

        fixture.ViewModel.SelectedBookmark = early;
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Equal(first, fixture.ViewModel.ChapterSelectionStart);

        await fixture.ViewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(level.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(string.Empty, fixture.ViewModel.BookmarkNotice);

        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(early.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(first, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal("春🌱风".Length, fixture.ViewModel.ChapterSelectionLength);

        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(invalid.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.NotEqual(tail.Bookmark.PositionIndex0, fixture.ViewModel.PageIndex);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Contains(
            "no longer matches",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, store.Count);
    }

    [Fact]
    public async Task Epub_adjacent_retry_reaches_failed_target_and_restores_selection()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>Middle Target 春🌱风 tail.</p></body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Origin";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid originId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing origin bookmark selection.");

        await JumpToPositionAsync(fixture.ViewModel, 2);
        int targetStart = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            StringComparison.Ordinal);
        Assert.True(targetStart >= 0);
        fixture.ViewModel.ObserveChapterTextSelection(
            targetStart,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Target";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid targetId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing target bookmark selection.");
        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == originId);
        int readsBefore = fixture.Reader.ChapterReadCount;
        int writesBefore =
            store.RenameCallCount + store.DeleteCallCount;
        fixture.Reader.FailNextCompletedChapterRead = true;

        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(
            targetId,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "First readable",
            fixture.ViewModel.ChapterText,
            StringComparison.Ordinal);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.True(fixture.ViewModel.CanRetry);
        Assert.NotEqual(
            string.Empty,
            fixture.ViewModel.ErrorMessage);
        Assert.Contains(
            "no longer available",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            readsBefore + 1,
            fixture.Reader.ChapterReadCount);

        await fixture.ViewModel.RetryCommand.ExecuteAsync(null);

        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "Middle Target",
            fixture.ViewModel.ChapterText,
            StringComparison.Ordinal);
        Assert.Equal(
            targetStart,
            fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(
            "春🌱风".Length,
            fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            "春🌱风",
            fixture.ViewModel.ChapterText.Substring(
                targetStart,
                "春🌱风".Length));
        Assert.Equal(
            targetId,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Same(
            fixture.ViewModel.SelectedBookmark,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.ErrorMessage);
        Assert.Contains(
            "restored",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            readsBefore + 2,
            fixture.Reader.ChapterReadCount);
        Assert.Equal(
            writesBefore,
            store.RenameCallCount + store.DeleteCallCount);
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public async Task Epub_adjacent_retry_filter_change_does_not_publish_late_target()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>Middle FilterTarget marker.</p></body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Base";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid originId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing origin bookmark selection.");
        await JumpToPositionAsync(fixture.ViewModel, 2);
        fixture.ViewModel.BookmarkLabel = "Bean";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid targetId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing target bookmark selection.");
        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == originId);
        fixture.Reader.FailNextCompletedChapterRead = true;
        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.True(fixture.ViewModel.CanRetry);

        var retryReadStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRetryRead = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.InterceptNextCompletedChapterReadAsync =
            async _ =>
            {
                retryReadStarted.TrySetResult();
                await releaseRetryRead.Task;
            };
        Task retryTask =
            fixture.ViewModel.RetryCommand.ExecuteAsync(null);
        try
        {
            await retryReadStarted.Task.WaitAsync(
                TestContext.Current.CancellationToken);
            fixture.ViewModel.BookmarkFilterText = "Bean";
        }
        finally
        {
            releaseRetryRead.TrySetResult();
        }
        await retryTask;

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "First readable",
            fixture.ViewModel.ChapterText,
            StringComparison.Ordinal);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.ErrorMessage);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.BookmarkNotice);
        Assert.Equal(
            targetId,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Same(
            fixture.ViewModel.SelectedBookmark,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Single(fixture.ViewModel.VisibleBookmarks);
        Assert.False(fixture.ViewModel.IsLoading);
    }

    [Fact]
    public async Task Epub_adjacent_retry_close_during_read_does_not_publish_late_target()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>Middle CloseTarget marker.</p></body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Origin";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid originId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing origin bookmark selection.");
        await JumpToPositionAsync(fixture.ViewModel, 2);
        fixture.ViewModel.BookmarkLabel = "Target";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == originId);
        fixture.Reader.FailNextCompletedChapterRead = true;
        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.True(fixture.ViewModel.CanRetry);

        var retryReadStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRetryRead = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.InterceptNextCompletedChapterReadAsync =
            async _ =>
            {
                retryReadStarted.TrySetResult();
                await releaseRetryRead.Task;
            };
        Task retryTask =
            fixture.ViewModel.RetryCommand.ExecuteAsync(null);
        Task closeTask = Task.CompletedTask;
        try
        {
            await retryReadStarted.Task.WaitAsync(
                TestContext.Current.CancellationToken);
            closeTask = fixture.ViewModel.CloseAsync(
                TestContext.Current.CancellationToken);
        }
        finally
        {
            releaseRetryRead.TrySetResult();
        }
        await retryTask;
        await closeTask;

        Assert.False(fixture.ViewModel.IsOpen);
        Assert.False(fixture.ViewModel.IsLoading);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.ErrorMessage);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.BookmarkNotice);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.ChapterText);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
    }

    [Fact]
    public async Task Epub_adjacent_retry_does_not_clear_a_newer_bookmark_notice()
    {
        const string middle =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>Middle NewNoticeTarget 春🌱风 tail.</p></body></html>";
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, middleXhtml: middle),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        int originStart = fixture.ViewModel.ChapterText.IndexOf(
            "First",
            StringComparison.Ordinal);
        Assert.True(originStart >= 0);
        fixture.ViewModel.ObserveChapterTextSelection(
            originStart,
            "First".Length);
        fixture.ViewModel.BookmarkLabel = "Origin";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid originId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing origin bookmark selection.");
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);

        await JumpToPositionAsync(fixture.ViewModel, 2);
        int targetStart = fixture.ViewModel.ChapterText.IndexOf(
            "春🌱风",
            StringComparison.Ordinal);
        Assert.True(targetStart >= 0);
        fixture.ViewModel.ObserveChapterTextSelection(
            targetStart,
            "春🌱风".Length);
        fixture.ViewModel.BookmarkLabel = "Target";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid targetId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing target bookmark selection.");
        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == originId);
        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);
        int presentationVersion =
            fixture.ViewModel.ChapterSelectionVersion;
        fixture.Reader.FailNextCompletedChapterRead = true;
        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.Equal(
            targetId,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.True(fixture.ViewModel.CanRetry);

        var retryReadStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRetryRead = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.InterceptNextCompletedChapterReadAsync =
            async _ =>
            {
                retryReadStarted.TrySetResult();
                await releaseRetryRead.Task;
            };
        Task retryTask =
            fixture.ViewModel.RetryCommand.ExecuteAsync(null);
        string newerNotice;
        int versionAfterNewerNotice;
        try
        {
            await retryReadStarted.Task.WaitAsync(
                TestContext.Current.CancellationToken);
            fixture.ViewModel.RejectBookmarkSelectionPresentation(
                presentationVersion);
            newerNotice = fixture.ViewModel.BookmarkNotice;
            versionAfterNewerNotice =
                fixture.ViewModel.ChapterSelectionVersion;
            Assert.NotEqual(string.Empty, newerNotice);
            Assert.Contains(
                "no longer matches",
                newerNotice,
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            releaseRetryRead.TrySetResult();
        }
        await retryTask;

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "First readable",
            fixture.ViewModel.ChapterText,
            StringComparison.Ordinal);
        Assert.Equal(newerNotice, fixture.ViewModel.BookmarkNotice);
        Assert.Equal(
            versionAfterNewerNotice,
            fixture.ViewModel.ChapterSelectionVersion);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.ErrorMessage);
        Assert.Equal(
            targetId,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
    }

    [Fact]
    public async Task Pdf_adjacent_navigation_does_not_claim_a_failed_target_page()
    {
        byte[] pdf = PdfBytes();
        string pdfSha = Convert.ToHexString(SHA256.HashData(pdf));
        var store = new InMemoryBookmarkStore();
        var images = new SwitchablePageImageFactory();
        var progress = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            pdf,
            TestContext.Current.CancellationToken,
            progressStore: progress,
            pageImageFactory: images,
            bookmarkStore: store,
            pageCount: 5);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Start";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel start =
            Assert.Single(fixture.ViewModel.Bookmarks);
        await JumpToPositionAsync(fixture.ViewModel, 3);
        fixture.ViewModel.BookmarkLabel = "Target";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel target =
            Assert.Single(
                fixture.ViewModel.Bookmarks,
                item => item.Label == "Target");
        await JumpToPositionAsync(fixture.ViewModel, 1);
        start = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == start.Bookmark.Id);
        target = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == target.Bookmark.Id);
        fixture.ViewModel.SelectedBookmark = start;
        ImageSource? startImage = fixture.ViewModel.PageImage;
        Assert.NotNull(startImage);
        Assert.Equal(
            start.Bookmark.PositionIndex0,
            fixture.ViewModel.PageIndex);
        Assert.Equal(
            start.Bookmark.PositionIndex0,
            progress.Get(
                AssetId,
                pdf.LongLength,
                pdfSha,
                EBookFormat.Pdf)?.PositionIndex0);
        int savesBeforeFailure = progress.SaveCallCount;
        images.FailNext = true;

        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(target.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(start.Bookmark.PositionIndex0, fixture.ViewModel.PageIndex);
        Assert.Same(startImage, fixture.ViewModel.PageImage);
        Assert.True(fixture.ViewModel.CanRetry);
        Assert.NotEqual(string.Empty, fixture.ViewModel.ErrorMessage);
        Assert.Contains(
            "no longer available",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(savesBeforeFailure, progress.SaveCallCount);
        Assert.Equal(
            start.Bookmark.PositionIndex0,
            progress.Get(
                AssetId,
                pdf.LongLength,
                pdfSha,
                EBookFormat.Pdf)?.PositionIndex0);

        await fixture.ViewModel.RetryCommand.ExecuteAsync(null);

        Assert.Equal(target.Bookmark.PositionIndex0, fixture.ViewModel.PageIndex);
        Assert.NotNull(fixture.ViewModel.PageImage);
        Assert.NotSame(startImage, fixture.ViewModel.PageImage);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(string.Empty, fixture.ViewModel.ErrorMessage);
        Assert.Equal(string.Empty, fixture.ViewModel.BookmarkNotice);
        Assert.Equal(
            target.Bookmark.Id,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Same(
            fixture.ViewModel.SelectedBookmark,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal(
            target.Bookmark.PositionIndex0,
            progress.Get(
                AssetId,
                pdf.LongLength,
                pdfSha,
                EBookFormat.Pdf)?.PositionIndex0);

        ImageSource? targetImage = fixture.ViewModel.PageImage;
        start = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == start.Bookmark.Id);
        Assert.True(fixture.ViewModel.PreviousBookmarkCommand.CanExecute(null));
        var notifications = new HashSet<string>(StringComparer.Ordinal);
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName is not null)
                notifications.Add(args.PropertyName);
        };
        fixture.ViewModel.PropertyChanged += handler;
        try
        {
            await fixture.ViewModel.PreviousBookmarkCommand.ExecuteAsync(null);
        }
        finally
        {
            fixture.ViewModel.PropertyChanged -= handler;
        }
        Assert.Equal(start.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.NotNull(fixture.ViewModel.PageImage);
        Assert.NotSame(targetImage, fixture.ViewModel.PageImage);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(string.Empty, fixture.ViewModel.ErrorMessage);
        Assert.Contains(nameof(EBookPdfReaderViewModel.PageImage), notifications);
        Assert.Contains(nameof(EBookPdfReaderViewModel.PageVisibility), notifications);
        Assert.Contains(nameof(EBookPdfReaderViewModel.PdfRotationText), notifications);
    }

    [Fact]
    public async Task Pdf_adjacent_retry_filter_change_does_not_publish_late_image()
    {
        byte[] pdf = PdfBytes();
        string pdfSha = Convert.ToHexString(SHA256.HashData(pdf));
        var store = new InMemoryBookmarkStore();
        var images = new SwitchablePageImageFactory();
        var progress = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            pdf,
            TestContext.Current.CancellationToken,
            progressStore: progress,
            pageImageFactory: images,
            bookmarkStore: store,
            pageCount: 5);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Start";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid startId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing start bookmark selection.");
        await JumpToPositionAsync(fixture.ViewModel, 4);
        fixture.ViewModel.BookmarkLabel = "Target";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Guid targetId =
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id
            ?? throw new InvalidOperationException(
                "Missing target bookmark selection.");
        int targetIndex0 = fixture.ViewModel.PageIndex;
        await JumpToPositionAsync(fixture.ViewModel, 1);
        fixture.ViewModel.SelectedBookmark =
            fixture.ViewModel.Bookmarks.Single(item =>
                item.Bookmark.Id == startId);
        ImageSource? startImage = fixture.ViewModel.PageImage;
        Assert.NotNull(startImage);
        int savesAfterReturnToStart = progress.SaveCallCount;
        images.FailNext = true;
        await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        Assert.True(fixture.ViewModel.CanRetry);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Same(startImage, fixture.ViewModel.PageImage);
        Assert.Contains(
            "no longer available",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(savesAfterReturnToStart, progress.SaveCallCount);
        Assert.Equal(
            0,
            progress.Get(
                AssetId,
                pdf.LongLength,
                pdfSha,
                EBookFormat.Pdf)?.PositionIndex0);

        images.HoldNext = true;
        Task retryTask =
            fixture.ViewModel.RetryCommand.ExecuteAsync(null);
        try
        {
            await images.HoldStarted.Task.WaitAsync(
                TestContext.Current.CancellationToken);
            fixture.ViewModel.BookmarkFilterText = "Target";
        }
        finally
        {
            images.ReleaseHeld.TrySetResult();
        }
        await retryTask;

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Same(startImage, fixture.ViewModel.PageImage);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.ErrorMessage);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.BookmarkNotice);
        Assert.Equal(
            targetId,
            fixture.ViewModel.SelectedBookmark?.Bookmark.Id);
        Assert.Same(
            fixture.ViewModel.SelectedBookmark,
            fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Single(fixture.ViewModel.VisibleBookmarks);
        Assert.False(fixture.ViewModel.IsLoading);
        Assert.Equal(savesAfterReturnToStart, progress.SaveCallCount);
        Assert.Equal(
            0,
            progress.Get(
                AssetId,
                pdf.LongLength,
                pdfSha,
                EBookFormat.Pdf)?.PositionIndex0);

        await fixture.ViewModel.JumpToBookmarkCommand.ExecuteAsync(null);

        Assert.Equal(targetIndex0, fixture.ViewModel.PageIndex);
        Assert.NotNull(fixture.ViewModel.PageImage);
        Assert.NotSame(startImage, fixture.ViewModel.PageImage);
        Assert.False(fixture.ViewModel.CanRetry);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.ErrorMessage);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.BookmarkNotice);
        Assert.Equal(
            targetIndex0,
            progress.Get(
                AssetId,
                pdf.LongLength,
                pdfSha,
                EBookFormat.Pdf)?.PositionIndex0);
    }

    [Fact]
    public async Task Pdf_adjacent_navigation_aborts_when_selection_notification_changes_target()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreatePdfAsync(
            PdfBytes(),
            TestContext.Current.CancellationToken,
            bookmarkStore: store,
            pageCount: 4);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "A";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel first =
            Assert.Single(fixture.ViewModel.Bookmarks);
        await JumpToPositionAsync(fixture.ViewModel, 4);
        fixture.ViewModel.BookmarkLabel = "B";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel second =
            Assert.Single(
                fixture.ViewModel.Bookmarks,
                item => item.Label == "B");
        await JumpToPositionAsync(fixture.ViewModel, 1);
        first = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == first.Bookmark.Id);
        second = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == second.Bookmark.Id);
        fixture.ViewModel.SelectedBookmark = first;
        bool reentered = false;
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (!reentered
                && args.PropertyName == nameof(EBookPdfReaderViewModel.SelectedBookmark)
                && ReferenceEquals(fixture.ViewModel.SelectedBookmark, second))
            {
                reentered = true;
                fixture.ViewModel.SelectedBookmark = first;
            }
        };
        fixture.ViewModel.PropertyChanged += handler;
        try
        {
            await fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        }
        finally
        {
            fixture.ViewModel.PropertyChanged -= handler;
        }

        Assert.True(reentered);
        Assert.Equal(first.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
        Assert.Same(first, fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(string.Empty, fixture.ViewModel.BookmarkNotice);
    }

    [Fact]
    public async Task Epub_adjacent_navigation_late_chapter_read_cannot_publish_after_filter_change()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "First";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel first =
            Assert.Single(fixture.ViewModel.Bookmarks);
        await JumpToPositionAsync(fixture.ViewModel, 3);
        fixture.ViewModel.BookmarkLabel = "Second";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel second =
            Assert.Single(
                fixture.ViewModel.Bookmarks,
                item => item.Label == "Second");
        await JumpToPositionAsync(fixture.ViewModel, 1);
        first = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == first.Bookmark.Id);
        second = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == second.Bookmark.Id);
        fixture.ViewModel.SelectedBookmark = first;
        fixture.Reader.HoldNextCompletedChapterRead = true;

        Task navigation =
            fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        await fixture.Reader.ReadHeld.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        fixture.ViewModel.BookmarkFilterText = "First";
        fixture.Reader.ReleaseHeld.TrySetResult();
        await navigation.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "First readable",
            fixture.ViewModel.ChapterText,
            StringComparison.Ordinal);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        Assert.Null(fixture.ViewModel.SelectedVisibleBookmark);
        Assert.Same(
            first,
            Assert.Single(fixture.ViewModel.VisibleBookmarks));
        Assert.Equal(string.Empty, fixture.ViewModel.BookmarkNotice);
        Assert.NotEqual(second.Bookmark.Id, fixture.ViewModel.SelectedBookmark?.Id);
    }

    [Fact]
    public async Task Epub_adjacent_navigation_late_chapter_read_cannot_publish_after_close()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "First";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel first =
            Assert.Single(fixture.ViewModel.Bookmarks);
        await JumpToPositionAsync(fixture.ViewModel, 3);
        fixture.ViewModel.BookmarkLabel = "Second";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        await JumpToPositionAsync(fixture.ViewModel, 1);
        first = fixture.ViewModel.Bookmarks.Single(
            item => item.Bookmark.Id == first.Bookmark.Id);
        fixture.ViewModel.SelectedBookmark = first;
        fixture.Reader.HoldNextCompletedChapterRead = true;

        Task navigation =
            fixture.ViewModel.NextBookmarkCommand.ExecuteAsync(null);
        await fixture.Reader.ReadHeld.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task close = fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        fixture.Reader.ReleaseHeld.TrySetResult();
        await Task.WhenAll(
            navigation.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken),
            close.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken));

        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Null(fixture.ViewModel.SelectedBookmark);
        Assert.Empty(fixture.ViewModel.Bookmarks);
        Assert.Empty(fixture.ViewModel.VisibleBookmarks);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(string.Empty, fixture.ViewModel.ChapterText);
    }

    [Fact]
    public async Task Bookmark_store_failure_does_not_block_reading()
    {
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken,
            new ThrowingBookmarkStore());

        EBookReaderOpenTicket? ticket = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);

        Assert.NotNull(ticket);
        Assert.True(fixture.ViewModel.IsOpen);
        Assert.True(fixture.ViewModel.ChapterVisibility == Visibility.Visible);
        Assert.Empty(fixture.ViewModel.Bookmarks);
        Assert.False(string.IsNullOrWhiteSpace(
            fixture.ViewModel.BookmarkNotice));
        fixture.ViewModel.BookmarkLabel = "Cannot save";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        Assert.Contains(
            "could not be completed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Cannot save", fixture.ViewModel.BookmarkLabel);
    }

    [Fact]
    public async Task Bookmark_refresh_lease_loss_after_open_await_keeps_document_readable()
    {
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken,
            new InMemoryBookmarkStore());
        fixture.Reader.AfterNextListBookmarksAsync =
            () => fixture.ReadUse.DisposeAsync().AsTask();

        EBookReaderOpenTicket? ticket = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);

        Assert.NotNull(ticket);
        Assert.True(fixture.ViewModel.IsOpen);
        Assert.True(fixture.ViewModel.ChapterVisibility == Visibility.Visible);
        Assert.False(string.IsNullOrWhiteSpace(
            fixture.ViewModel.BookmarkNotice));
    }

    [Fact]
    public async Task Bookmark_add_post_commit_refresh_lease_loss_is_contained()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.Reader.AfterNextListBookmarksAsync =
            () => fixture.ReadUse.DisposeAsync().AsTask();
        fixture.ViewModel.BookmarkLabel = "Committed before refresh";

        Exception? commandFailure = await Record.ExceptionAsync(
            () => fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null));

        Assert.Null(commandFailure);
        Assert.Equal(1, store.Count);
        Assert.Contains(
            "completed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "could not be refreshed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.BookmarkLabel);
    }

    [Fact]
    public async Task Bookmark_delete_post_commit_refresh_lease_loss_is_contained()
    {
        var store = new InMemoryBookmarkStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true),
            TestContext.Current.CancellationToken,
            store);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.BookmarkLabel = "Delete after commit";
        await fixture.ViewModel.AddBookmarkCommand.ExecuteAsync(null);
        EBookReaderBookmarkViewModel selected =
            Assert.Single(fixture.ViewModel.Bookmarks);
        fixture.ViewModel.SelectedBookmark = selected;
        fixture.Reader.AfterNextListBookmarksAsync =
            () => fixture.ReadUse.DisposeAsync().AsTask();

        Exception? commandFailure = await Record.ExceptionAsync(
            () => fixture.ViewModel.DeleteBookmarkCommand.ExecuteAsync(null));

        Assert.Null(commandFailure);
        Assert.Equal(0, store.Count);
        Assert.Contains(
            "completed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "could not be refreshed",
            fixture.ViewModel.BookmarkNotice,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unsupported_and_no_text_epub_chapters_cannot_save_bookmarks()
    {
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken,
            new InMemoryBookmarkStore());
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        Assert.False(fixture.ViewModel.AddBookmarkCommand.CanExecute(null));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.False(fixture.ViewModel.AddBookmarkCommand.CanExecute(null));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.True(fixture.ViewModel.AddBookmarkCommand.CanExecute(null));
    }

    [Fact]
    public async Task Session_from_another_reader_service_is_rejected_cross_host()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture first = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            new InMemoryBookmarkStore());
        await using ReaderFixture second = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            new InMemoryBookmarkStore());
        Assert.NotNull(await first.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.NotNull(await second.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        EBookReaderSession foreign =
            second.Reader.LastSession
            ?? throw new InvalidOperationException("Missing second session.");

        Task<IReadOnlyList<EBookReaderBookmark>> read =
            first.Reader.ListBookmarksAsync(
                foreign,
                TestContext.Current.CancellationToken);
        Task<EBookReaderBookmarkAddResult> add =
            first.Reader.AddBookmarkAsync(
                foreign,
                0,
                3,
                "Foreign",
                TestContext.Current.CancellationToken);
        Task<EBookReaderBookmarkDeleteResult> delete =
            first.Reader.DeleteBookmarkAsync(
            foreign,
            new EBookReaderBookmark(
                Guid.NewGuid(),
                0,
                3,
                "Foreign",
                DateTimeOffset.UtcNow),
            TestContext.Current.CancellationToken);
        Task<EBookReaderProgress?> getProgress =
            first.Reader.GetProgressAsync(
                foreign,
                TestContext.Current.CancellationToken);
        Task<EBookReaderProgressSaveResult> saveProgress =
            first.Reader.SaveProgressAsync(
                foreign,
                0,
                3,
                TestContext.Current.CancellationToken);

        foreach (Task task in new Task[]
                 {
                     read,
                     add,
                     delete,
                     getProgress,
                     saveProgress
                 })
        {
            EBookReaderException error =
                await Assert.ThrowsAsync<EBookReaderException>(
                    async () => await task);
            Assert.Equal(
                "ebook.reader.session_owner_mismatch",
                error.Code);
        }

        EBookReaderBookmarkAddResult added =
            await second.Reader.AddBookmarkAsync(
                foreign,
                0,
                3,
                "Owned",
                TestContext.Current.CancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, added.Status);
    }

    [Fact]
    public async Task Epub_reading_order_input_validates_and_skips_duplicate_navigation()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            "Reading-order chapter (1–3)",
            fixture.ViewModel.NavigationPositionLabel);
        Assert.Equal(
            "Go to chapter",
            fixture.ViewModel.NavigationPositionActionText);

        int readsBeforeTyping = fixture.Reader.ChapterReadCount;
        fixture.ViewModel.NavigationPositionText = "2";
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(readsBeforeTyping, fixture.Reader.ChapterReadCount);

        await fixture.ViewModel.JumpToNavigationPositionCommand.ExecuteAsync(
            null);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Contains("no readable text", fixture.ViewModel.ChapterNotice);
        Assert.Equal(
            readsBeforeTyping + 1,
            fixture.Reader.ChapterReadCount);

        int readsAfterSuccess = fixture.Reader.ChapterReadCount;
        fixture.ViewModel.NavigationPositionText = "2";
        await fixture.ViewModel.JumpToNavigationPositionCommand.ExecuteAsync(
            null);
        Assert.Equal(readsAfterSuccess, fixture.Reader.ChapterReadCount);

        foreach (string invalid in new[]
                 {
                     string.Empty,
                     "0",
                     "4",
                     "-1",
                     "1.5",
                     "abc",
                     "99999999999"
                 })
        {
            fixture.ViewModel.NavigationPositionText = invalid;
            await fixture.ViewModel.JumpToNavigationPositionCommand.ExecuteAsync(
                null);
            Assert.Equal(1, fixture.ViewModel.PageIndex);
            Assert.Equal(
                readsAfterSuccess,
                fixture.Reader.ChapterReadCount);
            Assert.Contains(
                "1 to 3",
                fixture.ViewModel.NavigationPositionNotice);
        }

        fixture.ViewModel.NavigationPositionText = "00000000003";
        await fixture.ViewModel.JumpToNavigationPositionCommand.ExecuteAsync(
            null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
        Assert.Equal(
            readsAfterSuccess + 1,
            fixture.Reader.ChapterReadCount);
    }

    [Fact]
    public async Task Epub_toc_requires_selection_and_jumps_only_to_mapped_chapter()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken);

        EBookReaderOpenTicket? ticket = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);

        Assert.NotNull(ticket);
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Available,
            fixture.ViewModel.TableOfContentsStatus);
        Assert.Equal(
            ["正文词条", "插图词条", "无字词条"],
            fixture.ViewModel.TableOfContents
                .Select(item => item.Label)
                .ToArray());
        Assert.Equal(
            [0, 0, 1],
            fixture.ViewModel.TableOfContents
                .Select(item => item.Depth)
                .ToArray());
        Assert.Null(fixture.ViewModel.SelectedTableOfContentsEntry);
        Assert.False(fixture.ViewModel.CanJumpToTableOfContents);
        Assert.Equal(0, fixture.ViewModel.PageIndex);

        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        Assert.True(fixture.ViewModel.CanJumpToTableOfContents);
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);

        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
        Assert.Equal(
            "Second\nline.",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Contains(
            "target text is selected",
            fixture.ViewModel.TableOfContentsNotice);

        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[1];
        Assert.Contains(
            "插图词条",
            fixture.ViewModel.SelectedTableOfContentsEntry.Label);
        Assert.Equal(string.Empty, fixture.ViewModel.TableOfContentsNotice);
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("SVG", fixture.ViewModel.ChapterNotice);
    }

    [Fact]
    public async Task Epub_toc_fragment_requires_one_visible_document_id()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p id=\"duplicate\">first</p><p id=\"duplicate\">second</p>" +
            "<p id=\"hidden\" hidden=\"hidden\">hidden</p>" +
            "<p id=\"target\">唯一目标</p></body></html>";
        const string navigation =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"text.xhtml#duplicate\">重复</a></li>" +
            "<li><a href=\"text.xhtml#hidden\">隐藏</a></li>" +
            "<li><a href=\"text.xhtml#missing\">缺失</a></li>" +
            "<li><a href=\"text.xhtml#target\">有效</a></li>" +
            "</ol></nav></body></html>";
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                textXhtml: chapter,
                navigationXhtml: navigation),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        for (int index = 0; index < 3; index += 1)
        {
            fixture.ViewModel.SelectedTableOfContentsEntry =
                fixture.ViewModel.TableOfContents[index];
            await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
                null);
            Assert.Equal(2, fixture.ViewModel.PageIndex);
            Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
            Assert.Contains(
                "could not be uniquely identified",
                fixture.ViewModel.TableOfContentsNotice);
        }

        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[3];
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        Assert.Equal(
            "唯一目标",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Contains(
            "target text is selected",
            fixture.ViewModel.TableOfContentsNotice);
    }

    [Fact]
    public async Task Epub_toc_identical_text_uses_the_second_document_id_range()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p id=\"first\">相同文字</p>" +
            "<p id=\"second\">相同文字</p></body></html>";
        const string navigation =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"text.xhtml#second\">第二段</a></li>" +
            "</ol></nav></body></html>";
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                textXhtml: chapter,
                navigationXhtml: navigation),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        fixture.ViewModel.SelectedTableOfContentsEntry =
            Assert.Single(fixture.ViewModel.TableOfContents);
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);

        Assert.Equal(
            fixture.ViewModel.ChapterText.LastIndexOf(
                "相同文字",
                StringComparison.Ordinal),
            fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(
            "相同文字",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Contains(
            "target text is selected",
            fixture.ViewModel.TableOfContentsNotice);
    }

    [Fact]
    public async Task Epub_font_size_is_bounded_and_preserves_chapter_selection()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        int reads = fixture.Reader.ChapterReadCount;
        int pageIndex = fixture.ViewModel.PageIndex;
        string chapterText = fixture.ViewModel.ChapterText;
        int selectionStart = fixture.ViewModel.ChapterSelectionStart;
        int selectionLength = fixture.ViewModel.ChapterSelectionLength;
        int selectionVersion = fixture.ViewModel.ChapterSelectionVersion;

        Assert.Equal(18, fixture.ViewModel.EpubFontSize);
        Assert.True(
            fixture.ViewModel.DecreaseEpubFontSizeCommand.CanExecute(null));
        Assert.False(
            fixture.ViewModel.ResetEpubFontSizeCommand.CanExecute(null));

        fixture.ViewModel.DecreaseEpubFontSizeCommand.Execute(null);
        fixture.ViewModel.DecreaseEpubFontSizeCommand.Execute(null);

        Assert.Equal(14, fixture.ViewModel.EpubFontSize);
        Assert.False(
            fixture.ViewModel.DecreaseEpubFontSizeCommand.CanExecute(null));
        Assert.True(
            fixture.ViewModel.IncreaseEpubFontSizeCommand.CanExecute(null));
        Assert.True(
            fixture.ViewModel.ResetEpubFontSizeCommand.CanExecute(null));
        Assert.Equal(reads, fixture.Reader.ChapterReadCount);
        Assert.Equal(pageIndex, fixture.ViewModel.PageIndex);
        Assert.Equal(chapterText, fixture.ViewModel.ChapterText);
        Assert.Equal(
            selectionStart,
            fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(
            selectionLength,
            fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            selectionVersion,
            fixture.ViewModel.ChapterSelectionVersion);

        fixture.ViewModel.IncreaseEpubFontSizeCommand.Execute(null);
        for (int index = 0; index < 10; index += 1)
            fixture.ViewModel.IncreaseEpubFontSizeCommand.Execute(null);

        Assert.Equal(28, fixture.ViewModel.EpubFontSize);
        Assert.False(
            fixture.ViewModel.IncreaseEpubFontSizeCommand.CanExecute(null));
        fixture.ViewModel.ResetEpubFontSizeCommand.Execute(null);
        Assert.Equal(18, fixture.ViewModel.EpubFontSize);
        Assert.Equal(reads, fixture.Reader.ChapterReadCount);

        fixture.ViewModel.IncreaseEpubFontSizeCommand.Execute(null);
        Assert.Equal(20, fixture.ViewModel.EpubFontSize);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(20, fixture.ViewModel.EpubFontSize);
    }

    [Fact]
    public async Task Epub_palette_is_host_local_and_preserves_reader_state()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        int reads = fixture.Reader.ChapterReadCount;
        int pageIndex = fixture.ViewModel.PageIndex;
        string chapterText = fixture.ViewModel.ChapterText;
        double fontSize = fixture.ViewModel.EpubFontSize;
        int selectionStart = fixture.ViewModel.ChapterSelectionStart;
        int selectionLength = fixture.ViewModel.ChapterSelectionLength;
        int selectionVersion = fixture.ViewModel.ChapterSelectionVersion;

        Assert.Equal(
            EBookReaderPalette.ApplicationDefault,
            fixture.ViewModel.EpubReadingPalette);
        Assert.Equal(0, fixture.ViewModel.EpubReadingPaletteIndex);

        fixture.ViewModel.EpubReadingPalette =
            EBookReaderPalette.Paper;
        Assert.Equal(2, fixture.ViewModel.EpubReadingPaletteIndex);
        fixture.ViewModel.EpubReadingPaletteIndex =
            (int)EBookReaderPalette.Dark;
        Assert.Equal(
            EBookReaderPalette.Dark,
            fixture.ViewModel.EpubReadingPalette);
        fixture.ViewModel.EpubReadingPaletteIndex = 999;
        Assert.Equal(
            EBookReaderPalette.Dark,
            fixture.ViewModel.EpubReadingPalette);

        Assert.Equal(reads, fixture.Reader.ChapterReadCount);
        Assert.Equal(pageIndex, fixture.ViewModel.PageIndex);
        Assert.Equal(chapterText, fixture.ViewModel.ChapterText);
        Assert.Equal(fontSize, fixture.ViewModel.EpubFontSize);
        Assert.Equal(
            selectionStart,
            fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(
            selectionLength,
            fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            selectionVersion,
            fixture.ViewModel.ChapterSelectionVersion);

        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            EBookReaderPalette.Dark,
            fixture.ViewModel.EpubReadingPalette);
    }

    [Fact]
    public async Task Epub_reading_settings_load_and_persist_only_on_explicit_save()
    {
        var preferencesStore = new TestPreferencesStore
        {
            LoadedDocument = new UiPreferencesDocument(
                UiPreferencesSchema.ReadingSettingsVersion,
                UiPreferencesLanguage.English,
                UiPreferencesAppearance.Dark,
                DateTimeOffset.UnixEpoch,
                new UiPreferencesReadingSettings(
                    22,
                    UiPreferencesReadingColorScheme.Paper))
        };
        var preferences = new UiPreferencesRuntime(preferencesStore);
        await preferences.LoadAsync(TestContext.Current.CancellationToken);
        var writes = new ImmediateWriteGate();
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken,
                preferences: preferences,
                uiWrites: writes);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        Assert.Equal(22, fixture.ViewModel.EpubFontSize);
        Assert.Equal(
            EBookReaderPalette.Paper,
            fixture.ViewModel.EpubReadingPalette);
        fixture.ViewModel.IncreaseEpubFontSizeCommand.Execute(null);
        fixture.ViewModel.EpubReadingPalette = EBookReaderPalette.Dark;
        Assert.Equal(
            0,
            preferencesStore.SaveCount);
        int pageIndex = fixture.ViewModel.PageIndex;
        int reads = fixture.Reader.ChapterReadCount;

        Assert.True(
            fixture.ViewModel.SaveEpubReadingSettingsCommand.CanExecute(null));
        await fixture.ViewModel.SaveEpubReadingSettingsCommand.ExecuteAsync(
            null);

        Assert.Equal(1, preferencesStore.SaveCount);
        Assert.Equal(1, writes.BeginCount);
        Assert.Equal(
            UiPreferencesLanguage.English,
            preferencesStore.Saved!.Language);
        Assert.Equal(
            UiPreferencesAppearance.Dark,
            preferencesStore.Saved.Appearance);
        Assert.Equal(
            new UiPreferencesReadingSettings(
                24,
                UiPreferencesReadingColorScheme.Dark),
            preferencesStore.Saved.ReadingSettings);
        Assert.Equal(pageIndex, fixture.ViewModel.PageIndex);
        Assert.Equal(reads, fixture.Reader.ChapterReadCount);
        Assert.Contains(
            "saved for this space",
            fixture.ViewModel.EpubReadingSettingsNotice);
    }

    [Fact]
    public async Task Failed_reading_settings_save_keeps_the_visible_effect()
    {
        var preferencesStore = new TestPreferencesStore
        {
            SaveResult = new UiPreferencesSaveResult(
                false,
                "ui_preferences.write_failed")
        };
        var preferences = new UiPreferencesRuntime(preferencesStore);
        var writes = new ImmediateWriteGate();
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateAsync(
                content,
                TestContext.Current.CancellationToken,
                preferences: preferences,
                uiWrites: writes);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.IncreaseEpubFontSizeCommand.Execute(null);
        fixture.ViewModel.EpubReadingPalette = EBookReaderPalette.White;

        await fixture.ViewModel.SaveEpubReadingSettingsCommand.ExecuteAsync(
            null);

        Assert.Equal(20, fixture.ViewModel.EpubFontSize);
        Assert.Equal(
            EBookReaderPalette.White,
            fixture.ViewModel.EpubReadingPalette);
        Assert.Contains(
            "unchanged",
            fixture.ViewModel.EpubReadingSettingsNotice);
    }

    [Fact]
    public async Task Session_only_reading_settings_are_reported_as_not_saved()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-ebook-preferences-" + Guid.NewGuid().ToString("N"));
        var paths = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));
        var preferences = new UiPreferencesRuntime(
            new SessionUiPreferencesStore(paths));
        var writes = new ImmediateWriteGate();
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateAsync(
                content,
                TestContext.Current.CancellationToken,
                preferences: preferences,
                uiWrites: writes);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        await fixture.ViewModel.SaveEpubReadingSettingsCommand.ExecuteAsync(
            null);

        Assert.Contains(
            "session only",
            fixture.ViewModel.EpubReadingSettingsNotice);
        Assert.DoesNotContain(
            "saved for this space",
            fixture.ViewModel.EpubReadingSettingsNotice);
        Assert.False(File.Exists(Path.Combine(
            root,
            UiPreferencesContract.RelativeFileName)));
    }

    [Fact]
    public async Task Epub_current_chapter_search_navigates_and_invalidates_with_chapter()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1>" +
            "<p>Alpha hello hello HELLO</p>" +
            "<p>你好，世界。你好</p>" +
            "<p>Second<br/>line.</p></body></html>";
        byte[] content = EpubBytes(textXhtml: chapter);
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);

        Assert.Equal(Visibility.Visible, fixture.ViewModel.EpubSearchVisibility);
        Assert.False(fixture.ViewModel.CanSearchEpubChapter);
        fixture.ViewModel.EpubSearchQuery = "hello";
        Assert.True(fixture.ViewModel.CanSearchEpubChapter);
        Assert.True(
            fixture.ViewModel.FindNextEpubChapterMatchCommand.CanExecute(null));

        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.Equal(
            "hello",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Contains("Match 1 of 3", fixture.ViewModel.EpubSearchNotice);

        int firstEnglish = fixture.ViewModel.ChapterSelectionStart;
        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.True(
            fixture.ViewModel.ChapterSelectionStart > firstEnglish);
        Assert.Equal(
            "hello",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));

        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.Equal(
            "HELLO",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));

        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.Contains("Match 1 of 3", fixture.ViewModel.EpubSearchNotice);
        fixture.ViewModel.FindPreviousEpubChapterMatchCommand.Execute(null);
        Assert.Contains("Match 3 of 3", fixture.ViewModel.EpubSearchNotice);

        fixture.ViewModel.EpubSearchQuery = "你好";
        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        int firstChinese = fixture.ViewModel.ChapterSelectionStart;
        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.True(
            fixture.ViewModel.ChapterSelectionStart > firstChinese);
        Assert.Equal(
            "你好",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));

        fixture.ViewModel.EpubSearchQuery = "missing phrase";
        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Contains(
            "No match",
            fixture.ViewModel.EpubSearchNotice);

        fixture.ViewModel.EpubSearchQuery =
            new string('x', EBookPdfReaderViewModel.MaximumEpubSearchQueryLength + 1);
        Assert.False(fixture.ViewModel.CanSearchEpubChapter);
        Assert.False(
            fixture.ViewModel.FindNextEpubChapterMatchCommand.CanExecute(null));

        fixture.ViewModel.EpubSearchQuery = "line";
        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.True(fixture.ViewModel.ChapterSelectionLength > 0);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, fixture.ViewModel.EpubSearchQuery);
        Assert.Equal(string.Empty, fixture.ViewModel.EpubSearchNotice);
        Assert.False(fixture.ViewModel.CanSearchEpubChapter);

        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        fixture.ViewModel.EpubSearchQuery = "line";
        fixture.ViewModel.FindNextEpubChapterMatchCommand.Execute(null);
        Assert.True(fixture.ViewModel.ChapterSelectionLength > 0);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        Assert.Equal(string.Empty, fixture.ViewModel.EpubSearchQuery);
        Assert.Equal(string.Empty, fixture.ViewModel.EpubSearchNotice);
        Assert.False(fixture.ViewModel.CanSearchEpubChapter);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(string.Empty, fixture.ViewModel.EpubSearchQuery);
        Assert.Equal(string.Empty, fixture.ViewModel.EpubSearchNotice);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
    }

    [Fact]
    public async Task Epub_book_search_navigates_to_cross_chapter_hit_and_preserves_results()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>第一次 alpha</p>" +
            "<p>第二次 alpha 😀</p></body></html>";
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, textXhtml: chapter),
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        int savesAfterOpen = progressStore.SaveCallCount;

        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.EpubBookSearchVisibility);
        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        Assert.True(fixture.ViewModel.CanSearchEpubBook);
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);

        Assert.Equal(2, fixture.ViewModel.EpubBookSearchResults.Count);
        Assert.Contains(
            "Found 2 matches",
            fixture.ViewModel.EpubBookSearchNotice);
        EBookReaderBookSearchHitViewModel second =
            fixture.ViewModel.EpubBookSearchResults[1];
        Assert.Equal(2, second.SpineIndex0);
        Assert.Contains("😀", second.Snippet);

        fixture.ViewModel.SelectedEpubBookSearchHit = second;
        Assert.True(
            fixture.ViewModel.OpenEpubBookSearchHitCommand.CanExecute(second));
        await fixture.ViewModel.OpenEpubBookSearchHitCommand.ExecuteAsync(
            second);

        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            "alpha",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Equal(2, fixture.ViewModel.EpubBookSearchResults.Count);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.EpubSearchReturnVisibility);
        Assert.True(
            fixture.ViewModel
                .ReturnToEpubChapterBeforeSearchCommand
                .CanExecute(null));
        Assert.Equal(
            "Return to chapter 1",
            fixture.ViewModel.EpubSearchReturnActionText);
        Assert.Equal(savesAfterOpen, progressStore.SaveCallCount);

        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            Visibility.Collapsed,
            fixture.ViewModel.EpubSearchReturnVisibility);
        Assert.False(
            fixture.ViewModel
                .ReturnToEpubChapterBeforeSearchCommand
                .CanExecute(null));
        Assert.Equal(savesAfterOpen, progressStore.SaveCallCount);

        fixture.ViewModel.EpubBookSearchQuery = "new query";
        Assert.Empty(fixture.ViewModel.EpubBookSearchResults);
        Assert.Equal(
            Visibility.Collapsed,
            fixture.ViewModel.EpubBookSearchResultsVisibility);

        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);

        int savesBeforeOrdinaryNavigation =
            progressStore.SaveCallCount;
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            savesBeforeOrdinaryNavigation + 1,
            progressStore.SaveCallCount);

        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("😀", fixture.ViewModel.ChapterText);
    }

    [Fact]
    public async Task Epub_book_search_jump_does_not_replace_recent_or_persisted_position()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>alpha</p></body></html>";
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: chapter,
                firstXhtml:
                    "<html xmlns=\"http://www.w3.org/1999/xhtml\">"
                    + "<body><h1>第一章</h1><p>origin</p>"
                    + "</body></html>"),
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        int savesAfterOpen = progressStore.SaveCallCount;

        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel hit = Assert.Single(
            fixture.ViewModel.EpubBookSearchResults,
            result => result.SpineIndex0 == 2);
        fixture.ViewModel.SelectedEpubBookSearchHit = hit;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand.ExecuteAsync(hit);

        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
        Assert.Equal(savesAfterOpen, progressStore.SaveCallCount);

        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("第一章", fixture.ViewModel.ChapterText);
        Assert.Equal(savesAfterOpen, progressStore.SaveCallCount);
    }

    [Fact]
    public async Task Epub_book_search_return_replaces_origin_and_remains_retryable()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>第一次 alpha</p>" +
            "<p>第二次 alpha 😀</p></body></html>";
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: chapter,
                firstXhtml:
                    "<html xmlns=\"http://www.w3.org/1999/xhtml\">"
                    + "<body><h1>第一章</h1><p>origin alpha</p>"
                    + "</body></html>"),
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        int savesAfterOpen = progressStore.SaveCallCount;

        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel first =
            fixture.ViewModel.EpubBookSearchResults[0];
        EBookReaderBookSearchHitViewModel second =
            fixture.ViewModel.EpubBookSearchResults[^1];

        fixture.ViewModel.SelectedEpubBookSearchHit = second;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(second);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            "Return to chapter 1",
            fixture.ViewModel.EpubSearchReturnActionText);

        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(second);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            "Return to chapter 1",
            fixture.ViewModel.EpubSearchReturnActionText);

        fixture.ViewModel.SelectedEpubBookSearchHit = first;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(first);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            "Return to chapter 3",
            fixture.ViewModel.EpubSearchReturnActionText);

        fixture.Reader.FailNextCompletedChapterRead = true;
        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.True(
            fixture.ViewModel
                .ReturnToEpubChapterBeforeSearchCommand
                .CanExecute(null));
        Assert.Contains(
            "could not be restored",
            fixture.ViewModel.EpubSearchReturnNotice);

        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("😀", fixture.ViewModel.ChapterText);
        Assert.False(
            fixture.ViewModel
                .ReturnToEpubChapterBeforeSearchCommand
                .CanExecute(null));
        Assert.Equal(string.Empty, fixture.ViewModel.EpubSearchReturnNotice);
        Assert.Equal(savesAfterOpen, progressStore.SaveCallCount);
    }

    [Fact]
    public async Task Epub_book_search_return_restores_original_utf16_selection()
    {
        const string sourceChapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第一章</h1><p>第一次 同词</p>" +
            "<p>第二次 同词 😀</p></body></html>";
        const string targetChapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>跨章目标 target</p></body></html>";
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: targetChapter,
                firstXhtml: sourceChapter),
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        int savesAfterOpen = progressStore.SaveCallCount;
        string originalChapterText = fixture.ViewModel.ChapterText;
        const string selectedText = "同词 😀";
        int selectedStart = originalChapterText.LastIndexOf(
            selectedText,
            StringComparison.Ordinal);
        Assert.True(selectedStart > 0);
        fixture.ViewModel.ObserveChapterTextSelection(
            selectedStart,
            selectedText.Length);
        int selectionVersion = fixture.ViewModel.ChapterSelectionVersion;

        fixture.ViewModel.EpubBookSearchQuery = "target";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel hit =
            Assert.Single(
                fixture.ViewModel.EpubBookSearchResults,
                result => result.SpineIndex0 == 2);
        fixture.ViewModel.SelectedEpubBookSearchHit = hit;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(hit);
        Assert.Equal(2, fixture.ViewModel.PageIndex);

        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            selectedStart,
            fixture.ViewModel.ChapterSelectionStart);
        Assert.Equal(
            selectedText.Length,
            fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            selectedText,
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.True(
            fixture.ViewModel.ChapterSelectionVersion >
            selectionVersion);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.EpubSearchReturnNotice);
        Assert.True(
            fixture.ViewModel
                .TryCompleteEpubSearchReturnSelectionPresentation(
                    fixture.ViewModel.ChapterSelectionVersion,
                    selectedStart,
                    selectedText.Length,
                    fixture.ViewModel.ChapterText,
                    selectedStart,
                    selectedText.Length,
                    selectedText));
        Assert.Equal(savesAfterOpen, progressStore.SaveCallCount);
    }

    [Fact]
    public async Task Epub_search_return_presentation_requires_matching_textbox_readback()
    {
        const string sourceChapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>"
            + "<h1>第一章</h1><p>第一次 同词</p>"
            + "<p>第二次 同词 😀</p></body></html>";
        const string targetChapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>"
            + "<h1>第三章</h1><p>跨章目标 target</p></body></html>";
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: targetChapter,
                firstXhtml: sourceChapter),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        const string selectedText = "同词 😀";
        int selectedStart = fixture.ViewModel.ChapterText.LastIndexOf(
            selectedText,
            StringComparison.Ordinal);
        fixture.ViewModel.ObserveChapterTextSelection(
            selectedStart,
            selectedText.Length);
        fixture.ViewModel.EpubBookSearchQuery = "target";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel hit =
            Assert.Single(fixture.ViewModel.EpubBookSearchResults);
        fixture.ViewModel.SelectedEpubBookSearchHit = hit;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(hit);
        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);
        int version = fixture.ViewModel.ChapterSelectionVersion;

        Assert.False(
            fixture.ViewModel
                .TryCompleteEpubSearchReturnSelectionPresentation(
                    version,
                    selectedStart,
                    selectedText.Length,
                    fixture.ViewModel.ChapterText,
                    selectedStart,
                    selectedText.Length,
                    "wrong text"));
        fixture.ViewModel.RejectEpubSearchReturnSelectionPresentation(
            version);

        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Contains(
            "selection",
            fixture.ViewModel.EpubSearchReturnNotice);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.EpubSearchReturnNoticeVisibility);
    }

    [Fact]
    public async Task Epub_book_search_return_reports_unmatched_source_selection()
    {
        const string sourceChapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第一章</h1><p>第一次 同词</p>" +
            "<p>第二次 同词 😀</p></body></html>";
        const string targetChapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>跨章目标 target</p></body></html>";
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: targetChapter,
                firstXhtml: sourceChapter),
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        int savesAfterOpen = progressStore.SaveCallCount;
        string originalChapterText = fixture.ViewModel.ChapterText;
        const string selectedText = "同词 😀";
        int selectedStart = originalChapterText.LastIndexOf(
            selectedText,
            StringComparison.Ordinal);
        fixture.ViewModel.ObserveChapterTextSelection(
            selectedStart,
            selectedText.Length);

        fixture.ViewModel.EpubBookSearchQuery = "target";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel hit =
            Assert.Single(fixture.ViewModel.EpubBookSearchResults);
        fixture.ViewModel.SelectedEpubBookSearchHit = hit;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(hit);
        Assert.Equal(2, fixture.ViewModel.PageIndex);

        string changedSource = originalChapterText.Replace(
            "第二次 同词 😀",
            "第二次 异词 😀",
            StringComparison.Ordinal);
        fixture.Reader.ReplaceNextCompletedChapterText = changedSource;
        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("异词", fixture.ViewModel.ChapterText);
        Assert.False(fixture.ViewModel.HasChapterTextSelection);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Contains(
            "selection",
            fixture.ViewModel.EpubSearchReturnNotice);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.EpubSearchReturnNoticeVisibility);
        Assert.Equal(
            Visibility.Collapsed,
            fixture.ViewModel.EpubSearchReturnVisibility);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.EpubSearchReturnNoticeVisibility);
        Assert.Equal(savesAfterOpen, progressStore.SaveCallCount);
    }

    [Fact]
    public async Task Epub_search_return_presentation_callback_cannot_cross_books()
    {
        byte[] content = EpubBytes(
            firstReadable: true,
            textXhtml:
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>"
                + "<h1>第三章</h1><p>target</p></body></html>",
            firstXhtml:
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>"
                + "<h1>第一章</h1><p>source selection</p></body></html>");
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        const string selected = "selection";
        int start = fixture.ViewModel.ChapterText.IndexOf(
            selected,
            StringComparison.Ordinal);
        fixture.ViewModel.ObserveChapterTextSelection(
            start,
            selected.Length);
        fixture.ViewModel.EpubBookSearchQuery = "target";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel hit =
            Assert.Single(fixture.ViewModel.EpubBookSearchResults);
        fixture.ViewModel.SelectedEpubBookSearchHit = hit;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(hit);
        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);
        int oldPresentationVersion =
            fixture.ViewModel.ChapterSelectionVersion;

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.RejectEpubSearchReturnSelectionPresentation(
            oldPresentationVersion);

        Assert.Equal(SecondAssetId, fixture.ViewModel.ActiveAssetId);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.EpubSearchReturnNotice);
    }

    [Fact]
    public async Task Epub_book_search_return_does_not_claim_a_no_text_chapter()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>第一次 alpha</p>" +
            "<p>第二次 alpha 😀</p></body></html>";
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, textXhtml: chapter),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel second =
            fixture.ViewModel.EpubBookSearchResults[1];
        fixture.ViewModel.SelectedEpubBookSearchHit = second;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(second);
        Assert.Equal(2, fixture.ViewModel.PageIndex);

        fixture.Reader.ForceNextCompletedChapterNoText = true;
        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(string.Empty, fixture.ViewModel.ChapterText);
        Assert.True(
            fixture.ViewModel
                .ReturnToEpubChapterBeforeSearchCommand
                .CanExecute(null));
        Assert.Contains(
            "could not be restored",
            fixture.ViewModel.EpubSearchReturnNotice);

        await fixture.ViewModel
            .ReturnToEpubChapterBeforeSearchCommand
            .ExecuteAsync(null);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.NotEqual(string.Empty, fixture.ViewModel.ChapterText);
        Assert.False(
            fixture.ViewModel
                .ReturnToEpubChapterBeforeSearchCommand
                .CanExecute(null));
    }

    [Fact]
    public async Task Epub_book_search_does_not_create_return_from_unreadable_chapter()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>第一次 alpha</p>" +
            "<p>第二次 alpha 😀</p></body></html>";
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: false, textXhtml: chapter),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(string.Empty, fixture.ViewModel.ChapterText);

        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel second =
            fixture.ViewModel.EpubBookSearchResults[1];
        fixture.ViewModel.SelectedEpubBookSearchHit = second;
        await fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(second);

        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            Visibility.Collapsed,
            fixture.ViewModel.EpubSearchReturnVisibility);
        Assert.False(
            fixture.ViewModel
                .ReturnToEpubChapterBeforeSearchCommand
                .CanExecute(null));
    }

    [Fact]
    public async Task Epub_book_search_discards_late_result_after_query_change_and_close()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>alpha alpha</p></body></html>";
        byte[] content = EpubBytes(textXhtml: chapter);
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        fixture.Reader.HoldNextBookSearch = true;
        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        Task firstSearch = fixture.ViewModel.SearchEpubBookCommand
            .ExecuteAsync(null);
        await fixture.Reader.BookSearchHeld.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        fixture.ViewModel.EpubBookSearchQuery = "replacement";
        fixture.Reader.ReleaseBookSearch.TrySetResult();
        await firstSearch;
        Assert.Empty(fixture.ViewModel.EpubBookSearchResults);
        Assert.Equal("replacement", fixture.ViewModel.EpubBookSearchQuery);
        Assert.False(fixture.ViewModel.IsEpubBookSearching);

        fixture.Reader.HoldNextBookSearch = true;
        TaskCompletionSource secondSearchHeld = fixture.Reader.BookSearchHeld;
        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        Task secondSearch = fixture.ViewModel.SearchEpubBookCommand
            .ExecuteAsync(null);
        await secondSearchHeld.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        fixture.Reader.ReleaseBookSearch.TrySetResult();
        await secondSearch;

        Assert.Empty(fixture.ViewModel.EpubBookSearchResults);
        Assert.Equal(string.Empty, fixture.ViewModel.EpubBookSearchQuery);
        Assert.Equal(
            Visibility.Collapsed,
            fixture.ViewModel.EpubBookSearchVisibility);
    }

    [Fact]
    public async Task Epub_book_search_stale_hit_does_not_publish_chapter_or_progress()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p>alpha target</p></body></html>";
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(firstReadable: true, textXhtml: chapter),
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal("First readable", fixture.ViewModel.ChapterText);
        int savesBeforeHit = progressStore.SaveCallCount;

        fixture.ViewModel.EpubBookSearchQuery = "alpha";
        await fixture.ViewModel.SearchEpubBookCommand.ExecuteAsync(null);
        EBookReaderBookSearchHitViewModel hit = Assert.Single(
            fixture.ViewModel.EpubBookSearchResults);
        fixture.ViewModel.SelectedEpubBookSearchHit = hit;

        fixture.Reader.HoldNextCompletedChapterRead = true;
        Task open = fixture.ViewModel.OpenEpubBookSearchHitCommand
            .ExecuteAsync(hit);
        await fixture.Reader.ReadHeld.WaitAsync(
            TestContext.Current.CancellationToken);
        fixture.ViewModel.EpubBookSearchQuery = "replacement";
        fixture.Reader.ReleaseHeld.TrySetResult();
        await open;

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal("First readable", fixture.ViewModel.ChapterText);
        Assert.Equal(0, fixture.ViewModel.ChapterSelectionLength);
        Assert.Equal(savesBeforeHit, progressStore.SaveCallCount);
    }

    [Fact]
    public async Task Pdf_reader_does_not_expose_current_chapter_search()
    {
        var reader = new RecordingReaderService();
        await using var viewModel = new EBookPdfReaderViewModel(
            reader,
            new RejectingRenderer(),
            UiStringTestData.FromResources("en-US"));
        await viewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken);

        Assert.Equal(EBookFormat.Pdf, viewModel.ActiveFormat);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.EpubSearchVisibility);
        Assert.False(viewModel.CanSearchEpubChapter);
        Assert.False(viewModel.CanClearEpubSearch);
        Assert.False(
            viewModel.FindNextEpubChapterMatchCommand.CanExecute(null));
        Assert.False(
            viewModel.FindPreviousEpubChapterMatchCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.EpubBookSearchVisibility);
        Assert.False(viewModel.CanSearchEpubBook);
        Assert.False(viewModel.CanClearEpubBookSearch);
        Assert.False(
            viewModel.SearchEpubBookCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.TableOfContentsFilterVisibility);
        Assert.False(viewModel.CanFilterTableOfContents);
        Assert.False(viewModel.CanClearTableOfContentsFilter);
        Assert.False(
            viewModel.ClearTableOfContentsFilterCommand.CanExecute(null));
    }

    [Fact]
    public async Task Epub2_ncx_from_package_opens_and_jumps_to_mapped_chapter()
    {
        byte[] content = EpubBytes(useNcx: true);
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Available,
            fixture.ViewModel.TableOfContentsStatus);
        Assert.Equal(
            ["正文词条", "插图词条", "无字词条"],
            fixture.ViewModel.TableOfContents
                .Select(item => item.Label)
                .ToArray());
        Assert.Equal(
            [0, 0, 1],
            fixture.ViewModel.TableOfContents
                .Select(item => item.Depth)
                .ToArray());

        fixture.ViewModel.TableOfContentsFilterText = "插图";
        EBookReaderTocEntryViewModel filtered = Assert.Single(
            fixture.ViewModel.TableOfContents);
        Assert.Equal("插图词条", filtered.Label);
        Assert.Equal(1, fixture.ViewModel.TableOfContentsMatchCount);
        Assert.Equal(3, fixture.ViewModel.TableOfContentsTotalCount);
        fixture.ViewModel.TableOfContentsFilterText = string.Empty;
        Assert.Equal(
            ["正文词条", "插图词条", "无字词条"],
            fixture.ViewModel.TableOfContents
                .Select(item => item.Label)
                .ToArray());

        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);

        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
        Assert.Equal(
            "Second\nline.",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Contains(
            "target text is selected",
            fixture.ViewModel.TableOfContentsNotice);
    }

    [Fact]
    public async Task Epub_toc_filter_is_literal_preserves_order_and_requires_an_explicit_jump()
    {
        const string chapter =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<p id=\"first\">First target alpha</p>" +
            "<p id=\"second\">Second target beta</p></body></html>";
        const string navigation =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"first.xhtml\">Same Entry</a><ol>" +
            "<li><a href=\"text.xhtml#second\">Same Entry</a></li>" +
            "<li><a href=\"text.xhtml#first\">Same Entry</a></li>" +
            "</ol></li>" +
            "<li><a href=\"text.xhtml\">100% Done</a></li>" +
            "<li><a href=\"first.xhtml\">under_score</a></li>" +
            "</ol></nav></body></html>";
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                textXhtml: chapter,
                navigationXhtml: navigation),
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        EBookReaderTocEntryViewModel[] all =
            fixture.ViewModel.TableOfContents.ToArray();
        Assert.Equal(5, all.Length);
        Assert.Equal(5, fixture.ViewModel.TableOfContentsTotalCount);
        Assert.Equal(5, fixture.ViewModel.TableOfContentsMatchCount);
        Assert.Equal(
            "5 of 5 contents entries match",
            fixture.ViewModel.TableOfContentsFilterSummary);
        Assert.Contains("Contents entry 1", all[0].IdentityText);
        Assert.Contains("reading-order chapter 1", all[0].IdentityText);
        Assert.Contains("Contents entry 2", all[1].IdentityText);
        Assert.Contains("reading-order chapter 3", all[1].IdentityText);
        Assert.StartsWith(
            "Same Entry. Contents entry 1",
            all[0].AccessibleName);

        int readsBeforeFiltering = fixture.Reader.ChapterReadCount;
        int savesBeforeFiltering = progressStore.SaveCallCount;
        fixture.ViewModel.TableOfContentsFilterText =
            "  same ENTRY  ";

        Assert.Equal(
            ["Same Entry", "Same Entry", "Same Entry"],
            fixture.ViewModel.TableOfContents
                .Select(entry => entry.Label)
                .ToArray());
        Assert.Equal(
            [0, 1, 1],
            fixture.ViewModel.TableOfContents
                .Select(entry => entry.Depth)
                .ToArray());
        Assert.Equal(3, fixture.ViewModel.TableOfContentsMatchCount);
        Assert.Equal(5, fixture.ViewModel.TableOfContentsTotalCount);
        Assert.Equal(
            "3 of 5 contents entries match",
            fixture.ViewModel.TableOfContentsFilterSummary);
        Assert.True(ReferenceEquals(
            all[0],
            fixture.ViewModel.TableOfContents[0]));
        Assert.Null(fixture.ViewModel.SelectedTableOfContentsEntry);
        Assert.False(fixture.ViewModel.CanJumpToTableOfContents);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsBeforeFiltering,
            fixture.Reader.ChapterReadCount);
        Assert.Equal(
            savesBeforeFiltering,
            progressStore.SaveCallCount);

        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[1];
        Assert.True(fixture.ViewModel.CanJumpToTableOfContents);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsBeforeFiltering,
            fixture.Reader.ChapterReadCount);
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);

        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            "Second target beta",
            fixture.ViewModel.ChapterText.Substring(
                fixture.ViewModel.ChapterSelectionStart,
                fixture.ViewModel.ChapterSelectionLength));
        Assert.Equal(
            "  same ENTRY  ",
            fixture.ViewModel.TableOfContentsFilterText);
        Assert.Equal(3, fixture.ViewModel.TableOfContents.Count);
        int readsAfterExplicitJump = fixture.Reader.ChapterReadCount;
        int savesAfterExplicitJump = progressStore.SaveCallCount;

        fixture.ViewModel.TableOfContentsFilterText = "%";
        Assert.Equal(
            "100% Done",
            Assert.Single(
                fixture.ViewModel.TableOfContents).Label);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsAfterExplicitJump,
            fixture.Reader.ChapterReadCount);

        fixture.ViewModel.TableOfContentsFilterText = "_";
        Assert.Equal(
            "under_score",
            Assert.Single(
                fixture.ViewModel.TableOfContents).Label);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsAfterExplicitJump,
            fixture.Reader.ChapterReadCount);

        fixture.ViewModel.TableOfContentsFilterText =
            "Second target beta";
        Assert.Empty(fixture.ViewModel.TableOfContents);
        Assert.Equal(0, fixture.ViewModel.TableOfContentsMatchCount);
        Assert.Equal(5, fixture.ViewModel.TableOfContentsTotalCount);
        Assert.Null(fixture.ViewModel.SelectedTableOfContentsEntry);
        Assert.False(fixture.ViewModel.CanJumpToTableOfContents);
        Assert.True(fixture.ViewModel.CanClearTableOfContentsFilter);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.TableOfContentsVisibility);
        Assert.Equal(
            Visibility.Visible,
            fixture.ViewModel.TableOfContentsNoMatchesVisibility);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsAfterExplicitJump,
            fixture.Reader.ChapterReadCount);
        Assert.Equal(
            savesAfterExplicitJump,
            progressStore.SaveCallCount);

        fixture.ViewModel.ClearTableOfContentsFilterCommand.Execute(null);
        Assert.Equal(string.Empty, fixture.ViewModel.TableOfContentsFilterText);
        Assert.Equal(
            ["Same Entry", "Same Entry", "Same Entry",
                "100% Done", "under_score"],
            fixture.ViewModel.TableOfContents
                .Select(entry => entry.Label)
                .ToArray());
        Assert.Equal(
            [0, 1, 1, 0, 0],
            fixture.ViewModel.TableOfContents
                .Select(entry => entry.Depth)
                .ToArray());
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsAfterExplicitJump,
            fixture.Reader.ChapterReadCount);
        Assert.Equal(
            savesAfterExplicitJump,
            progressStore.SaveCallCount);

        fixture.ViewModel.TableOfContentsFilterText = "Same Entry";
        EBookReaderTocEntryViewModel forged =
            fixture.ViewModel.TableOfContents[0] with { };
        fixture.ViewModel.SelectedTableOfContentsEntry = forged;
        Assert.False(fixture.ViewModel.CanJumpToTableOfContents);
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsAfterExplicitJump,
            fixture.Reader.ChapterReadCount);

        fixture.ViewModel.TableOfContentsFilterText =
            new string('x', EBookPdfReaderViewModel
                .MaximumTableOfContentsFilterLength + 1);
        Assert.Empty(fixture.ViewModel.TableOfContents);
        Assert.Contains(
            EBookPdfReaderViewModel
                .MaximumTableOfContentsFilterLength
                .ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
            fixture.ViewModel.TableOfContentsFilterNotice);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsAfterExplicitJump,
            fixture.Reader.ChapterReadCount);

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.TableOfContentsFilterText);
        Assert.Equal(0, fixture.ViewModel.TableOfContentsTotalCount);
        Assert.Empty(fixture.ViewModel.TableOfContents);
        Assert.Null(fixture.ViewModel.SelectedTableOfContentsEntry);
    }

    [Fact]
    public async Task Queued_toc_jump_is_invalidated_by_filter_and_selection_generations()
    {
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.TableOfContentsFilterText = "词条";
        Assert.Equal(3, fixture.ViewModel.TableOfContents.Count);
        EBookReaderTocEntryViewModel selected =
            fixture.ViewModel.TableOfContents[0];
        fixture.ViewModel.SelectedTableOfContentsEntry = selected;
        int readsBeforeQueuedJump = fixture.Reader.ChapterReadCount;

        var gate = Assert.IsType<SemaphoreSlim>(
            typeof(EBookPdfReaderViewModel)
                .GetField(
                    "_gate",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(fixture.ViewModel));
        await gate.WaitAsync(TestContext.Current.CancellationToken);
        Task queuedJump;
        try
        {
            queuedJump =
                fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
                    null);
            fixture.ViewModel.TableOfContentsFilterText = "正文";
            fixture.ViewModel.TableOfContentsFilterText = "词条";
            fixture.ViewModel.SelectedTableOfContentsEntry = selected;
            Assert.True(ReferenceEquals(
                selected,
                fixture.ViewModel.TableOfContents[0]));
        }
        finally
        {
            gate.Release();
        }

        await queuedJump;
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsBeforeQueuedJump,
            fixture.Reader.ChapterReadCount);
        Assert.Equal("词条", fixture.ViewModel.TableOfContentsFilterText);

        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
        Assert.Equal(
            readsBeforeQueuedJump + 1,
            fixture.Reader.ChapterReadCount);
    }

    [Fact]
    public async Task Queued_toc_jump_is_invalidated_when_the_same_row_is_reselected()
    {
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        EBookReaderTocEntryViewModel first =
            fixture.ViewModel.TableOfContents[0];
        EBookReaderTocEntryViewModel second =
            fixture.ViewModel.TableOfContents[1];
        fixture.ViewModel.SelectedTableOfContentsEntry = first;
        int readsBeforeQueuedJump = fixture.Reader.ChapterReadCount;

        var gate = Assert.IsType<SemaphoreSlim>(
            typeof(EBookPdfReaderViewModel)
                .GetField(
                    "_gate",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(fixture.ViewModel));
        await gate.WaitAsync(TestContext.Current.CancellationToken);
        Task queuedJump;
        try
        {
            queuedJump =
                fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
                    null);
            fixture.ViewModel.SelectedTableOfContentsEntry = second;
            fixture.ViewModel.SelectedTableOfContentsEntry = first;
        }
        finally
        {
            gate.Release();
        }

        await queuedJump;
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsBeforeQueuedJump,
            fixture.Reader.ChapterReadCount);

        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Equal(
            readsBeforeQueuedJump + 1,
            fixture.Reader.ChapterReadCount);
    }

    [Fact]
    public async Task Epub_toc_filter_rejects_raw_overlength_before_trimming_or_matching()
    {
        string maximumTitle = new(
            'a',
            EBookPdfReaderViewModel.MaximumTableOfContentsFilterLength);
        string navigation =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"text.xhtml\">" + maximumTitle +
            "</a></li>" +
            "<li><a href=\"first.xhtml\">Other</a></li>" +
            "</ol></nav></body></html>";
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(
                firstReadable: true,
                navigationXhtml: navigation),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        fixture.ViewModel.TableOfContentsFilterText = maximumTitle;
        Assert.Equal(
            maximumTitle,
            Assert.Single(
                fixture.ViewModel.TableOfContents).Label);
        Assert.False(fixture.ViewModel.IsTableOfContentsFilterTooLong);

        fixture.ViewModel.TableOfContentsFilterText =
            " " + maximumTitle + " ";
        Assert.Empty(fixture.ViewModel.TableOfContents);
        Assert.True(fixture.ViewModel.IsTableOfContentsFilterTooLong);
        Assert.Contains(
            EBookPdfReaderViewModel.MaximumTableOfContentsFilterLength
                .ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
            fixture.ViewModel.TableOfContentsFilterNotice);
        Assert.Equal(
            Visibility.Collapsed,
            fixture.ViewModel.TableOfContentsNoMatchesVisibility);
        Assert.True(fixture.ViewModel.CanClearTableOfContentsFilter);
        Assert.True(
            fixture.ViewModel.ClearTableOfContentsFilterCommand.CanExecute(
                null));

        fixture.ViewModel.TableOfContentsFilterText =
            maximumTitle + "z";
        Assert.Empty(fixture.ViewModel.TableOfContents);
        Assert.True(fixture.ViewModel.IsTableOfContentsFilterTooLong);
        Assert.True(fixture.ViewModel.CanClearTableOfContentsFilter);
        Assert.True(
            fixture.ViewModel.ClearTableOfContentsFilterCommand.CanExecute(
                null));
    }

    [Fact]
    public async Task Epub_toc_whitespace_filter_and_clear_refresh_derived_command_state()
    {
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        object originalCollection = fixture.ViewModel.TableOfContents;
        Assert.False(fixture.ViewModel.CanClearTableOfContentsFilter);
        Assert.False(
            fixture.ViewModel.ClearTableOfContentsFilterCommand.CanExecute(
                null));

        fixture.ViewModel.TableOfContentsFilterText = "   ";
        Assert.Same(
            originalCollection,
            fixture.ViewModel.TableOfContents);
        Assert.Equal(3, fixture.ViewModel.TableOfContentsMatchCount);
        Assert.True(fixture.ViewModel.CanClearTableOfContentsFilter);
        Assert.True(
            fixture.ViewModel.ClearTableOfContentsFilterCommand.CanExecute(
                null));

        fixture.ViewModel.ClearTableOfContentsFilterCommand.Execute(null);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.TableOfContentsFilterText);
        Assert.False(fixture.ViewModel.CanClearTableOfContentsFilter);
        Assert.False(
            fixture.ViewModel.ClearTableOfContentsFilterCommand.CanExecute(
                null));
        Assert.Equal(3, fixture.ViewModel.TableOfContentsMatchCount);
    }

    [Fact]
    public async Task Epub_toc_filter_and_jump_are_disabled_while_chapter_load_is_active()
    {
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        Assert.True(fixture.ViewModel.CanFilterTableOfContents);
        Assert.True(fixture.ViewModel.CanJumpToTableOfContents);

        fixture.Reader.HoldNextCompletedChapterRead = true;
        Task jump =
            fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
                null);
        await fixture.Reader.ReadHeld.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(fixture.ViewModel.IsLoading);
        Assert.False(fixture.ViewModel.CanFilterTableOfContents);
        Assert.False(fixture.ViewModel.CanClearTableOfContentsFilter);
        Assert.False(fixture.ViewModel.CanJumpToTableOfContents);
        Assert.False(
            fixture.ViewModel.ClearTableOfContentsFilterCommand.CanExecute(
                null));
        Assert.False(
            fixture.ViewModel.JumpToTableOfContentsCommand.CanExecute(null));

        fixture.Reader.ReleaseHeld.TrySetResult();
        await jump;
        Assert.False(fixture.ViewModel.IsLoading);
        Assert.True(fixture.ViewModel.CanFilterTableOfContents);
    }

    [Fact]
    public void Epub_toc_visual_indent_is_bounded_without_changing_source_depth()
    {
        var entry = new EBookReaderTocEntryViewModel(
            Order: 4,
            Depth: 12,
            Label: "Deep",
            SpineIndex0: 2,
            Fragment: null,
            IdentityText: "Contents entry 5 · reading-order chapter 3",
            AccessibleName: "Deep.");

        Assert.Equal(12, entry.Depth);
        Assert.Equal(72, entry.IndentMargin.Left);
    }

    [Fact]
    public async Task Epub_toc_jump_completed_after_close_is_discarded()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken);
        EBookReaderOpenTicket? ticket = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);
        Assert.NotNull(ticket);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];

        fixture.Reader.HoldNextCompletedChapterRead = true;
        Task move =
            fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
                null);
        await fixture.Reader.ReadHeld.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Task close = fixture.ViewModel.CloseAsync(CancellationToken.None);
        fixture.Reader.ReleaseHeld.TrySetResult();
        await Task.WhenAll(move, close);

        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(string.Empty, fixture.ViewModel.ChapterText);
        Assert.Equal(string.Empty, fixture.ViewModel.ChapterNotice);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.TableOfContentsNotice);
        Assert.Empty(fixture.ViewModel.TableOfContents);
        Assert.True(fixture.ReadUse.Disposed);

        EBookReaderOpenTicket? reopened = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);

        Assert.NotNull(reopened);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
    }

    [Fact]
    public async Task Epub_toc_jump_does_not_overwrite_a_second_book()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        EBookReaderOpenTicket? first = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        fixture.ViewModel.NavigationPositionText = "2";
        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];

        fixture.Reader.HoldNextCompletedChapterRead = true;
        Task move =
            fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
                null);
        await fixture.Reader.ReadHeld.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.True(fixture.ViewModel.IsLoading);
        Assert.False(fixture.ViewModel.CanJumpToNavigationPosition);

        Task<EBookReaderOpenTicket?> secondOpen =
            fixture.ViewModel.OpenAsync(
                SecondAssetId,
                7,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken);
        Assert.False(secondOpen.IsCompleted);

        fixture.Reader.ReleaseHeld.TrySetResult();
        await move;
        EBookReaderOpenTicket? second = await secondOpen;

        Assert.NotNull(second);
        Assert.Equal(SecondAssetId, fixture.ViewModel.ActiveAssetId);
        Assert.Equal("Book 2", fixture.ViewModel.Title);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("SVG", fixture.ViewModel.ChapterNotice);
        Assert.Equal(string.Empty, fixture.ViewModel.NavigationPositionText);
        Assert.True(fixture.ReadUseFor(AssetId).Disposed);
        Assert.False(fixture.ReadUseFor(SecondAssetId).Disposed);
    }

    [Fact]
    public async Task Queued_toc_jump_with_an_old_selection_cannot_jump_a_replacement_book()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        fixture.ViewModel.TableOfContentsFilterText = "词条";
        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];

        var gate = Assert.IsType<SemaphoreSlim>(
            typeof(EBookPdfReaderViewModel)
                .GetField(
                    "_gate",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(fixture.ViewModel));
        await gate.WaitAsync(TestContext.Current.CancellationToken);
        Task<EBookReaderOpenTicket?> secondOpen;
        Task oldJump;
        try
        {
            secondOpen = fixture.ViewModel.OpenAsync(
                SecondAssetId,
                7,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken);
            oldJump =
                fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
                    null);
        }
        finally
        {
            gate.Release();
        }

        Assert.NotNull(await secondOpen);
        await oldJump;

        Assert.Equal(SecondAssetId, fixture.ViewModel.ActiveAssetId);
        Assert.Equal("Book 2", fixture.ViewModel.Title);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            string.Empty,
            fixture.ViewModel.TableOfContentsFilterText);
        Assert.Equal(3, fixture.ViewModel.TableOfContentsTotalCount);
        Assert.Null(fixture.ViewModel.SelectedTableOfContentsEntry);
        Assert.True(fixture.ReadUseFor(AssetId).Disposed);
        Assert.False(fixture.ReadUseFor(SecondAssetId).Disposed);
    }

    [Fact]
    public async Task Epub_direct_chapter_jump_does_not_overwrite_a_second_book()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));

        fixture.Reader.HoldNextCompletedChapterRead = true;
        fixture.ViewModel.NavigationPositionText = "3";
        Task jump =
            fixture.ViewModel.JumpToNavigationPositionCommand.ExecuteAsync(
                null);
        await fixture.Reader.ReadHeld.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Task<EBookReaderOpenTicket?> secondOpen =
            fixture.ViewModel.OpenAsync(
                SecondAssetId,
                7,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken);
        Assert.False(secondOpen.IsCompleted);
        fixture.Reader.ReleaseHeld.TrySetResult();
        await jump;
        Assert.NotNull(await secondOpen);

        Assert.Equal(SecondAssetId, fixture.ViewModel.ActiveAssetId);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(string.Empty, fixture.ViewModel.NavigationPositionText);
        Assert.True(fixture.ReadUseFor(AssetId).Disposed);
        Assert.False(fixture.ReadUseFor(SecondAssetId).Disposed);
    }

    [Fact]
    public async Task Epub_reopen_restores_last_successful_readable_chapter()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);

        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Empty(fixture.ViewModel.ChapterText);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
    }

    [Fact]
    public async Task Epub_recent_position_is_isolated_per_book()
    {
        byte[] content = EpubBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreateWithSecondBookAsync(
                content,
                content,
                TestContext.Current.CancellationToken);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("SVG", fixture.ViewModel.ChapterNotice);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        Assert.Contains("第三章", fixture.ViewModel.ChapterText);
    }

    [Fact]
    public async Task Epub_close_started_by_chapter_publication_does_not_record_old_chapter()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            progressStore: progressStore);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Equal(
            0,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Epub))
                .PositionIndex0);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, fixture.ViewModel.PageIndex);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        await fixture.ViewModel.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Task? closeTask = null;
        bool closeStarted = false;
        int savesBeforeStaleChapter = progressStore.SaveCallCount;
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (!closeStarted
                && args.PropertyName == nameof(
                    EBookPdfReaderViewModel.ChapterSelectionVersion)
                && fixture.ViewModel.PageIndex == 2)
            {
                closeStarted = true;
                closeTask = fixture.ViewModel.CloseAsync(
                    CancellationToken.None);
            }
        };
        fixture.ViewModel.PropertyChanged += handler;
        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        try
        {
            await fixture.ViewModel.JumpToTableOfContentsCommand
                .ExecuteAsync(null);
        }
        finally
        {
            fixture.ViewModel.PropertyChanged -= handler;
        }

        Assert.True(closeStarted);
        Assert.NotNull(closeTask);
        await closeTask;
        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(
            savesBeforeStaleChapter,
            progressStore.SaveCallCount);
        Assert.Equal(string.Empty, fixture.ViewModel.ProgressNotice);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("First readable", fixture.ViewModel.ChapterText);
        Assert.Equal(
            0,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Epub))
                .PositionIndex0);
    }

    [Fact]
    public async Task Epub_started_progress_save_drains_before_close_returns()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(1, fixture.ViewModel.PageIndex);

        var saveEntered =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        progressStore.BeforeNextSaveAsync = async () =>
        {
            saveEntered.TrySetResult();
            await releaseSave.Task;
        };
        Task movingToReadableChapter =
            fixture.ViewModel.NextPageCommand.ExecuteAsync(null);
        await saveEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Assert.Equal(2, fixture.ViewModel.PageIndex);

        Task closing = fixture.ViewModel.CloseAsync(
            CancellationToken.None);
        Assert.False(closing.IsCompleted);
        releaseSave.TrySetResult();
        await Task.WhenAll(movingToReadableChapter, closing);

        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(string.Empty, fixture.ViewModel.ProgressNotice);
        int saveCountAfterClose = progressStore.SaveCallCount;
        Assert.Equal(
            2,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Epub))
                .PositionIndex0);
        await Task.Yield();
        Assert.Equal(saveCountAfterClose, progressStore.SaveCallCount);
    }

    [Fact]
    public async Task Epub_chapter_error_does_not_replace_last_successful_position()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            progressStore: progressStore);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("First readable", fixture.ViewModel.ChapterText);
        Assert.Equal(
            0,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Epub))
                .PositionIndex0);
        fixture.ViewModel.SelectedTableOfContentsEntry =
            fixture.ViewModel.TableOfContents[0];
        fixture.Reader.FailNextCompletedChapterRead = true;

        await fixture.ViewModel.JumpToTableOfContentsCommand.ExecuteAsync(
            null);

        Assert.True(
            fixture.ViewModel.ErrorMessage.Length > 0);
        Assert.Equal(
            0,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Epub))
                .PositionIndex0);
        await fixture.ViewModel.CloseAsync(CancellationToken.None);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains("First readable", fixture.ViewModel.ChapterText);
    }

    [Fact]
    public async Task Epub_progress_restores_readable_chapter_in_a_new_host()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var progressStore = new InMemoryProgressStore();
        int savesAfterFirstHost;
        await using (ReaderFixture first =
                     await ReaderFixture.CreateAsync(
                         content,
                         TestContext.Current.CancellationToken,
                         progressStore: progressStore))
        {
            Assert.NotNull(await first.ViewModel.OpenAsync(
                AssetId,
                7,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken));
            Assert.Equal(0, first.ViewModel.PageIndex);
            await first.ViewModel.NextPageCommand.ExecuteAsync(null);
            Assert.Equal(1, first.ViewModel.PageIndex);
            Assert.Equal(
                0,
                Assert.IsType<EBookReaderProgress>(
                    progressStore.Get(
                        AssetId,
                        content.LongLength,
                        Convert.ToHexString(SHA256.HashData(content)),
                        EBookFormat.Epub))
                    .PositionIndex0);
            await first.ViewModel.NextPageCommand.ExecuteAsync(null);
            Assert.Equal(2, first.ViewModel.PageIndex);
            Assert.Equal(
                2,
                Assert.IsType<EBookReaderProgress>(
                    progressStore.Get(
                        AssetId,
                        content.LongLength,
                        Convert.ToHexString(SHA256.HashData(content)),
                        EBookFormat.Epub))
                    .PositionIndex0);
            savesAfterFirstHost = progressStore.SaveCallCount;
        }

        await using ReaderFixture second = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        Assert.NotNull(await second.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, second.ViewModel.PageIndex);
        Assert.Contains("第三章", second.ViewModel.ChapterText);
        Assert.Equal(savesAfterFirstHost, progressStore.SaveCallCount);
    }

    [Fact]
    public async Task Pdf_progress_restores_physical_page_in_a_new_host()
    {
        byte[] content = PdfBytes();
        var progressStore = new InMemoryProgressStore();
        await using (ReaderFixture first =
                     await ReaderFixture.CreatePdfAsync(
                         content,
                         TestContext.Current.CancellationToken,
                         progressStore))
        {
            Assert.NotNull(await first.ViewModel.OpenAsync(
                AssetId,
                7,
                TestContext.Current.CancellationToken));
            Assert.Equal(0, first.ViewModel.PageIndex);
            Assert.False(
                first.ViewModel.CanRetry,
                "PDF page publication failed before progress: "
                + first.ViewModel.ErrorMessage);
            Assert.Equal(1, progressStore.SaveCallCount);
            Assert.Equal(
                0,
                Assert.IsType<EBookReaderProgress>(
                    progressStore.Get(
                        AssetId,
                        content.LongLength,
                        Convert.ToHexString(
                            SHA256.HashData(content)),
                        EBookFormat.Pdf))
                    .PositionIndex0);
            first.ViewModel.NavigationPositionText = "5";
            await first.ViewModel.JumpToNavigationPositionCommand
                .ExecuteAsync(null);
            Assert.Equal(4, first.ViewModel.PageIndex);
            Assert.Equal(
                4,
                Assert.IsType<EBookReaderProgress>(
                    progressStore.Get(
                        AssetId,
                        content.LongLength,
                        Convert.ToHexString(SHA256.HashData(content)),
                        EBookFormat.Pdf))
                    .PositionIndex0);
            await first.ViewModel.CloseAsync(CancellationToken.None);
        }

        await using ReaderFixture second = await ReaderFixture.CreatePdfAsync(
            content,
            TestContext.Current.CancellationToken,
            progressStore);
        Assert.NotNull(await second.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(4, second.ViewModel.PageIndex);
    }

    [Fact]
    public async Task Pdf_first_durable_position_publishes_once_for_collection_refresh()
    {
        byte[] content = PdfBytes();
        var progressStore = new InMemoryProgressStore();
        await using (ReaderFixture first =
                     await ReaderFixture.CreatePdfAsync(
                         content,
                         TestContext.Current.CancellationToken,
                         progressStore))
        {
            int committed = 0;
            first.ViewModel.ReadingProgressCommitted +=
                () => committed += 1;

            Assert.NotNull(await first.ViewModel.OpenAsync(
                AssetId,
                7,
                TestContext.Current.CancellationToken));
            Assert.Equal(1, progressStore.SaveCallCount);
            Assert.Equal(1, committed);

            first.ViewModel.NavigationPositionText = "5";
            await first.ViewModel.JumpToNavigationPositionCommand
                .ExecuteAsync(null);
            Assert.Equal(4, first.ViewModel.PageIndex);
            Assert.Equal(2, progressStore.SaveCallCount);
            Assert.Equal(1, committed);
            await first.ViewModel.CloseAsync(CancellationToken.None);
        }

        await using ReaderFixture second = await ReaderFixture.CreatePdfAsync(
            content,
            TestContext.Current.CancellationToken,
            progressStore);
        int reopenedCommitted = 0;
        second.ViewModel.ReadingProgressCommitted +=
            () => reopenedCommitted += 1;

        Assert.NotNull(await second.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(4, second.ViewModel.PageIndex);
        Assert.Equal(0, reopenedCommitted);
    }

    [Fact]
    public async Task Progress_list_open_uses_the_persisted_page_instead_of_a_different_host_cache()
    {
        byte[] content = PdfBytes();
        string sha = Convert.ToHexString(SHA256.HashData(content));
        var progressStore = new InMemoryProgressStore();
        progressStore.Seed(
            AssetId,
            content.LongLength,
            sha,
            EBookFormat.Pdf,
            positionIndex0: 1,
            positionCount: 6);
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore);
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, fixture.ViewModel.PageIndex);

        progressStore.FailNextSave = true;
        fixture.ViewModel.NavigationPositionText = "4";
        await fixture.ViewModel.JumpToNavigationPositionCommand
            .ExecuteAsync(null);
        Assert.Equal(3, fixture.ViewModel.PageIndex);
        EBookReaderProgress persisted =
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf));
        Assert.Equal(1, persisted.PositionIndex0);
        int savesBeforeReopen = progressStore.SaveCallCount;
        var expected = new EBookReadingProgressListItem(
            AssetId,
            "PDF Book",
            "book.pdf",
            7,
            EBookFormat.Pdf,
            content.LongLength,
            sha,
            persisted.PositionIndex0,
            persisted.PositionCount,
            persisted.UpdatedAtUtc);

        EBookReaderProgressOpenResult reopened =
            await fixture.ViewModel.OpenAtProgressAsync(
                expected,
                TestContext.Current.CancellationToken);

        Assert.Equal(EBookReaderProgressOpenStatus.Opened, reopened.Status);
        Assert.NotNull(reopened.Ticket);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Equal(6, fixture.ViewModel.PageCount);
        Assert.Equal(savesBeforeReopen, progressStore.SaveCallCount);
        Assert.Equal(
            1,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf))
                .PositionIndex0);
    }

    [Fact]
    public async Task Progress_route_uses_persisted_page_over_the_same_host_cache_with_the_real_reader()
    {
        byte[] content = PdfBytes();
        string sha = Convert.ToHexString(SHA256.HashData(content));
        var progressStore = new InMemoryProgressStore();
        progressStore.Seed(
            AssetId,
            content.LongLength,
            sha,
            EBookFormat.Pdf,
            positionIndex0: 1,
            positionCount: 6);
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, fixture.ViewModel.PageIndex);

        progressStore.FailNextSave = true;
        fixture.ViewModel.NavigationPositionText = "4";
        await fixture.ViewModel.JumpToNavigationPositionCommand
            .ExecuteAsync(null);
        Assert.Equal(3, fixture.ViewModel.PageIndex);
        EBookReaderProgress persisted =
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf));
        Assert.Equal(1, persisted.PositionIndex0);
        int savesBeforeRoute = progressStore.SaveCallCount;
        int opensBeforeRoute = fixture.Reader.OpenCount;
        var expected = new EBookReadingProgressListItem(
            AssetId,
            "PDF Book",
            "book.pdf",
            7,
            EBookFormat.Pdf,
            content.LongLength,
            sha,
            persisted.PositionIndex0,
            persisted.PositionCount,
            persisted.UpdatedAtUtc);
        var progress = new RouteProgressQuery(expected);
        var route = new LibraryEBookReadingProgressRoute(
            new RouteNavigation(
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened,
                    NavigationVersion: 91)),
            new RouteDetailsLibrary(
                fixture.DetailsFor(AssetId)),
            progress,
            fixture.ViewModel,
            (version, assetId) =>
                version == 91 && assetId == AssetId);

        EBookReadingProgressOpenResult result =
            await route.OpenAsync(
                expected,
                TestContext.Current.CancellationToken);

        Assert.Equal(EBookReadingProgressOpenResult.Opened, result);
        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Equal(6, fixture.ViewModel.PageCount);
        Assert.Equal(opensBeforeRoute + 1, fixture.Reader.OpenCount);
        Assert.Equal(savesBeforeRoute, progressStore.SaveCallCount);
        Assert.Equal(2, progress.FindCalls);
        Assert.Equal(
            1,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf))
                .PositionIndex0);
    }

    [Fact]
    public async Task Progress_route_rejects_changed_source_identity_after_lookup_without_open_or_save()
    {
        byte[] content = PdfBytes();
        string sha = Convert.ToHexString(SHA256.HashData(content));
        var progressStore = new InMemoryProgressStore();
        progressStore.Seed(
            AssetId,
            content.LongLength,
            sha,
            EBookFormat.Pdf,
            positionIndex0: 1,
            positionCount: 6);
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore);
        EBookReaderProgress persisted =
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf));
        var expected = new EBookReadingProgressListItem(
            AssetId,
            "PDF Book",
            "book.pdf",
            7,
            EBookFormat.Pdf,
            content.LongLength,
            sha,
            persisted.PositionIndex0,
            persisted.PositionCount,
            persisted.UpdatedAtUtc);
        var library = new RouteDetailsLibrary(
            fixture.DetailsFor(AssetId));
        var route = new LibraryEBookReadingProgressRoute(
            new RouteNavigation(
                new SearchNavigationResult(
                    SearchNavigationOutcome.Opened,
                    NavigationVersion: 92),
                library.ChangeSourceIdentity),
            library,
            new RouteProgressQuery(expected),
            fixture.ViewModel,
            (version, assetId) =>
                version == 92 && assetId == AssetId);

        EBookReadingProgressOpenResult result =
            await route.OpenAsync(
                expected,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReadingProgressOpenResult.TargetChanged,
            result);
        Assert.Equal(0, fixture.Reader.OpenCount);
        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(0, progressStore.SaveCallCount);
        Assert.Equal(
            1,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf))
                .PositionIndex0);
    }

    [Fact]
    public async Task Progress_list_open_rejects_changed_persisted_coordinates_without_writing()
    {
        byte[] content = PdfBytes();
        string sha = Convert.ToHexString(SHA256.HashData(content));
        var progressStore = new InMemoryProgressStore();
        progressStore.Seed(
            AssetId,
            content.LongLength,
            sha,
            EBookFormat.Pdf,
            positionIndex0: 1,
            positionCount: 6);
        EBookReaderProgress expectedProgress =
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf));
        progressStore.Seed(
            AssetId,
            content.LongLength,
            sha,
            EBookFormat.Pdf,
            positionIndex0: 4,
            positionCount: 6);
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore);
        var stale = new EBookReadingProgressListItem(
            AssetId,
            "PDF Book",
            "book.pdf",
            7,
            EBookFormat.Pdf,
            content.LongLength,
            sha,
            expectedProgress.PositionIndex0,
            expectedProgress.PositionCount,
            expectedProgress.UpdatedAtUtc);

        EBookReaderProgressOpenResult result =
            await fixture.ViewModel.OpenAtProgressAsync(
                stale,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReaderProgressOpenStatus.TargetChanged,
            result.Status);
        Assert.Null(result.Ticket);
        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(0, progressStore.SaveCallCount);
        Assert.Equal(
            4,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    sha,
                    EBookFormat.Pdf))
                .PositionIndex0);
    }

    [Fact]
    public async Task Pdf_page_image_failure_does_not_record_progress()
    {
        byte[] content = PdfBytes();
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore,
                new FailingPageImageFactory());

        EBookReaderOpenTicket? ticket = await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken);

        Assert.NotNull(ticket);
        Assert.True(fixture.ViewModel.CanRetry);
        Assert.True(fixture.ViewModel.ErrorMessage.Length > 0);
        Assert.Equal(0, progressStore.SaveCallCount);
        Assert.Null(progressStore.Get(
            AssetId,
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Pdf));
    }

    [Fact]
    public async Task Pdf_rotation_survives_page_navigation_and_resets_per_session()
    {
        byte[] firstContent = PdfBytes();
        byte[] secondContent = PdfBytes();
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfPairAsync(
                firstContent,
                secondContent,
                TestContext.Current.CancellationToken);

        Assert.False(fixture.ViewModel.CanRotatePdf);
        Assert.False(fixture.ViewModel.TrySetPdfRotationDegrees(90));
        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.True(fixture.ViewModel.CanRotatePdf);
        Assert.Equal(0, fixture.ViewModel.PdfRotationDegrees);
        Assert.True(fixture.ViewModel.TrySetPdfRotationDegrees(90));
        Assert.Equal("90°", fixture.ViewModel.PdfRotationText);
        Assert.True(fixture.ViewModel.CanResetPdfRotation);

        await fixture.ViewModel.NextPageCommand.ExecuteAsync(null);

        Assert.Equal(1, fixture.ViewModel.PageIndex);
        Assert.Equal(90, fixture.ViewModel.PdfRotationDegrees);
        Assert.True(fixture.ViewModel.TrySetPdfRotationDegrees(270));
        Assert.Equal(270, fixture.ViewModel.PdfRotationDegrees);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            SecondAssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(SecondAssetId, fixture.ViewModel.ActiveAssetId);
        Assert.Equal(0, fixture.ViewModel.PdfRotationDegrees);
        Assert.False(fixture.ViewModel.CanResetPdfRotation);
        Assert.True(fixture.ViewModel.TrySetPdfRotationDegrees(180));

        await fixture.ViewModel.CloseAsync(
            TestContext.Current.CancellationToken);
        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(0, fixture.ViewModel.PdfRotationDegrees);
        Assert.False(fixture.ViewModel.CanRotatePdf);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Pdf,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PdfRotationDegrees);
        Assert.True(fixture.ViewModel.CanRotatePdf);
    }

    [Fact]
    public async Task Pdf_rotation_is_unavailable_for_failed_pages_and_epub_sessions()
    {
        byte[] pdfContent = PdfBytes();
        await using (ReaderFixture failedPdf =
            await ReaderFixture.CreatePdfAsync(
                pdfContent,
                TestContext.Current.CancellationToken,
                progressStore: null,
                pageImageFactory: new FailingPageImageFactory()))
        {
            Assert.NotNull(await failedPdf.ViewModel.OpenAsync(
                AssetId,
                7,
                EBookFormat.Pdf,
                TestContext.Current.CancellationToken));
            Assert.False(failedPdf.ViewModel.CanRotatePdf);
            Assert.False(failedPdf.ViewModel.TrySetPdfRotationDegrees(90));
            Assert.Equal(0, failedPdf.ViewModel.PdfRotationDegrees);
        }

        byte[] epubContent = EpubBytes(firstReadable: true);
        await using ReaderFixture epub =
            await ReaderFixture.CreateAsync(
                epubContent,
                TestContext.Current.CancellationToken);
        Assert.NotNull(await epub.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.False(epub.ViewModel.CanRotatePdf);
        Assert.False(epub.ViewModel.TrySetPdfRotationDegrees(180));
        Assert.Equal(0, epub.ViewModel.PdfRotationDegrees);
    }

    [Fact]
    public async Task Progress_restore_failure_does_not_rewrite_initial_position()
    {
        byte[] content = PdfBytes();
        var progressStore = new InMemoryProgressStore();
        progressStore.Seed(
            AssetId,
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Pdf,
            positionIndex0: 2,
            positionCount: 6);
        progressStore.FailNextGet = true;
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "could not be read",
            fixture.ViewModel.ProgressNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, progressStore.SaveCallCount);
        Assert.Equal(
            2,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Pdf))
                .PositionIndex0);

        fixture.ViewModel.NavigationPositionText = "4";
        await fixture.ViewModel.JumpToNavigationPositionCommand
            .ExecuteAsync(null);
        Assert.Equal(3, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "saved",
            fixture.ViewModel.ProgressNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            3,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Pdf))
                .PositionIndex0);
    }

    [Fact]
    public async Task Progress_with_wrong_position_count_opens_first_without_rewrite()
    {
        byte[] content = PdfBytes();
        var progressStore = new InMemoryProgressStore();
        progressStore.Seed(
            AssetId,
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Pdf,
            positionIndex0: 4,
            positionCount: 9);
        await using ReaderFixture fixture =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore);

        Assert.NotNull(await fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));

        Assert.Equal(0, fixture.ViewModel.PageIndex);
        Assert.Contains(
            "no longer matches",
            fixture.ViewModel.ProgressNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, progressStore.SaveCallCount);
        EBookReaderProgress unchanged = Assert.IsType<EBookReaderProgress>(
            progressStore.Get(
                AssetId,
                content.LongLength,
                Convert.ToHexString(SHA256.HashData(content)),
                EBookFormat.Pdf));
        Assert.Equal(4, unchanged.PositionIndex0);
        Assert.Equal(9, unchanged.PositionCount);
    }

    [Fact]
    public async Task Progress_read_completed_after_close_is_discarded()
    {
        byte[] content = EpubBytes(firstReadable: true);
        var progressStore = new InMemoryProgressStore();
        await using ReaderFixture fixture = await ReaderFixture.CreateAsync(
            content,
            TestContext.Current.CancellationToken,
            progressStore: progressStore);
        var entered =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var release =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.AfterNextGetProgressAsync = async () =>
        {
            entered.TrySetResult();
            await release.Task;
        };

        Task<EBookReaderOpenTicket?> opening = fixture.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task closing = fixture.ViewModel.CloseAsync(
            CancellationToken.None);
        release.TrySetResult();
        await Task.WhenAll(opening, closing);

        Assert.Null(await opening);
        Assert.False(fixture.ViewModel.IsOpen);
        Assert.Equal(string.Empty, fixture.ViewModel.ProgressNotice);
        Assert.Equal(0, progressStore.SaveCallCount);
        Assert.True(fixture.ReadUse.Disposed);
    }

    [Theory]
    [InlineData(EBookFormat.Pdf, true)]
    [InlineData(EBookFormat.Pdf, false)]
    [InlineData(EBookFormat.Epub, true)]
    [InlineData(EBookFormat.Epub, false)]
    public async Task Open_progress_window_tracks_later_positions_and_successful_retries(
        EBookFormat format, bool active)
    {
        var token = TestContext.Current.CancellationToken;
        bool pdf = format == EBookFormat.Pdf;
        byte[] content = pdf ? PdfBytes() : EpubBytes(firstReadable: true);
        await using var database = await SqliteProgressFixture.CreateAsync(
            AssetId, pdf ? "book.pdf" : "book.epub", content, token);
        var writes = new ImmediateWriteGate();
        await using var fixture = pdf
            ? await ReaderFixture.CreatePdfAsync(content, token, database.CreateStore(), uiWrites: writes)
            : await ReaderFixture.CreateAsync(content, token, progressStore: database.CreateStore(), uiWrites: writes);
        var reader = fixture.ViewModel;
        int membershipChanges = 0;
        reader.ReadingProgressCommitted += () => membershipChanges++;
        Assert.NotNull(await reader.OpenAsync(AssetId, 7, format, token));
        Assert.Equal(1, membershipChanges);

        var window = new Pages.ReadingProgressListViewModelTests.ProgressTestWindow();
        await using var coordinator = window.CreateCoordinator(database.CreateQuery(), reader);
        Assert.Equal(ReadingProgressWindowOpenResult.OpenedOrActivated, await coordinator.OpenAsync(token));
        var list = window.List;
        list.SelectedKind = Assert.Single(list.KindOptions,
            kind => kind.Kind == Desktop.Pages.ReadingProgressKind.EBooks);
        await window.WaitForLoadAsync(token);
        var initial = Assert.Single(list.Items);
        list.SelectedItem = initial;
        Assert.Equal(0, initial.EBookItem!.PositionIndex0);

        window.IsActive = active;
        reader.NavigationPositionText = "3";
        await reader.JumpToNavigationPositionCommand.ExecuteAsync(null);
        Assert.Equal(2, reader.PageIndex);
        if (!active)
        {
            Assert.Same(initial, list.SelectedItem);
            window.Activate();
            await list.RefreshAfterReadingProgressChangedAsync(() => window.IsActive);
        }
        await window.WaitForLoadAsync(token);
        var moved = Assert.Single(list.Items);
        Assert.Equal(2, moved.EBookItem!.PositionIndex0);
        Assert.Same(moved, list.SelectedItem);

        fixture.Reader.NextProgressResult = new(EBookReaderProgressSaveStatus.Unavailable, null);
        reader.NavigationPositionText = "1";
        await reader.JumpToNavigationPositionCommand.ExecuteAsync(null);
        Assert.True(reader.CanRetryProgressSave);
        Assert.Same(moved, list.SelectedItem);
        await reader.RetryProgressSaveCommand.ExecuteAsync(null);
        await window.WaitForLoadAsync(token);
        Assert.Equal(0, Assert.Single(list.Items).EBookItem!.PositionIndex0);
        Assert.Equal(1, membershipChanges);

        list.SelectedKind = list.KindOptions[0];
        await window.WaitForLoadAsync(token);
        Assert.Empty(list.Items);
        int loads = 0;
        list.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(list.IsLoading) && list.IsLoading)
                loads++;
        };
        reader.NavigationPositionText = "3";
        await reader.JumpToNavigationPositionCommand.ExecuteAsync(null);
        Assert.Equal(2, reader.PageIndex);
        Assert.Equal(0, loads);
        Assert.True(await coordinator.CloseForShutdownAsync(token));
        int dispatchCount = window.DispatchCount;
        reader.NavigationPositionText = "1";
        await reader.JumpToNavigationPositionCommand.ExecuteAsync(null);
        Assert.Equal(0, reader.PageIndex);
        Assert.Equal(dispatchCount, window.DispatchCount);
    }

    [Theory]
    [InlineData(EBookFormat.Pdf)]
    [InlineData(EBookFormat.Epub)]
    public async Task Retry_progress_save_writes_the_displayed_position_to_sqlite_without_reloading(EBookFormat format)
    {
        var token = TestContext.Current.CancellationToken;
        bool pdf = format == EBookFormat.Pdf;
        byte[] content = pdf ? PdfBytes() : EpubBytes(firstReadable: true);
        await using var database = await SqliteProgressFixture.CreateAsync(
            AssetId, pdf ? "book.pdf" : "book.epub", content, token);
        var writes = new ImmediateWriteGate();

        await using (var fixture = pdf
            ? await ReaderFixture.CreatePdfAsync(content, token, database.CreateStore(), uiWrites: writes)
            : await ReaderFixture.CreateAsync(content, token, progressStore: database.CreateStore(), uiWrites: writes))
        {
            var vm = fixture.ViewModel;
            Assert.False(vm.CanRetryProgressSave);
            await vm.RetryProgressSaveCommand.ExecuteAsync(null);
            Assert.NotNull(await vm.OpenAsync(AssetId, 7, format, token));
            Assert.Equal(0, vm.PageIndex);
            Assert.False(vm.CanRetryProgressSave);
            fixture.Reader.NextProgressResult = new(EBookReaderProgressSaveStatus.Unavailable, null);
            vm.NavigationPositionText = "3";
            await vm.JumpToNavigationPositionCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.PageIndex);
            Assert.True(vm.RetryProgressSaveCommand.CanExecute(null));
            Assert.Equal(Visibility.Visible, vm.RetryProgressSaveVisibility);
            Assert.False(vm.CanRetry);
            Assert.Equal(0, Assert.IsType<EBookReaderProgress>(
                await database.ReadProgressAsync(content, format, token)).PositionIndex0);
            var image = vm.PageImage;
            string text = vm.ChapterText;
            int reads = fixture.Reader.ChapterReadCount;
            int opens = fixture.Reader.OpenCount;
            int writeCount = writes.BeginCount;

            // A nominal success for another position does not confirm the requested write.
            fixture.Reader.NextProgressResult = new(EBookReaderProgressSaveStatus.Saved,
                new EBookReaderProgress(0, vm.PageCount, DateTimeOffset.UtcNow));
            await vm.RetryProgressSaveCommand.ExecuteAsync(null);
            Assert.True(vm.CanRetryProgressSave);
            Assert.Contains("could not be saved", vm.ProgressNotice, StringComparison.Ordinal);
            await vm.RetryProgressSaveCommand.ExecuteAsync(null);
            Assert.False(vm.CanRetryProgressSave);
            Assert.Equal("Reading position saved.", vm.ProgressNotice);
            Assert.Equal(Visibility.Collapsed, vm.RetryProgressSaveVisibility);
            await vm.RetryProgressSaveCommand.ExecuteAsync(null);
            Assert.Equal(writeCount + 2, writes.BeginCount);
            Assert.Same(image, vm.PageImage);
            Assert.Equal(text, vm.ChapterText);
            Assert.Equal(reads, fixture.Reader.ChapterReadCount);
            Assert.Equal(opens, fixture.Reader.OpenCount);
            Assert.Equal(2, Assert.IsType<EBookReaderProgress>(
                await database.ReadProgressAsync(content, format, token)).PositionIndex0);
        }

        await using var cold = pdf
            ? await ReaderFixture.CreatePdfAsync(content, token, database.CreateStore())
            : await ReaderFixture.CreateAsync(content, token, progressStore: database.CreateStore());
        Assert.NotNull(await cold.ViewModel.OpenAsync(AssetId, 7, format, token));
        Assert.Equal(2, cold.ViewModel.PageIndex);
        if (pdf)
            Assert.NotNull(cold.ViewModel.PageImage);
        else
            Assert.Contains("第三章", cold.ViewModel.ChapterText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_progress_save_is_single_flight_and_an_admitted_save_drains_on_close()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] content = PdfBytes();
        var store = new InMemoryProgressStore { FailNextSave = true };
        var writes = new ImmediateWriteGate();
        await using var fixture = await ReaderFixture.CreatePdfAsync(content, token, store, uiWrites: writes);
        var vm = fixture.ViewModel;
        int confirmations = 0;
        vm.ReadingPositionConfirmed += () => confirmations++;
        Assert.NotNull(await vm.OpenAsync(AssetId, 7, token));
        Assert.True(vm.CanRetryProgressSave);
        Assert.Equal(0, confirmations);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeNextSaveAsync = () =>
        {
            started.TrySetResult();
            return release.Task;
        };

        Task retry = vm.RetryProgressSaveCommand.ExecuteAsync(null);
        Task close;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(vm.CanRetryProgressSave);
            Assert.Equal("Saving reading position…", vm.ProgressNotice);
            await vm.RetryProgressSaveCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(2, store.SaveCallCount);
            close = vm.CloseAsync(token);
            Assert.False(close.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }
        await Task.WhenAll(retry, close).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.False(vm.IsOpen);
        Assert.False(vm.CanRetryProgressSave);
        Assert.Empty(vm.ProgressNotice);
        Assert.Equal(1, writes.BeginCount);
        Assert.Equal(1, confirmations);
        Assert.Equal(0, Assert.IsType<EBookReaderProgress>(store.Get(
            AssetId, content.LongLength, Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Pdf)).PositionIndex0);
    }

    [Fact]
    public async Task Retry_progress_save_ignores_restore_errors_and_expires_when_the_reader_moves()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new InMemoryProgressStore { FailNextGet = true };
        var writes = new ImmediateWriteGate();
        await using var fixture = await ReaderFixture.CreatePdfAsync(PdfBytes(), token, store, uiWrites: writes);
        var vm = fixture.ViewModel;
        Assert.NotNull(await vm.OpenAsync(AssetId, 7, token));
        Assert.Contains("could not be read", vm.ProgressNotice, StringComparison.Ordinal);
        Assert.False(vm.CanRetryProgressSave);
        await vm.RetryProgressSaveCommand.ExecuteAsync(null);
        Assert.Equal(0, store.SaveCallCount);
        store.FailNextSave = true;
        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.True(vm.CanRetryProgressSave);
        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.PageIndex);
        Assert.False(vm.CanRetryProgressSave);
        await vm.RetryProgressSaveCommand.ExecuteAsync(null);
        Assert.Equal(2, store.SaveCallCount);
        Assert.Equal(0, writes.BeginCount);
    }

    [Fact]
    public async Task Failed_progress_save_keeps_newer_memory_position_for_same_host()
    {
        byte[] content = PdfBytes();
        var progressStore = new InMemoryProgressStore();
        progressStore.Seed(
            AssetId,
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)),
            EBookFormat.Pdf,
            positionIndex0: 1,
            positionCount: 6);
        progressStore.FailNextSave = true;
        await using ReaderFixture first =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore);
        Assert.NotNull(await first.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, first.ViewModel.PageIndex);

        first.ViewModel.NavigationPositionText = "5";
        await first.ViewModel.JumpToNavigationPositionCommand
            .ExecuteAsync(null);
        Assert.Equal(4, first.ViewModel.PageIndex);
        Assert.Contains(
            "could not be saved",
            first.ViewModel.ProgressNotice,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            1,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Pdf))
                .PositionIndex0);

        await using (ReaderFixture coldHost =
                     await ReaderFixture.CreatePdfAsync(
                         content,
                         TestContext.Current.CancellationToken,
                         progressStore))
        {
            Assert.NotNull(await coldHost.ViewModel.OpenAsync(
                AssetId,
                7,
                TestContext.Current.CancellationToken));
            Assert.Equal(1, coldHost.ViewModel.PageIndex);
        }

        await first.ViewModel.CloseAsync(CancellationToken.None);
        Assert.NotNull(await first.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(4, first.ViewModel.PageIndex);
        Assert.Equal(
            4,
            Assert.IsType<EBookReaderProgress>(
                progressStore.Get(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Pdf))
                .PositionIndex0);
    }

    [Fact]
    public async Task Epub_real_sqlite_progress_reopens_through_new_service_and_view_model()
    {
        byte[] content = EpubBytes(firstReadable: true);
        await using SqliteProgressFixture database =
            await SqliteProgressFixture.CreateAsync(
                AssetId,
                "book.epub",
                content,
                TestContext.Current.CancellationToken);

        await using (ReaderFixture first =
                     await ReaderFixture.CreateAsync(
                         content,
                         TestContext.Current.CancellationToken,
                         progressStore: database.CreateStore()))
        {
            Assert.NotNull(await first.ViewModel.OpenAsync(
                AssetId,
                7,
                EBookFormat.Epub,
                TestContext.Current.CancellationToken));
            await first.ViewModel.NextPageCommand.ExecuteAsync(null);
            await first.ViewModel.NextPageCommand.ExecuteAsync(null);
            Assert.Equal(2, first.ViewModel.PageIndex);
            Assert.Contains("第三章", first.ViewModel.ChapterText);
            Assert.Equal(
                2,
                Assert.IsType<EBookReaderProgress>(
                    await database.ReadProgressAsync(
                        content,
                        EBookFormat.Epub,
                        TestContext.Current.CancellationToken))
                    .PositionIndex0);
        }

        var secondStore = database.CreateStore();
        EBookReaderProgress persisted =
            Assert.IsType<EBookReaderProgress>(
                await secondStore.GetAsync(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Epub,
                    TestContext.Current.CancellationToken));
        await using ReaderFixture second =
            await ReaderFixture.CreateAsync(
                content,
                TestContext.Current.CancellationToken,
                progressStore: secondStore);

        Assert.NotNull(await second.ViewModel.OpenAsync(
            AssetId,
            7,
            EBookFormat.Epub,
            TestContext.Current.CancellationToken));
        Assert.Equal(2, second.ViewModel.PageIndex);
        Assert.Contains("第三章", second.ViewModel.ChapterText);
        EBookReaderProgress unchanged =
            Assert.IsType<EBookReaderProgress>(
                await secondStore.GetAsync(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Epub,
                    TestContext.Current.CancellationToken));
        Assert.Equal(persisted.UpdatedAtUtc, unchanged.UpdatedAtUtc);
    }

    [Fact]
    public async Task Pdf_real_sqlite_progress_reopens_through_new_service_and_view_model()
    {
        byte[] content = PdfBytes();
        await using SqliteProgressFixture database =
            await SqliteProgressFixture.CreateAsync(
                AssetId,
                "book.pdf",
                content,
                TestContext.Current.CancellationToken);

        await using (ReaderFixture first =
                     await ReaderFixture.CreatePdfAsync(
                         content,
                         TestContext.Current.CancellationToken,
                         database.CreateStore()))
        {
            Assert.NotNull(await first.ViewModel.OpenAsync(
                AssetId,
                7,
                TestContext.Current.CancellationToken));
            first.ViewModel.NavigationPositionText = "5";
            await first.ViewModel.JumpToNavigationPositionCommand
                .ExecuteAsync(null);
            Assert.Equal(4, first.ViewModel.PageIndex);
            Assert.False(first.ViewModel.CanRetry);
            Assert.NotNull(first.ViewModel.PageImage);
            Assert.Equal(
                4,
                Assert.IsType<EBookReaderProgress>(
                    await database.ReadProgressAsync(
                        content,
                        EBookFormat.Pdf,
                        TestContext.Current.CancellationToken))
                    .PositionIndex0);
        }

        var secondStore = database.CreateStore();
        EBookReaderProgress persisted =
            Assert.IsType<EBookReaderProgress>(
                await secondStore.GetAsync(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken));
        await using ReaderFixture second =
            await ReaderFixture.CreatePdfAsync(
                content,
                TestContext.Current.CancellationToken,
                secondStore);

        Assert.NotNull(await second.ViewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken));
        Assert.Equal(4, second.ViewModel.PageIndex);
        Assert.False(second.ViewModel.CanRetry);
        Assert.NotNull(second.ViewModel.PageImage);
        EBookReaderProgress unchanged =
            Assert.IsType<EBookReaderProgress>(
                await secondStore.GetAsync(
                    AssetId,
                    content.LongLength,
                    Convert.ToHexString(SHA256.HashData(content)),
                    EBookFormat.Pdf,
                    TestContext.Current.CancellationToken));
        Assert.Equal(persisted.UpdatedAtUtc, unchanged.UpdatedAtUtc);
    }

    [Fact]
    public async Task Default_open_overload_still_requests_pdf()
    {
        var reader = new RecordingReaderService();
        await using var viewModel = new EBookPdfReaderViewModel(
            reader,
            new RejectingRenderer(),
            UiStringTestData.FromResources("en-US"));

        EBookReaderOpenTicket? ticket = await viewModel.OpenAsync(
            AssetId,
            7,
            TestContext.Current.CancellationToken);

        Assert.Null(ticket);
        Assert.Equal(EBookFormat.Pdf, reader.LastOpenRequest?.Format);
        Assert.Equal(EBookFormat.Pdf, viewModel.ActiveFormat);
        Assert.False(viewModel.CanDecreaseEpubFontSize);
        Assert.False(viewModel.CanIncreaseEpubFontSize);
        Assert.False(viewModel.CanResetEpubFontSize);
    }

    private static async Task JumpToPositionAsync(
        EBookPdfReaderViewModel viewModel,
        int oneBasedPosition)
    {
        viewModel.NavigationPositionText =
            oneBasedPosition.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        await viewModel.JumpToNavigationPositionCommand.ExecuteAsync(null);
    }

    private static byte[] PdfBytes() =>
        Encoding.ASCII.GetBytes(
            "%PDF-1.7\n"
            + "1 0 obj << /Type /Catalog >> endobj\n"
            + "trailer << /Root 1 0 R >>\n%%EOF\n");

    private static byte[] EpubBytes(
        bool firstReadable = false,
        bool useNcx = false,
        string? firstXhtml = null,
        string? textXhtml = null,
        string? navigationXhtml = null,
        string? ncxXml = null,
        string? middleXhtml = null)
    {
        string firstPath = firstReadable ? "first.xhtml" : "svg.svg";
        string firstMediaType = firstReadable
            ? "application/xhtml+xml"
            : "image/svg+xml";
        const string container =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<container xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\" version=\"1.0\">" +
            "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" " +
            "media-type=\"application/oebps-package+xml\"/></rootfiles>" +
            "</container>";
        string package =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"" +
            (useNcx ? "2.0" : "3.0") + "\">" +
            "<manifest>" +
            "<item id=\"svg\" href=\"" + firstPath +
            "\" media-type=\"" + firstMediaType + "\"/>" +
            "<item id=\"empty\" href=\"empty.xhtml\" media-type=\"application/xhtml+xml\"/>" +
            "<item id=\"text\" href=\"text.xhtml\" media-type=\"application/xhtml+xml\"/>" +
            (useNcx
                ? "<item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>"
                : "<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>") +
            "</manifest><spine" +
            (useNcx ? " toc=\"ncx\"" : string.Empty) +
            "><itemref idref=\"svg\"/>" +
            "<itemref idref=\"empty\"/><itemref idref=\"text\"/>" +
            "</spine></package>";
        const string svg =
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><text>SVG only</text></svg>";
        const string readableFirst =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>First readable</h1></body></html>";
        const string empty =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<img src=\"x.png\"/><script>bad()</script></body></html>";
        string text = textXhtml ??
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第三章</h1><p>你<em>好</em>，世界</p>" +
            "<p id=\"para\">Second<br/>line.</p></body></html>";
        string middle = middleXhtml ?? empty;
        string first = firstXhtml ?? readableFirst;
        string navigation = navigationXhtml ??
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"text.xhtml#para\">正文词条</a></li>" +
            "<li><a href=\"./" + firstPath + "\">插图词条</a><ol>" +
            "<li><a href=\"../OEBPS/empty.xhtml\">无字词条</a></li>" +
            "</ol></li></ol></nav></body></html>";
        string ncx = ncxXml ??
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!DOCTYPE ncx PUBLIC \"-//NISO//DTD ncx 2005-1//EN\" " +
            "\"http://www.daisy.org/z3986/2005/ncx-2005-1.dtd\">" +
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" " +
            "version=\"2005-1\"><navMap>" +
            "<navPoint id=\"body\"><navLabel><text>正文词条</text>" +
            "</navLabel><content src=\"text.xhtml#para\"/></navPoint>" +
            "<navPoint id=\"image\"><navLabel><text>插图词条</text>" +
            "</navLabel><content src=\"" + firstPath + "\"/>" +
            "<navPoint id=\"empty\"><navLabel><text>无字词条</text>" +
            "</navLabel><content src=\"empty.xhtml\"/>" +
            "</navPoint></navPoint></navMap></ncx>";

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(
                   output,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            WriteEntry(
                archive,
                "mimetype",
                "application/epub+zip",
                CompressionLevel.NoCompression);
            WriteEntry(archive, "META-INF/container.xml", container);
            WriteEntry(archive, "OEBPS/content.opf", package);
            WriteEntry(
                archive,
                "OEBPS/" + firstPath,
                firstReadable ? first : svg);
            WriteEntry(archive, "OEBPS/empty.xhtml", middle);
            WriteEntry(archive, "OEBPS/text.xhtml", text);
            WriteEntry(
                archive,
                useNcx ? "OEBPS/toc.ncx" : "OEBPS/nav.xhtml",
                useNcx ? ncx : navigation);
        }
        return output.ToArray();
    }

    private static void WriteEntry(
        ZipArchive archive,
        string name,
        string text,
        CompressionLevel compressionLevel = CompressionLevel.Optimal)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, compressionLevel);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            bufferSize: 1024,
            leaveOpen: true);
        writer.Write(text);
    }

    private sealed class TestPreferencesStore : IUiPreferencesStore
    {
        public string FilePath => "preferences/ui-preferences.json";

        public UiPreferencesDocument LoadedDocument { get; init; } =
            new(
                UiPreferencesSchema.Version,
                UiPreferencesLanguage.System,
                UiPreferencesAppearance.System,
                DateTimeOffset.UnixEpoch);

        public UiPreferencesSaveResult SaveResult { get; init; } =
            new(true, null);

        public UiPreferencesDocument? Saved { get; private set; }

        public int SaveCount { get; private set; }

        public Task<UiPreferencesLoadResult> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new UiPreferencesLoadResult(
                LoadedDocument,
                UiPreferencesLoadState.Loaded,
                null,
                null));
        }

        public Task<UiPreferencesSaveResult> SaveAsync(
            UiPreferencesDocument document,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Saved = document;
            SaveCount++;
            return Task.FromResult(SaveResult);
        }
    }

    private sealed class ImmediateWriteGate : IUiWriteGate
    {
        public int BeginCount { get; private set; }

        public IMediaOperationLease Begin(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BeginCount++;
            return new Lease(cancellationToken);
        }

        public void StopAccepting()
        {
        }

        private sealed class Lease(CancellationToken cancellationToken)
            : IMediaOperationLease
        {
            public CancellationToken CancellationToken { get; } =
                cancellationToken;

            public ValueTask DisposeAsync() =>
                ValueTask.CompletedTask;
        }
    }

    private sealed class ReaderFixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly TrackedMediaPreviewResolver _tracked;
        private readonly IReadOnlyDictionary<Guid, TestReadUse> _readUses;
        private readonly IReadOnlyDictionary<Guid, LibraryAssetDetailsDto>
            _details;

        private ReaderFixture(
            string root,
            IReadOnlyDictionary<Guid, TestReadUse> readUses,
            IReadOnlyDictionary<Guid, LibraryAssetDetailsDto> details,
            TrackedMediaPreviewResolver tracked,
            HoldingReaderService reader,
            EBookPdfReaderViewModel viewModel,
            UiPreferencesRuntime? preferences)
        {
            _root = root;
            _readUses = readUses;
            _details = details;
            _tracked = tracked;
            Reader = reader;
            ViewModel = viewModel;
            Preferences = preferences;
        }

        public TestReadUse ReadUse => _readUses[AssetId];

        public HoldingReaderService Reader { get; }

        public EBookPdfReaderViewModel ViewModel { get; }

        public UiPreferencesRuntime? Preferences { get; }

        public TestReadUse ReadUseFor(Guid assetId) =>
            _readUses[assetId];

        public LibraryAssetDetailsDto DetailsFor(Guid assetId) =>
            _details[assetId];

        public static async Task<ReaderFixture> CreateAsync(
            byte[] content,
            CancellationToken cancellationToken,
            IEBookReaderBookmarkStore? bookmarkStore = null,
            IEBookReaderProgressStore? progressStore = null,
            IEBookReaderBookmarkDeleteConfirmationService?
                deleteConfirmation = null,
            UiPreferencesRuntime? preferences = null,
            IUiWriteGate? uiWrites = null) =>
            await CreateAsync(
                [
                    (AssetId, "book.epub", "Book", content)
                ],
                cancellationToken,
                bookmarkStore,
                progressStore,
                deleteConfirmation: deleteConfirmation,
                preferences: preferences,
                uiWrites: uiWrites);

        public static async Task<ReaderFixture> CreatePdfAsync(
            byte[] content,
            CancellationToken cancellationToken,
            IEBookReaderProgressStore? progressStore = null,
            IEBookReaderPageImageFactory? pageImageFactory = null,
            IEBookReaderBookmarkStore? bookmarkStore = null,
            int pageCount = 6,
            IUiWriteGate? uiWrites = null) =>
            await CreateAsync(
                [
                    (AssetId, "book.pdf", "PDF Book", content)
                ],
                cancellationToken,
                bookmarkStore: bookmarkStore,
                progressStore: progressStore,
                renderer: new FixedPdfRenderer(pageCount: pageCount),
                pageImageFactory: pageImageFactory ?? new TestPageImageFactory(),
                uiWrites: uiWrites);

        public static async Task<ReaderFixture> CreatePdfPairAsync(
            byte[] firstContent,
            byte[] secondContent,
            CancellationToken cancellationToken,
            IEBookReaderProgressStore? progressStore = null,
            IEBookReaderPageImageFactory? pageImageFactory = null) =>
            await CreateAsync(
                [
                    (AssetId, "book.pdf", "PDF Book", firstContent),
                    (SecondAssetId, "book2.pdf", "PDF Book 2", secondContent)
                ],
                cancellationToken,
                bookmarkStore: null,
                progressStore: progressStore,
                renderer: new FixedPdfRenderer(pageCount: 6),
                pageImageFactory:
                    pageImageFactory ?? new TestPageImageFactory());

        public static async Task<ReaderFixture>
            CreateWithSecondBookAsync(
                byte[] firstContent,
                byte[] secondContent,
                CancellationToken cancellationToken,
                IEBookReaderBookmarkStore? bookmarkStore = null,
                IEBookReaderProgressStore? progressStore = null,
                IEBookReaderBookmarkDeleteConfirmationService?
                    deleteConfirmation = null,
                UiPreferencesRuntime? preferences = null,
                IUiWriteGate? uiWrites = null) =>
            await CreateAsync(
                [
                    (AssetId, "book.epub", "Book", firstContent),
                    (SecondAssetId, "book2.epub", "Book 2", secondContent)
                ],
                cancellationToken,
                bookmarkStore,
                progressStore,
                deleteConfirmation: deleteConfirmation,
                preferences: preferences,
                uiWrites: uiWrites);

        private static async Task<ReaderFixture> CreateAsync(
            IReadOnlyList<(
                Guid AssetId,
                string Filename,
                string DisplayName,
                byte[] Content)> books,
            CancellationToken cancellationToken,
            IEBookReaderBookmarkStore? bookmarkStore = null,
            IEBookReaderProgressStore? progressStore = null,
            IPdfDocumentRenderer? renderer = null,
            IEBookReaderPageImageFactory? pageImageFactory = null,
            IEBookReaderBookmarkDeleteConfirmationService?
                deleteConfirmation = null,
            UiPreferencesRuntime? preferences = null,
            IUiWriteGate? uiWrites = null)
        {
            string root = Directory.CreateTempSubdirectory(
                "tracefold-ebook-viewmodel-").FullName;
            try
            {
                var records =
                    new Dictionary<Guid, PreviewPathRecord>();
                var readUses = new Dictionary<Guid, TestReadUse>();
                var normalizedPaths =
                    new Dictionary<Guid, string>();
                var details =
                    new Dictionary<Guid, LibraryAssetDetailsDto>();
                foreach ((Guid assetId, string filename,
                             string displayName, byte[] content) in books)
                {
                    string path = Path.Combine(root, filename);
                    await File.WriteAllBytesAsync(
                        path,
                        content,
                        cancellationToken);
                    string normalizedRelativePath =
                        filename.ToUpperInvariant();
                    records.Add(
                        assetId,
                        new PreviewPathRecord(
                            MediaKind.EBook,
                            path,
                            assetId,
                            normalizedRelativePath));
                    normalizedPaths.Add(
                        assetId,
                        normalizedRelativePath);
                    details.Add(
                        assetId,
                        CreateDetails(
                            assetId,
                            filename,
                            displayName,
                            content));
                }

                var store = new TestPreviewPathStore(records);
                var mediaPreview = new MediaPreviewResolver(store);
                var operations = new MediaOperationCoordinator();
                var tracked = new TrackedMediaPreviewResolver(
                    mediaPreview,
                    operations.Begin,
                    (assetId, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        var readUse = new TestReadUse(
                            root,
                            assetId,
                            normalizedPaths[assetId]);
                        readUses[assetId] = readUse;
                        return ValueTask.FromResult<
                            ILibraryLifecycleReadUse>(
                                readUse);
                    });
                var actualService = new EBookReaderService(
                    new TestLibrary(details),
                    tracked,
                    new Win32LibraryPathIdentityComparer(),
                    new Win32EBookReaderFileVerifier(),
                    bookmarkStore,
                    progressStore);
                var reader = new HoldingReaderService(actualService);
                var viewModel = new EBookPdfReaderViewModel(
                    reader,
                    renderer ?? new RejectingRenderer(),
                    UiStringTestData.FromResources("en-US"),
                    pageImageFactory,
                    deleteConfirmation
                        ?? new TestBookmarkDeleteConfirmation(),
                    preferences,
                    uiWrites);
                return new ReaderFixture(
                    root,
                    readUses,
                    details,
                    tracked,
                    reader,
                    viewModel,
                    preferences);
            }
            catch
            {
                Directory.Delete(root, recursive: true);
                throw;
            }
        }

        private static LibraryAssetDetailsDto CreateDetails(
            Guid assetId,
            string filename,
            string displayName,
            byte[] content) =>
            new(
                new LibraryAssetDto(
                    assetId,
                    filename,
                    displayName,
                    MediaKind.EBook,
                    DateTimeOffset.UnixEpoch,
                    7,
                    HasCustomDisplayName: true,
                    RelativePath: filename,
                    Availability: LibraryAssetAvailability.Available,
                    EntryKind: LibraryAssetEntryKind.File,
                    LifecycleVersion: 1,
                    LifecycleState: LibraryLifecycleState.Active,
                    StorageRoot: LibraryStorageRoot.Library),
                new MetadataDocument(
                    new MetadataOwner(
                        MetadataOwnerKind.MediaAsset,
                        assetId),
                    displayName,
                    [],
                    null,
                    [],
                    7),
                content.LongLength,
                Convert.ToHexString(SHA256.HashData(content)));

        public async ValueTask DisposeAsync()
        {
            await ViewModel.DisposeAsync();
            await _tracked.DisposeAsync();
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class SqliteProgressFixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly IDbContextFactory<MediaDesktopDbContext> _factory;

        private SqliteProgressFixture(
            string root,
            IDbContextFactory<MediaDesktopDbContext> factory)
        {
            _root = root;
            _factory = factory;
        }

        public static async Task<SqliteProgressFixture> CreateAsync(
            Guid assetId,
            string filename,
            byte[] content,
            CancellationToken cancellationToken)
        {
            string root = Directory.CreateTempSubdirectory(
                "tracefold-ebook-progress-e2e-").FullName;
            string databaseDirectory = Path.Combine(root, "database");
            Directory.CreateDirectory(databaseDirectory);
            string databasePath = Path.Combine(
                databaseDirectory,
                "space.db");
            var options = new DbContextOptionsBuilder<
                MediaDesktopDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false
                }.ToString())
                .Options;
            var factory = new SqliteContextFactory(options);
            try
            {
                await using MediaDesktopDbContext context =
                    await factory.CreateDbContextAsync(cancellationToken);
                await context.Database.MigrateAsync(cancellationToken);
                DateTimeOffset now =
                    DateTimeOffset.Parse("2026-11-30T12:00:00Z");
                context.MediaAssets.Add(new MediaAssetRow
                {
                    Id = assetId,
                    MediaKind = MediaKind.EBook,
                    ActualFilename = filename,
                    RelativePath = filename,
                    NormalizedRelativePath =
                        filename.ToUpperInvariant(),
                    StorageRoot = LibraryStorageRoot.Library,
                    DisplayName = "End-to-end book",
                    Size = content.LongLength,
                    Sha256 = Convert.ToHexString(
                        SHA256.HashData(content)),
                    MetadataVersion = 7,
                    LifecycleState = LibraryLifecycleState.Active,
                    LifecycleVersion = 1,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                await context.SaveChangesAsync(cancellationToken);
                return new SqliteProgressFixture(root, factory);
            }
            catch
            {
                Directory.Delete(root, recursive: true);
                throw;
            }
        }

        public IEBookReadingProgressQuery CreateQuery() =>
            new EfEBookReadingProgressQuery(_factory);

        public IEBookReaderProgressStore CreateStore() =>
            new EfEBookReaderProgressStore(_factory);

        public async Task<EBookReaderProgress?> ReadProgressAsync(
            byte[] content,
            EBookFormat format,
            CancellationToken cancellationToken) =>
            await CreateStore().GetAsync(
                AssetId,
                content.LongLength,
                Convert.ToHexString(SHA256.HashData(content)),
                format,
                cancellationToken);

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
            return ValueTask.CompletedTask;
        }

        private sealed class SqliteContextFactory(
            DbContextOptions<MediaDesktopDbContext> options)
            : IDbContextFactory<MediaDesktopDbContext>
        {
            public MediaDesktopDbContext CreateDbContext() =>
                new(options);

            public Task<MediaDesktopDbContext> CreateDbContextAsync(
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(
                    new MediaDesktopDbContext(options));
            }
        }
    }

    private sealed class HoldingReaderService(
        IEBookReaderService inner) : IEBookReaderService
    {
        private readonly TaskCompletionSource _readHeld =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseHeld =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _holdNextBookSearch;

        public bool HoldNextCompletedChapterRead { get; set; }
        public bool FailNextCompletedChapterRead { get; set; }
        public bool ForceNextCompletedChapterNoText { get; set; }
        public string? ReplaceNextCompletedChapterText { get; set; }
        public Func<EBookReaderChapterText, Task>?
            InterceptNextCompletedChapterReadAsync { get; set; }
        public bool HoldNextBookSearch
        {
            get => _holdNextBookSearch;
            set
            {
                _holdNextBookSearch = value;
                if (value)
                {
                    BookSearchHeld =
                        new(TaskCreationOptions.RunContinuationsAsynchronously);
                    ReleaseBookSearch =
                        new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }
        public bool HoldNextRename { get; set; }
        public bool HoldNextSelectionAdd { get; set; }
        public Func<Task>? AfterNextListBookmarksAsync { get; set; }
        public Func<Task>? AfterNextGetProgressAsync { get; set; }
        public EBookReaderProgressSaveResult? NextProgressResult { get; set; }
        public int OpenCount { get; private set; }
        public int ChapterReadCount { get; private set; }
        public TaskCompletionSource RenameStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseRename { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SelectionAddStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSelectionAdd { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource BookSearchHeld { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseBookSearch { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public EBookReaderSession? LastSession { get; private set; }

        public Task ReadHeld => _readHeld.Task;

        public TaskCompletionSource ReleaseHeld => _releaseHeld;

        public async Task<EBookReaderSession> OpenAsync(
            EBookReaderOpenRequest request,
            CancellationToken cancellationToken)
        {
            OpenCount++;
            EBookReaderSession session =
                await inner.OpenAsync(request, cancellationToken);
            LastSession = session;
            return session;
        }

        public async Task<EBookReaderChapterText> ReadChapterTextAsync(
            EBookReaderSession session,
            int spineIndex0,
            CancellationToken cancellationToken)
        {
            ChapterReadCount += 1;
            EBookReaderChapterText result =
                await inner.ReadChapterTextAsync(
                    session,
                    spineIndex0,
                    cancellationToken);
            if (FailNextCompletedChapterRead)
            {
                FailNextCompletedChapterRead = false;
                throw new InvalidOperationException(
                    "fixture chapter read failure");
            }
            if (ForceNextCompletedChapterNoText)
            {
                ForceNextCompletedChapterNoText = false;
                return result with
                {
                    Text = string.Empty,
                    Status = EBookReaderChapterStatus.NoReadableText,
                    Anchors = []
                };
            }
            if (ReplaceNextCompletedChapterText is { } replacement)
            {
                ReplaceNextCompletedChapterText = null;
                return result with
                {
                    Text = replacement,
                    Anchors = []
                };
            }
            if (HoldNextCompletedChapterRead)
            {
                HoldNextCompletedChapterRead = false;
                _readHeld.TrySetResult();
                await _releaseHeld.Task;
            }
            if (InterceptNextCompletedChapterReadAsync is { } intercept)
            {
                InterceptNextCompletedChapterReadAsync = null;
                await intercept(result);
            }
            return result;
        }

        public async Task<EBookReaderTextSearchResult> SearchEpubTextAsync(
            EBookReaderSession session,
            string query,
            CancellationToken cancellationToken)
        {
            EBookReaderTextSearchResult result =
                await inner.SearchEpubTextAsync(
                    session,
                    query,
                    cancellationToken);
            if (HoldNextBookSearch)
            {
                HoldNextBookSearch = false;
                BookSearchHeld.TrySetResult();
                await ReleaseBookSearch.Task;
            }
            return result;
        }

        public async Task<IReadOnlyList<EBookReaderBookmark>>
            ListBookmarksAsync(
            EBookReaderSession session,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<EBookReaderBookmark> result =
                await inner.ListBookmarksAsync(
                    session,
                    cancellationToken);
            Func<Task>? after = AfterNextListBookmarksAsync;
            if (after is not null)
            {
                AfterNextListBookmarksAsync = null;
                await after();
            }
            return result;
        }

        public Task<EBookReaderBookmarkAddResult> AddBookmarkAsync(
            EBookReaderSession session,
            int positionIndex0,
            int positionCount,
            string label,
            CancellationToken cancellationToken) =>
            inner.AddBookmarkAsync(
                session,
                positionIndex0,
                positionCount,
                label,
                cancellationToken);

        public async Task<EBookReaderBookmarkAddResult>
            AddSelectionBookmarkAsync(
            EBookReaderSession session,
            int positionIndex0,
            int positionCount,
            string label,
            string chapterText,
            int selectionStart0,
            int selectionLength,
            CancellationToken cancellationToken)
        {
            if (HoldNextSelectionAdd)
            {
                HoldNextSelectionAdd = false;
                SelectionAddStarted.TrySetResult();
                await ReleaseSelectionAdd.Task;
            }
            return await inner.AddSelectionBookmarkAsync(
                session,
                positionIndex0,
                positionCount,
                label,
                chapterText,
                selectionStart0,
                selectionLength,
                cancellationToken);
        }

        public async Task<EBookReaderBookmarkRenameResult>
            RenameBookmarkAsync(
            EBookReaderSession session,
            EBookReaderBookmark selected,
            string label,
            CancellationToken cancellationToken)
        {
            if (HoldNextRename)
            {
                HoldNextRename = false;
                RenameStarted.TrySetResult();
                await ReleaseRename.Task;
            }
            return await inner.RenameBookmarkAsync(
                session,
                selected,
                label,
                cancellationToken);
        }

        public Task<EBookReaderBookmarkDeleteResult> DeleteBookmarkAsync(
            EBookReaderSession session,
            EBookReaderBookmark selected,
            CancellationToken cancellationToken) =>
            inner.DeleteBookmarkAsync(
                session,
                selected,
                cancellationToken);

        public async Task<EBookReaderProgress?> GetProgressAsync(
            EBookReaderSession session,
            CancellationToken cancellationToken)
        {
            EBookReaderProgress? result =
                await inner.GetProgressAsync(
                    session,
                    cancellationToken);
            Func<Task>? after = AfterNextGetProgressAsync;
            if (after is not null)
            {
                AfterNextGetProgressAsync = null;
                await after();
            }
            return result;
        }

        public Task<EBookReaderProgressSaveResult> SaveProgressAsync(
            EBookReaderSession session,
            int positionIndex0,
            int positionCount,
            CancellationToken cancellationToken)
        {
            if (NextProgressResult is { } result)
            {
                NextProgressResult = null;
                return Task.FromResult(result);
            }
            return inner.SaveProgressAsync(session, positionIndex0, positionCount, cancellationToken);
        }

        public ValueTask RetryRetainedCleanupAsync(
            CancellationToken cancellationToken) =>
            inner.RetryRetainedCleanupAsync(cancellationToken);
    }

    private sealed class RecordingReaderService : IEBookReaderService
    {
        public EBookReaderOpenRequest? LastOpenRequest { get; private set; }

        public Task<EBookReaderSession> OpenAsync(
            EBookReaderOpenRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastOpenRequest = request;
            return Task.FromException<EBookReaderSession>(
                new EBookReaderException(
                    "ebook.reader.invalid_content"));
        }

        public Task<EBookReaderChapterText> ReadChapterTextAsync(
            EBookReaderSession session,
            int spineIndex0,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<EBookReaderTextSearchResult> SearchEpubTextAsync(
            EBookReaderSession session,
            string query,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EBookReaderTextSearchResult(
                Array.Empty<EBookReaderTextSearchHit>(),
                0,
                0,
                0,
                0,
                false));

        public Task<IReadOnlyList<EBookReaderBookmark>> ListBookmarksAsync(
            EBookReaderSession session,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EBookReaderBookmark>>(
                Array.Empty<EBookReaderBookmark>());

        public Task<EBookReaderBookmarkAddResult> AddBookmarkAsync(
            EBookReaderSession session,
            int positionIndex0,
            int positionCount,
            string label,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EBookReaderBookmarkAddResult(
                EBookReaderBookmarkAddStatus.Unavailable,
                null));

        public Task<EBookReaderBookmarkAddResult> AddSelectionBookmarkAsync(
            EBookReaderSession session,
            int positionIndex0,
            int positionCount,
            string label,
            string chapterText,
            int selectionStart0,
            int selectionLength,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EBookReaderBookmarkAddResult(
                EBookReaderBookmarkAddStatus.Unavailable,
                null));

        public Task<EBookReaderBookmarkRenameResult>
            RenameBookmarkAsync(
            EBookReaderSession session,
            EBookReaderBookmark selected,
            string label,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EBookReaderBookmarkRenameResult(
                EBookReaderBookmarkRenameStatus.Unavailable,
                null));

        public Task<EBookReaderBookmarkDeleteResult> DeleteBookmarkAsync(
            EBookReaderSession session,
            EBookReaderBookmark selected,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EBookReaderBookmarkDeleteResult(
                EBookReaderBookmarkDeleteStatus.Unavailable));

        public Task<EBookReaderProgress?> GetProgressAsync(
            EBookReaderSession session,
            CancellationToken cancellationToken) =>
            Task.FromResult<EBookReaderProgress?>(null);

        public Task<EBookReaderProgressSaveResult> SaveProgressAsync(
            EBookReaderSession session,
            int positionIndex0,
            int positionCount,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EBookReaderProgressSaveResult(
                EBookReaderProgressSaveStatus.Unavailable,
                null));

        public ValueTask RetryRetainedCleanupAsync(
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private sealed class TestBookmarkDeleteConfirmation
        : IEBookReaderBookmarkDeleteConfirmationService
    {
        public bool Confirm { get; set; } = true;

        public bool Hold { get; set; }

        public int CallCount { get; private set; }

        public EBookReaderBookmarkDeletePrompt? LastPrompt
        {
            get;
            private set;
        }

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> ConfirmAsync(
            EBookReaderBookmarkDeletePrompt prompt,
            CancellationToken cancellationToken)
        {
            CallCount += 1;
            LastPrompt = prompt;
            Started.TrySetResult();
            if (Hold)
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Confirm;
        }
    }

    private sealed class InMemoryBookmarkStore
        : IEBookReaderBookmarkStore
    {
        private readonly Dictionary<
            (Guid AssetId, long Length, string Sha, EBookFormat Format),
            List<EBookReaderBookmark>> _items = [];

        public int RenameCallCount { get; private set; }
        public int DeleteCallCount { get; private set; }

        public bool RenameConflictOnce { get; set; }
        public bool RenameThrowsOnce { get; set; }

        public Task<IReadOnlyList<EBookReaderBookmark>> ListAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (
                assetId,
                sourceLength,
                sourceSha256.ToUpperInvariant(),
                format);
            return Task.FromResult<IReadOnlyList<EBookReaderBookmark>>(
                _items.TryGetValue(key, out List<EBookReaderBookmark>? rows)
                    ? rows.ToArray()
                    : Array.Empty<EBookReaderBookmark>());
        }

        public Task<EBookReaderBookmarkAddResult> AddAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            CancellationToken cancellationToken) =>
            AddCore(
                assetId,
                sourceLength,
                sourceSha256,
                format,
                positionIndex0,
                positionCount,
                label,
                selection: null,
                cancellationToken);

        public Task<EBookReaderBookmarkAddResult> AddSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            EBookReaderBookmarkSelection selection,
            CancellationToken cancellationToken) =>
            AddCore(
                assetId,
                sourceLength,
                sourceSha256,
                format,
                positionIndex0,
                positionCount,
                label,
                selection,
                cancellationToken);

        private Task<EBookReaderBookmarkAddResult> AddCore(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            EBookReaderBookmarkSelection? selection,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (
                assetId,
                sourceLength,
                sourceSha256.ToUpperInvariant(),
                format);
            if (!_items.TryGetValue(
                    key,
                    out List<EBookReaderBookmark>? rows))
            {
                rows = [];
                _items.Add(key, rows);
            }
            var bookmark = new EBookReaderBookmark(
                Guid.NewGuid(),
                positionIndex0,
                positionCount,
                label,
                DateTimeOffset.UtcNow)
            {
                Selection = selection
            };
            rows.Add(bookmark);
            return Task.FromResult(new EBookReaderBookmarkAddResult(
                EBookReaderBookmarkAddStatus.Added,
                bookmark));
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
            CancellationToken cancellationToken) =>
            RenameCore(
                assetId,
                sourceLength,
                sourceSha256,
                format,
                bookmarkId,
                expectedPositionIndex0,
                expectedPositionCount,
                expectedSelection: null,
                expectedLabel,
                label,
                cancellationToken);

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
                CancellationToken cancellationToken) =>
            RenameCore(
                assetId,
                sourceLength,
                sourceSha256,
                format,
                bookmarkId,
                expectedPositionIndex0,
                expectedPositionCount,
                expectedSelection,
                expectedLabel,
                label,
                cancellationToken);

        private Task<EBookReaderBookmarkRenameResult> RenameCore(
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
            RenameCallCount += 1;
            if (RenameThrowsOnce)
            {
                RenameThrowsOnce = false;
                throw new IOException("fixture bookmark rename failure");
            }
            if (RenameConflictOnce)
            {
                RenameConflictOnce = false;
                return Task.FromResult(
                    new EBookReaderBookmarkRenameResult(
                        EBookReaderBookmarkRenameStatus.Conflict,
                        null));
            }
            var key = (
                assetId,
                sourceLength,
                sourceSha256.ToUpperInvariant(),
                format);
            if (!_items.TryGetValue(
                    key,
                    out List<EBookReaderBookmark>? rows))
            {
                return Task.FromResult(
                    new EBookReaderBookmarkRenameResult(
                        EBookReaderBookmarkRenameStatus.Unavailable,
                        null));
            }
            int index = rows.FindIndex(item =>
                item.Id == bookmarkId
                && item.PositionIndex0 == expectedPositionIndex0
                && item.PositionCount == expectedPositionCount
                && Equals(item.Selection, expectedSelection)
                && StringComparer.Ordinal.Equals(
                    item.Label,
                    expectedLabel));
            if (index < 0)
            {
                return Task.FromResult(
                    new EBookReaderBookmarkRenameResult(
                        EBookReaderBookmarkRenameStatus.Conflict,
                        null));
            }
            string normalizedLabel = label.Trim();
            EBookReaderBookmark current = rows[index];
            if (StringComparer.Ordinal.Equals(
                    current.Label,
                    normalizedLabel))
            {
                return Task.FromResult(
                    new EBookReaderBookmarkRenameResult(
                        EBookReaderBookmarkRenameStatus.Unchanged,
                        current));
            }
            var renamed = current with { Label = normalizedLabel };
            rows[index] = renamed;
            return Task.FromResult(
                new EBookReaderBookmarkRenameResult(
                    EBookReaderBookmarkRenameStatus.Renamed,
                    renamed));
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
            DeleteCallCount += 1;
            var key = (
                assetId,
                sourceLength,
                sourceSha256.ToUpperInvariant(),
                format);
            if (!_items.TryGetValue(
                    key,
                    out List<EBookReaderBookmark>? rows))
            {
                return Task.FromResult(
                    new EBookReaderBookmarkDeleteResult(
                        EBookReaderBookmarkDeleteStatus.Unavailable));
            }
            int anyIndex = rows.FindIndex(item => item.Id == bookmarkId);
            if (anyIndex < 0)
            {
                return Task.FromResult(
                    new EBookReaderBookmarkDeleteResult(
                        EBookReaderBookmarkDeleteStatus.Unavailable));
            }
            int index = rows.FindIndex(item =>
                item.Id == bookmarkId
                && item.PositionIndex0 == expectedPositionIndex0
                && item.PositionCount == expectedPositionCount
                && Equals(item.Selection, expectedSelection)
                && StringComparer.Ordinal.Equals(
                    item.Label,
                    expectedLabel));
            if (index < 0)
            {
                return Task.FromResult(
                    new EBookReaderBookmarkDeleteResult(
                        EBookReaderBookmarkDeleteStatus.Conflict));
            }
            rows.RemoveAt(index);
            return Task.FromResult(
                new EBookReaderBookmarkDeleteResult(
                    EBookReaderBookmarkDeleteStatus.Deleted));
        }

        public bool RenameDirect(Guid bookmarkId, string label)
        {
            foreach (List<EBookReaderBookmark> rows in _items.Values)
            {
                int index = rows.FindIndex(item => item.Id == bookmarkId);
                if (index < 0)
                    continue;
                rows[index] = rows[index] with { Label = label };
                return true;
            }
            return false;
        }

        public bool CorruptSelectionDigest(Guid bookmarkId)
        {
            foreach (List<EBookReaderBookmark> rows in _items.Values)
            {
                int index = rows.FindIndex(item =>
                    item.Id == bookmarkId
                    && item.Selection is not null);
                if (index < 0)
                    continue;
                EBookReaderBookmark bookmark = rows[index];
                rows[index] = bookmark with
                {
                    Selection = bookmark.Selection! with
                    {
                        Digest = new string('0', 64)
                    }
                };
                return true;
            }
            return false;
        }

        public int Count =>
            _items.Values.Sum(rows => rows.Count);
    }

    private sealed class ThrowingBookmarkStore
        : IEBookReaderBookmarkStore
    {
        public Task<IReadOnlyList<EBookReaderBookmark>> ListAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<EBookReaderBookmark>>(
                new IOException("fixture bookmark read failure"));

        public Task<EBookReaderBookmarkAddResult> AddAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            CancellationToken cancellationToken) =>
            Task.FromException<EBookReaderBookmarkAddResult>(
                new IOException("fixture bookmark write failure"));

        public Task<EBookReaderBookmarkAddResult> AddSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            EBookReaderBookmarkSelection selection,
            CancellationToken cancellationToken) =>
            Task.FromException<EBookReaderBookmarkAddResult>(
                new IOException("fixture bookmark write failure"));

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
            CancellationToken cancellationToken) =>
            Task.FromException<EBookReaderBookmarkRenameResult>(
                new IOException("fixture bookmark rename failure"));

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
                CancellationToken cancellationToken) =>
            Task.FromException<EBookReaderBookmarkRenameResult>(
                new IOException("fixture bookmark rename failure"));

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
            CancellationToken cancellationToken) =>
            Task.FromException<EBookReaderBookmarkDeleteResult>(
                new IOException("fixture bookmark delete failure"));
    }

    private sealed class InMemoryProgressStore : IEBookReaderProgressStore
    {
        private readonly Dictionary<
            (Guid AssetId, long Length, string Sha, EBookFormat Format),
            EBookReaderProgress> _items = [];
        private DateTimeOffset _updatedAtUtc =
            DateTimeOffset.Parse("2026-11-30T12:00:00Z");

        public bool FailNextGet { get; set; }

        public bool FailNextSave { get; set; }

        public Func<Task>? BeforeNextSaveAsync { get; set; }

        public int GetCallCount { get; private set; }

        public int SaveCallCount { get; private set; }

        public void Seed(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount)
        {
            _items[Key(
                assetId,
                sourceLength,
                sourceSha256,
                format)] = new EBookReaderProgress(
                    positionIndex0,
                    positionCount,
                    _updatedAtUtc);
        }

        public EBookReaderProgress? Get(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format) =>
            _items.GetValueOrDefault(Key(
                assetId,
                sourceLength,
                sourceSha256,
                format));

        public Task<EBookReaderProgress?> GetAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetCallCount += 1;
            if (FailNextGet)
            {
                FailNextGet = false;
                return Task.FromException<EBookReaderProgress?>(
                    new IOException("fixture progress read failure"));
            }
            return Task.FromResult(Get(
                assetId,
                sourceLength,
                sourceSha256,
                format));
        }

        public async Task<EBookReaderProgressSaveResult> SaveAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCallCount += 1;
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new IOException("fixture progress save failure");
            }
            Func<Task>? before = BeforeNextSaveAsync;
            if (before is not null)
            {
                BeforeNextSaveAsync = null;
                await before();
            }

            var key = Key(
                assetId,
                sourceLength,
                sourceSha256,
                format);
            if (_items.TryGetValue(
                    key,
                    out EBookReaderProgress? existing)
                && existing.PositionIndex0 == positionIndex0
                && existing.PositionCount == positionCount)
            {
                return new EBookReaderProgressSaveResult(
                    EBookReaderProgressSaveStatus.Unchanged,
                    existing);
            }

            _updatedAtUtc = _updatedAtUtc.AddTicks(1);
            var saved = new EBookReaderProgress(
                positionIndex0,
                positionCount,
                _updatedAtUtc);
            _items[key] = saved;
            return new EBookReaderProgressSaveResult(
                EBookReaderProgressSaveStatus.Saved,
                saved);
        }

        private static (
            Guid AssetId,
            long Length,
            string Sha,
            EBookFormat Format) Key(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format) =>
            (assetId,
                sourceLength,
                sourceSha256.ToUpperInvariant(),
                format);
    }

    private sealed class FixedPdfRenderer(int pageCount)
        : IPdfDocumentRenderer
    {
        private static readonly byte[] OnePixelPng =
            Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9h"
                + "AAAACXBIWXMAAAsTAAALEwEAmpwYAAAAjklEQVQ4jc2R"
                + "QQqAMAwEfUEXfaS35Jb4AFGf6RO82pNSqCDRqlQQA71s"
                + "y3SzWxS/Gac0QXlJHSc0XgKgvLxygAjIdoIIyHYCA4DQ"
                + "ACF/cBE04f4JwFdEzr4LGpTne4CmVzm9czEcCwi6DfAy"
                + "J+Q62Mb+sjnY1/eoKQj5sqlh9aCdhngAKHXJGpXbW8Bns"
                + "wJq2YLgeJIISAAAAABJRU5ErkJggg==");

        public Task<IRenderedPdfDocument> OpenAsync(
            ReadOnlyMemory<byte> content,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IRenderedPdfDocument>(
                new Document(pageCount, OnePixelPng));
        }

        private sealed class Document(
            int pageCount,
            byte[] onePixelPng) : IRenderedPdfDocument
        {
            public int PageCount { get; } = pageCount;

            public Task<byte[]> RenderPagePngAsync(
                int pageIndex,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((uint)pageIndex >= (uint)PageCount)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(pageIndex));
                }
                return Task.FromResult(onePixelPng);
            }

            public ValueTask DisposeAsync() =>
                ValueTask.CompletedTask;
        }
    }

    private sealed class TestPageImageFactory
        : IEBookReaderPageImageFactory
    {
        public Task<ImageSource> CreateAsync(
            byte[] png,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The test host has no initialized WinUI apartment. This object is
            // only a non-null publish marker; production uses the real
            // BitmapImage.SetSourceAsync adapter.
            return Task.FromResult(
                (ImageSource)RuntimeHelpers.GetUninitializedObject(
                    typeof(ImageSource)));
        }
    }

    private sealed class SwitchablePageImageFactory
        : IEBookReaderPageImageFactory
    {
        public bool FailNext { get; set; }

        public bool HoldNext { get; set; }

        public int CallCount { get; private set; }

        public TaskCompletionSource HoldStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseHeld { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ImageSource> CreateAsync(
            byte[] png,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount += 1;
            if (HoldNext)
            {
                HoldNext = false;
                HoldStarted.TrySetResult();
                await ReleaseHeld.Task.WaitAsync(cancellationToken);
            }
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException(
                    "fixture image decode failure");
            }
            return (ImageSource)RuntimeHelpers.GetUninitializedObject(
                typeof(ImageSource));
        }
    }

    private sealed class FailingPageImageFactory
        : IEBookReaderPageImageFactory
    {
        public Task<ImageSource> CreateAsync(
            byte[] png,
            CancellationToken cancellationToken) =>
            Task.FromException<ImageSource>(
                new InvalidOperationException(
                    "fixture image decode failure"));
    }

    private sealed class RejectingRenderer : IPdfDocumentRenderer
    {
        public Task<IRenderedPdfDocument> OpenAsync(
            ReadOnlyMemory<byte> content,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException(
                "PDF rendering is not expected in EPUB tests.");
    }

    private sealed class TestPreviewPathStore(
        IReadOnlyDictionary<Guid, PreviewPathRecord> records)
        : IPreviewPathStore
    {
        public Task<PreviewPathRecord?> FindAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<PreviewPathRecord?>(
                records.GetValueOrDefault(owner.Id));
        }
    }

    private sealed class TestLibrary(
        IReadOnlyDictionary<Guid, LibraryAssetDetailsDto> details)
        : ILibraryQueryService
    {
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LibraryAssetDto>>([]);

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryAssetDetailsDto?>(
                details.GetValueOrDefault(assetId));
        }
    }

    private sealed class RouteProgressQuery(
        EBookReadingProgressListItem expected)
        : IEBookReadingProgressQuery
    {
        public int FindCalls { get; private set; }

        public Task<EBookReadingProgressListPage> QueryAsync(
            int offset,
            int pageSize,
            string? searchText,
            CancellationToken cancellationToken)
        {
            _ = searchText;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new EBookReadingProgressListPage([expected], false));
        }

        public Task<EBookReadingProgressListItem?> FindCurrentAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FindCalls++;
            return Task.FromResult<EBookReadingProgressListItem?>(
                assetId == expected.AssetId ? expected : null);
        }
    }

    private sealed class RouteDetailsLibrary : ILibraryQueryService
    {
        private readonly LibraryAssetDetailsDto _initial;
        private LibraryAssetDetailsDto? _current;

        public RouteDetailsLibrary(
            LibraryAssetDetailsDto initial)
        {
            _initial = initial;
            _current = initial;
        }

        public void ChangeSourceIdentity()
        {
            _current = _initial with
            {
                Size = _initial.Size + 1,
                Sha256 = new string('B', 64)
            };
        }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LibraryAssetDto>>([]);

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                assetId == _initial.Card.Id ? _current : null);
        }
    }

    private sealed class RouteNavigation(
        SearchNavigationResult result,
        Action? afterOpen = null)
        : ILibraryAssetNavigationAdapter
    {
        public Task<SearchNavigationResult> OpenLibraryAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            afterOpen?.Invoke();
            return Task.FromResult(result);
        }
    }

    private sealed class TestReadUse(
        string libraryRoot,
        Guid assetId,
        string normalizedRelativePath)
        : ILibraryLifecycleReadUse
    {
        private bool _disposed;

        public bool Disposed => _disposed;

        public bool ReadUseDisposed => _disposed;

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(SpaceId),
            SessionEpoch);

        public Guid? AssetId => assetId;

        public string? NormalizedRelativePath =>
            normalizedRelativePath;

        public RootIdentitySnapshot DataRoot { get; } = Snapshot(libraryRoot);

        public RootIdentitySnapshot? LibraryRoot => DataRoot;

        public string DatabasePath { get; } =
            Path.Combine(libraryRoot, "fixture.db");

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        public ValueTask DisposeAsync()
        {
            _disposed = true;
            return ValueTask.CompletedTask;
        }

        private static RootIdentitySnapshot Snapshot(string path) =>
            new(
                new RootIdentity(1, new string('A', 32)),
                Path.GetFullPath(path),
                [],
                ancestryVerified: true);
    }
}
