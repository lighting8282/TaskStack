using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace TaskStack
{
    /// <summary>Remembers where a group's windows are, and puts them back when the group is opened.</summary>
    internal static class Layout
    {
        public static bool Has(Group g) => g.Members.Any(m => m.Places != null);
        public static void Forget(Group g) { foreach (var m in g.Members) m.Places = null; }

        /// <summary>Notes where the open windows are. Apps that aren't open keep the place they had. Returns how many windows.</summary>
        public static int Save(Group g, Func<Member, List<IntPtr>> windowsOf)
        {
            int n = 0;
            foreach (var m in g.Members)
            {
                var places = windowsOf(m).Select(Read).Where(p => p != null).ToList();
                if (places.Count > 0) m.Places = places;
                n += places.Count;
            }
            return n;
        }

        internal static Place Read(IntPtr h)
        {
            var wp = new Native.WINDOWPLACEMENT { Size = Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
            if (!Native.GetWindowPlacement(h, ref wp)) return null;
            bool max = Native.IsZoomed(h) || Native.IsIconic(h) && (wp.Flags & 2) != 0; // minimised, but maximised before that
            Native.RECT r;
            if (max || Native.IsIconic(h))
            {
                r = wp.Normal;
                var o = Offset(r); r.Left += o.X; r.Right += o.X; r.Top += o.Y; r.Bottom += o.Y;
                // Dragging a window to the top of another screen maximises it there, but the size it
                // goes back to stays on the first screen.
                if (Native.IsZoomed(h))
                {
                    IntPtr on = Native.MonitorFromWindow(h, 2), was = Native.MonitorFromRect(ref r, 2);
                    if (on != was) { var a = Info(on).Work; var b = Info(was).Work; int dx = a.Left - b.Left, dy = a.Top - b.Top; r.Left += dx; r.Right += dx; r.Top += dy; r.Bottom += dy; }
                }
            }
            // Snapped to a side of the screen, only this gives the size it really has.
            else if (!Native.GetWindowRect(h, out r)) return null;
            return new Place { X = r.Left, Y = r.Top, Width = r.Right - r.Left, Height = r.Bottom - r.Top, Maximised = max };
        }

        private static Native.RECT Rect(Place p) => new Native.RECT { Left = p.X, Top = p.Y, Right = p.X + p.Width, Bottom = p.Y + p.Height };

        private static Native.MONITORINFO Info(IntPtr mon)
        {
            var mi = new Native.MONITORINFO { Size = Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(mon, ref mi);
            return mi;
        }

        // Windows counts these positions from the corner of the work area, not of the screen.
        private static Native.POINT Offset(Native.RECT r)
        {
            var mi = Info(Native.MonitorFromRect(ref r, 2));
            return new Native.POINT { X = mi.Work.Left - mi.Monitor.Left, Y = mi.Work.Top - mi.Monitor.Top };
        }

        /// <summary>A game that fills the screen by itself, which should be left alone.</summary>
        internal static bool FillsScreen(IntPtr h)
        {
            if ((Native.GetWindowLong(h, Native.GWL_STYLE) & 0xC00000) == 0xC00000 || Native.IsIconic(h) || !Native.GetWindowRect(h, out var r)) return false; // has a title bar
            var m = Info(Native.MonitorFromWindow(h, 2)).Monitor;
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        }

        private static bool CanResize(IntPtr h) => (Native.GetWindowLong(h, Native.GWL_STYLE) & 0x40000) != 0;

        /// <summary>Moves a window without waiting for its program, which may be busy starting.</summary>
        internal static void Put(IntPtr h, Place p)
        {
            var r = Rect(p);
            if (p.Width <= 0 || p.Height <= 0 || Native.MonitorFromRect(ref r, 0) == IntPtr.Zero || FillsScreen(h)) return; // that screen isn't connected now
            if (!CanResize(h) && !Native.IsIconic(h)) { Move(h, p, false); return; }
            var o = Offset(r); r.Left -= o.X; r.Right -= o.X; r.Top -= o.Y; r.Bottom -= o.Y;
            var wp = new Native.WINDOWPLACEMENT
            {
                Size = Marshal.SizeOf<Native.WINDOWPLACEMENT>(), Flags = 4, Show = p.Maximised ? 3u : 4u, // 4 and 4: don't wait, don't take the focus
                Min = new Native.POINT { X = -1, Y = -1 }, Max = new Native.POINT { X = -1, Y = -1 }, Normal = r,
            };
            Native.SetWindowPlacement(h, ref wp);
        }

        /// <summary>Corrects a window that changed size on the way, as happens between screens with different scaling.</summary>
        internal static void Settle(IntPtr h, Place p)
        {
            if (Native.IsIconic(h) || FillsScreen(h)) return;
            if (p.Maximised) { if (!Native.IsZoomed(h)) Put(h, p); return; }
            if (Native.IsZoomed(h) || !Native.GetWindowRect(h, out var r)) return;
            bool size = CanResize(h) && (r.Right - r.Left != p.Width || r.Bottom - r.Top != p.Height);
            var want = Rect(p);
            if ((size || r.Left != p.X || r.Top != p.Y) && Native.MonitorFromRect(ref want, 0) != IntPtr.Zero) Move(h, p, size);
        }

        private static void Move(IntPtr h, Place p, bool size) =>
            Native.SetWindowPos(h, IntPtr.Zero, p.X, p.Y, p.Width, p.Height, 0x4u | 0x10 | 0x4000 | (size ? 0u : 0x1)); // same order, no focus, don't wait
    }

    /// <summary>Puts windows in place as they appear, for a while after a group was opened.</summary>
    internal sealed class LayoutKeeper
    {
        private sealed class Slot { public Member App; public Place Place; public IntPtr Window; public int At; public bool Settled; }
        private readonly List<Slot> _slots;
        private readonly Func<Member, List<IntPtr>> _windowsOf;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly int _start = Environment.TickCount, _for;

        /// <param name="starting">Some apps were only just started and their windows are still to come.</param>
        public LayoutKeeper(Group g, Func<Member, List<IntPtr>> windowsOf, bool starting)
        {
            _windowsOf = windowsOf;
            _for = starting ? 45000 : 4000;
            _slots = g.Members.Where(m => m.Places != null).SelectMany(m => m.Places.Select(p => new Slot { App = m, Place = p })).ToList();
            _timer.Tick += (s, e) => Look();
            _timer.Start();
            Look();
        }

        public void Stop() => _timer.Stop();
        internal bool Running => _timer.IsEnabled;

        private void Look()
        {
            if (Environment.TickCount - _start > _for) { Stop(); return; }
            foreach (var app in _slots.GroupBy(s => s.App))
            {
                // A splash screen gives its place back when it closes, and the real window gets it.
                foreach (var s in app.Where(s => s.Window != IntPtr.Zero && !Native.IsWindow(s.Window))) { s.Window = IntPtr.Zero; s.Settled = false; }
                foreach (var h in _windowsOf(app.Key).Where(h => app.All(s => s.Window != h)))
                {
                    var free = app.FirstOrDefault(s => s.Window == IntPtr.Zero);
                    if (free == null) break;
                    free.Window = h; free.At = Environment.TickCount;
                    Layout.Put(h, free.Place);
                }
                // Many programs move their own window just after showing it. Once, so the user can move it too.
                foreach (var s in app.Where(s => s.Window != IntPtr.Zero && !s.Settled && Environment.TickCount - s.At > 1200)) { s.Settled = true; Layout.Settle(s.Window, s.Place); }
            }
        }
    }
}
