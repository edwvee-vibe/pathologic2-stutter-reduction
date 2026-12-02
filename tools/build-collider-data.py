"""Finds the mirrored mesh colliders that Unity cooks again each time their scene appears, and writes the data the
preloader patcher and the plugin use (data/mirrored-colliders.tsv). Only reads the game.

A MeshCollider under a negative scale (here the locomotive and the car coupled to it at the military base by the railway station,
parent scale (-1, 1, 1)) cannot use baked collision data: Unity cooks a mirrored copy when the collider is created, each
time the scene loads (98 + 11 ms for the convex hull of a 40,000-vertex mesh). The patcher switches such a collider off in
the scene file (m_Enabled = 0); the plugin then adds an equivalent collider without the mirroring.

Picks MeshColliders that are enabled in the original file, convex, under a negative scale and on a mesh of at least
--min-vertices vertices. For each: scene, level file, absolute offset of m_Enabled, the 40 bytes before it (checked by the
patcher before writing) and the object path (root / child / ...), which the plugin uses to find it.

  python build-collider-data.py [--game <dir>] [--out ../data/mirrored-colliders.tsv]
"""
import argparse, os, struct, sys
import UnityPy

SCENES = ["Military_Base", "Military_Base_Army_Leave"]
ENABLED_AT = 40  # GameObject PPtr 12, Material PPtr 12, include/exclude layers 4+4, priority 4, IsTrigger, ProvidesContacts, align


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", default=r"C:\Program Files (x86)\Steam\steamapps\common\Pathologic")
    ap.add_argument("--out", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "data", "mirrored-colliders.tsv"))
    ap.add_argument("--min-vertices", type=int, default=5000)
    a = ap.parse_args()
    data = os.path.join(a.game, "Pathologic_Data")
    ggm = UnityPy.load(os.path.join(data, "globalgamemanagers"))
    scenes = [o.read().scenes for o in ggm.objects if o.type.name == "BuildSettings"][0]
    version = [o.read_typetree()["bundleVersion"] for o in ggm.objects if o.type.name == "PlayerSettings"][0]
    lines = []
    for name in SCENES:
        idx = [i for i, s in enumerate(scenes) if s.endswith("/" + name + ".unity")]
        if len(idx) != 1:
            sys.exit(f"scene {name}: {len(idx)} matches in BuildSettings")
        level = f"level{idx[0]}"
        path = os.path.join(data, level)
        env = UnityPy.load(path)
        f = list(env.files.values())[0]
        objs = {o.path_id: o for o in env.objects}
        trs, tr_of_go = {}, {}
        for o in env.objects:
            if o.type.name == "Transform":
                t = o.read_typetree()
                trs[o.path_id] = t
                tr_of_go[t["m_GameObject"]["m_PathID"]] = o.path_id
        names = {}

        def go_name(go):
            if go not in names:
                names[go] = objs[go].read_typetree()["m_Name"]
            return names[go]

        def obj_path(tr):
            parts = []
            while tr:
                parts.append(go_name(trs[tr]["m_GameObject"]["m_PathID"]))
                tr = trs[tr]["m_Father"]["m_PathID"]
            return "/".join(reversed(parts))

        for o in env.objects:
            if o.type.name != "MeshCollider":
                continue
            t = o.read_typetree()
            if not t["m_Enabled"] or not t["m_Convex"]:
                continue
            tr = tr_of_go[t["m_GameObject"]["m_PathID"]]
            neg, cur = False, tr
            while cur:
                s = trs[cur]["m_LocalScale"]
                if s["x"] * s["y"] * s["z"] < 0:
                    neg = not neg
                cur = trs[cur]["m_Father"]["m_PathID"]
            if not neg:
                continue
            m = t["m_Mesh"]
            ext = f.externals[m["m_FileID"] - 1].path
            raw = o.get_raw_data()
            # The layout check: m_Enabled, m_Convex and m_CookingOptions where the typetree says they are.
            if raw[ENABLED_AT] != 1 or raw[ENABLED_AT + 4] != 1 or struct.unpack_from("<i", raw, ENABLED_AT + 8)[0] != t["m_CookingOptions"]:
                sys.exit(f"{name}: unexpected MeshCollider layout at {obj_path(tr)}")
            with open(path, "rb") as fh:
                fh.seek(o.byte_start)
                if fh.read(len(raw)) != raw:
                    sys.exit(f"{name}: object bytes in the file differ from UnityPy's raw data")
            lines.append((name, level, o.byte_start + ENABLED_AT, raw[:ENABLED_AT].hex(), obj_path(tr), ext, m["m_PathID"]))
    big, envs = [], {}
    for row in lines:
        ext, pid = row[5], row[6]
        if ext not in envs:
            envs[ext] = list(UnityPy.load(os.path.join(data, ext)).files.values())[0]
        fobj = envs[ext].objects[pid].read_typetree()
        verts = fobj["m_VertexData"]["m_VertexCount"]
        if verts >= a.min_vertices:
            big.append(row + (fobj["m_Name"], verts))
    with open(a.out, "w", encoding="utf-8", newline="\n") as out:
        out.write(f"P2SR-COLLIDERS 1\t{version}\n")
        for name, level, off, check, p, ext, pid, mesh_name, verts in big:
            out.write(f"{name}\t{level}\t{off}\t{check}\t{p}\n")
            print(f"{name} {level} @{off}: {p} (mesh {mesh_name}, {verts} vertices)")
    print(f"{len(big)} colliders -> {os.path.abspath(a.out)} (game {version})")


if __name__ == "__main__":
    main()
