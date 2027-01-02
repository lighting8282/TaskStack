using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TaskStack
{
    /// <summary>The parts of a .lnk file we care about.</summary>
    internal sealed class LinkInfo { public string File, Target, Args, AppId; }

    internal static class Shortcuts
    {
        public static LinkInfo Read(string file)
        {
            var link = (Native.IShellLinkW)new Native.ShellLink();
            try
            {
                if (((Native.IPersistFile)link).Load(file, 0) < 0) return null;
                var info = new LinkInfo { File = file };
                var sb = new StringBuilder(2048);
                if (link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0) >= 0 && sb.Length > 0) info.Target = Environment.ExpandEnvironmentVariables(sb.ToString());
                sb.Clear();
                if (link.GetArguments(sb, sb.Capacity) >= 0 && sb.Length > 0) info.Args = sb.ToString();
                info.AppId = Native.ReadString((Native.IPropertyStore)link, Native.PKEY_AppUserModel_ID);
                return info;
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        /// <summary>The file and index a shortcut takes its icon from.</summary>
        public static string IconSource(string file, out int index)
        {
            index = 0;
            var link = (Native.IShellLinkW)new Native.ShellLink();
            try
            {
                if (((Native.IPersistFile)link).Load(file, 0) < 0) return null;
                var sb = new StringBuilder(2048);
                if (link.GetIconLocation(sb, sb.Capacity, out index) >= 0 && sb.Length > 0) return Environment.ExpandEnvironmentVariables(sb.ToString());
                index = 0;
                return link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0) >= 0 && sb.Length > 0 ? Environment.ExpandEnvironmentVariables(sb.ToString()) : null;
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        /// <summary>Asks Windows where a shortcut's file was moved to. Null if it doesn't know.</summary>
        public static string Track(string file)
        {
            var link = (Native.IShellLinkW)new Native.ShellLink();
            try
            {
                if (((Native.IPersistFile)link).Load(file, 0) < 0) return null;
                // No dialogs, don't rewrite the file, no guessing by similar name; give up after a second.
                if (link.Resolve(IntPtr.Zero, 0x1 | 0x8 | 0x10 | (1000u << 16)) != 0) return null;
                var sb = new StringBuilder(2048);
                return link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0) >= 0 && sb.Length > 0 ? sb.ToString() : null;
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        /// <summary>Changes which program a shortcut opens and leaves its other settings alone.</summary>
        public static void Retarget(string file, string exe)
        {
            var link = (Native.IShellLinkW)new Native.ShellLink();
            try
            {
                Marshal.ThrowExceptionForHR(((Native.IPersistFile)link).Load(file, 2)); // read-write
                string Get(Func<StringBuilder, int> read) { var sb = new StringBuilder(2048); return read(sb) >= 0 ? Environment.ExpandEnvironmentVariables(sb.ToString()) : ""; }
                var old = Get(sb => link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0));
                int index = 0;
                var icon = Get(sb => link.GetIconLocation(sb, sb.Capacity, out index));
                var start = Get(sb => link.GetWorkingDirectory(sb, sb.Capacity));
                link.SetPath(exe);
                if (start == "" || !Directory.Exists(start) || Same(start.TrimEnd('\\'), Path.GetDirectoryName(old == "" ? exe : old)))
                    link.SetWorkingDirectory(Path.GetDirectoryName(exe));
                if (icon != "" && (Same(icon, old) || !File.Exists(icon))) link.SetIconLocation(exe, Same(icon, old) ? index : 0);
                Marshal.ThrowExceptionForHR(((Native.IPersistFile)link).Save(file, true));
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        /// <summary>The group's shortcut, which is what gets pinned.</summary>
        public static string PathFor(Group g)
        {
            var bad = Path.GetInvalidFileNameChars();
            var name = new string((g.Name ?? "").Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
            return Path.Combine(Store.Dir("Shortcuts"), (name == "" ? "Group" : name) + ".lnk");
        }

        /// <summary>Brings the icon, shortcut, pinned button and right-click menu in line with the group.</summary>
        /// <param name="pins">The pinned shortcuts to update, if not those of the taskbar.</param>
        public static void Publish(Group g, string pins = null)
        {
            var icon = WriteGroupIcon(g);
            var path = PathFor(g);
            foreach (var old in Ours(Store.Dir("Shortcuts"), g).Where(f => !Same(f, path)).ToList()) File.Delete(old);
            // Two groups can share a name; the second gets its id added.
            if (File.Exists(path) && Read(path)?.AppId != g.AppId)
                path = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + " " + g.Id.Substring(0, 4) + ".lnk");
            WriteLink(path, g, icon);

            // Windows pins a copy of the shortcut, so that copy needs the new icon too.
            bool redrawn = false;
            foreach (var pin in Ours(pins ?? Store.PinnedDir, g))
            {
                redrawn |= !Same(IconSource(pin, out _), icon);
                WriteLink(pin, g, icon);
                Native.SHChangeNotify(0x2000, 0x5 | 0x1000, pin, IntPtr.Zero); // SHCNE_UPDATEITEM, path, flush
            }
            foreach (var old in Directory.GetFiles(Store.Dir("Icons"), "g-" + g.Id + "-*.ico").Where(f => !Same(f, icon)))
                try { File.Delete(old); } catch (IOException) { }
            // The taskbar keeps showing the old picture of a pinned shortcut that changed, until it's told to look at all icons again.
            if (redrawn && pins == null) RedrawTaskbar();
            WriteJumpList(g);
        }

        internal static Action RedrawTaskbar = () =>
        {
            if (!PinnedBar.IsReal) return;
            TellTaskbar();
            // Right after a shortcut changed, the taskbar may not have read it again yet and redraws the old picture.
            _again.Change(1500, System.Threading.Timeout.Infinite);
        };
        private static void TellTaskbar() => Native.SHChangeNotify(0x08000000, 0, null, IntPtr.Zero); // SHCNE_ASSOCCHANGED
        private static readonly System.Threading.Timer _again = new System.Threading.Timer(_ => TellTaskbar());

        public static void Unpublish(Group g)
        {
            foreach (var f in Ours(Store.Dir("Shortcuts"), g).ToList()) File.Delete(f);
            // Leave the icon file if it's still pinned, so the leftover button isn't blank.
            if (!IsPinned(g))
                foreach (var f in Directory.GetFiles(Store.Dir("Icons"), "g-" + g.Id + "-*.ico")) try { File.Delete(f); } catch (IOException) { }
            var list = (Native.ICustomDestinationList)new Native.DestinationList();
            try { list.DeleteList(g.AppId); } catch (COMException) { } catch (FileNotFoundException) { }
            finally { Marshal.ReleaseComObject(list); }
        }

        public static string ShortcutOf(Group g) => Ours(Store.Dir("Shortcuts"), g).FirstOrDefault();
        public static string[] PinsOf(Group g) => Ours(Store.PinnedDir, g).ToArray();
        public static string PinOf(Group g) => PinsOf(g).FirstOrDefault();
        public static bool IsPinned(Group g) => Ours(Store.PinnedDir, g).Any();

        private static IEnumerable<string> Ours(string dir, Group g) =>
            Directory.Exists(dir) ? Directory.GetFiles(dir, "*.lnk").Where(f => Read(f)?.AppId == g.AppId) : Enumerable.Empty<string>();

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>Makes a shortcut that opens an app.</summary>
        public static void WriteFor(Member m, string file)
        {
            var link = (Native.IShellLinkW)new Native.ShellLink();
            try
            {
                link.SetPath(m.Launch);
                if (m.Args != null) link.SetArguments(m.Args);
                if (File.Exists(m.Launch)) link.SetWorkingDirectory(Path.GetDirectoryName(m.Launch));
                // The app's windows say which button they belong to, if they have an id of their own.
                if (m.AppId != null) { var props = (Native.IPropertyStore)link; Native.WriteString(props, Native.PKEY_AppUserModel_ID, m.AppId); Marshal.ThrowExceptionForHR(props.Commit()); }
                Marshal.ThrowExceptionForHR(((Native.IPersistFile)link).Save(file, true));
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        private static void WriteLink(string file, Group g, string icon)
        {
            var link = (Native.IShellLinkW)new Native.ShellLink();
            try
            {
                link.SetPath(Store.Exe);
                link.SetArguments("--group " + g.Id);
                link.SetWorkingDirectory(Store.Home);
                link.SetIconLocation(icon, 0);
                var names = string.Join(", ", g.Members.Select(m => m.Name));
                link.SetDescription(names.Length > 250 ? names.Substring(0, 250) + "…" : names);
                var props = (Native.IPropertyStore)link;
                Native.WriteString(props, Native.PKEY_AppUserModel_ID, g.AppId);
                Marshal.ThrowExceptionForHR(props.Commit());
                Marshal.ThrowExceptionForHR(((Native.IPersistFile)link).Save(file, true));
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        private static string Hash(string s)
        {
            using (var sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 10).ToLowerInvariant();
        }

        // Explorer caches icons by file name, so a changed icon gets a new name.
        private static string GroupIconFile(Group g)
        {
            // Covers every app, not just the four drawn, because the right-click menu shows them all.
            var key = "2|" /* raise it when the right-click menu changes */ + (g.CustomIcon != null ? g.CustomIcon + File.GetLastWriteTimeUtc(g.CustomIcon).Ticks : "")
                + string.Join("|", g.Members.Select(m => Path.GetFileName(MemberIconFile(m))));
            return Path.Combine(Store.Dir("Icons"), "g-" + g.Id + "-" + Hash(key) + ".ico");
        }

        /// <summary>True when an app in the group has been updated since its icons were made.</summary>
        public static bool IsStale(Group g) => !File.Exists(GroupIconFile(g));

        private static string WriteGroupIcon(Group g)
        {
            foreach (var m in g.Members) MemberIcon(m);
            var file = GroupIconFile(g);
            if (!File.Exists(file)) Icons.WriteIco(file, s => Icons.ForGroup(g, s));
            return file;
        }

        private static string MemberPrefix(Member m) => "m-" + Hash(m.Launch + "|" + m.Name);

        /// <summary>The icon last saved for an app, which still works once the program itself is gone.</summary>
        public static string SavedIcon(Member m) =>
            Directory.GetFiles(Store.Dir("Icons"), MemberPrefix(m) + "-*.ico").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

        private static string MemberIconFile(Member m) =>
            (Repair.IsMissing(m) ? SavedIcon(m) : null)
            ?? Path.Combine(Store.Dir("Icons"), MemberPrefix(m) + "-" + Hash(Repair.Stamp(m)) + ".ico");

        private static string MemberIcon(Member m)
        {
            var file = MemberIconFile(m);
            if (File.Exists(file)) return file;
            Icons.WriteIco(file, s => Icons.For(m, s));
            foreach (var old in Directory.GetFiles(Store.Dir("Icons"), MemberPrefix(m) + "-*.ico").Where(f => !Same(f, file)))
                try { File.Delete(old); } catch (IOException) { }
            return file;
        }

        /// <summary>Right-clicking the group's button lists its apps.</summary>
        private static void WriteJumpList(Group g)
        {
            var list = (Native.ICustomDestinationList)new Native.DestinationList();
            var tasks = (Native.IObjectCollection)new Native.EnumerableObjectCollection();
            try
            {
                list.SetAppID(g.AppId);
                var iid = new Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"); // IObjectArray
                list.BeginList(out _, ref iid, out var removed);
                Marshal.ReleaseComObject(removed);
                for (int i = 0; i < g.Members.Count; i++)
                    tasks.AddObject(Task(g.Members[i].Name, "--launch " + g.Id + " " + i, MemberIcon(g.Members[i])));
                if (g.Members.Count > 0) tasks.AddObject(Separator());
                if (g.Members.Count > 1) tasks.AddObject(Task("Open all", "--all " + g.Id, null));
                if (g.Members.Count > 0) tasks.AddObject(Task("Focus on or off", "--focus " + g.Id, null));
                tasks.AddObject(Task("Edit group", "--edit " + g.Id, null));
                list.AddUserTasks(tasks);
                list.CommitList();
            }
            finally { Marshal.ReleaseComObject(tasks); Marshal.ReleaseComObject(list); }
        }

        private static object Task(string title, string args, string icon)
        {
            var link = (Native.IShellLinkW)new Native.ShellLink();
            link.SetPath(Store.Exe);
            link.SetArguments(args);
            if (icon != null) link.SetIconLocation(icon, 0);
            var props = (Native.IPropertyStore)link;
            Native.WriteString(props, Native.PKEY_Title, title);
            props.Commit();
            return link;
        }

        private static object Separator()
        {
            var link = new Native.ShellLink();
            var props = (Native.IPropertyStore)link;
            var pv = new Native.PROPVARIANT { Vt = 11, Ptr = (IntPtr)0xFFFF }; // VT_BOOL true
            props.SetValue(ref Native.PKEY_IsDestListSeparator, ref pv);
            props.Commit();
            return link;
        }
    }
}
