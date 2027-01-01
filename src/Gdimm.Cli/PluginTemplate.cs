using System.Text.RegularExpressions;
using Gdimm.Core;

namespace Gdimm.Cli;

/// <summary>What "init DIR --plugin" writes: a small plugin that can be built as it is, with the things in it that a first plugin needs.</summary>
static class PluginTemplate
{
    /// <summary>"My first plugin" → MyFirstPlugin: the library's name, and the namespace in it.</summary>
    static string NameOf(string dir)
    {
        var words = Regex.Matches(Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir))), "[A-Za-z0-9]+").Select(m => char.ToUpperInvariant(m.Value[0]) + m.Value[1..]);
        var name = string.Concat(words);
        return name.Length > 0 && char.IsAsciiLetter(name[0]) ? name : "MyPlugin";
    }

    public static int Write(string dir)
    {
        var name = NameOf(dir);
        var files = new (string File, string Text)[] { ("plugin.json", Manifest), (name + ".csproj", Project), ("Plugin.cs", Code) };
        foreach (var file in files.Select(f => Path.Combine(dir, f.File)).Append(Path.Combine(dir, "mod.json")))
            if (File.Exists(file)) throw new GdimmException($"{file} is already there.");
        Directory.CreateDirectory(dir);
        foreach (var (file, text) in files) File.WriteAllText(Path.Combine(dir, file), text.Replace("\r\n", "\n").Replace("NAME", name));

        string In(string path) => $"\"{Path.Combine(dir, path)}\"";
        var copy = OperatingSystem.IsWindows()
            ? $"mkdir -Force {In("dist")}\n  copy {In($"out\\{name}.dll")}, {In("plugin.json")} {In("dist")}"
            : $"mkdir -p {In("dist")} && cp {In($"out/{name}.dll")} {In("plugin.json")} {In("dist")}";
        Console.WriteLine($"""
            Wrote {string.Join(", ", files.Select(f => f.File))} into {dir}. It can be built as it is, with the .NET SDK (8 or newer).
            Say in plugin.json which game it is for, and then:

              dotnet build {In(name + ".csproj")} -c Release -o {In("out")}
              {copy}
              gdimm-cli try {In("dist")} --keep      loads it, and says how to look at its page without a real game
              gdimm-cli pack {In("dist")}

            Everything it can use: plugin-api/Api.cs. The guide: docs/PLUGINS.md
            """);
        if (!File.Exists(Path.Combine(dir, "..", "plugin-api", "Gdimm.Plugin.Api.dll")))
            Console.WriteLine($"note: the kit's plugin-api folder isn't beside {dir}. Say where it is in {name}.csproj, or to the build with -p:PluginApi=FOLDER");
        return 0;
    }

    const string Manifest = """
        {
          "format": "gdimm-plugin-1",
          // a short name for the game, a dot, the plugin: lowercase. It can never change once friends have the plugin
          "id": "thegame.myplugin",
          "name": "My Plugin",
          "version": "0.1.0",
          "authors": ["you"],
          "description": "One or two sentences for the player: what the plugin is for.",
          // the number in the game's Steam address ("gdimm-cli steam" lists yours), and a file that is always in its folder
          "game": { "steam_appid": 0, "name": "The Game", "probe": "TheGame.exe" },
          // the library that is built, and the class in it that is the plugin
          "assembly": "NAME.dll",
          "type": "NAME.Plugin",
          // the oldest manager that has everything the plugin uses: "pack" says when this is too old
          "min_manager": "0.8.0"
        }

        """;

    const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
            <!-- The mod kit's plugin-api folder, as seen from this file: right when this folder lies beside it. If it is
                 somewhere else, write its path here, or build with -p:PluginApi=FOLDER -->
            <PluginApi Condition="'$(PluginApi)' == ''">../plugin-api</PluginApi>
            <!-- the same source gives the same library, whatever commit it is built at: a release stays what it was -->
            <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
            <DebugType>none</DebugType>
          </PropertyGroup>
          <ItemGroup>
            <!-- the manager brings this library itself: the plugin is only built against it -->
            <Reference Include="Gdimm.Plugin.Api" HintPath="$(PluginApi)/Gdimm.Plugin.Api.dll" Private="false" />
          </ItemGroup>
        </Project>

        """;

    const string Code = """"
        using Gdimm.Plugins;

        namespace NAME;

        /// <summary>The class that plugin.json names. The manager makes one of it, and asks it for its pages once.</summary>
        public sealed class Plugin : IPlugin
        {
            public IReadOnlyList<IPluginPage> CreatePages(IPluginHost host) => [new FirstPage(host)];
        }

        /// <summary>One page. It says what is on it, and the manager draws it.</summary>
        sealed class FirstPage : IPluginPage
        {
            readonly IPluginHost _host;

            // what the page knows is kept here, and described in Build
            int _count;
            string _name = "";

            public FirstPage(IPluginHost host)
            {
                _host = host;
                // a setting from the last time. DataDir is the plugin's own folder: it stays when the plugin is updated
                if (File.Exists(NameFile)) _name = File.ReadAllText(NameFile);
            }

            string NameFile => Path.Combine(_host.DataDir, "name.txt");

            /// <summary>Its name under the game, in the list on the left.</summary>
            public string Title => "My page";

            /// <summary>What the page shows right now. It is asked often, so it only describes: no slow work here.</summary>
            public View Build()
            {
                // about the game and its mods: asked when it is needed and not kept, because the player can change all of it
                var inGame = _host.Mods.Count(m => m.InGame);
                var ready = !_host.HasUnappliedChanges;

                return new View()
                    .Add(new Section("Hello", "The line under a heading.").Add(
                        new Text($"Hello {(_name.Length > 0 ? _name : "there")}, you pressed {_count} times."),
                        // an input needs an id that stays the same: then it keeps its cursor when the page is drawn again
                        new TextInput("name", _name, Remember) { Label = "Your name", Width = 200 },
                        new Button("Press", () =>
                        {
                            _count++;
                            _host.Refresh();      // the page is described again, and brought up to date where it stands
                        })))
                    .Add(new Section("The game").Add(
                        new Text($"{_host.Game.Name} is in {_host.Game.GameDir}"),
                        new Text(ready ? $"Mods in the game: {inGame}." : "Your changes to the mods are not applied yet: that is done on the game's own page.", ready ? Tone.Normal : Tone.Warn),
                        new Button("Start the game", Start) { Accent = true, Enabled = ready }));
            }

            void Remember(string name)
            {
                _name = name;
                File.WriteAllText(NameFile, name);
                _host.Refresh();
            }

            void Start()
            {
                try
                {
                    // a path from the game's folder. The host knows how to start it on this PC: on Linux that can be with Wine or Proton
                    _host.Start("TheGame.exe");
                    _host.Say("Started.");
                }
                catch (Exception e)
                {
                    // the message is a sentence for the player: the file isn't there, Wine isn't installed, …
                    _host.Say(e.Message, problem: true);
                }
            }
        }

        """";
}
