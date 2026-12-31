using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TaskStack
{
    /// <summary>What we know about a window that owns a taskbar button.</summary>
    internal struct WindowInfo
    {
        public IntPtr Hwnd;
        public string Exe, AppId, Title;
    }

    internal static class WindowTools
    {
        public const string ExplorerAppId = "Microsoft.Windows.Explorer";

        /// <summary>The taskbar's own rule for which windows get a button.</summary>
        public static bool HasTaskbarButton(IntPtr h)
        {
            if (!Native.IsWindowVisible(h) || Native.GetAncestor(h, Native.GA_ROOT) != h) return false;
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_APPWINDOW) != 0) return true;
            if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
            return Native.GetWindow(h, Native.GW_OWNER) == IntPtr.Zero;
        }

        /// <summary>Hidden by the system: a suspended Store app, or a window on another virtual desktop.</summary>
        public static bool IsCloaked(IntPtr h) =>
            Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int v, 4) == 0 && v != 0;

        public static WindowInfo Describe(IntPtr h, string appId)
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            var info = new WindowInfo { Hwnd = h, Exe = Native.ProcessPath(pid), AppId = appId ?? Native.PackagedAppId(pid) };
            if (FileName(info.Exe) == "explorer.exe")
            {
                // The desktop and taskbar are explorer.exe too; only folder windows are File Explorer.
                var cls = new StringBuilder(64);
                Native.GetClassName(h, cls, 64);
                var c = cls.ToString();
                if (c == "CabinetWClass" || c == "ExploreWClass") info.AppId = ExplorerAppId;
            }
            var t = new StringBuilder(256);
            Native.GetWindowText(h, t, 256);
            info.Title = t.ToString();
            return info;
        }

        /// <summary>Top-level windows with taskbar buttons, front to back.</summary>
        public static List<IntPtr> TaskbarWindows()
        {
            var list = new List<IntPtr>();
            Native.EnumWindows((h, _) => { if (HasTaskbarButton(h)) list.Add(h); return true; }, IntPtr.Zero);
            return list;
        }

        public static string FileName(string path) =>
            string.IsNullOrEmpty(path) ? "" : path.Substring(path.LastIndexOf('\\') + 1).ToLowerInvariant();

        /// <summary>
        /// Closes a window as its own X would, so the program can still ask about unsaved work. If it's
        /// waiting for an answer already, shows that instead.
        /// </summary>
        public static void Close(IntPtr h)
        {
            if (Native.IsWindowEnabled(h)) Native.PostMessage(h, 0x112, (IntPtr)0xF060, IntPtr.Zero); // WM_SYSCOMMAND, SC_CLOSE
            else Activate(h);
        }

        /// <summary>Brings a window to the front. Tests on a desktop nobody sees, where that can't work, note it instead.</summary>
        internal static Action<IntPtr> Activate = h =>
        {
            if (Native.IsIconic(h)) Native.ShowWindowAsync(h, 9); // SW_RESTORE
            Native.SetForegroundWindow(h);
        };
        internal static Func<IntPtr> InFront = Native.GetForegroundWindow;
    }

    /// <summary>Decides whether a window belongs to an app in a group.</summary>
    internal static class Matcher
    {
        // Apps whose visible window belongs to a different exe in the same folder (or deeper) than the
        // one their shortcut starts. Window exe on the left, shortcut exe on the right.
        private static readonly Dictionary<string, string> Helpers = new Dictionary<string, string>
        {
            ["steamwebhelper.exe"] = "steam.exe",
            ["blender.exe"] = "blender-launcher.exe",
        };

        public static bool Matches(Member m, WindowInfo w)
        {
            if (w.AppId != null && string.Equals(w.AppId, m.AppId, StringComparison.OrdinalIgnoreCase)) return true;
            if (m.Exe == null || w.Exe == null) return false;
            // These processes host many unrelated apps, so only the id can tell them apart.
            var file = WindowTools.FileName(w.Exe);
            if (file == "explorer.exe" || file == "applicationframehost.exe") return false;
            // A website installed as an app runs in the browser's exe but isn't the browser.
            if (w.AppId != null && w.AppId.IndexOf("_crx_", StringComparison.OrdinalIgnoreCase) >= 0) return false;

            if (Helpers.TryGetValue(file, out var parent) && WindowTools.FileName(m.Exe) == parent)
                return w.Exe.StartsWith(m.Exe.Substring(0, m.Exe.Length - parent.Length), StringComparison.OrdinalIgnoreCase);
            return PathMatches(m.Exe, w.Exe);
        }

        public static bool PathMatches(string pattern, string path)
        {
            int star = pattern.IndexOf('*');
            if (star < 0) return string.Equals(pattern, path, StringComparison.OrdinalIgnoreCase);
            string head = pattern.Substring(0, star), tail = pattern.Substring(star + 1);
            return path.Length > head.Length + tail.Length
                && path.StartsWith(head, StringComparison.OrdinalIgnoreCase)
                && path.EndsWith(tail, StringComparison.OrdinalIgnoreCase)
                && path.IndexOf('\\', head.Length, path.Length - head.Length - tail.Length) < 0;
        }

        public static Group FindGroup(IEnumerable<Group> groups, WindowInfo w) =>
            groups.FirstOrDefault(g => g.StackWindows && g.Members.Any(m => Matches(m, w)));
    }
}
