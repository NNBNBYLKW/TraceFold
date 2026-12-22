using TraceFold.Media.Desktop.Reading;
using Windows.UI;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookReaderPaletteBrushStateTests
{
    [Fact]
    public void Template_state_consumers_retain_brush_identity_across_palette_changes()
    {
        var backgrounds = Enumerable.Range(0, 4)
            .Select(_ => new RecordingColorTarget(
                Color.FromArgb(0, 0, 0, 0)))
            .ToArray();
        var foregrounds = Enumerable.Range(0, 4)
            .Select(_ => new RecordingColorTarget(
                Color.FromArgb(255, 0, 0, 0)))
            .ToArray();
        RecordingColorTarget[] retainedBackgrounds =
            backgrounds.ToArray();
        RecordingColorTarget[] retainedForegrounds =
            foregrounds.ToArray();
        var state = new EBookReaderPaletteBrushState(
            backgrounds,
            foregrounds);

        Color whiteBackground = Color.FromArgb(255, 255, 255, 255);
        Color whiteForeground = Color.FromArgb(255, 31, 31, 31);
        Color paperBackground = Color.FromArgb(255, 245, 235, 216);
        Color paperForeground = Color.FromArgb(255, 58, 49, 38);
        Color darkBackground = Color.FromArgb(255, 23, 23, 23);
        Color darkForeground = Color.FromArgb(255, 240, 240, 240);
        Color highContrastBackground = Color.FromArgb(255, 0, 0, 0);
        Color highContrastForeground = Color.FromArgb(255, 255, 255, 0);
        Color defaultBackground = Color.FromArgb(255, 32, 32, 32);
        Color defaultForeground = Color.FromArgb(255, 245, 245, 245);

        state.Apply(whiteBackground, whiteForeground);
        AssertRetainedColors(
            backgrounds,
            foregrounds,
            retainedBackgrounds,
            retainedForegrounds,
            whiteBackground,
            whiteForeground);

        state.Apply(paperBackground, paperForeground);
        AssertRetainedColors(
            backgrounds,
            foregrounds,
            retainedBackgrounds,
            retainedForegrounds,
            paperBackground,
            paperForeground);

        state.Apply(darkBackground, darkForeground);
        AssertRetainedColors(
            backgrounds,
            foregrounds,
            retainedBackgrounds,
            retainedForegrounds,
            darkBackground,
            darkForeground);

        state.Apply(highContrastBackground, highContrastForeground);
        AssertRetainedColors(
            backgrounds,
            foregrounds,
            retainedBackgrounds,
            retainedForegrounds,
            highContrastBackground,
            highContrastForeground);

        for (int index = 0; index < backgrounds.Length; index += 1)
        {
            state.ApplyAt(
                index,
                defaultBackground,
                defaultForeground);
        }
        AssertRetainedColors(
            backgrounds,
            foregrounds,
            retainedBackgrounds,
            retainedForegrounds,
            defaultBackground,
            defaultForeground);
    }

    private static void AssertRetainedColors(
        RecordingColorTarget[] backgrounds,
        RecordingColorTarget[] foregrounds,
        RecordingColorTarget[] retainedBackgrounds,
        RecordingColorTarget[] retainedForegrounds,
        Color background,
        Color foreground)
    {
        for (int index = 0; index < backgrounds.Length; index += 1)
        {
            Assert.Same(
                retainedBackgrounds[index],
                backgrounds[index]);
            Assert.Same(
                retainedForegrounds[index],
                foregrounds[index]);
            Assert.Equal(background, backgrounds[index].Color);
            Assert.Equal(foreground, foregrounds[index].Color);
        }
    }

    private sealed class RecordingColorTarget
        : IEBookReaderPaletteColorTarget
    {
        public RecordingColorTarget(Color color)
        {
            Color = color;
        }

        public Color Color { get; set; }
    }
}
