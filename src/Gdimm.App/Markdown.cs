using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace Gdimm.App;

/// <summary>
/// Draws the Markdown that mods bring as documents: headings, paragraphs, lists, tables, code, and bold, italic,
/// code and links inside a line. Anything else is shown as the text it is.
/// </summary>
public static class Markdown
{
    /// <summary>One block of the document. Parts are its table rows or list items, which a filter can hide one by one.</summary>
    public sealed record Block(Control Control, string Text, int HeadingLevel, List<(Control Control, string Text)> Parts);

    public sealed record Document(StackPanel Root, List<Block> Blocks)
    {
        public IEnumerable<Block> Sections => Blocks.Where(b => b.HeadingLevel is 2 or 3);

        /// <summary>Shows only what has the words in it, and the headings above it. Returns how many pieces match.</summary>
        public int Filter(string query)
        {
            query = query.Trim();
            var count = 0;
            bool Has(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
            foreach (var block in Blocks.Where(b => b.HeadingLevel == 0))
            {
                if (block.Parts.Count > 0)
                {
                    var any = false;
                    foreach (var (control, text) in block.Parts)
                    {
                        var show = query.Length == 0 || Has(text);
                        control.IsVisible = show;
                        if (!show) continue;
                        any = true;
                        if (query.Length > 0) count++;
                    }
                    block.Control.IsVisible = any;
                }
                else
                {
                    var show = query.Length == 0 || Has(block.Text);
                    block.Control.IsVisible = show;
                    if (show && query.Length > 0) count++;
                }
            }
            for (var i = 0; i < Blocks.Count; i++)
            {
                var heading = Blocks[i];
                if (heading.HeadingLevel == 0) continue;
                var show = query.Length == 0 || Has(heading.Text);
                for (var j = i + 1; j < Blocks.Count && !show; j++)
                {
                    if (Blocks[j].HeadingLevel > 0)
                    {
                        if (Blocks[j].HeadingLevel <= heading.HeadingLevel) break;
                        continue;
                    }
                    if (Blocks[j].Control.IsVisible) show = true;
                }
                heading.Control.IsVisible = show;
            }
            return count;
        }
    }

    static readonly Regex InlinePattern = new(@"`([^`]+)`|\*\*([^*]+)\*\*|\[([^\]]+)\]\((https?://[^\s)]+)\)|(?<![\w*])\*(\S[^*]*?)\*(?![\w*])");

    static string Plain(string text) => InlinePattern.Replace(text, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[5].Value);

    static TextBlock Inline(string text, string? classes = null)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        foreach (var c in (classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)) block.Classes.Add(c);
        var at = 0;
        foreach (Match m in InlinePattern.Matches(text))
        {
            if (m.Index > at) block.Inlines!.Add(new Run(text[at..m.Index]));
            if (m.Groups[1].Success) block.Inlines!.Add(new Run(m.Groups[1].Value) { FontFamily = (FontFamily)Application.Current!.FindResource("Mono")!, FontSize = 12, Background = Brush("HoverBrush") });
            else if (m.Groups[2].Success) block.Inlines!.Add(new Run(m.Groups[2].Value) { FontWeight = SystemText.Bold });
            else if (m.Groups[3].Success) block.Inlines!.Add(new Run(m.Groups[3].Value) { Foreground = Brush("AccentBrush"), TextDecorations = TextDecorations.Underline });
            else block.Inlines!.Add(new Run(m.Groups[5].Value) { FontStyle = FontStyle.Italic });
            at = m.Index + m.Length;
        }
        if (at < text.Length) block.Inlines!.Add(new Run(text[at..]));
        return block;
    }

    static IBrush? Brush(string key) => Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) ? value as IBrush : null;

    public static Document Render(string source)
    {
        var lines = source.Replace("\r", "").Split('\n');
        var root = new StackPanel();
        Grid.SetIsSharedSizeScope(root, true);
        var blocks = new List<Block>();
        var tables = 0;
        void Add(Control control, string text, int level = 0, List<(Control, string)>? parts = null)
        {
            root.Children.Add(control);
            blocks.Add(new Block(control, text, level, parts ?? []));
        }
        static bool StartsBlock(string line) => Regex.IsMatch(line, @"^(#{1,6}\s|```|\||[-*]\s|\d+\.\s)");
        var listItem = new Regex(@"^([-*]|\d+\.)\s+");

        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (line.Trim().Length == 0)
            {
                i++;
                continue;
            }
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var code = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal)) code.Add(lines[i++]);
                i++;
                var text = string.Join("\n", code);
                var box = new Border { Margin = new Thickness(0, 8), Child = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = new SelectableTextBlock { Text = text }.With(t => t.Classes.Add("mono")) } };
                box.Classes.Add("codeblock");
                Add(box, text);
                continue;
            }
            var heading = Regex.Match(line, @"^(#{1,6})\s+(.*)$");
            if (heading.Success)
            {
                var level = heading.Groups[1].Length;
                var shown = heading.Groups[2].Value;
                var title = Regex.Replace(Plain(shown), @"^[-\s]+|[-\s]+$", "");
                if (title.Length == 0) title = shown;
                var text = Inline(shown);
                text.FontWeight = SystemText.Bold;
                Control control = text;
                if (level == 1)
                {
                    text.FontSize = 20;
                    text.LineHeight = 28;
                    text.Margin = new Thickness(0, 16, 0, 8);
                }
                else if (level == 2)
                {
                    text.FontSize = 16;
                    text.LineHeight = 22;
                    text.Margin = new Thickness(0, 16, 0, 8);
                    var rule = new Border { Child = text, Margin = new Thickness(0, 28, 0, 0) };
                    rule.Classes.Add("line");
                    control = rule;
                }
                else text.Margin = new Thickness(0, 20, 0, 6);
                Add(control, title, level);
                i++;
                continue;
            }
            if (line.StartsWith('|') && i + 1 < lines.Length && Regex.IsMatch(lines[i + 1], @"^\|[\s:|-]*-[\s:|-]*$"))
            {
                static string[] Cells(string row) => [.. Regex.Replace(row.Trim(), @"^\||\|$", "").Split('|').Select(c => c.Trim())];
                var head = Cells(line);
                i += 2;
                var table = new StackPanel();
                var group = "t" + tables++;
                // The first and the last column are as wide as their longest cell, up to a limit: 320, and in a narrow window or with many
                // columns a little more than an even share, or nothing is left for what is between. The limit is on the texts: one on the
                // column cut a long cell off, for a text in such a column is asked how wide it would like to be, says "one long line", and
                // is then shown in less. With a limit of its own it goes on in the next line
                const double Around = 10;
                var limited = new List<Control>();
                void Limit(double width)
                {
                    var most = Math.Max(40, Math.Min(320, Math.Floor(width / head.Length * 1.2)) - 2 * Around);
                    foreach (var cell in limited) cell.MaxWidth = most;
                }
                Grid MakeRow(string[] cells, bool isHead)
                {
                    var grid = new Grid();
                    for (var c = 0; c < head.Length; c++)
                    {
                        var own = c == 0 || (c == head.Length - 1 && head.Length > 2);
                        var definition = own
                            ? new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = group + "c" + c }
                            : new ColumnDefinition(1, GridUnitType.Star);
                        grid.ColumnDefinitions.Add(definition);
                        var cell = Inline(c < cells.Length ? cells[c] : "");
                        if (own) limited.Add(cell);
                        if (isHead)
                        {
                            cell.FontSize = 12;
                            cell.Opacity = 0.7;
                        }
                        else if (c == 0) cell.FontWeight = SystemText.Bold;
                        cell.Margin = new Thickness(Around, isHead ? 6 : 7);
                        Grid.SetColumn(cell, c);
                        grid.Children.Add(cell);
                    }
                    return grid;
                }
                var headRow = new Border { Child = MakeRow(head, true) };
                headRow.Classes.Add("chip");
                headRow.Padding = default;
                headRow.Height = double.NaN;      // a chip is as high as one line of small text; a table's head has room around its words
                headRow.CornerRadius = new CornerRadius(3, 3, 0, 0);
                table.Children.Add(headRow);
                var parts = new List<(Control, string)>();
                while (i < lines.Length && lines[i].StartsWith('|'))
                {
                    var cells = Cells(lines[i++]);
                    var row = new Border { Child = MakeRow(cells, false) };
                    row.Classes.Add("line");
                    table.Children.Add(row);
                    parts.Add((row, Plain(string.Join(" ", cells))));
                }
                var frame = new Border { Child = table, Margin = new Thickness(0, 8, 0, 12), ClipToBounds = true };
                frame.Classes.Add("card");
                Limit(double.PositiveInfinity);
                table.SizeChanged += (_, e) =>
                {
                    if (e.WidthChanged) Limit(e.NewSize.Width);
                };
                Add(frame, "", 0, parts);
                continue;
            }
            if (listItem.IsMatch(line))
            {
                var ordered = char.IsDigit(line[0]);
                var list = new StackPanel { Margin = new Thickness(0, 8), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
                var parts = new List<(Control, string)>();
                var number = 1;
                while (i < lines.Length && listItem.IsMatch(lines[i]))
                {
                    var item = listItem.Replace(lines[i++], "");
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*"), Margin = new Thickness(0, 2) };
                    row.Children.Add(new TextBlock { Text = ordered ? number++ + "." : "•", HorizontalAlignment = HorizontalAlignment.Center });
                    var text = Inline(item);
                    Grid.SetColumn(text, 1);
                    row.Children.Add(text);
                    list.Children.Add(row);
                    parts.Add((row, Plain(item)));
                }
                Add(list, "", 0, parts);
                continue;
            }
            var paragraph = new List<string> { line };
            i++;
            while (i < lines.Length && lines[i].Trim().Length > 0 && !StartsBlock(lines[i])) paragraph.Add(lines[i++]);
            var joined = string.Join(" ", paragraph);
            var p = Inline(joined);
            p.Margin = new Thickness(0, 8);
            p.MaxWidth = 720;
            p.HorizontalAlignment = HorizontalAlignment.Left;
            Add(p, Plain(joined));
        }
        return new Document(root, blocks);
    }
}
