using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;

namespace TaskStack
{
    /// <summary>A window nobody sees, which Windows tells about our keyboard shortcuts and about other programs' windows.</summary>
    internal sealed class Signals : IDisposable
    {
        private readonly HwndSource _window;
        private readonly uint _shell;
        private readonly HashSet<int> _keys = new HashSet<int>();

        /// <summary>A group's shortcut was pressed; 0 is the first group.</summary>
        public Action<int> Hotkey = i => { };
        /// <summary>Something happened to a window: what (HSHELL_...) and which.</summary>
        public Action<int, IntPtr> Shell = (what, h) => { };

        public Signals()
        {
            _window = new HwndSource(new HwndSourceParameters("TaskStack signals") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE });
            _window.AddHook(OnMessage);
            _shell = Native.RegisterWindowMessage("SHELLHOOK");
            Native.RegisterShellHookWindow(_window.Handle);
        }

        internal IntPtr Handle => _window.Handle;
        internal static Func<IntPtr, int, uint, uint, bool> Register = Native.RegisterHotKey; // shared by the whole PC, so tests don't use the real one
        internal uint ShellMessage => _shell;

        private IntPtr OnMessage(IntPtr h, int m, IntPtr w, IntPtr l, ref bool handled)
        {
            if (m == 0x312) { handled = true; Hotkey((int)w); }
            else if (m == (int)_shell) { handled = true; Shell((int)w & 0xFFFF, l); }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Ctrl+Alt+1 to 9, or Ctrl+Alt+F1 to F9 when an installed keyboard layout types characters with
        /// any of those: AltGr is Ctrl+Alt to Windows, and German keyboards write [ with AltGr+8.
        /// </summary>
        internal static bool FunctionKeys => Typing.Any(k => k >= 0x31 && k <= 0x39);
        public static string NameOf(int i) => "Ctrl+Alt+" + (FunctionKeys ? "F" : "") + (i + 1);

        /// <summary>Asks for the shortcuts of the first groups, up to 9. One that another program already uses is left to it.</summary>
        public void UseKeys(int groups)
        {
            groups = Math.Min(groups, 9);
            for (int i = 0; i < 9; i++)
            {
                if (i >= groups) { if (_keys.Remove(i)) Native.UnregisterHotKey(_window.Handle, i); }
                else if (!_keys.Contains(i) && Register(_window.Handle, i, 0x1 | 0x2 | 0x4000, (uint)((FunctionKeys ? 0x70 : 0x31) + i))) _keys.Add(i); // Alt, Ctrl, no repeat
            }
        }
        public bool HasKey(int i) => _keys.Contains(i);

        private static HashSet<int> _typing;
        /// <summary>Keys that type a character with AltGr in any installed keyboard layout.</summary>
        internal static HashSet<int> Typing
        {
            get
            {
                if (_typing != null) return _typing;
                var layouts = new IntPtr[32];
                int n = Native.GetKeyboardLayoutList(layouts.Length, layouts);
                var found = new HashSet<int>();
                for (int k = 0; k < n; k++)
                    foreach (var c in Characters())
                        if (Native.VkKeyScanEx(c, layouts[k]) is short s && s != -1 && (s >> 8 & 6) == 6) found.Add(s & 0xFF);
                return _typing = found;
            }
        }
        private static IEnumerable<char> Characters()
        {
            for (char c = '!'; c < 0x250; c++) yield return c;
            foreach (var c in "\u20AC\u2122\u201C\u201D\u2018\u2019\u2039\u203A\u2022\u2026\u2264\u2265\u2260\u221E") yield return c;
        }

        public void Dispose()
        {
            UseKeys(0);
            Native.DeregisterShellHookWindow(_window.Handle);
            _window.Dispose();
        }
    }
}
