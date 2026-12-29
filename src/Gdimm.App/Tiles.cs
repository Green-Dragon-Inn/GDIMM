using Avalonia;
using Avalonia.Controls;

namespace Gdimm.App;

/// <summary>
/// The Library's tiles: as many side by side as fit, all of one size, and together as wide as the page.
/// </summary>
public sealed class TileGrid : Panel
{
    // the narrowest still holds "Select folder", "Manage mods" and the button for more in one row
    const double Narrowest = 324, Widest = 460, Gap = 12;
    double _width, _height;
    int _columns = 1;

    protected override Size MeasureOverride(Size available)
    {
        var count = Math.Max(1, Children.Count);
        var room = double.IsInfinity(available.Width) ? count * (Narrowest + Gap) - Gap : available.Width;
        _columns = Math.Clamp((int)((room + Gap) / (Narrowest + Gap)), 1, count);
        _width = Math.Min(Widest, Math.Floor((room - (_columns - 1) * Gap) / _columns));
        foreach (var child in Children) child.Measure(new Size(_width, double.PositiveInfinity));
        // the tile with the most to say sets the height of all
        _height = Children.Count == 0 ? 0 : Math.Ceiling(Children.Max(c => c.DesiredSize.Height));
        var rows = (Children.Count + _columns - 1) / _columns;
        return new Size(Math.Min(room, _columns * (_width + Gap) - Gap), Math.Max(0, rows * (_height + Gap) - Gap));
    }

    protected override Size ArrangeOverride(Size final)
    {
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(new Rect(i % _columns * (_width + Gap), i / _columns * (_height + Gap), _width, _height));
        return final;
    }
}

/// <summary>Holds a banner: as high as its width asks for, so the picture is never squeezed.</summary>
public sealed class BannerBox : Decorator
{
    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 231 : available.Width;
        var size = new Size(width, Math.Round(width / Gdimm.Core.ArtRules.BannerShape));
        Child?.Measure(size);
        return size;
    }
}
