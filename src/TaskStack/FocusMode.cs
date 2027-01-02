using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace TaskStack
{
    /// <summary>Minimises the windows that don't belong to the group being worked on, and brings back exactly those.</summary>
    internal sealed class FocusMode : IDisposable
    {
        private readonly Func<Group, List<IntPtr>> _windowsOf;
        private readonly List<IntPtr> _hidden = new List<IntPtr>(); // front-most first
        private readonly Native.WinEventProc _callback; // must stay referenced while hooked
        private readonly IntPtr _hook;
        private readonly DispatcherTimer _tidy = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private int _since; // when windows were last minimised here

        /// <summary>The group that has the screen to itself, or null.</summary>
        public Group Group { get; private set; }
        public bool IsOn(Group g) => Group != null && Group.Id == g.Id;
        public int Hidden => _hidden.Count(h => Native.IsWindow(h));
        internal Func<List<IntPtr>> All = WindowTools.TaskbarWindows;

        public FocusMode(Func<Group, List<IntPtr>> windowsOf)
        {
            _windowsOf = windowsOf;
            // A window the user brings back is theirs again. If they minimise it later, it should stay that way.
            // Windows can tell us late, so news from before we minimised it again doesn't count.
            _callback = (hook, ev, h, idObject, idChild, thread, time) => { if (idObject == 0 && unchecked((int)time - _since) > 0) _hidden.Remove(h); };
            _tidy.Tick += (s, e) => Tidy();
            _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_MINIMIZEEND, Native.EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _callback, 0, 0, 2);
        }

        /// <summary>Starts, or moves from another group. Windows opened from now on are left alone.</summary>
        public void Start(Group g)
        {
            _tidy.Stop();
            var mine = new HashSet<IntPtr>(_windowsOf(g));
            Show(_hidden.Where(mine.Contains).ToList());
            uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            var others = All().Where(h => !mine.Contains(h) && !Native.IsIconic(h) && !WindowTools.IsCloaked(h)
                && Native.GetWindowThreadProcessId(h, out uint pid) != 0 && pid != me && !Native.IsOutOfReach(h)).ToList();
            _since = Environment.TickCount;
            foreach (var h in others) Native.ShowWindowAsync(h, 7); // SW_SHOWMINNOACTIVE; doesn't wait for a busy program
            _hidden.RemoveAll(others.Contains);
            _hidden.InsertRange(0, others);
            Group = g;
        }

        /// <param name="front">The window that stays in front of those that come back, or zero.</param>
        public void End(IntPtr front = default)
        {
            Group = null;
            var back = _hidden.ToList();
            Show(back);
            // Each program shows its window in its own time, so the order has to be put right afterwards.
            _order = new[] { front }.Concat(back).Where(h => h != IntPtr.Zero).ToList();
            _front = front; _looks = 0;
            _tidy.Stop(); _tidy.Start();
        }
        private List<IntPtr> _order;
        private IntPtr _front;
        private int _looks;

        private void Tidy()
        {
            // A window that was in front when Focus started takes the front again as it comes back, though it's
            // told not to, and it does so after the right one was put there.
            if (_front != IntPtr.Zero && WindowTools.InFront() is IntPtr now && now != _front && _order.Contains(now)) WindowTools.Activate(_front);
            if (++_looks < 6) return;
            _tidy.Stop();
            var there = _order.Where(h => Native.IsWindow(h) && !Native.IsIconic(h)).ToList();
            for (int i = 1; i < there.Count; i++) Native.SetWindowPos(there[i], there[i - 1], 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x4000); // only the order, no focus, don't wait
        }

        private void Show(List<IntPtr> windows)
        {
            foreach (var h in windows)
            {
                _hidden.Remove(h);
                if (!Native.IsWindow(h) || !Native.IsIconic(h)) continue;
                var wp = new Native.WINDOWPLACEMENT { Size = Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
                bool max = Native.GetWindowPlacement(h, ref wp) && (wp.Flags & 2) != 0;
                Native.ShowWindowAsync(h, max ? 9 : 4); // SW_RESTORE keeps it maximised; SW_SHOWNOACTIVATE leaves the focus alone
            }
        }

        public void Dispose() { End(); _tidy.Stop(); Native.UnhookWinEvent(_hook); }
    }
}
