using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;

namespace TaskStack
{
    /// <summary>
    /// Saves groups to a single file and brings them back, here or on another PC. The file is a zip with
    /// the groups and TaskStack's own copies of their shortcuts and pictures.
    /// </summary>
    internal static class Backup
    {
        private const string Here = @"%TaskStack%\"; // stands for the data folder, which differs per user
        private const int MaxFile = 20 << 20, KeepDaily = 14;

        public static void Write(Config config, string file)
        {
            var copy = Clone(config);
            var home = Store.Home.TrimEnd('\\') + "\\";
            var tmp = file + ".tmp";
            using (var s = File.Create(tmp))
            using (var zip = new ZipArchive(s, ZipArchiveMode.Create))
            {
                var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string Pack(string path)
                {
                    if (path == null || !path.StartsWith(home, StringComparison.OrdinalIgnoreCase)) return path;
                    var rest = path.Substring(home.Length);
                    var entry = "files/" + rest.Replace('\\', '/');
                    if (File.Exists(path) && IsOurs(entry) && done.Add(entry))
                        using (var from = File.OpenRead(path)) using (var to = zip.CreateEntry(entry).Open()) from.CopyTo(to);
                    return Here + rest;
                }
                foreach (var g in copy.Groups)
                {
                    g.CustomIcon = Pack(g.CustomIcon);
                    foreach (var m in g.Members) m.Launch = Pack(m.Launch);
                }
                using (var to = zip.CreateEntry("groups.json").Open()) Store.Write(copy, to);
            }
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }

        /// <summary>What a backup holds. Throws <see cref="InvalidDataException"/> if it isn't one of ours.</summary>
        internal sealed class Contents
        {
            public Config Config;
            public Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        }

        public static Contents Read(string file)
        {
            var c = new Contents();
            try
            {
                using (var zip = ZipFile.OpenRead(file))
                {
                    var list = zip.GetEntry("groups.json") ?? throw new InvalidDataException("There are no groups in it.");
                    using (var s = new MemoryStream(Bytes(list))) c.Config = Store.Read(s);
                    foreach (var e in zip.Entries.Where(e => IsOurs(e.FullName))) c.Files[Here + e.FullName.Substring(6).Replace('/', '\\')] = Bytes(e);
                }
            }
            catch (Exception ex) when (ex is SerializationException || ex is FormatException || ex is System.Xml.XmlException) { throw new InvalidDataException("Its list of groups is damaged.", ex); }
            // Ids become file names and arguments, so nothing but the kind we make may come in.
            if (c.Config.Groups.Any(g => g.Id == null || !Regex.IsMatch(g.Id, "^[0-9a-f]{12}$") || g.Members.Any(m => m?.Launch == null || m.Name == null)))
                throw new InvalidDataException("Its list of groups is damaged.");
            return c;
        }

        /// <summary>
        /// Puts the groups of a backup back as they were. Groups made since then stay. Returns the restored ones.
        /// </summary>
        public static List<Group> Restore(Contents from, Config into)
        {
            foreach (var f in from.Files)
            {
                var to = Path.Combine(Store.Home, f.Key.Substring(Here.Length));
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.WriteAllBytes(to, f.Value);
            }
            string Unpack(string p) => p != null && p.StartsWith(Here, StringComparison.OrdinalIgnoreCase) ? Path.Combine(Store.Home, p.Substring(Here.Length)) : p;
            var back = Clone(from.Config).Groups;
            foreach (var g in back)
            {
                g.CustomIcon = Unpack(g.CustomIcon);
                if (g.CustomIcon != null && !File.Exists(g.CustomIcon)) g.CustomIcon = null;
                foreach (var m in g.Members) m.Launch = Unpack(m.Launch);
                int at = into.Groups.FindIndex(x => x.Id == g.Id);
                if (at >= 0) into.Groups[at] = g; else into.Groups.Add(g);
            }
            return back;
        }

        public static string Folder => Store.Dir("Backups");

        /// <summary>Before the first change of each day, keeps the groups as they were.</summary>
        public static void Daily()
        {
            try
            {
                if (!File.Exists(Store.ConfigFile)) return;
                var today = Path.Combine(Folder, "Automatic " + DateTime.Now.ToString("yyyy-MM-dd") + ".zip");
                if (File.Exists(today)) return;
                Config was;
                using (var s = File.OpenRead(Store.ConfigFile)) was = Store.Read(s);
                if (was.Groups.Count == 0) return;
                Write(was, today);
                foreach (var old in Directory.GetFiles(Folder, "Automatic *.zip").OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepDaily)) File.Delete(old);
            }
            // A backup that fails must never stop the change itself from being saved.
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException || ex is FormatException || ex is System.Xml.XmlException) { App.Log(ex); }
        }

        // Only plain files in the two folders we use: a name can't lead anywhere else.
        private static bool IsOurs(string entry) => Regex.IsMatch(entry, @"^files/(Apps/[^/\\:]+\.lnk|Icons/custom-[^/\\:]+\.(ico|png|jpe?g|bmp|gif))$", RegexOptions.IgnoreCase);

        private static byte[] Bytes(ZipArchiveEntry e)
        {
            if (e.Length > MaxFile) throw new InvalidDataException("It holds a file that's too big.");
            using (var s = e.Open()) using (var m = new MemoryStream())
            {
                var part = new byte[81920]; int n;
                while ((n = s.Read(part, 0, part.Length)) > 0) { m.Write(part, 0, n); if (m.Length > MaxFile) throw new InvalidDataException("It holds a file that's too big."); }
                return m.ToArray();
            }
        }

        private static Config Clone(Config c)
        {
            using (var s = new MemoryStream())
            {
                Store.Write(c, s);
                return Store.Read(new MemoryStream(s.ToArray()));
            }
        }
    }
}
