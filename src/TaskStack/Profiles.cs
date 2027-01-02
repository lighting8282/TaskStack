using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace TaskStack
{
    /// <summary>Everything Windows keeps about what's pinned to the taskbar.</summary>
    internal sealed class PinnedBar
    {
        /// <summary>The pinned items in order, and Windows' notes on finding each one again.</summary>
        public byte[] Order, Resolve;
        /// <summary>The shortcuts they point at. Store apps have none.</summary>
        public Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        public int Count => Items(Order, 1).Count;

        public bool SameAs(PinnedBar o) => Order.SequenceEqual(o.Order) && Resolve.SequenceEqual(o.Resolve) && Files.Count == o.Files.Count
            && Files.All(f => o.Files.TryGetValue(f.Key, out var b) && b.SequenceEqual(f.Value));

        /// <summary>
        /// Microsoft doesn't document this data, so make sure it looks the way it's expected to before trusting it.
        /// Order: for each item a zero byte, a length and the item; FF ends it. Resolve: a length and the item.
        /// </summary>
        public void Check()
        {
            if (Order == null || Resolve == null || Items(Order, 1).Count != Items(Resolve, 0).Count) throw new InvalidDataException(Strange);
        }

        private const string Strange = "The list of pinned icons isn\u2019t stored the way TaskStack knows, so it was left alone.";

        internal static List<byte[]> Items(byte[] b, int lead)
        {
            var found = new List<byte[]>();
            int i = 0;
            while (true)
            {
                if (lead == 0 && i == b.Length) return found;
                if (lead == 1 && i == b.Length - 1 && b[i] == 0xFF) return found;
                if (i + lead + 4 > b.Length || (lead == 1 && b[i] != 0)) throw new InvalidDataException(Strange);
                long n = BitConverter.ToUInt32(b, i + lead);
                if (n == 0 || i + lead + 4 + n > b.Length) throw new InvalidDataException(Strange);
                found.Add(b.Skip(i).Take(lead + 4 + (int)n).ToArray());
                i += lead + 4 + (int)n;
            }
        }

        // ---- the taskbar itself ----

        private const string RealKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
        /// <summary>Tests point this, like the folder of shortcuts, at a place of their own.</summary>
        internal static readonly string Key = Environment.GetEnvironmentVariable("TASKSTACK_TASKBAND") ?? RealKey;
        internal static bool IsReal => Key == RealKey;

        private static bool Ours(string file) => !Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);

        /// <summary>The taskbar as it is now.</summary>
        public static PinnedBar Read()
        {
            var p = new PinnedBar();
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
            {
                p.Order = k?.GetValue("Favorites") as byte[];
                p.Resolve = k?.GetValue("FavoritesResolve") as byte[];
            }
            p.ReadFiles(Store.PinnedDir);
            if (p.Order == null && p.Files.Count == 0) { p.Order = new byte[] { 0xFF }; p.Resolve = new byte[0]; } // nothing was ever pinned
            p.Check();
            return p;
        }

        private void ReadFiles(string dir)
        {
            if (Directory.Exists(dir)) foreach (var f in Directory.GetFiles(dir).Where(Ours)) Files[Path.GetFileName(f)] = File.ReadAllBytes(f);
        }

        /// <summary>Makes this the taskbar. Explorer only sees it once it's started again.</summary>
        public void Put()
        {
            Check();
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (!Order.SequenceEqual(k.GetValue("Favorites") as byte[] ?? new byte[0])) k.SetValue("Favorites", Order, RegistryValueKind.Binary);
                if (!Resolve.SequenceEqual(k.GetValue("FavoritesResolve") as byte[] ?? new byte[] { 0 })) k.SetValue("FavoritesResolve", Resolve, RegistryValueKind.Binary);
            }
            Directory.CreateDirectory(Store.PinnedDir);
            foreach (var f in Files)
            {
                var to = Path.Combine(Store.PinnedDir, f.Key);
                Patiently(() => { if (!File.Exists(to) || !File.ReadAllBytes(to).SequenceEqual(f.Value)) File.WriteAllBytes(to, f.Value); });
            }
            foreach (var f in Directory.GetFiles(Store.PinnedDir).Where(Ours).Where(f => !Files.ContainsKey(Path.GetFileName(f)))) Patiently(() => File.Delete(f));
        }

        /// <summary>Explorer or a virus scanner may be reading a shortcut at that very moment, so try for a second.</summary>
        private static void Patiently(Action a)
        {
            for (int i = 0; ; i++)
                try { a(); return; }
                catch (IOException) when (i < 10) { Thread.Sleep(100); }
        }

        // ---- kept copies ----

        public static string Folder(string id)
        {
            if (id == null || !Regex.IsMatch(id, "^[0-9a-f]{12}$")) throw new InvalidDataException("That profile\u2019s id is damaged.");
            return Path.Combine(Store.Dir("Profiles"), id);
        }
        public static string PinsOf(string id) => Path.Combine(Folder(id), "pins");

        /// <summary>Saves this for a profile. The copy it had before is kept as well, one step back.</summary>
        public void Save(string id)
        {
            Check();
            string dir = Folder(id), next = dir + ".new", before = dir + ".previous";
            if (Directory.Exists(dir)) try { if (Load(dir).SameAs(this)) return; } catch (InvalidDataException) { } catch (IOException) { }
            if (Directory.Exists(next)) Directory.Delete(next, true);
            Directory.CreateDirectory(Path.Combine(next, "pins"));
            File.WriteAllBytes(Path.Combine(next, "order.bin"), Order);
            File.WriteAllBytes(Path.Combine(next, "resolve.bin"), Resolve);
            foreach (var f in Files) File.WriteAllBytes(Path.Combine(next, "pins", f.Key), f.Value);
            // Nothing is replaced until the new copy has been read back and found complete.
            if (!Load(next).SameAs(this)) throw new IOException("The copy of your taskbar didn\u2019t come out right, so nothing was changed.");
            if (Directory.Exists(before)) Directory.Delete(before, true);
            if (Directory.Exists(dir)) Directory.Move(dir, before);
            Directory.Move(next, dir);
        }

        public static PinnedBar Of(string id)
        {
            var dir = Folder(id);
            // If the PC went off halfway through saving, the finished copy is still under its first name.
            if (!Directory.Exists(dir) && Directory.Exists(dir + ".new")) dir += ".new";
            if (!Directory.Exists(dir)) throw new InvalidDataException("The saved taskbar of that profile is missing.");
            return Load(dir);
        }

        private static PinnedBar Load(string dir)
        {
            string order = Path.Combine(dir, "order.bin"), resolve = Path.Combine(dir, "resolve.bin");
            if (!File.Exists(order) || !File.Exists(resolve)) throw new InvalidDataException("The saved taskbar of that profile isn\u2019t complete.");
            var p = new PinnedBar { Order = File.ReadAllBytes(order), Resolve = File.ReadAllBytes(resolve) };
            p.ReadFiles(Path.Combine(dir, "pins"));
            p.Check();
            return p;
        }

        public static void Forget(string id)
        {
            foreach (var d in new[] { "", ".new", ".previous" }.Select(x => Folder(id) + x)) if (Directory.Exists(d)) Directory.Delete(d, true);
        }
    }

    /// <summary>A folder open in a File Explorer window.</summary>
    internal sealed class OpenFolder { public string Path; public IntPtr Window; }

    /// <summary>
    /// Explorer, the program that draws the taskbar. It reads the pinned icons only when it starts, and
    /// Windows starts it again by itself when it's ended.
    /// </summary>
    internal static class Shell
    {
        /// <summary>Why a switch can't be done right now, or null. Tests answer this themselves.</summary>
        internal static Func<string> Obstacle = () =>
        {
            if (ByHand()) return "Changing the taskbar only works on Windows 10 for now.";
            if (Bar(out var pid) == IntPtr.Zero || Name(pid) != "explorer") return "TaskStack can\u2019t find the Windows taskbar.";
            if (Busy("OperationStatusWindow")) return "Files are being copied, moved or deleted. Wait until that\u2019s done, then try again.";
            return null;
        };

        /// <summary>Windows 11 keeps its taskbar another way, so there only the user can pin things.</summary>
        internal static Func<bool> ByHand = () => Build() >= 22000;

        /// <summary>
        /// Is Explorer showing the progress of a copy? It keeps the window around hidden afterwards, and a
        /// new one is hidden at first too. So a hidden one gets a moment to appear.
        /// </summary>
        internal static bool Busy(string progressClass)
        {
            for (var w = System.Diagnostics.Stopwatch.StartNew(); ; System.Threading.Thread.Sleep(100))
            {
                bool any = false, shown = false;
                Native.EnumWindows((h, _) =>
                {
                    var s = new System.Text.StringBuilder(200);
                    Native.GetClassName(h, s, s.Capacity);
                    if (s.ToString() == progressClass) { any = true; shown |= Native.IsWindowVisible(h); }
                    return !shown;
                }, IntPtr.Zero);
                if (shown || !any || w.ElapsedMilliseconds > 1500) return shown;
            }
        }

        internal static int Build() => int.TryParse(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", null) as string, out int b) ? b : 0;

        private static IntPtr Bar(out uint pid)
        {
            var h = Native.FindWindow("Shell_TrayWnd", null);
            pid = 0;
            if (h != IntPtr.Zero) Native.GetWindowThreadProcessId(h, out pid);
            return h;
        }
        private static string Name(uint pid) { try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName.ToLowerInvariant(); } catch (ArgumentException) { return null; } catch (InvalidOperationException) { return null; } }

        /// <summary>Ends Explorer, and waits until the taskbar is back with its buttons. False if it doesn't come back. Slow.</summary>
        /// <param name="ended">Runs right after it ended, before it can have read anything.</param>
        internal static Func<Action, bool> Restart = ended =>
        {
            if (!PinnedBar.IsReal) throw new InvalidOperationException("Explorer is never restarted for a stand-in taskbar.");
            Bar(out var pid);
            using (var p = Process.GetProcessById((int)pid)) { p.Kill(); p.WaitForExit(5000); }
            ended();
            var time = Stopwatch.StartNew();
            bool started = false; int had = 0, still = 0;
            while (time.Elapsed < TimeSpan.FromSeconds(40))
            {
                Thread.Sleep(250);
                var bar = Bar(out _);
                if (bar == IntPtr.Zero)
                {
                    if (!started && time.Elapsed > TimeSpan.FromSeconds(8) && Process.GetProcessesByName("explorer").Length == 0)
                    {
                        started = true;
                        // If even this fails, the message at the end says how to do it by hand.
                        try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))?.Dispose(); }
                        catch (Exception ex) { App.Log(ex); }
                    }
                    continue;
                }
                int now = Look(() => Taskbar.Buttons(bar).Count);
                still = now > 0 && now == had ? still + 1 : 0;
                had = now;
                if (still >= 4) return true;
            }
            return Bar(out _) != IntPtr.Zero; // a taskbar without a single button is one too
        };

        /// <summary>
        /// How many buttons there are, or 0 if the taskbar can't say yet. While Explorer starts it can answer with
        /// nearly any error, and by then the switch has happened, so none of them may stop it.
        /// </summary>
        internal static int Look(Func<int> buttons) { try { return buttons(); } catch (Exception) { return 0; } }

        /// <summary>The folders open in File Explorer windows. Most close when Explorer ends.</summary>
        internal static Func<List<OpenFolder>> OpenFolders = () =>
        {
            var found = new List<OpenFolder>();
            object Get(object o, string name) => o?.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
            object shell = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                var windows = shell.GetType().InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
                for (int i = 0, n = (int)Get(windows, "Count"); i < n; i++)
                {
                    var w = windows.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, windows, new object[] { i });
                    if (w == null || !((Get(w, "FullName") as string) ?? "").EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Get(Get(Get(Get(w, "Document"), "Folder"), "Self"), "Path") is string path && path != "") found.Add(new OpenFolder { Path = path, Window = new IntPtr(Convert.ToInt64(Get(w, "HWND"))) });
                }
            }
            // Not being able to reopen a folder is no reason not to switch.
            catch (Exception ex) when (ex is COMException || ex is TargetInvocationException || ex is MissingMethodException || ex is InvalidCastException) { App.Log(ex); }
            finally { if (shell != null) Marshal.ReleaseComObject(shell); }
            return found;
        };

        /// <summary>
        /// Some folder windows run in a process of their own and live on. The new Explorer doesn't know about
        /// those, so only the window itself can tell.
        /// </summary>
        internal static Func<OpenFolder, bool> StillOpen = f =>
        {
            var c = new System.Text.StringBuilder(64);
            return Native.GetClassName(f.Window, c, 64) > 0 && c.ToString() == "CabinetWClass";
        };

        /// <summary>Opens the folders again whose windows are gone.</summary>
        internal static void Reopen(List<OpenFolder> folders)
        {
            foreach (var f in folders.Where(f => !StillOpen(f)))
                try { Open(f.Path); } catch (Exception ex) when (App.IsProfileTrouble(ex)) { App.Log(ex); }
        }

        internal static Action<string> Open = path => Process.Start("explorer.exe", "\"" + (path.StartsWith("::") ? "shell:" : "") + path + "\"")?.Dispose();
    }
}
