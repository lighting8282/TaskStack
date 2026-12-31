using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Forms = System.Windows.Forms;

namespace TaskStack
{
    /// <summary>
    /// The one long-running copy of TaskStack. It keeps windows stacked and owns every window we show;
    /// later launches hand their command to it and exit, which is what makes the flyout open quickly.
    /// </summary>
    internal sealed class App : Application
    {
        private Forms.NotifyIcon _tray;
        private ManagerWindow _manager;
        private FlyoutWindow _flyout;
        private string _lastFlyout;
        private DateTime _lastFlyoutClosed;
        private int _flyoutClick; // which taskbar click opened the flyout; 0 if none did
        private TaskbarClicks _clicks;

        public Config Config { get; private set; }
        public Stacker Stacker { get; private set; }

        public App()
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += (s, e) =>
            {
                Log(e.Exception);
                e.Handled = true;
                MessageBox.Show("Something went wrong: " + e.Exception.Message + "\n\nDetails were saved to " + LogFile, "TaskStack");
            };
        }

        public void Begin(string[] args)
        {
            Config = Store.Load();
            Stacker = new Stacker(Config);
            WatchTaskbar(true);
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open TaskStack", null, (s, e) => ShowManager(null));
            menu.Items.Add("Quit and unstack windows", null, (s, e) => Shutdown());
            _tray = new Forms.NotifyIcon
            {
                Text = "TaskStack", ContextMenuStrip = menu, Visible = true,
                Icon = new System.Drawing.Icon(GetResourceStream(new Uri("Assets/TaskStack.ico", UriKind.Relative)).Stream, Forms.SystemInformation.SmallIconSize),
            };
            _tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) ShowManager(null); };
            Exit += (s, e) => { _tray.Visible = false; _tray.Dispose(); _clicks.Dispose(); Stacker.Dispose(); };
            if (Store.LoadProblem != null) MessageBox.Show(Store.LoadProblem, "TaskStack");
            Run(args);
            RefreshIconsSoon();
        }

        /// <summary>Carries out a command line, ours or one passed on by a later launch.</summary>
        public void Run(string[] a)
        {
            var cmd = a.Length > 0 ? a[0] : "";
            var group = a.Length > 1 ? Config.Find(a[1]) : null;
            switch (cmd)
            {
                case "--agent": return;
                case "--quit": Shutdown(); return;
                case "--group" when group != null: ShowFlyout(group); return;
                case "--all" when group != null: OpenAll(group); return;
                case "--launch" when group != null && a.Length > 2 && int.TryParse(a[2], out int i) && i >= 0 && i < group.Members.Count:
                    Open(group.Members[i], false); return;
                default: ShowManager(group?.Id); return;
            }
        }

        public void ShowManager(string groupId)
        {
            if (_manager == null)
            {
                _manager = new ManagerWindow(this);
                _manager.Closed += (s, e) => _manager = null;
                _manager.Show();
            }
            if (_manager.WindowState == WindowState.Minimized) _manager.WindowState = WindowState.Normal;
            if (groupId != null) _manager.Select(groupId);
            _manager.Recheck();
            _manager.Activate();
        }

        private void ShowFlyout(Group g)
        {
            // Clicking the taskbar button while its flyout is open first closes it (focus moved) and then
            // launches us again; treat that pair as "close".
            if (_lastFlyout == g.Id && (DateTime.UtcNow - _lastFlyoutClosed).TotalMilliseconds < 700) { _lastFlyout = null; return; }
            _flyout?.Dismiss();
            _flyout = new FlyoutWindow(this, g);
            _flyout.Show();
            RefreshIconsSoon();
        }

        public void FlyoutClosed(Group g)
        {
            _lastFlyout = g.Id; _lastFlyoutClosed = DateTime.UtcNow; _flyout = null;
            _clicks?.Release(_flyoutClick);
        }

        internal TaskbarClicks WatchTaskbar(bool live)
        {
            _clicks = new TaskbarClicks((id, click) => Dispatcher.BeginInvoke((Action)(() => TaskbarClick(id, click))), live);
            _clicks.Dragged = OnDrag;
            _clicks.Watch(Config.Groups);
            return _clicks;
        }

        // ---- dragging an app onto a group or another app ----

        private TaskbarDrag _nextDrag; // newest position not shown yet
        private TaskbarButton _dragged;
        private Member _dragApp, _ontoApp;
        private string _onto; // the button _ontoApp was looked up for
        private DragLabel _label;

        private void OnDrag(TaskbarDrag d)
        {
            // The mouse can move faster than we draw; skip to the newest position.
            if (d.State != DragState.Moving) Dispatcher.BeginInvoke((Action)(() => ShowDrag(d)));
            else if (System.Threading.Interlocked.Exchange(ref _nextDrag, d) == null)
                Dispatcher.BeginInvoke((Action)(() => ShowDrag(System.Threading.Interlocked.Exchange(ref _nextDrag, null))));
        }

        private void ShowDrag(TaskbarDrag d)
        {
            if (d.State == DragState.Cancelled) { EndDrag(0); return; }
            if (_dragged != d.Button)
            {
                EndDrag(0);
                _dragged = d.Button;
                _dragApp = _ontoApp = null; _onto = null;
                _label = new DragLabel { Glyph = null, Text = Hint(d) };
                _label.Show();
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)(() =>
                {
                    if (_dragged != d.Button) return;
                    _dragApp = Catalog.FromButton(d.Button, Stacker.OriginalAppId);
                    if (_dragApp != null) _label.Glyph = Icons.For(_dragApp, 48);
                }));
            }
            var g = Config.Groups.FirstOrDefault(x => x.AppId == d.Target);
            if (d.Onto != null && d.Onto.AppId != _onto) { _onto = d.Onto.AppId; _ontoApp = Catalog.FromButton(d.Onto, Stacker.OriginalAppId); }
            _label.Text = g != null ? "Add to " + g.Name : d.Onto != null ? "Make a group with " + (_ontoApp?.Name ?? "this app") : Hint(d);
            _label.MoveTo(d.At);
            if (d.State != DragState.Dropped) return;
            if (g == null && d.Onto == null) { EndDrag(0); return; }

            var app = _dragApp ?? Catalog.FromButton(d.Button, Stacker.OriginalAppId);
            if (g == null) { DropOnApp(app, _ontoApp); return; }
            if (app == null) _label.Text = "TaskStack can\u2019t tell which app that is. Right-click the group, choose Edit group, then Add apps.";
            else if (!AddTo(g, app)) _label.Text = app.Name + " is already in " + g.Name + ".";
            else
            {
                _label.Glyph = Icons.For(app, 48);
                _label.Text = "Added " + app.Name + " to " + g.Name + "." + (Catalog.Pinned().Any(app.SameAs) ? " You can unpin its own button now." : "");
            }
            EndDrag(app == null ? 6000 : 3000);
        }

        private static string Hint(TaskbarDrag d) => d.Left ? "Drop on a group or another app" : "Drop on a group";

        private void DropOnApp(Member app, Member onto)
        {
            if (app == null || onto == null) _label.Text = "TaskStack can\u2019t tell which app " + (app == null ? "you dragged" : "you dropped it on") + ". Open TaskStack and choose New group instead.";
            else if (app.SameAs(onto)) { EndDrag(0); return; }
            else
            {
                var g = MakeGroup(onto, app);
                _label.Glyph = Icons.ForGroup(g, 48);
                _label.Text = "Made the group \u201C" + g.Name + "\u201D. In the folder that opens, right-click its shortcut and choose Pin to taskbar.";
            }
            EndDrag(8000);
        }

        /// <summary>Makes a group of two apps and shows its shortcut, ready to be pinned.</summary>
        private Group MakeGroup(Member first, Member second)
        {
            var g = Group.Create(first.Name + " and " + second.Name);
            g.Members.Add(Catalog.Adopt(first));
            g.Members.Add(Catalog.Adopt(second));
            Config.Groups.Add(g);
            SaveConfig();
            _manager?.Updated(g);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)(() => { Publish(g); Stacker.Refresh(); ShowShortcut(g); }));
            return g;
        }

        /// <summary>Opens the folder with the group's shortcut selected, as only the user can pin it.</summary>
        public void ShowShortcut(Group g)
        {
            if (Shortcuts.ShortcutOf(g) == null) Publish(g);
            if (Shortcuts.ShortcutOf(g) is string file) Reveal(file);
        }
        internal Action<string> Reveal = file => Process.Start("explorer.exe", "/select,\"" + file + "\"")?.Dispose();

        /// <summary>Finishes the current drag, leaving its label up for a while to be read.</summary>
        private void EndDrag(int ms)
        {
            if (_label != null) { if (ms == 0) _label.Close(); else _label.CloseAfter(ms); }
            _label = null; _dragged = null;
        }

        /// <summary>Adds an app to a group and updates everything that shows it. False if it's there already.</summary>
        public bool AddTo(Group g, Member m)
        {
            if (g.Members.Any(x => x.SameAs(m))) return false;
            g.Members.Add(Catalog.Adopt(m));
            SaveConfig();
            _manager?.Updated(g);
            // Drawing the group's new icon takes a moment; let the label appear first.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)(() => { Publish(g); Stacker.Refresh(); }));
            return true;
        }

        /// <summary>A left click on a group's button: open its panel, or close it if this button's is open.</summary>
        private void TaskbarClick(string appId, int click)
        {
            if (_flyout != null && click == _flyoutClick) { _flyout.Dismiss(); return; }
            _flyout?.Dismiss();
            _lastFlyout = null; // this is a click of its own, not the tail end of closing the panel
            var g = Config.Groups.FirstOrDefault(x => x.AppId == appId);
            if (g != null) ShowFlyout(g);
            if (_flyout == null) _clicks.Release(click); else _flyoutClick = click;
        }

        /// <summary>Switches to the app if it's open, otherwise starts it.</summary>
        public void Open(Member m, bool newWindow)
        {
            var open = newWindow ? IntPtr.Zero : Stacker.WindowsOf(m).FirstOrDefault();
            if (open != IntPtr.Zero) WindowTools.Activate(open);
            else if (Repair.IsMissing(m)) ShowManager(Config.Groups.FirstOrDefault(g => g.Members.Contains(m))?.Id);
            else Start(m);
        }

        public void OpenAll(Group g)
        {
            var closed = g.Members.Where(m => Stacker.WindowsOf(m).Count == 0).ToList();
            var missing = closed.Where(Repair.IsMissing).ToList();
            foreach (var m in closed.Except(missing)) Start(m);
            if (missing.Count > 0) ShowManager(g.Id);
        }

        private static void Start(Member m)
        {
            var psi = new ProcessStartInfo(m.Launch, m.Args ?? "") { UseShellExecute = true };
            // Many games look for their files in the current folder.
            if (Path.IsPathRooted(m.Launch) && !m.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                psi.WorkingDirectory = Path.GetDirectoryName(m.Launch) ?? "";
            try { Process.Start(psi)?.Dispose(); }
            catch (Exception ex) when (ex is Win32Exception || ex is FileNotFoundException)
            {
                if (ex is Win32Exception w && w.NativeErrorCode == 1223) return; // user declined the admin prompt
                MessageBox.Show("Couldn't open " + m.Name + ".\n\n" + ex.Message, "TaskStack");
            }
        }

        public void SaveConfig()
        {
            Store.Save(Config);
            _clicks?.Watch(Config.Groups);
        }

        /// <summary>Redraws the icons of groups whose programs were updated, once nothing else needs doing.</summary>
        private void RefreshIconsSoon() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)RefreshIcons);

        public void RefreshIcons()
        {
            foreach (var g in Config.Groups.Where(Shortcuts.IsStale).ToList()) Publish(g);
        }

        public void Publish(Group g) => Shortcuts.Publish(g);

        private static string LogFile => Path.Combine(Store.Home, "errors.log");
        public static void Log(Exception ex)
        {
            try { Directory.CreateDirectory(Store.Home); File.AppendAllText(LogFile, DateTime.Now.ToString("s") + " " + ex + "\r\n\r\n"); }
            catch (IOException) { }
        }
    }

    /// <summary>The "Start with Windows" switch.</summary>
    internal static class AutoStartEntry
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool Enabled
        {
            get { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key)) return k?.GetValue("TaskStack") != null; }
            set
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key))
                    if (value) k.SetValue("TaskStack", "\"" + Store.Exe + "\" --agent"); else k.DeleteValue("TaskStack", false);
            }
        }
    }
}
