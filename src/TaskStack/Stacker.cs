using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace TaskStack
{
    /// <summary>
    /// Keeps the windows of grouped apps under their group's taskbar button. The taskbar combines
    /// windows that share an AppUserModelID, so this gives each one the group's id and remembers
    /// the original so it can be put back. Runs on the UI thread.
    /// </summary>
    internal sealed class Stacker : IDisposable
    {
        private sealed class Tag { public string Original, Applied; }

        private readonly Dictionary<IntPtr, Tag> _tags = new Dictionary<IntPtr, Tag>();
        private readonly HashSet<string> _blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<IntPtr> _hooks = new List<IntPtr>();
        private readonly Native.WinEventProc _callback; // must stay referenced while hooked
        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private Config _config;

        /// <summary>Exes Windows wouldn't let us regroup, because they run as administrator.</summary>
        public IReadOnlyCollection<string> Blocked => _blocked;
        public event Action BlockedChanged;

        public Stacker(Config config)
        {
            _config = config;
            _callback = OnWinEvent;
            // 2 = skip our own process, 0 = deliver to this thread's message loop.
            Hook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND);
            Hook(Native.EVENT_OBJECT_DESTROY, Native.EVENT_OBJECT_SHOW);
            Hook(Native.EVENT_OBJECT_UNCLOAKED, Native.EVENT_OBJECT_UNCLOAKED);
            Refresh();
        }

        private void Hook(uint min, uint max) =>
            _hooks.Add(Native.SetWinEventHook(min, max, IntPtr.Zero, _callback, 0, 0, 2));

        private void OnWinEvent(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time)
        {
            if (h == IntPtr.Zero || idObject != 0 || idChild != 0) return;
            if (ev == Native.EVENT_OBJECT_DESTROY) { _tags.Remove(h); return; }
            if (!_config.Groups.Any(g => g.StackWindows) || !WindowTools.HasTaskbarButton(h)) return;
            Update(h);
            // Some apps set their own id just after their window appears, so look again.
            if (ev != Native.EVENT_SYSTEM_FOREGROUND) { Later(h, 400); Later(h, 2000); }
        }

        private void Later(IntPtr h, int ms)
        {
            var t = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); if (!_disposed && Native.IsWindow(h) && WindowTools.HasTaskbarButton(h)) Update(h); };
            t.Start();
        }

        /// <summary>Re-checks every window. Call after groups change.</summary>
        public void Refresh()
        {
            foreach (var h in _tags.Keys.Where(h => !Native.IsWindow(h)).ToList()) _tags.Remove(h);
            foreach (var h in WindowTools.TaskbarWindows().Union(_tags.Keys.ToList())) Update(h);
        }

        /// <summary>The id a window had before we touched it.</summary>
        public string OriginalAppId(IntPtr h)
        {
            var now = Native.GetWindowAppId(h);
            if (_tags.TryGetValue(h, out var tag) && now == tag.Applied) return tag.Original;
            // Left over from a run that ended without cleaning up; the original is unknown.
            return now != null && now.StartsWith(Group.AppIdPrefix) ? null : now;
        }

        private void Update(IntPtr h)
        {
            var now = Native.GetWindowAppId(h);
            var original = OriginalAppId(h);
            var info = WindowTools.Describe(h, original);
            var want = Matcher.FindGroup(_config.Groups, info)?.AppId;

            if (want == null)
            {
                if (now != null && now.StartsWith(Group.AppIdPrefix)) Native.SetWindowAppId(h, original);
                _tags.Remove(h);
                return;
            }
            if (now == want)
            {
                if (!_tags.ContainsKey(h)) _tags[h] = new Tag { Original = original, Applied = want };
                return;
            }
            int hr = Native.SetWindowAppId(h, want);
            // Windows can report success yet drop the change, so read it back.
            if (hr >= 0 && Native.GetWindowAppId(h) == want)
            {
                _tags[h] = new Tag { Original = original, Applied = want };
                if (info.Exe != null && _blocked.Remove(info.Exe)) BlockedChanged?.Invoke();
            }
            else if (info.Exe != null && Native.IsWindow(h) && _blocked.Add(info.Exe)) BlockedChanged?.Invoke();
        }

        /// <summary>Open windows of every app in a group, front-most first.</summary>
        public List<IntPtr> WindowsOf(Group g) =>
            WindowTools.TaskbarWindows()
                .Where(h => { if (WindowTools.IsCloaked(h)) return false; var w = WindowTools.Describe(h, OriginalAppId(h)); return g.Members.Any(m => Matcher.Matches(m, w)); })
                .ToList();

        /// <summary>Open windows for an app, front-most first.</summary>
        public List<IntPtr> WindowsOf(Member m) =>
            WindowTools.TaskbarWindows()
                .Where(h => !WindowTools.IsCloaked(h) && Matcher.Matches(m, WindowTools.Describe(h, OriginalAppId(h))))
                .ToList();

        private bool _disposed;
        /// <summary>Stops watching and gives every window its own button back.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var k in _hooks) Native.UnhookWinEvent(k);
            foreach (var t in _tags)
                if (Native.IsWindow(t.Key) && Native.GetWindowAppId(t.Key) == t.Value.Applied)
                    Native.SetWindowAppId(t.Key, t.Value.Original);
            _tags.Clear();
        }
    }
}
