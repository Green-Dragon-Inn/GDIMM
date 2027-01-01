# A plugin with a page

A small plugin that is complete: one page, with a button that starts the game, a box whose text is kept,
and work that takes a while without the window standing still. `Plugin.cs` is all of it. The game is a
pretend one, so it can be tried as it is, on Windows and on Linux. What everything means is in
[PLUGINS.md](../../docs/PLUGINS.md).

| | |
|---|---|
| `Plugin.cs` | the plugin |
| `plugin.json` | what it is, and which class to load |
| `ExamplePlugin.csproj` | builds it against `plugin-api` in this kit. Change the `HintPath` when you copy the folder somewhere else |
| `pretend-game/` | the folder to choose for the game: two scripts that only write down how they were started |

## Building it

In this folder, on Linux:

```
dotnet build ExamplePlugin.csproj -c Release -o out
mkdir -p dist && cp out/ExamplePlugin.dll plugin.json dist/
../../gdimm-cli pack dist -o example.gdiplugin
```

On Windows:

```
dotnet build ExamplePlugin.csproj -c Release -o out
mkdir dist; copy out\ExamplePlugin.dll dist\; copy plugin.json dist\
..\..\gdimm-cli.exe pack dist -o example.gdiplugin
```

`pack` notes that `example-game` is a new id for a game. That is right: it is no real one.

## Seeing it

The three variables keep the manager away from your own games, your own list and your own folders
([why](../../README.md#trying-it-without-touching-your-games)). On Linux:

```
export GDIMM_HOME="$PWD/home" GDIMM_STEAM_ROOTS="$PWD/no-steam" GDIMM_PRETEND_FOLDERS="$PWD/mine"
../../gdimm-cli add example.gdiplugin
../../gdimm-cli folder "The Example Game" pretend-game
/where/you/have/it/GDIMM
```

On Windows:

```
$env:GDIMM_HOME = "$PWD\home"; $env:GDIMM_STEAM_ROOTS = "$PWD\no-steam"; $env:GDIMM_PRETEND_FOLDERS = "$PWD\mine"
..\..\gdimm-cli.exe add example.gdiplugin
..\..\gdimm-cli.exe folder "The Example Game" pretend-game
& "C:\where you have it\GDIMM.exe"
```

"Example tools" stands under The Example Game in the list on the left. After "Start" there is a
`last-start.txt` in `pretend-game` with the room in it; "Save" writes
`home/plugin-data/example.tools/notes.txt`.
