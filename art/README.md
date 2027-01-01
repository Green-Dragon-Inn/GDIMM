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

The inn's sign (in the manager's own repository, not in the mod kit) was made with ChatGPT's image
generator on 2026-12-29 (the content credentials inside the file say so).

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

**On Steam.** Everything is found by the game's number, `APPID` below (`gdimm-cli steam` says it for the
games you have). `https://api.steamcmd.net/v1/info/APPID` lists the names of its pictures, under
`data.APPID.common`. That list has only names; the whole addresses are:

| | Address |
|---|---|
| the icon | `https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/APPID/CLIENTICON.ico` |
| everything else | `https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/APPID/PATH` |

- `CLIENTICON` is the long code under `clienticon`. Not the one under `icon`: that is a 32×32 JPEG, and
  with `.ico` behind it there is nothing at that address. The icon isn't at the second address either.
  Some client icons are only 32×32 too; then cut one from larger art, as for Void Crew.
- `PATH` is what `library_assets_full` and `header_image` give, as it stands there. Newer pictures have
  a folder with a long code in it, older ones are just `library_hero_2x.jpg`. The code can't be guessed.
- `capsule_616x353.jpg` is not in that list, but try it as `PATH`: all seven of ours have it.

For American Truck Simulator, 270880:

```
curl -O https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/270880/bb3d5e390828e6acd0424566d77446b592d066b1.ico
curl -O https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/270880/library_header_2x.jpg
```

An `.ico` holds several sizes. With ImageMagick, `magick identify FILE.ico` lists them, and `magick
"FILE.ico[0]" -resize "128x128>" icon.png` takes the one with that number: take the largest. A banner is
cut to shape with `magick FILE.jpg -resize "924x348^" -gravity center -extent 924x348 banner.jpg`.

For the banner try `library_header_2x.jpg` first, then the 616×353 capsule, then `library_hero_2x.jpg` with
`logo_2x.png` on it. Look at the result: some logos are blank (Supreme Commander 2), and some heroes have
the title in them already.

**Not on Steam.** Search <https://gamesdb.launchbox-app.com> for backgrounds and clear logos, and look for
an icon in the game's own programs with `7z l GAME.exe`.

**For your own package** that is all: put the two files into its `art/` folder. Send them along with the
game's line for `games.json`, so that the next kit has them for everybody.

**For this folder**, in the manager's repository: add the game to `make.sh` and to the table above, and
run `art/make.sh` with an empty folder for the downloads. It makes every picture again: `git status`
should show only the new ones as changed. If an old one changed, the publisher has replaced it (or
ImageMagick is another version); keep ours with `git checkout`, unless the new one is wanted.
