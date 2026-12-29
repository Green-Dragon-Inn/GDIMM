using Avalonia;
using Avalonia.Controls;

namespace Gdimm.App;

/// <summary>
/// The Library's tiles: as many side by side as fit, all of one size, and together as wide as the page.
/// A column that no tile stands in keeps its place, so two games alone don't grow to half the window each.
/// </summary>
public sealed class TileGrid : Panel
{
    // the narrowest still holds "Select folder", "Manage mods" and the button for more in one row
    const double Narrowest = 272, Gap = 12;
    double _width, _height;
    int _columns = 1;

    protected override Size MeasureOverride(Size available)
    {
        var count = Math.Max(1, Children.Count);
        var room = double.IsInfinity(available.Width) ? count * (Narrowest + Gap) - Gap : available.Width;
        _columns = Math.Max(1, (int)((room + Gap) / (Narrowest + Gap)));
        _width = Math.Floor((room - (_columns - 1) * Gap) / _columns);
        foreach (var child in Children) child.Measure(new Size(_width, double.PositiveInfinity));
        // the tile with the most to say sets the height of all
        _height = Children.Count == 0 ? 0 : Math.Ceiling(Children.Max(c => c.DesiredSize.Height));
        var rows = (Children.Count + _columns - 1) / _columns;
        return new Size(room, Math.Max(0, rows * (_height + Gap) - Gap));
    }

    protected override Size ArrangeOverride(Size final)
    {
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(new Rect(i % _columns * (_width + Gap), i / _columns * (_height + Gap), _width, _height));
        return final;
    }
}

/// <summary>
/// A folder's path on one line that never wraps. When there is no room for all of it, the middle gives way first:
/// the folder's own name at the end stays whole as long as it can, because that is the part a person looks for.
/// </summary>
public sealed class PathText : Panel
{
    readonly TextBlock _head, _tail;

    public PathText(string path)
    {
        var cut = path.TrimEnd('/', '\\').LastIndexOfAny(['/', '\\']);
        _head = new TextBlock { Text = cut > 0 ? path[..cut] : "", TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, FontSize = 11 };
        _tail = new TextBlock { Text = cut > 0 ? path[cut..] : path, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, FontSize = 11 };
        _head.Classes.Add("t3");
        Children.Add(_head);
        Children.Add(_tail);
    }

    const double Least = 22;      // room for the dots that stand for what was left out

    protected override Size MeasureOverride(Size available)
    {
        var all = new Size(double.PositiveInfinity, available.Height);
        _head.Measure(all);
        _tail.Measure(all);
        var (head, tail) = (_head.DesiredSize.Width, _tail.DesiredSize.Width);
        if (head + tail > available.Width)
        {
            var least = Math.Min(head, Least);
            tail = Math.Max(0, Math.Min(tail, available.Width - least));
            head = Math.Max(0, available.Width - tail);
            _head.Measure(new Size(head, available.Height));
            _tail.Measure(new Size(tail, available.Height));
        }
        return new Size(Math.Min(available.Width, _head.DesiredSize.Width + _tail.DesiredSize.Width), Math.Max(_head.DesiredSize.Height, _tail.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var head = Math.Min(_head.DesiredSize.Width, final.Width);
        _head.Arrange(new Rect(0, 0, head, final.Height));
        _tail.Arrange(new Rect(head, 0, Math.Max(0, final.Width - head), final.Height));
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
