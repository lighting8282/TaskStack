using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace TaskStack
{
    /// <summary>
    /// Works out a new taskbar in which a group's button is gone or has made way for its apps. Windows has no
    /// way for programs to pin things: the undocumented one that browsers used still answers "done" on an
    /// up-to-date Windows 10, but does nothing. So this changes a copy of the list Explorer keeps, which
    /// App.PutBar then puts in place the same way as a profile.
    /// </summary>
    internal static class Pins
    {
        private const string AppsFolder = @"shell:AppsFolder\";

        internal sealed class Change
        {
            public PinnedBar Before, After;
            /// <summary>Shortcuts that were made for it, and apps that can't have a button.</summary>
            public List<string> Added = new List<string>(), Failed = new List<string>();

            /// <summary>Removes the shortcuts again if it isn't going to happen.</summary>
            public void Forget() { foreach (var f in Added) try { File.Delete(f); } catch (IOException) { } }

            /// <summary>Are the same icons there as when this change was made?</summary>
            public bool StillFits(PinnedBar now) => now.Count == After.Count && now.Files.Count == After.Files.Count && now.Files.Keys.All(After.Files.ContainsKey);
        }

        /// <summary>Takes a group's button off, and puts its apps in its place if asked to.</summary>
        public static Change Replace(Group g, bool split)
        {
            var c = new Change { Before = PinnedBar.Read() };
            List<byte[]> order = PinnedBar.Items(c.Before.Order, 1), resolve = PinnedBar.Items(c.Before.Resolve, 0);
            var names = order.Select(x => NameOf(x.Skip(5).ToArray())).ToList();
            var files = new Dictionary<string, byte[]>(c.Before.Files, StringComparer.OrdinalIgnoreCase);

            // The group's own button, or several if it was pinned more than once.
            int at = -1;
            foreach (var file in Shortcuts.PinsOf(g).Select(Path.GetFileName))
            {
                files.Remove(file);
                for (int i; (i = names.FindIndex(n => IsFile(n, file))) >= 0;)
                {
                    if (at < 0 || i < at) at = i;
                    names.RemoveAt(i); order.RemoveAt(i); resolve.RemoveAt(i);
                }
            }
            if (at < 0 || at > order.Count) at = order.Count;

            try
            {
                if (split)
                    foreach (var m in g.Members)
                    {
                        bool store = m.Launch.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase);
                        if (store ? names.Any(n => IsApp(n, m.Launch)) : Catalog.Pinned().Any(m.SameAs)) continue; // it has a button
                        string item = store ? m.Launch : MakeLink(m);
                        var id = item == null || store && Repair.IsMissing(m) ? null : IdOf(item);
                        if (item != null && !store) { c.Added.Add(item); files[Path.GetFileName(item)] = File.ReadAllBytes(item); }
                        if (id == null) { c.Failed.Add(m.Name); if (item != null && !store) { File.Delete(item); c.Added.Remove(item); files.Remove(Path.GetFileName(item)); } continue; }
                        order.Insert(at, new byte[] { 0 }.Concat(Sized(id)).ToArray());
                        resolve.Insert(at, Sized(LinkTo(id)));
                        names.Insert(at, NameOf(id));
                        at++;
                    }
                c.After = new PinnedBar { Order = order.SelectMany(x => x).Concat(new byte[] { 0xFF }).ToArray(), Resolve = resolve.SelectMany(x => x).ToArray(), Files = files };
                c.After.Check();
                return c;
            }
            catch { c.Forget(); throw; }
        }

        /// <summary>
        /// Puts a group's button where an app's is, and takes the app's own button and those of the others off.
        /// Apps that aren't pinned have nothing to take off; if none is, the group goes at the end.
        /// </summary>
        public static Change Gather(Group g, params TaskbarButton[] apps)
        {
            var c = new Change { Before = PinnedBar.Read() };
            List<byte[]> order = PinnedBar.Items(c.Before.Order, 1), resolve = PinnedBar.Items(c.Before.Resolve, 0);
            var names = order.Select(x => NameOf(x.Skip(5).ToArray())).ToList();
            var ids = order.Select(x => NoteIn(x.Skip(5).ToArray(), 0x1D)).ToList();
            var files = new Dictionary<string, byte[]>(c.Before.Files, StringComparer.OrdinalIgnoreCase);

            int at = -1;
            foreach (var b in apps)
            {
                // Two shortcuts can belong to the same program. Then the button's name tells which one it is.
                int i = Enumerable.Range(0, order.Count).Where(n => string.Equals(ids[n], b.AppId, StringComparison.OrdinalIgnoreCase) || IsApp(names[n], AppsFolder + b.AppId))
                    .OrderByDescending(n => b.Name != null && names[n] != null && b.Name.StartsWith(Path.GetFileNameWithoutExtension(names[n]), StringComparison.CurrentCultureIgnoreCase) ? 1 : 0).DefaultIfEmpty(-1).First();
                if (i < 0) continue;
                if (names[i] != null && names[i].StartsWith(Store.PinnedDir + "\\", StringComparison.OrdinalIgnoreCase)) files.Remove(Path.GetFileName(names[i]));
                if (at < 0) at = i; else if (i < at) at--;
                names.RemoveAt(i); ids.RemoveAt(i); order.RemoveAt(i); resolve.RemoveAt(i);
            }
            if (at < 0) at = order.Count;

            try
            {
                var made = Shortcuts.ShortcutOf(g) ?? throw new IOException("Its shortcut couldn\u2019t be made.");
                Directory.CreateDirectory(Store.PinnedDir);
                string name = Path.GetFileNameWithoutExtension(made), link = Path.Combine(Store.PinnedDir, name + ".lnk");
                for (int n = 2; File.Exists(link); n++) link = Path.Combine(Store.PinnedDir, name + " (" + n + ").lnk");
                File.Copy(made, link);
                c.Added.Add(link);
                files[Path.GetFileName(link)] = File.ReadAllBytes(link);
                var id = IdOf(link) ?? throw new IOException("Windows doesn\u2019t recognise its shortcut.");
                order.Insert(at, new byte[] { 0 }.Concat(Sized(id)).ToArray());
                resolve.Insert(at, Sized(LinkTo(id)));
                c.After = new PinnedBar { Order = order.SelectMany(x => x).Concat(new byte[] { 0xFF }).ToArray(), Resolve = resolve.SelectMany(x => x).ToArray(), Files = files };
                c.After.Check();
                return c;
            }
            catch { c.Forget(); throw; }
        }

        private static byte[] Sized(byte[] b) => BitConverter.GetBytes((uint)b.Length).Concat(b).ToArray();
        private static bool IsFile(string name, string file) => name != null && name.EndsWith("\\" + file, StringComparison.OrdinalIgnoreCase);
        private static bool IsApp(string name, string launch) => name != null && name.Substring(name.LastIndexOf('\\') + 1).Equals(launch.Substring(AppsFolder.Length), StringComparison.OrdinalIgnoreCase);

        /// <summary>Makes a shortcut among the pinned ones. The button gets its name from the file, so it has to be the app's plain name.</summary>
        private static string MakeLink(Member m)
        {
            if (Repair.IsMissing(m) || !File.Exists(m.Launch) && !Directory.Exists(m.Launch)) return null;
            var bad = Path.GetInvalidFileNameChars();
            var name = new string(m.Name.Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
            if (name == "") name = "App";
            Directory.CreateDirectory(Store.PinnedDir);
            var link = Path.Combine(Store.PinnedDir, name + ".lnk");
            for (int i = 2; File.Exists(link); i++) link = Path.Combine(Store.PinnedDir, name + " (" + i + ").lnk");
            if (m.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) File.Copy(m.Launch, link); else Shortcuts.WriteFor(m, link);
            return link;
        }

        // ---- how Windows writes down where something is ----

        /// <summary>The identifier Explorer keeps for a pinned shortcut or a shell:AppsFolder name. Null if it can't be found.</summary>
        internal static byte[] IdOf(string item)
        {
            if (SHParseDisplayName(item, IntPtr.Zero, out var p, 0, out _) < 0) return null;
            byte[] id;
            try { id = new byte[ILGetSize(p)]; Marshal.Copy(p, id, 0, id.Length); } finally { Marshal.FreeCoTaskMem(p); }
            if (!item.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return id;
            var app = AppIdOf(item);
            return app == null ? null : Marked(id, app);
        }

        /// <summary>
        /// Explorer adds two notes to a pinned shortcut's identifier: which app its windows belong to, and that the
        /// user pinned it. When it starts, it silently throws out a shortcut without them. Store apps do without.
        /// </summary>
        private static byte[] Marked(byte[] id, string app)
        {
            int last = 0;
            for (int n; (n = BitConverter.ToUInt16(id, last)) != 0 && BitConverter.ToUInt16(id, last + n) != 0;) last += n;
            int size = BitConverter.ToUInt16(id, last);
            var notes = BitConverter.ToUInt16(id, last + size - 2); // where in the item its notes start; each one ends with this
            byte[] Note(ushort kind, string text)
            {
                var body = System.Text.Encoding.Unicode.GetBytes(text + "\0");
                return BitConverter.GetBytes((ushort)(body.Length + 12)).Concat(new byte[2]).Concat(BitConverter.GetBytes(0xBEEF0000u | kind))
                    .Concat(new byte[] { 2, 0 }).Concat(body).Concat(BitConverter.GetBytes(notes)).ToArray();
            }
            var item = id.Skip(last).Take(size).Concat(Note(0x1D, app)).Concat(Note(0x1E, "UserPinned")).ToArray();
            BitConverter.GetBytes((ushort)item.Length).CopyTo(item, 0);
            return id.Take(last).Concat(item).Concat(new byte[2]).ToArray();
        }

        /// <summary>One of the notes described at <see cref="Marked"/>, or null if the item doesn't have it.</summary>
        internal static string NoteIn(byte[] id, ushort kind)
        {
            int last = 0, size;
            for (int n; last + 2 <= id.Length && (n = BitConverter.ToUInt16(id, last)) != 0 && last + n + 2 <= id.Length && BitConverter.ToUInt16(id, last + n) != 0;) last += n;
            if (last + 2 > id.Length || (size = BitConverter.ToUInt16(id, last)) < 4 || last + size > id.Length) return null;
            int end = last + size;
            for (int i = last + BitConverter.ToUInt16(id, end - 2), n; i >= last && i + 12 <= end && (n = BitConverter.ToUInt16(id, i)) >= 8 && i + n <= end; i += n)
                if (n >= 14 && BitConverter.ToUInt32(id, i + 4) == (0xBEEF0000u | kind)) return System.Text.Encoding.Unicode.GetString(id, i + 10, n - 12).TrimEnd('\0');
            return null;
        }

        /// <summary>The taskbar's name for the app a shortcut opens. Only Windows knows all the rules for that.</summary>
        internal static string AppIdOf(string link)
        {
            IShellItem item = null; object names = null;
            try
            {
                if (SHCreateItemFromParsingName(link, IntPtr.Zero, typeof(IShellItem).GUID, out item) < 0) return null;
                names = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("660b90c8-73a9-4b58-8cae-355b7f55341b")));
                return ((IApplicationResolver)names).GetAppIDForShortcut(item, out var id) < 0 || string.IsNullOrEmpty(id) ? null : id;
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException) { App.Log(ex); return null; }
            finally { if (item != null) Marshal.ReleaseComObject(item); if (names != null) Marshal.ReleaseComObject(names); }
        }

        /// <summary>Which icons that were added are missing from the taskbar Explorer came back with.</summary>
        internal static List<string> Dropped(PinnedBar from, PinnedBar to, PinnedBar now)
        {
            List<string> Names(PinnedBar p) => PinnedBar.Items(p.Order, 1).Select(x => NameOf(x.Skip(5).ToArray()) ?? "").ToList();
            return Names(to).Except(Names(from), StringComparer.OrdinalIgnoreCase).Except(Names(now), StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static string NameOf(byte[] id) => With(id, p =>
        {
            if (SHGetNameFromIDList(p, 0x80028000 /* the full name */, out var s) < 0) return null;
            try { return Marshal.PtrToStringUni(s); } finally { Marshal.FreeCoTaskMem(s); }
        });

        /// <summary>The note Explorer keeps to find an item again: a shortcut to it.</summary>
        internal static byte[] LinkTo(byte[] id) => With(id, p =>
        {
            var link = (Native.IShellLinkW)new Native.ShellLink();
            try
            {
                // Explorer sets this on all of its notes. Without it, Windows won't read back one that leads to a shortcut.
                ((IShellLinkDataList)link).SetFlags(0x800000 /* SLDF_ALLOW_LINK_TO_LINK */);
                link.SetIDList(p);
                Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(IntPtr.Zero, true, out var s));
                try
                {
                    Marshal.ThrowExceptionForHR(((IPersistStream)link).Save(s, true));
                    s.Stat(out var stat, 1);
                    var b = new byte[stat.cbSize];
                    s.Seek(0, 0, IntPtr.Zero);
                    s.Read(b, b.Length, IntPtr.Zero);
                    return b;
                }
                finally { Marshal.ReleaseComObject(s); }
            }
            finally { Marshal.ReleaseComObject(link); }
        });

        private static T With<T>(byte[] id, Func<IntPtr, T> use)
        {
            var p = Marshal.AllocCoTaskMem(id.Length + 2);
            try { Marshal.Copy(id, 0, p, id.Length); Marshal.WriteInt16(p, id.Length, 0); return use(p); } finally { Marshal.FreeCoTaskMem(p); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr id, uint ask, out uint got);
        [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr id, uint kind, out IntPtr name);
        [DllImport("shell32.dll")] private static extern uint ILGetSize(IntPtr id);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string name, IntPtr bind, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IShellItem item);
        [DllImport("ole32.dll")] private static extern int CreateStreamOnHGlobal(IntPtr mem, bool free, out IStream s);

        /// <summary>Only ever passed on, so its methods don't matter here. Its type does: Windows gets exactly this interface.</summary>
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem { }

        // Not documented, but the same since Windows 8. Only its first method is used.
        [ComImport, Guid("DE25675A-72DE-44b4-9373-05170450C140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationResolver
        {
            [PreserveSig] int GetAppIDForShortcut(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkDataList
        {
            void AddDataBlock(IntPtr block);
            void CopyDataBlock(uint sig, out IntPtr block);
            void RemoveDataBlock(uint sig);
            void GetFlags(out uint flags);
            void SetFlags(uint flags);
        }

        [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistStream
        {
            void GetClassID(out Guid g);
            [PreserveSig] int IsDirty();
            [PreserveSig] int Load(IStream s);
            [PreserveSig] int Save(IStream s, bool clear);
            void GetSizeMax(out long n);
        }
    }
}
