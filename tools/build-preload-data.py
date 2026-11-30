"""Adds the "preload" section to data/streaming-clips.json: what the plugin loads at game start so that the sounds
decompressed on load are decompressed once, in the main menu, instead of in a game frame. Reads the game only.

The sounds decompressed on load ("decompress" in the data) live mostly in resources.assets. 204 of them can be loaded by
their own resource path; the others are reached through a resource that depends on them (a sound group, a quest blueprint,
a visual effect), found with the ResourceManager's dependency table in globalgamemanagers. The rest of the sounds
(sharedassets0, loaded with the game's first scene, and a few scene ones) are only kept loaded ("pinned") by name.

Usage: python tools/build-preload-data.py [--game "C:/.../Pathologic"]   (needs UnityPy, run after build-audio-data.py)
"""
import argparse
import collections
import json
import os
import sys

import UnityPy

SKIP = ("/marblenest/", "intro_blueprints")  # the Marble Nest mode and the intro: not the main game
NPC_FOLDERS = ("characters/typical/", "characters/animals/", "characters/plague/")


def rm_paths(rm):
    return {path for path, _ in rm["m_Container"]}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", default=r"C:\Program Files (x86)\Steam\steamapps\common\Pathologic")
    ap.add_argument("--data", default=os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "data", "streaming-clips.json"))
    args = ap.parse_args()
    with open(args.data, encoding="utf-8") as f:
        data = json.load(f)
    decompress = data.get("decompress") or []
    if not decompress:
        sys.exit("No 'decompress' list in the data: run build-audio-data.py first")

    env = UnityPy.load(os.path.join(args.game, "Pathologic_Data", "globalgamemanagers"))
    externals = [e.path.split("/")[-1] for e in env.assets[0].externals]
    rm = next(o.read_typetree() for o in env.objects if o.type.name == "ResourceManager")

    def key(p):
        fid = p["m_FileID"]
        return (externals[fid - 1] if fid > 0 else "globalgamemanagers", p["m_PathID"])

    container = {}
    for path, ptr in rm["m_Container"]:
        container.setdefault(key(ptr), []).append(path)
    owners = collections.defaultdict(set)  # object -> objects that depend on it
    for e in rm["m_DependentAssets"]:
        o = key(e["m_Object"])
        for d in e["m_Dependencies"]:
            owners[key(d)].add(o)

    paths = set()
    unreachable = 0
    for c in decompress:
        if c["file"] != "resources.assets":
            continue
        start = (c["file"], c["pathId"])
        found = None
        seen = {start}
        level = [start]
        while level and not found:
            if any(k in container for k in level):
                found = next(k for k in level if k in container)
                break
            nxt = []
            for k in level:
                for o in owners.get(k, ()):
                    if o not in seen:
                        seen.add(o)
                        nxt.append(o)
            level = nxt
        if not found:
            unreachable += 1
            continue
        path = sorted(container[found], key=len)[0]
        if not any(s in path for s in SKIP):
            paths.add(path)

    # Street NPCs (city people, children, soldiers, animals, the plague ones): the prefabs the game spawns in the streets,
    # "<...> Root" under characters/typical, and everything under animals and plague (birds, rats, bulls, the plague
    # cloud); not the key characters, cutscenes or Marble Nest.
    npc = sorted(p for p in rm_paths(rm) if not any(s in p for s in SKIP) and (
        (p.startswith("characters/typical/") and "root" in p.rsplit("/", 1)[-1]) or p.startswith(NPC_FOLDERS[1:])))
    data["preload"] = {
        "resources": sorted(paths),
        "pin": sorted({c["name"] for c in decompress}),
        "npc": npc,
    }
    with open(args.data, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=0)
    print(f"Preload: {len(paths)} resource paths for the sounds of resources.assets ({unreachable} not reachable); "
          f"{len(data['preload']['pin'])} sound names to keep loaded; {len(npc)} street NPC prefabs. Written: {args.data}")


if __name__ == "__main__":
    main()
