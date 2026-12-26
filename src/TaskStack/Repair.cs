using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TaskStack
{
    /// <summary>Notices when a program in a group has moved, and works out where it went.</summary>
    internal static class Repair
    {
        private const StringComparison NoCase = StringComparison.OrdinalIgnoreCase;
        private static bool IsLink(string p) => p.EndsWith(".lnk", NoCase);
        private static bool IsStoreId(string p) => p.StartsWith("shell:", NoCase);

        /// <summary>The path that should exist but doesn't, or null when all is well (or can't be checked).</summary>
        public static string MissingPath(Member m)
        {
            if (IsStoreId(m.Launch))
            {
                if (!Catalog.Resolves(m.Launch)) return m.Launch;
                // Store apps change folder with every update, so their exe path proves nothing.
                return m.Exe == null || m.Exe.IndexOf(@"\WindowsApps\", NoCase) >= 0 ? null : Gone(m.Exe);
            }
            if (IsLink(m.Launch))
                return Gone(m.Launch) ?? Gone(m.Exe ?? Shortcuts.Read(m.Launch)?.Target);
            // A self-updating app is started through its updater, so check both.
            return Gone(m.Launch) ?? Gone(m.Exe);
        }

        public static bool IsMissing(Member m) => MissingPath(m) != null;

        private static string Gone(string path) => !Checkable(path) || Existing(path) != null ? null : path;

        // Web links aren't files, and a sleeping network share would freeze the panel.
        private static bool Checkable(string p) => p != null && p.Length > 3 && p[1] == ':' && p[2] == '\\';

        /// <summary>The real file or folder behind a path, newest first when it contains a * folder.</summary>
        internal static string Existing(string path)
        {
            int star = path.IndexOf('*');
            if (star < 0) return File.Exists(path) || Directory.Exists(path) ? path : null;
            var tail = path.Substring(star + 2);
            return SubFolders(path.Substring(0, star - 1)).Select(d => Path.Combine(d, tail)).Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }

        private static IEnumerable<string> SubFolders(string dir)
        {
            try { return Directory.GetDirectories(dir); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return new string[0]; }
        }

        /// <summary>Changes whenever the program's file does, so its icon is read again after an update.</summary>
        public static string Stamp(Member m)
        {
            var file = Checkable(m.Exe) ? Existing(m.Exe) : Checkable(m.Launch) ? Existing(m.Launch) : null;
            return file == null ? "0" : file.ToLowerInvariant() + File.GetLastWriteTimeUtc(file).Ticks;
        }

        /// <summary>Our best guess at where a missing program is now. Only ever offered, never applied unasked.</summary>
        public static string Suggest(Member m)
        {
            // The user may have pinned the new version already.
            var pin = Catalog.Pinned().FirstOrDefault(p => string.Equals(p.Name, m.Name, NoCase) && p.Exe != null && !IsMissing(p));
            if (pin != null) return pin.Launch;
            // Windows can follow a file that was moved or renamed on the same drive.
            if (IsLink(m.Launch) && File.Exists(m.Launch))
            {
                var tracked = Shortcuts.Track(m.Launch);
                if (tracked != null && File.Exists(tracked) && !string.Equals(tracked, m.Exe, NoCase)) return tracked;
            }
            return Checkable(m.Exe) && m.Exe.IndexOf('*') < 0 ? OtherVersion(m.Exe) : null;
        }

        /// <summary>tool_1-2_win64\tool.exe is gone: look for tool_1-3_win64\tool.exe beside it.</summary>
        internal static string OtherVersion(string path)
        {
            var parts = path.Split('\\');
            for (int i = parts.Length - 2; i > 0; i--)
            {
                if (!parts[i].Any(char.IsDigit)) continue;
                var parent = string.Join("\\", parts.Take(i)) + "\\";
                if (!Directory.Exists(parent)) continue;
                const string version = @"\d+(?:[._-]\d+)*";
                var like = "^" + string.Join(version, Regex.Split(parts[i], version).Select(Regex.Escape)) + "$";
                var rest = string.Join("\\", parts.Skip(i + 1));
                var found = SubFolders(parent).Where(d => Regex.IsMatch(Path.GetFileName(d), like, RegexOptions.IgnoreCase))
                    .Select(d => Path.Combine(d, rest)).Where(File.Exists)
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>Points an app at its new file, keeping its name and any options its shortcut had.</summary>
        public static void Repoint(Member m, string file)
        {
            if (IsLink(m.Launch) && File.Exists(m.Launch) && file.EndsWith(".exe", NoCase))
            {
                Shortcuts.Retarget(m.Launch, file);
                m.Exe = Catalog.ExePattern(file, Shortcuts.Read(m.Launch)?.Args);
                return;
            }
            var fresh = Catalog.FromFile(file);
            if (fresh == null) return;
            // Options typed for the old program still apply when only the program moved.
            bool keepArgs = !IsLink(file) && fresh.Args == null;
            fresh = Catalog.Adopt(fresh);
            m.Launch = fresh.Launch;
            m.Exe = fresh.Exe;
            m.AppId = fresh.AppId;
            if (!keepArgs) m.Args = fresh.Args;
        }
    }
}
