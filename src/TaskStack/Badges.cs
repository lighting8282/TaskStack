using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskStack
{
    /// <summary>
    /// Shows on a group's button that an app in it wants attention. Windows doesn't let programs read
    /// each other's badges, so this goes by what can be seen from outside: a window that flashes, and a
    /// number at the start of its title, as in "(3) Inbox".
    /// </summary>
    internal sealed class Badges : IDisposable
    {
        /// <summary>Wants attention, but we don't know how many things there are.</summary>
        public const int Flashing = -1;

        private readonly Func<IEnumerable<Group>> _groups;
        private readonly Func<IntPtr, string> _originalId;
        private readonly Dictionary<IntPtr, int> _wants = new Dictionary<IntPtr, int>();
        private readonly List<BadgeWindow> _shown = new List<BadgeWindow>();
        private readonly DispatcherTimer _soon, _keep;
        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private Dictionary<string, int> _byGroup = new Dictionary<string, int>();
        private int _reading, _ticks;
        private bool _on;

        // Tests have no taskbar and put a stand-in here.
        internal Func<List<TaskbarButton>> ReadButtons = () => Taskbar.Bars().SelectMany(Taskbar.Buttons).ToList();
        internal Func<Native.POINT, bool> BarAt = OnBar;
        internal IReadOnlyList<BadgeWindow> Shown => _shown;

        public Badges(Func<IEnumerable<Group>> groups, Func<IntPtr, string> originalId)
        {
            _groups = groups; _originalId = originalId;
            _soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _soon.Tick += (s, e) => { _soon.Stop(); Update(); };
            _keep = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _keep.Tick += (s, e) => { if (++_ticks % 4 == 0) Place(); else foreach (var b in _shown) b.Stay(BarAt); };
        }

        public bool On
        {
            get => _on;
            set
            {
                if (_on == value) return;
                _on = value;
                _wants.Clear();
                if (value) foreach (var h in WindowTools.TaskbarWindows()) Look(h, false);
                Update();
            }
        }

        /// <summary>The groups changed.</summary>
        public void Refresh() { if (_on) Soon(); }

        /// <summary>News about a window from <see cref="Signals"/>.</summary>
        public void Hear(int what, IntPtr h)
        {
            if (!_on || h == IntPtr.Zero) return;
            switch (what)
            {
                case 2: if (_wants.Remove(h)) Soon(); return;                      // closed
                case 4: case 0x8004:                                                // the user switched to it
                    if (_wants.TryGetValue(h, out int v) && v == Flashing) { _wants.Remove(h); Soon(); }
                    return;
                case 1: case 6: Look(h, false); return;                             // opened, or its title changed
                case 0x8006: Look(h, h != Native.GetForegroundWindow()); return;    // flashed
            }
        }

        private void Look(IntPtr h, bool flashed)
        {
            var t = new StringBuilder(64);
            Native.GetWindowText(h, t, 64);
            int n = Number(t.ToString());
            _wants.TryGetValue(h, out int had);
            int now = n > 0 ? n : flashed || had == Flashing ? Flashing : 0;
            if (now == had) return;
            if (now == 0) _wants.Remove(h); else _wants[h] = now;
            Soon();
        }

        /// <summary>The number in "(3) Inbox". Numbers elsewhere usually mean something else, like "Report (2).docx".</summary>
        internal static int Number(string title)
        {
            var m = Regex.Match(title ?? "", @"^\s*[\(\[](\d{1,4})\+?[\)\]]\s*\S");
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }

        internal static string Text(int n) => n <= 0 ? "" : n > 99 ? "99+" : n.ToString();

        private static int Add(int a, int b) => a > 0 || b > 0 ? Math.Max(a, 0) + Math.Max(b, 0) : Math.Min(a, b);

        /// <summary>How much an app wants attention: 0, a number, or <see cref="Flashing"/>.</summary>
        public int Of(Member m) => _wants.Where(w => Native.IsWindow(w.Key) && Matcher.Matches(m, WindowTools.Describe(w.Key, _originalId(w.Key)))).Select(w => w.Value).Aggregate(0, Add);

        private void Soon() { if (!_soon.IsEnabled) _soon.Start(); }

        private void Update()
        {
            foreach (var h in _wants.Keys.Where(h => !Native.IsWindow(h)).ToList()) _wants.Remove(h);
            var windows = _wants.ToDictionary(w => WindowTools.Describe(w.Key, _originalId(w.Key)), w => w.Value);
            _byGroup = _groups().ToDictionary(g => g.AppId, g => windows.Where(w => g.Members.Any(m => Matcher.Matches(m, w.Key))).Select(w => w.Value).Aggregate(0, Add));
            Place();
        }

        /// <summary>Finds the buttons and moves the badges onto them.</summary>
        private void Place()
        {
            if (_byGroup.Values.All(v => v == 0)) { _keep.Stop(); foreach (var b in _shown) b.Close(); _shown.Clear(); return; }
            _keep.Start();
            // Reading the taskbar takes a moment, so it's done to the side.
            if (Interlocked.Exchange(ref _reading, 1) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<TaskbarButton> buttons = null;
                try { buttons = ReadButtons(); }
                catch (System.Runtime.InteropServices.COMException) { } // Explorer is busy; the next look tries again
                catch (Exception ex) { App.Log(ex); }
                finally { _reading = 0; }
                if (buttons != null) _ui.BeginInvoke((Action)(() => Show(buttons)));
            });
        }

        private void Show(List<TaskbarButton> buttons)
        {
            var want = _disposed ? new List<TaskbarButton>() : buttons.Where(b => _byGroup.TryGetValue(b.AppId, out int n) && n != 0).ToList();
            while (_shown.Count > want.Count) { _shown[_shown.Count - 1].Close(); _shown.RemoveAt(_shown.Count - 1); }
            while (_shown.Count < want.Count) _shown.Add(new BadgeWindow());
            for (int i = 0; i < want.Count; i++) _shown[i].Set(want[i], _byGroup[want[i].AppId], BarAt);
        }

        /// <summary>Is the taskbar what the user sees there, rather than a game or a menu over it?</summary>
        private static bool OnBar(Native.POINT p)
        {
            var h = Native.GetAncestor(Native.WindowFromPoint(p), Native.GA_ROOT);
            if (Taskbar.IsBar(h)) return true;
            Native.GetWindowThreadProcessId(h, out uint pid); // our own cover may be there
            return pid == System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        private bool _disposed;
        public void Dispose()
        {
            _disposed = true;
            _soon.Stop(); _keep.Stop();
            foreach (var b in _shown) b.Close();
            _shown.Clear();
        }
    }

    /// <summary>The red mark itself. Clicks go straight through to the taskbar.</summary>
    internal sealed class BadgeWindow : Window
    {
        private readonly TextBlock _text = new TextBlock { Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // Windows makes no window smaller than about 136 by 39, so the mark sits in the corner of a see-through one.
        private readonly Border _shape = new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)) };
        private TaskbarButton _button;

        public BadgeWindow()
        {
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
            ShowInTaskbar = false; ShowActivated = false; Focusable = false; IsHitTestVisible = false; Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight; UseLayoutRounding = true; Title = "TaskStack badge"; FontFamily = new FontFamily("Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            _shape.Child = _text; Content = _shape;
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | 0x20 | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            };
            _shape.SizeChanged += (s, e) => Move();
        }

        public string Label => _text.Text;
        /// <summary>Where the mark is on the screen, in pixels.</summary>
        internal Rect Mark { get { var p = _shape.PointToScreen(new Point()); var q = _shape.PointToScreen(new Point(_shape.ActualWidth, _shape.ActualHeight)); return new Rect(p, q); } }

        public void Set(TaskbarButton b, int n, Func<Native.POINT, bool> onBar)
        {
            _button = b;
            _text.Text = Badges.Text(n);
            _shape.Height = _shape.MinWidth = n > 0 ? 15 : 10;
            _shape.CornerRadius = new CornerRadius(_shape.Height / 2);
            _shape.Padding = new Thickness(n > 9 ? 4 : 0, 0, n > 9 ? 4 : 0, 1);
            Stay(onBar);
        }

        /// <summary>Stays above the taskbar, and out of sight while something covers it.</summary>
        public void Stay(Func<Native.POINT, bool> onBar)
        {
            var r = _button.Rect;
            bool visible = onBar(new Native.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 });
            if (!visible) { if (IsVisible) Hide(); return; }
            if (!IsVisible) Show();
            Move();
        }

        private void Move()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero || _shape.ActualWidth == 0 || _button == null) return;
            var r = _button.Rect;
            Native.GetDpiForMonitor(Native.MonitorFromPoint(new Native.POINT { X = r.Left, Y = r.Top }, 2), 0, out uint dpi, out _);
            double k = dpi / 96.0;
            Native.SetWindowPos(h, (IntPtr)(-1), r.Right - (int)Math.Ceiling((_shape.ActualWidth + 5) * k), r.Top + (int)(3 * k), 0, 0, 0x11); // on top, no size, no focus
        }
    }
}
