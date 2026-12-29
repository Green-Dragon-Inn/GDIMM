#!/usr/bin/env python3
"""Turns mods made for the SupCom 2 Mod Manager (.sc2mod, format sc2mm-1) into mod folders for GDIMM.

    convert-sc2mod.py --originals DIR [--art DIR] [--revision N] OUT_DIR FILE.sc2mod...

DIR holds the game's own, unmodded files the mods were made for: lua.scd, ui.scd, SupremeCommander2.exe, under any
name (the old manager's SC2ModManager_backup folder will do, with its ".original" names). They are only read, to turn
the MD5 an old package names into the SHA-256 GDIMM checks. Each mod becomes OUT_DIR/<id>/ with mod.json and its files;
`gdimm-cli pack` makes the .gdimod from it.

--art DIR has the game's icon.png and banner.jpg, and others that a few mods bring instead (see ART), so that players
have some to choose from. --revision N adds a fourth number to the version, for the same mod packed again: 1.2.1 becomes
1.2.1.N, which is newer than 1.2.1 and older than the author's next one.

What maps onto what:
  scd.<archive>.replace      an "archive" step; each entry becomes its own file, still compressed as it was
  lua.scd, bp.scd, ...       a "derive" step for the .enc stamp, which the plugin supcom2.support makes
  archives                   "copy" steps with mode "new"
  exe.patches                one "patch" step
  settings                   the same settings; an "archive" step writes them into zz_sc2mm_settings_<id>.scd, where the
                             mods already look for them (GDIMM writes that file always, the old manager only when a value
                             wasn't its default: the mod reads the same values either way)
Not carried over: exe patch groups (a patch step is all or nothing anyway), "tested" results, settings_note.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import sys
import zipfile

GAME = {"steam_appid": 40100, "name": "Supreme Commander 2", "probe": ["bin/SupremeCommander2.exe"]}
ART = {      # mods with other pictures than icon.png and banner.jpg
    "supcom2.coop_campaign": {"icon": "icon-robot.png", "banner": "banner-robot.jpg"},
    "supcom2.sixteen_players": {"banner": "banner-title.jpg"},
}
STAMPED = {"lua.scd", "bp.scd", "uncompiled_lua.scd"}      # the archives the game checks against their .enc
PLUGIN = "supcom2.support"
ID_PREFIX = "supcom2."


def digest(path, kind):
    h = hashlib.new(kind)
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def new_id(old):
    return ID_PREFIX + old.lower()


def safe_name(entry, used):
    base = re.sub(r"[^A-Za-z0-9._-]", "_", entry.replace("\\", "/").split("/")[-1]) or "entry"
    name, n = base, 2
    while name.lower() in used:
        name, n = "%s-%d" % (base, n), n + 1
    used.add(name.lower())
    return name


def convert(package, out_dir, sha_of_md5, art=None, revision=None):
    z = zipfile.ZipFile(package)
    manifest_name = next(n for n in z.namelist() if n.split("/")[-1] == "sc2mod.json")
    prefix = manifest_name[:-len("sc2mod.json")]
    m = json.loads(z.read(manifest_name).decode("utf-8-sig"))
    if m.get("format") != "sc2mm-1":
        raise SystemExit("%s: format %r is not sc2mm-1" % (package, m.get("format")))
    old_id = m["id"]
    folder = os.path.join(out_dir, old_id.lower())
    ledger, known = os.path.join(folder, ".gdimm-releases.json"), None      # what was released as which version: kept
    if os.path.isfile(ledger):
        with open(ledger, "rb") as f:
            known = f.read()
    if os.path.isdir(folder):
        shutil.rmtree(folder)
    os.makedirs(folder)
    if known is not None:
        with open(ledger, "wb") as f:
            f.write(known)

    def expect(md5s, what):
        md5s = [x.lower() for x in ([md5s] if isinstance(md5s, str) else md5s or []) if x]
        missing = [x for x in md5s if x not in sha_of_md5]
        if missing:
            raise SystemExit("%s: the original %s (md5 %s) is not in the originals folder, so its check can't be carried over"
                             % (old_id, what, ", ".join(missing)))
        return [sha_of_md5[x] for x in md5s]

    def put(rel, data):
        path = os.path.join(folder, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(data)

    install = []
    for scd, spec in (m.get("scd") or {}).items():
        used = set()
        replace = []
        for r in spec.get("replace") or []:
            blob = z.read(prefix + r["file"])
            data = blob[r["offset"]:r["offset"] + r["length"]]
            if len(data) != r["csize"]:
                raise SystemExit("%s: %s is shorter than the package says" % (old_id, r["name"]))
            rel = "entries/%s/%s.deflate" % (scd, safe_name(r["name"], used))
            put(rel, data)
            entry = {"entry": r["name"], "from": rel, "packed": "deflate"}
            if r.get("base_crc"):
                entry["only_if_crc"] = r["base_crc"].lower().rjust(8, "0")
            if r.get("overrides"):
                entry["overrides"] = [new_id(o) for o in r["overrides"]]
            replace.append(entry)
        step = {"op": "archive", "file": "{game}/gamedata/" + scd}
        if scd.lower() in STAMPED:
            step["expect"] = expect(spec.get("stock_md5"), scd)
        step["replace"] = replace
        install.append(step)
        if scd.lower() in STAMPED:
            install.append({"op": "derive", "file": "{game}/gamedata/%s.enc" % scd, "from": "{game}/gamedata/" + scd, "with": PLUGIN + "/enc"})

    for a in m.get("archives") or []:
        data = z.read(prefix + a["file"])
        if a.get("md5") and hashlib.md5(data).hexdigest() != a["md5"].lower():
            raise SystemExit("%s: %s is not the file the package says it is" % (old_id, a["name"]))
        put("archives/" + a["name"], data)
        install.append({"op": "copy", "from": "archives/" + a["name"], "to": "{game}/gamedata/" + a["name"], "mode": "new"})

    exe = m.get("exe") or {}
    if exe.get("patches"):
        install.append({
            "op": "patch", "file": "{game}/bin/SupremeCommander2.exe", "expect": expect(exe.get("stock_md5"), "SupremeCommander2.exe"),
            "bytes": [{"offset": p["offset"], "old": p["old"], "new": p["new"], "name": p.get("name") or p.get("id")} for p in exe["patches"]]})

    settings = []
    lines = ["-- Written by GDIMM for %s. Change these in the manager, not here." % m["name"]]
    for s in m.get("settings") or []:
        d = {"id": s["id"], "label": s["label"], "type": s["type"]}
        if s["type"] == "integer":
            d.update(default=s["default"], min=s["min"], max=s["max"])
            lines.append("%s = {setting.%s}" % (s["id"], s["id"]))
        elif s["type"] == "boolean":
            d.update({"default": bool(s["default"]), "true": "true", "false": "false"})
            lines.append("%s = {setting.%s}" % (s["id"], s["id"]))
        elif s["type"] == "choice":
            d.update(default=s["default"], choices=[{"value": c["value"], "label": c["label"]} for c in s["choices"]])
            lines.append("%s = '{setting.%s}'" % (s["id"], s["id"]))
        else:
            raise SystemExit("%s: a setting of type %r is not known" % (old_id, s["type"]))
        if s.get("note"):
            d["note"] = s["note"]
        settings.append(d)
    if settings:
        install.append({
            "op": "archive", "file": "{game}/gamedata/zz_sc2mm_settings_%s.scd" % old_id.lower(), "create": True,
            "add": [{"entry": "lua/sc2mm_settings/%s.lua" % old_id.lower(), "text": "\n".join(lines) + "\n"}]})

    mod = {
        "format": "gdimm-1",
        "id": new_id(old_id),
        "name": m["name"],
        "version": m["version"] if revision is None else ".".join((m["version"].split(".") + ["0", "0"])[:3] + [str(revision)]),
        "authors": [m["author"]] if m.get("author") else [],
        "description": m.get("description") or "",
        "game": dict(GAME),
        "multiplayer": "everyone" if m.get("multiplayer") == "sim" else "local",
        "min_manager": "0.3",
    }
    if art:
        for kind, usual in (("icon", "icon.png"), ("banner", "banner.jpg")):
            to = "art/" + usual
            os.makedirs(os.path.join(folder, "art"), exist_ok=True)
            shutil.copyfile(os.path.join(art, ART.get(mod["id"], {}).get(kind, usual)), os.path.join(folder, to))
            mod["game"][kind] = to
    if m.get("changes"):
        mod["changes"] = m["changes"]
    if settings:
        mod["settings"] = settings
    mod["install"] = install
    with open(os.path.join(folder, "mod.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(mod, f, indent=2, ensure_ascii=False)
        f.write("\n")
    return folder, mod


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--originals", required=True, help="folder with the game's own lua.scd, ui.scd and SupremeCommander2.exe (only read)")
    ap.add_argument("--art", help="folder with pictures of the game to pack along")
    ap.add_argument("--revision", type=int, help="the fourth number of the version")
    ap.add_argument("out_dir")
    ap.add_argument("packages", nargs="+")
    args = ap.parse_args()
    sha_of_md5 = {}
    for name in sorted(os.listdir(args.originals)):
        path = os.path.join(args.originals, name)
        if os.path.isfile(path) and os.path.getsize(path) > 1024:
            sha_of_md5[digest(path, "md5")] = digest(path, "sha256")
    for package in args.packages:
        folder, mod = convert(package, args.out_dir, sha_of_md5, args.art, args.revision)
        print("%-34s %-8s -> %s" % (mod["id"], mod["version"], folder))


if __name__ == "__main__":
    sys.exit(main())
