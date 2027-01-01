# SupCom 2 support: a plugin that makes a file for mods

Not what most plugins are: read [`plugin-with-a-page`](../plugin-with-a-page) first. This one is in use.
Supreme Commander 2 checks its archives against a stamp beside each (`lua.scd` against `lua.scd.enc`),
so a mod that changes the archive needs a new stamp, and how a stamp is made is that game's own. The
mods ask this plugin for it:

```json
{ "op": "derive", "file": "{game}/gamedata/lua.scd.enc", "from": "{game}/gamedata/lua.scd", "with": "supcom2.support/enc" }
```

| | |
|---|---|
| `Plugin.cs` | `EncStamp` makes and checks the stamp; `Plugin` offers it to mods (`IFileMaker`) and has a page, "Game check" |
| `Des.cs` | the cipher the stamp is made with, written out so that it is the same on every PC |
| `plugin.json` | what it is |
| `SupCom2Support.csproj` | builds it against `plugin-api` in this kit |

It is built like the other one. Its `plugin.json` names the game's pictures, so those go along (on
Windows with `copy` and `\`):

```
dotnet build SupCom2Support.csproj -c Release -o out
mkdir -p dist/art && cp out/SupCom2Support.dll plugin.json dist/
cp ../../art/supreme-commander-2/icon.png ../../art/supreme-commander-2/banner.jpg dist/art/
../../gdimm-cli pack dist
```

What a plugin that makes files has to keep to is in
[PLUGINS.md](../../docs/PLUGINS.md#making-files-for-mods).

(In the manager's repository, the source is in `plugins/supcom2-support` and is put here when the kit is
made.)
