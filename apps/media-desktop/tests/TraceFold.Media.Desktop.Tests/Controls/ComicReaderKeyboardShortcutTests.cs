using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Pages;
using Windows.System;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Controls;

public sealed class ComicReaderKeyboardShortcutTests
{
    [Theory]
    [InlineData(
        ComicReaderSessionMode.Reading,
        VirtualKey.Left,
        false,
        false,
        "PreviousPage")]
    [InlineData(
        ComicReaderSessionMode.Reading,
        VirtualKey.Right,
        false,
        false,
        "NextPage")]
    [InlineData(
        ComicReaderSessionMode.Reading,
        VirtualKey.Left,
        false,
        true,
        "NextPage")]
    [InlineData(
        ComicReaderSessionMode.Reading,
        VirtualKey.Right,
        false,
        true,
        "PreviousPage")]
    [InlineData(
        ComicReaderSessionMode.Preview,
        VirtualKey.Left,
        false,
        false,
        "None")]
    [InlineData(
        ComicReaderSessionMode.Editor,
        VirtualKey.Right,
        false,
        true,
        "None")]
    [InlineData(
        ComicReaderSessionMode.Reading,
        VirtualKey.Left,
        true,
        false,
        "None")]
    [InlineData(
        ComicReaderSessionMode.Reading,
        VirtualKey.Right,
        true,
        true,
        "None")]
    public void Reading_canvas_direction_maps_only_unmodified_left_and_right(
        ComicReaderSessionMode mode,
        VirtualKey key,
        bool hasModifier,
        bool rightToLeftReading,
        string expected) =>
        Assert.Equal(
            Enum.Parse<ComicReadingCanvasNavigation>(expected),
            NativeComicReaderControl.ResolveReadingCanvasNavigation(
                canvasHasFocus: true,
                mode,
                key,
                hasModifier,
                rightToLeftReading));

    [Theory]
    [InlineData(VirtualKey.Z, true, false, false, false, false, true, true, "Undo")]
    [InlineData(VirtualKey.Y, true, false, false, false, false, true, true, "Redo")]
    [InlineData(VirtualKey.Z, true, true, false, false, false, true, true, "None")]
    [InlineData(VirtualKey.Z, true, false, true, false, false, true, true, "None")]
    [InlineData(VirtualKey.Z, true, false, false, true, false, true, true, "None")]
    [InlineData(VirtualKey.Z, true, false, false, false, true, true, true, "None")]
    [InlineData(VirtualKey.Z, false, false, false, false, false, true, true, "None")]
    [InlineData(VirtualKey.Z, true, false, false, false, false, false, true, "None")]
    [InlineData(VirtualKey.Y, true, false, false, false, false, true, false, "None")]
    public void Editor_page_list_shortcut_requires_control_only_and_a_legal_command(
        VirtualKey key,
        bool control,
        bool shift,
        bool menu,
        bool windows,
        bool isRepeat,
        bool canUndo,
        bool canRedo,
        string expected) =>
        Assert.Equal(
            Enum.Parse<ComicPageListUndoRedoShortcut>(expected),
            NativeComicReaderControl.ResolvePageListUndoRedoShortcut(
                ComicReaderSessionMode.Editor,
                key,
                control,
                shift,
                menu,
                windows,
                isRepeat,
                canUndo,
                canRedo));

    [Theory]
    [InlineData(ComicReaderSessionMode.Preview)]
    [InlineData(ComicReaderSessionMode.Reading)]
    public void Undo_shortcut_is_inert_outside_the_editor(
        ComicReaderSessionMode mode) =>
        Assert.Equal(
            ComicPageListUndoRedoShortcut.None,
            NativeComicReaderControl.ResolvePageListUndoRedoShortcut(
                mode,
                VirtualKey.Z,
                control: true,
                shift: false,
                menu: false,
                windows: false,
                isRepeat: false,
                canUndo: true,
                canRedo: true));

    [Fact]
    public void Page_list_owns_the_shortcut_route_and_buttons_publish_the_chords()
    {
        string xaml = File.ReadAllText(Path.Combine(
            DesktopRoot(),
            "Controls",
            "NativeComicReaderControl.xaml"));
        string code = File.ReadAllText(Path.Combine(
            DesktopRoot(),
            "Controls",
            "NativeComicReaderControl.xaml.cs"));

        Assert.Contains(
            "x:Name=\"PageList\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "KeyDown=\"OnPageListKeyDown\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AcceleratorKey=\"Ctrl+Z\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.AcceleratorKey=\"Ctrl+Y\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "await _subscribed.UndoCommand.ExecuteAsync(null)",
            code,
            StringComparison.Ordinal);
        Assert.Contains(
            "await _subscribed.RedoCommand.ExecuteAsync(null)",
            code,
            StringComparison.Ordinal);
        Assert.Equal(
            2,
            code.Split(
                "ResolvePageListUndoRedoShortcut(",
                StringSplitOptions.None).Length - 1);
    }

    private static string DesktopRoot()
    {
        string? current = AppContext.BaseDirectory;
        while (current is not null)
        {
            string candidate = Path.Combine(
                current,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            current = Directory.GetParent(current)?.FullName;
        }
        throw new DirectoryNotFoundException(
            "The media-desktop source root was not found.");
    }
}
