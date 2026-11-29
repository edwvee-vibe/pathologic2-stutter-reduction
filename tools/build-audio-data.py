"""Lists the game's streamed audio clips with the exact file offsets that patch.ps1 changes. Reads the game, writes nothing to it.

Pathologic 2 streams almost all of its sounds from disk (AudioClip load type "Streaming"), even half-second ones.
Stutter Reduction switches the chosen clips to "Compressed In Memory" (and loads their data in the background), so that
playing them does not open a stream each time. build.ps1 packs this list into the preloader patcher.

Usage: python tools/build-audio-data.py [--game "C:/.../Pathologic"]   (needs UnityPy: pip install UnityPy)
Output: data/streaming-clips.json
"""
import argparse
import json
import os
import struct
import sys

import UnityPy

LOAD_TYPES = {0: "DecompressOnLoad", 1: "CompressedInMemory", 2: "Streaming"}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", default=r"C:\Program Files (x86)\Steam\steamapps\common\Pathologic")
    ap.add_argument("--out", default=os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "data", "streaming-clips.json"))
    args = ap.parse_args()
    data_dir = os.path.join(args.game, "Pathologic_Data")
    if not os.path.isdir(data_dir):
        sys.exit("Game not found: " + data_dir)

    version = "?"
    for o in UnityPy.load(os.path.join(data_dir, "globalgamemanagers")).objects:
        if o.type.name == "PlayerSettings":
            version = o.read_typetree().get("bundleVersion", "?")
            break
    files = sorted(f for f in os.listdir(data_dir)
                   if (f.endswith(".assets") and not f.endswith(".resS")) or (f.startswith("level") and "." not in f))
    clips = []
    counts = {}
    for fn in files:
        path = os.path.join(data_dir, fn)
        try:
            env = UnityPy.load(path)
        except Exception as e:
            print("skip", fn, e)
            continue
        with open(path, "rb") as raw:
            for o in env.objects:
                if o.type.name != "AudioClip":
                    continue
                t = o.read_typetree()
                lt = t.get("m_LoadType")
                counts[lt] = counts.get(lt, 0) + 1
                if lt != 2:
                    continue
                # Layout (Unity 2022.3): m_Name (int32 length + UTF-8, aligned to 4), m_LoadType int32, m_Channels,
                # m_Frequency, m_BitsPerSample int32, m_Length float, m_IsTrackerFormat, m_Ambisonic (bytes, aligned),
                # m_SubsoundIndex int32, m_PreloadAudioData, m_LoadInBackground, m_Legacy3D (bytes, aligned), m_Resource...
                raw.seek(o.byte_start)
                head = raw.read(min(o.byte_size, 512))
                n = struct.unpack_from("<i", head, 0)[0]
                name_bytes = head[4:4 + n]
                lt_off = (4 + n + 3) & ~3
                lt_raw, ch, hz, bits = struct.unpack_from("<iiii", head, lt_off)
                length = struct.unpack_from("<f", head, lt_off + 16)[0]
                preload, background = head[lt_off + 28], head[lt_off + 29]
                # The bytes must agree with what UnityPy read; otherwise the layout is not what this script expects.
                if (name_bytes.decode("utf-8") != t["m_Name"] or lt_raw != lt or ch != t["m_Channels"] or hz != t["m_Frequency"]
                        or abs(length - t["m_Length"]) > 1e-4 or bool(preload) != t["m_PreloadAudioData"]
                        or bool(background) != t["m_LoadInBackground"]):
                    sys.exit(f"Unexpected layout in {fn}, path id {o.path_id} ({t['m_Name']}): not patching anything")
                clips.append({
                    "file": fn,
                    "pathId": o.path_id,
                    "name": t["m_Name"],
                    "nameOffset": o.byte_start,          # int32 name length, then the name
                    "loadTypeOffset": o.byte_start + lt_off,
                    "backgroundOffset": o.byte_start + lt_off + 29,
                    "background": int(background),
                    "preload": int(preload),
                    "seconds": round(float(length), 3),
                    "channels": ch,
                    "frequency": hz,
                    "bytes": int(t.get("m_Resource", {}).get("m_Size", 0)),
                })
    # The list must come from the original files: with Stutter Reduction on, most clips are already "in memory".
    if len(clips) < 1000:
        sys.exit(f"Only {len(clips)} streamed clips found: the game files look patched (Stutter Reduction on). Set "
                 "ShortSoundsInMemory = false and start the game once, or verify the game files in Steam, then run this again.")
    os.makedirs(os.path.dirname(args.out), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump({"gameVersion": version, "clips": clips}, f, indent=0)
    print("Load types:", {LOAD_TYPES.get(k, k): v for k, v in sorted(counts.items(), key=lambda kv: str(kv[0]))})
    short = [c for c in clips if c["seconds"] <= 60]
    print(f"Streamed clips: {len(clips)}, of them up to 60 s: {len(short)} "
          f"({sum(c['bytes'] for c in short) / 1048576:.0f} MB compressed)")
    print("Game version:", version, "- written:", args.out)


if __name__ == "__main__":
    main()
