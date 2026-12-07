// FLOPPY ARCADE - game launcher for a USB floppy drive.
// Build: double-click build.bat (uses the C# compiler already built into Windows, nothing to install).
// Written for C# 5 / .NET Framework 4.x so it compiles with Windows' own csc.exe. ASCII only on purpose.
// Start with /tray to begin hidden in the system tray (used by the Start with Windows option).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FloppyArcade
{
    // ------------------------------------------------------------------ data
    [DataContract]
    public class Game
    {
        [DataMember] public string Id;
        [DataMember] public string Title;
        [DataMember] public string Path;       // file to launch, or a steam:// style link
        [DataMember] public string DiskId;     // matches the FLOPPY.ARC marker file on the floppy
        [DataMember] public string Art;        // file name inside the art folder
        [DataMember] public bool FullArt;      // art covers the whole disk instead of just the label
        [DataMember] public int Shell;         // disk colour index
        [DataMember] public int Plays;
        [DataMember] public string LastPlayed;
        [DataMember] public long PlaySeconds;  // total time played, in seconds
        [DataMember] public bool Fav;          // starred
        [DataMember] public string Tags;       // comma separated, for example "co-op, couch"
        [DataMember] public string Args;       // command-line arguments
        [DataMember] public string WorkDir;    // start-in folder (empty = the game's own folder)
        [DataMember] public bool Admin;        // run as administrator
        [DataMember] public string InstallDir; // folder used to spot the running game (for play time)
        [DataMember] public string Notes;      // your own synopsis or notes, shown on the game page
        [DataMember] public string ProcName;   // process name to watch for play time (without .exe); learned automatically when empty
        [DataMember] public string InfoSource; // synopsis source picked with "Wrong match?": RAWG or Steam (null = automatic)
        [DataMember] public int InfoId;        // the RAWG or Steam id that goes with InfoSource
    }

    [DataContract]
    public class Config
    {
        [DataMember] public string Drive;
        [DataMember] public bool CheckOn;
        [DataMember] public int PollMs;
        [DataMember] public bool HideAfterLaunch;
        [DataMember] public bool CloseToTray;
        [DataMember] public double LabelW;     // printable label size in mm
        [DataMember] public double LabelH;
        [DataMember] public bool SoundOff;     // false = sound effects on
        [DataMember] public bool AttractOff;   // false = attract mode on
        [DataMember] public bool Couch;        // fullscreen couch mode
        [DataMember] public bool HideLabelTitle; // labels with art: leave the title text off
        [DataMember] public bool NoStayTop;    // false = stay in front until the launched game is running
        [DataMember] public bool RequireDisk;  // games only start when their own floppy is in the drive
        [DataMember] public bool WebOn;        // phone companion page (a small web server on this PC), off by default
        [DataMember] public bool AchPopupOff;  // false = show a popup (and sound) when an achievement unlocks
        [DataMember] public int SortMode;      // 0 added, 1 title, 2 most played, 3 recent, 4 play time, 5 in drive first
    }

    [DataContract]
    public class Store
    {
        [DataMember] public List<Game> Games;
        [DataMember] public Config Cfg;
    }

    static class Data
    {
        public static string Dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FloppyArcade");
        public static string ArtDir = System.IO.Path.Combine(Dir, "art");
        public static string LibFile = System.IO.Path.Combine(Dir, "library.json");
        public static string LogFile = System.IO.Path.Combine(Dir, "error.log");
        public static string LoadNotice = null;      // set when the library had to be recovered at start-up
        public static Action<string> Notify;         // shows a short message on screen (set by the main window)
        static Dictionary<string, Image> cache = new Dictionary<string, Image>();
        static object logLock = new object();

        // ---- error log (Settings > Open error log)
        public static void Log(string what, Exception ex)
        {
            try
            {
                lock (logLock)
                {
                    Directory.CreateDirectory(Dir);
                    FileInfo fi = new FileInfo(LogFile);
                    if (fi.Exists && fi.Length > 200000)
                    {
                        string old = LogFile + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(LogFile, old);
                    }
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + what;
                    if (ex != null) line += "  -  " + ex.GetType().Name + ": " + ex.Message;
                    File.AppendAllText(LogFile, line + Environment.NewLine);
                }
            }
            catch { }   // the log itself must never be able to crash the app
        }

        static Store TryRead(string file)
        {
            if (!File.Exists(file)) return null;
            using (FileStream fs = File.OpenRead(file))
            {
                return (Store)new DataContractJsonSerializer(typeof(Store)).ReadObject(fs);
            }
        }

        public static Store Load()
        {
            Store s = null;
            LoadNotice = null;
            try
            {
                s = TryRead(LibFile);
            }
            catch (Exception ex)
            {
                Log("library.json could not be read", ex);
                try
                {
                    string bad = System.IO.Path.Combine(Dir, "library.damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
                    File.Copy(LibFile, bad, true);
                }
                catch (Exception ex2) { Log("could not keep a copy of the damaged library", ex2); }
                try
                {
                    s = TryRead(LibFile + ".bak");
                    if (s != null) LoadNotice = "The library file was damaged, so it was restored from the last backup copy (library.json.bak). The last few changes may be missing.";
                }
                catch (Exception ex3) { Log("library.json.bak could not be read either", ex3); s = null; }
                if (s == null) LoadNotice = "The library file was damaged and could not be restored, so Floppy Arcade started with an empty library. The damaged file was kept in the data folder (library.damaged-...json).";
            }
            if (s == null) s = new Store();
            if (s.Games == null) s.Games = new List<Game>();
            if (s.Cfg == null)
            {
                s.Cfg = new Config();
                s.Cfg.Drive = "A"; s.Cfg.CheckOn = true; s.Cfg.PollMs = 2000;
                s.Cfg.HideAfterLaunch = true; s.Cfg.CloseToTray = true;
            }
            if (string.IsNullOrEmpty(s.Cfg.Drive)) s.Cfg.Drive = "A";
            if (s.Cfg.PollMs < 500) s.Cfg.PollMs = 2000;
            if (s.Cfg.LabelW < 10) s.Cfg.LabelW = 70;
            if (s.Cfg.LabelH < 10) s.Cfg.LabelH = 45;
            if (s.Cfg.SortMode < 0 || s.Cfg.SortMode > 5) s.Cfg.SortMode = 0;
            return s;
        }

        // writes to a temp file first, then swaps it in and keeps the previous version as library.json.bak
        public static bool Save(Store s)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                byte[] data;
                using (MemoryStream ms = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(Store)).WriteObject(ms, s);
                    data = ms.ToArray();
                }
                string tmp = LibFile + ".tmp";
                File.WriteAllBytes(tmp, data);
                if (File.Exists(LibFile))
                {
                    try
                    {
                        File.Replace(tmp, LibFile, LibFile + ".bak");
                    }
                    catch (Exception exR)
                    {
                        Log("File.Replace failed, copying instead", exR);
                        File.Copy(LibFile, LibFile + ".bak", true);
                        File.Copy(tmp, LibFile, true);
                        File.Delete(tmp);
                    }
                }
                else
                {
                    File.Move(tmp, LibFile);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log("SAVE FAILED", ex);
                if (Notify != null) Notify("COULD NOT SAVE - SEE ERROR LOG");
                return false;
            }
        }

        // ---- backup and restore (a zip with library.json and the art folder)
        static void AddZip(System.IO.Compression.ZipArchive z, string file, string entryName)
        {
            System.IO.Compression.ZipArchiveEntry e = z.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Optimal);
            using (Stream o = e.Open())
            using (FileStream i = File.OpenRead(file))
            {
                i.CopyTo(o);
            }
        }

        public static void Export(string zipFile)
        {
            string tmp = zipFile + ".part";
            try
            {
                using (FileStream fs = File.Create(tmp))
                using (System.IO.Compression.ZipArchive z = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
                {
                    if (File.Exists(LibFile)) AddZip(z, LibFile, "library.json");
                    if (Directory.Exists(ArtDir))
                    {
                        foreach (string f in Directory.GetFiles(ArtDir))
                            AddZip(z, f, "art/" + System.IO.Path.GetFileName(f));
                    }
                }
                if (File.Exists(zipFile)) File.Delete(zipFile);
                File.Move(tmp, zipFile);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception ex2) { Log("could not remove partial backup", ex2); }
                throw;
            }
        }

        // returns the number of games in the restored library; throws if the zip is not a Floppy Arcade backup
        public static int Restore(string zipFile)
        {
            using (FileStream fs = File.OpenRead(zipFile))
            using (System.IO.Compression.ZipArchive z = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Read))
            {
                System.IO.Compression.ZipArchiveEntry lib = null;
                foreach (System.IO.Compression.ZipArchiveEntry e1 in z.Entries)
                    if (e1.FullName == "library.json") lib = e1;
                if (lib == null) throw new IOException("This zip does not contain library.json, so it is not a Floppy Arcade backup.");
                Store check;
                using (Stream s1 = lib.Open())
                {
                    check = (Store)new DataContractJsonSerializer(typeof(Store)).ReadObject(s1);
                }
                if (check == null || check.Games == null) throw new IOException("The library inside the zip is not valid.");
                Directory.CreateDirectory(Dir);
                Directory.CreateDirectory(ArtDir);
                if (File.Exists(LibFile)) File.Copy(LibFile, System.IO.Path.Combine(Dir, "library.before-restore.json"), true);
                foreach (System.IO.Compression.ZipArchiveEntry e2 in z.Entries)
                {
                    string n = e2.FullName.Replace('\\', '/');
                    if (!n.StartsWith("art/", StringComparison.Ordinal) || n.Length <= 4) continue;
                    string name = System.IO.Path.GetFileName(n);
                    if (name.Length == 0 || name != n.Substring(4)) continue;      // no sub folders, no path tricks
                    using (Stream si = e2.Open())
                    using (FileStream so = File.Create(System.IO.Path.Combine(ArtDir, name)))
                    {
                        si.CopyTo(so);
                    }
                }
                using (Stream li = lib.Open())
                using (FileStream lo = File.Create(LibFile))
                {
                    li.CopyTo(lo);
                }
                cache.Clear();
                return check.Games.Count;
            }
        }

        // ---- tags
        public static List<string> TagList(Game g)
        {
            List<string> r = new List<string>();
            if (g == null || string.IsNullOrEmpty(g.Tags)) return r;
            foreach (string t0 in g.Tags.Split(new char[] { ',', ';' }))
            {
                string t = t0.Trim().ToLowerInvariant();
                if (t.Length > 0 && !r.Contains(t)) r.Add(t);
            }
            return r;
        }

        public static string NormTags(string raw)
        {
            Game tmp = new Game();
            tmp.Tags = raw;
            List<string> l = TagList(tmp);
            return l.Count == 0 ? null : string.Join(", ", l.ToArray());
        }

        public static List<string> AllTags(List<Game> games)
        {
            List<string> r = new List<string>();
            foreach (Game g in games)
                foreach (string t in TagList(g))
                    if (!r.Contains(t)) r.Add(t);
            r.Sort(StringComparer.Ordinal);
            return r;
        }

        // ---- art
        public static string ArtPath(string name)
        {
            return string.IsNullOrEmpty(name) ? "" : System.IO.Path.Combine(ArtDir, name);
        }

        // loads an image file into memory so the file is not left locked
        public static Bitmap LoadFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                using (FileStream fs = File.OpenRead(path))
                {
                    using (Image tmp = Image.FromStream(fs))
                    {
                        return new Bitmap(tmp);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("image could not be loaded: " + path, ex);
                return null;
            }
        }

        public static Image GetArt(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            Image img;
            if (cache.TryGetValue(name, out img)) return img;
            img = LoadFile(ArtPath(name));
            cache[name] = img;
            return img;
        }

        // copies the picked image into the app's art folder (max 640px) so it keeps working if the original moves
        public static string ImportArt(string id, string src)
        {
            using (Bitmap im = LoadFile(src))
            {
                if (im == null) throw new IOException("bad image");
                return ImportArtBitmap(id, im);
            }
        }

        public static string ImportArtBitmap(string id, Bitmap im)
        {
            float sc = Math.Min(1f, 640f / Math.Max(im.Width, im.Height));
            int w = Math.Max(1, (int)(im.Width * sc));
            int h = Math.Max(1, (int)(im.Height * sc));
            using (Bitmap bm = new Bitmap(w, h))
            {
                using (Graphics g = Graphics.FromImage(bm))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(im, 0, 0, w, h);
                }
                Directory.CreateDirectory(ArtDir);
                string name = id + ".png";
                bm.Save(System.IO.Path.Combine(ArtDir, name), ImageFormat.Png);
                cache.Remove(name);
                return name;
            }
        }

        public static string TempArtFile(Bitmap b)
        {
            string f = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "floppyarcade_" + Guid.NewGuid().ToString("N") + ".png");
            b.Save(f, ImageFormat.Png);
            return f;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint count, uint flags);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        // the program's own icon, drawn on a dark label-shaped card
        public static Bitmap IconArt(string file)
        {
            Bitmap icon = null;
            try
            {
                IntPtr[] h = new IntPtr[1];
                uint[] ids = new uint[1];
                PrivateExtractIcons(file, 0, 256, 256, h, ids, 1, 0);
                if (h[0] != IntPtr.Zero)
                {
                    using (Icon ic = Icon.FromHandle(h[0]))
                    using (Bitmap tb = ic.ToBitmap())
                    {
                        icon = new Bitmap(tb);
                    }
                    DestroyIcon(h[0]);
                }
            }
            catch (Exception ex) { Log("icon extract failed for " + file, ex); }
            if (icon == null)
            {
                try
                {
                    using (Icon ic2 = Icon.ExtractAssociatedIcon(file))
                    {
                        if (ic2 != null)
                        {
                            using (Bitmap tb2 = ic2.ToBitmap()) icon = new Bitmap(tb2);
                        }
                    }
                }
                catch (Exception ex2) { Log("associated icon failed for " + file, ex2); }
            }
            if (icon == null) return null;
            Bitmap art = new Bitmap(640, 384);
            using (Graphics g = Graphics.FromImage(art))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, 640, 384), Color.FromArgb(46, 46, 54), Color.FromArgb(14, 14, 18), 90f))
                    g.FillRectangle(b, 0, 0, 640, 384);
                g.DrawImage(icon, (640 - 256) / 2, (384 - 256) / 2, 256, 256);
            }
            icon.Dispose();
            return art;
        }

        // ---- Steam helpers
        public static string SteamRoot()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (k != null)
                    {
                        string p = k.GetValue("SteamPath") as string;
                        if (!string.IsNullOrEmpty(p)) return p.Replace('/', '\\');
                    }
                }
                using (RegistryKey k2 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam"))
                {
                    if (k2 != null)
                    {
                        string p2 = k2.GetValue("InstallPath") as string;
                        if (!string.IsNullOrEmpty(p2)) return p2;
                    }
                }
            }
            catch (Exception ex) { Log("could not find Steam", ex); }
            return null;
        }

        // 12345 from steam://rungameid/12345, otherwise 0
        public static int SteamAppId(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            Match m = Regex.Match(path, @"^steam://(?:rungameid|run|launch)/(\d+)", RegexOptions.IgnoreCase);
            int id;
            if (m.Success && int.TryParse(m.Groups[1].Value, out id)) return id;
            return 0;
        }

        // Steam's local art cache first, then Steam's web servers
        public static Bitmap SteamArt(int appId)
        {
            if (appId <= 0) return null;
            string root = SteamRoot();
            if (root != null)
            {
                try
                {
                    string lc = System.IO.Path.Combine(root, "appcache\\librarycache");
                    string[] names = { "header.jpg", "library_hero.jpg", "library_600x900.jpg" };
                    foreach (string n1 in names)
                    {
                        string f1 = System.IO.Path.Combine(lc, appId + "_" + n1);
                        if (File.Exists(f1))
                        {
                            Bitmap b1 = LoadFile(f1);
                            if (b1 != null) return b1;
                        }
                    }
                    string sub = System.IO.Path.Combine(lc, appId.ToString());
                    if (Directory.Exists(sub))
                    {
                        foreach (string n2 in names)
                        {
                            string[] found = Directory.GetFiles(sub, n2, SearchOption.AllDirectories);
                            if (found.Length > 0)
                            {
                                Bitmap b2 = LoadFile(found[0]);
                                if (b2 != null) return b2;
                            }
                        }
                    }
                }
                catch (Exception ex) { Log("steam art cache", ex); }
            }
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072;   // TLS 1.2
                using (System.Net.WebClient wc = new System.Net.WebClient())
                {
                    byte[] d = wc.DownloadData("https://cdn.cloudflare.steamstatic.com/steam/apps/" + appId + "/header.jpg");
                    using (MemoryStream ms = new MemoryStream(d))
                    using (Image tmp = Image.FromStream(ms))
                    {
                        return new Bitmap(tmp);
                    }
                }
            }
            catch (Exception ex2) { Log("steam art download failed for app " + appId, ex2); }
            return null;
        }

        // best art we can find: Steam art for steam:// links, otherwise the icon of the game's exe
        public static Bitmap AutoArt(string path, string exe)
        {
            int id = SteamAppId(path);
            if (id > 0) return SteamArt(id);
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) return IconArt(exe);
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) return IconArt(path);
            return null;
        }
    }

    // ------------------------------------------------------------------ pixel font (same 5x7 look as the enclosure lid)
    static class Px
    {
        static Dictionary<char, string[]> F = new Dictionary<char, string[]>();
        static readonly string[] Glyphs = {
            "  00000 00000 00000 00000 00000 00000 00000",
            "A 01110 10001 10001 11111 10001 10001 10001", "B 11110 10001 10001 11110 10001 10001 11110",
            "C 01110 10001 10000 10000 10000 10001 01110", "D 11110 10001 10001 10001 10001 10001 11110",
            "E 11111 10000 10000 11110 10000 10000 11111", "F 11111 10000 10000 11110 10000 10000 10000",
            "G 01110 10001 10000 10111 10001 10001 01111", "H 10001 10001 10001 11111 10001 10001 10001",
            "I 01110 00100 00100 00100 00100 00100 01110", "J 00111 00010 00010 00010 00010 10010 01100",
            "K 10001 10010 10100 11000 10100 10010 10001", "L 10000 10000 10000 10000 10000 10000 11111",
            "M 10001 11011 10101 10101 10001 10001 10001", "N 10001 11001 10101 10011 10001 10001 10001",
            "O 01110 10001 10001 10001 10001 10001 01110", "P 11110 10001 10001 11110 10000 10000 10000",
            "Q 01110 10001 10001 10001 10101 10010 01101", "R 11110 10001 10001 11110 10100 10010 10001",
            "S 01111 10000 10000 01110 00001 00001 11110", "T 11111 00100 00100 00100 00100 00100 00100",
            "U 10001 10001 10001 10001 10001 10001 01110", "V 10001 10001 10001 10001 10001 01010 00100",
            "W 10001 10001 10001 10101 10101 11011 10001", "X 10001 10001 01010 00100 01010 10001 10001",
            "Y 10001 10001 01010 00100 00100 00100 00100", "Z 11111 00001 00010 00100 01000 10000 11111",
            "0 01110 10001 10011 10101 11001 10001 01110", "1 00100 01100 00100 00100 00100 00100 01110",
            "2 01110 10001 00001 00010 00100 01000 11111", "3 11110 00001 00001 01110 00001 00001 11110",
            "4 00010 00110 01010 10010 11111 00010 00010", "5 11111 10000 11110 00001 00001 10001 01110",
            "6 00110 01000 10000 11110 10001 10001 01110", "7 11111 00001 00010 00100 01000 01000 01000",
            "8 01110 10001 10001 01110 10001 10001 01110", "9 01110 10001 10001 01111 00001 00010 01100",
            ". 00000 00000 00000 00000 00000 01100 01100", ": 00000 01100 01100 00000 01100 01100 00000",
            "- 00000 00000 00000 11111 00000 00000 00000", "! 00100 00100 00100 00100 00100 00000 00100",
            "? 01110 10001 00001 00010 00100 00000 00100", "> 10000 11000 11100 11110 11100 11000 10000",
            "< 00001 00011 00111 01111 00111 00011 00001", "' 00100 00100 01000 00000 00000 00000 00000",
            "/ 00001 00010 00010 00100 01000 01000 10000", "( 00010 00100 01000 01000 01000 00100 00010",
            ") 01000 00100 00010 00010 00010 00100 01000", ", 00000 00000 00000 00000 01100 00100 01000",
            "+ 00000 00100 00100 11111 00100 00100 00000", "& 01100 10010 10100 01000 10101 10010 01101",
            "_ 00000 00000 00000 00000 00000 00000 11111"
        };

        static Px()
        {
            foreach (string s in Glyphs) F[s[0]] = s.Substring(2).Split(' ');
        }

        public static int Width(string t, int px)
        {
            return t.Length == 0 ? 0 : t.Length * 6 * px - px;
        }

        public static void Draw(Graphics g, string t, int x, int y, int px, Color c)
        {
            SmoothingMode oldS = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            using (SolidBrush b = new SolidBrush(c))
            {
                int cx = x;
                foreach (char ch0 in t.ToUpperInvariant())
                {
                    string[] rows;
                    if (!F.TryGetValue(ch0, out rows)) rows = F['?'];
                    for (int r = 0; r < 7; r++)
                        for (int k = 0; k < 5; k++)
                            if (rows[r][k] == '1') g.FillRectangle(b, cx + k * px, y + r * px, px, px);
                    cx += 6 * px;
                }
            }
            g.SmoothingMode = oldS;
        }

        public static List<string> Wrap(string text, int px, int maxW, int maxLines)
        {
            List<string> lines = new List<string>();
            int maxChars = Math.Max(1, (maxW + px) / (6 * px));
            string cur = "";
            bool truncated = false;
            string[] words = text.ToUpperInvariant().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string w0 in words)
            {
                string w = w0.Length > maxChars ? w0.Substring(0, maxChars) : w0;
                string test = cur.Length == 0 ? w : cur + " " + w;
                if (test.Length <= maxChars) { cur = test; }
                else
                {
                    lines.Add(cur);
                    cur = w;
                    if (lines.Count >= maxLines) { truncated = true; break; }
                }
            }
            if (!truncated && cur.Length > 0) lines.Add(cur);
            if (truncated && lines.Count > 0)
            {
                string last = lines[lines.Count - 1];
                if (last.Length > maxChars - 3) last = last.Substring(0, Math.Max(0, maxChars - 3));
                lines[lines.Count - 1] = last + "...";
            }
            return lines;
        }
    }

    // ------------------------------------------------------------------ look and feel helpers
    static class Ui
    {
        public static readonly Color Bg = Color.FromArgb(10, 10, 11);
        public static readonly Color Side = Color.FromArgb(15, 15, 17);
        public static readonly Color Panel = Color.FromArgb(18, 18, 20);
        public static readonly Color Panel2 = Color.FromArgb(27, 27, 31);
        public static readonly Color Line = Color.FromArgb(38, 38, 43);
        public static readonly Color Text = Color.FromArgb(245, 245, 244);
        public static readonly Color Muted = Color.FromArgb(161, 161, 168);
        public static readonly Color Red = Color.FromArgb(255, 59, 78);
        public static readonly Color Green = Color.FromArgb(61, 220, 132);
        public static readonly Color Metal = Color.FromArgb(200, 203, 210);
        public static readonly Color LabelCol = Color.FromArgb(244, 241, 232);

        public static readonly Color[] ShellCols = {
            Color.FromArgb(28, 28, 32), Color.FromArgb(190, 36, 54), Color.FromArgb(31, 122, 74),
            Color.FromArgb(226, 224, 216), Color.FromArgb(38, 70, 150)
        };
        public static readonly string[] ShellNames = { "Black", "Red", "Green", "White", "Blue" };

        public static readonly Font FTitle = new Font("Segoe UI", 11f, FontStyle.Bold);
        public static readonly Font FBody = new Font("Segoe UI", 10f);
        public static readonly Font FBold = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        public static readonly Font FMeta = new Font("Segoe UI", 9f);

        public static readonly StringFormat Ell = MakeFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter);
        public static readonly StringFormat EllPath = MakeFormat(StringAlignment.Near, StringTrimming.EllipsisPath);
        public static readonly StringFormat Center = MakeFormat(StringAlignment.Center, StringTrimming.None);

        static StringFormat MakeFormat(StringAlignment a, StringTrimming t)
        {
            StringFormat f = new StringFormat();
            f.Alignment = a;
            f.LineAlignment = StringAlignment.Center;
            f.Trimming = t;
            f.FormatFlags = StringFormatFlags.NoWrap;
            return f;
        }

        public static void Fill(Graphics g, Color c, int x, int y, int w, int h)
        {
            using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, x, y, w, h);
        }

        public static void Str(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat sf)
        {
            using (SolidBrush b = new SolidBrush(c)) g.DrawString(s, f, b, r, sf);
        }

        public static GraphicsPath RoundPath(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(1, rad * 2);
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, Rectangle r, int rad)
        {
            using (GraphicsPath p = RoundPath(r, rad))
            using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void StrokeRound(Graphics g, Color c, Rectangle r, int rad, float w)
        {
            using (GraphicsPath p = RoundPath(r, rad))
            using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        public static void Cover(Graphics g, Image img, Rectangle d)
        {
            float sr = (float)img.Width / img.Height;
            float dr = (float)d.Width / d.Height;
            float sx, sy, sw, sh;
            if (sr > dr) { sh = img.Height; sw = sh * dr; sx = (img.Width - sw) / 2; sy = 0; }
            else { sw = img.Width; sh = sw / dr; sx = 0; sy = (img.Height - sh) / 2; }
            g.DrawImage(img, d, sx, sy, sw, sh, GraphicsUnit.Pixel);
        }

        public static void DrawHeart(Graphics g, int x, int y, int px, Color c)
        {
            string[] r = { "0110110", "1111111", "1111111", "0111110", "0011100", "0001000" };
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            using (SolidBrush b = new SolidBrush(c))
            {
                for (int i = 0; i < 6; i++)
                    for (int j = 0; j < 7; j++)
                        if (r[i][j] == '1') g.FillRectangle(b, x + j * px, y + i * px, px, px);
            }
            g.SmoothingMode = old;
        }

        // the star of the show: a 3.5" floppy. art goes on the label, or over the whole disk when full is true
        public static void DrawFloppy(Graphics g, Rectangle r, string title, int shell, Image art, bool full)
        {
            if (shell < 0 || shell >= ShellCols.Length) shell = 0;
            Color sc = ShellCols[shell];
            float w = r.Width, h = r.Height;
            bool useLabel = !(full && art != null);
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddPolygon(new PointF[] {
                    new PointF(r.X, r.Y), new PointF(r.X + w * 0.9f, r.Y), new PointF(r.Right, r.Y + h * 0.1f),
                    new PointF(r.Right, r.Bottom), new PointF(r.X, r.Bottom) });
                using (SolidBrush b = new SolidBrush(sc)) g.FillPath(b, p);
                if (!useLabel)
                {
                    GraphicsState st = g.Save();
                    g.SetClip(p, CombineMode.Intersect);
                    Cover(g, art, r);
                    g.Restore(st);
                }
            }
            // metal shutter
            Rectangle sh = new Rectangle((int)(r.X + w * 0.2f), r.Y, (int)(w * 0.6f), (int)(h * 0.3f));
            Fill(g, Metal, sh.X, sh.Y, sh.Width, sh.Height);
            Fill(g, Color.FromArgb(30, 30, 34), sh.X + (int)(sh.Width * 0.72f), sh.Y + (int)(sh.Height * 0.18f), (int)(sh.Width * 0.16f), (int)(sh.Height * 0.64f));
            if (!useLabel) return;
            Rectangle lb = new Rectangle((int)(r.X + w * 0.1f), (int)(r.Y + h * 0.52f), (int)(w * 0.8f), (int)(h * 0.48f));
            Fill(g, LabelCol, lb.X, lb.Y, lb.Width, lb.Height);
            if (art != null) { Cover(g, art, lb); return; }
            int stripeH = Math.Max(3, (int)(lb.Height * 0.14f));
            Fill(g, shell == 1 ? Text : Red, lb.X, lb.Y, lb.Width, stripeH);
            if (r.Width < 60 || string.IsNullOrEmpty(title)) return;
            int areaH = lb.Height - stripeH - 8;
            int maxW = lb.Width - 12;
            int px = 3;
            List<string> lines = null;
            for (; px >= 1; px--)
            {
                int maxLines = Math.Max(1, (areaH + 2 * px) / (9 * px));
                lines = Px.Wrap(title, px, maxW, maxLines);
                bool longest = true;
                foreach (string word in title.ToUpperInvariant().Split(' '))
                    if (Px.Width(word, px) > maxW) longest = false;
                if (longest && lines.Count <= maxLines && !(lines.Count > 0 && lines[lines.Count - 1].EndsWith("...") && px > 1)) break;
            }
            if (px < 1) px = 1;
            if (lines == null) return;
            int totalH = lines.Count * 9 * px - 2 * px;
            int ty = lb.Y + stripeH + (lb.Height - stripeH - totalH) / 2;
            foreach (string ln in lines)
            {
                Px.Draw(g, ln, lb.X + 6, ty, px, Color.FromArgb(17, 17, 17));
                ty += 9 * px;
            }
        }

        // fits a title into area using the pixel font, as big as it can, centred
        public static void DrawFitText(Graphics g, Rectangle area, string title, int pxStart, Color c)
        {
            int px = Math.Max(1, pxStart);
            List<string> lines = null;
            for (; px >= 1; px--)
            {
                int maxLines = Math.Max(1, (area.Height + 2 * px) / (9 * px));
                lines = Px.Wrap(title, px, area.Width, maxLines);
                bool ok = true;
                foreach (string word in title.ToUpperInvariant().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (Px.Width(word, px) > area.Width) ok = false;
                bool trunc = lines.Count > 0 && lines[lines.Count - 1].EndsWith("...");
                if (ok && lines.Count <= maxLines && !trunc) break;
            }
            if (px < 1) px = 1;
            if (lines == null || lines.Count == 0) return;
            int totalH = lines.Count * 9 * px - 2 * px;
            int ty = area.Y + (area.Height - totalH) / 2;
            foreach (string ln in lines)
            {
                Px.Draw(g, ln, area.X + (area.Width - Px.Width(ln, px)) / 2, ty, px, c);
                ty += 9 * px;
            }
        }

        public static readonly Color Gold = Color.FromArgb(255, 200, 60);
        public static readonly Font FTitleC = new Font("Segoe UI", 15f, FontStyle.Bold);
        public static readonly Font FMetaC = new Font("Segoe UI", 12f);

        public static void DrawStar(Graphics g, float cx, float cy, float r, Color c, bool filled)
        {
            PointF[] p = new PointF[10];
            for (int i = 0; i < 10; i++)
            {
                double a = -Math.PI / 2 + i * Math.PI / 5;
                float rr = (i % 2 == 0) ? r : r * 0.45f;
                p[i] = new PointF(cx + (float)(Math.Cos(a) * rr), cy + (float)(Math.Sin(a) * rr));
            }
            if (filled)
            {
                using (SolidBrush b = new SolidBrush(c)) g.FillPolygon(b, p);
            }
            else
            {
                using (Pen pen = new Pen(c, 1.6f)) g.DrawPolygon(pen, p);
            }
        }

        public static Button MakeBtn(string t, int x, int y, int w, int h, bool primary)
        {
            Button b = new Button();
            b.Text = t; b.SetBounds(x, y, w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = primary ? Red : Line;
            b.BackColor = primary ? Red : Panel2;
            b.ForeColor = primary ? Color.Black : Text;
            b.Font = new Font("Segoe UI", 9.5f);
            return b;
        }

        public static Label MakeLabel(string t, int x, int y)
        {
            Label l = new Label();
            l.Text = t; l.AutoSize = true; l.Left = x; l.Top = y;
            l.ForeColor = Muted; l.BackColor = Bg; l.Font = new Font("Segoe UI", 9f);
            return l;
        }

        public static Icon AppIcon()
        {
            using (Bitmap bm = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bm))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    DrawFloppy(g, new Rectangle(1, 1, 30, 30), "", 1, null, false);
                }
                return Icon.FromHandle(bm.GetHicon());
            }
        }
    }

    // ------------------------------------------------------------------ printable labels
    static class Labels
    {
        public static bool ShowTitle = true;     // set from Config.HideLabelTitle by the label dialog

        public static Bitmap Render(Game g, double wmm, double hmm, int dpi)
        {
            int W = Math.Max(10, (int)Math.Round(wmm / 25.4 * dpi));
            int H = Math.Max(10, (int)Math.Round(hmm / 25.4 * dpi));
            Bitmap bm = new Bitmap(W, H);
            bm.SetResolution(dpi, dpi);
            using (Graphics gr = Graphics.FromImage(bm))
            {
                gr.SmoothingMode = SmoothingMode.AntiAlias;
                gr.InterpolationMode = InterpolationMode.HighQualityBicubic;
                Color stripe = g.Shell == 1 ? Ui.Text : Ui.Red;
                Image art = Data.GetArt(g.Art);
                int pad = Math.Max(4, H / 24);
                int footH = (int)(H * 0.26);
                if (art != null)
                {
                    Ui.Cover(gr, art, new Rectangle(0, 0, W, H));
                    Ui.Fill(gr, stripe, 0, 0, W, Math.Max(3, H / 18));
                    if (ShowTitle)
                    {
                        // dark band along the bottom with the title; leave it out when the artwork already shows the title
                        using (SolidBrush b = new SolidBrush(Color.FromArgb(224, 10, 10, 11))) gr.FillRectangle(b, 0, H - footH, W, footH);
                        Rectangle tr = new Rectangle(pad, H - footH + pad / 2, W - 2 * pad, footH - pad);
                        Ui.DrawFitText(gr, tr, g.Title, Math.Max(2, H / 30), Ui.Text);
                    }
                }
                else
                {
                    Ui.Fill(gr, Ui.LabelCol, 0, 0, W, H);
                    int stripeH = Math.Max(3, (int)(H * 0.14));
                    Ui.Fill(gr, stripe, 0, 0, W, stripeH);
                    Rectangle tr = new Rectangle(pad, stripeH + pad, W - 2 * pad, H - stripeH - footH - 2 * pad);
                    Ui.DrawFitText(gr, tr, g.Title, Math.Max(2, H / 20), Color.FromArgb(17, 17, 17));
                    int pxT = Math.Max(1, (int)(footH * 0.5 / 7));
                    string foot = string.IsNullOrEmpty(g.DiskId) ? "FLOPPY ARCADE" : "DISK " + g.DiskId;
                    Px.Draw(gr, foot, pad, H - footH + (footH - 7 * pxT) / 2, pxT, Color.FromArgb(90, 90, 96));
                }
            }
            return bm;
        }

        // lays every label out on A4 pages (300 dpi PNGs); returns how many pages were written
        public static int SaveSheet(List<Game> games, double wmm, double hmm, string file)
        {
            int dpi = 300;
            int PW = (int)Math.Round(210 / 25.4 * dpi), PH = (int)Math.Round(297 / 25.4 * dpi);
            int mar = (int)Math.Round(10 / 25.4 * dpi), gap = (int)Math.Round(4 / 25.4 * dpi);
            int tw = (int)Math.Round(wmm / 25.4 * dpi), th = (int)Math.Round(hmm / 25.4 * dpi);
            int cols = Math.Max(1, (PW - 2 * mar + gap) / (tw + gap));
            int rows = Math.Max(1, (PH - 2 * mar + gap) / (th + gap));
            int per = cols * rows;
            int pages = Math.Max(1, (games.Count + per - 1) / per);
            string dir = System.IO.Path.GetDirectoryName(file);
            string stem = System.IO.Path.GetFileNameWithoutExtension(file);
            for (int pg = 0; pg < pages; pg++)
            {
                using (Bitmap sheet = new Bitmap(PW, PH))
                {
                    sheet.SetResolution(dpi, dpi);
                    using (Graphics gr = Graphics.FromImage(sheet))
                    {
                        gr.Clear(Color.White);
                        using (Pen pen = new Pen(Color.FromArgb(190, 190, 190), 1f))
                        {
                            for (int k = 0; k < per; k++)
                            {
                                int gi = pg * per + k;
                                if (gi >= games.Count) break;
                                int x = mar + (k % cols) * (tw + gap), y = mar + (k / cols) * (th + gap);
                                using (Bitmap lb = Render(games[gi], wmm, hmm, dpi)) gr.DrawImage(lb, x, y, tw, th);
                                gr.DrawRectangle(pen, x, y, tw, th);
                            }
                        }
                    }
                    string name = pages == 1 ? file : System.IO.Path.Combine(dir, stem + "_" + (pg + 1) + ".png");
                    sheet.Save(name, ImageFormat.Png);
                }
            }
            return pages;
        }
    }

    class LabelForm : Form
    {
        Config cfg;
        Game g;
        List<Game> all;
        NumericUpDown nW, nH;
        CheckBox cTitle;
        Surface prev;
        Bitmap pbm;

        public LabelForm(Config c, Game game, List<Game> games)
        {
            cfg = c; g = game; all = games;
            Text = "Print label - " + g.Title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 380);
            BackColor = Ui.Bg; ForeColor = Ui.Text;

            prev = new Surface();
            prev.SetBounds(24, 24, 360, 332);
            prev.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.Clear(Ui.Panel);
                if (pbm == null) return;
                float sc = Math.Min((prev.Width - 32f) / pbm.Width, (prev.Height - 32f) / pbm.Height);
                int w = (int)(pbm.Width * sc), h = (int)(pbm.Height * sc);
                e.Graphics.DrawImage(pbm, (prev.Width - w) / 2, (prev.Height - h) / 2, w, h);
            };
            Controls.Add(prev);

            Label l = new Label();
            l.Text = "Label size in mm. Measure the blank label area on your own disks.";
            l.SetBounds(408, 24, 210, 44); l.ForeColor = Ui.Muted; l.Font = new Font("Segoe UI", 9f);
            Controls.Add(l);
            nW = Num(408, 76, cfg.LabelW);
            Label x = new Label(); x.Text = "x"; x.AutoSize = true; x.Left = 502; x.Top = 80; x.ForeColor = Ui.Muted; Controls.Add(x);
            nH = Num(520, 76, cfg.LabelH);

            cTitle = new CheckBox();
            cTitle.Text = "Show game title (only applies when the game has art)";
            cTitle.SetBounds(408, 108, 214, 40);
            cTitle.ForeColor = Ui.Text; cTitle.Checked = !cfg.HideLabelTitle;
            Controls.Add(cTitle);
            cTitle.CheckedChanged += delegate { Rebuild(); };

            Button b1 = Btn("Save label as PNG...", 408, 160);
            Button b2 = Btn("Save A4 sheet of all labels...", 408, 204);
            Button b3 = Btn("Print label...", 408, 248);
            Button b4 = Btn("Close", 408, 322);
            b1.Click += delegate { SaveOne(); };
            b2.Click += delegate { SaveSheet(); };
            b3.Click += delegate { PrintOne(); };
            b4.Click += delegate { DialogResult = DialogResult.OK; };
            CancelButton = b4;

            nW.ValueChanged += delegate { Rebuild(); };
            nH.ValueChanged += delegate { Rebuild(); };
            Rebuild();
        }

        NumericUpDown Num(int x, int y, double v)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = 20; n.Maximum = 200; n.DecimalPlaces = 1; n.Increment = 0.5m;
            n.Value = (decimal)Math.Max(20, Math.Min(200, v));
            n.SetBounds(x, y, 90, 26);
            n.BackColor = Ui.Panel2; n.ForeColor = Ui.Text;
            Controls.Add(n);
            return n;
        }

        Button Btn(string t, int x, int y)
        {
            Button b = new Button();
            b.Text = t; b.SetBounds(x, y, 210, 34);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Ui.Line; b.BackColor = Ui.Panel2; b.ForeColor = Ui.Text;
            b.Font = new Font("Segoe UI", 9.5f);
            Controls.Add(b);
            return b;
        }

        void Rebuild()
        {
            cfg.LabelW = (double)nW.Value;
            cfg.LabelH = (double)nH.Value;
            cfg.HideLabelTitle = !cTitle.Checked;
            Labels.ShowTitle = !cfg.HideLabelTitle;
            if (pbm != null) pbm.Dispose();
            pbm = Labels.Render(g, cfg.LabelW, cfg.LabelH, 150);
            prev.Invalidate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (pbm != null) pbm.Dispose();
        }

        static string SafeName(string t)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) t = t.Replace(c, '_');
            return t.Trim().Length == 0 ? "label" : t.Trim();
        }

        void SaveOne()
        {
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "PNG image|*.png";
            d.FileName = SafeName(g.Title) + "_label.png";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                using (Bitmap bm = Labels.Render(g, cfg.LabelW, cfg.LabelH, 300)) bm.Save(d.FileName, ImageFormat.Png);
                MessageBox.Show(this, "Saved. Print it at 100% (actual size) so it comes out " + cfg.LabelW.ToString("0.#") + " x " + cfg.LabelH.ToString("0.#") + " mm.", "Floppy Arcade");
            }
            catch (Exception ex) { MessageBox.Show(this, "Could not save the file:\n" + ex.Message, "Floppy Arcade"); }
        }

        void SaveSheet()
        {
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "PNG image|*.png";
            d.FileName = "FloppyArcade_labels.png";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                int n = Labels.SaveSheet(all, cfg.LabelW, cfg.LabelH, d.FileName);
                MessageBox.Show(this, "Saved " + n + (n == 1 ? " A4 sheet." : " A4 sheets.") + " Print at 100% (actual size).", "Floppy Arcade");
            }
            catch (Exception ex) { MessageBox.Show(this, "Could not save the file:\n" + ex.Message, "Floppy Arcade"); }
        }

        void PrintOne()
        {
            PrintDocument pd = new PrintDocument();
            pd.DocumentName = "Floppy label";
            pd.PrintPage += delegate(object s, PrintPageEventArgs e)
            {
                using (Bitmap lb = Labels.Render(g, cfg.LabelW, cfg.LabelH, 300))
                {
                    e.Graphics.PageUnit = GraphicsUnit.Millimeter;
                    e.Graphics.DrawImage(lb, 10f, 10f, (float)cfg.LabelW, (float)cfg.LabelH);
                }
                e.HasMorePages = false;
            };
            PrintDialog dlg = new PrintDialog();
            dlg.Document = pd;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try { pd.Print(); }
            catch (Exception ex) { MessageBox.Show(this, "Could not print:\n" + ex.Message, "Floppy Arcade"); }
        }
    }

    // ------------------------------------------------------------------ sound effects (generated in code, no sound files needed)
    static class Sfx
    {
        public static bool On = true;
        const int Rate = 22050;
        static bool broken;
        static Random rnd = new Random(7);
        static Dictionary<string, System.Media.SoundPlayer> bank = new Dictionary<string, System.Media.SoundPlayer>();

        static byte[] Wav(short[] pcm)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                int bytes = pcm.Length * 2;
                w.Write(new char[] { 'R', 'I', 'F', 'F' });
                w.Write(36 + bytes);
                w.Write(new char[] { 'W', 'A', 'V', 'E' });
                w.Write(new char[] { 'f', 'm', 't', ' ' });
                w.Write(16);
                w.Write((short)1);        // PCM
                w.Write((short)1);        // mono
                w.Write(Rate);
                w.Write(Rate * 2);        // bytes per second
                w.Write((short)2);        // block align
                w.Write((short)16);       // bits
                w.Write(new char[] { 'd', 'a', 't', 'a' });
                w.Write(bytes);
                foreach (short v in pcm) w.Write(v);
                w.Flush();
                return ms.ToArray();
            }
        }

        static void Note(List<short> o, double f0, double f1, int ms, double vol, bool square, double decay)
        {
            int n = Rate * ms / 1000;
            double ph = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / n;
                double f = f0 + (f1 - f0) * t;
                ph += 2 * Math.PI * f / Rate;
                double s = square ? (Math.Sin(ph) >= 0 ? 1.0 : -1.0) : Math.Sin(ph);
                double env = Math.Exp(-decay * t);
                double fade = Math.Min(1.0, (n - i) / 200.0);      // no click at the end of a note
                o.Add((short)(s * env * fade * vol * 32767));
            }
        }

        static short[] Clunk()
        {
            List<short> o = new List<short>();
            int n = Rate * 170 / 1000;
            double ph = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate;
                double f = 55 + 95 * Math.Exp(-t * 40);
                ph += 2 * Math.PI * f / Rate;
                double body = Math.Sin(ph) * Math.Exp(-t * 22);
                double click = (rnd.NextDouble() * 2 - 1) * Math.Exp(-t * 160);
                double s = 0.75 * body + 0.5 * click;
                o.Add((short)(Math.Max(-1.0, Math.Min(1.0, s)) * 0.9 * 32767));
            }
            return o.ToArray();
        }

        static short[] Build(string name)
        {
            List<short> o = new List<short>();
            switch (name)
            {
                case "clunk": return Clunk();
                case "blip": Note(o, 880, 1320, 45, 0.18, true, 3); break;
                case "back": Note(o, 440, 300, 90, 0.2, true, 2); break;
                case "ach":
                    Note(o, 1046.5, 1046.5, 100, 0.22, false, 2.5);
                    Note(o, 1318.5, 1318.5, 100, 0.22, false, 2.5);
                    Note(o, 1568.0, 1568.0, 360, 0.22, false, 4);
                    break;
                case "jingle":
                    Note(o, 523.25, 523.25, 90, 0.22, true, 2);
                    Note(o, 659.25, 659.25, 90, 0.22, true, 2);
                    Note(o, 783.99, 783.99, 90, 0.22, true, 2);
                    Note(o, 1046.5, 1046.5, 280, 0.22, true, 3);
                    break;
                default: return null;
            }
            return o.ToArray();
        }

        public static void Play(string name)
        {
            if (!On || broken) return;
            try
            {
                System.Media.SoundPlayer sp;
                if (!bank.TryGetValue(name, out sp))
                {
                    short[] pcm = Build(name);
                    if (pcm == null) return;
                    sp = new System.Media.SoundPlayer(new MemoryStream(Wav(pcm)));
                    sp.Load();
                    bank[name] = sp;
                }
                sp.Play();
            }
            catch (Exception ex)
            {
                broken = true;      // no sound device, etc. - log once and stop trying
                Data.Log("sound effects turned off for this session", ex);
            }
        }
    }

    // ------------------------------------------------------------------ run on start-up (current user only, no admin needed)
    static class Startup
    {
        const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValName = "FloppyArcade";

        static string Cmd()
        {
            return "\"" + Application.ExecutablePath + "\" /tray";
        }

        public static bool IsOn()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    return k != null && k.GetValue(ValName) != null;
                }
            }
            catch (Exception ex) { Data.Log("could not read start-up setting", ex); return false; }
        }

        public static void Set(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (on) k.SetValue(ValName, Cmd());
                    else k.DeleteValue(ValName, false);
                }
            }
            catch (Exception ex) { Data.Log("could not change start-up setting", ex); }
        }

        // if the exe was moved, keep the start-up entry pointing at it
        public static void Refresh()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                {
                    if (k == null) return;
                    string v = k.GetValue(ValName) as string;
                    if (v != null && v != Cmd()) k.SetValue(ValName, Cmd());
                }
            }
            catch (Exception ex) { Data.Log("could not refresh start-up entry", ex); }
        }
    }

    // ------------------------------------------------------------------ import from Steam / Epic / GOG
    class Found
    {
        public string Source;       // Steam, Epic or GOG
        public string Title;
        public string Path;         // what gets launched
        public string InstallDir;
        public string Exe;          // used for icon art
        public string Args;         // launch arguments (Riot games start through the Riot Client)
        public override string ToString() { return "[" + Source + "]  " + Title; }
    }

    [DataContract]
    public class EpicItem
    {
        [DataMember] public string DisplayName;
        [DataMember] public string InstallLocation;
        [DataMember] public string LaunchExecutable;
        [DataMember] public string CatalogNamespace;
        [DataMember] public string CatalogItemId;
        [DataMember] public string AppName;
        [DataMember] public bool bIsIncompleteInstall;
        [DataMember] public List<string> AppCategories;     // "games" for games; add-ons and tools differ
        [DataMember] public string MainGameAppName;         // differs from AppName for add-ons (DLC)
    }

    static class Importer
    {
        public static string Report = "";      // what each scanner found (or why not); shown in the import window
        static List<string> notes = new List<string>();

        public static List<Found> Scan()
        {
            List<Found> all = new List<Found>();
            notes = new List<string>();
            Step("Steam", all, ScanSteam);
            Step("Epic", all, ScanEpic);
            Step("GOG", all, ScanGog);
            Step("Riot", all, ScanRiot);
            Step("Ubisoft", all, ScanUbisoft);
            Step("EA", all, ScanEA);
            Step("Battle.net", all, ScanBlizzard);
            Step("HoYoverse", all, ScanHoyo);
            all.Sort(delegate(Found a, Found b) { return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase); });
            Report = string.Join(Environment.NewLine, notes.ToArray());
            return all;
        }

        static void Step(string name, List<Found> all, Action<List<Found>> scan)
        {
            int before = all.Count;
            try { scan(all); }
            catch (Exception ex)
            {
                Data.Log(name + " scan failed", ex);
                notes.Add(name + ": the scan failed (" + ex.Message + ")");
                return;
            }
            int n = all.Count - before;
            bool said = notes.Exists(delegate(string t) { return t.StartsWith(name + ":", StringComparison.Ordinal); });
            if (!said) notes.Add(name + ": " + (n == 0 ? "nothing found" : n + (n == 1 ? " game" : " games") + " found"));
        }

        static bool HasPath(List<Found> all, string path)
        {
            return all.Exists(delegate(Found f) { return string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase); });
        }

        // ---- helpers shared by the scanners
        class Uninst { public string Name, Publisher, InstallLocation, InstallPath, DisplayIcon; }

        // everything Windows lists under "installed apps" (machine and user, 64 and 32 bit)
        static List<Uninst> Uninstalls()
        {
            List<Uninst> res = new List<Uninst>();
            string[] paths = { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };
            RegistryKey[] hives = { Registry.LocalMachine, Registry.CurrentUser };
            foreach (RegistryKey hive in hives)
            {
                foreach (string path in paths)
                {
                    using (RegistryKey k = hive.OpenSubKey(path))
                    {
                        if (k == null) continue;
                        foreach (string sub in k.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey sk = k.OpenSubKey(sub))
                                {
                                    if (sk == null) continue;
                                    object sys = sk.GetValue("SystemComponent");
                                    if (sys != null && sys.ToString() == "1") continue;
                                    if (sk.GetValue("ParentKeyName") != null) continue;      // updates and patches
                                    Uninst u = new Uninst();
                                    u.Name = sk.GetValue("DisplayName") as string;
                                    if (string.IsNullOrEmpty(u.Name)) continue;
                                    u.Publisher = sk.GetValue("Publisher") as string;
                                    u.InstallLocation = sk.GetValue("InstallLocation") as string;
                                    u.InstallPath = sk.GetValue("InstallPath") as string;
                                    u.DisplayIcon = sk.GetValue("DisplayIcon") as string;
                                    res.Add(u);
                                }
                            }
                            catch (Exception) { }      // one unreadable entry must not stop the scan
                        }
                    }
                }
            }
            return res;
        }

        // the exe a "DisplayIcon" value points to ("C:\x\game.exe,0" or quoted), or null
        static string IconExe(string icon)
        {
            if (string.IsNullOrEmpty(icon)) return null;
            string t = icon.Trim();
            if (t.StartsWith("\""))
            {
                int q = t.IndexOf('"', 1);
                if (q > 0) t = t.Substring(1, q - 1);
            }
            else
            {
                int c = t.LastIndexOf(',');
                if (c > 0) t = t.Substring(0, c);
            }
            t = t.Trim().Trim('"');
            if (!t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            if (Regex.IsMatch(System.IO.Path.GetFileName(t), "(?i)unins|uninstall|setup|install")) return null;
            return File.Exists(t) ? t : null;
        }

        // the biggest exe in a folder (and its sub folders one level down) that does not look like a helper: almost always the game
        public static string BestExe(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            string best = null;
            long bestLen = -1;
            List<string> dirs = new List<string>();
            dirs.Add(dir);
            try { dirs.AddRange(Directory.GetDirectories(dir)); }
            catch (Exception) { }      // a folder we cannot list is simply skipped
            foreach (string d in dirs)
            {
                string[] exes;
                try { exes = Directory.GetFiles(d, "*.exe"); }
                catch (Exception) { continue; }
                foreach (string e in exes)
                {
                    string n = System.IO.Path.GetFileName(e);
                    if (Regex.IsMatch(n, "(?i)unins|setup|install|crash|report|redist|dxsetup|updater|helper|cef|notification")) continue;
                    long len;
                    try { len = new FileInfo(e).Length; }
                    catch (Exception) { continue; }
                    if (len > bestLen) { best = e; bestLen = len; }
                }
            }
            return best;
        }

        // other installed programs, for the "also list other installed programs" option: noisy, so the obvious non-games are filtered out
        public static List<Found> ScanPrograms()
        {
            List<Found> res = new List<Found>();
            Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            string noise = "(?i)redistributable|runtime|driver|update|hotfix|\\bsdk\\b|visual c\\+\\+|\\.net |webview|vulkan|framework|^microsoft |^windows |directx|codec|language pack|^steam$|epic games launcher|battle\\.net|ubisoft connect|gog galaxy|^ea app|riot client|discord|nvidia|geforce|^intel|^amd |realtek|chrome|firefox|edge|office|onedrive";
            string pubNoise = "(?i)^microsoft|nvidia|intel|advanced micro|realtek|adobe|google|mozilla|oracle|python|valve$";
            foreach (Uninst u in Uninstalls())
            {
                if (Regex.IsMatch(u.Name, noise) || Regex.IsMatch(u.Publisher ?? "", pubNoise)) continue;
                string exe = IconExe(u.DisplayIcon);
                if (exe == null) exe = BestExe(!string.IsNullOrEmpty(u.InstallLocation) ? u.InstallLocation : u.InstallPath);
                if (exe == null || seen.ContainsKey(exe)) continue;
                seen[exe] = true;
                Found fd = new Found();
                fd.Source = "Program";
                fd.Title = u.Name;
                fd.Path = exe;
                fd.Exe = exe;
                fd.InstallDir = System.IO.Path.GetDirectoryName(exe);
                res.Add(fd);
            }
            res.Sort(delegate(Found a, Found b) { return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase); });
            return res;
        }

        static void ScanSteam(List<Found> all)
        {
            string root = Data.SteamRoot();
            if (root == null) { notes.Add("Steam: Steam was not found on this PC"); return; }
            List<string> libs = new List<string>();
            libs.Add(root);
            string vdf = System.IO.Path.Combine(root, "steamapps\\libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                string txt = File.ReadAllText(vdf);
                foreach (Match m in Regex.Matches(txt, "\"path\"\\s+\"([^\"]+)\""))
                {
                    string p = m.Groups[1].Value.Replace("\\\\", "\\");
                    bool have = false;
                    foreach (string x in libs) if (string.Equals(x, p, StringComparison.OrdinalIgnoreCase)) have = true;
                    if (!have) libs.Add(p);
                }
            }
            foreach (string lib in libs)
            {
                string sa = System.IO.Path.Combine(lib, "steamapps");
                if (!Directory.Exists(sa)) continue;
                foreach (string f in Directory.GetFiles(sa, "appmanifest_*.acf"))
                {
                    try
                    {
                        string t = File.ReadAllText(f);
                        Match ma = Regex.Match(t, "\"appid\"\\s+\"(\\d+)\"");
                        Match mn = Regex.Match(t, "\"name\"\\s+\"([^\"]*)\"");
                        Match mi = Regex.Match(t, "\"installdir\"\\s+\"([^\"]*)\"");
                        int id;
                        if (!ma.Success || !mn.Success || !int.TryParse(ma.Groups[1].Value, out id)) continue;
                        string name = mn.Groups[1].Value;
                        if (id == 228980) continue;       // Steamworks Common Redistributables
                        if (name.StartsWith("Steamworks Common", StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase)) continue;
                        Found fd = new Found();
                        fd.Source = "Steam";
                        fd.Title = name;
                        fd.Path = "steam://rungameid/" + id;
                        if (mi.Success) fd.InstallDir = System.IO.Path.Combine(sa, "common\\" + mi.Groups[1].Value);
                        all.Add(fd);
                    }
                    catch (Exception ex) { Data.Log("steam manifest unreadable: " + f, ex); }
                }
            }
        }

        static void ScanEpic(List<Found> all)
        {
            List<string> dirs = new List<string>();
            dirs.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic\\EpicGamesLauncher\\Data\\Manifests"));
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher"))
                {
                    string ad = k == null ? null : k.GetValue("AppDataPath") as string;
                    if (!string.IsNullOrEmpty(ad)) dirs.Add(System.IO.Path.Combine(ad, "Manifests"));
                }
            }
            catch (Exception ex) { Data.Log("could not read the Epic launcher location", ex); }
            string dir = null;
            foreach (string d in dirs) if (Directory.Exists(d)) { dir = d; break; }
            if (dir == null) { notes.Add("Epic: the launcher data was not found (looked in " + string.Join(" and ", dirs.ToArray()) + ")"); return; }

            string[] files = Directory.GetFiles(dir, "*.item");
            int added = 0, skipped = 0, bad = 0;
            foreach (string f in files)
            {
                try
                {
                    EpicItem it;
                    using (FileStream fs = File.OpenRead(f))
                    {
                        it = (EpicItem)new DataContractJsonSerializer(typeof(EpicItem)).ReadObject(fs);
                    }
                    if (it == null || string.IsNullOrEmpty(it.DisplayName) || it.bIsIncompleteInstall) { skipped++; continue; }
                    // a game is anything in the "games" category; when a manifest has no categories, a launch exe is the sign
                    bool isGame = false;
                    bool addon = false;
                    if (it.AppCategories != null)
                    {
                        foreach (string c in it.AppCategories)
                        {
                            if (string.Equals(c, "games", StringComparison.OrdinalIgnoreCase)) isGame = true;
                            if (string.Equals(c, "addons", StringComparison.OrdinalIgnoreCase)) addon = true;
                        }
                    }
                    if (!isGame && !addon && !string.IsNullOrEmpty(it.LaunchExecutable)) isGame = true;
                    if (!isGame) { skipped++; continue; }
                    if (!string.IsNullOrEmpty(it.MainGameAppName) && !string.IsNullOrEmpty(it.AppName)
                        && !string.Equals(it.MainGameAppName, it.AppName, StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }      // DLC
                    Found fd = new Found();
                    fd.Source = "Epic";
                    fd.Title = it.DisplayName;
                    fd.InstallDir = it.InstallLocation;
                    if (!string.IsNullOrEmpty(it.InstallLocation) && !string.IsNullOrEmpty(it.LaunchExecutable))
                        fd.Exe = System.IO.Path.Combine(it.InstallLocation, it.LaunchExecutable);
                    if (!string.IsNullOrEmpty(it.CatalogNamespace) && !string.IsNullOrEmpty(it.CatalogItemId) && !string.IsNullOrEmpty(it.AppName))
                        fd.Path = "com.epicgames.launcher://apps/" + it.CatalogNamespace + "%3A" + it.CatalogItemId + "%3A" + it.AppName + "?action=launch&silent=true";
                    else
                        fd.Path = fd.Exe;
                    if (string.IsNullOrEmpty(fd.Path)) { skipped++; continue; }
                    all.Add(fd);
                    added++;
                }
                catch (Exception ex) { bad++; Data.Log("epic manifest unreadable: " + f, ex); }
            }
            notes.Add("Epic: " + files.Length + " manifest files, " + added + " games found, " + skipped + " skipped (add-ons, tools, unfinished installs)" + (bad > 0 ? ", " + bad + " unreadable (see the error log)" : ""));
        }

        static void ScanGog(List<Found> all)
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
            {
                if (k == null) { notes.Add("GOG: GOG Galaxy was not found on this PC"); return; }
                foreach (string sub in k.GetSubKeyNames())
                {
                    using (RegistryKey gk = k.OpenSubKey(sub))
                    {
                        if (gk == null) continue;
                        string title = gk.GetValue("gameName") as string;
                        string exe = gk.GetValue("exe") as string;
                        string dir = gk.GetValue("path") as string;
                        if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(exe)) continue;
                        Found fd = new Found();
                        fd.Source = "GOG";
                        fd.Title = title;
                        fd.Path = exe;
                        fd.Exe = exe;
                        fd.InstallDir = dir;
                        all.Add(fd);
                    }
                }
            }
        }

        // ---- Riot Games: Valorant, League of Legends, ... start through the Riot Client with arguments
        static void ScanRiot(List<Found> all)
        {
            string rg = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games");
            if (!Directory.Exists(rg)) { notes.Add("Riot: Riot Games was not found on this PC"); return; }
            string client = null;
            string inst = System.IO.Path.Combine(rg, "RiotClientInstalls.json");
            if (File.Exists(inst))
            {
                string t = File.ReadAllText(inst);
                string[] keys = { "rc_live", "rc_default" };
                foreach (string key in keys)
                {
                    Match m = Regex.Match(t, "\"" + key + "\"\\s*:\\s*\"([^\"]+)\"");
                    if (!m.Success) continue;
                    string pth = m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\/", "/");
                    if (File.Exists(pth)) { client = pth; break; }
                }
            }
            if (client == null) { notes.Add("Riot: the Riot Client was not found (RiotClientInstalls.json is missing or points to a missing file)"); return; }
            string meta = System.IO.Path.Combine(rg, "Metadata");
            int n = 0;
            if (Directory.Exists(meta))
            {
                foreach (string dir in Directory.GetDirectories(meta))
                {
                    string name = System.IO.Path.GetFileName(dir);              // for example valorant.live
                    int dot = name.LastIndexOf('.');
                    if (dot <= 0) continue;
                    string product = name.Substring(0, dot), patch = name.Substring(dot + 1);
                    if (product == "riot_client") continue;
                    string[] ys = Directory.GetFiles(dir, "*.product_settings.yaml");
                    if (ys.Length == 0) continue;
                    Match mp = Regex.Match(File.ReadAllText(ys[0]), "product_install_full_path:\\s*\"?([^\"\\r\\n]+)\"?");
                    string installDir = mp.Success ? mp.Groups[1].Value.Trim().Replace('/', '\\') : null;
                    if (installDir == null || !Directory.Exists(installDir)) continue;       // left over from an uninstalled game
                    string title = product == "valorant" ? "VALORANT" : product == "league_of_legends" ? "League of Legends" : product == "bacon" ? "Legends of Runeterra" : product.Replace('_', ' ');
                    Found fd = new Found();
                    fd.Source = "Riot";
                    fd.Title = title;
                    fd.Path = client;
                    fd.Exe = client;
                    fd.Args = "--launch-product=" + product + " --launch-patchline=" + patch;
                    fd.InstallDir = installDir;
                    all.Add(fd);
                    n++;
                }
            }
            notes.Add("Riot: " + n + (n == 1 ? " game" : " games") + " found");
        }

        // ---- Ubisoft Connect: installs are listed in the registry and start with a uplay:// link
        static void ScanUbisoft(List<Found> all)
        {
            string[] keys = { @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs", @"SOFTWARE\Ubisoft\Launcher\Installs" };
            int n = 0;
            foreach (string kp in keys)
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(kp))
                {
                    if (k == null) continue;
                    foreach (string id in k.GetSubKeyNames())
                    {
                        using (RegistryKey gk = k.OpenSubKey(id))
                        {
                            if (gk == null) continue;
                            string dir = gk.GetValue("InstallDir") as string;
                            int gid;
                            if (string.IsNullOrEmpty(dir) || !int.TryParse(id, out gid)) continue;
                            dir = dir.Replace('/', '\\').TrimEnd('\\');
                            if (!Directory.Exists(dir)) continue;
                            string link = "uplay://launch/" + gid + "/0";
                            if (HasPath(all, link)) continue;
                            Found fd = new Found();
                            fd.Source = "Ubisoft";
                            fd.Title = System.IO.Path.GetFileName(dir);
                            fd.InstallDir = dir;
                            fd.Exe = BestExe(dir);
                            fd.Path = link;
                            all.Add(fd);
                            n++;
                        }
                    }
                }
            }
            if (n == 0) notes.Add("Ubisoft: no Ubisoft Connect games found");
        }

        // ---- EA app: older EA games are registered with their install folder
        static void ScanEA(List<Found> all)
        {
            string[] keys = { @"SOFTWARE\WOW6432Node\EA Games", @"SOFTWARE\EA Games", @"SOFTWARE\WOW6432Node\Electronic Arts" };
            int n = 0;
            foreach (string kp in keys)
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(kp))
                {
                    if (k == null) continue;
                    foreach (string sub in k.GetSubKeyNames())
                    {
                        using (RegistryKey gk = k.OpenSubKey(sub))
                        {
                            if (gk == null) continue;
                            string dir = (gk.GetValue("Install Dir") ?? gk.GetValue("InstallDir")) as string;
                            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                            string exe = BestExe(dir);
                            if (exe == null || HasPath(all, exe)) continue;
                            Found fd = new Found();
                            fd.Source = "EA";
                            fd.Title = sub;
                            fd.Path = exe;
                            fd.Exe = exe;
                            fd.InstallDir = dir;
                            all.Add(fd);
                            n++;
                        }
                    }
                }
            }
            if (n == 0) notes.Add("EA: no EA games found (games installed with the newer EA app may only appear under 'other installed programs')");
        }

        // ---- Battle.net: Blizzard games are listed in Windows' installed apps
        static void ScanBlizzard(List<Found> all)
        {
            int n = 0;
            foreach (Uninst u in Uninstalls())
            {
                if (!Regex.IsMatch(u.Publisher ?? "", "(?i)blizzard")) continue;
                if (Regex.IsMatch(u.Name, "(?i)^battle\\.net")) continue;
                string exe = BestExe(!string.IsNullOrEmpty(u.InstallLocation) ? u.InstallLocation : u.InstallPath);
                if (exe == null || HasPath(all, exe)) continue;
                Found fd = new Found();
                fd.Source = "Battle.net";
                fd.Title = u.Name;
                fd.Path = exe;
                fd.Exe = exe;
                fd.InstallDir = System.IO.Path.GetDirectoryName(exe);
                all.Add(fd);
                n++;
            }
            if (n == 0) notes.Add("Battle.net: no Blizzard games found");
        }

        // ---- HoYoverse: Genshin Impact, Honkai: Star Rail, Zenless Zone Zero ... are found by their exe names
        static void FindNamed(string root, Dictionary<string, string> known, int depth, List<string[]> hits)
        {
            if (depth < 0 || !Directory.Exists(root)) return;
            try
            {
                foreach (string f in Directory.GetFiles(root, "*.exe"))
                {
                    string t;
                    if (known.TryGetValue(System.IO.Path.GetFileName(f).ToLowerInvariant(), out t)) hits.Add(new string[] { f, t });
                }
                foreach (string d in Directory.GetDirectories(root)) FindNamed(d, known, depth - 1, hits);
            }
            catch (Exception) { }      // protected folders are skipped
        }

        static void ScanHoyo(List<Found> all)
        {
            Dictionary<string, string> known = new Dictionary<string, string>();
            known["genshinimpact.exe"] = "Genshin Impact";
            known["yuanshen.exe"] = "Genshin Impact";
            known["starrail.exe"] = "Honkai: Star Rail";
            known["zenlesszonezero.exe"] = "Zenless Zone Zero";
            known["bh3.exe"] = "Honkai Impact 3rd";
            List<string> roots = new List<string>();
            foreach (Uninst u in Uninstalls())
            {
                if (!Regex.IsMatch((u.Name ?? "") + " " + (u.Publisher ?? ""), "(?i)genshin|star rail|zenless|honkai|hoyoplay|mihoyo|hoyoverse|cognosphere")) continue;
                if (!string.IsNullOrEmpty(u.InstallLocation)) roots.Add(u.InstallLocation);
                if (!string.IsNullOrEmpty(u.InstallPath)) roots.Add(u.InstallPath);
                string ie = IconExe(u.DisplayIcon);
                if (ie != null) roots.Add(System.IO.Path.GetDirectoryName(ie));
            }
            foreach (DriveInfo di in DriveInfo.GetDrives())
            {
                if (di.DriveType != DriveType.Fixed) continue;
                string r = di.RootDirectory.FullName;
                string[] names = { "HoYoPlay", "Program Files\\HoYoPlay", "Genshin Impact", "Program Files\\Genshin Impact", "Star Rail", "Program Files\\Star Rail" };
                foreach (string nm in names) roots.Add(System.IO.Path.Combine(r, nm));
            }
            List<string[]> hits = new List<string[]>();
            foreach (string root in roots) FindNamed(root, known, 3, hits);
            int n = 0;
            foreach (string[] h in hits)
            {
                if (HasPath(all, h[0])) continue;
                Found fd = new Found();
                fd.Source = "HoYoverse";
                fd.Title = h[1];
                fd.Path = h[0];
                fd.Exe = h[0];
                fd.InstallDir = System.IO.Path.GetDirectoryName(h[0]);
                all.Add(fd);
                n++;
            }
            if (n == 0) notes.Add("HoYoverse: no HoYoverse games found");
        }
    }

    class ImportForm : Form
    {
        public List<Found> Chosen = new List<Found>();
        List<Found> items;       // games found in the launchers
        List<Found> extra;       // other installed programs (optional)
        List<Found> shown = new List<Found>();
        CheckedListBox list;
        CheckBox cOther;

        public ImportForm(List<Found> found, List<Found> others)
        {
            items = found;
            extra = others;
            Text = "Import games";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 540);
            BackColor = Ui.Bg; ForeColor = Ui.Text;

            Label l = Ui.MakeLabel("Tick the games to add to your library. Art is fetched automatically where possible.", 24, 20);
            Controls.Add(l);
            list = new CheckedListBox();
            list.SetBounds(24, 52, 512, 364);
            list.BackColor = Ui.Panel2; list.ForeColor = Ui.Text;
            list.BorderStyle = BorderStyle.FixedSingle;
            list.CheckOnClick = true;
            list.Font = new Font("Segoe UI", 10f);
            Controls.Add(list);

            Button bAll = Ui.MakeBtn("Select all", 24, 428, 110, 32, false);
            Button bNone = Ui.MakeBtn("Select none", 142, 428, 110, 32, false);
            bAll.Click += delegate { for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, true); };
            bNone.Click += delegate { for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, false); };
            Controls.Add(bAll); Controls.Add(bNone);

            cOther = new CheckBox();
            cOther.Text = "Also list other installed programs (" + extra.Count + ")";
            cOther.SetBounds(270, 434, 270, 24);
            cOther.ForeColor = Ui.Text; cOther.BackColor = Ui.Bg;
            cOther.Checked = items.Count == 0;
            cOther.CheckedChanged += delegate { Rebuild(); };
            Controls.Add(cOther);

            Button bInfo = Ui.MakeBtn("Scan details...", 24, 492, 130, 32, false);
            bInfo.Click += delegate { MessageBox.Show(this, Importer.Report, "What each launcher scan found"); };
            Controls.Add(bInfo);

            Button ok = Ui.MakeBtn("Import", 330, 492, 116, 32, true);
            Button cancel = Ui.MakeBtn("Cancel", 454, 492, 82, 32, false);
            ok.Click += delegate
            {
                for (int i = 0; i < shown.Count; i++)
                    if (list.GetItemChecked(i)) Chosen.Add(shown[i]);
                DialogResult = DialogResult.OK;
            };
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            Rebuild();
        }

        void Rebuild()
        {
            // keep the ticks the user already made
            Dictionary<Found, bool> ticked = new Dictionary<Found, bool>();
            for (int i = 0; i < shown.Count; i++) ticked[shown[i]] = list.GetItemChecked(i);
            shown = new List<Found>(items);
            if (cOther.Checked) shown.AddRange(extra);
            list.Items.Clear();
            foreach (Found f in shown)
            {
                bool was;
                list.Items.Add(f.ToString(), ticked.TryGetValue(f, out was) && was);
            }
        }
    }

    // ------------------------------------------------------------------ game page info (synopsis, achievements) from the Steam store
    [DataContract]
    public class GameInfo
    {
        [DataMember] public string Synopsis;
        [DataMember] public string Developer;
        [DataMember] public string Released;
        [DataMember] public string Genres;
        [DataMember] public int AchTotal;
        [DataMember] public List<string> Ach;     // a sample of the achievements (the store only lists some)
        [DataMember] public int SteamId;
        [DataMember] public bool Matched;         // true when found by title instead of a steam:// link
        [DataMember] public List<AchDetail> AchFull;   // the full list (needs a Steam API key); null = not fetched
        [DataMember] public string UnlockStatus;       // ok, private, none, error (null = not checked)
        [DataMember] public string Source;             // null/Steam, or RAWG
        [DataMember] public string MatchName;          // RAWG: the name it was matched to when that was not an exact title match
    }

    [DataContract]
    public class AchDetail
    {
        [DataMember] public string Name;
        [DataMember] public string Desc;
        [DataMember] public bool Hidden;
        [DataMember] public double Percent;       // share of all players who unlocked it; -1 = unknown
        [DataMember] public string Id;            // Steam's internal name for it
        [DataMember] public string Icon;          // icon address
        [DataMember] public bool Unlocked;
        [DataMember] public long UnlockTime;      // unix seconds
    }

    // shapes of Steam's Web API replies (only the parts we read)
    [DataContract] public class SchemaReply { [DataMember] public SchemaGame game; }
    [DataContract] public class SchemaGame { [DataMember] public SchemaStats availableGameStats; }
    [DataContract] public class SchemaStats { [DataMember] public List<SchemaAch> achievements; }
    [DataContract]
    public class SchemaAch
    {
        [DataMember] public string name;
        [DataMember] public string displayName;
        [DataMember] public int hidden;
        [DataMember] public string description;
        [DataMember] public string icon;
    }
    [DataContract] public class PlayerReply { [DataMember] public PlayerStats playerstats; }
    [DataContract]
    public class PlayerStats
    {
        [DataMember] public bool success;
        [DataMember] public string error;
        [DataMember] public List<PlayerAch> achievements;
    }
    [DataContract]
    public class PlayerAch
    {
        [DataMember] public string apiname;
        [DataMember] public int achieved;
        [DataMember] public long unlocktime;
        [DataMember] public string description;
    }
    [DataContract] public class PctReply { [DataMember] public PctBlock achievementpercentages; }
    [DataContract] public class PctBlock { [DataMember] public List<PctItem> achievements; }
    [DataContract] public class PctItem { [DataMember] public string name; [DataMember] public double percent; }

    // the Steam API key and ID, kept encrypted for this Windows user in their own file (so backups never contain them)
    static class Secrets
    {
        public static string SteamKey = "";
        public static string SteamId = "";
        public static string RawgKey = "";
        public static bool HasSteam { get { return SteamKey.Length > 0; } }
        public static bool HasRawg { get { return RawgKey.Length > 0; } }

        static string FileName() { return System.IO.Path.Combine(Data.Dir, "steam.cfg"); }

        public static void Load()
        {
            try
            {
                string f = FileName();
                if (!File.Exists(f)) return;
                byte[] raw = Convert.FromBase64String(File.ReadAllText(f).Trim());
                byte[] plain = System.Security.Cryptography.ProtectedData.Unprotect(raw, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                string[] p = System.Text.Encoding.UTF8.GetString(plain).Split('\n');
                SteamKey = p.Length > 0 ? p[0].Trim() : "";
                SteamId = p.Length > 1 ? p[1].Trim() : "";
                RawgKey = p.Length > 2 ? p[2].Trim() : "";
            }
            catch (Exception ex)
            {
                Data.Log("could not read the saved Steam key", ex);
                SteamKey = ""; SteamId = ""; RawgKey = "";
            }
        }

        public static void Set(string key, string id, string rawg)
        {
            SteamKey = (key ?? "").Trim();
            SteamId = (id ?? "").Trim();
            RawgKey = (rawg ?? "").Trim();
            try
            {
                Directory.CreateDirectory(Data.Dir);
                if (SteamKey.Length == 0 && SteamId.Length == 0 && RawgKey.Length == 0)
                {
                    if (File.Exists(FileName())) File.Delete(FileName());
                    return;
                }
                byte[] plain = System.Text.Encoding.UTF8.GetBytes(SteamKey + "\n" + SteamId + "\n" + RawgKey);
                byte[] raw = System.Security.Cryptography.ProtectedData.Protect(plain, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                File.WriteAllText(FileName(), Convert.ToBase64String(raw));
            }
            catch (Exception ex) { Data.Log("could not save the Steam key", ex); }
        }
    }

    // shapes of RAWG's replies (only the parts we read)
    [DataContract] public class RawgSearch { [DataMember] public List<RawgItem> results; }
    [DataContract] public class RawgItem { [DataMember] public int id; [DataMember] public string name; [DataMember] public int added; [DataMember] public string released; }
    [DataContract] public class RawgNamed { [DataMember] public string name; }
    [DataContract]
    public class RawgGame
    {
        [DataMember] public string description_raw;
        [DataMember] public string released;
        [DataMember] public List<RawgNamed> developers;
        [DataMember] public List<RawgNamed> genres;
    }

    // shapes of the Steam store's replies (only the parts we read)
    [DataContract] public class SdWrap { [DataMember] public bool success; [DataMember] public SdData data; }
    [DataContract]
    public class SdData
    {
        [DataMember] public string short_description;
        [DataMember] public List<string> developers;
        [DataMember] public List<SdGenre> genres;
        [DataMember] public SdRelease release_date;
        [DataMember] public SdAch achievements;
    }
    [DataContract] public class SdGenre { [DataMember] public string description; }
    [DataContract] public class SdRelease { [DataMember] public string date; }
    [DataContract] public class SdAch { [DataMember] public int total; [DataMember] public List<SdAchItem> highlighted; }
    [DataContract] public class SdAchItem { [DataMember] public string name; }
    [DataContract] public class SearchResult { [DataMember] public List<SearchItem> items; }
    [DataContract] public class SearchItem { [DataMember] public int id; [DataMember] public string name; }

    static class StoreInfo
    {
        class TimedClient : System.Net.WebClient
        {
            protected override System.Net.WebRequest GetWebRequest(Uri address)
            {
                System.Net.WebRequest r = base.GetWebRequest(address);
                if (r != null) r.Timeout = 10000;
                return r;
            }
        }

        static string InfoDir() { return System.IO.Path.Combine(Data.Dir, "info"); }
        static string FileFor(Game g) { return System.IO.Path.Combine(InfoDir(), g.Id + ".json"); }

        // the copy saved on this PC, or null
        public static GameInfo Load(Game g)
        {
            try
            {
                string f = FileFor(g);
                if (!File.Exists(f)) return null;
                using (FileStream fs = File.OpenRead(f))
                {
                    return (GameInfo)new DataContractJsonSerializer(typeof(GameInfo)).ReadObject(fs);
                }
            }
            catch (Exception ex) { Data.Log("could not read saved game info", ex); return null; }
        }

        public static void Save(Game g, GameInfo gi)
        {
            try
            {
                Directory.CreateDirectory(InfoDir());
                using (FileStream fs = File.Create(FileFor(g)))
                {
                    new DataContractJsonSerializer(typeof(GameInfo)).WriteObject(fs, gi);
                }
            }
            catch (Exception ex) { Data.Log("could not save game info", ex); }
        }

        static string Get(string url)
        {
            try { System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; }   // TLS 1.2
            catch (Exception ex) { Data.Log("could not enable TLS 1.2", ex); }
            using (TimedClient wc = new TimedClient())
            {
                wc.Encoding = System.Text.Encoding.UTF8;
                wc.Headers[System.Net.HttpRequestHeader.UserAgent] = "FloppyArcade";
                return wc.DownloadString(url);
            }
        }

        static string Clean(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            string t = Regex.Replace(html, "<[^>]*>", " ");
            t = System.Net.WebUtility.HtmlDecode(t);
            return Regex.Replace(t, "\\s+", " ").Trim();
        }

        // the full achievement list from Steam's Web API (needs the API key); percentages are a bonus and may be missing
        static List<AchDetail> FetchSchema(int appId)
        {
            string js = Get("https://api.steampowered.com/ISteamUserStats/GetSchemaForGame/v2/?key=" + Uri.EscapeDataString(Secrets.SteamKey) + "&appid=" + appId + "&l=english");
            SchemaReply sr;
            using (MemoryStream ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(js)))
            {
                sr = (SchemaReply)new DataContractJsonSerializer(typeof(SchemaReply)).ReadObject(ms);
            }
            List<AchDetail> list = new List<AchDetail>();
            if (sr == null || sr.game == null || sr.game.availableGameStats == null || sr.game.availableGameStats.achievements == null) return list;

            Dictionary<string, double> pct = new Dictionary<string, double>();
            try
            {
                string pj = Get("https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v0002/?gameid=" + appId);
                PctReply pr;
                using (MemoryStream ms2 = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(pj)))
                {
                    pr = (PctReply)new DataContractJsonSerializer(typeof(PctReply)).ReadObject(ms2);
                }
                if (pr != null && pr.achievementpercentages != null && pr.achievementpercentages.achievements != null)
                    foreach (PctItem it in pr.achievementpercentages.achievements)
                        if (it != null && it.name != null) pct[it.name] = it.percent;
            }
            catch (Exception ex) { Data.Log("could not fetch achievement percentages", ex); }

            foreach (SchemaAch a in sr.game.availableGameStats.achievements)
            {
                if (a == null) continue;
                AchDetail d = new AchDetail();
                d.Name = string.IsNullOrEmpty(a.displayName) ? a.name : Clean(a.displayName);
                d.Desc = Clean(a.description);
                d.Hidden = a.hidden != 0;
                d.Id = a.name;
                d.Icon = a.icon;
                if (!string.IsNullOrEmpty(d.Icon) && !d.Icon.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    d.Icon = "https://cdn.fastly.steamstatic.com/steamcommunity/public/images/apps/" + appId + "/" + d.Icon + ".jpg";
                double p;
                d.Percent = (a.name != null && pct.TryGetValue(a.name, out p)) ? p : -1;
                list.Add(d);
            }
            return list;
        }

        public static string IconFile(int appId, AchDetail a)
        {
            string name = Regex.Replace(a.Id ?? "x", "[^A-Za-z0-9_-]", "_");
            return System.IO.Path.Combine(System.IO.Path.Combine(System.IO.Path.Combine(InfoDir(), "icons"), appId.ToString()), name + ".jpg");
        }

        public static void DownloadIcon(int appId, AchDetail a)
        {
            if (string.IsNullOrEmpty(a.Icon)) return;
            string f = IconFile(appId, a);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f));
            try { System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; }
            catch (Exception ex) { Data.Log("could not enable TLS 1.2", ex); }
            // Steam serves the same picture from several hosts; if one answers 404, try the others
            List<string> urls = new List<string>();
            urls.Add(a.Icon);
            Match hm = Regex.Match(a.Icon, "^https?://[^/]+(/steamcommunity/public/images/apps/.+)$");
            if (hm.Success)
            {
                string tail = hm.Groups[1].Value;
                urls.Add("https://cdn.cloudflare.steamstatic.com" + tail);
                urls.Add("https://cdn.akamai.steamstatic.com" + tail);
                urls.Add("https://media.steampowered.com" + tail);
            }
            byte[] d = null;
            Exception last = null;
            using (TimedClient wc = new TimedClient())
            {
                foreach (string url in urls)
                {
                    try { d = wc.DownloadData(url); break; }
                    catch (System.Net.WebException wex) { last = wex; }
                }
            }
            if (d == null) throw last ?? new IOException("no icon address worked");
            File.WriteAllBytes(f, d);
        }

        // marks which achievements the player has unlocked; needs the API key and Steam ID.
        // Returns the status (also kept in gi.UnlockStatus): ok, private, none, or null when it cannot be asked.
        public static string FetchUnlocks(GameInfo gi)
        {
            if (gi.AchFull == null || gi.SteamId <= 0 || !Secrets.HasSteam || Secrets.SteamId.Length == 0) return null;
            string js;
            try
            {
                js = Get("https://api.steampowered.com/ISteamUserStats/GetPlayerAchievements/v0001/?appid=" + gi.SteamId + "&key=" + Uri.EscapeDataString(Secrets.SteamKey) + "&steamid=" + Uri.EscapeDataString(Secrets.SteamId) + "&l=english");
            }
            catch (System.Net.WebException wex)
            {
                System.Net.HttpWebResponse r = wex.Response as System.Net.HttpWebResponse;
                if (r != null && r.StatusCode == System.Net.HttpStatusCode.Forbidden) { gi.UnlockStatus = "private"; return gi.UnlockStatus; }
                if (r != null && r.StatusCode == System.Net.HttpStatusCode.BadRequest) { gi.UnlockStatus = "none"; return gi.UnlockStatus; }
                throw;
            }
            PlayerReply pr;
            using (MemoryStream ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(js)))
            {
                pr = (PlayerReply)new DataContractJsonSerializer(typeof(PlayerReply)).ReadObject(ms);
            }
            if (pr == null || pr.playerstats == null || !pr.playerstats.success || pr.playerstats.achievements == null)
            {
                string e = (pr != null && pr.playerstats != null) ? pr.playerstats.error : null;
                gi.UnlockStatus = (e != null && e.IndexOf("not public", StringComparison.OrdinalIgnoreCase) >= 0) ? "private" : "none";
                return gi.UnlockStatus;
            }
            Dictionary<string, PlayerAch> by = new Dictionary<string, PlayerAch>();
            foreach (PlayerAch p in pr.playerstats.achievements)
                if (p != null && p.apiname != null) by[p.apiname] = p;
            foreach (AchDetail a in gi.AchFull)
            {
                PlayerAch pa;
                if (a.Id != null && by.TryGetValue(a.Id, out pa))
                {
                    a.Unlocked = pa.achieved == 1;
                    a.UnlockTime = pa.unlocktime;
                    // an unlocked hidden achievement shows its real description
                    if (a.Unlocked && string.IsNullOrEmpty(a.Desc) && !string.IsNullOrEmpty(pa.description)) a.Desc = Clean(pa.description);
                }
            }
            gi.UnlockStatus = "ok";
            return gi.UnlockStatus;
        }

        static string Norm(string t) { return Regex.Replace((t ?? "").ToLowerInvariant(), "[^a-z0-9]", ""); }

        static string Shorten(string t, int max)
        {
            if (string.IsNullOrEmpty(t)) return "";
            t = t.Replace("\r\n", "\n").Trim();
            t = Regex.Replace(t, "\n{3,}", "\n\n");
            if (t.Length <= max) return t;
            string cut = t.Substring(0, max);
            int dot = Math.Max(cut.LastIndexOf(". ", StringComparison.Ordinal), cut.LastIndexOf(".\n", StringComparison.Ordinal));
            if (dot > max / 2) return cut.Substring(0, dot + 1);
            return cut.TrimEnd() + "...";
        }

        // RAWG sometimes has scraped website text (menus, cookie banners) as a game's description. Spot that.
        static bool LooksLikeJunk(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            string low = t.ToLowerInvariant();
            if (low.Contains("cookie") || low.Contains("privacy policy") || low.Contains("terms of use")) return true;
            string[] lines = t.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 8) return false;
            int sentences = 0;
            foreach (string ln in lines)
            {
                string x = ln.Trim();
                if (x.EndsWith(".") || x.EndsWith("!") || x.EndsWith("?")) sentences++;
            }
            return sentences * 5 < lines.Length;
        }

        static RawgGame GetRawgGame(int id, string key)
        {
            string dj = Get("https://api.rawg.io/api/games/" + id + "?key=" + key);
            using (MemoryStream ms2 = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(dj)))
            {
                return (RawgGame)new DataContractJsonSerializer(typeof(RawgGame)).ReadObject(ms2);
            }
        }

        static GameInfo BuildRawgInfo(RawgGame rg, string matchName, bool junk)
        {
            GameInfo gi = new GameInfo();
            gi.Source = "RAWG";
            gi.MatchName = matchName;
            gi.Synopsis = junk ? "" : Shorten(rg.description_raw, 1500);
            gi.Released = rg.released;
            if (rg.developers != null)
            {
                List<string> ds = new List<string>();
                foreach (RawgNamed x in rg.developers) if (x != null && !string.IsNullOrEmpty(x.name)) ds.Add(x.name);
                gi.Developer = string.Join(", ", ds.ToArray());
            }
            if (rg.genres != null)
            {
                List<string> gs = new List<string>();
                foreach (RawgNamed x in rg.genres) if (x != null && !string.IsNullOrEmpty(x.name)) gs.Add(x.name);
                gi.Genres = string.Join(", ", gs.ToArray());
            }
            gi.Ach = new List<string>();
            return gi;
        }

        // the entry chosen with "Wrong match?"
        static GameInfo FetchRawgById(int id)
        {
            if (!Secrets.HasRawg || id <= 0) return null;
            RawgGame rg = GetRawgGame(id, Uri.EscapeDataString(Secrets.RawgKey));
            if (rg == null) return null;
            return BuildRawgInfo(rg, null, LooksLikeJunk(rg.description_raw));
        }

        // synopsis, developer, genres and release date from RAWG (needs the RAWG key); null when nothing matches
        static GameInfo FetchRawg(Game g)
        {
            if (!Secrets.HasRawg || string.IsNullOrEmpty(g.Title)) return null;
            string key = Uri.EscapeDataString(Secrets.RawgKey);
            string js = Get("https://api.rawg.io/api/games?key=" + key + "&search=" + Uri.EscapeDataString(g.Title) + "&page_size=10&search_precise=true");
            RawgSearch rs;
            using (MemoryStream ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(js)))
            {
                rs = (RawgSearch)new DataContractJsonSerializer(typeof(RawgSearch)).ReadObject(ms);
            }
            if (rs == null || rs.results == null || rs.results.Count == 0) return null;

            // exact title matches first (the most popular entry wins, RAWG has duplicates/fan entries), then the rest in RAWG's order
            List<RawgItem> exacts = new List<RawgItem>();
            List<RawgItem> others = new List<RawgItem>();
            foreach (RawgItem it in rs.results)
            {
                if (it == null || it.id <= 0) continue;
                if (Norm(it.name) == Norm(g.Title)) exacts.Add(it); else others.Add(it);
            }
            exacts.Sort(delegate(RawgItem a, RawgItem b) { return b.added.CompareTo(a.added); });
            List<RawgItem> order = new List<RawgItem>();
            order.AddRange(exacts);
            order.AddRange(others);
            if (order.Count == 0) return null;

            RawgItem pick = null;
            RawgGame rg = null;
            bool junkOnly = false;
            int tries = 0;
            foreach (RawgItem it in order)
            {
                if (tries++ >= 4) break;
                RawgGame cand = GetRawgGame(it.id, key);
                if (cand == null) continue;
                if (pick == null) { pick = it; rg = cand; }
                if (!LooksLikeJunk(cand.description_raw)) { pick = it; rg = cand; junkOnly = false; break; }
                junkOnly = true;
            }
            if (pick == null || rg == null) return null;
            return BuildRawgInfo(rg, Norm(pick.name) == Norm(g.Title) ? null : pick.name, junkOnly);
        }

        // ---- "Wrong match?": let the user pick the right game from RAWG and Steam search results
        public class InfoCandidate
        {
            public string Source;     // RAWG or Steam
            public int Id;
            public string Name;
            public string Detail;     // release year, how many RAWG users added it
        }

        // throws when every search failed; an empty list means nothing was found
        public static List<InfoCandidate> Search(string q)
        {
            List<InfoCandidate> res = new List<InfoCandidate>();
            Exception first = null;
            bool anyOk = false;
            if (Secrets.HasRawg)
            {
                try
                {
                    string js = Get("https://api.rawg.io/api/games?key=" + Uri.EscapeDataString(Secrets.RawgKey) + "&search=" + Uri.EscapeDataString(q) + "&page_size=12");
                    RawgSearch rs;
                    using (MemoryStream ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(js)))
                    {
                        rs = (RawgSearch)new DataContractJsonSerializer(typeof(RawgSearch)).ReadObject(ms);
                    }
                    anyOk = true;
                    if (rs != null && rs.results != null)
                    {
                        foreach (RawgItem it in rs.results)
                        {
                            if (it == null || it.id <= 0 || string.IsNullOrEmpty(it.name)) continue;
                            InfoCandidate c = new InfoCandidate();
                            c.Source = "RAWG"; c.Id = it.id; c.Name = it.name;
                            string yr = !string.IsNullOrEmpty(it.released) && it.released.Length >= 4 ? it.released.Substring(0, 4) : "";
                            c.Detail = (yr.Length > 0 ? yr + ", " : "") + it.added + " users";
                            res.Add(c);
                        }
                    }
                }
                catch (Exception ex) { first = ex; Data.Log("RAWG search failed", ex); }
            }
            try
            {
                string js2 = Get("https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(q) + "&l=english&cc=us");
                SearchResult sr;
                using (MemoryStream ms2 = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(js2)))
                {
                    sr = (SearchResult)new DataContractJsonSerializer(typeof(SearchResult)).ReadObject(ms2);
                }
                anyOk = true;
                if (sr != null && sr.items != null)
                {
                    int n = 0;
                    foreach (SearchItem it2 in sr.items)
                    {
                        if (it2 == null || it2.id <= 0 || string.IsNullOrEmpty(it2.name)) continue;
                        if (n++ >= 8) break;
                        InfoCandidate c2 = new InfoCandidate();
                        c2.Source = "Steam"; c2.Id = it2.id; c2.Name = it2.name; c2.Detail = "store page";
                        res.Add(c2);
                    }
                }
            }
            catch (Exception ex2) { if (first == null) first = ex2; Data.Log("Steam search failed", ex2); }
            if (!anyOk && first != null) throw first;
            return res;
        }

        // forget the saved copy (used after the match was changed)
        public static void Clear(Game g)
        {
            try { string f = FileFor(g); if (File.Exists(f)) File.Delete(f); }
            catch (Exception ex) { Data.Log("could not remove saved game info", ex); }
        }

        // Returns null when no matching store page exists. Throws when the web request itself fails.
        public static GameInfo Fetch(Game g)
        {
            if (g.InfoId > 0 && g.InfoSource == "RAWG") return FetchRawgById(g.InfoId);
            int id = (g.InfoId > 0 && g.InfoSource == "Steam") ? g.InfoId : Data.SteamAppId(g.Path);
            bool matched = false;
            if (id == 0)
            {
                // not a steam:// game: look for a Steam page with exactly the same title
                string js = Get("https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(g.Title ?? "") + "&l=english&cc=us");
                SearchResult sr;
                using (MemoryStream ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(js)))
                {
                    sr = (SearchResult)new DataContractJsonSerializer(typeof(SearchResult)).ReadObject(ms);
                }
                if (sr == null || sr.items == null) return FetchRawg(g);
                foreach (SearchItem it in sr.items)
                {
                    if (string.Equals(it.name, g.Title, StringComparison.OrdinalIgnoreCase)) { id = it.id; matched = true; break; }
                }
                if (id == 0) return FetchRawg(g);
            }

            string json = Get("https://store.steampowered.com/api/appdetails?appids=" + id + "&l=english");
            DataContractJsonSerializerSettings set = new DataContractJsonSerializerSettings();
            set.UseSimpleDictionaryFormat = true;
            Dictionary<string, SdWrap> d;
            using (MemoryStream ms2 = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
            {
                d = (Dictionary<string, SdWrap>)new DataContractJsonSerializer(typeof(Dictionary<string, SdWrap>), set).ReadObject(ms2);
            }
            if (d == null) return null;
            SdWrap w;
            if (!d.TryGetValue(id.ToString(), out w) || w == null || !w.success || w.data == null) return FetchRawg(g);

            GameInfo gi = new GameInfo();
            gi.SteamId = id;
            gi.Matched = matched;
            gi.Synopsis = Clean(w.data.short_description);
            if (w.data.developers != null) gi.Developer = string.Join(", ", w.data.developers.ToArray());
            if (w.data.release_date != null) gi.Released = w.data.release_date.date;
            if (w.data.genres != null)
            {
                List<string> gs = new List<string>();
                foreach (SdGenre x in w.data.genres)
                    if (x != null && !string.IsNullOrEmpty(x.description)) gs.Add(x.description);
                gi.Genres = string.Join(", ", gs.ToArray());
            }
            gi.Ach = new List<string>();
            if (w.data.achievements != null)
            {
                gi.AchTotal = w.data.achievements.total;
                if (w.data.achievements.highlighted != null)
                {
                    foreach (SdAchItem a in w.data.achievements.highlighted)
                        if (a != null && !string.IsNullOrEmpty(a.name)) gi.Ach.Add(Clean(a.name));
                }
            }
            if (Secrets.HasSteam)
            {
                try { gi.AchFull = FetchSchema(id); }
                catch (Exception ex) { Data.Log("could not fetch the full achievement list (check the Steam API key)", ex); }
                try { FetchUnlocks(gi); }
                catch (Exception ex2)
                {
                    Data.Log("could not read your unlocked achievements", ex2);
                    gi.UnlockStatus = "error";
                }
            }
            return gi;
        }
    }

    // ------------------------------------------------------------------ Xbox / XInput controller
    [StructLayout(LayoutKind.Sequential)]
    struct XGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XState
    {
        public uint dwPacketNumber;
        public XGamepad Gamepad;
    }

    static class XInput
    {
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        static extern uint GetState14(uint idx, out XState s);
        [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
        static extern uint GetState13(uint idx, out XState s);
        static int mode;     // 0 = not decided yet, 1 = xinput1_4, 2 = xinput1_3, 3 = no XInput available

        public static bool Get(int idx, out XState s)
        {
            s = new XState();
            if (mode == 3) return false;
            if (mode == 0 || mode == 1)
            {
                try { mode = 1; return GetState14((uint)idx, out s) == 0; }
                catch (DllNotFoundException) { mode = 2; }
                catch (EntryPointNotFoundException) { mode = 2; }
            }
            try { return GetState13((uint)idx, out s) == 0; }
            catch (DllNotFoundException) { mode = 3; }
            catch (EntryPointNotFoundException) { mode = 3; }
            return false;
        }
    }

    class Hit
    {
        public Rectangle R;
        public string K;
        public Game G;
    }

    class Surface : Panel
    {
        public Surface() { DoubleBuffered = true; }
    }

    // ------------------------------------------------------------------ add / edit game dialog
    class GameForm : Form
    {
        Game g;
        Func<Game, string> linkDisk;
        Func<string, string> prepareDisk;
        string diskId;
        Bitmap prevArt;
        TextBox tTitle, tPath, tArt, tTags, tArgs, tDir, tNotes, tProc;
        CheckBox cFull, cFav, cAdmin;
        ComboBox cShell;
        Label lDisk;
        Surface prev;
        string tempArt;
        public bool PrintAfter;      // the Print label button was used: save, then open the label window

        public GameForm(Game game, bool isNew, Func<Game, string> link, Func<string, string> prepare)
        {
            g = game; linkDisk = link; prepareDisk = prepare; diskId = game.DiskId;
            Text = isNew ? "Add game" : "Edit game";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(600, 760);
            BackColor = Ui.Bg; ForeColor = Ui.Text;

            Lbl("Title", 24, 20);
            tTitle = Txt(24, 42, 320); tTitle.Text = g.Title ?? "";
            Lbl("Game file (exe, shortcut, or a steam:// link)", 24, 84);
            tPath = Txt(24, 106, 250); tPath.Text = g.Path ?? "";
            Button bp = Btn("Browse", 282, 104, 62, false);
            bp.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "Games and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd|All files|*.*";
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    tPath.Text = d.FileName;
                    if (tTitle.Text.Trim().Length == 0) tTitle.Text = System.IO.Path.GetFileNameWithoutExtension(d.FileName);
                }
            };
            Lbl("Game art (optional) - Auto = Steam art or the exe's icon", 24, 148);
            tArt = Txt(24, 170, 196); tArt.Text = Data.ArtPath(g.Art);
            Button ba = Btn("Browse", 228, 168, 58, false);
            ba.Click += delegate
            {
                OpenFileDialog d = new OpenFileDialog();
                d.Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) tArt.Text = d.FileName;
            };
            Button bauto = Btn("Auto", 292, 168, 52, false);
            bauto.Click += delegate
            {
                string src = tPath.Text.Trim();
                if (src.Length == 0) { MessageBox.Show(this, "Choose the game file first.", "Floppy Arcade"); return; }
                Bitmap found = null;
                Cursor = Cursors.WaitCursor;
                try { found = Data.AutoArt(src, null); }
                finally { Cursor = Cursors.Default; }
                if (found == null)
                {
                    MessageBox.Show(this, "No art could be found for this game. You can still pick an image yourself with Browse.", "Floppy Arcade");
                    return;
                }
                tempArt = Data.TempArtFile(found);
                found.Dispose();
                tArt.Text = tempArt;
            };
            cFull = new CheckBox();
            cFull.Text = "Cover the whole disk with the art";
            cFull.SetBounds(24, 212, 320, 24); cFull.ForeColor = Ui.Text; cFull.Checked = g.FullArt;
            cFull.CheckedChanged += delegate { prev.Invalidate(); };
            Controls.Add(cFull);
            Lbl("Disk colour", 24, 252);
            cShell = new ComboBox();
            cShell.DropDownStyle = ComboBoxStyle.DropDownList;
            cShell.FlatStyle = FlatStyle.Flat;
            cShell.BackColor = Ui.Panel2; cShell.ForeColor = Ui.Text;
            cShell.SetBounds(24, 274, 150, 28);
            foreach (string n in Ui.ShellNames) cShell.Items.Add(n);
            cShell.SelectedIndex = Math.Max(0, Math.Min(g.Shell, Ui.ShellNames.Length - 1));
            cShell.SelectedIndexChanged += delegate { prev.Invalidate(); };
            Controls.Add(cShell);
            Lbl("Floppy link", 24, 318);
            lDisk = new Label();
            lDisk.AutoSize = true; lDisk.Left = 24; lDisk.Top = 340; lDisk.ForeColor = Ui.Text;
            lDisk.Font = new Font("Segoe UI", 9.5f);
            Controls.Add(lDisk);
            RefreshDisk();
            Button bl = Btn("Link to disk in drive", 24, 366, 160, false);
            bl.Click += delegate
            {
                string id = linkDisk(g);
                if (id != null) { diskId = id; RefreshDisk(); }
            };
            Button bprep = Btn("Prepare floppy", 192, 366, 152, false);
            bprep.Click += delegate
            {
                string id2 = prepareDisk(diskId);
                if (id2 != null) { diskId = id2; RefreshDisk(); }
            };

            cFav = new CheckBox();
            cFav.Text = "Favorite";
            cFav.SetBounds(372, 236, 204, 24); cFav.ForeColor = Ui.Text; cFav.Checked = g.Fav;
            Controls.Add(cFav);
            Lbl("Tags (comma separated)", 372, 270);
            tTags = Txt(372, 292, 204); tTags.Text = g.Tags ?? "";
            Label hint = Lbl("for example: co-op, couch, retro", 372, 324);
            hint.Font = new Font("Segoe UI", 8.5f);
            cAdmin = new CheckBox();
            cAdmin.Text = "Run as administrator";
            cAdmin.SetBounds(372, 352, 204, 24); cAdmin.ForeColor = Ui.Text; cAdmin.Checked = g.Admin;
            Controls.Add(cAdmin);

            Lbl("Command-line arguments (optional)", 24, 416);
            tArgs = Txt(24, 438, 552); tArgs.Text = g.Args ?? "";
            Lbl("Start in folder (optional - empty means the game's own folder)", 24, 480);
            tDir = Txt(24, 502, 480); tDir.Text = g.WorkDir ?? "";
            Button bd = Btn("Browse", 514, 500, 62, false);
            bd.Click += delegate
            {
                FolderBrowserDialog fd = new FolderBrowserDialog();
                if (fd.ShowDialog(this) == DialogResult.OK) tDir.Text = fd.SelectedPath;
            };

            Lbl("Process to watch for play time (optional, for example FortniteClient-Win64-Shipping)", 24, 548);
            tProc = Txt(24, 570, 552); tProc.Text = g.ProcName ?? "";

            Lbl("Your own synopsis or notes (shown on the game page, replaces the online text)", 24, 612);
            tNotes = Txt(24, 634, 552);
            tNotes.Multiline = true; tNotes.AcceptsReturn = true;
            tNotes.Height = 64; tNotes.ScrollBars = ScrollBars.Vertical;
            tNotes.Text = g.Notes ?? "";

            prev = new Surface();
            prev.SetBounds(372, 20, 204, 204);
            prev.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(Ui.Panel);
                Ui.DrawFloppy(e.Graphics, new Rectangle(10, 10, 184, 184), tTitle.Text, cShell.SelectedIndex, prevArt, cFull.Checked);
            };
            Controls.Add(prev);
            tTitle.TextChanged += delegate { prev.Invalidate(); };
            tArt.TextChanged += delegate { prevArt = Data.LoadFile(tArt.Text.Trim()); prev.Invalidate(); };
            prevArt = Data.LoadFile(tArt.Text.Trim());

            if (!isNew)
            {
                Button bPrint = Btn("Print label...", 24, 714, 130, false);
                bPrint.Click += delegate
                {
                    PrintAfter = true;
                    Commit();
                    if (DialogResult != DialogResult.OK) PrintAfter = false;
                };
            }
            Button ok = Btn("Save", 396, 714, 90, true);
            Button cancel = Btn("Cancel", 492, 714, 84, false);
            ok.Click += delegate { Commit(); };
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            AcceptButton = ok; CancelButton = cancel;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (tempArt != null)
            {
                try { if (File.Exists(tempArt)) File.Delete(tempArt); }
                catch (Exception ex) { Data.Log("could not remove temporary art file", ex); }
            }
        }

        void RefreshDisk()
        {
            lDisk.Text = diskId == null ? "Not linked to a floppy yet" : "Linked to disk " + diskId;
        }

        Label Lbl(string t, int x, int y)
        {
            Label l = Ui.MakeLabel(t, x, y);
            Controls.Add(l);
            return l;
        }

        TextBox Txt(int x, int y, int w)
        {
            TextBox t = new TextBox();
            t.SetBounds(x, y, w, 26);
            t.BackColor = Ui.Panel2; t.ForeColor = Ui.Text; t.BorderStyle = BorderStyle.FixedSingle;
            t.Font = new Font("Segoe UI", 10f);
            Controls.Add(t);
            return t;
        }

        Button Btn(string t, int x, int y, int w, bool primary)
        {
            Button b = Ui.MakeBtn(t, x, y, w, 32, primary);
            Controls.Add(b);
            return b;
        }

        void Commit()
        {
            string title = tTitle.Text.Trim();
            string path = tPath.Text.Trim();
            if (title.Length == 0) { MessageBox.Show(this, "Give the game a title.", "Floppy Arcade"); return; }
            if (path.Length == 0) { MessageBox.Show(this, "Choose the game file, or paste a steam:// link.", "Floppy Arcade"); return; }
            string dir = tDir.Text.Trim();
            if (dir.Length > 0 && !Directory.Exists(dir)) { MessageBox.Show(this, "The 'Start in folder' does not exist. Fix it or leave it empty.", "Floppy Arcade"); return; }
            string art = g.Art;
            string a = tArt.Text.Trim();
            if (a.Length == 0) art = null;
            else if (a != Data.ArtPath(g.Art))
            {
                try { art = Data.ImportArt(g.Id, a); }
                catch (Exception ex)
                {
                    Data.Log("could not import art " + a, ex);
                    MessageBox.Show(this, "Could not read that image.", "Floppy Arcade");
                    return;
                }
            }
            g.Title = title; g.Path = path; g.Art = art;
            g.FullArt = cFull.Checked; g.Shell = Math.Max(0, cShell.SelectedIndex);
            g.DiskId = diskId;
            g.Fav = cFav.Checked;
            g.Tags = Data.NormTags(tTags.Text);
            g.Args = tArgs.Text.Trim().Length == 0 ? null : tArgs.Text.Trim();
            g.WorkDir = dir.Length == 0 ? null : dir;
            g.Admin = cAdmin.Checked;
            string pn = tProc.Text.Trim();
            if (pn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) pn = pn.Substring(0, pn.Length - 4);
            g.ProcName = pn.Length == 0 ? null : pn;
            g.Notes = tNotes.Text.Trim().Length == 0 ? null : tNotes.Text.Trim();
            DialogResult = DialogResult.OK;
        }
    }

    // ------------------------------------------------------------------ achievement popup (a few seconds, never takes focus, clicks go through to the game)
    class AchToast : Form
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        const int FadeIn = 250, Hold = 5000, FadeOut = 500;
        const double Peak = 0.96;       // never fully opaque, so the window stays click-through
        MainForm.ToastData d;
        System.Windows.Forms.Timer tm;
        DateTime t0;

        public AchToast(MainForm.ToastData data)
        {
            d = data;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Ui.Panel;
            ClientSize = new Size(380, 88);
            DoubleBuffered = true;
            Opacity = 0.0;
            tm = new System.Windows.Forms.Timer();
            tm.Interval = 30;
            tm.Tick += OnTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x20 | 0x80000;     // no-activate, tool window, click-through, layered
                return cp;
            }
        }

        public void ShowToast()
        {
            Screen sc = Screen.PrimaryScreen;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero) sc = Screen.FromHandle(fg);      // the screen the game is on
            }
            catch (Exception ex) { Data.Log("could not find the game's screen for the popup", ex); }
            Rectangle wa = sc.WorkingArea;
            Location = new Point(wa.Right - Width - 20, wa.Bottom - Height - 20);
            t0 = DateTime.Now;
            Show();
            tm.Start();
        }

        void OnTick(object sender, EventArgs e)
        {
            double ms = (DateTime.Now - t0).TotalMilliseconds;
            if (ms < FadeIn) Opacity = Peak * ms / FadeIn;
            else if (ms < FadeIn + Hold) Opacity = Peak;
            else if (ms < FadeIn + Hold + FadeOut) Opacity = Peak * (1.0 - (ms - FadeIn - Hold) / FadeOut);
            else { tm.Stop(); Close(); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            tm.Stop();
            tm.Dispose();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Ui.Panel);
            using (Pen p = new Pen(Ui.Line)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            Ui.Fill(g, Ui.Red, 0, 0, 5, Height);

            Rectangle ir = new Rectangle(18, 16, 56, 56);
            if (d.Icon != null) g.DrawImage(d.Icon, ir);
            else
            {
                Ui.FillRound(g, Ui.Panel2, ir, 8);
                Px.Draw(g, "!", ir.X + (ir.Width - Px.Width("!", 4)) / 2, ir.Y + 12, 4, Ui.Gold);
            }
            Px.Draw(g, "ACHIEVEMENT UNLOCKED", 90, 12, 2, Ui.Gold);
            Ui.Str(g, d.Name, Ui.FBold, Ui.Text, new RectangleF(90, 34, Width - 102, 22), Ui.Ell);
            string line = string.IsNullOrEmpty(d.Desc) ? d.Game : d.Desc;
            Ui.Str(g, line ?? "", Ui.FMeta, Ui.Muted, new RectangleF(90, 58, Width - 102, 20), Ui.Ell);
        }
    }

    // ------------------------------------------------------------------ "Wrong match?" dialog
    class MatchForm : Form
    {
        Game g;
        TextBox tQ;
        ListBox list;
        Label status;
        Button bSearch, bUse;
        List<StoreInfo.InfoCandidate> cands = new List<StoreInfo.InfoCandidate>();
        public StoreInfo.InfoCandidate Chosen;
        public bool Reset;

        public MatchForm(Game game)
        {
            g = game;
            Text = "Pick the right game";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(520, 410);
            BackColor = Ui.Bg; ForeColor = Ui.Text;

            Controls.Add(Ui.MakeLabel("Search for the game the info should come from", 20, 16));
            tQ = new TextBox();
            tQ.SetBounds(20, 40, 390, 26);
            tQ.BackColor = Ui.Panel2; tQ.ForeColor = Ui.Text; tQ.BorderStyle = BorderStyle.FixedSingle;
            tQ.Font = new Font("Segoe UI", 10f);
            tQ.Text = g.Title ?? "";
            Controls.Add(tQ);
            bSearch = Ui.MakeBtn("Search", 420, 38, 80, 30, false);
            bSearch.Click += delegate { DoSearch(); };
            Controls.Add(bSearch);

            list = new ListBox();
            list.SetBounds(20, 80, 480, 240);
            list.BackColor = Ui.Panel2; list.ForeColor = Ui.Text; list.BorderStyle = BorderStyle.FixedSingle;
            list.Font = new Font("Segoe UI", 10f);
            list.DoubleClick += delegate { Use(); };
            Controls.Add(list);

            status = Ui.MakeLabel("", 20, 328);
            Controls.Add(status);

            Button bReset = Ui.MakeBtn("Reset to automatic", 20, 362, 150, 32, false);
            bReset.Click += delegate { Reset = true; DialogResult = DialogResult.OK; };
            Controls.Add(bReset);
            bUse = Ui.MakeBtn("Use this", 330, 362, 90, 32, true);
            bUse.Click += delegate { Use(); };
            Controls.Add(bUse);
            Button cancel = Ui.MakeBtn("Cancel", 426, 362, 74, 32, false);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            Controls.Add(cancel);
            AcceptButton = bUse; CancelButton = cancel;
            tQ.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoSearch(); }
            };
            Shown += delegate { DoSearch(); };
        }

        void Use()
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= cands.Count) { status.Text = "Select a game in the list first."; return; }
            Chosen = cands[i];
            DialogResult = DialogResult.OK;
        }

        void DoSearch()
        {
            string q = tQ.Text.Trim();
            if (q.Length == 0) return;
            status.Text = "Searching...";
            list.Items.Clear();
            cands.Clear();
            bSearch.Enabled = false;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                List<StoreInfo.InfoCandidate> res = null;
                string err = null;
                try { res = StoreInfo.Search(q); }
                catch (Exception ex)
                {
                    Data.Log("could not search for " + q, ex);
                    err = "Could not reach the search services. Check your internet connection.";
                }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        bSearch.Enabled = true;
                        if (res != null)
                        {
                            cands = res;
                            foreach (StoreInfo.InfoCandidate c in res) list.Items.Add(c.Name + "   (" + c.Source + ", " + c.Detail + ")");
                            if (res.Count > 0) list.SelectedIndex = 0;
                        }
                        if (err != null) status.Text = err;
                        else if (cands.Count == 0) status.Text = "Nothing found. Try another spelling.";
                        else status.Text = Secrets.HasRawg ? "Pick the right one and press Use this." : "Showing Steam only. Add a RAWG key in Settings to search RAWG too.";
                    }));
                }
                catch (Exception ex2) { Data.Log("search window was closed before the results arrived", ex2); }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // ------------------------------------------------------------------ settings dialog
    class SettingsForm : Form
    {
        Config c;
        ComboBox cDrive, cPoll;
        CheckBox cHide, cTray, cSound, cAttract, cStartup, cCouch, cStayTop, cAch, cWeb, cReq;
        Label lWeb;
        TextBox tKey, tSteamId, tRawg;
        public string Pending;     // "export" or "restore" when one of those buttons closed the dialog
        static readonly int[] PollValues = { 1000, 2000, 3000, 5000 };

        public SettingsForm(Config cfg)
        {
            c = cfg;
            Text = "Settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int wantH = 778;
            ClientSize = new Size(400, Math.Min(wantH, Screen.PrimaryScreen.WorkingArea.Height - 90));
            AutoScroll = true;                       // small screens: scroll instead of cutting the bottom off
            AutoScrollMinSize = new Size(0, wantH);
            BackColor = Ui.Bg; ForeColor = Ui.Text;

            Label l1 = new Label(); l1.Text = "Floppy drive letter"; l1.AutoSize = true; l1.Left = 24; l1.Top = 20; l1.ForeColor = Ui.Muted; Controls.Add(l1);
            cDrive = new ComboBox(); cDrive.DropDownStyle = ComboBoxStyle.DropDownList; cDrive.FlatStyle = FlatStyle.Flat;
            cDrive.BackColor = Ui.Panel2; cDrive.ForeColor = Ui.Text; cDrive.SetBounds(24, 42, 120, 28);
            List<string> letters = new List<string>();
            letters.Add("A"); letters.Add("B");
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                string L = d.Name.Substring(0, 1).ToUpper();
                if (d.DriveType == DriveType.Removable && !letters.Contains(L)) letters.Add(L);
            }
            if (!letters.Contains(c.Drive)) letters.Add(c.Drive);
            letters.Sort();
            foreach (string L in letters) cDrive.Items.Add(L);
            cDrive.SelectedItem = c.Drive;
            Controls.Add(cDrive);

            Label l2 = new Label(); l2.Text = "Check the drive every"; l2.AutoSize = true; l2.Left = 210; l2.Top = 20; l2.ForeColor = Ui.Muted; Controls.Add(l2);
            cPoll = new ComboBox(); cPoll.DropDownStyle = ComboBoxStyle.DropDownList; cPoll.FlatStyle = FlatStyle.Flat;
            cPoll.BackColor = Ui.Panel2; cPoll.ForeColor = Ui.Text; cPoll.SetBounds(210, 42, 120, 28);
            cPoll.Items.Add("1 second"); cPoll.Items.Add("2 seconds"); cPoll.Items.Add("3 seconds"); cPoll.Items.Add("5 seconds");
            int sel = 1;
            for (int i = 0; i < PollValues.Length; i++) if (PollValues[i] == c.PollMs) sel = i;
            cPoll.SelectedIndex = sel;
            Controls.Add(cPoll);

            Label l3 = new Label(); l3.Text = "A longer gap means less drive noise."; l3.AutoSize = true; l3.Left = 24; l3.Top = 76; l3.ForeColor = Ui.Muted; l3.Font = new Font("Segoe UI", 8.5f); Controls.Add(l3);

            cHide = Check("Hide the window after launching a game", 104, c.HideAfterLaunch);
            cTray = Check("Closing the window keeps it running in the tray", 132, c.CloseToTray);
            cSound = Check("Sound effects", 160, !c.SoundOff);
            cAttract = Check("Attract mode (slideshow of your disks when idle)", 188, !c.AttractOff);
            cStartup = Check("Start with Windows (minimised to the tray)", 216, Startup.IsOn());
            cCouch = Check("Couch mode (fullscreen, big cards, no mouse needed)", 244, c.Couch);
            cStayTop = Check("Stay in front until the game has started (hides Steam's popup)", 272, !c.NoStayTop);
            cAch = Check("Achievement popup and sound over the game", 300, !c.AchPopupOff);
            cAch.Width = 262;
            Button bTest = Ui.MakeBtn("Test popup", 290, 298, 90, 28, false);
            bTest.Click += delegate { Apply(); Pending = "testpopup"; DialogResult = DialogResult.OK; };
            Controls.Add(bTest);
            cWeb = Check("Phone companion: browse and launch from your phone", 330, c.WebOn);
            lWeb = Ui.MakeLabel("", 44, 356);
            lWeb.Font = new Font("Segoe UI", 8.5f);
            Controls.Add(lWeb);
            cWeb.CheckedChanged += delegate { UpdateWebHint(); };
            UpdateWebHint();
            cReq = Check("Games only start when their floppy is in the drive", 384, c.RequireDisk);

            Controls.Add(Ui.MakeLabel("Online info keys (optional) - kept on this PC, encrypted", 24, 426));
            Controls.Add(Ui.MakeLabel("Steam Web API key (full achievement list)", 24, 448));
            tKey = new TextBox();
            tKey.SetBounds(24, 468, 356, 26);
            tKey.BackColor = Ui.Panel2; tKey.ForeColor = Ui.Text; tKey.BorderStyle = BorderStyle.FixedSingle;
            tKey.UseSystemPasswordChar = true; tKey.Text = Secrets.SteamKey;
            Controls.Add(tKey);
            Controls.Add(Ui.MakeLabel("Steam ID, 17 digits (shows which ones you have unlocked)", 24, 502));
            tSteamId = new TextBox();
            tSteamId.SetBounds(24, 522, 356, 26);
            tSteamId.BackColor = Ui.Panel2; tSteamId.ForeColor = Ui.Text; tSteamId.BorderStyle = BorderStyle.FixedSingle;
            tSteamId.Text = Secrets.SteamId;
            Controls.Add(tSteamId);
            Controls.Add(Ui.MakeLabel("RAWG API key (synopsis for games that are not on Steam)", 24, 556));
            tRawg = new TextBox();
            tRawg.SetBounds(24, 576, 356, 26);
            tRawg.BackColor = Ui.Panel2; tRawg.ForeColor = Ui.Text; tRawg.BorderStyle = BorderStyle.FixedSingle;
            tRawg.UseSystemPasswordChar = true; tRawg.Text = Secrets.RawgKey;
            Controls.Add(tRawg);

            Controls.Add(Ui.MakeLabel("Backup and troubleshooting", 24, 618));
            Button bExp = Ui.MakeBtn("Export library...", 24, 640, 172, 32, false);
            Button bRes = Ui.MakeBtn("Restore from backup...", 204, 640, 172, 32, false);
            Button bDir = Ui.MakeBtn("Open data folder", 24, 680, 172, 32, false);
            Button bLog = Ui.MakeBtn("Open error log", 204, 680, 172, 32, false);
            Controls.Add(bExp); Controls.Add(bRes); Controls.Add(bDir); Controls.Add(bLog);
            bExp.Click += delegate { if (!SteamIdOk()) return; Apply(); Pending = "export"; DialogResult = DialogResult.OK; };
            bRes.Click += delegate { Pending = "restore"; DialogResult = DialogResult.Cancel; };
            bDir.Click += delegate
            {
                try
                {
                    Directory.CreateDirectory(Data.Dir);
                    Process.Start("explorer.exe", "\"" + Data.Dir + "\"");
                }
                catch (Exception ex) { Data.Log("could not open the data folder", ex); }
            };
            bLog.Click += delegate
            {
                try
                {
                    if (!File.Exists(Data.LogFile)) { MessageBox.Show(this, "Nothing has gone wrong so far - the error log is empty.", "Floppy Arcade"); return; }
                    Process.Start("notepad.exe", "\"" + Data.LogFile + "\"");
                }
                catch (Exception ex2) { Data.Log("could not open the error log", ex2); }
            };

            Button ok = Ui.MakeBtn("Save", 214, 730, 80, 32, true);
            Button cancel = Ui.MakeBtn("Cancel", 302, 730, 80, 32, false);
            Controls.Add(ok); Controls.Add(cancel);
            ok.Click += delegate { if (!SteamIdOk()) return; Apply(); DialogResult = DialogResult.OK; };
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            AcceptButton = ok; CancelButton = cancel;
        }

        void UpdateWebHint()
        {
            if (!cWeb.Checked) { lWeb.Text = "Off. While on, anyone on your network can use it."; return; }
            string u = WebServer.LocalUrl();
            lWeb.Text = u != null ? "On your phone (same Wi-Fi) open " + u : "Connect this PC to a network, then open its address on port " + WebServer.Port;
        }

        CheckBox Check(string text, int y, bool on)
        {
            CheckBox cb = new CheckBox();
            cb.Text = text; cb.SetBounds(24, y, 356, 24);
            cb.ForeColor = Ui.Text; cb.Checked = on;
            Controls.Add(cb);
            return cb;
        }

        bool SteamIdOk()
        {
            string id = tSteamId.Text.Trim();
            if (id.Length == 0 || Regex.IsMatch(id, "^[0-9]{17}$")) return true;
            MessageBox.Show(this, "A Steam ID is 17 digits, for example 76561198000000000. Fix it or leave it empty.", "Floppy Arcade");
            return false;
        }

        void Apply()
        {
            Secrets.Set(tKey.Text, tSteamId.Text, tRawg.Text);
            c.Drive = (string)cDrive.SelectedItem;
            c.PollMs = PollValues[Math.Max(0, cPoll.SelectedIndex)];
            c.HideAfterLaunch = cHide.Checked;
            c.CloseToTray = cTray.Checked;
            c.SoundOff = !cSound.Checked;
            c.AttractOff = !cAttract.Checked;
            c.Couch = cCouch.Checked;
            c.NoStayTop = !cStayTop.Checked;
            c.AchPopupOff = !cAch.Checked;
            c.WebOn = cWeb.Checked;
            c.RequireDisk = cReq.Checked;
            if (cStartup.Checked != Startup.IsOn()) Startup.Set(cStartup.Checked);
        }
    }

    // ------------------------------------------------------------------ phone companion: a tiny web server (browse the library, launch a game)
    static class WebPage
    {
        public const string Html = @"<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1,viewport-fit=cover'>
<meta name='theme-color' content='#0b0b0f'><meta name='apple-mobile-web-app-capable' content='yes'>
<title>Floppy Arcade</title>
<style>
:root{--bg:#0b0b0f;--panel:#15151b;--line:#2a2a33;--text:#f2f2f5;--muted:#8d8d99;--red:#ff3b4d;--gold:#ffc83c}
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
body{margin:0;background:var(--bg);color:var(--text);font:15px system-ui,-apple-system,Segoe UI,sans-serif}
header{position:sticky;top:0;z-index:5;background:var(--bg);padding:calc(env(safe-area-inset-top) + 12px) 14px 10px;border-bottom:1px solid var(--line)}
h1{margin:0 0 10px;font:700 18px monospace;letter-spacing:3px}h1 span{color:var(--red)}
#q{width:100%;padding:11px 14px;border-radius:12px;border:1px solid var(--line);background:var(--panel);color:var(--text);font-size:16px}
.chips{display:flex;gap:8px;margin-top:10px;overflow-x:auto}
.chip{flex:none;padding:7px 14px;border-radius:16px;border:1px solid var(--line);background:none;color:var(--muted);font-size:14px}
.chip.on{background:var(--text);color:var(--bg);border-color:var(--text)}
#grid{display:grid;grid-template-columns:repeat(2,1fr);gap:12px;padding:14px}
@media(min-width:600px){#grid{grid-template-columns:repeat(4,1fr)}}
.card{background:var(--panel);border:1px solid var(--line);border-radius:12px;overflow:hidden;position:relative}
.card img{width:100%;display:block;aspect-ratio:1/1;object-fit:cover;background:#000}
.card .t{padding:8px 10px 2px;font-weight:600;font-size:14px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.card .m{padding:0 10px 10px;color:var(--muted);font-size:12px}
.star{position:absolute;top:6px;right:9px;color:var(--gold);font-size:19px}
#msg{padding:30px 14px;text-align:center;color:var(--muted)}
#sheet{position:fixed;left:0;right:0;top:0;bottom:0;background:var(--bg);overflow-y:auto;display:none;z-index:10;padding:calc(env(safe-area-inset-top) + 12px) 16px calc(env(safe-area-inset-bottom) + 28px)}
.back{background:none;border:1px solid var(--line);color:var(--text);border-radius:16px;padding:7px 14px;font-size:14px}
.cover{display:block;width:70%;max-width:320px;margin:16px auto 8px;border-radius:12px}
h2{margin:10px 0 4px;font:700 22px monospace;letter-spacing:1px}
.sub{color:var(--muted);font-size:13px}
#play{display:block;width:100%;margin:16px 0;padding:16px;border:0;border-radius:12px;background:var(--red);color:#000;font:700 20px monospace;letter-spacing:3px}
#play:disabled{opacity:.5}
.stats{display:grid;grid-template-columns:110px 1fr;gap:6px 10px;font-size:14px;margin-bottom:14px}
.k{color:var(--muted)}
.syn{background:var(--panel);border:1px solid var(--line);border-radius:12px;padding:14px;white-space:pre-wrap;line-height:1.45;margin-bottom:12px}
.syn:empty{display:none}
#achbox{display:none}
.ahead{display:flex;justify-content:space-between;align-items:baseline;gap:10px;margin-top:22px}
.ahead h3{margin:0;font:700 18px monospace;letter-spacing:1px}
.bar2{height:8px;background:var(--panel);border:1px solid var(--line);border-radius:4px;overflow:hidden;margin:8px 0 12px}
.bar2 span{display:block;height:100%;width:0;background:var(--gold)}
.wrapc{flex-wrap:wrap;overflow:visible;margin:0 0 8px}
#anote{margin:8px 0}
.arow{display:flex;gap:12px;align-items:center;padding:10px 12px;margin-bottom:8px;background:var(--panel);border:1px solid var(--line);border-radius:10px;opacity:.62}
.arow.got{opacity:1;border-color:var(--gold)}
.arow img{width:48px;height:48px;border-radius:6px;flex:none;background:#000;filter:grayscale(1)}
.arow.got img{filter:none}
.atx{min-width:0}
.an{font-weight:600;font-size:15px}
.ad{font-size:13px;color:var(--muted)}
.am{font-size:12px;color:var(--muted);margin-top:2px}
#toast{position:fixed;left:50%;bottom:calc(env(safe-area-inset-bottom) + 24px);transform:translateX(-50%);background:var(--text);color:var(--bg);padding:10px 18px;border-radius:20px;font-size:14px;opacity:0;transition:opacity .25s;z-index:20;pointer-events:none;max-width:90%;text-align:center}
</style></head><body>
<header><h1>FLOPPY <span>ARCADE</span></h1>
<input id='q' type='search' placeholder='Search your library' autocomplete='off'>
<div class='chips' id='chips'></div></header>
<div id='msg'>Loading...</div>
<div id='grid'></div>
<div id='sheet'>
<button class='back' id='back'>&lt; Library</button>
<img id='sc' class='cover' alt=''>
<h2 id='st'></h2><div class='sub' id='ss'></div>
<button id='play'>PLAY &#9654;</button>
<div class='stats' id='stats'></div>
<div class='syn' id='syn'></div>
<div id='achbox'>
<div class='ahead'><h3>Achievements</h3><span class='sub' id='ac'></span></div>
<div class='bar2'><span id='abar'></span></div>
<div class='chips wrapc' id='af'></div>
<div class='chips wrapc' id='asr'></div>
<div class='sub' id='anote'></div>
<div id='alist'></div>
</div>
</div>
<div id='toast'></div>
<script>
var games=[],mode='all',cur=null;
var modes=[['all','All'],['fav','Favorites'],['recent','Recent'],['most','Most played']];
function $(i){return document.getElementById(i)}
function el(t,c,x){var e=document.createElement(t);if(c)e.className=c;if(x!=null)e.textContent=x;return e}
function toast(t){var b=$('toast');b.textContent=t;b.style.opacity=1;clearTimeout(toast.h);toast.h=setTimeout(function(){b.style.opacity=0},3200)}
function chips(){var c=$('chips');c.innerHTML='';modes.forEach(function(m){var b=el('button','chip'+(mode==m[0]?' on':''),m[1]);b.onclick=function(){mode=m[0];chips();render()};c.appendChild(b)})}
function render(){
 var q=$('q').value.trim().toLowerCase();
 var list=games.filter(function(g){
  if(q&&g.title.toLowerCase().indexOf(q)<0)return false;
  if(mode=='fav'&&!g.fav)return false;
  if(mode=='recent'&&!g.last)return false;
  if(mode=='most'&&!g.plays)return false;
  return true});
 list.sort(function(a,b){
  if(mode=='recent')return a.last<b.last?1:(a.last>b.last?-1:0);
  if(mode=='most')return b.plays-a.plays;
  return a.title.toLowerCase()<b.title.toLowerCase()?-1:1});
 var gr=$('grid');gr.innerHTML='';
 list.forEach(function(g){
  var c=el('div','card');
  var im=el('img');im.src='/art/'+encodeURIComponent(g.id)+'.png';im.alt='';
  c.appendChild(im);
  if(g.fav)c.appendChild(el('div','star','\u2605'));
  c.appendChild(el('div','t',g.title));
  c.appendChild(el('div','m',g.plays+(g.plays==1?' play':' plays')+(g.time?'  -  '+g.time:'')));
  c.onclick=function(){openGame(g.id)};
  gr.appendChild(c)});
 var m=$('msg');
 if(!games.length){m.textContent='Your library is empty.';m.style.display='block'}
 else if(!list.length){m.textContent='Nothing matches.';m.style.display='block'}
 else m.style.display='none'}
function load(){
 fetch('/api/games').then(function(r){if(!r.ok)throw 0;return r.json()}).then(function(d){games=d;render()}).catch(function(){var m=$('msg');m.textContent='Cannot reach your PC. Is Floppy Arcade running?';m.style.display='block'})}
var aF='all',aS='steam',aTimer=0;
function fmtDate(t){var d=new Date(t*1000);return d.getFullYear()+'-'+('0'+(d.getMonth()+1)).slice(-2)+'-'+('0'+d.getDate()).slice(-2)}
function renderAch(){
 var g=cur,box=$('achbox'),note=$('anote'),list=$('alist'),f=$('af'),so=$('asr');
 list.innerHTML='';f.innerHTML='';so.innerHTML='';note.textContent='';
 if(!g||g.achState=='none'){box.style.display='none';return}
 box.style.display='block';$('ac').textContent='';$('abar').style.width='0';
 if(g.achState=='nokey'){note.textContent='Add a Steam Web API key in the Floppy Arcade settings on your PC to see achievements here.';return}
 if(g.achState=='loading'){note.textContent='Loading achievements...';return}
 if(g.achState=='failed'){note.textContent='Could not load achievements. Open this game once in Floppy Arcade on your PC, then try again.';return}
 var a=g.achs||[],un=a.filter(function(x){return x.un}).length;
 $('ac').textContent=un+' of '+a.length+' unlocked';
 $('abar').style.width=(a.length?Math.round(un*100/a.length):0)+'%';
 if(g.unl=='private')note.textContent='Your Steam game details are private, so unlocked achievements cannot be shown.';
 else if(g.unl!='ok')note.textContent='Unlocked status is not available. Check your Steam ID in the Floppy Arcade settings.';
 [['all','All '+a.length],['un','Unlocked '+un],['lock','Locked '+(a.length-un)]].forEach(function(m){
  var b=el('button','chip'+(aF==m[0]?' on':''),m[1]);b.onclick=function(){aF=m[0];renderAch()};f.appendChild(b)});
 [['steam','Steam order'],['rare','Rarest first'],['new','Newest first']].forEach(function(m){
  var b=el('button','chip'+(aS==m[0]?' on':''),m[1]);b.onclick=function(){aS=m[0];renderAch()};so.appendChild(b)});
 var v=a.filter(function(x){return aF=='all'||(aF=='un'?x.un:!x.un)});
 if(aS=='rare')v.sort(function(x,y){return (x.pct>=0?x.pct:1000)-(y.pct>=0?y.pct:1000)});
 if(aS=='new')v.sort(function(x,y){return (y.un?y.t:-1)-(x.un?x.t:-1)});
 v.forEach(function(x){
  var r=el('div','arow'+(x.un?' got':''));
  var im=el('img');im.alt='';im.src='/ach/'+encodeURIComponent(g.id)+'/'+encodeURIComponent(x.id)+'.jpg';
  im.onerror=function(){im.style.visibility='hidden'};
  r.appendChild(im);
  var tx=el('div','atx');
  tx.appendChild(el('div','an',x.name));
  tx.appendChild(el('div','ad',x.desc||(x.hid&&!x.un?'Hidden achievement':'')));
  tx.appendChild(el('div','am',(x.un?'Unlocked'+(x.t?' '+fmtDate(x.t):''):'Locked')+(x.pct>=0?'  -  '+x.pct+'% of players':'')));
  r.appendChild(tx);list.appendChild(r)})}
function pollAch(id,n){
 clearTimeout(aTimer);
 aTimer=setTimeout(function(){
  if(!cur||cur.id!=id||$('sheet').style.display!='block')return;
  fetch('/api/game?id='+encodeURIComponent(id)).then(function(r){return r.json()}).then(function(g){
   if(!cur||cur.id!=id)return;
   cur.achState=g.achState;cur.achs=g.achs;cur.unl=g.unl;
   if(g.achState=='loading'){if(n<7){pollAch(id,n+1)}else{cur.achState='failed'}}
   renderAch()}).catch(function(){})},n==0?4000:2500)}
function openGame(id){
 fetch('/api/game?id='+encodeURIComponent(id)).then(function(r){if(!r.ok)throw 0;return r.json()}).then(function(g){
  cur=g;$('sc').src='/art/'+encodeURIComponent(g.id)+'.png';$('st').textContent=g.title;
  $('ss').textContent=[g.dev,g.rel,g.genres].filter(Boolean).join('  -  ');
  var s=$('stats');s.innerHTML='';
  [['Plays',String(g.plays)],['Play time',g.time||'-'],['Last played',g.last||'Never'],['Tags',g.tags||'-']].forEach(function(p){s.appendChild(el('span','k',p[0]));s.appendChild(el('span','',p[1]))});
  $('syn').textContent=g.syn||'';aF='all';aS='steam';renderAch();
  if(g.achState=='loading'||g.achState=='ok')pollAch(g.id,g.achState=='loading'?1:0);
  $('sheet').style.display='block';document.body.style.overflow='hidden';location.hash='game';$('sheet').scrollTop=0
 }).catch(function(){toast('Could not load the game')})}
function closeGame(){clearTimeout(aTimer);$('sheet').style.display='none';document.body.style.overflow=''}
window.onhashchange=function(){if(!location.hash)closeGame()};
$('back').onclick=function(){if(location.hash)history.back();else closeGame()};
$('play').onclick=function(){
 if(!cur)return;var b=$('play');b.disabled=true;
 fetch('/api/play?id='+encodeURIComponent(cur.id),{method:'POST',headers:{'X-Requested-With':'FA'}}).then(function(r){return r.text()}).then(function(t){toast(t=='ok'?'Launching on your PC...':t)}).catch(function(){toast('Cannot reach your PC')});
 setTimeout(function(){b.disabled=false},4000)};
$('q').oninput=render;
document.addEventListener('visibilitychange',function(){if(!document.hidden)load()});
chips();load();
</script></body></html>";
    }

    class WebServer
    {
        public const int Port = 8765;
        System.Net.Sockets.TcpListener listener;
        MainForm owner;
        volatile bool stopping;
        static bool loggedError;

        public WebServer(MainForm form) { owner = form; }

        public bool Start()
        {
            try
            {
                listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, Port);
                listener.Start();
            }
            catch (Exception ex)
            {
                Data.Log("phone companion could not start on port " + Port + " (is it in use?)", ex);
                return false;
            }
            System.Threading.Thread t = new System.Threading.Thread(AcceptLoop);
            t.IsBackground = true;
            t.Start();
            return true;
        }

        public void Stop()
        {
            stopping = true;
            try { if (listener != null) listener.Stop(); }
            catch (Exception ex) { Data.Log("could not stop the phone companion", ex); }
        }

        void AcceptLoop()
        {
            while (!stopping)
            {
                System.Net.Sockets.TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception) { break; }       // stopping the listener ends the wait with an exception - that is expected
                System.Threading.ThreadPool.QueueUserWorkItem(Handle, c);
            }
        }

        // this PC's address on the home network, for the hint in Settings; null when not connected
        public static string LocalUrl()
        {
            string best = null;
            try
            {
                foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    foreach (System.Net.NetworkInformation.UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("192.168.")) return "http://" + ip + ":" + Port;
                        if (best == null && IsLocal(ua.Address) && !ip.StartsWith("169.254.")) best = ip;
                    }
                }
            }
            catch (Exception ex) { Data.Log("could not read this PC's network address", ex); }
            return best == null ? null : "http://" + best + ":" + Port;
        }

        // only this PC, the home network and Tailscale-style private ranges may connect
        static bool IsLocal(System.Net.IPAddress a)
        {
            if (System.Net.IPAddress.IsLoopback(a)) return true;
            byte[] b = a.GetAddressBytes();
            if (b.Length != 4) return false;
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            return false;
        }

        public static string J(string s)
        {
            if (s == null) return "\"\"";
            System.Text.StringBuilder sb = new System.Text.StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u" + ((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        static string ReadHead(System.Net.Sockets.NetworkStream ns)
        {
            byte[] buf = new byte[8192];
            int n = 0;
            while (n < buf.Length)
            {
                int r = ns.Read(buf, n, buf.Length - n);
                if (r <= 0) break;
                n += r;
                string s = System.Text.Encoding.ASCII.GetString(buf, 0, n);
                if (s.IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) return s;
            }
            return null;
        }

        static void Send(System.Net.Sockets.NetworkStream ns, int code, string type, byte[] body, string cache)
        {
            string status = code == 200 ? "OK" : code == 204 ? "No Content" : code == 400 ? "Bad Request" : code == 403 ? "Forbidden" : code == 404 ? "Not Found" : "Error";
            string head = "HTTP/1.1 " + code + " " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\nCache-Control: " + cache + "\r\nConnection: close\r\n\r\n";
            byte[] h = System.Text.Encoding.ASCII.GetBytes(head);
            ns.Write(h, 0, h.Length);
            if (body.Length > 0) ns.Write(body, 0, body.Length);
        }

        static void SendText(System.Net.Sockets.NetworkStream ns, int code, string text)
        {
            Send(ns, code, "text/plain; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(text), "no-store");
        }

        static string QueryValue(string query, string name)
        {
            foreach (string part in query.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && part.Substring(0, eq) == name)
                {
                    try { return Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' ')); }
                    catch (Exception) { return ""; }      // a malformed escape: treat as no value
                }
            }
            return "";
        }

        string Ask(string kind, string arg)
        {
            return (string)owner.Invoke(new Func<string, string, string>(owner.WebCall), new object[] { kind, arg });
        }

        void Handle(object o)
        {
            using (System.Net.Sockets.TcpClient c = (System.Net.Sockets.TcpClient)o)
            {
                try
                {
                    c.ReceiveTimeout = 5000;
                    c.SendTimeout = 15000;
                    System.Net.Sockets.NetworkStream ns = c.GetStream();
                    System.Net.IPEndPoint rem = c.Client.RemoteEndPoint as System.Net.IPEndPoint;
                    if (rem == null || !IsLocal(rem.Address)) { SendText(ns, 403, "This page is only available on the local network."); return; }
                    string head = ReadHead(ns);
                    if (head == null) return;
                    string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                    string[] rl = lines[0].Split(' ');
                    if (rl.Length < 2) { SendText(ns, 400, "Bad request"); return; }
                    string method = rl[0].ToUpperInvariant();
                    string target = rl[1];
                    Dictionary<string, string> hd = new Dictionary<string, string>();
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int ix = lines[i].IndexOf(':');
                        if (ix > 0) hd[lines[i].Substring(0, ix).Trim().ToLowerInvariant()] = lines[i].Substring(ix + 1).Trim();
                    }
                    string path = target, query = "";
                    int qm = target.IndexOf('?');
                    if (qm >= 0) { path = target.Substring(0, qm); query = target.Substring(qm + 1); }
                    string id = QueryValue(query, "id");

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                        Send(ns, 200, "text/html; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(WebPage.Html), "no-store");
                    else if (method == "GET" && path == "/api/games")
                        Send(ns, 200, "application/json; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(Ask("games", "")), "no-store");
                    else if (method == "GET" && path == "/api/game")
                    {
                        string js = Ask("game", id);
                        if (js == null) SendText(ns, 404, "Game not found");
                        else Send(ns, 200, "application/json; charset=utf-8", System.Text.Encoding.UTF8.GetBytes(js), "no-store");
                    }
                    else if (method == "GET" && path.StartsWith("/art/") && path.EndsWith(".png"))
                    {
                        string gid = path.Substring(5, path.Length - 9);
                        try { gid = Uri.UnescapeDataString(gid); }
                        catch (Exception) { gid = ""; }
                        byte[] png = (byte[])owner.Invoke(new Func<string, byte[]>(owner.WebCover), new object[] { gid });
                        if (png == null) SendText(ns, 404, "No cover");
                        else Send(ns, 200, "image/png", png, "max-age=300");
                    }
                    else if (method == "GET" && path.StartsWith("/ach/") && path.EndsWith(".jpg"))
                    {
                        string rest = path.Substring(5, path.Length - 9);
                        int sl = rest.IndexOf('/');
                        byte[] jpg = null;
                        if (sl > 0)
                        {
                            string gid2 = "", aid = "";
                            try { gid2 = Uri.UnescapeDataString(rest.Substring(0, sl)); aid = Uri.UnescapeDataString(rest.Substring(sl + 1)); }
                            catch (Exception) { gid2 = ""; }      // a malformed escape: no icon
                            jpg = (byte[])owner.Invoke(new Func<string, string, byte[]>(owner.WebAchIcon), new object[] { gid2, aid });
                        }
                        if (jpg == null) SendText(ns, 404, "No icon");
                        else Send(ns, 200, "image/jpeg", jpg, "max-age=3600");
                    }
                    else if (method == "POST" && path == "/api/play")
                    {
                        string xr;
                        // a web page on another site cannot add this header without our permission, so it cannot start games by itself
                        if (!hd.TryGetValue("x-requested-with", out xr) || xr != "FA") { SendText(ns, 403, "Not allowed"); return; }
                        SendText(ns, 200, Ask("play", id));
                    }
                    else if (path == "/favicon.ico") Send(ns, 204, "image/x-icon", new byte[0], "max-age=86400");
                    else SendText(ns, 404, "Not found");
                }
                catch (System.IO.IOException) { }      // an idle or dropped connection (browsers open spare ones): not a problem
                catch (Exception ex)
                {
                    // phones dropping the connection are normal; only note the first problem
                    if (!loggedError) { loggedError = true; Data.Log("phone companion request failed (more may follow)", ex); }
                }
            }
        }
    }

    // ------------------------------------------------------------------ main window
    class MainForm : Form
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        const int SW0 = 220;     // sidebar width
        const int DW0 = 300;     // detail panel width
        const int LoadMs = 2200;
        const int InsertMs = 950;            // the floppy-slides-in animation when a disk is detected
        const int AttractAfterMs = 40000;    // idle time before attract mode starts
        const string ProbRead = "the disk could not be read";

        static readonly string[] SortNames = { "Added", "Title", "Most played", "Recent", "Play time", "In drive first" };

        // couch mode hides the sidebar and detail panel
        int SW { get { return couch ? 0 : SW0; } }
        int DW { get { return couch ? 0 : DW0; } }

        class Session
        {
            public Game G;
            public int Pid;
            public int AppId;
            public string Dir;
            public string ProcName;           // process to watch (set by the user, or learned from what the launch started)
            public bool Learn;                // no other way to see the game: work out its process after launch
            public HashSet<int> Before;       // processes that were already running at launch
            public volatile bool Done;        // the tracking thread has finished (the game has closed)
            public DateTime Started;
        }

        Store store;
        WebServer web;
        HashSet<string> webInfoTried = new HashSet<string>();
        Dictionary<string, byte[]> webCovers = new Dictionary<string, byte[]>();
        Game selected, hover, inDrive, loading;
        int filter, scroll, maxScroll;      // filter: 0 all, 1 in drive, 2 favorites
        bool diskReady, exiting;
        string toast = "";
        DateTime toastUntil = DateTime.MinValue, loadStart;
        List<Hit> hits = new List<Hit>();
        TextBox search;
        System.Windows.Forms.Timer poll, anim, idle;
        NotifyIcon tray;
        ToolStripMenuItem trayToggle, traySound, trayCouch;
        System.Windows.Forms.Timer padTimer;
        int padIdx = -1, prevPad, gridCols = 1;
        bool padConnected, ensureSel, prevRT, prevLT;
        DateTime nextScan = DateTime.MinValue, nextRepeat = DateTime.MinValue, comboSince = DateTime.MinValue;

        bool couch, attract, startHidden;
        Rectangle prevBounds;
        FormWindowState prevState = FormWindowState.Normal;
        DateTime lastInput = DateTime.Now, attractStart, clunkAt = DateTime.MinValue, jingleAt = DateTime.MinValue;
        int insertMs;                // length of the slide-in part of the load screen (0 = none)
        string tagFilter, pendingNotice;
        bool keepTop;                // launcher is held in front while a game starts
        bool quietNext = true;       // the next disk found already in the drive is only noted, not launched (start-up, drive check switched on)
        Game pageGame;               // the game whose page is open (null = library view)
        string pageStatus;           // message shown on the page when the store info is missing
        int savedScroll;
        Dictionary<string, GameInfo> infoMem = new Dictionary<string, GameInfo>();
        Dictionary<string, bool> infoBusy = new Dictionary<string, bool>();
        Dictionary<string, bool> infoTried = new Dictionary<string, bool>();
        Dictionary<string, bool> unlockBusy = new Dictionary<string, bool>();
        Dictionary<int, bool> iconBusy = new Dictionary<int, bool>();
        Dictionary<string, Image> iconMem = new Dictionary<string, Image>();
        int achFilter, achSort;      // game page: 0 all, 1 unlocked, 2 locked / sort mode
        DateTime keepTopUntil = DateTime.MinValue;
        Point lastMouse;

        public MainForm(bool hidden)
        {
            startHidden = hidden;
            store = Data.Load();
            Secrets.Load();
            pendingNotice = Data.LoadNotice;
            Sfx.On = !store.Cfg.SoundOff;
            Text = "Floppy Arcade";
            ClientSize = new Size(1180, 740);
            MinimumSize = new Size(980, 640);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ui.Bg;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Icon ic = Ui.AppIcon();
            Icon = ic;

            search = new TextBox();
            search.BorderStyle = BorderStyle.None;
            search.BackColor = Ui.Panel; search.ForeColor = Ui.Text;
            search.Font = new Font("Segoe UI", 10.5f);
            search.Width = 230;
            search.TextChanged += delegate { scroll = 0; Invalidate(); };
            search.HandleCreated += delegate
            {
                try { SendMessage(search.Handle, 0x1501, IntPtr.Zero, "Search games"); }
                catch (Exception ex) { Data.Log("search hint", ex); }
            };
            Controls.Add(search);

            poll = new System.Windows.Forms.Timer();
            poll.Interval = store.Cfg.PollMs;
            poll.Tick += OnPoll;
            poll.Enabled = store.Cfg.CheckOn;
            anim = new System.Windows.Forms.Timer();
            anim.Interval = 40;
            anim.Tick += OnAnim;
            padTimer = new System.Windows.Forms.Timer();
            padTimer.Interval = 33;
            padTimer.Tick += OnPad;
            padTimer.Enabled = true;
            idle = new System.Windows.Forms.Timer();
            idle.Interval = 1000;
            idle.Tick += OnIdle;
            idle.Enabled = true;

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Open Floppy Arcade", null, delegate { ShowMe(); });
            trayToggle = new ToolStripMenuItem("Drive check", null, delegate { ToggleCheck(); });
            menu.Items.Add(trayToggle);
            traySound = new ToolStripMenuItem("Sound effects", null, delegate { ToggleSound(); });
            menu.Items.Add(traySound);
            trayCouch = new ToolStripMenuItem("Couch mode", null, delegate { SetCouch(!couch); });
            menu.Items.Add(trayCouch);
            menu.Items.Add("Exit", null, delegate { exiting = true; Close(); });
            tray = new NotifyIcon();
            tray.Icon = ic; tray.Text = "Floppy Arcade";
            tray.ContextMenuStrip = menu; tray.Visible = true;
            tray.DoubleClick += delegate { ShowMe(); };
            SyncTray();
            LayoutSearch();
            if (store.Games.Count > 0) selected = store.Games[0];
            Data.Notify = Say;
            Startup.Refresh();
        }

        // ---- window plumbing
        protected override void SetVisibleCore(bool value)
        {
            if (startHidden)
            {
                // started by Windows with /tray: stay in the tray until the user opens it
                startHidden = false;
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch (Exception ex) { Data.Log("dark title bar", ex); }
            RegisterHotKey(Handle, 1, 0x0001 | 0x0002, (uint)Keys.F);   // Ctrl+Alt+F
        }

        protected override void OnLoad(EventArgs e)
        {
            AllowDrop = true;
            DragEnter += OnDragFiles;
            DragDrop += OnDropFiles;
            base.OnLoad(e);
            if (store.Cfg.Couch)
            {
                SetCouch(true);
                prevBounds = Rectangle.Empty;     // leaving couch mode later goes back to the normal window size
            }
            ApplyWeb();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null;
            ShowPendingNotice();
        }

        void ShowPendingNotice()
        {
            if (pendingNotice == null) return;
            string m = pendingNotice;
            pendingNotice = null;
            MessageBox.Show(this, m + "\n\nDetails are in the error log (Settings > Open error log).", "Floppy Arcade");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == 1) { ToggleCheck(); return; }
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (search != null) LayoutSearch();
        }

        void LayoutSearch()
        {
            search.Left = ClientSize.Width - DW - 28 - 14 - search.Width;
            search.Top = 33;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && store.Cfg.CloseToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            Data.Save(store);     // makes sure the drive-check setting and everything else survives a shutdown or restart
            try { UnregisterHotKey(Handle, 1); } catch (Exception ex) { Data.Log("unregister hotkey", ex); }
            tray.Visible = false;
            tray.Dispose();
            if (web != null) { web.Stop(); web = null; }
            base.OnFormClosing(e);
        }

        void ShowMe()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            TopMost = true; TopMost = false;     // helps the window come to the front over a game
            Activate();
            ShowPendingNotice();
        }

        // ---- couch mode: fullscreen, big cards, everything reachable by controller or keyboard
        void SetCouch(bool on)
        {
            if (couch == on) return;
            couch = on;
            store.Cfg.Couch = on;
            SuspendLayout();
            if (on)
            {
                prevState = WindowState;
                prevBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = Screen.FromControl(this).Bounds;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                if (prevBounds.Width >= 400 && prevBounds.Height >= 300) Bounds = prevBounds;
                else { ClientSize = new Size(1180, 740); CenterToScreen(); }
                if (prevState == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
            }
            search.Visible = !on && pageGame == null;
            ResumeLayout();
            LayoutSearch();
            scroll = 0; ensureSel = true;
            Data.Save(store);
            SyncTray();
            Invalidate();
        }

        // ---- input bookkeeping (attract mode starts after a quiet spell and any input ends it)
        bool Wake()
        {
            lastInput = DateTime.Now;
            if (!attract) return false;
            attract = false;
            Invalidate();
            return true;     // the key press or click that woke it up is not used for anything else
        }

        void OnIdle(object sender, EventArgs e)
        {
            if (keepTop && DateTime.Now > keepTopUntil) EndKeepTop();
            if (attract) return;
            if (store.Cfg.AttractOff || loading != null || store.Games.Count == 0) return;
            if (!Visible || WindowState == FormWindowState.Minimized || Form.ActiveForm != this)
            {
                lastInput = DateTime.Now;     // only counts as idle while it is the window in front
                return;
            }
            if ((DateTime.Now - lastInput).TotalMilliseconds < AttractAfterMs) return;
            attract = true;
            attractStart = DateTime.Now;
            anim.Enabled = true;
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (Wake()) return true;
            if (keyData == Keys.Escape && loading != null) { CancelLoad(); return true; }
            if (loading != null) return base.ProcessCmdKey(ref msg, keyData);
            if (keyData == Keys.F11) { SetCouch(!couch); return true; }
            if (keyData == (Keys.Control | Keys.N)) { AddGame(); return true; }
            if (keyData == (Keys.Control | Keys.F) && !couch && pageGame == null) { search.Focus(); return true; }
            if (pageGame != null)
            {
                switch (keyData)
                {
                    case Keys.Escape: ClosePage(); return true;
                    case Keys.Back: ClosePage(); return true;
                    case Keys.Enter: StartLoading(pageGame, false); return true;
                    case Keys.Down: ScrollPage(60); return true;
                    case Keys.Up: ScrollPage(-60); return true;
                    case Keys.PageDown: ScrollPage(300); return true;
                    case Keys.PageUp: ScrollPage(-300); return true;
                    case Keys.E: EditGame(pageGame); return true;
                    case Keys.F: ToggleFav(pageGame); return true;
                    case Keys.M: ToggleSound(); return true;
                }
            }
            if (keyData == Keys.Escape)
            {
                if (search.Focused) { search.Text = ""; ActiveControl = null; return true; }
                if (couch) { SetCouch(false); return true; }
            }
            if (!search.Focused)
            {
                switch (keyData)
                {
                    case Keys.Enter:
                        if (selected != null) { OpenPage(selected); return true; }
                        break;
                    case Keys.Left: MovePad(-1, 0); return true;
                    case Keys.Right: MovePad(1, 0); return true;
                    case Keys.Up: MovePad(0, -1); return true;
                    case Keys.Down: MovePad(0, 1); return true;
                    case Keys.F: ToggleFav(selected); return true;
                    case Keys.S: CycleSort(1); return true;
                    case Keys.T: CycleTag(); return true;
                    case Keys.M: ToggleSound(); return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Toast(string t)
        {
            toast = t;
            toastUntil = DateTime.Now.AddSeconds(2.5);
            anim.Enabled = true;
            Invalidate();
        }

        // lets other code (and the save routine) show a toast from any thread
        void Say(string s)
        {
            try
            {
                if (IsHandleCreated && InvokeRequired) BeginInvoke(new MethodInvoker(delegate { Toast(s); }));
                else Toast(s);
            }
            catch (Exception ex) { Data.Log("could not show message", ex); }
        }

        void SyncTray()
        {
            trayToggle.Text = store.Cfg.CheckOn ? "Turn drive check off" : "Turn drive check on";
            traySound.Checked = Sfx.On;
            trayCouch.Checked = couch;
        }

        void ToggleSound()
        {
            bool nowOn = !Sfx.On;
            Sfx.On = nowOn;
            store.Cfg.SoundOff = !nowOn;
            Data.Save(store);
            SyncTray();
            Toast(nowOn ? "SOUND ON" : "SOUND OFF");
            if (nowOn) Sfx.Play("blip");
        }

        // ---- favorites, tags and sorting
        void ToggleFav(Game g)
        {
            if (g == null) return;
            g.Fav = !g.Fav;
            Data.Save(store);
            Sfx.Play("blip");
            Toast(g.Fav ? "ADDED TO FAVORITES" : "REMOVED FROM FAVORITES");
            Invalidate();
        }

        void CycleSort(int dir)
        {
            int n = SortNames.Length;
            store.Cfg.SortMode = (store.Cfg.SortMode + dir + n) % n;
            scroll = 0;
            Data.Save(store);
            Sfx.Play("blip");
            Toast("SORT: " + SortNames[store.Cfg.SortMode].ToUpper());
            Invalidate();
        }

        void CycleTag()
        {
            List<string> tags = Data.AllTags(store.Games);
            if (tags.Count == 0) { Toast("NO TAGS YET - ADD SOME IN EDIT"); return; }
            int i = tagFilter == null ? -1 : tags.IndexOf(tagFilter);
            i++;
            tagFilter = i >= tags.Count ? null : tags[i];
            scroll = 0;
            Sfx.Play("blip");
            Toast(tagFilter == null ? "TAG: ANY" : "TAG: " + tagFilter.ToUpper());
            Invalidate();
        }

        int FavCount()
        {
            int n = 0;
            foreach (Game g in store.Games) if (g.Fav) n++;
            return n;
        }

        static string FmtTime(long s)
        {
            if (s <= 0) return "-";
            if (s < 60) return "<1m";
            long m = s / 60;
            if (m < 60) return m + "m";
            return (m / 60) + "h " + (m % 60) + "m";
        }

        // ---- drive watching
        void ToggleCheck()
        {
            store.Cfg.CheckOn = !store.Cfg.CheckOn;
            poll.Enabled = store.Cfg.CheckOn;
            if (store.Cfg.CheckOn) { diskReady = false; quietNext = true; }
            else { diskReady = false; inDrive = null; }
            Data.Save(store);
            SyncTray();
            Toast(store.Cfg.CheckOn ? "DRIVE CHECK ON" : "DRIVE CHECK OFF");
        }

        void OnPoll(object sender, EventArgs e)
        {
            if (!store.Cfg.CheckOn || loading != null) return;
            bool ready = false;
            try { ready = new DriveInfo(store.Cfg.Drive).IsReady; } catch (Exception) { ready = false; }   // an empty drive is normal, not an error
            if (!ready)
            {
                if (diskReady) { diskReady = false; inDrive = null; Invalidate(); }
                quietNext = false;     // the drive is empty now, so the next disk really is a newly inserted one
                return;
            }
            if (diskReady) return;     // this disk was already handled
            diskReady = true;
            if (quietNext)
            {
                quietNext = false;
                DiskPresent();         // it was already there: do not launch it
            }
            else DiskInserted();
        }

        string RootPath() { return store.Cfg.Drive + ":\\"; }

        static bool ValidId(string t)
        {
            if (t.Length < 4 || t.Length > 40) return false;
            foreach (char ch in t)
                if (!(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')) return false;
            return true;
        }

        static string NewId() { return Guid.NewGuid().ToString("N").Substring(0, 8).ToUpper(); }

        // returns the disk id, or null. problem says why when the marker is there but unusable.
        string ReadMarker(out string problem)
        {
            problem = null;
            try
            {
                string f = System.IO.Path.Combine(RootPath(), "FLOPPY.ARC");
                if (!File.Exists(f)) return null;          // a blank or foreign disk is not a problem
                string t = File.ReadAllText(f).Trim();
                if (t.Length == 0) { problem = "the file is empty"; return null; }
                if (!ValidId(t)) { problem = "the file contains unexpected data"; return null; }
                return t;
            }
            catch (Exception ex)
            {
                Data.Log("could not read FLOPPY.ARC from " + RootPath(), ex);
                problem = ProbRead;
                return null;
            }
        }

        string ReadMarker()
        {
            string problem;
            return ReadMarker(out problem);
        }

        // a disk that was already in the drive when the app started (or when drive check was switched on):
        // remember which game it is, but do not launch anything
        void DiskPresent()
        {
            string problem;
            string id = ReadMarker(out problem);
            inDrive = null;
            if (id != null)
            {
                List<Game> m = store.Games.FindAll(delegate(Game x) { return x.DiskId == id; });
                if (m.Count > 0)
                {
                    m.Sort(delegate(Game a, Game b) { return string.Compare(b.LastPlayed ?? "", a.LastPlayed ?? "", StringComparison.Ordinal); });
                    inDrive = m[0];
                    selected = m[0];
                }
            }
            Invalidate();
        }

        void DiskInserted()
        {
            Wake();
            string problem;
            string id = ReadMarker(out problem);
            if (problem == ProbRead)
            {
                Sfx.Play("back");
                ShowMe();
                MessageBox.Show(this, "The floppy in drive " + store.Cfg.Drive + ": could not be read. It may be damaged, unformatted or not seated properly. Try another disk.", "Floppy Arcade");
                return;
            }
            if (problem != null)
            {
                Sfx.Play("back");
                ShowMe();
                MessageBox.Show(this, "The FLOPPY.ARC marker on this floppy is damaged (" + problem + ").\n\nYou can repair it by linking the disk to a game in the next window.", "Floppy Arcade");
                OfferNewDisk(null);
                Invalidate();
                return;
            }
            List<Game> matches = new List<Game>();
            if (id != null) matches = store.Games.FindAll(delegate(Game x) { return x.DiskId == id; });
            Game g = null;
            if (matches.Count > 1)
            {
                matches.Sort(delegate(Game a, Game b) { return string.Compare(b.LastPlayed ?? "", a.LastPlayed ?? "", StringComparison.Ordinal); });
                g = matches[0];
                string names = "";
                foreach (Game m in matches) names += "\n  - " + m.Title;
                ShowMe();
                MessageBox.Show(this, "Disk " + id + " is linked to more than one game:" + names + "\n\nStarting \"" + g.Title + "\" (the one played most recently). Use Edit on the others to give each game its own floppy.", "Floppy Arcade");
            }
            else if (matches.Count == 1) g = matches[0];
            inDrive = g;
            if (g != null) { selected = g; StartLoading(g, true); }
            else { ShowMe(); OfferNewDisk(id); }
            Invalidate();
        }

        void OfferNewDisk(string id)
        {
            Game g = new Game();
            g.Id = Guid.NewGuid().ToString("N");
            g.Title = "";
            g.Path = "";
            g.DiskId = id != null ? id : NewId();
            try
            {
                DriveInfo di = new DriveInfo(store.Cfg.Drive);
                g.Title = di.VolumeLabel;
                foreach (string pat in new string[] { "*.url", "*.lnk", "*.exe", "*.bat" })
                {
                    string[] f = Directory.GetFiles(RootPath(), pat);
                    if (f.Length > 0) { g.Path = f[0]; break; }
                }
            }
            catch (Exception ex) { Data.Log("could not look at the new disk", ex); }
            if (MessageBox.Show(this, "This floppy is not linked to a game yet. Link it now?", "New disk", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            GameForm f2 = new GameForm(g, true, LinkDiskInDrive, PrepareFloppy);
            if (f2.ShowDialog(this) == DialogResult.OK)
            {
                WriteMarker(g.DiskId);
                FinishSave(g, true);
                inDrive = g;
                selected = g;
            }
        }

        bool WriteMarker(string id)
        {
            try
            {
                string f = System.IO.Path.Combine(RootPath(), "FLOPPY.ARC");
                if (File.Exists(f) && File.ReadAllText(f).Trim() == id) return true;
                File.WriteAllText(f, id);
                return true;
            }
            catch (Exception ex)
            {
                Data.Log("could not write FLOPPY.ARC to " + RootPath(), ex);
                MessageBox.Show(this, "Could not write to the floppy. Is it write-protected? The game was saved but the disk is not linked yet.", "Floppy Arcade");
                return false;
            }
        }

        // "Link to disk in drive": adopts the id already on the disk, or stamps a new one
        string LinkDiskInDrive(Game g)
        {
            if (!diskReady)
            {
                MessageBox.Show(this, "Put a floppy in drive " + store.Cfg.Drive + ": first and make sure drive check is on.", "Floppy Arcade");
                return null;
            }
            string problem;
            string existing = ReadMarker(out problem);
            if (problem == ProbRead)
            {
                MessageBox.Show(this, "The floppy could not be read. Try another disk.", "Floppy Arcade");
                return null;
            }
            if (existing != null)
            {
                Game other = store.Games.Find(delegate(Game x) { return x != g && x.DiskId == existing; });
                if (other != null)
                {
                    string me = string.IsNullOrEmpty(g.Title) ? "this game" : g.Title;
                    if (MessageBox.Show(this, "This floppy is already linked to \"" + other.Title + "\".\n\nLink it to \"" + me + "\" instead? The other game will lose its disk link.", "Floppy Arcade", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return null;
                }
                return existing;
            }
            string id = NewId();
            return WriteMarker(id) ? id : null;
        }

        // "Prepare floppy": writes the FLOPPY.ARC marker (also repairs a damaged one)
        string PrepareFloppy(string wantId)
        {
            if (!diskReady)
            {
                MessageBox.Show(this, "Put a floppy in drive " + store.Cfg.Drive + ": first and make sure drive check is on.", "Floppy Arcade");
                return null;
            }
            string problem;
            string existing = ReadMarker(out problem);
            if (problem == ProbRead)
            {
                MessageBox.Show(this, "The floppy could not be read. Try another disk, or clean the drive heads.", "Floppy Arcade");
                return null;
            }
            string id = wantId;
            if (id == null)
            {
                bool taken = existing != null && store.Games.Exists(delegate(Game x) { return x.DiskId == existing; });
                id = (existing != null && !taken) ? existing : NewId();
            }
            if (existing == id) { Toast("FLOPPY ALREADY READY"); return id; }
            if (existing != null || problem != null)
            {
                string what;
                if (existing != null)
                {
                    Game owner = store.Games.Find(delegate(Game x) { return x.DiskId == existing; });
                    what = "This floppy already has the ID " + existing + (owner != null ? " (it belongs to \"" + owner.Title + "\")" : "") + ".";
                }
                else what = "The marker file on this floppy is damaged (" + problem + ").";
                if (MessageBox.Show(this, what + "\n\nWrite ID " + id + " to it now?", "Prepare floppy", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return null;
            }
            if (!WriteMarker(id)) return null;
            string check = ReadMarker();
            if (check != id)
            {
                Data.Log("marker check failed: wrote " + id + " but read " + (check ?? "nothing"), null);
                MessageBox.Show(this, "The ID was written but could not be read back. The disk may be faulty.", "Floppy Arcade");
                return null;
            }
            Toast("FLOPPY READY");
            return id;
        }

        // ---- library actions
        void FinishSave(Game g, bool isNew)
        {
            if (!string.IsNullOrEmpty(g.DiskId))
            {
                foreach (Game o in store.Games)
                {
                    if (o != g && o.DiskId == g.DiskId)
                    {
                        o.DiskId = null;     // one disk, one game
                        Toast("DISK LINK MOVED FROM " + (o.Title ?? "").ToUpper());
                    }
                }
            }
            if (isNew && !store.Games.Contains(g)) store.Games.Add(g);
            Data.Save(store);
            Invalidate();
        }

        void AddGame()
        {
            Game g = new Game();
            g.Id = Guid.NewGuid().ToString("N"); g.Title = ""; g.Path = "";
            GameForm f = new GameForm(g, true, LinkDiskInDrive, PrepareFloppy);
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                FinishSave(g, true);
                selected = g;
                if (diskReady && g.DiskId != null && g.DiskId == ReadMarker()) inDrive = g;
            }
        }

        void EditGame(Game g)
        {
            if (g == null) return;
            GameForm f = new GameForm(g, false, LinkDiskInDrive, PrepareFloppy);
            if (f.ShowDialog(this) == DialogResult.OK)
            {
                FinishSave(g, false);
                if (diskReady && g.DiskId != null && g.DiskId == ReadMarker()) inDrive = g;
                if (f.PrintAfter) ShowLabel(g);
            }
        }

        // "Wrong match?": pick the right game from the RAWG / Steam search results; the choice is remembered
        void PickMatch(Game g)
        {
            if (g == null) return;
            MatchForm f = new MatchForm(g);
            if (f.ShowDialog(this) != DialogResult.OK) return;
            if (f.Reset) { g.InfoSource = null; g.InfoId = 0; }
            else if (f.Chosen != null) { g.InfoSource = f.Chosen.Source; g.InfoId = f.Chosen.Id; }
            else return;
            Data.Save(store);
            StoreInfo.Clear(g);
            infoMem.Remove(g.Id);
            FetchInfo(g);
        }

        void RemoveGame(Game g)
        {
            if (g == null) return;
            if (MessageBox.Show(this, "Remove " + g.Title + " from the library? The game itself is not deleted.", "Floppy Arcade", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            store.Games.Remove(g);
            if (selected == g) selected = null;
            if (inDrive == g) inDrive = null;
            Data.Save(store);
            Invalidate();
        }

        void ShowSettings()
        {
            SettingsForm f = new SettingsForm(store.Cfg);
            DialogResult r = f.ShowDialog(this);
            if (r == DialogResult.OK)
            {
                poll.Interval = store.Cfg.PollMs;
                poll.Enabled = store.Cfg.CheckOn;
                diskReady = false; inDrive = null; quietNext = true;
                Sfx.On = !store.Cfg.SoundOff;
                Data.Save(store);
                SetCouch(store.Cfg.Couch);
                SyncTray();
                ApplyWeb();
                Invalidate();
            }
            if (f.Pending == "export") ExportLibrary();
            else if (f.Pending == "restore") RestoreLibrary();
            else if (f.Pending == "testpopup") TestToast();
        }

        // ---- phone companion: these run on the window's own thread (the web server asks for them through Invoke)
        void ApplyWeb()
        {
            if (store.Cfg.WebOn == (web != null)) return;
            if (web != null) { web.Stop(); web = null; return; }
            WebServer w = new WebServer(this);
            if (w.Start()) web = w;
            else Toast("PHONE PAGE COULD NOT START (PORT BUSY?)");
        }

        Game WebFind(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (Game x in store.Games) if (x.Id == id) return x;
            return null;
        }

        internal string WebCall(string kind, string arg)
        {
            switch (kind)
            {
                case "games": return WebGamesJson();
                case "game": { Game g = WebFind(arg); return g == null ? null : WebGameJson(g); }
                case "play": return WebPlay(WebFind(arg));
            }
            return null;
        }

        string WebGamesJson()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder("[");
            bool first = true;
            foreach (Game g in store.Games)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"id\":").Append(WebServer.J(g.Id));
                sb.Append(",\"title\":").Append(WebServer.J(g.Title));
                sb.Append(",\"fav\":").Append(g.Fav ? "true" : "false");
                sb.Append(",\"plays\":").Append(g.Plays);
                sb.Append(",\"time\":").Append(WebServer.J(g.PlaySeconds >= 60 ? FmtTime(g.PlaySeconds) : ""));
                sb.Append(",\"last\":").Append(WebServer.J(g.LastPlayed ?? ""));
                sb.Append('}');
            }
            return sb.Append(']').ToString();
        }

        string WebGameJson(Game g)
        {
            GameInfo gi;
            if (!infoMem.TryGetValue(g.Id, out gi))
            {
                gi = StoreInfo.Load(g);
                if (gi != null) infoMem[g.Id] = gi;
            }
            string syn = !string.IsNullOrEmpty(g.Notes) ? g.Notes : (gi != null ? gi.Synopsis : "");
            string ach = "";
            if (gi != null && gi.AchFull != null && gi.AchFull.Count > 0 && gi.UnlockStatus == "ok")
            {
                int u = 0;
                foreach (AchDetail a in gi.AchFull) if (a.Unlocked) u++;
                ach = u + " of " + gi.AchFull.Count + " achievements unlocked";
            }
            // achievements: show what is known now, and let the PC refresh the unlocks / icons in the background
            string state;
            if (!Secrets.HasSteam) state = "nokey";
            else if (gi != null && gi.SteamId <= 0) state = "none";
            else if (gi != null && gi.AchFull != null)
            {
                state = gi.AchFull.Count == 0 ? "none" : "ok";
                RefreshUnlocks(g);
                EnsureIcons(gi);
            }
            else if (infoBusy.ContainsKey(g.Id)) state = "loading";
            else if (webInfoTried.Add(g.Id)) { FetchInfo(g); state = "loading"; }
            else state = "none";

            System.Text.StringBuilder sb = new System.Text.StringBuilder("{");
            sb.Append("\"id\":").Append(WebServer.J(g.Id));
            sb.Append(",\"title\":").Append(WebServer.J(g.Title));
            sb.Append(",\"plays\":").Append(g.Plays);
            sb.Append(",\"time\":").Append(WebServer.J(g.PlaySeconds >= 60 ? FmtTime(g.PlaySeconds) : ""));
            sb.Append(",\"last\":").Append(WebServer.J(g.LastPlayed ?? ""));
            sb.Append(",\"tags\":").Append(WebServer.J(g.Tags ?? ""));
            sb.Append(",\"dev\":").Append(WebServer.J(gi != null ? gi.Developer : ""));
            sb.Append(",\"rel\":").Append(WebServer.J(gi != null ? gi.Released : ""));
            sb.Append(",\"genres\":").Append(WebServer.J(gi != null ? gi.Genres : ""));
            sb.Append(",\"syn\":").Append(WebServer.J(syn));
            sb.Append(",\"ach\":").Append(WebServer.J(ach));
            sb.Append(",\"achState\":").Append(WebServer.J(state));
            sb.Append(",\"unl\":").Append(WebServer.J(gi != null ? (gi.UnlockStatus ?? "") : ""));
            sb.Append(",\"achs\":[");
            if (state == "ok")
            {
                bool firstA = true;
                foreach (AchDetail a in gi.AchFull)
                {
                    if (!firstA) sb.Append(',');
                    firstA = false;
                    sb.Append("{\"id\":").Append(WebServer.J(a.Id));
                    sb.Append(",\"name\":").Append(WebServer.J(a.Name));
                    sb.Append(",\"desc\":").Append(WebServer.J(a.Desc));
                    sb.Append(",\"hid\":").Append(a.Hidden ? "true" : "false");
                    sb.Append(",\"pct\":").Append(a.Percent >= 0 ? a.Percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "-1");
                    sb.Append(",\"un\":").Append(a.Unlocked ? "true" : "false");
                    sb.Append(",\"t\":").Append(a.UnlockTime);
                    sb.Append('}');
                }
            }
            sb.Append(']');
            return sb.Append('}').ToString();
        }

        // same as pressing Play on the PC: the load screen shows and the game starts
        string WebPlay(Game g)
        {
            if (g == null) return "Game not found";
            if (loading != null) return "The PC is busy starting another game";
            string why;
            if (!DiskAllowsPlay(g, out why)) return why;
            string p = g.Path ?? "";
            bool isLink = p.IndexOf("://", StringComparison.Ordinal) > 0;
            if (!isLink && !File.Exists(p)) return "The game file was not found on the PC";
            StartLoading(g, false);
            return "ok";
        }

        // an achievement icon as stored on this PC (null when it has not been downloaded yet)
        internal byte[] WebAchIcon(string gameId, string achId)
        {
            Game g = WebFind(gameId);
            if (g == null || string.IsNullOrEmpty(achId)) return null;
            GameInfo gi;
            if (!infoMem.TryGetValue(g.Id, out gi) || gi.AchFull == null || gi.SteamId <= 0) return null;
            foreach (AchDetail a in gi.AchFull)
            {
                if (a.Id != achId) continue;
                string f = StoreInfo.IconFile(gi.SteamId, a);
                try { return File.Exists(f) ? File.ReadAllBytes(f) : null; }
                catch (Exception ex) { Data.Log("could not read an achievement icon for the phone page", ex); return null; }
            }
            return null;
        }

        // the floppy picture of a game as a PNG (drawn like in the library)
        internal byte[] WebCover(string id)
        {
            Game g = WebFind(id);
            if (g == null) return null;
            string key = g.Id + "|" + g.Art + "|" + g.Shell + "|" + g.FullArt + "|" + g.Title;
            byte[] b;
            if (webCovers.TryGetValue(key, out b)) return b;
            if (webCovers.Count > 400) webCovers.Clear();
            using (Bitmap bmp = new Bitmap(320, 320))
            {
                using (Graphics gr = Graphics.FromImage(bmp))
                {
                    gr.SmoothingMode = SmoothingMode.AntiAlias;
                    gr.Clear(Ui.Bg);
                    Ui.DrawFloppy(gr, new Rectangle(8, 8, 304, 304), g.Title, g.Shell, Data.GetArt(g.Art), g.FullArt);
                }
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    b = ms.ToArray();
                }
            }
            webCovers[key] = b;
            return b;
        }

        void ExportLibrary()
        {
            SaveFileDialog d = new SaveFileDialog();
            d.Filter = "Floppy Arcade backup (*.zip)|*.zip";
            d.FileName = "FloppyArcade-backup-" + DateTime.Now.ToString("yyyy-MM-dd") + ".zip";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Data.Save(store);
                Data.Export(d.FileName);
                Toast("BACKUP SAVED");
            }
            catch (Exception ex)
            {
                Data.Log("export failed", ex);
                MessageBox.Show(this, "The backup could not be saved:\n" + ex.Message, "Floppy Arcade");
            }
        }

        void RestoreLibrary()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "Floppy Arcade backup (*.zip)|*.zip";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            if (MessageBox.Show(this, "Restoring replaces your current library and game art with the backup.\n\nA copy of your current library is kept as library.before-restore.json in the data folder. Continue?", "Restore backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                int n = Data.Restore(d.FileName);
                store = Data.Load();
                selected = store.Games.Count > 0 ? store.Games[0] : null;
                hover = null; inDrive = null; loading = null; diskReady = false; quietNext = true;
                pageGame = null; search.Visible = !couch;
                tagFilter = null; scroll = 0;
                Sfx.On = !store.Cfg.SoundOff;
                poll.Interval = store.Cfg.PollMs;
                poll.Enabled = store.Cfg.CheckOn;
                if (store.Cfg.Couch != couch) SetCouch(store.Cfg.Couch);
                SyncTray();
                Invalidate();
                Toast("RESTORED " + n + " GAMES");
            }
            catch (Exception ex)
            {
                Data.Log("restore failed", ex);
                MessageBox.Show(this, "The backup could not be restored:\n" + ex.Message, "Floppy Arcade");
            }
        }

        bool InLibrary(string path, string args)
        {
            return store.Games.Exists(delegate(Game gm)
            {
                return string.Equals(gm.Path, path, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(gm.Args ?? "", args ?? "", StringComparison.OrdinalIgnoreCase);
            });
        }

        void ImportGames()
        {
            List<Found> found;
            List<Found> others;
            Cursor = Cursors.WaitCursor;
            try
            {
                found = Importer.Scan();
                others = Importer.ScanPrograms();
            }
            finally { Cursor = Cursors.Default; }
            found.RemoveAll(delegate(Found fnd) { return InLibrary(fnd.Path, fnd.Args); });
            others.RemoveAll(delegate(Found o)
            {
                if (InLibrary(o.Path, o.Args)) return true;
                foreach (Found f in found)
                    if (string.Equals(f.Path, o.Path, StringComparison.OrdinalIgnoreCase) || string.Equals(f.Exe, o.Path, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            });
            if (found.Count == 0 && others.Count == 0)
            {
                MessageBox.Show(this, "No new games were found. (Games that are already in your library are not listed.)\n\n" + Importer.Report
                    + "\n\nYou can also drag a game's .exe, shortcut or .url file onto this window, or use Add game.", "Import games");
                return;
            }
            ImportForm dlg = new ImportForm(found, others);
            if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Chosen.Count == 0) return;
            int n = 0;
            Cursor = Cursors.WaitCursor;
            try
            {
                foreach (Found pick in dlg.Chosen)
                {
                    Game ng = new Game();
                    ng.Id = Guid.NewGuid().ToString("N");
                    ng.Title = pick.Title;
                    ng.Path = pick.Path;
                    ng.Args = pick.Args;
                    ng.InstallDir = pick.InstallDir;
                    ng.Shell = n % Ui.ShellCols.Length;
                    try
                    {
                        Bitmap art = Data.AutoArt(pick.Path, pick.Exe);
                        if (art != null)
                        {
                            using (art) ng.Art = Data.ImportArtBitmap(ng.Id, art);
                        }
                    }
                    catch (Exception ex) { Data.Log("art for " + pick.Title + " failed", ex); }
                    store.Games.Add(ng);
                    n++;
                }
            }
            finally { Cursor = Cursors.Default; }
            Data.Save(store);
            Invalidate();
            Toast("IMPORTED " + n + (n == 1 ? " GAME" : " GAMES"));
        }

        // ---- drag and drop: drop a game's .exe, shortcut or .url onto the window to add it
        void OnDragFiles(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void OnDropFiles(object sender, DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            List<string> ok = new List<string>();
            foreach (string f in files)
            {
                string x = System.IO.Path.GetExtension(f).ToLowerInvariant();
                if (x == ".exe" || x == ".lnk" || x == ".url" || x == ".bat" || x == ".cmd") ok.Add(f);
            }
            if (ok.Count == 0) { Toast("DROP A GAME .EXE, SHORTCUT OR .URL"); return; }
            BeginInvoke(new MethodInvoker(delegate { AddDropped(ok); }));      // let the drag finish before a window opens
        }

        void AddDropped(List<string> files)
        {
            if (files.Count == 1)
            {
                Game g = new Game();
                g.Id = Guid.NewGuid().ToString("N");
                g.Title = System.IO.Path.GetFileNameWithoutExtension(files[0]);
                g.Path = files[0];
                GameForm f = new GameForm(g, true, LinkDiskInDrive, PrepareFloppy);
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    FinishSave(g, true);
                    selected = g;
                    if (diskReady && g.DiskId != null && g.DiskId == ReadMarker()) inDrive = g;
                }
                return;
            }
            int n = 0;
            Cursor = Cursors.WaitCursor;
            try
            {
                foreach (string p in files)
                {
                    if (InLibrary(p, null)) continue;
                    Game ng = new Game();
                    ng.Id = Guid.NewGuid().ToString("N");
                    ng.Title = System.IO.Path.GetFileNameWithoutExtension(p);
                    ng.Path = p;
                    ng.Shell = n % Ui.ShellCols.Length;
                    try
                    {
                        Bitmap art = Data.AutoArt(p, null);
                        if (art != null)
                        {
                            using (art) ng.Art = Data.ImportArtBitmap(ng.Id, art);
                        }
                    }
                    catch (Exception ex) { Data.Log("art for " + p + " failed", ex); }
                    store.Games.Add(ng);
                    n++;
                }
            }
            finally { Cursor = Cursors.Default; }
            if (n == 0) { Toast("ALREADY IN YOUR LIBRARY"); return; }
            Data.Save(store);
            Invalidate();
            Toast("ADDED " + n + (n == 1 ? " GAME" : " GAMES"));
        }

        // ---- launching
        // "Games only start when their floppy is in the drive": true when this game may start now
        bool DiskAllowsPlay(Game g, out string why)
        {
            why = null;
            if (!store.Cfg.RequireDisk) return true;
            string t = g.Title ?? "this game";
            if (t.Length > 22) t = t.Substring(0, 21) + "...";
            if (string.IsNullOrEmpty(g.DiskId)) { why = "No floppy is linked to " + t + " yet"; return false; }
            bool present;
            if (store.Cfg.CheckOn) present = diskReady;
            else
            {
                try { present = new DriveInfo(store.Cfg.Drive).IsReady; }
                catch (Exception ex) { Data.Log("could not check the floppy drive", ex); present = false; }
            }
            if (!present) { why = "Insert the floppy for " + t; return false; }
            string problem;
            string id = ReadMarker(out problem);
            if (id == null) { why = problem != null ? "Could not read the floppy" : "That is not a Floppy Arcade disk"; return false; }
            if (id != g.DiskId) { why = "Wrong floppy. Insert the one for " + t; return false; }
            return true;
        }

        void StartLoading(Game g, bool fromDisk)
        {
            if (loading != null) return;
            if (!fromDisk)
            {
                string why;
                if (!DiskAllowsPlay(g, out why)) { Toast(why.ToUpper()); Sfx.Play("back"); return; }
            }
            loading = g;
            selected = g;
            loadStart = DateTime.Now;
            insertMs = fromDisk ? InsertMs : 0;
            if (fromDisk)
            {
                clunkAt = loadStart.AddMilliseconds(InsertMs - 150);     // when the disk lands in the drive
                jingleAt = loadStart.AddMilliseconds(InsertMs + 250);
            }
            else
            {
                clunkAt = DateTime.MinValue;
                jingleAt = DateTime.MinValue;
                Sfx.Play("jingle");
            }
            anim.Enabled = true;
            if (!Visible || WindowState == FormWindowState.Minimized) ShowMe();
            Invalidate();
        }

        void CancelLoad()
        {
            loading = null;
            clunkAt = DateTime.MinValue;
            jingleAt = DateTime.MinValue;
            Sfx.Play("back");
            Invalidate();
        }

        void OnAnim(object sender, EventArgs e)
        {
            DateTime now = DateTime.Now;
            if (clunkAt != DateTime.MinValue && now >= clunkAt) { clunkAt = DateTime.MinValue; Sfx.Play("clunk"); }
            if (jingleAt != DateTime.MinValue && now >= jingleAt) { jingleAt = DateTime.MinValue; Sfx.Play("jingle"); }
            if (loading != null && (now - loadStart).TotalMilliseconds >= insertMs + LoadMs)
            {
                Game g = loading;
                loading = null;
                LaunchGame(g);
            }
            Invalidate();
            if (loading == null && !attract && DateTime.Now > toastUntil) anim.Enabled = false;
        }

        void LaunchGame(Game g)
        {
            string p = g.Path ?? "";
            bool isLink = p.IndexOf("://", StringComparison.Ordinal) > 0;
            if (!isLink && !File.Exists(p))
            {
                MessageBox.Show(this, "Could not find the game file:\n" + p + "\n\nUse Edit to point to it again.", "Floppy Arcade");
                return;
            }
            Process proc = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(p);
                psi.UseShellExecute = true;
                if (!isLink && !string.IsNullOrEmpty(g.Args)) psi.Arguments = g.Args;     // links (steam://, epic) cannot take arguments this way; Steam would show its 'custom arguments' warning
                if (!string.IsNullOrEmpty(g.WorkDir) && Directory.Exists(g.WorkDir)) psi.WorkingDirectory = g.WorkDir;
                else if (!isLink) psi.WorkingDirectory = System.IO.Path.GetDirectoryName(p);
                if (g.Admin) psi.Verb = "runas";
                proc = Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception wex)
            {
                if (wex.NativeErrorCode == 1223) { Toast("LAUNCH CANCELLED"); return; }     // the user said No to the admin prompt
                Data.Log("could not start " + p, wex);
                MessageBox.Show(this, "Could not start the game:\n" + wex.Message, "Floppy Arcade");
                return;
            }
            catch (Exception ex)
            {
                Data.Log("could not start " + p, ex);
                MessageBox.Show(this, "Could not start the game:\n" + ex.Message, "Floppy Arcade");
                return;
            }
            g.Plays++;
            g.LastPlayed = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Data.Save(store);
            StartTracking(g, proc, p);
            Toast("LAUNCHED " + g.Title);
            if (!store.Cfg.NoStayTop)
            {
                // stay in front until the game is running, so Steam's "Starting game" popup sits behind the launcher
                keepTop = true;
                keepTopUntil = DateTime.Now.AddSeconds(30);
                TopMost = true;
            }
            else if (store.Cfg.HideAfterLaunch) Hide();
        }

        // called when the game is seen running (or after 30 seconds): let go of the front and hide if asked to
        void EndKeepTop()
        {
            if (!keepTop) return;
            keepTop = false;
            TopMost = false;
            if (store.Cfg.HideAfterLaunch) Hide();
        }

        // ---- play time: watch the game from a background thread and add the minutes when it closes
        void StartTracking(Game g, Process proc, string path)
        {
            Session s = new Session();
            s.G = g;
            s.Started = DateTime.Now;
            s.AppId = Data.SteamAppId(path);
            try { if (proc != null) s.Pid = proc.Id; }
            catch (Exception ex) { Data.Log("process id not available", ex); }
            s.ProcName = string.IsNullOrEmpty(g.ProcName) ? null : g.ProcName;
            string dir = g.InstallDir;
            if (string.IsNullOrEmpty(dir) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                string d = dir.TrimEnd('\\');
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (d.Length > 3 && !d.StartsWith(win, StringComparison.OrdinalIgnoreCase)) s.Dir = d;
            }
            if (s.ProcName == null && s.AppId == 0 && s.Dir == null)
            {
                // a web shortcut (.url), or something else with no folder to watch: learn the game's process after it starts
                s.Learn = true;
                if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) s.Pid = 0;      // that process is only the browser handing off
                s.Before = new HashSet<int>();
                foreach (Process bp in Process.GetProcesses())
                {
                    try { s.Before.Add(bp.Id); }
                    catch (Exception ex3) { Data.Log("could not list a running process", ex3); }
                    finally { bp.Dispose(); }
                }
            }
            System.Threading.Thread t = new System.Threading.Thread(new System.Threading.ParameterizedThreadStart(delegate(object o)
            {
                Session ss = (Session)o;
                try { TrackLoop(ss); }
                finally { ss.Done = true; }
            }));
            t.IsBackground = true;
            t.Start(s);
            if (!store.Cfg.AchPopupOff && Secrets.HasSteam && Secrets.SteamId.Length > 0)
            {
                System.Threading.Thread w = new System.Threading.Thread(new System.Threading.ParameterizedThreadStart(AchWatch));
                w.IsBackground = true;
                w.Start(s);
            }
        }

        // ---- achievement popups: while a Steam game runs, ask Steam every ~25 seconds what is newly unlocked
        public class ToastData
        {
            public string Name, Desc, Game;
            public Image Icon;
        }

        Queue<ToastData> toastQ = new Queue<ToastData>();
        AchToast toastNow;

        void AchWatch(object o)
        {
            Session s = (Session)o;
            Game g = s.G;
            try
            {
                GameInfo gi = StoreInfo.Load(g);
                bool steamish = (gi != null && gi.SteamId > 0) || s.AppId > 0;
                if (!steamish) return;
                if (gi == null || gi.SteamId <= 0 || gi.AchFull == null)
                {
                    gi = StoreInfo.Fetch(g);
                    if (gi == null || gi.SteamId <= 0 || gi.AchFull == null) return;
                    StoreInfo.Save(g, gi);
                }
                if (gi.AchFull.Count == 0) return;                 // this game has no achievements
                if (StoreInfo.FetchUnlocks(gi) != "ok") return;     // private profile, no key, ...

                // what is unlocked right now is the starting point: only later unlocks pop up
                HashSet<string> known = new HashSet<string>();
                foreach (AchDetail a in gi.AchFull) if (a.Unlocked && a.Id != null) known.Add(a.Id);
                bool logged = false;

                while (!s.Done)
                {
                    for (int i = 0; i < 25 && !s.Done; i++) System.Threading.Thread.Sleep(1000);
                    if (s.Done) break;
                    try
                    {
                        if (StoreInfo.FetchUnlocks(gi) != "ok") continue;
                    }
                    catch (Exception ex)
                    {
                        if (!logged) { Data.Log("achievement check failed (will keep trying)", ex); logged = true; }
                        continue;
                    }
                    List<AchDetail> fresh = new List<AchDetail>();
                    foreach (AchDetail a in gi.AchFull)
                        if (a.Unlocked && a.Id != null && known.Add(a.Id)) fresh.Add(a);
                    if (fresh.Count == 0) continue;

                    foreach (AchDetail a in fresh)
                    {
                        try { if (!File.Exists(StoreInfo.IconFile(gi.SteamId, a))) StoreInfo.DownloadIcon(gi.SteamId, a); }
                        catch (Exception ex2) { Data.Log("could not download the icon for a new achievement", ex2); }
                    }
                    int appId = gi.SteamId;
                    GameInfo shown = gi;
                    try
                    {
                        BeginInvoke(new MethodInvoker(delegate
                        {
                            infoMem[g.Id] = shown;
                            StoreInfo.Save(g, shown);
                            foreach (AchDetail a in fresh) QueueToast(g, appId, a);
                            Invalidate();
                        }));
                    }
                    catch (Exception ex3) { Data.Log("could not show the achievement popup", ex3); }
                }
            }
            catch (Exception ex4) { Data.Log("achievement watching stopped", ex4); }
        }

        void QueueToast(Game g, int appId, AchDetail a)
        {
            if (store.Cfg.AchPopupOff) return;
            ToastData d = new ToastData();
            d.Name = a.Name ?? "Achievement";
            d.Desc = a.Desc;
            d.Game = g.Title;
            d.Icon = GetIcon(appId, a);
            toastQ.Enqueue(d);
            if (toastNow == null) ShowNextToast();
        }

        void ShowNextToast()
        {
            if (toastQ.Count == 0) { toastNow = null; return; }
            ToastData d = toastQ.Dequeue();
            Sfx.Play("ach");
            AchToast t = new AchToast(d);
            toastNow = t;
            t.FormClosed += delegate { toastNow = null; ShowNextToast(); };
            t.ShowToast();
        }

        // Settings > Test popup
        void TestToast()
        {
            ToastData d = new ToastData();
            d.Name = "Test achievement";
            d.Desc = "This is how an unlock will look over your game.";
            d.Game = "Floppy Arcade";
            toastQ.Enqueue(d);
            if (toastNow == null) ShowNextToast();
        }

        void TrackLoop(object o)
        {
            Session s = (Session)o;
            DateTime firstRun = DateTime.MinValue, lastRun = DateTime.MinValue;
            DateTime giveUp = s.Started.AddSeconds(s.AppId > 0 || s.Learn || s.ProcName != null ? 120 : 25);      // launchers can take a while to start the real game
            try
            {
                while (true)
                {
                    if (s.Learn && s.ProcName == null)
                    {
                        string learned = LearnProc(s);
                        if (learned != null) { s.ProcName = learned; RememberProc(s.G, learned); }
                    }
                    bool running = IsRunning(s);
                    DateTime now = DateTime.Now;
                    if (running)
                    {
                        if (firstRun == DateTime.MinValue)
                        {
                            firstRun = now;
                            try { if (IsHandleCreated) BeginInvoke(new MethodInvoker(EndKeepTop)); }
                            catch (Exception ex2) { Data.Log("could not tell the window the game started", ex2); }
                        }
                        lastRun = now;
                    }
                    else if (firstRun == DateTime.MinValue)
                    {
                        if (now > giveUp) break;                      // never saw it start
                    }
                    else if ((now - lastRun).TotalSeconds > 12) break;    // it has really closed
                    System.Threading.Thread.Sleep(3000);
                }
            }
            catch (Exception ex) { Data.Log("play time tracking stopped", ex); }
            if (firstRun == DateTime.MinValue) return;
            long secs = (long)(lastRun - firstRun).TotalSeconds;
            if (secs < 10) return;
            AddPlayTime(s.G, secs);
        }

        bool IsRunning(Session s)
        {
            if (s.AppId > 0 && SteamRunning(s.AppId)) return true;
            if (s.Pid > 0 && PidAlive(s.Pid)) return true;
            if (s.Dir != null && AnyUnder(s.Dir)) return true;
            if (s.ProcName != null && ProcRunning(s.ProcName)) return true;
            return false;
        }

        static bool ProcRunning(string name)
        {
            Process[] ps = null;
            try
            {
                ps = Process.GetProcessesByName(name);
                return ps.Length > 0;
            }
            catch (Exception ex) { Data.Log("process check failed for " + name, ex); return false; }
            finally
            {
                if (ps != null) foreach (Process p in ps) p.Dispose();
            }
        }

        static readonly string[] NotGames = {
            "explorer", "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "iexplore", "msedgewebview2",
            "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "battle.net", "agent", "ubisoftconnect", "upc", "uplay",
            "eadesktop", "ealauncher", "origin", "galaxyclient", "launcher", "dllhost", "applicationframehost", "searchhost",
            "startmenuexperiencehost", "textinputhost", "shellexperiencehost", "cmd", "conhost", "powershell", "windowsterminal",
            "discord", "spotify", "teams", "slack", "taskmgr", "notepad", "wscript", "floppyarcade", "devenv", "code" };

        // the biggest new window that is not a browser or launcher: that is almost certainly the game
        static string LearnProc(Session s)
        {
            string best = null;
            long bestMem = 0;
            Process[] all = Process.GetProcesses();
            foreach (Process p in all)
            {
                try
                {
                    if (s.Before != null && s.Before.Contains(p.Id)) continue;
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    string n = p.ProcessName;
                    if (Array.IndexOf(NotGames, n.ToLowerInvariant()) >= 0) continue;
                    long m = p.WorkingSet64;
                    if (m > bestMem) { best = n; bestMem = m; }
                }
                catch (Exception) { }      // protected or exiting processes cannot be inspected - that is expected
                finally { p.Dispose(); }
            }
            return bestMem > 100L * 1024 * 1024 ? best : null;
        }

        void RememberProc(Game g, string name)
        {
            MethodInvoker m = delegate
            {
                g.ProcName = name;
                Data.Save(store);
            };
            try { if (IsHandleCreated) BeginInvoke(m); }
            catch (Exception ex) { Data.Log("could not remember the game's process", ex); }
        }

        static bool SteamRunning(int appId)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\Apps\" + appId))
                {
                    if (k == null) return false;
                    object v = k.GetValue("Running");
                    return v != null && Convert.ToInt32(v) == 1;
                }
            }
            catch (Exception ex) { Data.Log("steam running check failed", ex); return false; }
        }

        static bool PidAlive(int pid)
        {
            try
            {
                using (Process q = Process.GetProcessById(pid))
                {
                    try { return !q.HasExited; }
                    catch (System.ComponentModel.Win32Exception) { return true; }    // an elevated game cannot be inspected, but it exists
                }
            }
            catch (ArgumentException) { return false; }     // no such process any more
        }

        static bool AnyUnder(string dir)
        {
            string prefix = dir.TrimEnd('\\') + "\\";
            int me = Process.GetCurrentProcess().Id;
            Process[] all = Process.GetProcesses();
            bool hit = false;
            foreach (Process p in all)
            {
                try
                {
                    if (!hit && p.Id != me)
                    {
                        string f = p.MainModule.FileName;
                        if (f != null && f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) hit = true;
                    }
                }
                catch (Exception) { }      // protected or exiting processes cannot be inspected - that is expected
                finally { p.Dispose(); }
            }
            return hit;
        }

        void AddPlayTime(Game g, long secs)
        {
            MethodInvoker m = delegate
            {
                g.PlaySeconds += secs;
                Data.Save(store);
                Invalidate();
            };
            try { if (IsHandleCreated) BeginInvoke(m); }
            catch (Exception ex) { Data.Log("could not record play time", ex); }
        }

        // ---- input
        Hit HitAt(Point p)
        {
            for (int i = hits.Count - 1; i >= 0; i--)
                if (hits[i].R.Contains(p)) return hits[i];
            return null;
        }

        void AddHit(Rectangle r, string k, Game g)
        {
            Hit h = new Hit(); h.R = r; h.K = k; h.G = g;
            hits.Add(h);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Math.Abs(e.X - lastMouse.X) + Math.Abs(e.Y - lastMouse.Y) > 3)
            {
                lastMouse = e.Location;
                Wake();
            }
            Hit h = HitAt(e.Location);
            Game hg = (h != null && h.K == "card") ? h.G : null;
            Cursor = h != null ? Cursors.Hand : Cursors.Default;
            if (hg != hover) { hover = hg; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Wake()) return;
            ActiveControl = null;        // so the arrow keys and Enter work after a click
            if (e.Button != MouseButtons.Left) return;
            Hit h = HitAt(e.Location);
            if (h == null) return;
            switch (h.K)
            {
                case "card": OpenPage(h.G); break;
                case "pageBack": ClosePage(); break;
                case "pagePlay": if (pageGame != null) StartLoading(pageGame, false); break;
                case "pageEdit": EditGame(pageGame); break;
                case "achAll": achFilter = 0; Sfx.Play("blip"); Invalidate(); break;
                case "achUnlocked": achFilter = 1; Sfx.Play("blip"); Invalidate(); break;
                case "achLocked": achFilter = 2; Sfx.Play("blip"); Invalidate(); break;
                case "achSort": achSort = (achSort + 1) % AchSortNames.Length; Sfx.Play("blip"); Invalidate(); break;
                case "pageMatch": PickMatch(pageGame); break;
                case "pageRefresh":
                    if (pageGame != null)
                    {
                        infoMem.Remove(pageGame.Id);
                        FetchInfo(pageGame);
                    }
                    break;
                case "star": ToggleFav(h.G); break;
                case "fav": ToggleFav(selected); break;
                case "play": if (selected != null) StartLoading(selected, false); break;
                case "edit": EditGame(selected); break;
                case "remove": RemoveGame(selected); break;
                case "add": AddGame(); break;
                case "import": ImportGames(); break;
                case "settings": ShowSettings(); break;
                case "couch": SetCouch(true); break;
                case "sound": ToggleSound(); break;
                case "toggle": ToggleCheck(); break;
                case "chipAll": if (pageGame != null) ClosePage(); filter = 0; scroll = 0; Sfx.Play("blip"); Invalidate(); break;
                case "chipDrive": filter = 1; scroll = 0; Sfx.Play("blip"); Invalidate(); break;
                case "chipFav": filter = 2; scroll = 0; Sfx.Play("blip"); Invalidate(); break;
                case "chipTag": CycleTag(); break;
                case "chipSort": CycleSort(1); break;
                case "cancel": CancelLoad(); break;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Wake();
            if (loading != null) return;
            scroll -= e.Delta / 2;
            if (scroll > maxScroll) scroll = maxScroll;
            if (scroll < 0) scroll = 0;
            Invalidate();
        }

        // ---- controller
        void OnPad(object sender, EventArgs e)
        {
            if (padIdx < 0)
            {
                if (DateTime.Now < nextScan) return;
                nextScan = DateTime.Now.AddSeconds(2);
                XState probe;
                for (int i = 0; i < 4; i++)
                    if (XInput.Get(i, out probe)) { padIdx = i; break; }
                if (padIdx < 0) return;
                padConnected = true;
                prevPad = 0;
                Invalidate();
            }
            XState st;
            if (!XInput.Get(padIdx, out st))
            {
                padIdx = -1; padConnected = false; Invalidate();
                return;
            }
            int b = st.Gamepad.wButtons;
            int lx = st.Gamepad.sThumbLX, ly = st.Gamepad.sThumbLY;
            if (lx < -16000) b |= 0x0004;
            if (lx > 16000) b |= 0x0008;
            if (ly > 16000) b |= 0x0001;
            if (ly < -16000) b |= 0x0002;
            int pressed = b & ~prevPad;
            prevPad = b;
            bool rt = st.Gamepad.bRightTrigger > 150, lt = st.Gamepad.bLeftTrigger > 150;
            bool rtP = rt && !prevRT, ltP = lt && !prevLT;
            prevRT = rt; prevLT = lt;
            bool active = Visible && WindowState != FormWindowState.Minimized && Form.ActiveForm == this;

            // hold Back + Start for about a second to bring the launcher back (works while a game is running)
            if ((b & 0x0030) == 0x0030)
            {
                if (comboSince == DateTime.MinValue) comboSince = DateTime.Now;
                else if (comboSince != DateTime.MaxValue && (DateTime.Now - comboSince).TotalMilliseconds > 900)
                {
                    comboSince = DateTime.MaxValue;
                    if (!active) ShowMe();
                }
            }
            else comboSince = DateTime.MinValue;

            if (!active) return;
            if (pressed != 0 || rtP || ltP || (b & 0x000F) != 0)
            {
                if (Wake()) return;       // the press that ends attract mode does nothing else
            }
            if (loading != null)
            {
                if ((pressed & 0x2000) != 0) CancelLoad();
                return;
            }
            if (pageGame != null)
            {
                if ((pressed & 0x1000) != 0) { StartLoading(pageGame, false); return; }     // A
                if ((pressed & 0x2000) != 0) { ClosePage(); return; }                       // B
                if ((pressed & 0x4000) != 0) { EditGame(pageGame); return; }                // X
                if ((pressed & 0x0080) != 0) { ToggleFav(pageGame); return; }               // right stick click
                if ((b & 0x0001) != 0) ScrollPage(-18);                                     // up / stick up
                if ((b & 0x0002) != 0) ScrollPage(18);
                if (rtP) { SetCouch(!couch); return; }
                return;
            }
            if ((pressed & 0x1000) != 0 && selected != null) { OpenPage(selected); return; }
            if ((pressed & 0x4000) != 0) { EditGame(selected); return; }
            if ((pressed & 0x8000) != 0) { ToggleCheck(); return; }
            if ((pressed & 0x0010) != 0) { AddGame(); return; }
            if ((pressed & 0x0020) != 0) { ShowSettings(); return; }
            if ((pressed & 0x0040) != 0) { CycleSort(1); return; }          // left stick click
            if ((pressed & 0x0080) != 0) { ToggleFav(selected); return; }   // right stick click
            if (rtP) { SetCouch(!couch); return; }                          // right trigger
            if (ltP) { CycleTag(); return; }                                // left trigger
            if ((pressed & 0x0100) != 0) { filter = 0; scroll = 0; Sfx.Play("blip"); Invalidate(); }
            if ((pressed & 0x0200) != 0) { filter = 1; scroll = 0; Sfx.Play("blip"); Invalidate(); }

            int dirs = b & 0x000F;
            if (dirs == 0) return;
            bool fire = false;
            if ((pressed & 0x000F) != 0) { fire = true; nextRepeat = DateTime.Now.AddMilliseconds(380); }
            else if (DateTime.Now >= nextRepeat) { fire = true; nextRepeat = DateTime.Now.AddMilliseconds(110); }
            if (!fire) return;
            int dx = 0, dy = 0;
            if ((dirs & 0x0001) != 0) dy = -1;
            else if ((dirs & 0x0002) != 0) dy = 1;
            else if ((dirs & 0x0004) != 0) dx = -1;
            else if ((dirs & 0x0008) != 0) dx = 1;
            MovePad(dx, dy);
        }

        void MovePad(int dx, int dy)
        {
            if (loading != null) return;
            List<Game> vis = VisibleGames();
            if (vis.Count == 0) return;
            Game old = selected;
            int idx = vis.IndexOf(selected);
            if (idx < 0) idx = 0;
            else idx += dx + dy * gridCols;
            if (idx < 0) idx = 0;
            if (idx >= vis.Count) idx = vis.Count - 1;
            selected = vis[idx];
            if (selected != old) Sfx.Play("blip");
            ensureSel = true;
            Invalidate();
        }

        void ShowLabel(Game g)
        {
            if (g == null) return;
            LabelForm f = new LabelForm(store.Cfg, g, store.Games);
            f.ShowDialog(this);
            Data.Save(store);
        }

        void PaintPadHints(Graphics g, int x, int y)
        {
            string[] keys = { "A", "B", "X", "Y", "START" };
            string[] labs = { "PLAY", "CANCEL", "EDIT", "DRIVE CHECK", "ADD" };
            Color[] cols = { Color.FromArgb(61, 220, 132), Color.FromArgb(255, 59, 78), Color.FromArgb(80, 140, 255), Color.FromArgb(255, 200, 60), Ui.Line };
            for (int i = 0; i < keys.Length; i++)
            {
                if (i == 4)
                {
                    Rectangle pill = new Rectangle(x, y, 54, 24);
                    Ui.FillRound(g, Ui.Line, pill, 12);
                    Ui.Str(g, "START", Ui.FMeta, Ui.Text, pill, Ui.Center);
                    x += 54;
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(cols[i])) g.FillEllipse(b, x, y, 24, 24);
                    Px.Draw(g, keys[i], x + (24 - Px.Width(keys[i], 2)) / 2, y + 5, 2, Color.Black);
                    x += 24;
                }
                SizeF sz = g.MeasureString(labs[i], Ui.FMeta);
                Ui.Str(g, labs[i], Ui.FMeta, Ui.Muted, new RectangleF(x + 8, y, sz.Width + 6, 24), Ui.Ell);
                x += 8 + (int)sz.Width + 22;
            }
        }

        // ---- painting
        List<Game> VisibleGames()
        {
            List<Game> v = new List<Game>();
            string q = search.Text.Trim().ToLowerInvariant();
            List<string> tags = Data.AllTags(store.Games);
            if (tagFilter != null && !tags.Contains(tagFilter)) tagFilter = null;
            foreach (Game g in store.Games)
            {
                if (filter == 1 && g != inDrive) continue;
                if (filter == 2 && !g.Fav) continue;
                if (tagFilter != null && !Data.TagList(g).Contains(tagFilter)) continue;
                if (q.Length > 0)
                {
                    string hay = ((g.Title ?? "") + " " + (g.Tags ?? "")).ToLowerInvariant();
                    if (hay.IndexOf(q, StringComparison.Ordinal) < 0) continue;
                }
                v.Add(g);
            }
            int mode = store.Cfg.SortMode;
            if (mode != 0)
            {
                Dictionary<Game, int> order = new Dictionary<Game, int>();
                for (int i = 0; i < store.Games.Count; i++) order[store.Games[i]] = i;
                v.Sort(delegate(Game a, Game b)
                {
                    int r = 0;
                    switch (mode)
                    {
                        case 1: r = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase); break;
                        case 2: r = b.Plays.CompareTo(a.Plays); break;
                        case 3: r = string.Compare(b.LastPlayed ?? "", a.LastPlayed ?? "", StringComparison.Ordinal); break;
                        case 4: r = b.PlaySeconds.CompareTo(a.PlaySeconds); break;
                        case 5:
                            r = (b == inDrive ? 1 : 0).CompareTo(a == inDrive ? 1 : 0);
                            if (r == 0) r = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
                            break;
                    }
                    if (r == 0) r = order[a].CompareTo(order[b]);     // keeps the sort stable
                    return r;
                });
            }
            return v;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            int W = ClientSize.Width, H = ClientSize.Height;
            hits.Clear();
            g.Clear(Ui.Bg);
            if (pageGame != null) PaintPage(g, W, H);
            else PaintMain(g, W, H);
            if (!couch)
            {
                PaintSide(g, H);
                if (pageGame == null) PaintDetail(g, W, H);
            }
            if (loading != null) PaintLoading(g, W, H);
            else if (attract) PaintAttract(g, W, H);
        }

        // ---- game page: click a game to open it (synopsis, achievements available, play button)
        void OpenPage(Game g)
        {
            if (g == null || loading != null) return;
            pageGame = g;
            selected = g;
            savedScroll = scroll;
            scroll = 0; maxScroll = 0;
            pageStatus = null;
            GameInfo gi;
            if (!infoMem.TryGetValue(g.Id, out gi))
            {
                gi = StoreInfo.Load(g);
                if (gi != null) infoMem[g.Id] = gi;
            }
            if (gi == null) FetchInfo(g);
            else if ((gi.AchFull == null || (gi.AchFull.Count > 0 && gi.AchFull[0].Id == null)) && Secrets.HasSteam && gi.SteamId > 0 && !infoTried.ContainsKey(g.Id))
            {
                infoTried[g.Id] = true;      // saved before the key was added (or by an older version): fetch the full list once
                FetchInfo(g);
            }
            else
            {
                RefreshUnlocks(g);           // quick check of what you have unlocked since last time
                EnsureIcons(gi);
            }
            search.Visible = false;
            Sfx.Play("blip");
            Invalidate();
        }

        void ClosePage()
        {
            if (pageGame == null) return;
            pageGame = null;
            scroll = savedScroll;
            search.Visible = !couch;
            ensureSel = true;
            Sfx.Play("back");
            Invalidate();
        }

        void ScrollPage(int d)
        {
            if (pageGame == null) return;
            scroll = Math.Max(0, Math.Min(maxScroll, scroll + d));
            Invalidate();
        }

        // downloads the store info on a background thread so the window never freezes
        void FetchInfo(Game g)
        {
            if (infoBusy.ContainsKey(g.Id)) return;
            infoBusy[g.Id] = true;
            pageStatus = null;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                GameInfo gi = null;
                string err = null;
                try { gi = StoreInfo.Fetch(g); }
                catch (Exception ex)
                {
                    Data.Log("could not fetch store info for " + g.Title, ex);
                    err = "Could not reach the Steam store. Check your internet connection, then press Refresh info.";
                }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        infoBusy.Remove(g.Id);
                        if (gi != null)
                        {
                            infoMem[g.Id] = gi;
                            StoreInfo.Save(g, gi);
                            EnsureIcons(gi);
                        }
                        if (pageGame == g) pageStatus = gi != null ? null : (err ?? "none");
                        Invalidate();
                    }));
                }
                catch (Exception ex2) { Data.Log("could not show store info", ex2); }
            });
            t.IsBackground = true;
            t.Start();
            Invalidate();
        }

        // draws wrapped text and returns how tall it was
        int DrawWrapped(Graphics g, string text, Font f, Color c, int x, int y, int w)
        {
            SizeF sz = g.MeasureString(text, f, w);
            using (SolidBrush b = new SolidBrush(c))
                g.DrawString(text, f, b, new RectangleF(x, y, w, sz.Height + 4));
            return (int)Math.Ceiling(sz.Height);
        }

        // ---- achievements grid helpers
        static readonly string[] AchSortNames = { "Steam order", "Rarest first", "Easiest first", "Unlocked first", "A-Z" };
        static readonly ImageAttributes GrayAttr = MakeGray();

        static ImageAttributes MakeGray()
        {
            ColorMatrix cm = new ColorMatrix(new float[][] {
                new float[] { 0.30f, 0.30f, 0.30f, 0, 0 },
                new float[] { 0.59f, 0.59f, 0.59f, 0, 0 },
                new float[] { 0.11f, 0.11f, 0.11f, 0, 0 },
                new float[] { 0, 0, 0, 0.55f, 0 },
                new float[] { 0, 0, 0, 0, 1 } });
            ImageAttributes ia = new ImageAttributes();
            ia.SetColorMatrix(cm);
            return ia;
        }

        static double RareKey(AchDetail a) { return a.Percent >= 0 ? a.Percent : 1000.0; }

        static string FromUnix(long t)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime().ToString("yyyy-MM-dd");
        }

        List<AchDetail> ShownAch(GameInfo gi, bool haveU)
        {
            List<AchDetail> v = new List<AchDetail>();
            foreach (AchDetail a in gi.AchFull)
            {
                if (haveU && achFilter == 1 && !a.Unlocked) continue;
                if (haveU && achFilter == 2 && a.Unlocked) continue;
                v.Add(a);
            }
            if (achSort != 0)
            {
                Dictionary<AchDetail, int> ord = new Dictionary<AchDetail, int>();
                for (int i = 0; i < gi.AchFull.Count; i++) ord[gi.AchFull[i]] = i;
                int mode = achSort;
                v.Sort(delegate(AchDetail a, AchDetail b)
                {
                    int r = 0;
                    switch (mode)
                    {
                        case 1: r = RareKey(a).CompareTo(RareKey(b)); break;
                        case 2: r = b.Percent.CompareTo(a.Percent); break;
                        case 3: r = (b.Unlocked ? 1 : 0).CompareTo(a.Unlocked ? 1 : 0); break;
                        case 4: r = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
                    }
                    if (r == 0) r = ord[a].CompareTo(ord[b]);      // keeps the order stable
                    return r;
                });
            }
            return v;
        }

        // the achievement icon from the saved copy on this PC, or null if it has not been downloaded yet
        Image GetIcon(int appId, AchDetail a)
        {
            string f = StoreInfo.IconFile(appId, a);
            Image img;
            if (iconMem.TryGetValue(f, out img)) return img;
            if (!File.Exists(f)) return null;
            img = Data.LoadFile(f);
            iconMem[f] = img;
            return img;
        }

        // downloads missing icons on a background thread and repaints as they arrive
        void EnsureIcons(GameInfo gi)
        {
            if (gi == null || gi.AchFull == null || gi.SteamId <= 0 || iconBusy.ContainsKey(gi.SteamId)) return;
            List<AchDetail> todo = new List<AchDetail>();
            foreach (AchDetail a in gi.AchFull)
                if (!string.IsNullOrEmpty(a.Icon) && !File.Exists(StoreInfo.IconFile(gi.SteamId, a))) todo.Add(a);
            if (todo.Count == 0) return;
            int appId = gi.SteamId;
            iconBusy[appId] = true;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                int n = 0;
                bool logged = false;
                foreach (AchDetail a in todo)
                {
                    try { StoreInfo.DownloadIcon(appId, a); }
                    catch (Exception ex)
                    {
                        if (!logged) { Data.Log("could not download an achievement icon (more may follow)", ex); logged = true; }
                    }
                    n++;
                    if (n % 6 == 0) PostRepaint();
                }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate { iconBusy.Remove(appId); Invalidate(); }));
                }
                catch (Exception ex2) { Data.Log("could not finish icon download", ex2); }
            });
            t.IsBackground = true;
            t.Start();
        }

        void PostRepaint()
        {
            try { BeginInvoke(new MethodInvoker(delegate { Invalidate(); })); }
            catch (Exception ex) { Data.Log("could not repaint", ex); }
        }

        // checks which achievements you have unlocked (quick call, done every time the page opens)
        void RefreshUnlocks(Game g)
        {
            GameInfo gi;
            if (!infoMem.TryGetValue(g.Id, out gi) || gi.AchFull == null) return;
            if (!Secrets.HasSteam || Secrets.SteamId.Length == 0 || unlockBusy.ContainsKey(g.Id)) return;
            unlockBusy[g.Id] = true;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                try { StoreInfo.FetchUnlocks(gi); }
                catch (Exception ex)
                {
                    Data.Log("could not read your unlocked achievements", ex);
                    gi.UnlockStatus = "error";
                }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        unlockBusy.Remove(g.Id);
                        StoreInfo.Save(g, gi);
                        Invalidate();
                    }));
                }
                catch (Exception ex2) { Data.Log("could not show unlocked achievements", ex2); }
            });
            t.IsBackground = true;
            t.Start();
        }

        // a chip whose click area is limited to the visible part of the page
        int ChipIn(Graphics g, int x, int y, string text, bool on, string kind, Rectangle clip)
        {
            SizeF sz = g.MeasureString(text, Ui.FBold);
            Rectangle r = new Rectangle(x, y, (int)sz.Width + 28, 32);
            if (on) Ui.FillRound(g, Ui.Text, r, 16);
            else Ui.StrokeRound(g, Ui.Line, r, 16, 1);
            Ui.Str(g, text, Ui.FBold, on ? Ui.Bg : Ui.Muted, r, Ui.Center);
            AddHit(Rectangle.Intersect(r, clip), kind, null);
            return r.Width;
        }

        void PaintAchTile(Graphics g, GameInfo gi, AchDetail a, Rectangle tr, bool haveU)
        {
            bool got = haveU && a.Unlocked;
            bool lit = !haveU || a.Unlocked;
            Ui.FillRound(g, Ui.Panel, tr, 10);
            Ui.StrokeRound(g, got ? Ui.Gold : Ui.Line, tr, 10, got ? 1.5f : 1f);
            Rectangle ir = new Rectangle(tr.X + 12, tr.Y + 12, 64, 64);
            Image ic = GetIcon(gi.SteamId, a);
            if (ic != null)
            {
                if (lit) g.DrawImage(ic, ir);
                else g.DrawImage(ic, ir, 0, 0, ic.Width, ic.Height, GraphicsUnit.Pixel, GrayAttr);
            }
            else
            {
                Ui.FillRound(g, Ui.Panel2, ir, 8);
                Ui.DrawStar(g, ir.X + 32, ir.Y + 32, 16f, lit ? Ui.Gold : Ui.Muted, false);
            }
            int tx = tr.X + 88, tw = tr.Width - 88 - 12;
            Ui.Str(g, a.Name ?? "", Ui.FBold, lit ? Ui.Text : Ui.Muted, new RectangleF(tx, tr.Y + 8, tw, 22), Ui.Ell);
            string dsc = string.IsNullOrEmpty(a.Desc) ? (a.Hidden ? "Hidden achievement" : "") : a.Desc;
            using (StringFormat sf = new StringFormat())
            {
                sf.Trimming = StringTrimming.EllipsisWord;
                sf.FormatFlags = StringFormatFlags.LineLimit;
                using (SolidBrush b = new SolidBrush(Ui.Muted))
                    g.DrawString(dsc, Ui.FMeta, b, new RectangleF(tx, tr.Y + 32, tw, 32), sf);
            }
            if (got && a.UnlockTime > 0)
                Ui.Str(g, "Unlocked " + FromUnix(a.UnlockTime), Ui.FMeta, Ui.Gold, new RectangleF(tx, tr.Bottom - 26, Math.Max(10, tw - 56), 20), Ui.Ell);
            if (a.Percent >= 0)
                Ui.Str(g, a.Percent.ToString("0.0") + "%", Ui.FMeta, a.Percent < 5.0 ? Ui.Gold : Ui.Muted, new RectangleF(tr.Right - 12 - 56, tr.Bottom - 26, 56, 20), Ui.Center);
        }

        // progress bar, filter chips and the tile grid; returns the y below it
        int PaintAchGrid(Graphics g, GameInfo gi, int rx, int ry, int rw, Rectangle area)
        {
            bool haveU = gi.UnlockStatus == "ok";
            int total = gi.AchFull.Count, got = 0;
            foreach (AchDetail a in gi.AchFull) if (a.Unlocked) got++;
            if (haveU)
            {
                Px.Draw(g, got + " OF " + total + " UNLOCKED", rx, ry, 3, Ui.Gold);
                int done = total == 0 ? 0 : (int)Math.Round(100.0 * got / total);
                Ui.Str(g, done + "% complete", Ui.FBold, Ui.Text, new RectangleF(rx + rw - 150, ry, 150, 24), Ui.Center);
                ry += 34;
                int segs = 30, gapS = 3;
                int segW = Math.Max(3, (rw - (segs - 1) * gapS) / segs);
                int filled = total == 0 ? 0 : (int)(segs * (double)got / total);
                for (int i = 0; i < segs; i++)
                    Ui.Fill(g, i < filled ? Ui.Gold : Ui.Line, rx + i * (segW + gapS), ry, segW, 12);
                ry += 28;
            }
            else
            {
                string hint;
                if (!Secrets.HasSteam) hint = "";
                else if (Secrets.SteamId.Length == 0) hint = "Add your Steam ID in Settings to see which ones you have unlocked.";
                else if (gi.UnlockStatus == "private") hint = "Steam says your game details are private. In Steam, open your profile, Edit Profile, Privacy Settings, and set Game details to Public. Then press Refresh info.";
                else if (gi.UnlockStatus == "none") hint = "Steam has no unlock data for this game on your account.";
                else if (gi.UnlockStatus == "error") hint = "Could not read your unlocks. Details are in the error log (Settings, Open error log).";
                else hint = unlockBusy.ContainsKey(pageGame.Id) || infoBusy.ContainsKey(pageGame.Id) ? "Checking which ones you have unlocked..." : "";
                ry += DrawWrapped(g, total + " achievements. " + hint, Ui.FBody, Ui.Muted, rx, ry, rw) + 12;
            }

            // filter and sort chips
            List<string> ct = new List<string>(), ck = new List<string>(); List<bool> con = new List<bool>();
            int nU = got, nL = total - got;
            ct.Add("All " + total); ck.Add("achAll"); con.Add(achFilter == 0);
            if (haveU)
            {
                ct.Add("Unlocked " + nU); ck.Add("achUnlocked"); con.Add(achFilter == 1);
                ct.Add("Locked " + nL); ck.Add("achLocked"); con.Add(achFilter == 2);
            }
            ct.Add("Sort: " + AchSortNames[achSort]); ck.Add("achSort"); con.Add(false);
            int cx = rx;
            for (int i = 0; i < ct.Count; i++)
            {
                int w = (int)g.MeasureString(ct[i], Ui.FBold).Width + 28;
                if (cx + w > rx + rw && cx > rx) { cx = rx; ry += 40; }
                cx += ChipIn(g, cx, ry, ct[i], con[i], ck[i], area) + 8;
            }
            ry += 32 + 16;

            List<AchDetail> list = ShownAch(gi, haveU);
            int gapT = 12, tileMin = couch ? 300 : 240, th = 94;
            int cols = Math.Max(1, (rw + gapT) / (tileMin + gapT));
            int tw = (rw - (cols - 1) * gapT) / cols;
            for (int i = 0; i < list.Count; i++)
            {
                int tx = rx + (i % cols) * (tw + gapT);
                int ty = ry + (i / cols) * (th + gapT);
                if (ty + th >= area.Y && ty <= area.Bottom)       // only draw the tiles that are on screen
                    PaintAchTile(g, gi, list[i], new Rectangle(tx, ty, tw, th), haveU);
            }
            if (list.Count == 0)
            {
                ry += DrawWrapped(g, "Nothing to show with this filter.", Ui.FBody, Ui.Muted, rx, ry, rw) + 8;
            }
            else ry += ((list.Count + cols - 1) / cols) * (th + gapT);
            ry += 4;
            ry += DrawWrapped(g, "Unlock data comes from Steam and refreshes each time you open this page. The percentage on each tile is how many Steam players have unlocked it.", Ui.FMeta, Color.FromArgb(120, 120, 128), rx, ry, rw) + 8;
            return ry;
        }

        void PaintPage(Graphics g, int W, int H)
        {
            Game gm = pageGame;
            int mx = SW, pad = couch ? 48 : 32;
            GameInfo gi;
            infoMem.TryGetValue(gm.Id, out gi);
            bool busy = infoBusy.ContainsKey(gm.Id);

            Rectangle back = new Rectangle(mx + pad, 22, 120, 32);
            Ui.StrokeRound(g, Ui.Line, back, 16, 1);
            Ui.Str(g, "< Library", Ui.FBold, Ui.Text, back, Ui.Center);
            AddHit(back, "pageBack", null);
            Rectangle star = new Rectangle(W - pad - 30, 22, 30, 30);
            Ui.DrawStar(g, star.X + 15, star.Y + 15, 13f, gm.Fav ? Ui.Gold : Ui.Muted, gm.Fav);
            AddHit(star, "fav", null);

            bool hintBar = padConnected || couch;
            if (padConnected) PaintPadHints(g, mx + pad, H - 46);
            else if (couch)
                Ui.Str(g, "Enter: play    Esc: back    E: edit    F: favorite    Up / Down: scroll    F11: leave couch mode", Ui.FBody, Ui.Muted, new RectangleF(mx + pad, H - 46, W - mx - 2 * pad, 24), Ui.Ell);
            Rectangle area = new Rectangle(mx + pad, 72, W - mx - 2 * pad, H - 72 - (hintBar ? 56 : 10));

            g.SetClip(area);
            int lw = Math.Max(180, Math.Min(300, area.Width * 3 / 10));
            int lx = area.X, rx = area.X + lw + 32, rw = area.Right - rx;
            int top = area.Y - scroll;

            // left column: the disk and the numbers
            Ui.DrawFloppy(g, new Rectangle(lx, top + 8, lw, lw), gm.Title, gm.Shell, Data.GetArt(gm.Art), gm.FullArt);
            int ly = top + 8 + lw + 22;
            if (gm == inDrive)
            {
                Ui.Fill(g, Ui.Green, lx, ly + 3, 8, 8);
                Px.Draw(g, "IN DRIVE " + store.Cfg.Drive + ":", lx + 14, ly, 2, Ui.Green);
                ly += 26;
            }
            string[] lab = { "Disk", "Plays", "Play time", "Last played", "Tags", "File" };
            string[] val = {
                gm.DiskId == null ? "Not linked" : gm.DiskId,
                gm.Plays.ToString(),
                FmtTime(gm.PlaySeconds),
                gm.LastPlayed == null ? "Never" : gm.LastPlayed,
                string.IsNullOrEmpty(gm.Tags) ? "-" : gm.Tags,
                gm.Path ?? ""
            };
            for (int i = 0; i < lab.Length; i++)
            {
                Ui.Str(g, lab[i], Ui.FMeta, Ui.Muted, new RectangleF(lx, ly, 86, 22), Ui.Ell);
                Ui.Str(g, val[i], Ui.FMeta, Ui.Text, new RectangleF(lx + 88, ly, lw - 88, 22), i == 5 ? Ui.EllPath : Ui.Ell);
                ly += 24;
            }

            // right column: title, details, buttons
            int ry = top + 8;
            int tpx = couch ? 5 : 4;
            List<string> tl = Px.Wrap(gm.Title, tpx, rw, 2);
            foreach (string ln in tl) { Px.Draw(g, ln, rx, ry, tpx, Ui.Text); ry += tpx * 8 + 4; }
            ry += 8;
            List<string> parts = new List<string>();
            if (gi != null)
            {
                if (!string.IsNullOrEmpty(gi.Developer)) parts.Add(gi.Developer);
                if (!string.IsNullOrEmpty(gi.Released)) parts.Add(gi.Released);
                if (!string.IsNullOrEmpty(gi.Genres)) parts.Add(gi.Genres);
            }
            if (parts.Count > 0)
            {
                Ui.Str(g, string.Join("   -   ", parts.ToArray()), Ui.FBody, Ui.Muted, new RectangleF(rx, ry, rw, 24), Ui.Ell);
                ry += 34;
            }

            int bwPlay = Math.Min(200, rw * 4 / 10);
            int bw2 = Math.Max(60, Math.Min(140, (rw - bwPlay - 24) / 2));
            Rectangle pl = new Rectangle(rx, ry, bwPlay, 52);
            Ui.FillRound(g, Ui.Red, pl, 10);
            Px.Draw(g, "PLAY >", pl.X + (pl.Width - Px.Width("PLAY >", 3)) / 2, pl.Y + 15, 3, Color.Black);
            AddHit(Rectangle.Intersect(pl, area), "pagePlay", null);
            Rectangle ed = new Rectangle(pl.Right + 12, ry, bw2, 52);
            Ui.StrokeRound(g, Ui.Line, ed, 10, 1);
            Ui.Str(g, "Edit game", Ui.FBold, Ui.Text, ed, Ui.Center);
            AddHit(Rectangle.Intersect(ed, area), "pageEdit", null);
            ry += 52 + 28;

            // synopsis in its own panel
            Font bf = couch ? Ui.FMetaC : Ui.FBody;
            Px.Draw(g, "SYNOPSIS", rx, ry, 2, Ui.Muted);
            Rectangle rf = new Rectangle(rx + rw - 110, ry - 4, 110, 22);
            Ui.Str(g, "Refresh info", Ui.FMeta, Ui.Muted, rf, Ui.Center);
            AddHit(Rectangle.Intersect(rf, area), "pageRefresh", null);
            Rectangle rm = new Rectangle(rf.X - 130, rf.Y, 122, 22);
            Ui.Str(g, "Wrong match?", Ui.FMeta, Ui.Muted, rm, Ui.Center);
            AddHit(Rectangle.Intersect(rm, area), "pageMatch", null);
            ry += 28;
            string syn = gm.Notes;
            bool own = !string.IsNullOrEmpty(syn);
            if (!own && gi != null) syn = gi.Synopsis;
            if (string.IsNullOrEmpty(syn))
            {
                if (busy) syn = "Loading info from the Steam store...";
                else if (gi != null) syn = "The store has no description for this game. You can write your own in Edit game.";
                else if (pageStatus != null && pageStatus != "none") syn = pageStatus;
                else syn = "No online info was found for this game. You can write your own synopsis in Edit game.";
            }
            bool showSrc = !own && gi != null && !string.IsNullOrEmpty(gi.Synopsis);
            int innerW = rw - 32;
            int sh = (int)Math.Ceiling(g.MeasureString(syn, bf, innerW).Height);
            Rectangle sp = new Rectangle(rx, ry, rw, sh + 28 + (showSrc ? 24 : 0));
            Ui.FillRound(g, Ui.Panel, sp, 12);
            Ui.StrokeRound(g, Ui.Line, sp, 12, 1);
            using (SolidBrush sb = new SolidBrush(Ui.Text))
                g.DrawString(syn, bf, sb, new RectangleF(rx + 16, ry + 14, innerW, sh + 4));
            if (showSrc)
            {
                string src = gi.Source == "RAWG" ? (gi.MatchName != null ? "From RAWG (closest match: " + gi.MatchName + ")" : "From RAWG") : (gi.Matched ? "From the Steam store page with the same title" : "From the Steam store");
                Ui.Str(g, src, Ui.FMeta, Color.FromArgb(120, 120, 128), new RectangleF(rx + 16, ry + 14 + sh + 6, innerW, 20), Ui.Ell);
            }
            ry += sp.Height + 30;

            // achievements
            Px.Draw(g, "ACHIEVEMENTS", rx, ry, 2, Ui.Muted);
            ry += 30;
            if (gi != null && gi.AchFull != null && gi.AchFull.Count > 0)
            {
                ry = PaintAchGrid(g, gi, rx, ry, rw, area);
            }
            else if (gi != null && gi.AchTotal > 0)
            {
                ry += DrawWrapped(g, gi.AchTotal + " achievements available", couch ? Ui.FTitleC : Ui.FBold, Ui.Text, rx, ry, rw) + 6;
                if (gi.Ach != null && gi.Ach.Count > 0)
                {
                    Ui.Str(g, "A few of them:", Ui.FMeta, Ui.Muted, new RectangleF(rx, ry, rw, 20), Ui.Ell);
                    ry += 26;
                    int colW = rw >= 520 ? rw / 2 : rw;
                    int perRow = rw >= 520 ? 2 : 1;
                    for (int i = 0; i < gi.Ach.Count; i++)
                    {
                        int cx = rx + (i % perRow) * colW;
                        int cy = ry + (i / perRow) * 28;
                        Ui.DrawStar(g, cx + 8, cy + 11, 7f, Ui.Gold, false);
                        Ui.Str(g, gi.Ach[i], Ui.FBody, Ui.Text, new RectangleF(cx + 24, cy, colW - 32, 24), Ui.Ell);
                    }
                    ry += ((gi.Ach.Count + perRow - 1) / perRow) * 28;
                }
                ry += 6;
                ry += DrawWrapped(g, Secrets.HasSteam ? "Could not load the full list from Steam. Check your API key in Settings, then press Refresh info." : "Steam only lists a handful here. Add a Steam API key in Settings to see the full list.", Ui.FMeta, Color.FromArgb(120, 120, 128), rx, ry, rw) + 4;
            }
            else if (gi != null)
            {
                ry += DrawWrapped(g, (gi.Source == "RAWG" ? "Achievement info is only available for games that have a Steam store page." : "This game has no Steam achievements."), bf, Ui.Muted, rx, ry, rw) + 6;
            }
            else
            {
                ry += DrawWrapped(g, busy ? "Loading..." : "Achievement info is only available for games that have a Steam store page.", bf, Ui.Muted, rx, ry, rw) + 6;
            }

            int contentBottom = Math.Max(ly, ry) + 20;
            maxScroll = Math.Max(0, contentBottom - top - area.Height);
            if (scroll > maxScroll) scroll = maxScroll;
            g.ResetClip();
            PaintToast(g, area);
        }

        void PaintSide(Graphics g, int H)
        {
            Ui.Fill(g, Ui.Side, 0, 0, SW, H);
            Ui.Fill(g, Ui.Line, SW - 1, 0, 1, H);
            Ui.DrawFloppy(g, new Rectangle(20, 22, 30, 30), "", 1, null, false);
            Px.Draw(g, "FLOPPY", 60, 20, 2, Ui.Text);
            Px.Draw(g, "ARCADE", 60, 38, 2, Ui.Red);

            string[] names = { "LIBRARY", "ADD GAME", "IMPORT GAMES", "SETTINGS", "COUCH MODE", Sfx.On ? "SOUND: ON" : "SOUND: OFF" };
            string[] kinds = { "chipAll", "add", "import", "settings", "couch", "sound" };
            for (int i = 0; i < names.Length; i++)
            {
                Rectangle r = new Rectangle(12, 80 + i * 44, SW - 24, 40);
                if (i == 0) Ui.FillRound(g, Ui.Panel2, r, 8);
                Color dot = Color.FromArgb(58, 58, 64);
                if (i == 0) dot = Ui.Red;
                else if (i == 5 && Sfx.On) dot = Ui.Green;
                Ui.Fill(g, dot, r.X + 14, r.Y + 16, 8, 8);
                Ui.Str(g, names[i], Ui.FBold, i == 0 ? Ui.Text : Ui.Muted, new RectangleF(r.X + 34, r.Y, r.Width - 40, r.Height), Ui.Ell);
                AddHit(r, kinds[i], null);
            }

            Rectangle card = new Rectangle(12, 80 + names.Length * 44 + 12, SW - 24, 150);
            Ui.FillRound(g, Ui.Panel, card, 12);
            Ui.StrokeRound(g, Ui.Line, card, 12, 1);
            Px.Draw(g, "DRIVE " + store.Cfg.Drive + ":", card.X + 16, card.Y + 16, 2, Ui.Muted);
            bool on = store.Cfg.CheckOn && diskReady;
            Ui.Fill(g, on ? Ui.Green : Color.FromArgb(90, 90, 96), card.X + 16, card.Y + 50, 10, 10);
            string status = !store.Cfg.CheckOn ? "Drive check off" : (diskReady ? (inDrive != null ? "Disk ready" : "Unknown disk") : "No disk");
            Ui.Str(g, status, Ui.FBody, Ui.Text, new RectangleF(card.X + 34, card.Y + 42, card.Width - 44, 26), Ui.Ell);
            Ui.Str(g, "Drive check", Ui.FMeta, Ui.Muted, new RectangleF(card.X + 16, card.Y + 88, 90, 18), Ui.Ell);
            Ui.Str(g, "Ctrl+Alt+F", Ui.FMeta, Ui.Muted, new RectangleF(card.X + 16, card.Y + 106, 90, 18), Ui.Ell);
            Rectangle sw = new Rectangle(card.Right - 16 - 44, card.Y + 94, 44, 24);
            Ui.FillRound(g, store.Cfg.CheckOn ? Ui.Green : Ui.Line, sw, 12);
            Ui.Fill(g, Ui.Bg, store.Cfg.CheckOn ? sw.Right - 21 : sw.X + 5, sw.Y + 4, 16, 16);
            AddHit(Rectangle.Inflate(sw, 6, 6), "toggle", null);

            for (int i = 0; i < 3; i++) Ui.DrawHeart(g, 20 + i * 29, H - 50, 3, Ui.Red);
            Px.Draw(g, "1UP", SW - 20 - Px.Width("1UP", 2), H - 48, 2, Ui.Text);
        }

        int Chip(Graphics g, int x, int y, string text, bool on, string kind)
        {
            SizeF sz = g.MeasureString(text, Ui.FBold);
            Rectangle r = new Rectangle(x, y, (int)sz.Width + 28, 32);
            if (on) Ui.FillRound(g, Ui.Text, r, 16);
            else Ui.StrokeRound(g, Ui.Line, r, 16, 1);
            Ui.Str(g, text, Ui.FBold, on ? Ui.Bg : Ui.Muted, r, Ui.Center);
            AddHit(r, kind, null);
            return r.Width;
        }

        int CardH(int fs) { return fs + (couch ? 146 : 120); }

        Rectangle StarRect(Rectangle cr, int fs)
        {
            return new Rectangle(cr.X + 14 + fs - 34, cr.Y + 16, 30, 30);
        }

        void PaintMain(Graphics g, int W, int H)
        {
            int mx = SW, mw = W - SW - DW, pad = couch ? 48 : 28;
            Px.Draw(g, "LIBRARY", mx + pad, 26, couch ? 6 : 4, Ui.Text);
            if (!couch)
            {
                Rectangle sb = new Rectangle(search.Left - 14, search.Top - 9, search.Width + 28, search.Height + 18);
                Ui.FillRound(g, Ui.Panel, sb, sb.Height / 2);
                Ui.StrokeRound(g, Ui.Line, sb, sb.Height / 2, 1);
            }

            // filter, tag and sort chips (they wrap onto a second line when the window is narrow)
            List<string> tags = Data.AllTags(store.Games);
            string[] ct = new string[5]; string[] ck = new string[5]; bool[] con = new bool[5];
            int cn = 0;
            ct[cn] = "All " + store.Games.Count; ck[cn] = "chipAll"; con[cn] = filter == 0; cn++;
            ct[cn] = "In drive " + (inDrive != null ? 1 : 0); ck[cn] = "chipDrive"; con[cn] = filter == 1; cn++;
            ct[cn] = "Favorites " + FavCount(); ck[cn] = "chipFav"; con[cn] = filter == 2; cn++;
            if (tags.Count > 0) { ct[cn] = "Tag: " + (tagFilter ?? "any"); ck[cn] = "chipTag"; con[cn] = tagFilter != null; cn++; }
            ct[cn] = "Sort: " + SortNames[store.Cfg.SortMode]; ck[cn] = "chipSort"; con[cn] = false; cn++;
            int chipLeft = mx + pad, chipRight = mx + mw - pad;
            int cx = chipLeft, cy = couch ? 90 : 76;
            for (int i = 0; i < cn; i++)
            {
                int w = (int)g.MeasureString(ct[i], Ui.FBold).Width + 28;
                if (cx + w > chipRight && cx > chipLeft) { cx = chipLeft; cy += 40; }
                cx += Chip(g, cx, cy, ct[i], con[i], ck[i]) + 8;
            }
            int areaTop = cy + 32 + 16;

            bool hintBar = padConnected || couch;
            if (padConnected) PaintPadHints(g, mx + pad, H - 46);
            else if (couch)
                Ui.Str(g, "Arrows: choose    Enter: play    F: favorite    S: sort    T: tag    M: sound    F11 or Esc: leave couch mode", Ui.FBody, Ui.Muted, new RectangleF(mx + pad, H - 46, mw - 2 * pad, 24), Ui.Ell);
            Rectangle area = new Rectangle(mx + pad, areaTop, mw - 2 * pad, H - areaTop - (hintBar ? 56 : 10));
            List<Game> vis = VisibleGames();
            if (vis.Count == 0) { PaintEmpty(g, area); maxScroll = 0; PaintToast(g, area); return; }
            int gap = couch ? 28 : 20, minW = couch ? 300 : 190;
            int cols = Math.Max(1, (area.Width + gap) / (minW + gap));
            gridCols = cols;
            int cw = (area.Width - (cols - 1) * gap) / cols;
            int fs = cw - 28;
            int ch = CardH(fs);
            int rows = (vis.Count + cols - 1) / cols;
            int total = rows * (ch + gap) - gap;
            maxScroll = Math.Max(0, total - area.Height);
            if (scroll > maxScroll) scroll = maxScroll;
            if (ensureSel)
            {
                int si = vis.IndexOf(selected);
                if (si >= 0)
                {
                    int top = (si / cols) * (ch + gap);
                    if (top < scroll) scroll = top;
                    else if (top + ch > scroll + area.Height) scroll = top + ch - area.Height;
                    if (scroll > maxScroll) scroll = maxScroll;
                    if (scroll < 0) scroll = 0;
                }
                ensureSel = false;
            }
            g.SetClip(area);
            for (int i = 0; i < vis.Count; i++)
            {
                Rectangle cr = new Rectangle(area.X + (i % cols) * (cw + gap), area.Y + (i / cols) * (ch + gap) - scroll, cw, ch);
                if (cr.Bottom < area.Y || cr.Top > area.Bottom) continue;
                PaintCard(g, cr, vis[i], fs);
                AddHit(Rectangle.Intersect(cr, area), "card", vis[i]);
                AddHit(Rectangle.Intersect(StarRect(cr, fs), area), "star", vis[i]);
            }
            g.ResetClip();
            PaintToast(g, area);
        }

        void PaintCard(Graphics g, Rectangle cr, Game gm, int fs)
        {
            bool sel = gm == selected;
            Ui.FillRound(g, gm == hover ? Ui.Panel2 : Ui.Panel, cr, 12);
            Ui.StrokeRound(g, sel ? Ui.Red : Ui.Line, cr, 12, sel ? (couch ? 3f : 2f) : 1f);
            Rectangle fr = new Rectangle(cr.X + 14, cr.Y + 14, fs, fs);
            Ui.DrawFloppy(g, fr, gm.Title, gm.Shell, Data.GetArt(gm.Art), gm.FullArt);

            Font ft = couch ? Ui.FTitleC : Ui.FTitle;
            Font fm = couch ? Ui.FMetaC : Ui.FMeta;
            int l1 = couch ? 30 : 22, l2 = couch ? 24 : 18;
            int ty = fr.Bottom + 10;
            Ui.Str(g, gm.Title, ft, Ui.Text, new RectangleF(cr.X + 14, ty, cr.Width - 28, l1), Ui.Ell);
            Ui.Str(g, gm.DiskId == null ? "Not linked" : "Disk " + gm.DiskId, fm, Ui.Muted, new RectangleF(cr.X + 14, ty + l1, cr.Width - 28, l2), Ui.Ell);
            int y3 = ty + l1 + l2 + 4;
            int tx = cr.X + 14;
            if (gm == inDrive)
            {
                Ui.Fill(g, Ui.Green, tx, y3 + 3, 8, 8);
                Px.Draw(g, "IN DRIVE", tx + 14, y3, 2, Ui.Green);
                tx += 14 + Px.Width("IN DRIVE", 2) + 12;
            }
            string pt = gm.Plays + (gm.Plays == 1 ? " play" : " plays") + (gm.PlaySeconds >= 60 ? "  -  " + FmtTime(gm.PlaySeconds) : "");
            Ui.Str(g, pt, fm, Ui.Muted, new RectangleF(tx, y3 - 2, Math.Max(10, cr.Right - 14 - tx), l2), Ui.Ell);
            if (!string.IsNullOrEmpty(gm.Tags))
                Ui.Str(g, gm.Tags, fm, Color.FromArgb(120, 120, 128), new RectangleF(cr.X + 14, y3 + l2 + 2, cr.Width - 28, l2), Ui.Ell);

            if (gm.Fav || gm == hover || sel)
            {
                Rectangle sr = StarRect(cr, fs);
                using (SolidBrush plate = new SolidBrush(Color.FromArgb(150, 10, 10, 11))) g.FillEllipse(plate, sr);
                Ui.DrawStar(g, sr.X + sr.Width / 2f, sr.Y + sr.Height / 2f, 11f, gm.Fav ? Ui.Gold : Ui.Muted, gm.Fav);
            }
        }

        void PaintEmpty(Graphics g, Rectangle area)
        {
            bool none = store.Games.Count == 0;
            int cx = area.X + area.Width / 2;
            int y = area.Y + Math.Max(10, (area.Height - 380) / 2);
            Ui.DrawFloppy(g, new Rectangle(cx - 80, y, 160, 160), none ? "NO GAMES YET" : "NOTHING HERE", 0, null, false);
            y += 190;
            string t = none ? "NO GAMES YET" : "NOTHING HERE";
            Px.Draw(g, t, cx - Px.Width(t, 3) / 2, y, 3, Ui.Text);
            y += 40;
            string msg = none ? "Add a game, import your installed games, drop a game file here, or put a new floppy in the drive." : "No games match this view.";
            Ui.Str(g, msg, Ui.FBody, Ui.Muted, new RectangleF(area.X, y, area.Width, 24), Ui.Center);
            if (none && !couch)
            {
                Rectangle b = new Rectangle(cx - 80, y + 40, 160, 44);
                Ui.FillRound(g, Ui.Red, b, 10);
                Px.Draw(g, "ADD GAME", cx - Px.Width("ADD GAME", 2) / 2, b.Y + 15, 2, Color.Black);
                AddHit(b, "add", null);
            }
        }

        void PaintToast(Graphics g, Rectangle area)
        {
            if (DateTime.Now > toastUntil || toast.Length == 0) return;
            SizeF sz = g.MeasureString(toast, Ui.FBold);
            Rectangle r = new Rectangle(area.X + (area.Width - ((int)sz.Width + 40)) / 2, area.Bottom - 50, (int)sz.Width + 40, 36);
            Ui.FillRound(g, Ui.Panel2, r, 18);
            Ui.StrokeRound(g, Ui.Line, r, 18, 1);
            Ui.Str(g, toast, Ui.FBold, Ui.Text, r, Ui.Center);
        }

        void PaintDetail(Graphics g, int W, int H)
        {
            int x0 = W - DW;
            Ui.Fill(g, Ui.Side, x0, 0, DW, H);
            Ui.Fill(g, Ui.Line, x0, 0, 1, H);
            int cx = x0 + 24, cw = DW - 48;
            Game gm = selected;
            int fsz = Math.Min(200, Math.Max(110, H - 428));
            if (gm == null)
            {
                Ui.DrawFloppy(g, new Rectangle(cx + (cw - fsz) / 2, 28, fsz, fsz), "SELECT A GAME", 0, null, false);
                Ui.Str(g, "Pick a game from the library, or put a linked floppy in the drive.", Ui.FBody, Ui.Muted, new RectangleF(cx, 28 + fsz + 22, cw, 60), Ui.Center);
                return;
            }
            Ui.DrawFloppy(g, new Rectangle(cx + (cw - fsz) / 2, 20, fsz, fsz), gm.Title, gm.Shell, Data.GetArt(gm.Art), gm.FullArt);
            Rectangle star = new Rectangle(cx - 4, 20, 30, 30);
            Ui.DrawStar(g, star.X + 15, star.Y + 15, 13f, gm.Fav ? Ui.Gold : Ui.Muted, gm.Fav);
            AddHit(star, "fav", null);
            int y = 20 + fsz + 16;
            if (gm == inDrive)
            {
                Ui.Fill(g, Ui.Green, cx, y + 3, 8, 8);
                Px.Draw(g, "IN DRIVE " + store.Cfg.Drive + ":", cx + 14, y, 2, Ui.Green);
            }
            y += 24;
            List<string> tl = Px.Wrap(gm.Title, 2, cw, 2);
            foreach (string ln in tl) { Px.Draw(g, ln, cx, y, 2, Ui.Text); y += 20; }
            y += 8;
            string[] lab = { "Disk", "File", "Plays", "Play time", "Last played", "Tags" };
            string[] val = {
                gm.DiskId == null ? "Not linked" : gm.DiskId,
                gm.Path ?? "",
                gm.Plays.ToString(),
                FmtTime(gm.PlaySeconds),
                gm.LastPlayed == null ? "Never" : gm.LastPlayed,
                string.IsNullOrEmpty(gm.Tags) ? "-" : gm.Tags
            };
            for (int i = 0; i < lab.Length; i++)
            {
                Ui.Str(g, lab[i], Ui.FMeta, Ui.Muted, new RectangleF(cx, y, 80, 22), Ui.Ell);
                Ui.Str(g, val[i], Ui.FMeta, Ui.Text, new RectangleF(cx + 82, y, cw - 82, 22), i == 1 ? Ui.EllPath : Ui.Ell);
                y += 24;
            }
            Rectangle rm = new Rectangle(cx, H - 48, cw, 28);
            Ui.Str(g, "Remove from library", Ui.FMeta, Ui.Muted, rm, Ui.Center);
            AddHit(rm, "remove", null);
            Rectangle ed = new Rectangle(cx, H - 102, cw, 44);
            Ui.StrokeRound(g, Ui.Line, ed, 10, 1);
            Ui.Str(g, "Edit game", Ui.FBold, Ui.Text, ed, Ui.Center);
            AddHit(ed, "edit", null);
            Rectangle pl = new Rectangle(cx, H - 168, cw, 52);
            Ui.FillRound(g, Ui.Red, pl, 10);
            Px.Draw(g, "PLAY >", pl.X + (pl.Width - Px.Width("PLAY >", 3)) / 2, pl.Y + 15, 3, Color.Black);
            AddHit(pl, "play", null);
        }

        // the floppy slides up into a drive slot, then the normal loading screen takes over
        void PaintInsert(Graphics g, int W, int H, double t)
        {
            Game gm = loading;
            int fsz = Math.Min(couch ? 300 : 240, Math.Max(120, H - 380));
            int slotY = Math.Max(80, Math.Min(H - 220 - fsz, (H - fsz) / 2 - 60));
            double e = 1 - Math.Pow(1 - t, 3);
            int top0 = slotY + 120, top1 = slotY - fsz + 36;
            int fy = (int)(top0 + (top1 - top0) * e);
            int fx = (W - fsz) / 2;
            GraphicsState st = g.Save();
            g.SetClip(new Rectangle(0, slotY, W, H - slotY));
            Ui.DrawFloppy(g, new Rectangle(fx, fy, fsz, fsz), gm.Title, gm.Shell, Data.GetArt(gm.Art), gm.FullArt);
            g.Restore(st);
            int dw = fsz + 90;
            Rectangle body = new Rectangle((W - dw) / 2, slotY - 74, dw, 74);
            Ui.FillRound(g, Ui.Panel2, body, 10);
            Ui.StrokeRound(g, Ui.Line, body, 10, 1);
            Ui.Fill(g, Color.FromArgb(5, 5, 6), body.X + 24, slotY - 18, dw - 48 - 36, 8);
            Ui.Fill(g, t < 1 ? Ui.Red : Ui.Green, body.Right - 36, slotY - 20, 10, 10);
            Px.Draw(g, "DRIVE " + store.Cfg.Drive + ":", body.X + 24, slotY - 58, 2, Ui.Muted);
            string msg = "INSERTING...";
            Px.Draw(g, msg, (W - Px.Width(msg, 3)) / 2, H - 104, 3, Ui.Text);
        }

        void PaintLoading(Graphics g, int W, int H)
        {
            hits.Clear();
            using (SolidBrush b = new SolidBrush(Color.FromArgb(244, 10, 10, 11))) g.FillRectangle(b, 0, 0, W, H);
            double el = (DateTime.Now - loadStart).TotalMilliseconds;
            if (el < insertMs)
            {
                PaintInsert(g, W, H, el / insertMs);
                Rectangle ib = new Rectangle((W - 140) / 2, H - 64, 140, 40);
                Ui.StrokeRound(g, Ui.Line, ib, 10, 1);
                Ui.Str(g, "Cancel", Ui.FBold, Ui.Text, ib, Ui.Center);
                AddHit(ib, "cancel", null);
                return;
            }
            double p = Math.Min(1.0, (el - insertMs) / LoadMs);
            int fsz = Math.Min(couch ? 340 : 240, Math.Max(120, H - 262));
            int y = Math.Max(10, (H - (fsz + 242)) / 2);
            Ui.DrawFloppy(g, new Rectangle((W - fsz) / 2, y, fsz, fsz), loading.Title, loading.Shell, Data.GetArt(loading.Art), loading.FullArt);
            y += fsz + 28;
            string t = "NOW LOADING";
            Px.Draw(g, t, (W - Px.Width(t, 4)) / 2, y, 4, Ui.Text);
            y += 28 + 24;
            int bw = 28, bh = 20, bgap = 6;
            int bx = (W - (10 * bw + 9 * bgap)) / 2;
            int filled = (int)(p * 10);
            for (int i = 0; i < 10; i++) Ui.Fill(g, i < filled ? Ui.Text : Ui.Line, bx + i * (bw + bgap), y, bw, bh);
            y += bh + 20;
            string info = (loading == inDrive ? "Disk detected in " + store.Cfg.Drive + ": - launching " : "Launching ") + loading.Title;
            Ui.Str(g, info, Ui.FBody, Ui.Muted, new RectangleF(0, y, W, 22), Ui.Center);
            y += 40;
            int hx = (W - 83) / 2;
            for (int i = 0; i < 3; i++) Ui.DrawHeart(g, hx + i * 31, y, 3, Ui.Red);
            y += 18 + 24;
            Rectangle cb = new Rectangle((W - 140) / 2, y, 140, 40);
            Ui.StrokeRound(g, Ui.Line, cb, 10, 1);
            Ui.Str(g, "Cancel", Ui.FBold, Ui.Text, cb, Ui.Center);
            AddHit(cb, "cancel", null);
        }

        // arcade-style idle screen: your disks drift past one by one
        void PaintAttract(Graphics g, int W, int H)
        {
            hits.Clear();
            using (SolidBrush b = new SolidBrush(Color.FromArgb(240, 10, 10, 11))) g.FillRectangle(b, 0, 0, W, H);
            List<Game> list = store.Games;
            if (list.Count == 0) return;
            const double SlideMs = 4200.0;
            double el = (DateTime.Now - attractStart).TotalMilliseconds;
            int slide = (int)(el / SlideMs);
            Game gm = list[slide % list.Count];
            double ph = el - slide * SlideMs;
            int fsz = Math.Min(couch ? 340 : 280, Math.Max(120, H - 340));
            int bob = (int)(Math.Sin(el / 450.0) * 8);
            int y = Math.Max(10, (H - (fsz + 190)) / 2) + bob;
            Ui.DrawFloppy(g, new Rectangle((W - fsz) / 2, y, fsz, fsz), gm.Title, gm.Shell, Data.GetArt(gm.Art), gm.FullArt);
            y += fsz + 30;
            Ui.DrawFitText(g, new Rectangle(40, y, W - 80, 36), gm.Title, 4, Ui.Text);
            y += 52;
            string meta = gm.Plays == 0 ? "NEVER PLAYED" : gm.Plays + (gm.Plays == 1 ? " PLAY" : " PLAYS") + (gm.PlaySeconds >= 60 ? "  -  " + FmtTime(gm.PlaySeconds) : "");
            Px.Draw(g, meta, (W - Px.Width(meta, 2)) / 2, y, 2, Ui.Muted);
            y += 44;
            if (((int)(el / 600)) % 2 == 0)
            {
                string msg = "INSERT FLOPPY OR PRESS ANY KEY";
                Px.Draw(g, msg, (W - Px.Width(msg, 3)) / 2, y, 3, Ui.Red);
            }
            // quick fade between disks
            int alpha = 0;
            if (ph < 300) alpha = (int)(255 * (1 - ph / 300));
            else if (ph > SlideMs - 300) alpha = (int)(255 * (ph - (SlideMs - 300)) / 300);
            if (alpha > 0)
            {
                using (SolidBrush fade = new SolidBrush(Color.FromArgb(Math.Min(255, alpha), 10, 10, 11))) g.FillRectangle(fade, 0, 0, W, H);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool hidden = false;
            foreach (string a in args)
                if (string.Equals(a, "/tray", StringComparison.OrdinalIgnoreCase)) hidden = true;
            bool created;
            using (System.Threading.Mutex m = new System.Threading.Mutex(true, "FloppyArcadeSingleInstance", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(hidden));
            }
        }
    }
}
