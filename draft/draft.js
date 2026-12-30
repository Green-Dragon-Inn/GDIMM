'use strict';
// GDIMM interface draft. A sample of games and mods, and just enough behaviour to click through the window:
// switching mods, what waits to be applied, applying, a mod's settings, comparing fingerprints, the windows on top.
// Nothing is read from or written to a game.

const $ = (s, r = document) => r.querySelector(s);
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const sleep = ms => new Promise(r => setTimeout(r, ms));
const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;

// ---- icons: the manager's own line drawings (Ui.cs), and a few more in the same hand

const C = (x, y, r) => `M${x - r} ${y}a${r} ${r} 0 1 0 ${2 * r} 0a${r} ${r} 0 1 0 ${-2 * r} 0`;
const ICONS = {
  grid: 'M2.5 2.5H7V7H2.5zM9 2.5h4.5V7H9zM2.5 9H7v4.5H2.5zM9 9h4.5v4.5H9z',
  box: 'M8 1.8l5.5 3v6.4l-5.5 3-5.5-3V4.8zM2.5 4.8L8 7.8l5.5-3M8 7.8v6.4',
  down: 'M8 2v8.5M4.5 7.5L8 11l3.5-3.5M3 13.5h10',
  gear: C(8, 8, 2) + C(8, 8, 4.4) + 'M8 1.5v2.1M8 12.4v2.1M1.5 8h2.1M12.4 8h2.1M3.4 3.4l1.5 1.5M11.1 11.1l1.5 1.5M3.4 12.6l1.5-1.5M11.1 4.9l1.5-1.5',
  search: C(7, 7, 4.2) + 'M10.2 10.2L14 14',
  add: 'M8 3v10M3 8h10',
  play: 'M5 3.2l7.5 4.8L5 12.8z',
  refresh: 'M13 8a5 5 0 1 1-1.5-3.5M13 2.5V5h-2.5',
  folder: 'M2 4h4l1.5 1.5H14V12.5H2z',
  warn: 'M8 2.2l6.3 11H1.7zM8 6.5v3.2M8 11.6v.1',
  check: 'M3 8.5l3.2 3.2L13 4.8',
  info: C(8, 8, 6) + 'M8 7.2v4M8 4.9v.1',
  x: 'M4 4l8 8M12 4l-8 8',
  back: 'M10 3L5 8l5 5',
  next: 'M6 3l5 5-5 5',
  doc: 'M4 1.8h5.5L12 4.3v9.9H4zM9.5 1.8v2.5H12M6 7.5h4M6 10h4',
  hash: 'M6 2.5L4.5 13.5M11.5 2.5L10 13.5M2.5 6h11M2 10h11',
  trash: 'M3 4.5h10M6 4.5V3h4v1.5M4.5 4.5l.6 8.5h5.8l.6-8.5',
  plug: 'M6 2v3.5M10 2v3.5M4 5.5h8v2.5a4 4 0 0 1-8 0zM8 12v2.5',
  copy: 'M5.8 5.8h7.7v7.7H5.8zM10.2 5.8V2.5H2.5v7.7h3.3',
  undo: 'M5.5 3L2.5 6l3 3M2.5 6h7.2a3.5 3.5 0 0 1 0 7H6',
  image: 'M2 3h12v10H2zM2 11.2l3.4-3.4 2.8 2.8L10.8 8l3.2 3.2' + C(5.4, 5.8, 0.8),
  more: C(3.4, 8, 0.6) + C(8, 8, 0.6) + C(12.6, 8, 0.6),
  off: 'M8 2v5.5M4.6 4.4a5 5 0 1 0 6.8 0',
  person: C(8, 5.3, 2.3) + 'M3.4 13.5a4.6 4.6 0 0 1 9.2 0',
  people: C(6, 5.6, 2.1) + 'M2 13.2a4 4 0 0 1 8 0' + C(11.4, 6.2, 1.6) + 'M11.6 9.4a3.2 3.2 0 0 1 2.9 3.4',
  list: 'M5.5 4h8M5.5 8h8M5.5 12h8M2.5 4h.1M2.5 8h.1M2.5 12h.1',
};
const icon = (name, size = 16, cls = '') =>
  `<svg class="ic ${cls}" width="${size}" height="${size}" viewBox="0 0 16 16" aria-hidden="true"><path d="${ICONS[name]}"/></svg>`;

// ---- the sample: the games this PC has mods for

const KB = 1024, MB = 1024 * 1024;
function mod(id, name, version, who, desc, more = {}) {
  return { id, name, version, who, desc, authors: ['SpookyJello'], changes: [], requires: [], settings: [], docs: [], what: [], size: 120 * KB, files: 1, versions: [version], build: '', ...more };
}
const STEAM = '~/.local/share/Steam/steamapps/common/';

const GAMES = [
  {
    key: 'steam:270880', art: 'american-truck-simulator', name: 'American Truck Simulator', steam: true, platform: 'linux', build: '21034418',
    dir: '/mnt/usb-steam/SteamLibrary/steamapps/common/American Truck Simulator',
    plugins: [{ name: 'ATS Convoy', version: '0.1.1', page: 'Convoy', by: 'NorthernCalamari', desc: 'Convoy saves with perks you set, perk codes and crew codes, and starting the game with only the states and cargo packs the whole crew has.' }],
    mods: [], on: [],
  },
  {
    key: 'steam:694500', art: 'army-men-rts', name: 'Army Men RTS', steam: true, platform: 'proton', build: '3211804', dir: STEAM + 'Army Men RTS',
    mods: [
      mod('amrts.steamnet', 'Army Men RTS SteamNet', '1.2.1.1', 'everyone', 'Play Army Men RTS online through Steam: friends, invites and Join Game, with no port forwarding.', {
        size: 1.4 * MB, files: 4, updates: 'https://example.org/amrts/steamnet.json',
        after: 'amrts_steamnet.log in the game folder should say “ready: you are <your name>”.',
        settings: [
          { id: 'mode', label: 'How the game is shown', type: 'choice', default: 'fullscreen', section: 'Display', choices: [['fullscreen', 'Fullscreen (the original look)'], ['windowed', 'A window you can move'], ['borderless', 'Borderless (fills the screen, alt-tab friendly)']] },
          { id: 'resolution', label: 'Resolution', type: 'text', default: '1920x1080', section: 'Display', note: 'For example 1920x1080 or 1280x800; “desktop” for your desktop’s size.' },
          { id: 'invite_key', label: 'Key that opens Steam’s invite window', type: 'key', default: 'F8', section: 'Steam', note: 'While you host. Needs the Steam overlay, which shows in windowed and borderless mode.' },
          { id: 'solo_with_ai', label: 'The host can start alone against AI players', type: 'boolean', default: true, section: 'Game' },
        ],
        what: ['Adds or replaces version.dll', 'Adds or replaces amrts_steamnet.ini (yours to edit)', 'Writes its settings into amrts_steamnet.ini', 'On Linux, tells Wine to use the game folder’s version.dll'],
      }),
    ], on: [],
  },
  {
    key: 'steam:1040200', art: 'crime-scene-cleaner', name: 'Crime Scene Cleaner', steam: true, platform: 'proton', build: '17781203', dir: STEAM + 'Crime Scene Cleaner',
    mods: [
      mod('crimescenecleaner.cscoop', 'CSCoop', '0.5.1.1', 'everyone', 'Clean crime scenes together: 2-4 players online (Steam friends or direct IP) or in split-screen on one PC. Online, everyone works in the host’s game and keeps their own upgrades, money, skins and tools.', {
        authors: ['NorthernCalamari'], size: 38.2 * MB, files: 212,
        after: 'The first start takes one or two minutes longer and needs the internet once. Then choose Multiplayer in the title menu, or press F8 anywhere.',
        docs: [{ title: 'README', file: 'docs/README.md', size: 9 * KB }, { title: 'Licenses', file: 'docs/LICENSES.md', size: 31 * KB }],
        what: ['Adds or replaces 211 files in the game folder', 'On Linux, tells Wine to use the game folder’s winhttp.dll'],
      }),
    ], on: ['crimescenecleaner.cscoop'],
  },
  {
    key: 'steam:111900', art: 'guardians-of-middle-earth', name: 'Guardians of Middle-earth', steam: true, platform: 'proton', build: '153884', dir: STEAM + 'Guardians of Middle-earth',
    mods: [
      mod('gome.goldmenu', 'GoldMenu', '1.0.0.1', 'everyone', 'A gold menu for Guardians of Middle-earth.', {
        requires: [{ id: 'gome.loader' }], versions: ['1.0.0.1', '1.0.0'], size: 96 * KB, what: ['Adds or replaces x86/mods/GoldMenu.dll'],
      }),
      mod('gome.loader', 'GOME Mod Loader', '1.0.0.1', 'local', 'Loads every .dll in the game’s x86/mods folder when the game starts. The other Guardians of Middle-earth mods need it.', {
        versions: ['1.0.0.1', '1.0.0'], size: 64 * KB, files: 2, what: ['Adds or replaces x86/dinput8.dll', 'On Linux, tells Wine to use the game folder’s dinput8.dll'],
      }),
      mod('gome.mousefix', 'MouseFix', '1.2.0.1', 'local', 'Fixes the frozen or stuck in-game mouse cursor, and lets Alt+Tab and the Windows key work.', {
        requires: [{ id: 'gome.loader' }], versions: ['1.2.0.1', '1.2.0'], size: 58 * KB, what: ['Adds or replaces x86/mods/MouseFix.dll'],
      }),
      mod('gome.randomai', 'RandomAI', '1.5.0.1', 'everyone', 'AI bots get random guardians instead of the same few every match: any guardian you can pick in the game, DLC guardians and skins included.', {
        requires: [{ id: 'gome.loader', range: '>=1.0' }], size: 142 * KB, files: 2,
        changes: ['Every bot, on both teams, can be any guardian', 'Class fill: each bot takes a class its team is still missing', 'No copies of a guardian a player has picked'],
        after: 'The bot picks are listed in x86/mods/RandomAI.log.',
        settings: [
          { id: 'class_fill', label: 'Class fill (one of each class per team)', type: 'boolean', default: true },
          { id: 'skins', label: 'Bots can wear any skin', type: 'boolean', default: true },
          { id: 'unreleased', label: 'Also use unreleased guardians', type: 'boolean', default: false, note: 'Possibly unfinished; may crash.' },
          { id: 'exclude', label: 'Guardians bots never get', type: 'text', default: '', note: 'Comma separated, e.g. Bert, Saruman, Gloin' },
        ],
        what: ['Adds or replaces x86/mods/RandomAI.dll', 'Adds or replaces x86/mods/RandomAI.ini', 'Writes its settings into x86/mods/RandomAI.ini'],
      }),
    ], on: ['gome.loader', 'gome.randomai'],
  },
  {
    key: 'steam:12810', art: 'overlord-2', name: 'Overlord II', steam: true, platform: 'proton', build: '71422', dir: STEAM + 'Overlord II', banners: ['banner', 'banner-minions'],
    mods: [
      mod('overlord2.battlerock', 'Battle Rock Nemesis', '1.0.1', 'local', 'The DLC that never came to the PC: the arena Battle Rock in the Netherworld, with five opponents and three rounds each, their quests, cutscenes and rewards. Converted from the Xbox 360 version, not remade.', {
        authors: ['NorthernCalamari'], size: 184 * MB, files: 96,
        after: 'Your older saves are not in the list now: with the DLC the game uses another save folder. The README says how to copy them.',
        settings: [{ id: 'voices', label: 'Language of the voices', type: 'choice', default: 'en', choices: [['en', 'English'], ['fr', 'French'], ['de', 'German'], ['it', 'Italian'], ['es', 'Spanish']] }],
        docs: [{ title: 'README', file: 'docs/README.md', size: 6 * KB }, { title: 'The arena and its opponents', file: 'docs/arena.md', size: 12 * KB }],
        what: ['Adds or replaces 95 files in Resources', 'Changes 3 files inside Resources/Global.prp'],
      }),
      mod('overlord2.cheatmenu', 'Developer Cheat Menu', '1.0.2', 'local', 'Brings back the developer cheat menu that is still inside the PC version of Overlord II. F8 in a level opens and closes it.', {
        authors: ['NorthernCalamari'], versions: ['1.0.2', '1.0.1'], size: 212 * KB, files: 3,
        changes: ['Chapter jumps and unlocks change the story progress of the running game: use a save you can lose.'],
        settings: [
          { id: 'key', label: 'Open or close the menu', type: 'key', default: 'F8', section: 'Hotkeys' },
          { id: 'log', label: 'Write a log file', type: 'boolean', default: false, section: 'Debug', note: 'cheatmenu.log in the game folder. Useful when reporting a problem.' },
        ],
        docs: [{ title: 'README', file: 'docs/README.md', size: 4 * KB }, { title: 'Cheat menu reference', file: 'docs/cheats.md', size: 18 * KB }],
        what: ['Adds or replaces dinput8.dll', 'Adds or replaces cheatmenu.ini (yours to edit)', 'Writes its settings into cheatmenu.ini', 'On Linux, tells Wine to use the game folder’s dinput8.dll'],
      }),
    ], on: ['overlord2.cheatmenu'], settings: { 'overlord2.cheatmenu': { key: 'F5' } },
  },
  {
    key: 'steam:40100', art: 'supreme-commander-2', name: 'Supreme Commander 2', steam: true, platform: 'proton', build: '1076402', dir: STEAM + 'Supreme Commander 2',
    banners: ['banner', 'banner-robot', 'banner-title'], icons: ['icon', 'icon-robot'],
    plugins: [{ name: 'SupCom 2 support', version: '1.0.2', page: 'Game check', by: 'NorthernCalamari', desc: 'Lets mods change Supreme Commander 2’s scripts: it writes the stamp that fits the modded lua.scd.' }],
    mods: [
      mod('supcom2.ally_assist', 'Ally assist', '1.0.0.1', 'everyone', 'Engineers and commanders help build, for you and for your allies. Guard a building that is under construction and your units add their whole build rate to it.', {
        versions: ['1.0.0.1', '1.0.0'], size: 22 * KB,
        settings: [
          { id: 'help_percent', label: 'Helpers on buildings add (percent of their build rate)', type: 'integer', default: 100, min: 0, max: 400 },
          { id: 'factory_full_rate', label: 'Factory and gantry assist without falloff', type: 'boolean', default: true },
        ],
      }),
      mod('supcom2.change_team', 'Change team', '1.0.0.1', 'everyone', 'Forged Alliance style diplomacy in skirmish and multiplayer games. Open TEAMS (Ctrl-D) to ask another team to let you in: that team’s human players vote.', {
        versions: ['1.0.0.1', '1.0.0'], size: 41 * KB,
        settings: [
          { id: 'vote_seconds', label: 'Vote time (seconds)', type: 'integer', default: 30, min: 5, max: 300 },
          { id: 'cooldown_seconds', label: 'Wait between team changes (seconds)', type: 'integer', default: 60, min: 0, max: 3600 },
          { id: 'teams_locked', label: 'Teams locked (nobody can change team in game)', type: 'boolean', default: false },
        ],
      }),
      mod('supcom2.commander_research', 'Commander research', '1.0.1.1', 'everyone', 'New commander research. Cybran: Microwave Laser, 18 research points, after Overcharge. The construction arm gets a continuous beam.', { versions: ['1.0.1.1', '1.0.1'], size: 18 * KB }),
      mod('supcom2.coop_campaign', 'Co-op Campaign', '3.14.0.1', 'everyone', 'All 18 campaign operations and 2 tutorials as up-to-8-player co-op lobby maps. Host from Multiplayer > Host game, pick a “(Co-op) …” map and put everyone on the same team.', {
        versions: ['3.14.0.1', '3.14'], size: 6.8 * MB, files: 74,
        changes: ['20 co-op maps at the top of the lobby’s map list', 'Scoreboard and results screens for up to 8 players', 'Shared economy and research between teammates'],
        settings: [
          { id: 'unit_cap', label: 'Unit cap (co-op maps)', type: 'integer', default: 500, min: 50, max: 10000, section: 'Rules' },
          { id: 'mission_failure', label: 'Operation fails when', type: 'choice', default: 'all', section: 'Rules', choices: [['all', 'every player’s commander is dead'], ['any', 'any player’s commander is dead'], ['host', 'the host’s commander is dead (like single player)']] },
          { id: 'unlock_all_research', label: 'All research open from the start', type: 'boolean', default: false, section: 'Rules' },
          { id: 'shared_economy', label: 'Shared economy', type: 'boolean', default: true, section: 'Economy' },
          { id: 'shared_economy_interval', label: 'Share every (seconds)', type: 'integer', default: 5, min: 1, max: 60, section: 'Economy' },
          { id: 'end_report', label: 'Show the end report', type: 'boolean', default: true, section: 'Ending' },
          { id: 'end_report_seconds', label: 'End report stays (seconds)', type: 'integer', default: 20, min: 5, max: 120, section: 'Ending' },
        ],
        what: ['Changes 61 files inside gamedata/lua.scd', 'Adds or replaces 12 files in gamedata', 'Patches bin/SupremeCommander2.exe in 19 places', 'Makes lua.scd.enc fit the changed lua.scd (the plugin supcom2.support does that)'],
      }),
      mod('supcom2.faction_colours', 'Faction colour variants', '1.8.4.1', 'everyone', 'Adds 73 colours after the 10 normal ones and turns the lobby’s colour drop-down into a bigger box with one row per colour family.', { versions: ['1.8.4.1', '1.8.4'], size: 96 * KB, files: 3 }),
      mod('supcom2.multi_repair', 'Multi repair', '1.0.1.1', 'everyone', 'Any number of engineers and commanders repair the same unit or building at once, like Forged Alliance, and their repair rates add up.', { versions: ['1.0.1.1', '1.0.1'], size: 14 * KB }),
      mod('supcom2.rogue_nanites_360', 'Rogue Nanites (Xbox 360 behaviour)', '1.3.0.1', 'everyone', 'The Illuminate ACU’s Rogue Nanites work as on the Xbox 360: a nanite that reaches an allied structure under construction gives it 10000 health.', { versions: ['1.3.0.1', '1.3.0'], size: 19 * KB }),
      mod('supcom2.shared_economy', 'Shared economy', '1.0.1.1', 'everyone', 'The Co-op Campaign’s shared economy for skirmish and multiplayer: every player also receives the income of their teammates’ buildings.', {
        size: 27 * KB, settings: [{ id: 'interval', label: 'Share every (seconds)', type: 'integer', default: 5, min: 1, max: 60 }],
      }),
      mod('supcom2.sixteen_players', 'Sixteen players', '1.0.2.1', 'everyone', 'Real 16-player Skirmish and Multiplayer lobbies: 16 player rows, a team list of 17, and the 16-spawn map “[16] Seton’s Clutch x16”.', {
        requires: [{ id: 'supcom2.faction_colours', range: '>=1.8.4' }], size: 1.1 * MB, files: 9,
        what: ['Changes 14 files inside gamedata/lua.scd', 'Adds or replaces 8 files in gamedata/maps', 'Patches bin/SupremeCommander2.exe in 18 places'],
      }),
      mod('supcom2.team_gifting', 'Team gifting', '1.2.10.1', 'everyone', 'Give mass, energy, research and selected units to a teammate (Ctrl-G or the GIFT button), like Forged Alliance’s send resources.', { size: 33 * KB, updates: 'https://example.org/supcom2/team_gifting.json' }),
      mod('supcom2.unit_cap_10000', 'Unit cap 10000', '1.1.0.1', 'everyone', 'Every player army’s unit cap is 10000, or the number set here, in skirmish, multiplayer, campaign and co-op.', {
        size: 9 * KB, settings: [{ id: 'cap', label: 'Unit cap', type: 'integer', default: 10000, min: 100, max: 100000, note: 'Everyone in a game needs the same number.' }],
      }),
      mod('supcom2.unit_rename', 'Unit rename', '1.0.0.1', 'everyone', 'Rename your units, like Forged Alliance: select units, press Ctrl-N, type a name and press Enter.', { size: 12 * KB }),
      mod('supcom2.unlimited_veterancy', 'Unlimited veterancy', '1.2.2.1', 'everyone', 'No rank cap on veterancy: units, the ACU, factories, gantries and defence towers keep ranking up past the stock rank 5.', {
        size: 24 * KB,
        settings: [
          { id: 'step', label: 'Extra experience per rank (percent)', type: 'integer', default: 10, min: 0, max: 100 },
          { id: 'buildings', label: 'Buildings rank up too', type: 'boolean', default: true },
          { id: 'hover', label: 'Show the rank in the hover box', type: 'boolean', default: true },
        ],
      }),
    ], on: ['supcom2.ally_assist', 'supcom2.coop_campaign', 'supcom2.faction_colours', 'supcom2.sixteen_players', 'supcom2.team_gifting'],
  },
  {
    key: 'game:bfme2', art: 'battle-for-middle-earth-2', name: 'The Battle for Middle-earth II', steam: false, platform: 'proton', found: false,
    whyNot: 'It isn’t a Steam game, so the manager can’t look it up. Select the folder that lotrbfme2.exe is in.',
    dir: '~/Games/bfme2/drive_c/Program Files/Electronic Arts/The Battle for Middle-earth II',
    mods: [
      mod('bfme2.linux-sync-fix', 'Linux sync fix', '1.0.1', 'local', 'On Linux, multiplayer games went “Out of Synch” after a few minutes. Wine used its own C runtime instead of the msvcr71.dll that comes with the game. This tells Wine to use the game’s.', {
        authors: ['NorthernCalamari'], size: 2 * KB, files: 0, changes: ['Wine loads the game’s own msvcr71.dll'], what: ['On Linux, tells Wine to use the game folder’s msvcr71.dll'],
      }),
    ], on: ['bfme2.linux-sync-fix'], inGame: [],
  },
  {
    key: 'steam:1063420', art: 'void-crew', name: 'Void Crew', steam: true, platform: 'proton', build: '15872034', dir: STEAM + 'Void Crew',
    stray: ['winhttp.dll', 'doorstop_config.ini', 'BepInEx/core/BepInEx.dll', 'BepInEx/core/0Harmony.dll', 'BepInEx/plugins/CosmeticUnlocker.dll'],
    mods: [
      mod('voidcrew.cosmetic-unlocker', 'Cosmetic Unlocker', '1.0.0.1', 'local', 'Unlocks every earnable cosmetic in the locker: suits, helmets, armor patterns, colour schemes, projections, jetpacks, trails and emotes. Your real unlock list and cloud save are not changed.', {
        versions: ['1.0.0.1', '1.0.0'], size: 3.6 * MB, files: 9,
        after: 'A message at the top of the screen says “Cosmetic Unlocker loaded: ON”. F8 switches it on and off.',
        what: ['Adds or replaces winhttp.dll', 'Adds or replaces 8 files in BepInEx', 'On Linux, tells Wine to use the game folder’s winhttp.dll'],
      }),
    ], on: ['voidcrew.cosmetic-unlocker'], inGame: [],
  },
];

const DOWNLOADS = [
  { id: 'amrts.steamnet', game: 'steam:694500', name: 'Army Men RTS SteamNet', version: '1.2.2', size: 1.5 * MB, state: 'available', done: 0, url: 'https://example.org/amrts/Army Men RTS SteamNet 1.2.2.gdimod' },
  { id: 'supcom2.team_gifting', game: 'steam:40100', name: 'Team gifting', version: '1.2.11', size: 34 * KB, state: 'ready', done: 0, url: 'https://example.org/supcom2/Team gifting 1.2.11.gdimod' },
];

const TINTS = [
  ['blue', 'Grey', '#005FB8', '#60CDFF', 0], ['slate', 'Slate', '#3A62B8', '#8EB4FF', 1], ['green', 'Green', '#1A7F45', '#63D08D', 1], ['teal', 'Teal', '#00727C', '#4FD3DA', 1],
  ['purple', 'Purple', '#6B4FBB', '#B9A5FF', 1], ['rose', 'Rose', '#B4265E', '#FF94BB', 1], ['amber', 'Amber', '#8F5600', '#FFC95C', 1],
];

// ---- where the player is

const S = {
  page: 'library', game: 'steam:111900', sel: null, filter: 'all', q: '', tab: 'about', adv: false, applying: false, notice: null, fp: '',
  theme: 'dark', tint: 'purple', fs: 12, updates: true, listening: null, lastOn: {},
};
try { Object.assign(S, JSON.parse(localStorage.getItem('gdimm-draft-2') || '{}')); } catch { /* a draft opened from a file may have no storage */ }
function keep() {
  try { localStorage.setItem('gdimm-draft-2', JSON.stringify({ theme: S.theme, tint: S.tint, fs: S.fs, adv: S.adv })); } catch { /* as above */ }
}

const cur = () => GAMES.find(g => g.key === S.game) || GAMES[0];
const modOf = (g, id) => g.mods.find(m => m.id === id);
const nameOf = (g, id) => modOf(g, id)?.name ?? id + ' (not in your list)';
const valuesOf = (g, m) => Object.fromEntries(m.settings.map(s => [s.id, (g.settings[m.id] ?? {})[s.id] ?? s.default]));
const changedIn = (g, m) => m.settings.filter(s => valuesOf(g, m)[s.id] !== s.default).length;
const bannerOf = g => `../art/${g.art}/${g.banner}.jpg`;
const iconOf = g => `../art/${g.art}/${g.icon}.png`;
const platformOf = g => g.platform === 'proton' ? 'Windows game on Linux' : 'Linux version';
const size = n => n >= MB ? (n / MB).toFixed(1).replace('.0', '') + ' MB' : Math.max(1, Math.round(n / KB)) + ' KB';
const WHO = { everyone: ['Everyone', 'Everyone who plays together', 'people'], host: ['The host', 'Only the host', 'person'], local: ['Just you', 'Just you', 'person'] };

/** What is in the game: which mods, in which version, with which settings. Apply makes it the player's choices. */
function snapshot(g, enabled = [...g.enabled]) {
  return {
    enabled: enabled.slice().sort(),
    versions: Object.fromEntries(g.mods.map(m => [m.id, m.version])),
    settings: Object.fromEntries(g.mods.map(m => [m.id, valuesOf(g, m)])),
  };
}
for (const g of GAMES) {
  g.enabled = new Set(g.on);
  g.settings = g.settings || {};
  g.found = g.found !== false;
  g.plugins = g.plugins || [];
  g.banner = g.banners?.[1] ?? 'banner';      // the pictures chosen on this PC
  g.icon = 'icon';
  g.base = snapshot(g, g.inGame ?? g.on);
  for (const m of g.mods) m.build = fnv(m.id + m.version).toString(16).padStart(8, '0').slice(0, 7);
}

function fnv(text) {
  let h = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) h = Math.imul(h ^ text.charCodeAt(i), 0x01000193) >>> 0;
  return h;
}
/** A stand-in for the real fingerprint: the same mods, versions and settings give the same code. */
function fingerprint(g, multiplayerOnly) {
  const ids = g.base.enabled.filter(id => modOf(g, id) && (!multiplayerOnly || modOf(g, id).who === 'everyone'));
  if (ids.length === 0) return 'VANILLA';
  const code = fnv(ids.map(id => id + '@' + g.base.versions[id] + JSON.stringify(g.base.settings[id])).join('|') + (multiplayerOnly ? '' : '+all')).toString(16).toUpperCase().padStart(8, '0');
  return code.slice(0, 4) + '-' + code.slice(4);
}

/** What Apply would change. */
function diffs(g) {
  const out = [], was = new Set(g.base.enabled);
  for (const m of g.mods) {
    const on = g.enabled.has(m.id), before = was.has(m.id);
    if (on && !before) out.push({ m, kind: 'on' });
    else if (!on && before) out.push({ m, kind: 'off' });
    else if (on && g.base.versions[m.id] !== m.version) out.push({ m, kind: 'version' });
    else if (on && JSON.stringify(g.base.settings[m.id]) !== JSON.stringify(valuesOf(g, m))) out.push({ m, kind: 'settings' });
  }
  return out;
}
/** What stands in the way of applying, one entry per kind of trouble. */
function problems(g) {
  const out = [];
  if (!g.found) return out;
  const missing = [];
  for (const m of g.mods) {
    if (!g.enabled.has(m.id)) continue;
    for (const r of m.requires) if (!g.enabled.has(r.id)) missing.push({ m, need: r.id });
  }
  if (missing.length > 0) {
    out.push({
      kind: 'missing', mods: missing.map(x => x.m.id), need: missing[0].need, list: missing,
      text: missing.length === 1 ? `${missing[0].m.name} needs ${nameOf(g, missing[0].need)}, which is switched off.` : `${missing.length} mods need a mod that is switched off.`,
    });
  }
  const d = diffs(g);
  if (g.stray?.length > 0 && d.length > 0)
    out.push({ kind: 'stray', mods: d.filter(x => x.kind === 'on').map(x => x.m.id), text: `${g.stray.length} files that the manager didn’t put there are in the way.` });
  return out;
}
function stateOf(g) {
  if (!g.found) return 'notfound';
  if (S.applying && g === cur()) return 'applying';
  if (problems(g).length > 0) return 'blocked';
  return diffs(g).length > 0 ? 'pending' : 'applied';
}
const updateFor = (g, m) => DOWNLOADS.find(d => d.game === g.key && d.id === m.id && d.state !== 'failed');

function statusOf(g, m) {
  const problem = problems(g).find(p => p.mods.includes(m.id));
  if (problem) return { text: problem.kind === 'stray' ? 'Files in the way' : 'Missing requirement', tone: 'warn', icon: 'warn', tip: problem.text };
  const on = g.enabled.has(m.id), was = g.base.enabled.includes(m.id);
  if (!on) return was ? { text: 'Off after Apply', dot: true } : null;
  if (!was) return { text: 'On after Apply', dot: true };
  if (g.base.versions[m.id] !== m.version) return { text: `Now ${g.base.versions[m.id]} in the game`, dot: true };
  if (JSON.stringify(g.base.settings[m.id]) !== JSON.stringify(valuesOf(g, m))) return { text: 'Settings changed', dot: true };
  const update = updateFor(g, m);
  if (update) return { text: 'Update ' + update.version, tone: 'accent', icon: 'down', act: 'downloads' };
  return { quiet: 'In the game' };
}
function pill(text, tone = '', ic = null, tip = '', dot = false) {
  return `<span class="pill ${tone}"${tip ? ` title="${esc(tip)}"` : ''}>${dot ? '<i class="dot"></i>' : ''}${ic ? icon(ic, 12) : ''}<span>${esc(text)}</span></span>`;
}
const sw = (on, attrs, tip = '') => `<button class="switch" role="switch" aria-checked="${on}" ${attrs}${tip ? ` title="${esc(tip)}"` : ''}><i></i></button>`;
const fpChip = (code, what, usable = true) =>
  `<span class="chip copy"><code>${code}</code><button class="mini" data-act="copy" data-text="${code}" data-what="the ${esc(what)}" title="Copy"${usable ? '' : ' disabled'}>${icon('copy', 13)}</button></span>`;

// ---- the list on the left, and the line at the bottom

function renderNav() {
  const g = cur();
  const item = (label, ic, current, attrs, extra = '', cls = '') =>
    `<button class="nav-item ${current ? 'current' : ''} ${cls}" ${attrs} title="${esc(label)}"><i class="mark"></i><span class="nav-ic">${ic}</span><span class="nav-label">${esc(label)}</span>${extra}</button>`;
  const waiting = DOWNLOADS.filter(d => d.state !== 'failed').length;
  let html = '<div class="brand" title="Green Dragon Inn Mod Manager"><span class="nav-ic"><img src="../src/Gdimm.App/Assets/icon.png" alt=""></span><span class="brand-name"><b>Green Dragon Inn</b><small>Mod Manager</small></span></div>' +
    item('Library', icon('grid'), S.page === 'library', 'data-act="go" data-page="library"') +
    item('Mods', icon('box'), S.page === 'mods', 'data-act="go" data-page="mods"') +
    item('Downloads', icon('down'), S.page === 'downloads', 'data-act="go" data-page="downloads"', waiting ? `<span class="badge">${waiting}</span>` : '') +
    '<div class="nav-sep"></div><div class="nav-cap">Games</div>';
  for (const game of GAMES) {
    // the game whose page shows is marked here too: it is what the dropdown on the page used to say
    const here = game === g && (S.page === 'mods' || S.page === 'plugin');
    html += item(game.name, `<img src="${iconOf(game)}" alt="">`, false, `data-act="game" data-game="${game.key}"`, '', here ? 'here' : '');
    if (game === g) for (const p of game.plugins) html += item(p.page, icon('plug'), S.page === 'plugin', 'data-act="go" data-page="plugin"', '', 'sub');
  }
  $('#nav-top').innerHTML = html;
  $('#nav-bottom').innerHTML = item('Settings', icon('gear'), S.page === 'settings', 'data-act="go" data-page="settings"');
}

let sayTimer = 0;
function renderStatus() {
  const g = cur(), left = $('#status-left');
  if (S.said) left.textContent = S.said;
  else {
    const words = { notfound: 'Game not found', applying: 'Applying…', blocked: 'Can’t be applied yet', pending: 'Changes not applied', applied: 'Applied' }[stateOf(g)];
    left.textContent = `${g.name}: ${g.enabled.size} of ${g.mods.length} mods on · ${words} · Fingerprint (Multiplayer) ${fingerprint(g, true)}`;
  }
  $('#draftctl').innerHTML = '<span>Draft: text</span>' + [12, 13, 14].map(n => `<button class="${S.fs === n ? 'on' : ''}" data-act="fs" data-v="${n}" title="Body text ${n}px">${n}</button>`).join('') +
    '<span>theme</span>' + ['dark', 'light'].map(t => `<button class="${look().dark === (t === 'dark') ? 'on' : ''}" data-act="theme" data-v="${t}">${t}</button>`).join('');
}
/** One line at the bottom about what just happened. It goes away by itself. */
function say(text) {
  S.said = text;
  clearTimeout(sayTimer);
  sayTimer = setTimeout(() => { S.said = null; renderStatus(); }, 6000);
  renderStatus();
  const left = $('#status-left');
  left.classList.add('fresh');
  setTimeout(() => left.classList.remove('fresh'), 1500);
}

// ---- Library

function gameCounts(g) {
  let text = g.mods.length === 0 ? 'No mods yet' : `${g.enabled.size} of ${plural(g.mods.length, 'mod')} on`;
  if (g.plugins.length > 0) text += ' · ' + plural(g.plugins.length, 'plugin');
  return text;
}
/** A folder as one line that never wraps: the middle gives way first, the game's own folder stays readable. A click opens it. */
function pathBtn(g, dir = g.dir, what = 'The game’s folder') {
  const cut = dir.lastIndexOf('/');
  return `<button class="fact path" data-act="opengame" data-dir="${esc(dir)}" title="${what}&#10;${esc(dir)}&#10;Click to open the folder">${icon('folder', 13)}<span class="pathtext"><span class="head">${esc(dir.slice(0, cut))}</span><span class="tail">${esc(dir.slice(cut))}</span></span></button>`;
}
/** A Windows game on Linux runs in a Wine prefix: Steam keeps one per game, a game from elsewhere has its own. */
const prefixOf = g => g.platform !== 'proton' ? null : g.steam ? `${STEAM.replace('common/', 'compatdata/')}${g.key.split(':')[1]}/pfx` : g.dir.replace(/\/drive_c\/.*/, '');
function tile(g) {
  const state = stateOf(g), pills = [];
  const updates = DOWNLOADS.filter(d => d.game === g.key && d.state !== 'failed').length;
  if (state === 'notfound') pills.push(pill('Not found on this PC', 'crit', 'warn', g.whyNot));
  else if (state === 'blocked') pills.push(pill('Needs attention', 'warn', 'warn', problems(g)[0].text));
  else if (state === 'pending') pills.push(pill('Changes not applied', 'warn', 'info'));
  if (updates > 0) pills.push(pill(plural(updates, 'update'), '', 'down'));
  if (pills.length === 0) pills.push(pill('All good', 'ok', 'check'));
  const where = !S.adv ? '' : `<div class="facts">${g.found ? pathBtn(g) : `<span class="fact dim">${icon('folder', 13)}<span>No folder selected yet</span></span>`}
      <span class="fact">${icon('info', 13)}<span>${g.found ? platformOf(g) + (g.build ? ' · build ' + g.build : '') : 'Not a Steam game: found by its folder'}</span></span></div>`;
  const main = g.found
    ? `<button class="btn accent" data-act="play" data-game="${g.key}" title="Starts the game through Steam, as it is now">${icon('play', 14, 'fill')}Play</button>`
    : `<button class="btn accent" data-act="selectfolder" data-game="${g.key}" title="${esc(g.whyNot)}">${icon('folder', 14)}Select folder</button>`;
  return `<article class="card tile">
    <button class="cover" data-act="game" data-game="${g.key}" title="Manage mods"><img src="${bannerOf(g)}" alt="${esc(g.name)}"><span class="store">${g.steam ? 'Steam' : 'Not on Steam'}</span></button>
    <div class="tile-body">
      <div><div class="tile-name">${esc(g.name)}</div><div class="cap">${gameCounts(g)}</div></div>
      <div class="pills">${pills.join('')}</div>
      ${g.found ? `<div class="fps"><span>Fingerprint (All Mods)</span><span>${fpChip(fingerprint(g, false), 'Fingerprint (All Mods)')}</span><span>Fingerprint (Multiplayer)</span><span>${fpChip(fingerprint(g, true), 'Fingerprint (Multiplayer)')}</span></div>` : ''}
      ${where}
      <div class="tile-foot">${main}<button class="btn" data-act="game" data-game="${g.key}">Manage mods</button><span class="grow"></span>
        <button class="btn icon" data-act="more" data-game="${g.key}" title="More for ${esc(g.name)}">${icon('more')}</button></div>
    </div></article>`;
}
function pageLibrary() {
  return `<div class="page">
    <header class="page-head"><h1>Library</h1>
      <button class="btn" data-act="add" title="A .gdimod or .gdiplugin file, or a zip of them. Dropping it on the window works too.">${icon('add', 14)}Add mod</button>
      <button class="btn" data-act="rescan" title="Reads your list of mods and Steam’s libraries again">${icon('refresh', 14)}Refresh games</button>
      <span class="grow"></span><label class="swlabel">Advanced details ${sw(S.adv, 'data-act="adv"')}</label></header>
    <div class="tiles">${GAMES.map(tile).join('')}
      <button class="tile add" data-act="add"><div>${icon('add', 18)}<span>Add a mod</span><span class="cap">Drop a .gdimod file here, or click to choose one. Its game appears by itself.</span></div></button>
    </div></div>`;
}

// ---- a game: its head

function heroTitle(g) {
  const state = stateOf(g);
  const p = {
    notfound: pill('Not found on this PC', 'crit', 'warn', g.whyNot),
    applying: pill('Applying…'),
    blocked: pill('Needs attention', 'warn', 'warn', problems(g)[0]?.text),
    pending: pill('Changes not applied', 'warn', null, 'The game still has your previous setup'),
    applied: g.base.enabled.length > 0 ? pill('Applied', 'ok', 'check', 'The game matches your choices') : pill('Normal game', '', 'check', 'No mods are in the game'),
  }[state];
  return `<h1>${esc(g.name)}</h1>${p}`;
}
function heroMeta(g) {
  const parts = [gameCounts(g), g.steam ? 'Steam' : 'Not on Steam'];
  if (g.found) parts.push(platformOf(g));
  if (g.found && S.adv && g.build) parts.push('build ' + g.build);
  let html = parts.join(' · ');
  if (!g.found) html += `<span class="why">${esc(g.whyNot)}</span>`;
  else if (S.adv) html += `<div class="facts">${pathBtn(g)}${prefixOf(g) ? pathBtn(g, prefixOf(g), 'The Wine prefix the game runs in') : ''}</div>`;
  return html;
}
function heroActions(g) {
  const main = g.found
    ? `<button class="btn accent big" data-act="play" data-game="${g.key}" title="${stateOf(g) === 'pending' ? 'Starts the game as it is now: your changes are not applied yet' : 'Starts the game through Steam'}">${icon('play', 15, 'fill')}Play</button>`
    : `<button class="btn accent big" data-act="selectfolder" data-game="${g.key}">${icon('folder', 15)}Select folder</button>`;
  return main + `<button class="btn icon" style="height:34px;width:34px" data-act="more" data-game="${g.key}" title="More for ${esc(g.name)}">${icon('more')}</button>`;
}
function heroCodes(g) {
  if (!g.found) return `<span class="fp-label">${icon('hash', 14)}Fingerprint</span><span class="dim">Known once the game is found.</span>`;
  return `<span class="fp-label">${icon('hash', 14)}Fingerprint</span>
    <span class="fp" title="Every mod in the game. The same code: exactly the same mods and settings.">All mods ${fpChip(fingerprint(g, false), 'Fingerprint (All Mods)')}</span>
    <span class="fp" title="Only the mods that everyone needs. The same code: you can play together.">Multiplayer ${fpChip(fingerprint(g, true), 'Fingerprint (Multiplayer)')}</span>`;
}
/** What a pasted code says about the two games. The hint stands over the page: nothing below it moves. */
function compare(g) {
  const text = S.fp.trim().toUpperCase();
  if (text.length === 0) return { result: '', hint: '' };
  const found = text.match(/\b([0-9A-F]{4})-?([0-9A-F]{4})\b/);
  const their = found ? found[1] + '-' + found[2] : /VANILLA|NORMAL/.test(text) ? 'VANILLA' : null;
  if (!their) return { result: '<span class="dim">A code looks like 4F62-58BE.</span>', hint: '' };
  if (their === fingerprint(g, true)) return { result: pill('Same multiplayer mods', 'ok', 'check'), hint: '' };
  if (their === fingerprint(g, false)) return { result: pill('All mods the same', 'ok', 'check'), hint: '' };
  return {
    result: pill('Different mods', 'warn', 'warn'),
    hint: 'To play together, compare the <b>Multiplayer</b> fingerprint: mods that only change someone’s own game don’t count in it. To see which mod differs, ask them for “Copy mod list” (in the game’s ⋯ menu) and paste that here.',
  };
}
function renderCompare() {
  const { result, hint } = compare(cur());
  $('#fp-result').innerHTML = result;
  const box = $('#fp-hint');
  box.innerHTML = hint;
  box.hidden = hint === '';
}

// ---- a game: its mods

function filtered(g) {
  const q = S.q.trim().toLowerCase();
  return g.mods.filter(m => {
    if (q && !`${m.name} ${m.authors.join(' ')} ${m.id}`.toLowerCase().includes(q)) return false;
    if (S.filter === 'on') return g.enabled.has(m.id);
    if (S.filter === 'prob') return problems(g).some(p => p.mods.includes(m.id));
    if (S.filter === 'up') return !!updateFor(g, m);
    return true;
  });
}
function renderFilters(g) {
  const withProblem = g.mods.filter(m => problems(g).some(p => p.mods.includes(m.id))).length;
  const withUpdate = g.mods.filter(m => updateFor(g, m)).length;
  const option = (value, label, count) => `<option value="${value}"${S.filter === value ? ' selected' : ''}>${label} (${count})</option>`;
  $('#filters').innerHTML = option('all', 'All mods', g.mods.length) + option('on', 'Switched on', g.enabled.size) +
    option('prob', 'With problems', withProblem) + option('up', 'With updates', withUpdate);
}
function renderRows(g) {
  const list = $('#list');
  list.classList.toggle('adv', S.adv);
  $('#thead').innerHTML = `<span></span>
    <span>Mod</span><span class="c-who">Who needs it</span><span>Version</span><span>Status</span>${S.adv ? '<span class="c-num">Size</span><span class="c-num">Files</span>' : ''}`;
  const rows = filtered(g);
  if (rows.length === 0) {
    $('#rows').innerHTML = g.mods.length === 0
      ? `<div class="empty"><button class="tile add" data-act="add"><div>${icon('add', 18)}<span>No mods for this game yet</span><span class="cap">Drop a .gdimod file here, or click to choose one.</span></div></button></div>`
      : '<div class="empty">No mods match. Clear the search or choose “All mods”.</div>';
    return;
  }
  $('#rows').innerHTML = rows.map(m => {
    const on = g.enabled.has(m.id), st = statusOf(g, m), who = WHO[m.who];
    const status = !st ? '' : st.quiet ? `<span class="quiet">${icon('check', 12)}${st.quiet}</span>` : pill(st.text, st.tone || '', st.icon, st.tip, st.dot);
    return `<div class="row ${S.sel === m.id ? 'sel' : ''} ${on ? '' : 'off'}" data-act="select" data-id="${m.id}">
      <div class="c-sw">${sw(on, `data-act="toggle" data-id="${m.id}"`, on ? 'Switch off' : 'Switch on')}</div>
      <div class="c-name"><div class="nm">${esc(m.name)}</div><div class="ds">${S.adv ? `<span class="mono">${m.id}</span>` : esc(m.desc)}</div></div>
      <div class="c-who ${m.who === 'local' ? 'local' : ''}">${icon(who[2], 13)}${who[0]}</div>
      <div class="c-ver">${m.version}</div>
      <div class="c-st">${status}</div>
      ${S.adv ? `<div class="c-num">${size(m.size)}</div><div class="c-num">${m.files}</div>` : ''}
    </div>`;
  }).join('');
}

// ---- a game: the selected mod

function editor(g, m, s, value) {
  const at = `data-mod="${m.id}" data-set="${s.id}"`;
  if (s.type === 'boolean') return sw(value === true, `data-act="setbool" ${at}`);
  if (s.type === 'choice') return `<select class="select" data-change="setting" ${at}>${s.choices.map(([v, l]) => `<option value="${v}"${v === value ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  if (s.type === 'integer') return `<input class="input num" type="number" value="${value}" min="${s.min ?? ''}" max="${s.max ?? ''}" data-change="setting" ${at}>`;
  if (s.type === 'key') {
    const listening = S.listening === m.id + '/' + s.id;
    return `<button class="btn keybtn ${listening ? 'listening' : ''}" data-act="key" ${at} title="Click, then press the key">${listening ? 'Press a key…' : esc(value)}</button>`;
  }
  return `<input class="input" type="text" value="${esc(value)}" data-change="setting" ${at}>`;
}
function paneAbout(g, m) {
  const versions = m.versions.length > 1
    ? `<select class="select" data-change="version" data-mod="${m.id}">${m.versions.map((v, i) => `<option${v === m.version ? ' selected' : ''} value="${v}">${v}${g.base.enabled.includes(m.id) && g.base.versions[m.id] === v ? ' · in the game' : i === 0 ? ' · newest' : ''}</option>`).join('')}</select>`
    : m.version;
  const needs = m.requires.length === 0 ? '<span class="dim">Nothing else</span>' : '<div class="reqs">' + m.requires.map(r =>
    `<button class="req ${g.enabled.has(m.id) && !g.enabled.has(r.id) ? 'missing' : ''}" data-act="select" data-id="${r.id}" title="Show this mod">${esc(nameOf(g, r.id))}${r.range ? ' ' + esc(r.range.replace('>=', '≥ ')) : ''}</button>`).join('') + '</div>';
  const update = updateFor(g, m);
  let html = `<p>${esc(m.desc)}</p>`;
  if (m.changes.length > 0) html += `<ul class="bullets">${m.changes.map(c => `<li>${esc(c)}</li>`).join('')}</ul>`;
  if (update) html += `<div class="note" style="display:flex;align-items:center;gap:10px"><span class="grow">Version <b>${update.version}</b> is out.</span><button class="btn sm accent" data-act="go" data-page="downloads">${icon('down', 13)}Get it</button></div>`;
  if (g.enabled.has(m.id) && g.base.enabled.includes(m.id) && g.base.versions[m.id] !== m.version)
    html += `<div class="note warn">The game still has ${g.base.versions[m.id]}. Apply puts this one in.</div>`;
  html += `<dl class="kv"><dt>Version</dt><dd>${versions}</dd><dt>Who needs it</dt><dd>${WHO[m.who][1]}</dd><dt>Size</dt><dd>${size(m.size)}</dd><dt>Needs</dt><dd>${needs}</dd></dl>`;
  if (m.after) html += `<h3>After applying</h3><p>${esc(m.after)}</p>`;
  if (m.docs.length > 0)
    html += '<h3>Documents</h3>' + m.docs.map(d => `<button class="docb" data-act="doc" data-title="${esc(d.title)}">${icon('doc')}<span>${esc(d.title)}<small>${esc(d.file)} · ${size(d.size)}</small></span>${icon('next', 12)}</button>`).join('');
  return html;
}
function paneSettings(g, m) {
  const values = valuesOf(g, m);
  let html = '', section = null;
  const sections = m.settings.some(s => s.section);
  for (const s of m.settings) {
    const title = s.section || 'General';
    if (sections && title !== section) html += `<h3>${esc(title)}</h3>`;
    section = title;
    const changed = values[s.id] !== s.default;
    const shown = s.type === 'boolean' ? (s.default ? 'on' : 'off') : s.type === 'choice' ? s.choices.find(c => c[0] === s.default)[1] : s.default === '' ? 'empty' : s.default;
    const wide = s.type === 'text' || (s.type === 'choice' && s.choices.some(c => c[1].length > 22));
    html += `<div class="setting ${wide ? 'wide' : ''}"><div class="lbl">${esc(s.label)}${s.note ? `<small>${esc(s.note)}</small>` : ''}${changed ? `<small class="chg">Changed. Default: ${esc(shown)}</small>` : ''}</div>${editor(g, m, s, values[s.id])}</div>`;
  }
  const n = changedIn(g, m);
  html += `<div class="pane-foot"><span>Saved as you go; Apply puts them in the game.${m.who === 'everyone' ? ' Everyone who plays together needs the same values.' : ''}</span><button class="btn sm" data-act="resetset" data-mod="${m.id}"${n === 0 ? ' disabled' : ''}>${icon('refresh', 13)}Reset to defaults</button>
    </div>`;
  return html;
}
function paneFiles(g, m) {
  const inGame = g.base.enabled.includes(m.id) ? `${g.base.versions[m.id]}` : 'no';
  return `<h3 style="margin-top:2px">What it changes</h3><ul class="bullets files">${(m.what.length ? m.what : ['Changes 1 file inside gamedata/lua.scd']).map(w => `<li class="${/^On Linux/.test(w) && g.platform !== 'proton' ? 'else' : ''}">${esc(w)}</li>`).join('')}</ul>
    <h3>Technical details</h3>
    <dl class="kv tech" style="margin-top:0"><dt>Mod ID</dt><dd>${m.id}</dd><dt>Build</dt><dd>${m.build}</dd><dt>Files</dt><dd>${m.files}</dd><dt>File</dt><dd>${m.id} ${m.version}.gdimod</dd>
      <dt>In the game</dt><dd>${inGame}</dd><dt>Updates</dt><dd>${m.updates ? esc(m.updates) : 'no address given'}</dd></dl>`;
}
function renderPane(g) {
  const m = modOf(g, S.sel), pane = $('#pane');
  if (!m) { pane.innerHTML = '<p class="dim">Select a mod to see what it does.</p>'; return; }
  if (S.tab === 'settings' && m.settings.length === 0) S.tab = 'about';
  const inGame = g.base.enabled.includes(m.id);
  const several = m.versions.length > 1;
  const tab = (value, label, extra = '') => `<button class="${S.tab === value ? 'on' : ''}" data-act="tab" data-v="${value}">${label}${extra}</button>`;
  const n = changedIn(g, m);
  const at = pane.scrollTop;
  pane.innerHTML = `<div class="pane-head"><div class="grow" style="min-width:0"><h2>${esc(m.name)}</h2><div class="pane-by">by ${esc(m.authors.join(', '))}</div></div>
      <button class="btn ghost sm icon" data-act="showfile" title="Show the mod’s file in its folder">${icon('folder', 15)}</button>
      <button class="btn ghost sm icon" data-act="remove" data-id="${m.id}" title="${inGame && !several ? 'It is in the game: it has to come out before it can be removed' : several ? `Remove version ${m.version} from your list` : 'Remove from your list'}">${icon('trash', 15)}</button></div>
    <div class="tabs">${tab('about', 'About')}${m.settings.length ? tab('settings', 'Settings', `<small>${m.settings.length}</small>${n ? `<i class="changed" title="${plural(n, 'setting')} changed"></i>` : ''}`) : ''}${tab('files', 'Files')}</div>
    ${S.tab === 'settings' ? paneSettings(g, m) : S.tab === 'files' ? paneFiles(g, m) : paneAbout(g, m)}`;
  pane.scrollTop = at;
}

// ---- a game: the bar under the page

function summary(g, d) {
  if (g.enabled.size === 0 && d.every(x => x.kind === 'off')) return 'Every mod comes out: Apply makes it the normal game again.';
  const word = { on: 'on', off: 'off', version: 'another version', settings: 'settings' };
  if (d.length <= 3) return d.map(x => `${x.m.name} ${word[x.kind]}`).join(' · ');
  const count = kind => d.filter(x => x.kind === kind).length;
  return [[count('on'), 'on'], [count('off'), 'off'], [count('version') + count('settings'), 'changed']].filter(x => x[0] > 0).map(x => `${x[0]} ${x[1]}`).join(' · ');
}
function renderBar() {
  const bar = $('#bar'), g = cur();
  let html = '', tone = '';
  if (S.page === 'mods') {
    const state = stateOf(g), d = diffs(g);
    const discard = d.length > 0 ? '<button class="btn ghost" data-act="discard" title="Puts your switches and settings back to what is in the game">Cancel</button>' : '';
    if (state === 'applying') html = `<div class="bar-in"><i class="spin"></i><b>Applying…</b><span class="bar-text" id="bar-step"></span></div><i class="bar-progress"></i>`;
    else if (state === 'blocked') {
      const p = problems(g), first = p[0];
      const fix = first.kind === 'missing' && modOf(g, first.need)
        ? `<button class="btn accent" data-act="fixreq">Switch on ${esc(nameOf(g, first.need))}</button>`
        : first.kind === 'stray' ? `<button class="btn accent" data-act="revertdlg">${icon('undo', 14)}Revert to the original game…</button>` : '';
      html = `<div class="bar-in">${icon('warn', 16, 'warnc')}<b>Can’t be applied yet</b><span class="bar-text" title="${esc(first.text)}">${esc(first.text)}${p.length > 1 ? ` And ${plural(p.length - 1, 'more thing')}.` : ''}</span>
        ${discard}<button class="btn" data-act="details">Show details</button>${fix}</div>`;
      tone = 'warn';
    } else if (state === 'pending') {
      html = `<div class="bar-in"><i class="bar-dot"></i><b>${plural(d.length, 'change')} not applied</b><span class="bar-text" title="${esc(summary(g, d))}">${esc(summary(g, d))}</span>
        ${discard}<button class="btn" data-act="applyplay" title="Applies, then starts the game">Apply and play</button><button class="btn accent" data-act="apply" style="min-width:88px">Apply</button></div>`;
    } else if (S.notice) {
      html = `<div class="bar-in">${icon('check', 16, 'okc')}<b>Applied</b><span class="bar-text" title="${esc(S.notice)}">${esc(S.notice)}</span><button class="btn ghost icon" data-act="notice-x" title="Close">${icon('x', 14)}</button></div>`;
    }
  }
  if (html) bar.innerHTML = html;      // while it slides away it keeps what it said
  bar.className = 'applybar' + (html ? ' show ' + tone : '');
  document.documentElement.style.setProperty('--bar-h', html ? '52px' : '0px');
}

function pageMods() {
  const g = cur();
  return `<div class="page">
    <div class="crumbs"><button class="btn ghost sm" data-act="go" data-page="library">${icon('back', 13)}Library</button></div>
    <section class="card hero">
      <div class="hero-bg" style="background-image:url('${bannerOf(g)}')"></div>
      <div class="hero-top">
        <img class="hero-art" src="${bannerOf(g)}" alt="">
        <div style="min-width:0"><div class="hero-title" id="hero-title"></div><div class="hero-meta" id="hero-meta"></div></div>
        <div class="hero-actions" id="hero-actions"></div>
      </div>
      <div class="hero-strip"><span id="hero-codes" style="display:contents"></span>
        <span class="fp-compare"><span id="fp-result"></span><input class="input" id="fp-paste" placeholder="Paste a friend’s code" value="${esc(S.fp)}" spellcheck="false"
          title="Either of their two fingerprints, or the text from their “Copy mod list”"${g.found ? '' : ' disabled'}></span>
        <div class="fp-hint" id="fp-hint" hidden></div></div>
    </section>
    <div class="split">
      <section class="card list" id="list">
        <div class="toolbar"><select class="select" id="filters" data-change="filter" title="Which mods the list shows" style="height:26px"></select><span class="grow"></span>
          <label class="search">${icon('search', 14)}<input class="input" id="q" placeholder="Search mods" value="${esc(S.q)}" style="height:26px"></label>
          <button class="btn sm" data-act="add" title="A .gdimod file. Dropping it on the window works too.">${icon('add', 13)}Add mod</button></div>
        <div class="thead" id="thead"></div>
        <div id="rows"></div>
      </section>
      <aside class="card pane" id="pane"></aside>
    </div></div>`;
}
/** Draws again what changes while the player works in the page; the search box and the code box stay as they are. */
function refreshMods() {
  const g = cur();
  if (S.page === 'mods' && $('#rows')) {
    if (!modOf(g, S.sel)) S.sel = g.mods[0]?.id ?? null;
    $('#hero-title').innerHTML = heroTitle(g);
    $('#hero-meta').innerHTML = heroMeta(g);
    $('#hero-actions').innerHTML = heroActions(g);
    $('#hero-codes').innerHTML = heroCodes(g);
    renderCompare();
    renderFilters(g);
    renderRows(g);
    renderPane(g);
  }
  renderBar();
  renderNav();
  renderStatus();
}

// ---- a plugin's page, Downloads, Settings: as they are today, at the new sizes

function pagePlugin() {
  const g = cur(), p = g.plugins[0];
  if (!p) return pageMods();
  return `<div class="page read">
    <div class="crumbs"><button class="btn ghost sm" data-act="game" data-game="${g.key}">${icon('back', 13)}${esc(g.name)}</button></div>
    <header class="page-head"><h1>${esc(p.page)}</h1></header>
    <div class="card" style="padding:16px"><b>${esc(p.name)} ${p.version}</b><p class="cap" style="margin-top:4px">${esc(p.desc)}</p>
      <p class="note" style="margin-top:12px">This page is drawn by the plugin itself and isn’t part of the draft. What the draft changes here: a back button to the game. Starting the game is the plugin’s own business, so there is no Play of the manager’s on this page.</p></div></div>`;
}
function pageDownloads() {
  const row = d => {
    const g = GAMES.find(x => x.key === d.game), has = modOf(g, d.id)?.version;
    const sub = d.state === 'ready' ? `${size(d.size)} · Downloaded, ready to install`
      : d.state === 'running' ? `${size(d.done)} of ${size(d.size)} · ${Math.round(d.done * 100 / d.size)}%` : `You have ${has} · ${size(d.size)}`;
    const acts = d.state === 'ready' ? `<button class="btn accent" data-act="install" data-id="${d.id}">Install</button><button class="btn icon" data-act="dl-drop" data-id="${d.id}" title="Throw this download away">${icon('x', 14)}</button>`
      : d.state === 'running' ? `<button class="btn icon" data-act="dl-cancel" data-id="${d.id}" title="Cancel">${icon('x', 14)}</button>`
        : `<button class="btn" data-act="download" data-id="${d.id}">${icon('down', 14)}Download</button>`;
    return `<div class="line"><div>${esc(d.name)} ${d.version}<small>${esc(g.name)} · ${sub}</small>${S.adv ? `<small class="mono dim">${esc(d.url)}</small>` : ''}</div><div class="acts">${acts}</div>
      ${d.state === 'running' ? `<div class="progress"><i style="width:${d.done * 100 / d.size}%"></i></div>` : ''}</div>`;
  };
  const section = (title, items, empty) => `<h2 class="sect">${title}</h2><div class="card lines">${items.length ? items.map(row).join('') : `<div class="empty" style="border:0">${empty}</div>`}</div>`;
  const running = DOWNLOADS.filter(d => d.state === 'running');
  return `<div class="page read">
    <header class="page-head"><h1>Downloads</h1>
      <button class="btn" data-act="checkupdates">${icon('refresh', 14)}Check for updates</button>
      <button class="btn" data-act="add">${icon('add', 14)}Add from file</button>
      <button class="btn" data-act="openfolder" data-what="downloads">${icon('folder', 14)}Open downloads folder</button></header>
    ${section('Newer versions', DOWNLOADS.filter(d => d.state === 'available'), 'Nothing newer than what you have.')}
    ${running.length ? section('In progress', running, '') : ''}
    ${section('Ready to install', DOWNLOADS.filter(d => d.state === 'ready'), 'Nothing waiting. Installed mods are on their game’s page.')}</div>`;
}
function pageSettings() {
  const row = (label, cap, control, mono = '') => `<div class="card setrow"><div>${label}<small>${cap}</small>${mono ? `<small class="mono dim">${esc(mono)}</small>` : ''}</div><div>${control}</div></div>`;
  const select = (act, options, value) => `<select class="select" data-change="${act}" style="width:190px">${options.map(([v, l]) => `<option value="${v}"${v === value ? ' selected' : ''}>${l}</option>`).join('')}</select>`;
  const dark = look().dark;
  const tint = TINTS.find(t => t[0] === S.tint);
  const dots = '<div class="dots">' + TINTS.map(t => `<button class="dotb ${t[0] === S.tint ? 'on' : ''}" data-act="tint" data-v="${t[0]}" title="${t[1]}"><i style="background:${dark ? t[3] : t[2]}"></i></button>`).join('') + '</div>';
  const plugins = GAMES.flatMap(g => g.plugins.map(p => row(`${esc(p.name)} ${p.version}`, `For ${esc(g.name)} · by ${p.by}. ${esc(p.desc)}`, `<button class="btn" data-act="noop" data-say="Removing a plugin asks first, as it does today.">${icon('trash', 14)}Remove</button>`)));
  return `<div class="page read">
    <header class="page-head"><h1>Settings</h1></header>
    <h2 class="sect" style="margin-top:0">General</h2>
    ${row('App theme', 'Match your system or pick one.', select('theme', [['system', 'Use system setting'], ['light', 'Light'], ['dark', 'Dark']], S.theme))}
    ${row('Colour', tint[0] === 'blue' ? 'Grey: plain grey surfaces, with a blue accent.' : `${tint[1]}: the accent, and a faint tint of it in the background.`, dots)}
    ${row('Text size', 'Only in this draft, to compare. 12 is what the draft is laid out for; the manager draws its body text at 14 today.', select('fs', [[12, '12 px (the draft)'], [13, '13 px'], [14, '14 px (today)']], S.fs))}
    ${row('Advanced details', 'Show file paths, build IDs, sizes and what Apply will change, across the app.', sw(S.adv, 'data-act="adv"'))}
    ${row('Check for updates on start', 'Looks for newer versions of your mods each time the manager opens.', sw(S.updates, 'data-act="optupdates"'))}
    <h2 class="sect">Plugins</h2>${plugins.join('')}
    <h2 class="sect">Folders</h2>
    ${row('Your mods', 'The mod files you have added are kept here. The games themselves are changed only by Apply.', `<button class="btn" data-act="openfolder" data-what="mods">${icon('folder', 14)}Open</button>`, '~/.local/share/gdimm/mods')}
    ${row('Downloads', 'Newer versions are saved here until you install them.', `<button class="btn" data-act="openfolder" data-what="downloads">${icon('folder', 14)}Open</button>`, '~/.local/share/gdimm/downloads')}
    <h2 class="sect">About</h2>
    ${row('Green Dragon Inn Mod Manager 0.5.0', 'Reads mod format gdimm-mod-1 and plugin format gdimm-plugin-1 · Linux x64', `<button class="btn" data-act="openfolder" data-what="manager">${icon('folder', 14)}Open the manager’s folder</button>`)}
  </div>`;
}

// ---- drawing a page, going from page to page

function look() {
  const dark = S.theme === 'dark' || (S.theme === 'system' && matchMedia('(prefers-color-scheme: dark)').matches);
  return { dark };
}
function hueOf(hex) {
  const [r, g, b] = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16) / 255);
  const max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min;
  if (d === 0) return 0;
  const h = max === r ? ((g - b) / d) % 6 : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return Math.round((h * 60 + 360) % 360);
}
function applyLook() {
  const root = document.documentElement, { dark } = look(), tint = TINTS.find(t => t[0] === S.tint) || TINTS[4];
  const accent = dark ? tint[3] : tint[2];
  root.dataset.theme = dark ? 'dark' : 'light';
  root.style.setProperty('--accent', accent);
  root.style.setProperty('--hue', hueOf(accent));
  root.style.setProperty('--tint', tint[4]);
  root.style.setProperty('--fs', S.fs + 'px');
}
function render() {
  closeMenu();
  const scroll = $('#scroll'), at = scroll.scrollTop, same = scroll.dataset.page === S.page + S.game;
  $('#host').innerHTML = { mods: pageMods, plugin: pagePlugin, downloads: pageDownloads, settings: pageSettings }[S.page]?.() ?? pageLibrary();
  scroll.dataset.page = S.page + S.game;
  scroll.scrollTop = same ? at : 0;      // a new page starts at its top
  refreshMods();
  const hash = '#' + S.page + (S.page === 'mods' || S.page === 'plugin' ? '/' + S.game.replace(':', '-') : '');
  if (location.hash !== hash) history.replaceState(null, '', hash);
}
function go(page) {
  S.page = page;
  if (page !== 'mods') S.notice = null;
  render();
}
function pickGame(key, page = 'mods') {
  if (key !== S.game) Object.assign(S, { game: key, sel: null, q: '', filter: 'all', fp: '', notice: null, tab: 'about', listening: null });
  go(page);
}

// ---- menus and the windows on top

let menuItems = null;
function closeMenu() {
  document.querySelector('.menu')?.remove();
  menuItems = null;
}
function openMenu(anchor, items) {
  closeMenu();
  menuItems = items;
  const el = document.createElement('div');
  el.className = 'menu';
  el.innerHTML = items.map((it, i) => it === '-' ? '<hr>'
    : `<button data-menu="${i}"${it.disabled ? ' disabled' : ''}>${it.icon ? icon(it.icon, 15) : '<span></span>'}<span>${esc(it.label)}</span>${it.check ? icon('check', 13) : '<span></span>'}</button>`).join('');
  document.body.append(el);
  const a = anchor.getBoundingClientRect(), m = el.getBoundingClientRect();
  el.style.left = Math.max(8, Math.min(a.right - m.width, innerWidth - m.width - 8)) + 'px';
  el.style.top = (a.bottom + 4 + m.height > innerHeight - 8 ? Math.max(8, a.top - m.height - 4) : a.bottom + 4) + 'px';
}
function gameMenu(g) {
  const onPage = S.page === 'mods' && g === cur();
  const items = [];
  if (g.found) items.push({ label: 'Open game folder', icon: 'folder', do: () => say(`Opens ${g.dir} in the file manager.`) });
  items.push({ label: 'Icon and banner…', icon: 'image', do: () => picturesDialog(g) });
  items.push({ label: g.found ? 'Change game folder…' : 'Select folder…', do: () => selectFolder(g) });
  if (g.found && g.platform === 'proton') items.push({ label: 'Change Wine prefix…', do: () => say('The folder picker opens here, for the folder with drive_c in it.') });
  if (g.found) {
    items.push('-');
    items.push({ label: 'Copy mod list', icon: 'copy', do: () => copyText(report(g), 'the list of mods in the game. A friend can paste it into their code box and sees what differs') });
    if (onPage) items.push({ label: 'Advanced details', icon: 'list', check: S.adv, do: () => setAdvanced(!S.adv) });
    items.push('-');
    items.push({ label: 'Switch all mods off', icon: 'off', disabled: g.enabled.size === 0, do: () => { pickGame(g.key); allOff(); } });
    if (g.steam) items.push({ label: 'Revert to the original game…', icon: 'undo', do: () => revertDialog(g) });
  }
  return items;
}

function openDialog({ title, body, foot, wide }) {
  const root = $('#modal');
  root.innerHTML = `<div class="backdrop" data-act="close-dialog"></div><div class="dialog ${wide ? 'wide' : ''}" role="dialog" aria-label="${esc(title)}">
    <header><h2>${esc(title)}</h2><button class="btn ghost sm icon" data-act="close-dialog" title="Close">${icon('x', 14)}</button></header>
    <div class="dialog-body">${body}</div><footer>${foot}</footer></div>`;
  root.hidden = false;
}
function closeDialog() {
  $('#modal').hidden = true;
  $('#modal').innerHTML = '';
}
/** What stands in the way, as one plain text for whoever helps: grouped by kind, easy to copy. */
function report(g) {
  const lines = [`${g.name}`, `Fingerprint (All Mods): ${fingerprint(g, false)}`, `Fingerprint (Multiplayer): ${fingerprint(g, true)}`, '', 'MODS IN THE GAME'];
  for (const id of g.base.enabled) lines.push(`  ${nameOf(g, id)}  ${g.base.versions[id]}  [${id}]`);
  if (g.base.enabled.length === 0) lines.push('  none: it is the normal game');
  return lines.join('\n');
}
function detailsText(g) {
  const out = [`${g.name}: can’t be applied yet`, ''];
  for (const p of problems(g)) {
    if (p.kind === 'missing') {
      out.push(`MISSING REQUIREMENT (${p.list.length})`, 'A mod that is switched on needs another one that is switched off.', '');
      for (const x of p.list) out.push(`  ${x.m.name} needs ${nameOf(g, x.need)}`);
      out.push('', 'WHAT YOU CAN DO', '  Switch the needed mod on, or switch off the mod that needs it.', '');
    } else {
      out.push(`FILES IN THE WAY (${g.stray.length})`, 'These are in the game’s folder and the manager didn’t put them there,', 'in places a mod of yours wants to write to. They usually come from an', 'install by hand or from another mod manager.', '');
      for (const f of g.stray) out.push('  ' + f);
      out.push('', 'WHAT YOU CAN DO', '  Revert to the original game: moves them into a folder next to the game’s,', '  then Steam checks the game’s own files. Nothing is deleted.', '');
    }
  }
  out.push(`Game folder   ${g.dir}`, `Build         ${g.build} · ${platformOf(g)}`, 'Manager       GDIMM 0.5.0');
  return out.join('\n');
}
function detailsDialog() {
  const g = cur(), stray = problems(g).some(p => p.kind === 'stray');
  openDialog({
    title: `Details: ${g.name}`, wide: true,
    body: `<textarea class="raw" id="raw" readonly spellcheck="false">${esc(detailsText(g))}</textarea>`,
    foot: `${stray ? `<button class="btn" data-act="revertdlg">${icon('undo', 14)}Revert to the original game…</button>` : ''}<span class="grow"></span>
      <button class="btn" data-act="copy" data-from="#raw" data-what="the details">${icon('copy', 14)}Copy</button><button class="btn accent" data-act="close-dialog">Close</button>`,
  });
}
function revertDialog(g) {
  const stray = g.stray ?? [];
  const mine = g.base.enabled.map(id => `  ${nameOf(g, id)} ${g.base.versions[id]}`);
  const text = stray.length + mine.length === 0
    ? 'Nothing in the game’s folder is from a mod.\nSteam can still check the game’s own files and repair them.'
    : [stray.length ? `NOT STEAM’S, NOT THE MANAGER’S (${stray.length})\n${stray.map(f => '  ' + f).join('\n')}\n` : '', mine.length ? `PUT THERE BY THE MANAGER (${plural(mine.length, 'mod')})\n${mine.join('\n')}\n` : '',
        `They are moved to:\n  ${g.dir} (before revert)`].filter(Boolean).join('\n');
  openDialog({
    title: `Revert to the original game: ${g.name}`, wide: true,
    body: `<p id="revert-words">Nothing is deleted: what isn’t Steam’s is moved into a folder next to the game’s. After that, Steam checks the game’s own files and repairs them.</p>
      <textarea class="raw" id="raw" readonly spellcheck="false" style="height:260px">${esc(text)}</textarea>`,
    foot: `<button class="btn" data-act="copy" data-from="#raw" data-what="the text">${icon('copy', 14)}Copy</button><span class="grow"></span>
      <button class="btn" data-act="close-dialog" id="revert-close">Cancel</button><button class="btn accent" data-act="revert" data-game="${g.key}" id="revert-go">${stray.length + mine.length ? 'Revert' : 'Let Steam check the files'}</button>`,
  });
}
async function revert(g) {
  $('#revert-go').disabled = $('#revert-close').disabled = true;
  $('#revert-words').textContent = 'Moving files…';
  await sleep(900);
  const moved = (g.stray?.length ?? 0) + g.base.enabled.length;
  g.stray = [];
  g.base = snapshot(g, []);
  $('#revert-words').textContent = 'Done.';
  $('#raw').value = `${plural(moved, 'file')} moved to:\n  ${g.dir} (before revert)\n\nIf the game works and you miss nothing, you can delete that folder.\n\nSteam is checking the game’s own files now; its Downloads page shows how far it is.\nWait until it has finished, then apply your mods.`;
  $('#revert-go').remove();
  $('#revert-close').disabled = false;
  $('#revert-close').textContent = 'Close';
  if (S.page === 'library') render(); else refreshMods();
}
function picturesDialog(g) {
  const banners = g.banners ?? ['banner'], icons = g.icons ?? ['icon'];
  openDialog({
    title: `Icon and banner: ${g.name}`, wide: true,
    body: `<div><b style="color:var(--text)">Banner</b></div><div class="picks">${banners.map(b => `<button class="pick ${g.banner === b ? 'on' : ''}" data-act="pickart" data-game="${g.key}" data-kind="banner" data-v="${b}"><img src="../art/${g.art}/${b}.jpg" alt=""></button>`).join('')}</div>
      <div><b style="color:var(--text)">Icon</b></div><div class="picks icons">${icons.map(i => `<button class="pick ${g.icon === i ? 'on' : ''}" data-act="pickart" data-game="${g.key}" data-kind="icon" data-v="${i}"><img src="../art/${g.art}/${i}.png" alt=""></button>`).join('')}</div>`,
    foot: `<button class="btn" data-act="noop" data-say="The file picker opens here, for a picture of your own.">${icon('add', 14)}Use a picture of your own…</button><span class="grow"></span><button class="btn accent" data-act="close-dialog">Done</button>`,
  });
}

// ---- what the buttons do

async function copyText(text, what) {
  try { await navigator.clipboard.writeText(text); }
  catch {
    const box = Object.assign(document.createElement('textarea'), { value: text });
    document.body.append(box);
    box.select();
    document.execCommand('copy');
    box.remove();
  }
  say(`Copied ${/^[0-9A-Z-]+$/.test(text) ? text + ', ' : ''}${what}.`);
}
function setAdvanced(on) {
  S.adv = on;
  keep();
  render();
}
function selectFolder(g) {
  // the draft has no folders to pick from: it pretends the game was found where it is expected
  const was = g.found;
  g.found = true;
  say(was ? 'The folder picker opens here.' : `Found ${g.name}. (The draft pretends you picked its folder.)`);
  if (S.page === 'library') render(); else refreshMods();
}
function toggle(g, id, on) {
  S.sel = id;
  S.notice = null;
  if (on) {
    // what the mod needs is switched on with it
    const also = [];
    const need = m => m.requires.forEach(r => {
      const other = modOf(g, r.id);
      if (!other || g.enabled.has(other.id)) return;
      g.enabled.add(other.id);
      also.push(other.name);
      need(other);
    });
    g.enabled.add(id);
    need(modOf(g, id));
    if (also.length > 0) say(`${modOf(g, id).name} needs ${also.join(' and ')}, so that is switched on too.`);
  } else g.enabled.delete(id);
}
function allOff() {
  const g = cur();
  if (g.enabled.size === 0) return;
  g.enabled.clear();
  S.notice = null;
  refreshMods();
  say('Every mod is switched off. Apply makes it the normal game again; Cancel puts the switches back.');
}
function discard() {
  const g = cur();
  g.enabled = new Set(g.base.enabled);
  for (const m of g.mods) {
    if (g.base.enabled.includes(m.id)) {
      g.settings[m.id] = { ...g.base.settings[m.id] };
      m.version = g.base.versions[m.id];
    }
  }
  refreshMods();
  say('Your switches and settings are back to what is in the game.');
}
async function apply(thenPlay) {
  const g = cur();
  if (stateOf(g) !== 'pending') return;
  const d = diffs(g), fresh = d.filter(x => x.kind === 'on').map(x => x.m);
  S.applying = true;
  S.notice = null;
  refreshMods();
  for (const x of d) {
    const step = (x.kind === 'off' ? 'Taking out ' : 'Putting in ') + x.m.name;
    const el = $('#bar-step');
    if (el) el.textContent = step;
    S.said = 'Applying…  ' + step;
    renderStatus();
    await sleep(Math.max(220, 1000 / d.length));
  }
  g.base = snapshot(g);
  S.applying = false;
  const n = g.base.enabled.length;
  const hints = fresh.filter(m => m.after).map(m => `${m.name}: ${m.after}`);
  S.notice = hints.length > 0 ? hints.join('  ·  ') : n === 0 ? `${g.name} is the normal game again.` : `${plural(n, 'mod')} in the game. The game matches your choices.`;
  const mine = S.notice;
  setTimeout(() => { if (S.notice === mine) { S.notice = null; renderBar(); } }, hints.length > 0 ? 12000 : 3500);
  refreshMods();
  say(n === 0 ? `${g.name} is the normal game again.` : `Applied ${plural(n, 'mod')} to ${g.name}.`);
  if (thenPlay) play(g);
}
function play(g) {
  say(`Asked Steam to start ${g.name}.`);
}
function setSetting(modId, setId, value) {
  const g = cur(), m = modOf(g, modId), s = m.settings.find(x => x.id === setId);
  if (s.type === 'integer') {
    value = Math.round(Number(value));
    if (!Number.isFinite(value)) value = s.default;
    if (s.min != null) value = Math.max(s.min, value);
    if (s.max != null) value = Math.min(s.max, value);
  }
  (g.settings[modId] ??= {})[setId] = value;
  refreshMods();
}
/** A mod that is in the game can't leave the list yet. The bin says so, and offers the step that is missing. */
function cantRemoveDialog(g, m) {
  const on = g.enabled.has(m.id), state = stateOf(g);
  const next = on ? `<button class="btn accent" data-act="offmod" data-id="${m.id}">Switch it off</button>`
    : state === 'pending' ? '<button class="btn accent" data-act="applyclose">Apply now</button>' : '';
  openDialog({
    title: `${m.name} can’t be removed yet`,
    body: `<p><b style="color:var(--text)">It is in the game right now.</b> A mod has to come out of the game before it leaves your list, so that nothing of it is left behind in the game’s folder.</p>
      <p>${on ? 'Switch it off, then apply. After that the bin removes it.' : state === 'pending' ? 'It is switched off already. Apply, and after that the bin removes it.' : 'It is switched off already, but that can’t be applied yet: the bar at the bottom says what is in the way.'}</p>`,
    foot: `<span class="grow"></span><button class="btn" data-act="close-dialog">Close</button>${next}`,
  });
}
function removeMod(id) {
  const g = cur(), m = modOf(g, id);
  if (g.base.enabled.includes(id) && m.versions.length === 1) { cantRemoveDialog(g, m); return; }
  if (m.versions.length > 1) {
    const gone = m.version;
    m.versions = m.versions.filter(v => v !== gone);
    m.version = m.versions[0];
    say(`${m.name} ${gone} was removed from your list. The other versions are still there.`);
  } else {
    g.mods = g.mods.filter(x => x !== m);
    g.enabled.delete(id);
    S.sel = null;
    say(`${m.name} was removed from your list.`);
  }
  refreshMods();
}
async function download(d) {
  d.state = 'running';
  d.done = 0;
  render();
  while (d.state === 'running' && d.done < d.size) {
    await sleep(140);
    d.done = Math.min(d.size, d.done + d.size / 12);
    if (S.page === 'downloads') render();
  }
  if (d.state !== 'running') return;
  d.state = 'ready';
  say(`${d.name} ${d.version} is here. Install it from Downloads.`);
  render();
}
function install(d) {
  const g = GAMES.find(x => x.key === d.game), m = modOf(g, d.id);
  m.versions = [d.version, ...m.versions];
  m.version = d.version;
  DOWNLOADS.splice(DOWNLOADS.indexOf(d), 1);
  S.sel = null;
  pickGame(g.key);
  S.sel = m.id;
  refreshMods();
  say(`${m.name} ${d.version} was added to your list.${g.enabled.has(m.id) ? ' Apply puts it in the game.' : ''}`);
}

const ACTIONS = {
  go: el => go(el.dataset.page),
  game: el => pickGame(el.dataset.game),
  play: el => play(GAMES.find(g => g.key === el.dataset.game)),
  selectfolder: el => selectFolder(GAMES.find(g => g.key === el.dataset.game)),
  more: el => openMenu(el, gameMenu(GAMES.find(g => g.key === el.dataset.game))),
  add: () => say('The file picker opens here. Dropping a .gdimod file on the window works too.'),
  rescan: () => say('Looked through your mods and Steam’s games again.'),
  adv: () => setAdvanced(!S.adv),
  optupdates: el => { S.updates = !S.updates; el.setAttribute('aria-checked', S.updates); },
  noop: el => say(el.dataset.say),
  openfolder: el => say(`Opens the ${el.dataset.what} folder in the file manager.`),
  checkupdates: () => say(DOWNLOADS.length ? `${plural(DOWNLOADS.length, 'newer version')} found.` : 'Nothing newer than what you have.'),
  copy: async el => {
    await copyText(el.dataset.from ? $(el.dataset.from).value : el.dataset.text, el.dataset.what);
    if (el.classList.contains('mini')) {
      el.innerHTML = icon('check', 13);
      el.classList.add('done');
      setTimeout(() => { el.innerHTML = icon('copy', 13); el.classList.remove('done'); }, 1500);
    }
  },
  select: el => {
    const g = cur();
    if (!modOf(g, el.dataset.id) || S.sel === el.dataset.id) return;
    S.sel = el.dataset.id;
    S.listening = null;
    renderRows(g);
    renderPane(g);
    $('#pane').scrollTop = 0;
  },
  toggle: el => {
    const on = el.getAttribute('aria-checked') !== 'true';
    el.setAttribute('aria-checked', on);      // the switch moves first, then the page follows
    toggle(cur(), el.dataset.id, on);
    setTimeout(refreshMods, 130);
  },
  tab: el => { S.tab = el.dataset.v; renderPane(cur()); },
  discard,
  apply: () => apply(false),
  applyplay: () => apply(true),
  'notice-x': () => { S.notice = null; renderBar(); },
  fixreq: () => {
    const g = cur();
    for (const x of problems(g).find(p => p.kind === 'missing')?.list ?? []) if (modOf(g, x.need)) g.enabled.add(x.need);
    refreshMods();
  },
  details: detailsDialog,
  revertdlg: () => revertDialog(cur()),
  revert: el => revert(GAMES.find(g => g.key === el.dataset.game)),
  'close-dialog': closeDialog,
  pickart: el => {
    const g = GAMES.find(x => x.key === el.dataset.game);
    g[el.dataset.kind] = el.dataset.v;
    picturesDialog(g);
    render();
  },
  setbool: el => setSetting(el.dataset.mod, el.dataset.set, el.getAttribute('aria-checked') !== 'true'),
  resetset: el => {
    cur().settings[el.dataset.mod] = {};
    refreshMods();
    say(`${modOf(cur(), el.dataset.mod).name}: every setting is back at its default.`);
  },
  key: el => { S.listening = el.dataset.mod + '/' + el.dataset.set; renderPane(cur()); },
  remove: el => removeMod(el.dataset.id),
  offmod: el => { closeDialog(); toggle(cur(), el.dataset.id, false); refreshMods(); },
  applyclose: () => { closeDialog(); apply(false); },
  opengame: el => say(`Opens ${el.dataset.dir} in the file manager.`),
  showfile: () => say('Opens the folder the mod’s file is kept in.'),
  doc: el => say(`“${el.dataset.title}” opens in the reader, as it does today. The reader isn’t part of this draft.`),
  download: el => download(DOWNLOADS.find(d => d.id === el.dataset.id)),
  'dl-cancel': el => { const d = DOWNLOADS.find(x => x.id === el.dataset.id); d.state = 'available'; d.done = 0; render(); },
  'dl-drop': el => { DOWNLOADS.splice(DOWNLOADS.findIndex(d => d.id === el.dataset.id), 1); render(); },
  install: el => install(DOWNLOADS.find(d => d.id === el.dataset.id)),
  tint: el => { S.tint = el.dataset.v; keep(); applyLook(); render(); },
  theme: el => { S.theme = el.dataset.v; keep(); applyLook(); render(); },
  fs: el => { S.fs = Number(el.dataset.v); keep(); applyLook(); render(); },
};
const CHANGES = {
  filter: el => { S.filter = el.value; renderRows(cur()); },
  setting: el => setSetting(el.dataset.mod, el.dataset.set, el.value),
  version: el => {
    const g = cur(), m = modOf(g, el.dataset.mod);
    m.version = el.value;
    refreshMods();
    say(`${m.name} ${m.version} is the version in use.${g.enabled.has(m.id) ? ' Apply puts it in the game.' : ''}`);
  },
  theme: el => { S.theme = el.value; keep(); applyLook(); render(); },
  fs: el => { S.fs = Number(el.value); keep(); applyLook(); render(); },
};

document.addEventListener('click', e => {
  const inMenu = e.target.closest('.menu button');
  if (inMenu) {
    const it = menuItems[Number(inMenu.dataset.menu)];
    closeMenu();
    it.do();
    return;
  }
  const el = e.target.closest('[data-act]');
  const hadMenu = !!menuItems;
  closeMenu();
  if (!el || el.disabled) return;
  if (el.dataset.act === 'more' && hadMenu) return;      // the same button again closes its menu
  ACTIONS[el.dataset.act]?.(el);
});
document.addEventListener('change', e => {
  const el = e.target.closest('[data-change]');
  if (el) CHANGES[el.dataset.change]?.(el);
});
document.addEventListener('input', e => {
  if (e.target.id === 'q') {
    S.q = e.target.value;
    renderRows(cur());
  } else if (e.target.id === 'fp-paste') {
    S.fp = e.target.value;
    renderCompare();
  }
});
document.addEventListener('keydown', e => {
  if (S.listening) {
    // a key setting waits for its key
    e.preventDefault();
    const [modId, setId] = S.listening.split('/');
    S.listening = null;
    if (e.key === 'Escape') { renderPane(cur()); return; }
    const name = e.key === ' ' ? 'Space' : e.key.length === 1 ? e.key.toUpperCase() : e.key;
    setSetting(modId, setId, name);
    return;
  }
  if (e.key === 'Escape') {
    if (menuItems) closeMenu();
    else if (!$('#modal').hidden) closeDialog();
    return;
  }
  // up and down walk the mod list, space switches the selected mod
  if (S.page !== 'mods' || !$('#modal').hidden || /^(INPUT|SELECT|TEXTAREA|BUTTON)$/.test(e.target.tagName)) return;
  const g = cur(), rows = filtered(g), at = rows.findIndex(m => m.id === S.sel);
  if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
    e.preventDefault();
    const next = rows[Math.max(0, Math.min(rows.length - 1, at + (e.key === 'ArrowDown' ? 1 : -1)))];
    if (!next) return;
    S.sel = next.id;
    renderRows(g);
    renderPane(g);
    document.querySelector('.row.sel')?.scrollIntoView({ block: 'nearest' });
  } else if (e.key === ' ' && at >= 0) {
    e.preventDefault();
    toggle(g, S.sel, !g.enabled.has(S.sel));
    refreshMods();
  }
});

// a file held over the window
let dragDepth = 0;
addEventListener('dragenter', e => { e.preventDefault(); dragDepth++; $('#dropzone').hidden = false; });
addEventListener('dragleave', () => { if (--dragDepth <= 0) { dragDepth = 0; $('#dropzone').hidden = true; } });
addEventListener('dragover', e => e.preventDefault());
addEventListener('drop', e => {
  e.preventDefault();
  dragDepth = 0;
  $('#dropzone').hidden = true;
  const name = e.dataTransfer?.files?.[0]?.name;
  say(name ? `The manager would add ${name} here, and show its game.` : 'A .gdimod file dropped here is added to your list.');
});
addEventListener('error', e => { $('#status-left').textContent = 'Draft script error: ' + e.message + ' (line ' + e.lineno + ')'; });
matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => { applyLook(); render(); });

// ---- start: the page named in the address, e.g. #mods/steam-111900

(function start() {
  const [page, game] = location.hash.slice(1).split('/');
  if (['library', 'mods', 'plugin', 'downloads', 'settings'].includes(page)) S.page = page;
  const named = game && GAMES.find(g => g.key.replace(':', '-') === game);
  if (named) S.game = named.key;
  applyLook();
  render();
  // ?do=a,b,c walks through steps, so a state of the draft can be linked to: toggle:<mod id>, sel:<mod id>, tab:<name>, click:<data-act>, adv, light
  const steps = new URLSearchParams(location.search).get('do');
  for (const step of steps ? steps.split(',') : []) {
    const [what, arg] = step.split(/:(.*)/);
    if (what === 'toggle') { toggle(cur(), arg, !cur().enabled.has(arg)); refreshMods(); }
    else if (what === 'sel') { S.sel = arg; refreshMods(); }
    else if (what === 'tab') { S.tab = arg; refreshMods(); }
    else if (what === 'adv') setAdvanced(true);
    else if (what === 'light' || what === 'dark') { S.theme = what; applyLook(); render(); }
    else if (what === 'fs') { S.fs = Number(arg); applyLook(); render(); }
    else if (what === 'click') document.querySelector(`[data-act="${arg}"]`)?.click();
  }
})();
