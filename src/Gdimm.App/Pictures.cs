using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>The games' icons and banners: reading them out of the mods, and the window in which the player chooses.</summary>
public partial class MainWindow
{
    readonly Dictionary<(string Sha, int Width), Bitmap?> _pictures = [];

    /// <summary>A picture ready to be drawn; null when it can't be read, and then the game's colour is shown as if there were none.</summary>
    /// <param name="width">how wide it is drawn, in pixels of the screen; 0 for its own size</param>
    Bitmap? Picture(GameArt? art, int width = 0)
    {
        if (art is null) return null;
        if (_pictures.TryGetValue((art.Sha256, width), out var known)) return known;
        Bitmap? picture = null;
        try
        {
            var data = art.Read();
            using var stream = new MemoryStream(data);
            picture = width > 0 && ArtRules.Measure(data) is var (own, _) && own > width
                ? Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality)
                : new Bitmap(stream);
        }
        catch (Exception e)      // a damaged picture must not take a page down with it, whatever the decoder thinks of it
        {
            Trouble.Log(e, $"reading the {ArtRules.Word(art.Kind)} from {art.From[0]}");
        }
        return _pictures[(art.Sha256, width)] = picture;
    }

    static ImageBrush Fill(Bitmap picture) => new(picture) { Stretch = Stretch.UniformToFill };

    readonly Dictionary<string, Bitmap?> _backdrops = [];

    /// <summary>
    /// A banner for behind a game's head: small, because it is drawn blurred anyway, and with stronger colours,
    /// so that some of them are left after the blur and the veil over it. Null when there is no banner to make it from.
    /// </summary>
    Bitmap? Backdrop(GameArt? art)
    {
        if (art is null) return null;
        if (_backdrops.TryGetValue(art.Sha256, out var known)) return known;
        Bitmap? made = null;
        try
        {
            using var stream = new MemoryStream(art.Read());
            using var small = Bitmap.DecodeToWidth(stream, 320, BitmapInterpolationMode.MediumQuality);
            var (size, stride) = (small.PixelSize, small.PixelSize.Width * 4);
            var pixels = new byte[stride * size.Height];
            var pinned = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                small.CopyPixels(new PixelRect(size), pinned.AddrOfPinnedObject(), pixels.Length, stride);
                // the same sum as a web page's saturate(1.4): every colour 1.4 times as far from its grey
                var red = small.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 2;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    var grey = 0.213 * pixels[i + red] + 0.715 * pixels[i + 1] + 0.072 * pixels[i + 2 - red];
                    for (var c = 0; c < 3; c++) pixels[i + c] = (byte)Math.Clamp(grey + 1.4 * (pixels[i + c] - grey), 0, 255);
                }
                made = new Bitmap(small.Format ?? Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque, pinned.AddrOfPinnedObject(), size, new Vector(96, 96), stride);
            }
            finally
            {
                pinned.Free();
            }
        }
        catch (Exception e)      // a damaged picture must not take a page down with it
        {
            Trouble.Log(e, $"reading the banner from {art.From[0]}");
        }
        return _backdrops[art.Sha256] = made;
    }

    /// <summary>A game's icon, or a square in the game's own colour.</summary>
    Border IconOf(string name, GameArt? art, double size)
    {
        var picture = Picture(art, (int)Math.Ceiling(size * RenderScaling));
        var box = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 5), VerticalAlignment = VerticalAlignment.Center,
            Background = picture is null ? Ui.Cover(name) : Fill(picture),
        };
        RenderOptions.SetBitmapInterpolationMode(box, BitmapInterpolationMode.HighQuality);
        return box;
    }

    /// <summary>A game's banner, or its colour with its initials.</summary>
    /// <param name="over">a small label over the picture's lower right corner: where the game is from</param>
    static Control BannerOf(string name, Bitmap? picture, CornerRadius corners, Control? over = null)
    {
        var box = new Border { CornerRadius = corners, Background = picture is null ? Ui.Cover(name) : Fill(picture) };
        box.Classes.Add("pic");
        RenderOptions.SetBitmapInterpolationMode(box, BitmapInterpolationMode.HighQuality);
        var words = new Panel { Margin = new Thickness(8) };
        if (picture is null) words.Children.Add(new TextBlock { Text = Ui.Initials(name), FontSize = 22, LineHeight = double.NaN, FontWeight = SystemText.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 0, 2) });
        if (over is not null) words.Children.Add(over);
        if (words.Children.Count > 0) box.Child = words;
        return new BannerBox { Child = box, ClipToBounds = true };
    }

    /// <summary>"RandomAI and 3 more"</summary>
    static string Names(IReadOnlyList<string> names) =>
        names.Count <= 2 ? string.Join(" and ", names) : $"{names[0]} and {names.Count - 1} more";

    /// <summary>The window to choose a game's icon and banner in, from what its mods and plugins bring. A click is the choice; it shows behind it at once.</summary>
    void ChoosePictures(GameInfo game)
    {
        var (key, name) = (game.Game.Key, game.Game.Name);
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var reset = Ui.Btn("Use the defaults", "refresh", tip: "The icon and the banner that most of the game's mods bring");
        var close = Ui.Btn("Close", classes: "accent");
        var window = new Window
        {
            Title = $"Icon and banner: {name}", Width = 820, Height = 600, MinWidth = 420, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        Control Options(ArtKind kind, string title, string caption)
        {
            var all = _manager.ArtFor(key, kind);
            var used = _manager.ArtInUse(key, kind);
            var options = new WrapPanel();
            foreach (var art in all.Append(null))
            {
                Control picture = kind == ArtKind.Icon
                    ? IconOf(name, art, 64).With(i => i.HorizontalAlignment = HorizontalAlignment.Center)
                    : BannerOf(name, Picture(art), new CornerRadius(4));
                var words = Ui.Text(art is null ? "Just the colour" : Names(art.From), "cap");
                words.TextAlignment = TextAlignment.Center;
                words.MaxLines = 2;
                words.TextTrimming = TextTrimming.CharacterEllipsis;
                var option = new Button { Content = Ui.Column(6, picture, words), Width = kind == ArtKind.Icon ? 116 : 247 };
                option.Classes.Add("pick");
                option.Classes.Set("on", art?.Sha256 == used?.Sha256);
                ToolTip.SetTip(option, art is null ? "No picture: the game's own colour" : "From " + string.Join(", ", art.From));
                option.Click += (_, _) => Change(() => _manager.ChooseArt(key, kind, art));
                options.Children.Add(option.Margin(0, 0, 8, 8));
            }
            var section = Ui.Column(0, Ui.Text(title, "b"), Ui.Text(caption, "cap").Margin(0, 0, 0, 8));
            if (all.Count == 0) section.Children.Add(Ui.Text($"None of this game's mods brings {(kind == ArtKind.Icon ? "an icon" : "a banner")} yet.", "t2").Margin(0, 0, 0, 8));
            section.Children.Add(options);
            return section;
        }

        void Change(Action choice)
        {
            choice();
            Draw();
            Render();
        }

        void Draw()
        {
            host.Content = Ui.Column(12,
                Options(ArtKind.Icon, "Icon", "In the list on the left."),
                Options(ArtKind.Banner, "Banner", "On the game's tile in the Library."));
            reset.IsEnabled = ArtRules.Kinds.Any(k => _manager.ArtIsChosen(key, k));
        }

        reset.Click += (_, _) => Change(() =>
        {
            foreach (var kind in ArtRules.Kinds) _manager.ResetArt(key, kind);
        });
        close.Click += (_, _) => window.Close();
        var bottom = new DockPanel { Margin = new Thickness(20, 12, 20, 16) };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(reset.With(r => r.HorizontalAlignment = HorizontalAlignment.Left));
        var whole = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        whole.Children.Add(bottom);
        whole.Children.Add(new ScrollViewer { Content = host.Margin(20, 16, 12, 0) });
        window.Content = whole;
        Dress(window);
        Draw();
        window.ShowDialog(this);
    }
}
