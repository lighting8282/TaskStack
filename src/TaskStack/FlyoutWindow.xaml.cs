using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TaskStack
{
    internal sealed class Tile : INotifyPropertyChanged
    {
        public Member Member;
        public List<IntPtr> Windows = new List<IntPtr>();
        public int Wants; // see Badges
        public string Name => Member.Name;
        public ImageSource Icon { get; set; }
        public bool Running => Windows.Count > 0;
        public bool Missing { get; set; }
        private bool _lifted;
        /// <summary>Being dragged.</summary>
        public bool Lifted { get => _lifted; set { _lifted = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Fade))); } }
        public double Fade => Missing || Lifted ? 0.45 : 1;
        public string Badge => Badges.Text(Wants);
        public double BadgeSize => Wants > 0 ? 15 : 10;
        public Visibility BadgeShown => Wants != 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Tip => Missing ? Name + " has moved. Click to fix it."
            : !Running ? Name
            : Name + (Windows.Count > 1 ? " (" + Windows.Count + " windows open). Click to choose one." : " (open). Shift-click for a new window.")
                + (Wants > 0 ? " Shows the number " + Wants + "." : Wants < 0 ? " Wants your attention." : "");
        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class WindowRow { public IntPtr Window; public string Title { get; set; } }

    /// <summary>The panel of apps that opens from a group's taskbar button.</summary>
    internal partial class FlyoutWindow : Window
    {
        private const int TileWidth = 92, TileHeight = 88;
        private readonly App _app;
        private readonly ObservableCollection<Tile> _tiles = new ObservableCollection<Tile>();
        private readonly DispatcherTimer _calm = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        private bool _closing, _sure;
        private Tile _choosing;
        public Group Group { get; }

        /// <param name="anchor">The point on the taskbar to open at. Without one, it's where the pointer is.</param>
        public FlyoutWindow(App app, Group group, Native.POINT? anchor = null)
        {
            _app = app;
            Group = group;
            _anchor = anchor;
            InitializeComponent();
            Title = group.Name;
            Theme.Apply(this, Theme.TaskbarLight);
            Heading.Text = group.Name;
            Tiles.ItemsSource = _tiles;
            Tiles.Loaded += (s, e) => Arrange();
            Fill();

            Tiles.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if ((e.OriginalSource as Button)?.DataContext is Tile t) Choose(t, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            }));
            WindowList.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                if (!((e.OriginalSource as Button)?.DataContext is WindowRow r)) return;
                Switch(r.Window);
            }));
            NewWindow.Click += (s, e) => { var m = _choosing.Member; Dismiss(); _app.Open(m, true); };
            Back.Click += (s, e) => ShowApps();
            All.Click += (s, e) => { Dismiss(); _app.OpenAll(Group); };
            // First, while this panel is still in front: see Switch.
            FocusButton.Click += (s, e) => { _app.ToggleFocus(Group); Dismiss(); };
            EndFocus.Click += (s, e) => { _app.EndFocus(); Dismiss(); };
            // Some programs, games above all, close without asking about unsaved work. So ask here.
            CloseAll.Click += (s, e) => { if (_sure) { Dismiss(); _app.CloseAll(Group); } else Ask(true); };
            _calm.Tick += (s, e) => Ask(false);
            Edit.Click += (s, e) => { Dismiss(); _app.ShowManager(Group.Id); };
            Undo.Click += (s, e) => PutBack();

            PreviewKeyDown += OnKey;
            PreviewTextInput += (s, e) => { if (JumpTo(e.Text)) e.Handled = true; };
            Tiles.PreviewMouseLeftButtonDown += (s, e) => { _pressed = TileOf(e.OriginalSource); _pressedAt = e.GetPosition(Tiles); };
            PreviewMouseMove += OnMove;
            PreviewMouseLeftButtonUp += (s, e) => { _pressed = null; if (_dragged != null) { DragTo(e.GetPosition(Tiles)); LetGo(); e.Handled = true; } };
            Tiles.LostMouseCapture += (s, e) => { if (_dragged != null && e.OriginalSource == Tiles) CancelDrag(); };
            Tiles.PreviewMouseRightButtonUp += (s, e) => { if (_dragged == null && TileOf(e.OriginalSource) is Tile t) { ShowMenu(t, PlacementMode.MousePoint); e.Handled = true; } };

            Deactivated += (s, e) => Dismiss();
            // Alt+F4 closes the window without Dismiss, and losing focus mid-close would close it twice.
            Closing += (s, e) => { _closing = true; _calm.Stop(); EndLabel(); _app.FlyoutClosed(Group); };
            SourceInitialized += (s, e) => Place();
            SizeChanged += (s, e) => Place();
            Loaded += (s, e) => Enter();
        }

        // ---- what it shows ----

        private Tile Look(Member m)
        {
            var t = new Tile { Member = m, Icon = Icons.For(m, 64), Windows = _app.Stacker.WindowsOf(m), Wants = _app.WantsOf(m) };
            t.Missing = !t.Running && Repair.IsMissing(m);
            return t;
        }

        private void Fill()
        {
            _tiles.Clear();
            foreach (var m in Group.Members) _tiles.Add(Look(m));
            Buttons();
        }

        private void Buttons()
        {
            Empty.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            All.Visibility = _tiles.Count > 1 || Layout.Has(Group) && _tiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            All.ToolTip = Layout.Has(Group) ? "Opens every app and puts the windows where you saved them" : null;
            CloseAll.Visibility = _tiles.Any(t => t.Running) ? Visibility.Visible : Visibility.Collapsed;
            bool focused = _app.Focus.IsOn(Group);
            FocusButton.Visibility = !focused && _tiles.Any(t => t.Running) ? Visibility.Visible : Visibility.Collapsed;
            FocusBar.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;
            int hidden = _app.Focus.Hidden;
            FocusText.Text = "Focus is on." + (hidden == 0 ? "" : hidden == 1 ? " 1 window is minimized." : " " + hidden + " windows are minimized.");
            Ask(false);
            Arrange();
        }

        private void Arrange() { if (FindPanel(Tiles) is UniformGrid p) p.Columns = Columns(_tiles.Count); }

        private void Ask(bool sure)
        {
            _calm.Stop();
            _sure = sure;
            int n = _tiles.Count(t => t.Running);
            CloseAll.Content = !sure ? "Close all" : n == 1 ? "Close 1 app?" : "Close " + n + " apps?";
            if (sure) _calm.Start();
        }

        private void Choose(Tile t, bool fresh)
        {
            if (t.Windows.Count > 1 && !fresh) { ShowWindows(t); return; }
            if (t.Running && !fresh && Native.IsWindow(t.Windows[0])) { Switch(t.Windows[0]); return; }
            Dismiss();
            _app.Open(t.Member, fresh);
        }

        // While the panel is still in front we may hand that place to another window; once it's closed, Windows can refuse.
        private void Switch(IntPtr window) { WindowTools.Activate(window); Dismiss(); }

        /// <summary>Lists an app's open windows to pick one, the last used first.</summary>
        internal void ShowWindows(Tile t)
        {
            var rows = _app.Stacker.WindowsOf(t.Member).Select(h => new WindowRow { Window = h, Title = WindowTools.Describe(h, null).Title }).ToList();
            foreach (var r in rows) if (string.IsNullOrWhiteSpace(r.Title)) r.Title = t.Name;
            _choosing = t;
            WindowsHeading.Text = t.Name;
            WindowList.ItemsSource = rows;
            AppsPage.Visibility = Visibility.Collapsed;
            WindowsPage.Visibility = Visibility.Visible;
            UpdateLayout();
            WindowList.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        private void ShowApps()
        {
            WindowsPage.Visibility = Visibility.Collapsed;
            AppsPage.Visibility = Visibility.Visible;
            UpdateLayout();
            Focus(_choosing);
            _choosing = null;
        }

        private Button ButtonOf(Tile t)
        {
            var c = Tiles.ItemContainerGenerator.ContainerFromItem(t);
            return c != null && VisualTreeHelper.GetChildrenCount(c) > 0 ? VisualTreeHelper.GetChild(c, 0) as Button : null;
        }
        private void Focus(Tile t) { if (t != null) ButtonOf(t)?.Focus(); }
        private static Tile TileOf(object source) => (source as FrameworkElement)?.DataContext as Tile;

        // ---- the keyboard ----

        private void OnKey(object s, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                if (_dragged != null) CancelDrag(); else if (_choosing != null) ShowApps(); else Dismiss();
            }
            else if (TileOf(Keyboard.FocusedElement) is Tile t && (key == Key.Apps || key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) ShowMenu(t, PlacementMode.Bottom);
            else if (key == Key.Back && _choosing != null) ShowApps();
            else return;
            e.Handled = true;
        }

        private string _typed = "";
        private int _typedAt;

        /// <summary>Typing jumps to the app whose name, or a word in it, starts like that. The same letter again goes to the next one.</summary>
        internal bool JumpTo(string text)
        {
            if (_choosing != null || string.IsNullOrEmpty(text) || char.IsControl(text[0])) return false;
            int now = Environment.TickCount;
            var more = now - _typedAt < 900 ? _typed + text : text;
            if (string.IsNullOrWhiteSpace(more)) return false; // a space presses the button
            bool again = more.Length > 1 && more.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(more[0]));
            bool Starts(Tile t, string w)
            {
                for (int i = t.Name.IndexOf(w, StringComparison.CurrentCultureIgnoreCase); i >= 0; i = t.Name.IndexOf(w, i + 1, StringComparison.CurrentCultureIgnoreCase))
                    if (i == 0 || !char.IsLetterOrDigit(t.Name[i - 1])) return true;
                return false;
            }
            _typedAt = now; _typed = more;
            var hits = _tiles.Where(t => Starts(t, more)).ToList();
            if (hits.Count == 0 && again) { hits = _tiles.Where(t => Starts(t, text)).ToList(); _typed = text; }
            else again = false;
            if (hits.Count == 0) { _typed = ""; return true; }
            int at = again || more.Length == 1 ? hits.IndexOf(TileOf(Keyboard.FocusedElement)) : -1;
            Focus(hits[(at + 1) % hits.Count]);
            return true;
        }

        // ---- the right-click menu ----

        private void ShowMenu(Tile t, PlacementMode where)
        {
            var menu = MenuFor(t);
            menu.PlacementTarget = ButtonOf(t);
            menu.Placement = where;
            menu.IsOpen = true;
        }

        internal ContextMenu MenuFor(Tile t)
        {
            var menu = new ContextMenu { Style = (Style)FindResource("Menu"), ItemContainerStyle = (Style)FindResource("MenuEntry") };
            Theme.Apply(menu, Theme.TaskbarLight);
            void Add(string text, Action act) { var i = new MenuItem { Header = text }; i.Click += (s, e) => act(); menu.Items.Add(i); }
            void Line() => menu.Items.Add(new Separator { Style = (Style)FindResource("MenuLine") });
            var m = t.Member;
            if (t.Missing) Add("Fix it", () => { Dismiss(); _app.Open(m, false); });
            else
            {
                Add(t.Running ? "New window" : "Open", () => { Dismiss(); _app.Open(m, true); });
                if (App.CanRunAsAdmin(m)) Add("Run as administrator", () => { Dismiss(); App.Start(m, true); });
                if (App.FileOf(m) is string file) Add("Open file location", () => { Dismiss(); _app.Reveal(file); });
            }
            if (t.Running)
            {
                Line();
                Add(t.Windows.Count == 1 ? "Close window" : "Close " + t.Windows.Count + " windows", () => { Dismiss(); _app.Close(m); });
            }
            Line();
            Add("Remove from group", () => Remove(t));
            return menu;
        }

        // ---- removing, with a way back ----

        private Member _removed;
        private int _removedAt;

        internal void Remove(Tile t)
        {
            _removed = t.Member;
            _removedAt = Group.Members.IndexOf(t.Member);
            if (_removedAt < 0) return;
            Group.Members.RemoveAt(_removedAt);
            _tiles.Remove(t);
            _app.Changed(Group);
            Buttons();
            UndoText.Text = "Removed " + t.Name + ".";
            UndoBar.Visibility = Visibility.Visible;
            Undo.Focus();
        }

        private void PutBack()
        {
            if (_removed == null) return;
            int at = Math.Min(_removedAt, Group.Members.Count);
            Group.Members.Insert(at, _removed);
            var t = Look(_removed);
            _tiles.Insert(at, t);
            _removed = null;
            _app.Changed(Group);
            UndoBar.Visibility = Visibility.Collapsed;
            Buttons();
            UpdateLayout();
            Focus(t);
        }

        // ---- dragging apps to reorder them, or out of the panel to remove them ----

        private Tile _pressed, _dragged;
        private Point _pressedAt;
        private bool _out;
        private DragLabel _label;

        private void OnMove(object s, MouseEventArgs e)
        {
            var p = e.GetPosition(Tiles);
            if (_dragged == null)
            {
                if (_pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
                if (Math.Abs(p.X - _pressedAt.X) <= SystemParameters.MinimumHorizontalDragDistance * 2 && Math.Abs(p.Y - _pressedAt.Y) <= SystemParameters.MinimumVerticalDragDistance * 2) return;
                Lift(_pressed);
                Mouse.Capture(Tiles); // taking the mouse from the button also keeps this from being a click
            }
            DragTo(p);
        }

        internal void Lift(Tile t) { _dragged = t; t.Lifted = true; _out = false; }

        /// <summary>The pointer is here, measured from the corner of the tiles.</summary>
        internal void DragTo(Point p)
        {
            var on = Tiles.TranslatePoint(p, Root);
            _out = on.X < -12 || on.Y < -12 || on.X > Root.ActualWidth + 12 || on.Y > Root.ActualHeight + 12;
            if (!_out)
            {
                EndLabel();
                int columns = Columns(_tiles.Count);
                int column = Math.Max(0, Math.Min(columns - 1, (int)Math.Floor(p.X / TileWidth))), row = Math.Max(0, (int)Math.Floor(p.Y / TileHeight));
                int to = Math.Min(_tiles.Count - 1, row * columns + column), from = _tiles.IndexOf(_dragged);
                if (to != from) _tiles.Move(from, to);
                return;
            }
            if (_label == null) { _label = new DragLabel { Glyph = _dragged.Icon, Text = "Let go to remove it from " + Group.Name }; _label.Show(); }
            Native.GetCursorPos(out var c);
            _label.MoveTo(c);
        }

        internal void LetGo()
        {
            var t = _dragged;
            _dragged = null; // first, as letting go of the mouse would otherwise cancel the drag
            t.Lifted = false;
            EndLabel();
            if (Mouse.Captured == Tiles) Mouse.Capture(null);
            if (_out)
            {
                Remove(t);
                return;
            }
            var order = _tiles.Select(x => x.Member).ToList();
            if (!order.SequenceEqual(Group.Members))
            {
                Group.Members.Clear();
                Group.Members.AddRange(order);
                _app.Changed(Group);
            }
            UpdateLayout();
            Focus(t);
        }

        internal void CancelDrag()
        {
            _dragged.Lifted = false;
            _dragged = _pressed = null;
            EndLabel();
            if (Mouse.Captured == Tiles) Mouse.Capture(null);
            for (int i = 0; i < Group.Members.Count; i++) _tiles.Move(_tiles.IndexOf(_tiles.First(t => t.Member == Group.Members[i])), i);
        }

        private void EndLabel() { _label?.Close(); _label = null; }

        // ---- opening, closing and where it goes ----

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
