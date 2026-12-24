#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtsConvoy;
using Gdimm.Plugins;

namespace AtsConvoyPlugin;

/// <summary>
/// The ATS convoy launcher as a page of the mod manager. Everything it does is the launcher's own code (AtsConvoy.Launcher
/// in Core.cs): the same codes, the same convoy saves, the same settings folder, so this page and the stand-alone
/// launcher can be used side by side and their players can be in one crew.
/// </summary>
public sealed class Plugin : IPlugin
{
    public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [new ConvoyPage(host)];
}

sealed class ConvoyPage : IPluginPage
{
    readonly IPluginHost _host;
    readonly Launcher _l = new();
    List<Profile> _profiles = [];
    Profile? _profile;
    Perks _perks = new();
    string _code = "";
    readonly HashSet<string> _shared = [];
    Timer? _watch;

    // the "New convoy save" window
    List<Profile> _from = [];
    int _fromIndex, _saveIndex;
    string _newName = "";
    string _newProblem = "";

    public string Title => "Convoy";

    public ConvoyPage(IPluginHost host)
    {
        _host = host;
        if (_l.GameDir is null || !string.Equals(Path.GetFullPath(_l.GameDir), host.Game.GameDir, StringComparison.OrdinalIgnoreCase))
            Guard(() => _l.SetGameDir(host.Game.GameDir));
        LoadSaves(_l.S["last_profile"]);
    }

    bool Guard(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (e is ConvoyException or IOException or UnauthorizedAccessException)
        {
            _host.Say(e.Message, problem: true);
            return false;
        }
    }

    void LoadSaves(string? selectHex)
    {
        Guard(() => _profiles = _l.ConvoyProfiles());
        _profile = _profiles.FirstOrDefault(p => p.Hex == selectHex) ?? _profiles.FirstOrDefault();
        LoadPerks();
    }

    void LoadPerks()
    {
        if (_profile is not null) Guard(() => _perks = Convoy.ReadPerks(_profile, out _, out _));
        _code = Codes.Perk(_perks);
    }

    void SetPerks(Action<Perks> change)
    {
        var perks = new Perks { Adr = _perks.Adr };
        for (var i = 0; i < 5; i++) perks[i] = _perks[i];
        change(perks);
        _perks = perks;
        _code = Codes.Perk(_perks);
        _host.Refresh();
    }

    public View Build()
    {
        var view = new View();

        // 1. the convoy save
        view.Add(new Section("Your convoy save", "Convoy is played in a save of its own, with perks you set here. Your normal profiles are only read, never written.").Add(
            new Row(
                new Choice("save", [.. _profiles.Select(p => p.Name)], _profile is null ? -1 : _profiles.IndexOf(_profile), i =>
                {
                    _profile = _profiles[i];
                    LoadPerks();
                    _host.Refresh();
                }) { Placeholder = _profiles.Count == 0 ? "No convoy save yet" : "Choose a convoy save" },
                new Button("New from a singleplayer save…", OpenNewSave))));

        // 2. perks
        var perks = new Section("Perks", "One person posts their perk code, everyone types it in, and everyone has the same perks. A lower Long distance gives shorter jobs.");
        perks.Add(new Row(
            new TextInput("perk-code", _code, text => _code = text) { Label = "Perk code", Width = 110, MaxLength = 7, Mono = true },
            new Button("Use this code", () =>
            {
                if (Guard(() => _perks = Codes.ParsePerk(_code))) _code = Codes.Perk(_perks);
                _host.Refresh();
            })));
        perks.Add(new Text("Hazardous cargo"));
        perks.Add(new Row([.. Enumerable.Range(0, 6).Select(i => (Item)new Toggle("adr" + i, "Class " + Perks.Classes[i], (_perks.Adr >> i & 1) != 0,
            on => SetPerks(p => p.Adr = on ? p.Adr | 1 << i : p.Adr & ~(1 << i))))]));
        for (var i = 0; i < 5; i++)
        {
            var skill = i;
            perks.Add(new NumberInput("skill" + i, Perks.Labels[i], _perks[i], 0, 6, value => SetPerks(p => p[skill] = value)));
        }
        perks.Add(new Button("Save perks", SavePerks) { Enabled = _profile is not null });
        view.Add(perks);

        // 3. the crew
        var mine = Codes.Perk(_perks);
        var errors = new List<string>();
        var members = new List<Member>();
        var crew = new Section("Your crew");
        crew.Add(new Button("Copy my code", async () =>
        {
            string? code = null;
            if (!Guard(() => code = _l.MyCode(mine)) || code is null) return;
            await _host.SetClipboard(code);
            _host.Say("Copied your crew code: your name, your perks and the states and cargo packs you have. Paste it into your chat.");
        }));
        crew.Add(new TextInput("crew", _l.S["crew_text"], text =>
        {
            _l.S["crew_text"] = text;
            Guard(_l.S.Save);
            _host.Refresh();
        }) { Lines = 4, Placeholder = "Paste your friends' crew codes here. Whole chat messages are fine." });
        var crewOk = Guard(() => members = _l.Crew(mine, _shared, errors));
        foreach (var error in errors) crew.Add(new Text(error, Tone.Problem));
        if (crewOk)
        {
            var table = new Table("Player", "Perk code", "Perks", "Launcher");
            foreach (var member in members)
            {
                var differs = !member.Me && member.Perk != mine;
                var p = member.Perks;
                table.Add(
                    new Cell(member.Name + (member.Me ? "  (you)" : "")),
                    new Cell(string.IsNullOrEmpty(member.Perk) ? "–" : member.Perk, differs ? Tone.Problem : Tone.Normal, Mono: true),
                    new Cell(p is null ? "" : $"hazmat {p.HazmatShort()} · {string.Join(" ", Enumerable.Range(0, 5).Select(i => p[i]))}", differs ? Tone.Problem : Tone.Caption),
                    new Cell(member.Build ?? "", !member.Me && member.Build != Info.Label ? Tone.Warn : Tone.Caption));
            }
            crew.Add(table);
            if (members.Any(m => !m.Me && m.Perk != mine))
                crew.Add(new Text("Perk codes in red differ from yours: jobs that need those perks can't be shared. Agree on one code.", Tone.Problem));
        }
        view.Add(crew);

        // 4. what this convoy is played with, and starting it
        var start = new Section("This convoy");
        AtsConvoy.Plan? plan = null;
        if (crewOk && Guard(() => plan = _l.MakePlan(_profile, _shared)) && plan is not null)
        {
            string Names(IEnumerable<Dlc> list, string kind) => string.Join(", ", list.Where(d => d.Kind == kind).Select(d => d.Name));
            var states = Names(plan.Keep, "map");
            var packs = Names(plan.Keep, "cargo");
            start.Add(new Text(members.Count == 1
                ? "Nobody else yet: paste your friends' codes above. Alone, the convoy uses everything you have."
                : $"Shared by all {members.Count} players, and used for this convoy:"));
            start.Add(new Text("States:  " + (states.Length > 0 ? states : "only the base game's"), Tone.Caption));
            start.Add(new Text("Cargo packs:  " + (packs.Length > 0 ? packs : "none"), Tone.Caption));
            var owned = new HashSet<string>();
            Guard(() => owned = _l.Owned(false));
            var left = plan.Drop.Where(d => owned.Contains(d.Pkg)).ToList();
            if (left.Count > 0)
                start.Add(new Text("Left out, because not everyone has them:  " + string.Join("; ", left.Select(d => $"{d.Name} ({string.Join(", ", members.Where(m => !m.Ids.Contains(d.Id)).Select(m => m.Name))})")), Tone.Caption));
            if (plan.SaveLoses.Count > 0)
                start.Add(new Text($"Your convoy save was last played with {string.Join(", ", plan.SaveLoses.Select(d => d.Name))}. Without it the game cancels unfinished deliveries and asks where to put your truck. Garages there are lost in this save.", Tone.Warn));
        }
        if (_profile is null) start.Add(new Text("Make a convoy save first.", Tone.Caption));
        start.Add(new Button("Start the game for this convoy", Start) { Accent = true, Enabled = _profile is not null });
        view.Add(start);
        return view;
    }

    void SavePerks()
    {
        if (_profile is null) return;
        if (Game.GameRunning())
        {
            _host.Say("Close the game first; it would overwrite the perks.", problem: true);
            return;
        }
        Save? saved = null;
        if (Guard(() => saved = Convoy.WritePerks(_profile, _perks, Path.Combine(_l.Data, "backups"))))
            _host.Say($"Perks saved into “{saved!.Label}”, which is what Continue Career loads.");
    }

    async Task Start()
    {
        if (_profile is null) return;
        var profile = _profile;
        var shared = new HashSet<string>(_shared);
        var perks = _perks;
        _host.Say("Building the convoy copy of the game…");
        List<string>? notes = null;
        string? problem = null;
        await Task.Run(() =>
        {
            try
            {
                Convoy.WritePerks(profile, perks, Path.Combine(_l.Data, "backups"));
                notes = _l.Launch(profile, shared, true);
            }
            catch (Exception e) when (e is ConvoyException or IOException or UnauthorizedAccessException)
            {
                problem = e.Message;
            }
        });
        if (problem is not null)
        {
            _host.Say(problem, problem: true);
            return;
        }
        var lines = new List<string> { "The game is starting. In the game: Continue Career, then Convoys." };
        lines.AddRange(notes ?? []);
        if (_l.ParkMode) lines.Add("Keep the manager open until you quit the game: it then puts the left-out DLC files back.");
        _host.Say(string.Join("\n", lines));
        if (_l.ParkMode) WatchGame();
    }

    /// <summary>On a drive without hard links the left-out DLC files are moved aside while the game runs; this puts them back.</summary>
    void WatchGame()
    {
        var seen = false;
        _watch?.Dispose();
        _watch = new Timer(_ =>
        {
            var running = Game.GameRunning();
            seen |= running;
            if (running || !seen) return;
            _watch?.Dispose();
            _watch = null;
            _host.Post(() =>
            {
                var count = 0;
                if (Guard(() => count = _l.Unpark())) _host.Say($"Put {count} DLC files back into the game folder.");
            });
        }, null, 3000, 3000);
    }

    // ---- the "New convoy save" window

    void OpenNewSave()
    {
        if (!Guard(() => _from = _l.SingleplayerProfiles())) return;
        if (_from.Count == 0)
        {
            _host.Say("No profile with a save was found. Play the game once and save.", problem: true);
            return;
        }
        _fromIndex = 0;
        _saveIndex = 0;
        _newName = "";
        _newProblem = "";
        _host.ShowDialog("New convoy save", BuildNewSave);
    }

    View BuildNewSave()
    {
        var saves = _from[_fromIndex].Saves(false);
        var section = new Section("", null).Add(
            new Text("Copies one of your saves (truck, trailers, garages, money, level) and your settings into a new local profile. The original isn't changed, and the copy doesn't get your World of Trucks login."),
            new Choice("from", [.. _from.Select(p => $"{p.Name}   ({p.Where})")], _fromIndex, i =>
            {
                _fromIndex = i;
                _saveIndex = 0;
                _host.Refresh();
            }) { Label = "From the profile" },
            new Choice("which", [.. saves.Select(s => s.Label)], saves.Count > 0 ? _saveIndex : -1, i => _saveIndex = i) { Label = "The save", AsList = true },
            new TextInput("name", _newName, text => _newName = text) { Label = "Name of the convoy save", Placeholder = "For example: Convoy" });
        if (_newProblem.Length > 0) section.Add(new Text(_newProblem, Tone.Problem));
        section.Add(new Button("Create", () =>
        {
            if (saves.Count == 0) return;
            try
            {
                var made = Convoy.Create(_l.HomeDir, _from[_fromIndex], saves[_saveIndex], _newName);
                _host.CloseDialog();
                LoadSaves(made.Hex);
                _host.Say($"Made the convoy save “{made.Name}”. The game lists it with your other profiles.");
            }
            catch (Exception e) when (e is ConvoyException or IOException or UnauthorizedAccessException)
            {
                _newProblem = e.Message;
                _host.Refresh();
            }
        }) { Accent = true });
        return new View().Add(section);
    }
}
