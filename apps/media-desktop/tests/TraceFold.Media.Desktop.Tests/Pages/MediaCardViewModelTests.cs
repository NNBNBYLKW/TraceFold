using Microsoft.UI.Xaml.Media;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Processing;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class MediaCardViewModelTests
{
    [Fact]
    public void Inbox_row_accessible_name_contains_visible_name_and_status()
    {
        var row = new InboxCardViewModel(new InboxCardDto(
            Guid.NewGuid(),
            "photo.jpg",
            "旅行记录",
            MediaKind.Image,
            InboxItemState.ReadyToTag,
            "待补资料",
            true),
            UiStringTestData.Inbox());

        Assert.Equal(
            "Inbox file 旅行记录, status Ready to ingest",
            row.AccessibleName);
    }

    [Fact]
    public void Library_row_accessible_name_contains_display_actual_and_kind()
    {
        var row = new LibraryCardViewModel(
            new LibraryAssetDto(
                Guid.NewGuid(),
                "photo.jpg",
                "海边",
                MediaKind.Image,
                DateTimeOffset.Parse("2026-08-22T10:00:00Z")),
            UiStringTestData.Library());

        Assert.Equal("正式文件 海边，实际文件 photo.jpg，图片", row.AccessibleName);
        Assert.Equal("图片", row.MediaKindText);
    }

    [Fact]
    public void Library_row_projects_real_english_resources_and_keeps_user_values()
    {
        var strings = UiStringTestData.FromResources(
            "en-US",
            UiTextKey.LibraryCardAccessibleNameFormat,
            UiTextKey.LibraryMediaKindVideo);
        var row = new LibraryCardViewModel(
            new LibraryAssetDto(
                Guid.NewGuid(),
                "旅行 照片.mp4",
                "旅行记录",
                MediaKind.Video,
                DateTimeOffset.Parse("2026-08-22T10:00:00Z")),
            strings);

        Assert.Equal(
            "Library file 旅行记录, actual file 旅行 照片.mp4, Video",
            row.AccessibleName);
    }

    [Theory]
    [InlineData(typeof(InboxCardViewModel))]
    [InlineData(typeof(LibraryCardViewModel))]
    public void Thumbnail_source_is_an_image_source_instead_of_a_convertible_string(
        Type cardType)
    {
        Type? propertyType = cardType.GetProperty("ThumbnailSource")?.PropertyType;

        Assert.Equal(typeof(ImageSource), propertyType);
    }

    [Fact]
    public void Running_inbox_card_exposes_compact_processing_progress()
    {
        var card = new InboxCardDto(
            Guid.NewGuid(),
            "clip.mp4",
            "clip.mp4",
            MediaKind.Video,
            InboxItemState.Processing,
            "处理中",
            false,
            new ProcessingSummaryDto(
                Guid.NewGuid(),
                ProcessingJobStatus.Running,
                "合并视频和音频",
                "backend-step-text-should-not-render",
                63,
                null,
                false,
                "merge"));

        var viewModel = new InboxCardViewModel(
            card,
            UiStringTestData.Inbox());

        Assert.Equal("Merge audio and video 63%", viewModel.ProgressText);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.ProcessingVisibility);
    }

    [Fact]
    public void Inbox_card_creates_an_immutable_selection_entry()
    {
        Guid id = Guid.NewGuid();
        var card = new InboxCardDto(
            id,
            "photo.jpg",
            "photo.jpg",
            MediaKind.Image,
            InboxItemState.ReadyToTag,
            "待入库",
            true,
            MetadataVersion: 7,
            AllowedActions: InboxAction.Preview | InboxAction.EditMetadata);
        var viewModel = new InboxCardViewModel(
            card,
            UiStringTestData.Inbox());

        InboxSelectionEntry selection = viewModel.SelectionEntry(3);

        Assert.Equal(id, selection.InboxItemId);
        Assert.Equal(7, selection.ExpectedMetadataVersion);
        Assert.Equal(3, selection.Ordinal);
        Assert.Equal(card.AllowedActions, viewModel.AllowedActions);
    }
}
