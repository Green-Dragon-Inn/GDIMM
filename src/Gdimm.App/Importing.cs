using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Gdimm.Core;

namespace Gdimm.App;

/// <summary>An ordinary zip that is dropped on the window: what it is, where its files would go, and the questions it leaves open. The work is in Gdimm.Core's Import.</summary>
public partial class MainWindow
{
    /// <summary>Asks about a zip and makes a mod of it. Null when the player doesn't want it.</summary>
    /// <param name="item">what is known of it from the address it came from</param>
    async Task<string?> ImportZip(string path, Offered? item, FromAddress.Landing place)
    {
        var games = _manager.Games();
        if (games.Count == 0) throw new GdimmException($"{item?.Name ?? System.IO.Path.GetFileName(path)} is an ordinary zip, which doesn't say which game it is for, and there is no game in your list yet. Add a mod for the game first, such as its loader.");
        Say("Looking into the zip…");
        var zip = await Task.Run(() => ForeignZip.Open(path, item?.Name));
        var game = (item?.Package is { } package ? Import.GameFor(_manager, package) : null) ?? games.FirstOrDefault(g => g.Game.Key == _gameKey) ?? games[0];
        var choices = new ImportChoices { From = item?.Package };
        Import? import = null;
        var ownFolder = false;      // the player names the folder
        var drawing = false;
        var (stop, work) = (new CancellationTokenSource(), Task.CompletedTask);      // what is being worked out

        var (add, cancel) = (Ui.Btn("Add", classes: "accent"), Ui.Btn("Cancel"));
        var (name, version) = (new TextBox(), new TextBox { Width = 140, HorizontalAlignment = HorizontalAlignment.Left });
        var into = new TextBox { Watermark = "{game}/Mods" };
        var ways = new ComboBox { MinWidth = 320 };
        var outer = new CheckBox { Content = Ui.Text("") };
        var everyone = new CheckBox { Content = Ui.Text("Everyone I play with needs it, too"), IsChecked = true };
        var needs = new CheckBox { Content = Ui.Text("Ask for the mods it says it needs"), IsChecked = true };
        var (choose, summary) = (new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch }, new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch });
        var where = new StackPanel();
        var which = Ui.Combo([.. games.Select(g => g.Game.Name)], Math.Max(0, games.ToList().FindIndex(g => g.Game.Key == game.Game.Key)), _ => { }, 200);

        // typing in a box works it out again once it has stopped for a moment
        var typed = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        typed.Tick += async (_, _) => await Draw();
        void Later()
        {
            if (drawing) return;
            stop.Cancel();
            add.IsEnabled = false;
            typed.Stop();
            typed.Start();
        }

        // never on the window's own thread, one at a time, and only the last one that was asked for is shown
        async Task Draw()
        {
            typed.Stop();
            add.IsEnabled = false;
            stop.Cancel();
            stop = new CancellationTokenSource();
            var (mine, before, its, chosen) = (stop.Token, work, game, choices);
            var making = Task.Run(async () =>
            {
                await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                mine.ThrowIfCancellationRequested();
                return new Import(_manager, its, zip, chosen, mine);
            });
            work = making;
            try
            {
                var made = await making;
                if (mine.IsCancellationRequested) return;
                import = made;
            }
            catch (OperationCanceledException) { return; }
            catch (GdimmException e)
            {
                if (!mine.IsCancellationRequested) summary.Content = Ui.Note("warn", Ui.Text(e.Message));
                return;
            }
            var problem = import.Problem;

            drawing = true;
            if (!name.IsFocused) name.Text = import.Name;
            if (!version.IsFocused) version.Text = choices.Version ?? import.Version?.ToString() ?? "";
            // the ways that the zip and the game know, and a folder that the player names
            var labels = import.Ways.Select(w => w.Label).Append("Into a folder that I choose").ToList();
            if (ways.ItemsSource is not List<string> shown || !shown.SequenceEqual(labels)) ways.ItemsSource = labels;
            var own = ownFolder || import.Ways.Count == 0;
            // the version before went into a folder that was named then
            if (own && import.Way is { } way && !into.IsFocused && string.IsNullOrEmpty(into.Text)) into.Text = way.Id["into:".Length..];
            ways.SelectedIndex = own ? import.Ways.Count : import.Ways.ToList().FindIndex(w => w.Id == import.Way?.Id);
            ways.PlaceholderText = "Choose how it is laid out";
            if (own && choose.Content is null) choose.Content = ChooseFolder(import);
            (choose.IsVisible, where.IsVisible) = (own, own);
            outer.IsVisible = own && zip.Outer is not null;
            needs.IsVisible = choices.WithoutNeeds || import.Needs.Any(n => n.AtLeast is not null);
            drawing = false;
            // the player wants a folder of their own and hasn't said which: what the zip would do by itself isn't meant then
            var unsaid = import.Way is null || own && Named() is null;
            add.IsEnabled = problem is null && !unsaid;
            // as with a plugin: where there is code, or could be, the button that adds is not the one that is offered first
            add.Classes.Set("accent", import.NoCodeFound);
            cancel.Classes.Set("accent", !import.NoCodeFound);

            var all = new StackPanel { Spacing = 8 };
            if (problem is not null && !unsaid) all.Children.Add(Ui.Note("warn", Ui.Text(problem)));
            if (unsaid) all.Children.Add(Ui.Text(!own ? "Several mods say where such a zip goes. Choose one above." : "Choose the folder that these files go into. Where you got the zip from, it mostly says which.", "t2"));
            else
            {
                foreach (var (text, _) in import.Lines.Where(l => l.Warn)) all.Children.Add(Ui.Note("warn", Ui.Text(text)));
                all.Children.Add(Ui.Bullets(import.Lines.Where(l => !l.Warn).Select(l => (l.Text, false)), small: true));
            }
            summary.Content = all;
        }

        // the zip's files at the left, the game's folders at the right: a click on one puts it into the box, where more can be written after it
        Control ChooseFolder(Import import)
        {
            var (inZip, inGame) = import.ToChoose();
            var there = new StackPanel();
            foreach (var target in inGame)
            {
                var button = Ui.Btn(target == "{game}" ? "The game's own folder" : target["{game}/".Length..], "folder", "ghost sm", () => into.Text = target);
                (button.HorizontalAlignment, button.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left);
                there.Children.Add(button);
            }
            static Control Part(string title, Control what) => Ui.Column(4, Ui.Text(title, "cap"), Ui.Card(new ScrollViewer { Content = what, Height = 130 }, padding: new Thickness(8, 6)));
            var both = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10 };
            var right = Part(game.Game.Name, there);
            Grid.SetColumn(right, 1);
            both.Children.Add(Part("In the zip", Ui.Text(string.Join("\n", inZip), "small t2", wrap: false)));
            both.Children.Add(right);
            return both;
        }

        name.TextChanged += (_, _) => { if (!drawing && name.IsFocused) { choices = choices with { Name = name.Text }; Later(); } };
        version.TextChanged += (_, _) => { if (!drawing && version.IsFocused) { choices = choices with { Version = version.Text ?? "" }; Later(); } };
        string? Named() => into.Text?.Trim() is not { Length: > 0 } folder ? null : folder.StartsWith('{') ? folder : "{game}/" + folder;
        into.TextChanged += (_, _) => { if (!drawing) { choices = choices with { Way = Named() }; Later(); } };
        outer.IsCheckedChanged += async (_, _) => { choices = choices with { WithoutOuter = outer.IsChecked == true }; await Draw(); };
        everyone.IsCheckedChanged += async (_, _) => { choices = choices with { OnlyMe = everyone.IsChecked != true }; await Draw(); };
        needs.IsCheckedChanged += async (_, _) => { choices = choices with { WithoutNeeds = needs.IsChecked != true }; await Draw(); };
        ways.SelectionChanged += async (_, _) =>
        {
            if (drawing || ways.SelectedIndex < 0 || import is null) return;
            ownFolder = ways.SelectedIndex >= import.Ways.Count;
            choices = choices with { Way = ownFolder ? Named() : import.Ways[ways.SelectedIndex].Id };
            await Draw();
        };
        which.SelectionChanged += async (_, _) =>
        {
            if (which.SelectedIndex < 0) return;
            (game, ownFolder, choices, choose.Content, import) = (games[which.SelectedIndex], false, choices with { Way = null }, null, null);      // the other game's ways can't be chosen any more
            await Draw();
        };

        if (zip.Outer is { } one) ((TextBlock)outer.Content!).Text = $"Without its outer folder “{ForeignZip.Shown(one)}”";
        var head = Ui.Column(4, Ui.Text($"{Manifest.Clean(zip.Name)} was made for something else than GDIMM. This is what adding it would do. Nothing is added yet.", "t2"));
        var fields = Ui.Kv(("Game", which), ("Name", name), ("Version", version), ("Files go", ways));
        var body = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 12, 0), Children = { head, fields, choose, where, outer, summary, Ui.Column(2, everyone, needs) } };
        var window = Dialog("Import a zip", new ScrollViewer { Content = body, MaxHeight = 620 }, add, cancel);
        window.Width = 600;
        where.Children.Add(Ui.Kv(("Folder", into)));
        await Draw();
        var yes = false;
        add.Click += (_, _) =>
        {
            yes = true;
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.Closed += (_, _) =>
        {
            typed.Stop();
            stop.Cancel();
        };
        // what may be code isn't added with one press of Enter
        window.Opened += (_, _) => (import is { Way: not null, NoCodeFound: true, Problem: null } ? add : cancel).Focus();
        await window.ShowDialog(this);
        if (!yes)
        {
            Say("Nothing was added.");
            return null;
        }
        Say("Importing…");
        return await Task.Run(() => import!.Make(place.Dir));
    }
}
