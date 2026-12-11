"""Diff the engine's room saves (cairn-sim seek --all start files) with the game's (gsave-*-roomentry-START.json).
usage: savediff.py ENGINE_DIR GAME_DIR [--floor N] [--all-fields] [--ignore k1,k2]"""
import json, sys, glob, os, re

IGNORE_DEFAULT = {"save_time", "start_time", "run_time", "win_time", "platform_type", "cairn_player_combat",
                  "schema_version", "build_id"}

def flat(v, p, out):
    if isinstance(v, dict):
        for k, x in v.items():
            flat(x, f"{p}.{k}" if p else k, out)
    elif isinstance(v, list):
        # lists of {"name":..} props: key by name
        if v and all(isinstance(x, dict) and "name" in x and len(x) <= 3 for x in v):
            for x in v:
                flat({k: y for k, y in x.items() if k != "name"}, f"{p}[{x['name']}]", out)
        else:
            out[f"{p}#len"] = len(v)
            for i, x in enumerate(v):
                flat(x, f"{p}[{i}]", out)
    else:
        out[p] = v

def main():
    a = sys.argv[1:]
    edir, gdir = a[0], a[1]
    only = int(a[a.index("--floor") + 1]) if "--floor" in a else None
    ign = set(IGNORE_DEFAULT)
    if "--ignore" in a:
        ign |= set(a[a.index("--ignore") + 1].split(","))
    games = {}
    for f in glob.glob(os.path.join(gdir, "gsave-*-roomentry-*.json")):
        games[int(re.search(r"-(\d+)\.json$", f).group(1))] = f
    rows = []
    for f in sorted(glob.glob(os.path.join(edir, "*.cairnstart.json")), key=lambda f: int(re.search(r"floor(\d+)", f).group(1))):
        floor = int(re.search(r"floor(\d+)", f).group(1))
        if only is not None and floor != only:
            continue
        st = json.load(open(f, encoding="utf-8"))
        rec = st.get("resume_record") or st.get("record")
        save = st.get("save")
        if isinstance(save, str):
            save = json.loads(save)
        g = games.get(rec) or next((games[r] for r in sorted(games, key=lambda r: abs(r - rec)) if abs(r - rec) <= 3), None)
        if g is None:
            rows.append((floor, rec, ["no game save at this record"]))
            continue
        gs = json.load(open(g, encoding="utf-8"))
        for d in (save, gs):
            if "--keep-order" not in a and isinstance(d.get("events_seen"), list):
                d["events_seen"] = sorted(d["events_seen"])
        fe, fg = {}, {}
        flat({k: v for k, v in save.items() if k not in ign}, "", fe)
        flat({k: v for k, v in gs.items() if k not in ign}, "", fg)
        diffs = []
        noise = re.compile(r"saved_map|map_point_history|unlock_state|map_drawings|visited_map_coords|relic_id_lists\.(ancient|event)|extra_fields|discovered_|epochs|^acts\[\d+\]\.(rooms|saved_map)")
        for k in sorted(set(fe) | set(fg)):
            if noise.search(k) and "--all-fields" not in a:
                continue
            ev, gv = fe.get(k, "<absent>"), fg.get(k, "<absent>")
            if {ev, gv} <= {0, "<absent>"} or ({ev, gv} == {"<absent>", False}):
                continue
            if isinstance(ev, float) or isinstance(gv, float):
                if isinstance(ev, (int, float)) and isinstance(gv, (int, float)) and abs(ev - gv) < 1e-5:
                    continue
            if ev != gv:
                diffs.append(f"{k}: engine={fe.get(k, '<absent>')!r} game={fg.get(k, '<absent>')!r}")
        rows.append((floor, rec, diffs))
    n = sum(1 for r in rows if r[2])
    print(f"{n} of {len(rows)} engine saves differ")
    for floor, rec, diffs in rows:
        print(f"floor {floor} @{rec}: {'OK' if not diffs else str(len(diffs)) + ' differ'}")
        for d in diffs[: (10**6 if only is not None or '--all-fields' in a else 12)]:
            print("   ", d)

main()
