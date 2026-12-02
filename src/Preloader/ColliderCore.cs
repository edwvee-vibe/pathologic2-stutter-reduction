// Mirrored colliders: the core, with no BepInEx or Unity types, so install.ps1 can call it from PowerShell.
//
// A MeshCollider under a negative scale cannot use baked collision data: Unity cooks a mirrored copy of the mesh each time
// the collider is created. At the military base by the railway station the locomotive and the car coupled to it ("Coal-car"
// in the files) are mirrored (parent scale -1, 1, 1), and their convex colliders on 40,000- and 14,000-vertex meshes made the frame in which the base
// appears 98 + 11 ms longer, every time. This switches those colliders off in the scene files (m_Enabled = 0, one byte
// each); the plugin adds an equivalent collider without the mirroring, prepared on a background thread. Off writes the
// original byte (1) back.
//
// The data resource (data/mirrored-colliders.tsv, from tools/build-collider-data.py) lists, per collider: scene, level
// file, offset of m_Enabled, the 40 bytes before it (its GameObject reference and settings) and the object path. Before
// anything is written, the 40 bytes of every listed collider are compared with the files, so a game update leads to
// "unknown, nothing changed" instead of writes to the wrong place.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Pathologic2StutterReduction
{
    public sealed class MirroredCollider
    {
        public string Scene, File, Path;
        public long EnabledOffset;
        public byte[] Before;
    }

    public sealed class ColliderResult
    {
        public string State = "unknown"; // "replaced", "original", "partly", "unknown", "in use"
        public int SwitchedOff, Original, Changed;
        public override string ToString()
        {
            return State + " (" + SwitchedOff + " switched off in the scene files, " + Original + " as in the game, " + Changed + " changed now)";
        }
    }

    public static class ColliderCore
    {
        public const string ResourceName = "colliders.data";
        static List<MirroredCollider> list;
        static string gameVersion;

        public static string GameVersion { get { Load(); return gameVersion; } }

        public static List<MirroredCollider> Colliders { get { Load(); return list; } }

        // Format (UTF-8 text): "P2SR-COLLIDERS 1\t<game version>", then per collider:
        // scene \t level file \t m_Enabled offset \t hex of the 40 bytes before it \t object path
        static void Load()
        {
            if (list != null) return;
            Stream res = typeof(ColliderCore).Assembly.GetManifestResourceStream(ResourceName);
            if (res == null) throw new InvalidDataException("resource " + ResourceName + " is missing");
            var l = new List<MirroredCollider>();
            using (var r = new StreamReader(res, Encoding.UTF8))
            {
                string[] head = (r.ReadLine() ?? "").Split('\t');
                if (head.Length < 2 || head[0] != "P2SR-COLLIDERS 1") throw new InvalidDataException("unknown collider data format");
                gameVersion = head[1];
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    string[] p = line.Split(new[] { '\t' }, 5);
                    l.Add(new MirroredCollider
                    {
                        Scene = p[0],
                        File = p[1],
                        EnabledOffset = long.Parse(p[2]),
                        Before = Hex(p[3]),
                        Path = p[4]
                    });
                }
            }
            list = l;
        }

        /// <summary>
        /// replace = true: the listed colliders switched off in the scene files (the plugin adds unmirrored ones);
        /// false: the original bytes. dataDir is Pathologic_Data. Writes only after every listed collider matched.
        /// </summary>
        public static ColliderResult Run(string dataDir, bool replace, Action<string> info, Action<string> warn)
        {
            Load();
            var result = new ColliderResult();
            var streams = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (MirroredCollider c in list)
                {
                    if (streams.ContainsKey(c.File)) continue;
                    string path = System.IO.Path.Combine(dataDir, c.File);
                    if (!System.IO.File.Exists(path))
                    {
                        warn("missing game file " + path + "; colliders not changed");
                        return result;
                    }
                    FileStream fs = Open(path);
                    if (fs == null)
                    {
                        warn("cannot open " + path + " for writing (in use by the game?); colliders not changed");
                        result.State = "in use";
                        return result;
                    }
                    streams[c.File] = fs;
                }
                foreach (MirroredCollider c in list)
                {
                    FileStream fs = streams[c.File];
                    byte[] actual = new byte[c.Before.Length + 1];
                    fs.Position = c.EnabledOffset - c.Before.Length;
                    int read = 0;
                    while (read < actual.Length)
                    {
                        int n = fs.Read(actual, read, actual.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    bool same = read == actual.Length && (actual[c.Before.Length] == 0 || actual[c.Before.Length] == 1);
                    for (int i = 0; same && i < c.Before.Length; i++) same = actual[i] == c.Before[i];
                    if (!same)
                    {
                        warn("collider " + c.Path + " in " + c.File + " does not match (different game version? the data is for " +
                             gameVersion + "); colliders not changed");
                        return result;
                    }
                    if (actual[c.Before.Length] == 0) result.SwitchedOff++; else result.Original++;
                }
                byte wanted = replace ? (byte)0 : (byte)1;
                foreach (MirroredCollider c in list)
                {
                    FileStream fs = streams[c.File];
                    fs.Position = c.EnabledOffset;
                    if (fs.ReadByte() == wanted) continue;
                    fs.Position = c.EnabledOffset;
                    fs.WriteByte(wanted);
                    result.Changed++;
                }
                foreach (FileStream fs in streams.Values) fs.Flush(true);
                if (replace) { result.SwitchedOff = list.Count; result.Original = 0; }
                else { result.Original = list.Count; result.SwitchedOff = 0; }
                result.State = replace ? "replaced" : "original";
                if (result.Changed > 0) info("Mirrored colliders: " + result.Changed + " changed in the scene files");
                return result;
            }
            finally
            {
                foreach (FileStream fs in streams.Values) fs.Dispose();
            }
        }

        static byte[] Hex(string s)
        {
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return b;
        }

        static FileStream Open(string path)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
