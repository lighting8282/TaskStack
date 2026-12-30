using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TaskStack
{
    /// <summary>Finds things that can go in a group.</summary>
    internal static class Catalog
    {
        private const string AppsFolder = @"shell:AppsFolder\";

        /// <summary>Apps pinned to the taskbar, leaving out our own groups.</summary>
        public static List<Member> Pinned() => !Directory.Exists(Store.PinnedDir) ? new List<Member>() :
            Directory.GetFiles(Store.PinnedDir, "*.lnk")
                .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase)
                .Select(FromFile)
                .Where(m => m != null && m.AppId?.StartsWith(Group.AppIdPrefix) != true)
                .ToList();

        /// <summary>Apps with a window open now. <paramref name="known"/> supplies better names and launch commands.</summary>
        public static List<Member> Open(IEnumerable<Member> known, Func<IntPtr, string> originalAppId)
        {
            var found = new List<Member>();
            var knownList = known.ToList();
            int me = Process.GetCurrentProcess().Id;
            foreach (var h in WindowTools.TaskbarWindows())
            {
                if (WindowTools.IsCloaked(h)) continue;
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid == me) continue;
                var w = WindowTools.Describe(h, originalAppId(h));
                if (string.IsNullOrEmpty(w.Title)) continue;
                var m = knownList.FirstOrDefault(k => Matcher.Matches(k, w)) ?? FromWindow(w);
                if (m != null && !found.Any(f => f.SameAs(m))) found.Add(m);
            }
            return found;
        }

        private static Member FromWindow(WindowInfo w)
        {
            if (w.AppId == WindowTools.ExplorerAppId || WindowTools.FileName(w.Exe) == "applicationframehost.exe")
                return w.AppId == null ? null : new Member { Name = AppName(w.AppId) ?? w.Title, Launch = AppsFolder + w.AppId, AppId = w.AppId };
            if (w.Exe == null || WindowTools.FileName(w.Exe) == "explorer.exe") return null;
            // Start it the way the Start menu does when it's listed there; packaged exes refuse a direct launch.
            var listed = w.AppId == null ? null : AppName(w.AppId);
            if (listed != null) return new Member { Name = listed, Launch = AppsFolder + w.AppId, AppId = w.AppId, Exe = ExePattern(w.Exe, null) };
            var m = FromExe(w.Exe, null);
            m.AppId = w.AppId;
            return m;
        }

        /// <summary>
        /// The app behind a taskbar button. Its id is either one the app chose or the path of its program.
        /// Null if we can't tell, so nothing wrong is ever added.
        /// </summary>
        public static Member FromButton(TaskbarButton b, Func<IntPtr, string> originalAppId)
        {
            var path = ExpandId(b.AppId);
            bool Is(Member m) => string.Equals(m.AppId, b.AppId, StringComparison.OrdinalIgnoreCase) || path != null && m.Exe != null && Matcher.PathMatches(m.Exe, path);
            var pinned = Pinned();
            // Two pins can run the same program with different options; the button's name tells them apart.
            var found = pinned.Where(Is).OrderByDescending(m => b.Name != null && b.Name.StartsWith(m.Name, StringComparison.CurrentCultureIgnoreCase) ? m.Name.Length : 0).FirstOrDefault()
                ?? Open(pinned, originalAppId).FirstOrDefault(Is);
            if (found != null) return found;

            var iid = typeof(Native.IShellItem2).GUID;
            if (Native.SHCreateItemFromParsingName(AppsFolder + b.AppId, IntPtr.Zero, ref iid, out var o) >= 0)
                try
                {
                    var it = (Native.IShellItem2)o;
                    return new Member { Name = DisplayName(it, 0) ?? b.Name, Launch = AppsFolder + b.AppId, AppId = b.AppId, Exe = ExePattern(GetString(it, Native.PKEY_Link_TargetParsingPath), GetString(it, Native.PKEY_Link_Arguments)) };
                }
                finally { Marshal.ReleaseComObject(o); }
            return path != null && File.Exists(path) ? FromFile(path) : null;
        }

        /// <summary>Windows shortens well-known folders in ids to {guid}\rest. Null if the id isn't a path.</summary>
        internal static string ExpandId(string id)
        {
            var m = Regex.Match(id, @"^(\{[0-9a-f-]{36}\})(\\.+)$", RegexOptions.IgnoreCase);
            if (!m.Success) return id.Length > 3 && id[1] == ':' && id[2] == '\\' ? id : null;
            var folder = new Guid(m.Groups[1].Value);
            if (Native.SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out var p) < 0) return null;
            try { return Marshal.PtrToStringUni(p) + m.Groups[2].Value; } finally { Marshal.FreeCoTaskMem(p); }
        }

        private static string AppName(string appId)
        {
            var iid = typeof(Native.IShellItem2).GUID;
            if (Native.SHCreateItemFromParsingName(AppsFolder + appId, IntPtr.Zero, ref iid, out var o) < 0) return null;
            try { return DisplayName((Native.IShellItem2)o, 0); } finally { Marshal.ReleaseComObject(o); }
        }

        /// <summary>Does Windows still know this shell item?</summary>
        public static bool Resolves(string parsingName)
        {
            var iid = typeof(Native.IShellItem2).GUID;
            if (Native.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var o) < 0) return false;
            Marshal.ReleaseComObject(o);
            return true;
        }

        /// <summary>Everything in the Start menu's app list. Slow (a second or so): call off the UI thread.</summary>
        public static List<Member> Installed()
        {
            var list = new List<Member>();
            var iidItem = typeof(Native.IShellItem2).GUID;
            if (Native.SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iidItem, out var folder) < 0) return list;
            var bhid = new Guid("94F60519-2850-4924-AA5A-D15E84868039"); // BHID_EnumItems
            var iidEnum = typeof(Native.IEnumShellItems).GUID;
            if (((Native.IShellItem2)folder).BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out var e) < 0) return list;
            var items = (Native.IEnumShellItems)e;
            while (items.Next(1, out var it, out uint got) == 0 && got == 1)
            {
                try
                {
                    var name = DisplayName(it, 0);
                    var id = DisplayName(it, 0x80018001); // SIGDN_PARENTRELATIVEPARSING
                    if (name == null || id == null) continue;
                    var target = GetString(it, Native.PKEY_Link_TargetParsingPath);
                    // Skip help pages, uninstallers and web links that installers scatter around.
                    if (target != null && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.HasExtension(target)) continue;
                    if (Regex.IsMatch(name, @"^uninstall\b|\buninstall(er)?$", RegexOptions.IgnoreCase)) continue;
                    list.Add(new Member
                    {
                        Name = name, Launch = AppsFolder + id, AppId = id,
                        Exe = ExePattern(target, GetString(it, Native.PKEY_Link_Arguments)),
                    });
                }
                finally { Marshal.ReleaseComObject(it); }
            }
            return list.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Turns a file, folder or .lnk into an app entry. Null if it can't be read.</summary>
        public static Member FromFile(string file)
        {
            if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? FromExe(file, null)
                    : new Member { Name = Path.GetFileNameWithoutExtension(file.TrimEnd('\\')) is var n && n != "" ? n : file, Launch = file };
            var link = Shortcuts.Read(file);
            if (link == null) return null;
            return new Member { Name = Path.GetFileNameWithoutExtension(file), Launch = file, AppId = link.AppId, Exe = ExePattern(link.Target, link.Args) };
        }

        private static Member FromExe(string exe, string args)
        {
            string name = null;
            try { name = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim(); } catch (IOException) { }
            if (string.IsNullOrEmpty(name) || name.Length > 60) name = Path.GetFileNameWithoutExtension(exe);
            var m = new Member { Name = name, Launch = exe, Args = args, Exe = ExePattern(exe, args) };
            // Self-updating apps move to a new folder with each version; start them through their updater.
            if (m.Exe.Contains("*"))
            {
                var updater = Path.Combine(m.Exe.Substring(0, m.Exe.IndexOf('*')), "Update.exe");
                if (File.Exists(updater)) { m.Launch = updater; m.Args = "--processStart " + Path.GetFileName(exe); }
            }
            return m;
        }

        /// <summary>The exe that will own the app's windows, given what its shortcut runs.</summary>
        internal static string ExePattern(string target, string args)
        {
            if (target == null || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            if (WindowTools.FileName(target) == "explorer.exe") return null;
            var start = Regex.Match(args ?? "", @"--processStart[ =]""?([^""\s]+\.exe)", RegexOptions.IgnoreCase);
            if (WindowTools.FileName(target) == "update.exe" && start.Success)
                return Path.GetDirectoryName(target) + @"\*\" + start.Groups[1].Value;
            // Discord-style layout: a starter next to Update.exe, with the real program in app-<version>.
            var dir = Path.GetDirectoryName(target);
            if (File.Exists(Path.Combine(dir, "Update.exe")) && Directory.EnumerateDirectories(dir, "app-*").Any(d => File.Exists(Path.Combine(d, Path.GetFileName(target)))))
                return dir + @"\*\" + Path.GetFileName(target);
            return Regex.Replace(target, @"\\app-\d[^\\]*\\(?=[^\\]+$)", @"\*\");
        }

        /// <summary>Shortcuts are copied in, so the group keeps working after the original is unpinned.</summary>
        public static Member Adopt(Member m)
        {
            if (!m.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return m;
            var dir = Store.Dir("Apps");
            if (m.Launch.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return m;
            var copy = Path.Combine(dir, Path.GetFileNameWithoutExtension(m.Launch) + " " + Guid.NewGuid().ToString("N").Substring(0, 6) + ".lnk");
            File.Copy(m.Launch, copy);
            return new Member { Name = m.Name, Launch = copy, Args = m.Args, AppId = m.AppId, Exe = m.Exe };
        }

        private static string DisplayName(Native.IShellItem2 it, uint kind)
        {
            if (it.GetDisplayName(kind, out var p) < 0) return null;
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }

        private static string GetString(Native.IShellItem2 it, Native.PROPERTYKEY key)
        {
            if (it.GetString(ref key, out var p) < 0) return null;
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }
    }
}
