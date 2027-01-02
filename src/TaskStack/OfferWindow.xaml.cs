using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TaskStack
{
    /// <summary>Asks, next to the taskbar, whether an icon dropped on another one should make a group with it.</summary>
    internal partial class OfferWindow : Window
    {
        private readonly TaskbarButton _by;
        private bool _closing;

        /// <summary>Goes away like a menu: when Esc is pressed or something else is clicked. It may not have the keyboard, so it looks for itself.</summary>
        internal static Func<OfferWindow, bool> CalledOff = w =>
        {
            bool Down(int key) => Native.GetAsyncKeyState(key) != 0; // down now, or pressed since the last look
            if (Down(0x1B)) return true;
            if (!Down(1) && !Down(2)) return false;
            return Native.GetCursorPos(out var p) && Native.GetWindowRect(new WindowInteropHelper(w).Handle, out var r) && (p.X < r.Left || p.X >= r.Right || p.Y < r.Top || p.Y >= r.Bottom);
        };

        /// <param name="group">The group as it would be.</param>
        /// <param name="by">The taskbar button to appear next to.</param>
        /// <param name="move">Moves the icon instead, or null if that isn't on offer.</param>
        public OfferWindow(Group group, string profile, TaskbarButton by, bool byHand, Action make, Action move)
        {
            InitializeComponent();
            _by = by;
            Theme.Apply(this, Theme.TaskbarLight);
            Picture.Source = Icons.ForGroup(group, 80);
            Ask.Text = "Make a group of " + group.Members[0].Name + " and " + group.Members[1].Name + "?";
            About.Text = (byHand ? "You can pin its button in the next step." : "One button replaces both icons. The taskbar disappears for a few seconds while Windows reloads it.")
                + (profile != null ? " The group is saved in your profile \u201C" + profile + "\u201D." : "");
            if (move == null) MoveButton.Visibility = Visibility.Collapsed;
            MakeButton.Click += (s, e) => { Close(); make(); };
            MoveButton.Click += (s, e) => { Close(); move(); };
            CancelButton.Click += (s, e) => Close();
            var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            watch.Tick += (s, e) => { if (!_closing && CalledOff(this)) Close(); };
            Loaded += (s, e) =>
            {
                Place();
                MakeButton.Focus();
                foreach (var key in new[] { 1, 2, 0x1B }) Native.GetAsyncKeyState(key); // forget what was pressed before
                watch.Start();
            };
            SizeChanged += (s, e) => Place();
            Closing += (s, e) => _closing = true;
            Closed += (s, e) => watch.Stop();
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);
            };
        }

        private void Place()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero || ActualWidth == 0) return;
            var mon = Native.MonitorFromPoint(new Native.POINT { X = (_by.Rect.Left + _by.Rect.Right) / 2, Y = (_by.Rect.Top + _by.Rect.Bottom) / 2 }, 2);
            var mi = new Native.MONITORINFO { Size = Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(mon, ref mi);
            Native.GetDpiForMonitor(mon, 0, out uint dpi, out _);
            double k = dpi / 96.0;
            var to = Position(_by, mi.Monitor, (int)Math.Ceiling(ActualWidth * k), (int)Math.Ceiling(ActualHeight * k), (int)(8 * k));
            Native.SetWindowPos(h, IntPtr.Zero, to.X, to.Y, 0, 0, 0x15);
        }

        /// <summary>Beside the button, on the side of the taskbar where the screen is.</summary>
        internal static Native.POINT Position(TaskbarButton b, Native.RECT mon, int w, int h, int gap)
        {
            Native.RECT r = b.Rect, bar = b.Bar;
            int x = (r.Left + r.Right - w) / 2, y = (r.Top + r.Bottom - h) / 2;
            if (bar.Bottom - bar.Top > bar.Right - bar.Left) x = bar.Left + bar.Right < mon.Left + mon.Right ? bar.Right + gap : bar.Left - gap - w;
            else y = bar.Top + bar.Bottom > mon.Top + mon.Bottom ? bar.Top - gap - h : bar.Bottom + gap;
            return new Native.POINT { X = Math.Max(mon.Left, Math.Min(x, mon.Right - w)), Y = Math.Max(mon.Top, Math.Min(y, mon.Bottom - h)) };
        }
    }
}
