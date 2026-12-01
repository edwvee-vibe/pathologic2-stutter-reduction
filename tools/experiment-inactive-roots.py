"""Experiment: make the bulk of one district scene load switched off, so the mod can switch it on a bit per frame.

Writes 0 to m_IsActive of chosen GameObjects in the scene's level file (pieces of at most --unit objects of the big
visual roots), and writes the list the plugin reads (gradual-activation.txt: scene name, path of each piece as
root name + child indices). Without --apply it only shows what it would do. --restore puts the backup back.

  python experiment-inactive-roots.py --apply      (game closed)
  python experiment-inactive-roots.py --restore
"""
import argparse, os, shutil, struct, sys
import UnityPy

GAME = r"C:\Program Files (x86)\Steam\steamapps\common\Pathologic"
DATA = os.path.join(GAME, "Pathologic_Data")
LEVEL = "level683"  # Serdechnik_Region (build index 683)
SCENE = "Serdechnik_Region"
ROOTS = ["Building", "Trees", "POI", "Streetlights", "Puddles", "Roads", "Fences", "Embankment", "Dead_Leaves"]
BACKUP = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "backups", "experiment-inactive-roots")
LIST = os.path.join(GAME, "BepInEx", "plugins", "pathologic2-stutter-reduction", "gradual-activation.txt")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--apply", action="store_true")
    ap.add_argument("--restore", action="store_true")
    ap.add_argument("--unit", type=int, default=100)
    a = ap.parse_args()
    path = os.path.join(DATA, LEVEL)
    bak = os.path.join(BACKUP, LEVEL)
    if a.restore:
        if not os.path.exists(bak):
            sys.exit("no backup")
        shutil.copyfile(bak, path)
        if os.path.exists(LIST):
            os.remove(LIST)
        print("restored", path)
        return

    env = UnityPy.load(path)
    objs = {o.path_id: o for o in env.objects}
    children, go_of_tr, roots = {}, {}, []
    for o in env.objects:
        if o.type.name in ("Transform", "RectTransform"):
            t = o.read_typetree()
            go_of_tr[o.path_id] = t["m_GameObject"]["m_PathID"]
            children[o.path_id] = [c["m_PathID"] for c in t["m_Children"]]
            if t["m_Father"]["m_PathID"] == 0:
                roots.append(o.path_id)
    size = {}

    def count(tr):
        n = 1 + sum(count(c) for c in children.get(tr, []))
        size[tr] = n
        return n

    for r in roots:
        count(r)
    units = []  # (transform path id, path string)

    def pick(tr, p):
        if size[tr] <= a.unit or not children.get(tr):
            units.append((tr, p))
            return
        for i, c in enumerate(children[tr]):
            pick(c, p + "/" + str(i))

    for r in roots:
        name = objs[go_of_tr[r]].read_typetree()["m_Name"]
        if name in ROOTS:
            pick(r, name)
    patches, total = [], 0
    data = open(path, "rb").read()
    for tr, p in units:
        g = objs[go_of_tr[tr]]
        raw = g.get_raw_data()
        ncomp = struct.unpack_from("<i", raw, 0)[0]
        off = 4 + 12 * ncomp + 4  # components (PPtr 12 bytes each), m_Layer
        nlen = struct.unpack_from("<i", raw, off)[0]
        off += 4 + nlen
        off += (-off) % 4
        off += 2  # m_Tag (UInt16)
        tt = g.read_typetree()
        if raw[off] != (1 if tt["m_IsActive"] else 0):
            sys.exit(f"layout check failed at {p}")
        if not tt["m_IsActive"]:
            continue  # off in the game too: leave it off, do not switch it on later
        if data[g.byte_start:g.byte_start + len(raw)] != raw:
            sys.exit(f"object bytes not found at byte_start for {p}")
        absolute = g.byte_start + off
        if data[absolute] != 1:
            sys.exit(f"file check failed at {p}")
        patches.append((absolute, p))
        total += size[tr]
    print(f"{SCENE}: {len(patches)} pieces, {total} objects of {sum(size[r] for r in roots)}")
    if not a.apply:
        return
    os.makedirs(BACKUP, exist_ok=True)
    if not os.path.exists(bak):
        shutil.copyfile(path, bak)
    buf = bytearray(data)
    for absolute, _ in patches:
        buf[absolute] = 0
    open(path, "wb").write(bytes(buf))
    with open(LIST, "w", encoding="utf-8") as f:
        for _, p in patches:
            f.write(SCENE + "\t" + p + "\n")
    print("patched", path, "; list", LIST)


if __name__ == "__main__":
    main()
