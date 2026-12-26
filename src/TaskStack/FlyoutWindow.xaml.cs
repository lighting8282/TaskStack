using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TaskStack
{
    internal sealed class Tile
    {
        public Member Member;
        public string Name => Member.Name;
        public ImageSource Icon { get; set; }
        public bool Running { get; set; }
        public bool Missing { get; set; }
        public double Fade => Missing ? 0.45 : 1;
        public string Tip => Missing ? Name + " has moved. Click to fix it." : Running ? Name + " (open). Shift-click for a new window." : Name;
    }

    /// <summary>The panel of apps that opens from a group's taskbar button.</summary>
    internal partial class FlyoutWindow : Window
    {
        private readonly App _app;
        private bool _closing;
        public Group Group { get; }

        public FlyoutWindow(App app, Group group)
        {
            _app = app;
            Group = group;
            InitializeComponent();
            Title = group.Name;
            Theme.Apply(this, Theme.TaskbarLight);
            Heading.Text = group.Name;

            int n = group.Members.Count;
            Tiles.ItemsSource = group.Members.Select(m => new Tile { Member = m, Icon = Icons.For(m, 64), Running = app.Stacker.WindowsOf(m).Count > 0 })
                .Select(t => { t.Missing = !t.Running && Repair.IsMissing(t.Member); return t; }).ToList();
            Empty.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
            All.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;
            Tiles.Loaded += (s, e) => { if (FindPanel(Tiles) is UniformGrid p) p.Columns = Columns(n); };

            Tiles.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if (!((e.OriginalSource as Button)?.DataContext is Tile t)) return;
                bool fresh = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                Dismiss();
                _app.Open(t.Member, fresh);
            }));
            All.Click += (s, e) => { Dismiss(); _app.OpenAll(Group); };
            Edit.Click += (s, e) => { Dismiss(); _app.ShowManager(Group.Id); };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Dismiss(); };
            Deactivated += (s, e) => Dismiss();
            // Alt+F4 closes the window without Dismiss, and losing focus mid-close would close it twice.
            Closing += (s, e) => { _closing = true; _app.FlyoutClosed(Group); };
            SourceInitialized += (s, e) => Place();
            SizeChanged += (s, e) => Place();
            Loaded += (s, e) => Enter();
        }

        internal static int Columns(int n) => n <= 4 ? Math.Max(1, n) : n <= 6 ? 3 : n <= 12 ? 4 : n <= 20 ? 5 : 6;

        private static DependencyObject FindPanel(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is UniformGrid || (c = FindPanel(c)) != null) return c;
            }
            return null;
        }

        internal void Dismiss()
        {
            if (_closing) return;
            Close();
        }

        private void Enter()
        {
            Activate();
            MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            Tiles.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            if (!SystemParameters.ClientAreaAnimation) return;
            Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private Native.POINT? _anchor;

        /// <summary>Sits beside the taskbar, centred on where the user clicked.</summary>
        private void Place()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero || ActualWidth == 0) return;
            if (_anchor == null) { Native.GetCursorPos(out var p); _anchor = p; }
            var mon = Native.MonitorFromPoint(_anchor.Value, 2);
            var mi = new Native.MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(mon, ref mi);
            Native.GetDpiForMonitor(mon, 0, out uint dpi, out _);
            double k = dpi / 96.0;
            var at = Position(_anchor.Value, mi.Monitor, mi.Work, (int)Math.Ceiling(ActualWidth * k), (int)Math.Ceiling(ActualHeight * k), (int)(8 * k), (int)(48 * k));
            Native.SetWindowPos(h, IntPtr.Zero, at.X, at.Y, 0, 0, 0x15); // no size, no z-order, no activate
        }

        internal static Native.POINT Position(Native.POINT cursor, Native.RECT mon, Native.RECT work, int w, int h, int gap, int bar)
        {
            int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(v, hi));
            // An auto-hidden taskbar takes no space from the work area; assume it's along the bottom.
            if (work.Bottom == mon.Bottom && work.Top == mon.Top && work.Left == mon.Left && work.Right == mon.Right) work.Bottom -= bar;
            int x = Clamp(cursor.X - w / 2, work.Left + gap, work.Right - w - gap);
            int y = Clamp(cursor.Y - h / 2, work.Top + gap, work.Bottom - h - gap);
            if (work.Bottom < mon.Bottom) y = work.Bottom - h - gap;
            else if (work.Top > mon.Top) y = work.Top + gap;
            else if (work.Left > mon.Left) x = work.Left + gap;
            else x = work.Right - w - gap;
            return new Native.POINT { X = x, Y = y };
        }
    }
}
