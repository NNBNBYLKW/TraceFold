using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace TraceFold.Media.Desktop.Reading;

public interface IEBookReaderPaletteColorTarget
{
    Color Color { get; set; }
}

public sealed class SolidColorBrushPaletteColorTarget
    : IEBookReaderPaletteColorTarget
{
    private readonly SolidColorBrush _brush;

    public SolidColorBrushPaletteColorTarget(SolidColorBrush brush)
    {
        _brush = brush ?? throw new ArgumentNullException(nameof(brush));
    }

    public Color Color
    {
        get => _brush.Color;
        set => _brush.Color = value;
    }
}

public sealed class EBookReaderPaletteBrushState
{
    private readonly IReadOnlyList<IEBookReaderPaletteColorTarget> _backgrounds;
    private readonly IReadOnlyList<IEBookReaderPaletteColorTarget> _foregrounds;

    public EBookReaderPaletteBrushState(
        IReadOnlyList<IEBookReaderPaletteColorTarget> backgrounds,
        IReadOnlyList<IEBookReaderPaletteColorTarget> foregrounds)
    {
        _backgrounds = backgrounds
            ?? throw new ArgumentNullException(nameof(backgrounds));
        _foregrounds = foregrounds
            ?? throw new ArgumentNullException(nameof(foregrounds));
        if (_backgrounds.Count == 0
            || _foregrounds.Count == 0)
        {
            throw new ArgumentException(
                "At least one background and foreground brush are required.");
        }
    }

    public void Apply(Color background, Color foreground)
    {
        foreach (IEBookReaderPaletteColorTarget target in _backgrounds)
            target.Color = background;
        foreach (IEBookReaderPaletteColorTarget target in _foregrounds)
            target.Color = foreground;
    }

    public void ApplyAt(
        int index,
        Color background,
        Color foreground)
    {
        if (index < 0
            || index >= _backgrounds.Count
            || index >= _foregrounds.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        _backgrounds[index].Color = background;
        _foregrounds[index].Color = foreground;
    }
}
