# GDIMM mod kit: what you need to make mods

This folder is for making mods and plugins: the command line that builds a `.gdimod`, the guides,
real examples to copy from, and the games' pictures. Nothing has to be installed. The manager itself,
the window that players use, is a download of its own on the same page this kit came from
(<https://github.com/Green-Dragon-Inn/GDIMM/releases>): get that one too, to see your mod as a
player does.

The kit is the same for Windows and Linux apart from the program in it. This page writes commands
the Windows way, `.\gdimm-cli.exe` and `out\`; on Linux that is `./gdimm-cli` and `out/`.

| | |
|---|---|
| `gdimm-cli.exe` (Linux: `gdimm-cli`) | the command line: builds, checks and inspects mods |
| `docs\PACKAGING.md` | **the guide: start here.** What the manager does for a mod, which step is for what, naming the game, versions, checking a package |
| `docs\PACKAGE_FORMAT.md` | the reference: every field of `mod.json` |
| `docs\PLUGINS.md` | for what a mod can't do: a plugin, which is a small program with pages of its own |
| `docs\DESIGN.md` | why things are the way they are |
| `examples\` | the `mod.json` of eight mods that are in use |
| `art\` | each game's icon and banner, to put into your package so every mod for a game brings the same ones |
| `games.json` | the ids we have agreed on for games |
| `plugin-api\` | what a plugin is built against |

The first time, Windows may say it protected your PC, because it hasn't seen the program before:
"More info", then "Run anyway". On Linux, if the program won't start, it lost its permission to run
on the way: `chmod +x gdimm-cli`.

## Your first mod

Open a terminal in this folder (on Windows: Shift + right-click in the folder, "Open in Terminal").

```
.\gdimm-cli.exe init MyMod                     # writes MyMod\mod.json, an example to edit
#   put the mod's files into MyMod\files, and edit mod.json
.\gdimm-cli.exe try MyMod                      # puts it into a pretend game, takes it out again, checks nothing is left
.\gdimm-cli.exe pack MyMod -o out\             # a test build:  "My Mod 0.1.0-dev.784138dc.gdimod"
.\gdimm-cli.exe pack MyMod -o out\ --release   # the file for friends:  "My Mod 0.1.0.gdimod"
.\gdimm-cli.exe inspect "out\My Mod 0.1.0.gdimod"
```

`init` writes a `mod.json` with placeholders: `try` and `pack` say what is still to fill in (the game
first of all). The `\` after `out` makes it a folder; without it, `out` is the name of the file.

Drop the `.gdimod` on the manager's window to see it as a player does. `.\gdimm-cli.exe help` lists
every command.

`try` touches no real game. For a mod that patches or replaces the game's own files, give it the game
to copy those from: `.\gdimm-cli.exe try MyMod --from "C:\...\steamapps\common\The Game"`. It only
reads there.

## Reading the guide from here

`docs\PACKAGING.md` was written beside the manager's source. Where it says:

- `gdimm-cli`, or a path that ends in it: the program in this folder.
- `~/Modding/GDIMM/games.json` and `~/Modding/GDIMM/art/`: `games.json` and `art\` in this folder.
- `scripts/sandbox.sh`, `scripts/publish.sh`, `art/make.sh`, a project's `build.sh`: those are for
  building the manager itself and are not needed here. `try` is the way to test without a real game.
- `plugins/…` and `src/…`: the manager's source, which is not in this folder. What a plugin needs
  from it is in `plugin-api\`.

Two things you can't do alone, because the programs carry them inside:

- **A game that isn't on Steam and isn't in `games.json`.** Choose an id; `pack` prints the line for
  it. Send that line in before the mod is released (an issue at
  <https://github.com/Green-Dragon-Inn/GDIMM/issues> will do), so it goes into the next build and
  nobody else names the game differently. A Steam game needs nothing: its number is
  its name (`.\gdimm-cli.exe steam` lists the games on this PC with their numbers).
- **A game without pictures in `art\`.** Use the publisher's store art at the sizes
  `docs\PACKAGE_FORMAT.md` gives (icon 128×128, banner 924×348), and send them along too.

## A plugin

Most mods don't need one. If yours does (`docs\PLUGINS.md` says when), it is a .NET class library, so
it needs the [.NET SDK](https://dotnet.microsoft.com/download), version 8 or newer. Instead of the project reference
the guide shows, refer to the library in this folder:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Gdimm.Plugin.Api" HintPath="..\plugin-api\Gdimm.Plugin.Api.dll" Private="false" />
  </ItemGroup>
</Project>
```

`plugin-api\Api.cs` is the whole API to read, about 200 lines with a comment on everything. Then, as
in the guide:

```
dotnet build MyPlugin.csproj -c Release -o out
mkdir dist; copy out\MyPlugin.dll dist\; copy plugin.json dist\
.\gdimm-cli.exe pack dist
```

## Signing

Sign what you hand out, so that players' managers notice a "new version" that isn't from you:
`.\gdimm-cli.exe keygen` once, then `pack` with `--sign`. The key is a file that stays with you: keep it secret,
keep a copy, and never put it into this folder or a mod's. It isn't required, and a lost key locks nobody
out. `docs\PACKAGING.md`, "Signing your releases", says how to replace one and what players see.

## Keeping the kit current

`gdimm-cli` doesn't update itself. Before starting on a mod, and always when an agent does the work
for you, run `.\gdimm-cli.exe update-check`: it says which version this is and whether a newer one is
out. An older kit packs mods without the newer checks and steps, and a mod made with a newer kit may
need `"min_manager"` for players who haven't updated (`pack` says when).

## Which build this is

`.\gdimm-cli.exe version` says it, with the commit it was made from. The same is at the right of the
line at the bottom of the manager's window. Say it when you report a problem.
