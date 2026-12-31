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
        private Signals _signals;
        private Badges _badges;
        private LayoutKeeper _layout;
        private FocusMode _focus;
        private Insights _insights;
        private System.Windows.Threading.DispatcherTimer _updateTimer;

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
            Listen();
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open TaskStack", null, (s, e) => ShowManager(null));
            var endFocus = menu.Items.Add("End focus", null, (s, e) => EndFocus());
            menu.Opening += (s, e) => endFocus.Visible = Focus.Group != null;
            menu.Items.Add("Quit and unstack windows", null, (s, e) => Shutdown());
            _tray = new Forms.NotifyIcon
            {
                Text = TrayText, ContextMenuStrip = menu, Visible = true,
                Icon = new System.Drawing.Icon(GetResourceStream(new Uri("Assets/TaskStack.ico", UriKind.Relative)).Stream, Forms.SystemInformation.SmallIconSize),
            };
            _tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) ShowManager(null); };
            _tray.BalloonTipClicked += (s, e) => ShowManager(null);
            Exit += (s, e) => { _tray.Visible = false; _tray.Dispose(); Insights.Dispose(); Focus.Dispose(); _signals.Dispose(); _badges.Dispose(); _clicks.Dispose(); Stacker.Dispose(); };
            if (Store.LoadProblem != null) MessageBox.Show(Store.LoadProblem, "TaskStack");
            Run(args);
            RefreshIconsSoon();
            // Once things have settled down after signing in, then a few times a day.
            _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _updateTimer.Tick += async (s, e) =>
            {
                _updateTimer.Interval = TimeSpan.FromHours(6);
                if (Config.NoUpdateCheck) return;
                try { await LookForUpdate(); } catch (Exception ex) when (IsUpdateTrouble(ex)) { } // offline: try again later
            };
            _updateTimer.Start();
        }

        /// <summary>Starts listening for keyboard shortcuts and for apps that want attention.</summary>
        internal void Listen()
        {
            _signals = new Signals { Hotkey = HotkeyPressed };
            _badges = new Badges(() => Config.Groups, Stacker.OriginalAppId);
            _signals.Shell = _badges.Hear;
            ApplySettings();
        }

        /// <summary>Brings everything that can be switched off in Settings in line with the choices made there.</summary>
        internal void ApplySettings()
        {
            if (_clicks != null) _clicks.Gestures = !Config.NoGestures;
            Insights.On = Config.Insights;
            if (_tray != null) _tray.Text = TrayText;
            if (Focus.Group != null && Config.Find(Focus.Group.Id) == null) Focus.End();
            _signals?.UseKeys(Config.NoHotkeys ? 0 : Config.Groups.Count);
            if (_badges != null) { _badges.On = !Config.NoBadges; _badges.Refresh(); }
        }

        // Says so for as long as it's recording, without having to open anything.
        private string TrayText => Config.Insights ? "TaskStack (recording Work insights)" : "TaskStack";

        internal Badges Badges => _badges;
        internal FocusMode Focus => _focus ?? (_focus = new FocusMode(g => Stacker.WindowsOf(g)));
        internal Insights Insights => _insights ?? (_insights = new Insights(() => Config, h => Stacker.OriginalAppId(h), Focus));

        /// <summary>Minimises everything outside the group, or brings it back if that's been done.</summary>
        public void ToggleFocus(Group g)
        {
            if (Focus.IsOn(g)) { EndFocus(); return; }
            var front = FrontOf(g);
            if (front == IntPtr.Zero) { ShowFlyout(g); return; } // nothing to focus on yet
            Focus.Start(g);
            WindowTools.Activate(front);
        }

        public void EndFocus()
        {
            if (Focus.Group == null) return;
            var front = FrontOf(Focus.Group);
            if (front != IntPtr.Zero && Native.IsIconic(front)) front = IntPtr.Zero;
            Focus.End(front);
            if (front != IntPtr.Zero) WindowTools.Activate(front);
        }

        private IntPtr FrontOf(Group g)
        {
            var windows = Stacker.WindowsOf(g);
            return windows.Where(h => !Native.IsIconic(h)).Concat(windows).FirstOrDefault();
        }
        internal ManagerWindow Manager => _manager;
        internal FlyoutWindow Flyout => _flyout;
        public int WantsOf(Member m) => _badges?.Of(m) ?? 0;
        /// <summary>A group's keyboard shortcut, or null.</summary>
        public string KeyOf(Group g) { int i = Config.Groups.IndexOf(g); return i >= 0 && _signals?.HasKey(i) == true ? Signals.NameOf(i) : null; }

        private void HotkeyPressed(int i)
        {
            if (i >= Config.Groups.Count) return;
            var g = Config.Groups[i];
            if (_flyout?.Group == g) { _flyout.Dismiss(); return; }
            _flyout?.Dismiss();
            _lastFlyout = null;
            _flyoutClick = 0;
            ShowFlyout(g, AnchorOf(g));
        }

        /// <summary>The middle of a group's button, or of the bottom of the screen if it isn't on the taskbar.</summary>
        private static Native.POINT AnchorOf(Group g)
        {
            // Explorer answers this; if it's busy, don't keep the user waiting.
            var look = System.Threading.Tasks.Task.Run(() => { try { return Taskbar.Find(g.AppId); } catch (Exception ex) { Log(ex); return null; } });
            if (look.Wait(500) && look.Result is TaskbarButton b) return new Native.POINT { X = (b.Rect.Left + b.Rect.Right) / 2, Y = (b.Rect.Top + b.Rect.Bottom) / 2 };
            Native.GetCursorPos(out var p);
            var mi = new Native.MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfo(Native.MonitorFromPoint(p, 2), ref mi);
            return new Native.POINT { X = (mi.Monitor.Left + mi.Monitor.Right) / 2, Y = mi.Monitor.Bottom - 1 };
        }

        // ---- updates ----

        /// <summary>A newer version that was found, or null.</summary>
        internal Updates.Update Update { get; private set; }
        internal static bool IsUpdateTrouble(Exception ex) => ex is System.Net.WebException || ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is System.Runtime.Serialization.SerializationException;

        internal async System.Threading.Tasks.Task LookForUpdate()
        {
            Update = await System.Threading.Tasks.Task.Run(() => { Updates.CleanUp(); return Updates.Check(Updates.Current); });
            _manager?.ShowUpdate();
            if (Update == null || Config.ToldAbout == Update.Version.ToString()) return;
            Config.ToldAbout = Update.Version.ToString(); // mention each version once
            SaveConfig();
            _tray?.ShowBalloonTip(10000, "TaskStack " + Update.Version + " is available", "Open TaskStack to install it.", Forms.ToolTipIcon.None);
        }

        /// <summary>Downloads the new version and runs it. It replaces this copy and starts again.</summary>
        internal async System.Threading.Tasks.Task InstallUpdate()
        {
            var u = Update;
            var exe = await System.Threading.Tasks.Task.Run(() => Updates.Download(u));
            RunUpdate(exe);
        }
        internal Action<string> RunUpdate = exe => Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false })?.Dispose();

        /// <summary>Carries out a command line, ours or one passed on by a later launch.</summary>
        public void Run(string[] a)
        {
            var cmd = a.Length > 0 ? a[0] : "";
            var group = a.Length > 1 ? Config.Find(a[1]) : null;
            switch (cmd)
            {
                case "--agent": return;
                case "--updated": _tray?.ShowBalloonTip(5000, "TaskStack is up to date", "This is version " + Updates.Current + ".", Forms.ToolTipIcon.None); return;
                case "--quit": Shutdown(); return;
                case "--group" when group != null: ShowFlyout(group); return;
                case "--all" when group != null: OpenAll(group); return;
                case "--focus" when group != null: ToggleFocus(group); return;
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

        private void ShowFlyout(Group g, Native.POINT? anchor = null)
        {
            // Clicking the taskbar button while its flyout is open first closes it (focus moved) and then
            // launches us again; treat that pair as "close".
            if (_lastFlyout == g.Id && (DateTime.UtcNow - _lastFlyoutClosed).TotalMilliseconds < 700) { _lastFlyout = null; return; }
            _flyout?.Dismiss();
            _flyout = new FlyoutWindow(this, g, anchor);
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
            _clicks.Gestured = (id, step) => Dispatcher.BeginInvoke((Action)(() => TaskbarGesture(id, step)));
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
            Changed(g);
            return true;
        }

        /// <summary>Saves a group that was changed outside its window and updates everything that shows it.</summary>
        public void Changed(Group g)
        {
            SaveConfig();
            _manager?.Updated(g);
            // Drawing the group's new icon takes a moment; let what the user is looking at come first.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)(() => { if (Config.Groups.Contains(g)) Publish(g); Stacker.Refresh(); }));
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

        /// <summary>The wheel (1 or -1) goes through the group's windows; a middle click (0) goes to the last used, and back.</summary>
        private void TaskbarGesture(string appId, int step)
        {
            var g = Config.Groups.FirstOrDefault(x => x.AppId == appId);
            if (g == null) return;
            _flyout?.Dismiss();
            var windows = Stacker.WindowsOf(g);
            if (windows.Count == 0)
            {
                if (step == 0) { _lastFlyout = null; _flyoutClick = 0; ShowFlyout(g); }
                return;
            }
            var next = NextWindow(windows, WindowTools.InFront(), step);
            if (next != IntPtr.Zero) WindowTools.Activate(next);
        }

        /// <param name="windows">Front-most first.</param>
        internal static IntPtr NextWindow(System.Collections.Generic.List<IntPtr> windows, IntPtr now, int step)
        {
            if (!windows.Contains(now)) return windows[0];
            if (windows.Count == 1) return IntPtr.Zero;
            if (step == 0) return windows.First(h => h != now);
            // Switching changes which is in front, so the wheel needs an order that stays the same.
            var fixedOrder = windows.OrderBy(h => (long)h).ToList();
            return fixedOrder[(fixedOrder.IndexOf(now) + step + fixedOrder.Count) % fixedOrder.Count];
        }

        public void Close(Member m) { foreach (var h in Stacker.WindowsOf(m)) WindowTools.Close(h); }
        public void CloseAll(Group g) { _layout?.Stop(); foreach (var h in Stacker.WindowsOf(g)) WindowTools.Close(h); }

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
            _layout?.Stop();
            _layout = Layout.Has(g) ? new LayoutKeeper(g, Stacker.WindowsOf, closed.Count > missing.Count) : null;
            if (missing.Count > 0) ShowManager(g.Id);
        }

        /// <summary>The app's program or file, if it's one that can be shown in a folder.</summary>
        internal static string FileOf(Member m)
        {
            var f = m.Exe != null ? Repair.Existing(m.Exe) : m.Launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcuts.Read(m.Launch)?.Target : m.Launch;
            return f != null && Path.IsPathRooted(f) && (File.Exists(f) || Directory.Exists(f)) ? f : null;
        }

        /// <summary>Windows only does this for ordinary programs, not for Store apps, folders or websites.</summary>
        internal static bool CanRunAsAdmin(Member m) =>
            FileOf(m) is string f && f.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0 &&
            new[] { ".exe", ".bat", ".cmd" }.Contains(Path.GetExtension(f).ToLowerInvariant());

        internal static void Start(Member m, bool asAdmin = false)
        {
            var psi = new ProcessStartInfo(m.Launch, m.Args ?? "") { UseShellExecute = true };
            if (asAdmin) psi.Verb = "runas";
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
            Backup.Daily();
            Store.Save(Config);
            _clicks?.Watch(Config.Groups);
            ApplySettings();
        }

        /// <summary>Puts groups from a backup back, after keeping a copy of how things are now.</summary>
        internal System.Collections.Generic.List<Group> Restore(Backup.Contents from)
        {
            if (Config.Groups.Count > 0) Backup.Write(Config, Path.Combine(Backup.Folder, "Before restoring " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".zip"));
            _flyout?.Dismiss();
            var back = Backup.Restore(from, Config);
            SaveConfig();
            foreach (var g in back) Publish(g);
            Stacker.Refresh();
            _manager?.Reload();
            return back;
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
