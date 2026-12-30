using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskStack
{
    /// <summary>The label that follows the pointer while an app is dragged onto a group's button.</summary>
    internal partial class DragLabel : Window
    {
        private Native.POINT _at;

        public DragLabel()
        {
            InitializeComponent();
            Theme.Apply(this, Theme.TaskbarLight);
            SourceInitialized += (s, e) =>
            {
                // Clicks and "what's under the pointer" must go straight through it.
                var h = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | 0x20 | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            };
            SizeChanged += (s, e) => Place();
        }

        public string Text { get => Words.Text; set { if (Words.Text != value) Words.Text = value; } }
        public ImageSource Glyph { set { Picture.Source = value; Picture.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible; } }

        public void MoveTo(Native.POINT p) { _at = p; Place(); }

        public void CloseAfter(int ms)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); Close(); };
            t.Start();
        }

        /// <summary>Above the pointer on the lower half of the screen and below it on the upper half, clear of the taskbar's icons.</summary>
        private void Place()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero || ActualWidth == 0) return;
            var mon = Native.MonitorFromPoint(_at, 2);
            var mi = new Native.MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(mon, ref mi);
            Native.GetDpiForMonitor(mon, 0, out uint dpi, out _);
            double k = dpi / 96.0;
            var to = Position(_at, mi.Monitor, (int)Math.Ceiling(ActualWidth * k), (int)Math.Ceiling(ActualHeight * k), (int)(36 * k));
            Native.SetWindowPos(h, IntPtr.Zero, to.X, to.Y, 0, 0, 0x15);
        }

        internal static Native.POINT Position(Native.POINT p, Native.RECT mon, int w, int h, int gap) => new Native.POINT
        {
            X = Math.Max(mon.Left, Math.Min(p.X - w / 2, mon.Right - w)),
            Y = p.Y > (mon.Top + mon.Bottom) / 2 ? p.Y - gap - h : p.Y + gap,
        };
    }
}
