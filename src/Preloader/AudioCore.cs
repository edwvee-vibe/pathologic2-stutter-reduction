// Sounds in memory: the core, with no BepInEx or Unity types, so install.ps1 and selftest.ps1 can call it from PowerShell.
//
// Pathologic 2 streams almost all of its sounds from disk (AudioClip load type "Streaming"), even half-second ones, and
// preloads them when a scene appears. Starting, preparing and stopping those streams happens on the main thread and made
// most of the short hitches while walking; starting a streamed music track of a district took up to ~13 ms. This switches
// the streamed clips (short ones and, separately, long ones) to "Compressed In Memory" and lets their data load in the
// background; with both off it writes the original bytes back.
//
// The data resource (made by build.ps1 from data/streaming-clips.json) lists every streamed clip of a game version: file,
// offset of its name, offsets of the load type and the "load in background" byte, the original value of that byte and
// the length. Before anything is written, every clip's name is compared with the files, so a game update leads to
// "unknown, nothing changed" instead of writes to the wrong place.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Pathologic2StutterReduction
{
    public sealed class AudioClipEntry
    {
        public bool Decompressed; // 'D': decompressed on load (only "load in background" may change); 'S': streamed
        public string File, Name;
        public long NameOffset, LoadTypeOffset, BackgroundOffset;
        public byte Background;
        public float Seconds;
    }

    public sealed class AudioResult
    {
        public string State = "unknown";  // "on", "off", "partly", "unknown", "in use"
        public int InMemory, LongInMemory, Streaming, DecompressedInBackground, Changed;
        public override string ToString()
        {
            return State + " (" + InMemory + " clips in memory, " + LongInMemory + " of them longer than MaxSeconds, " + Streaming +
                   " streamed, " + DecompressedInBackground + " decompressed-on-load clips loaded in the background, " + Changed +
                   " changed now)";
        }
    }

    public static class AudioCore
    {
        public const string ResourceName = "audio.data";
        const byte Streaming = 2, InMemory = 1, Decompress = 0;
        static string gameVersion;
        static List<AudioClipEntry> clips;

        public static string GameVersion { get { Load(); return gameVersion; } }
        public static int ClipCount { get { Load(); return clips.Count; } }

        // Format (gzip, UTF-8 text): "P2SR-AUDIO 2\t<game version>", then one line per clip:
        // kind (S or D) \t file \t nameOffset \t loadTypeOffset \t backgroundOffset \t background \t seconds \t name
        static void Load()
        {
            if (clips != null) return;
            Stream res = typeof(AudioCore).Assembly.GetManifestResourceStream(ResourceName);
            if (res == null) throw new InvalidDataException("resource " + ResourceName + " is missing (built without build.ps1?)");
            var list = new List<AudioClipEntry>();
            using (var gz = new GZipStream(res, CompressionMode.Decompress))
            using (var r = new StreamReader(gz, Encoding.UTF8))
            {
                string[] head = (r.ReadLine() ?? "").Split('\t');
                if (head.Length < 2 || head[0] != "P2SR-AUDIO 2") throw new InvalidDataException("unknown data format");
                gameVersion = head[1];
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    string[] p = line.Split(new[] { '\t' }, 8);
                    list.Add(new AudioClipEntry
                    {
                        Decompressed = p[0] == "D",
                        File = p[1],
                        NameOffset = long.Parse(p[2]),
                        LoadTypeOffset = long.Parse(p[3]),
                        BackgroundOffset = long.Parse(p[4]),
                        Background = byte.Parse(p[5]),
                        Seconds = float.Parse(p[6], System.Globalization.CultureInfo.InvariantCulture),
                        Name = p[7]
                    });
                }
            }
            clips = list;
        }

        /// <summary>
        /// shortInMemory = true: streamed clips up to maxSeconds in memory; longInMemory = true: the longer ones (music, long
        /// ambiences) too. Otherwise a clip stays streamed, as in the game. Both false: the original files. The clips
        /// decompressed on load always get their original bytes back (a 1.1.0 test build loaded them in the background).
        /// dataDir is Pathologic_Data. Writes only bytes that differ, and only after every clip of every file matched.
        /// (The 4th parameter was "decompressedInBackground" up to 1.1.0 test builds and always false; false still means
        /// "original" for it, so an older install.ps1 restores the original files with this DLL too.)
        /// </summary>
        public static AudioResult Run(string dataDir, bool shortInMemory, double maxSeconds, bool longInMemory,
            Action<string> info, Action<string> warn)
        {
            Load();
            var result = new AudioResult();
            var byFile = new Dictionary<string, List<AudioClipEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioClipEntry c in clips)
            {
                if (!byFile.TryGetValue(c.File, out List<AudioClipEntry> l)) byFile[c.File] = l = new List<AudioClipEntry>();
                l.Add(c);
            }

            var streams = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // Open every file first: all or nothing.
                foreach (string file in byFile.Keys)
                {
                    string path = Path.Combine(dataDir, file);
                    if (!System.IO.File.Exists(path))
                    {
                        warn("missing game file " + path + "; nothing changed");
                        return result;
                    }
                    FileStream fs = Open(path);
                    if (fs == null)
                    {
                        warn("cannot open " + path + " for writing (in use by the game?); nothing changed");
                        result.State = "in use";
                        return result;
                    }
                    streams[file] = fs;
                }

                // Check every clip: the name where the data says, and a known load type.
                int mismatch = 0;
                string example = null;
                foreach (var kv in byFile)
                {
                    FileStream fs = streams[kv.Key];
                    foreach (AudioClipEntry c in kv.Value)
                    {
                        int lt = ReadByte(fs, c.LoadTypeOffset);
                        bool known = c.Decompressed ? lt == Decompress : (lt == Streaming || lt == InMemory);
                        if (!NameMatches(fs, c) || !known)
                        {
                            mismatch++;
                            if (example == null) example = c.Name + " in " + c.File;
                            continue;
                        }
                    }
                }
                if (mismatch > 0)
                {
                    warn("the game files are not the version this mod knows (" + gameVersion + "): " + mismatch + " clips do not match, e.g. " +
                         example + ". Nothing changed. After a game update, look for a new version of the mod.");
                    result.State = "unknown";
                    return result;
                }

                // Write what differs from the wanted state.
                foreach (var kv in byFile)
                {
                    FileStream fs = streams[kv.Key];
                    bool written = false;
                    foreach (AudioClipEntry c in kv.Value)
                    {
                        bool memory = !c.Decompressed && (c.Seconds <= maxSeconds ? shortInMemory : longInMemory);
                        bool background = !c.Decompressed && memory;
                        byte lt = c.Decompressed ? Decompress : memory ? InMemory : Streaming;
                        byte bg = background ? (byte)1 : c.Background;
                        bool changed = false;
                        if (ReadByte(fs, c.LoadTypeOffset) != lt) { WriteByte(fs, c.LoadTypeOffset, lt); changed = true; }
                        if (ReadByte(fs, c.BackgroundOffset) != bg) { WriteByte(fs, c.BackgroundOffset, bg); changed = true; }
                        if (changed)
                        {
                            result.Changed++;
                            written = true;
                        }
                    }
                    if (written) fs.Flush(true);
                }
                // Count again after writing (simple and exact).
                result.InMemory = 0;
                result.LongInMemory = 0;
                result.Streaming = 0;
                foreach (var kv in byFile)
                {
                    FileStream fs = streams[kv.Key];
                    foreach (AudioClipEntry c in kv.Value)
                    {
                        if (c.Decompressed)
                        {
                            if (ReadByte(fs, c.BackgroundOffset) == 1 && c.Background == 0) result.DecompressedInBackground++;
                        }
                        else if (ReadByte(fs, c.LoadTypeOffset) == InMemory)
                        {
                            result.InMemory++;
                            if (c.Seconds > maxSeconds) result.LongInMemory++;
                        }
                        else result.Streaming++;
                    }
                }
                result.State = result.InMemory == 0 && result.DecompressedInBackground == 0 ? "off" : "on";
                info("game " + gameVersion + ": " + result);
                return result;
            }
            finally
            {
                foreach (FileStream fs in streams.Values) fs.Dispose();
            }
        }

        // Exclusive first; if the game already has the file open, shared (no object of these files is read before the
        // first scene loads, which is after the preloader).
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

        static bool NameMatches(FileStream fs, AudioClipEntry c)
        {
            byte[] expected = Encoding.UTF8.GetBytes(c.Name);
            fs.Position = c.NameOffset;
            byte[] len = new byte[4];
            if (fs.Read(len, 0, 4) != 4 || BitConverter.ToInt32(len, 0) != expected.Length) return false;
            byte[] actual = new byte[expected.Length];
            int read = 0;
            while (read < actual.Length)
            {
                int n = fs.Read(actual, read, actual.Length - read);
                if (n <= 0) return false;
                read += n;
            }
            for (int i = 0; i < actual.Length; i++)
            {
                if (actual[i] != expected[i]) return false;
            }
            return true;
        }

        static int ReadByte(FileStream fs, long offset)
        {
            fs.Position = offset;
            return fs.ReadByte();
        }

        static void WriteByte(FileStream fs, long offset, byte value)
        {
            fs.Position = offset;
            fs.WriteByte(value);
        }
    }
}
