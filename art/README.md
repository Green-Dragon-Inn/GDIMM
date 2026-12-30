# Where the pictures come from

A folder per game, with the `icon.png` and `banner.jpg` that go into every package for it.
[`make.sh`](make.sh) has the exact address of each picture and makes the files from them. This page says
in words what they are, and how to find them for a new game.

## The games

| Game | Source | Icon | Banner |
|---|---|---|---|
| American Truck Simulator | Steam, [270880](https://store.steampowered.com/app/270880) | client icon | library header |
| Army Men RTS | Steam, [694500](https://store.steampowered.com/app/694500) | client icon | library hero with the logo put on it |
| Crime Scene Cleaner | Steam, [1040200](https://store.steampowered.com/app/1040200) | client icon | library header |
| Guardians of Middle-earth | Steam, [111900](https://store.steampowered.com/app/111900) | client icon | 616×353 capsule |
| Overlord II | Steam, [12810](https://store.steampowered.com/app/12810) | client icon | 616×353 capsule; `banner-minions`: store header |
| Supreme Commander 2 | Steam, [40100](https://store.steampowered.com/app/40100) | client icon; `icon-robot`: cut from the library hero | library hero; `banner-robot`: 616×353 capsule; `banner-title`: store header |
| Void Crew | Steam, [1063420](https://store.steampowered.com/app/1063420) | the helmet, cut from the 616×353 capsule | library header |
| The Battle for Middle-earth II | not on Steam | the game's own `lotricon.exe` | LaunchBox: the ring ([966](https://gamesdb.launchbox-app.com/games/details/966)) with the logo ([7225](https://gamesdb.launchbox-app.com/games/details/7225)) put on it |

The art belongs to the games' publishers. LaunchBox's pictures are uploaded by its users, so who made
one is not certain.

`make.sh` can't make the Battle for Middle-earth II icon, because it is not online. It is the 48×48 picture
in the program: `7z x lotricon.exe '.rsrc/ICON/*'`, then `magick .rsrc/ICON/4.ico -strip icon.png`.

## The manager's own icon

`res/gdi.icon.png`, the inn's sign, was made with ChatGPT's image generator on 2026-12-29 (the content
credentials inside the file say so). `src/Gdimm.App/Assets/icon.png` and `gdimm.ico` are made from it; the
command for each is in `src/Gdimm.App/Gdimm.App.csproj`.

## Sizes

| | Make it | At least | Limits |
|---|---|---|---|
| `icon.png` | 128×128, square | 32×32 | PNG or JPEG, 512 KB |
| `banner.jpg` | 924×348, the shape of Steam's small capsule (231×87) | | PNG or JPEG, 2 MB |

`make.sh` makes these sizes: it cuts a banner to the shape, and leaves an icon smaller than 128 as it is, because
enlarging only blurs it. The full rules, and what the manager does with other shapes, are in
[PACKAGE_FORMAT.md](../docs/PACKAGE_FORMAT.md#the-games-icon-and-banner).

What Steam has to make a banner from:

| | Size | |
|---|---|---|
| `library_hero_2x.jpg` | 3840×1240 | sharpest, but often without the title |
| `library_header_2x.jpg` | 920×430 | nearly the size we need, with the title |
| `capsule_616x353.jpg` | 616×353 | enlarged by half |
| `header.jpg` | 460×215 | enlarged to double: the last choice |

## A new game

**On Steam.** `https://api.steamcmd.net/v1/info/APPID` lists the names of a game's pictures, under
`data.APPID.common`:

- `clienticon` is the icon: `$ICONS/APPID/<clienticon>.ico` (`$ICONS` and `$STORE` are in `make.sh`). Not
  `icon`, which is a 32×32 JPEG. Some client icons are only 32×32 too; then cut one from larger art, as for
  Void Crew.
- `library_assets_full` and `header_image` have the paths to put after `$STORE/APPID/`. Newer pictures
  have a folder with a long code in the path, older ones are just `library_hero_2x.jpg`. The code
  can't be guessed.
- `capsule_616x353.jpg` is not in that list, but try `$STORE/APPID/capsule_616x353.jpg`: all seven of ours have it.

For the banner try `library_header_2x.jpg` first, then the 616×353 capsule, then `library_hero_2x.jpg` with
`logo_2x.png` on it. Look at the result: some logos are blank (Supreme Commander 2), and some heroes have
the title in them already.

**Not on Steam.** Search <https://gamesdb.launchbox-app.com> for backgrounds and clear logos, and look for
an icon in the game's own programs with `7z l GAME.exe`.

Then add the game to `make.sh` and to the table above, and run `art/make.sh` with an empty folder for the
downloads. It makes every picture again: `git status` should show only the new ones as changed. If an old
one changed, the publisher has replaced it (or ImageMagick is another version); keep ours with `git checkout`,
unless the new one is wanted.
