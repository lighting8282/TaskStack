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
            var profiles = new Forms.ToolStripMenuItem("Profile");
            menu.Items.Add(profiles);
            menu.Opening += (s, e) => { endFocus.Visible = Focus.Group != null; ListProfiles(profiles); };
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
            Shortcuts.RedrawTaskbar(); // in case a group changed while the taskbar kept an old picture of it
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

        // ---- profiles ----

        /// <summary>True from the moment a switch starts until the taskbar is back.</summary>
        internal bool Switching { get; private set; }
        internal static bool IsProfileTrouble(Exception ex) => ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
            || ex is InvalidDataException || ex is InvalidOperationException || ex is Win32Exception || ex is ArgumentException || ex is System.Runtime.InteropServices.COMException;

        private void ListProfiles(Forms.ToolStripMenuItem menu)
        {
            menu.Visible = Config.Profiles.Count > 1;
            menu.Enabled = !Switching;
            menu.DropDownItems.Clear();
            foreach (var p in Config.Profiles)
            {
                var item = new Forms.ToolStripMenuItem(p.Label.Replace("&", "&&")) { Checked = p.Id == Config.Profile };
                // From the dispatcher, so what follows the wait runs on this thread again.
                item.Click += (s, e) => Dispatcher.InvokeAsync(async () =>
                {
                    var trouble = await SwitchTo(p);
                    if (trouble != null) MessageBox.Show(trouble, "TaskStack");
                });
                menu.DropDownItems.Add(item);
            }
        }

        /// <summary>
        /// Makes a profile that starts as a copy of the taskbar in use, and uses it from now on. What was in use
        /// stays behind as it is. The taskbar looks the same, so nothing has to be restarted.
        /// </summary>
        internal Profile NewProfile()
        {
            _manager?.Flush();
            var now = PinnedBar.Read();
            var was = Config.Profiles.FirstOrDefault(p => p.Id == Config.Profile) ?? Profile.Create("My taskbar");
            int n = Math.Max(2, Config.Profiles.Count + 1);
            while (Config.Profiles.Any(p => p.Name == "Profile " + n)) n++;
            var made = Profile.Create("Profile " + n);
            now.Save(was.Id);
            now.Save(made.Id);
            was.Groups = Store.Clone(Config).Groups; // a copy: from here on they change separately
            if (Config.Profiles.Count == 0) Config.Profiles.Add(was);
            Config.Profiles.Add(made);
            Config.Profile = made.Id;
            SaveConfig();
            return made;
        }

        internal void DeleteProfile(Profile p)
        {
            if (p.Id == Config.Profile) return;
            Config.Profiles.Remove(p);
            SaveConfig();
            PinnedBar.Forget(p.Id);
        }

        /// <summary>
        /// Puts another profile's groups and pinned icons on the taskbar. The one in use is saved first, with
        /// everything that was changed since. Returns what went wrong, or null.
        /// </summary>
        internal async System.Threading.Tasks.Task<string> SwitchTo(Profile to)
        {
            if (Switching || to.Id == Config.Profile || !Config.Profiles.Contains(to)) return null;
            if (Shell.Obstacle() is string why) return why;
            Switching = true;
            if (_manager != null) _manager.IsEnabled = false;
            var from = Config.Profiles.First(p => p.Id == Config.Profile);
            var old = Config.Groups;
            PinnedBar now = null;
            bool moved = false;
            void Try(Action a) { try { a(); } catch (Exception ex) when (IsProfileTrouble(ex)) { Log(ex); } }
            try
            {
                _manager?.Flush();
                _flyout?.Dismiss();
                _layout?.Stop();
                EndFocus();
                now = PinnedBar.Read();
                now.Save(from.Id);
                PinnedBar.Of(to.Id); // complain now if it can't be used
                // Its buttons may point at icons that were redrawn while it wasn't in use.
                foreach (var g in to.Groups) Shortcuts.Publish(g, PinnedBar.PinsOf(to.Id));
                var next = PinnedBar.Of(to.Id);
                var folders = Shell.OpenFolders();

                moved = true;
                Use(to, from, to.Groups, old);
                Stacker.Refresh(); // before Explorer looks at the windows
                bool back = await System.Threading.Tasks.Task.Run(() => { next.Put(); return Shell.Restart(() => { try { next.Put(); } catch (Exception ex) when (IsProfileTrouble(ex)) { Log(ex); } }); }); // again, in case Explorer changed something on its way out

                // The switch has happened. What's left is tidying up, and no reason to undo it.
                foreach (var g in old.Where(g => Config.Find(g.Id) == null)) Try(() => Shortcuts.Unpublish(g));
                Shell.Reopen(folders);
                return back ? null : "The switch is done, but the taskbar hasn’t come back. Press Ctrl+Shift+Esc, choose File, Run new task, and type explorer.";
            }
            catch (Exception ex) when (IsProfileTrouble(ex))
            {
                Log(ex);
                var said = "The profile wasn’t switched. " + ex.Message;
                try
                {
                    if (moved) { Use(from, to, old, Config.Groups); Stacker.Refresh(); now.Put(); }
                }
                catch (Exception again) when (IsProfileTrouble(again)) { Log(again); said += "\n\nNot everything could be put back either: " + again.Message + "\n\nA copy of your taskbar is in " + PinnedBar.Folder(from.Id); }
                // Getting the new groups ready may have replaced icons that the old buttons use.
                foreach (var g in old) Try(() => Shortcuts.Publish(g));
                foreach (var g in (to.Groups ?? old).Where(g => Config.Find(g.Id) == null)) Try(() => Shortcuts.Unpublish(g));
                return said;
            }
            finally
            {
                Switching = false;
                if (_manager != null) { _manager.IsEnabled = true; _manager.Reload(); }
                _badges?.Refresh();
            }
        }

        /// <summary>The taskbar as it was before the last change made for a deleted group.</summary>
        internal const string LastBar = "000000000000";
        internal const string NotBack = "The taskbar hasn\u2019t come back. Press Ctrl+Shift+Esc, choose File, Run new task, and type explorer.";

        /// <summary>
        /// Puts a changed taskbar in place, which takes a restart of Explorer. If that can't be done, the old
        /// one is put back and the reason is thrown. False if it's done but the taskbar doesn't come back.
        /// </summary>
        internal async System.Threading.Tasks.Task<bool> PutBar(PinnedBar from, PinnedBar to)
        {
            if (Shell.Obstacle() is string why) throw new IOException(why);
            Switching = true;
            if (_manager != null) _manager.IsEnabled = false;
            try
            {
                _flyout?.Dismiss();
                from.Save(LastBar);
                var folders = Shell.OpenFolders();
                System.Threading.Tasks.Task<bool> Show(PinnedBar bar) => System.Threading.Tasks.Task.Run(() => { bar.Put(); return Shell.Restart(() => { try { bar.Put(); } catch (Exception ex) when (IsProfileTrouble(ex)) { Log(ex); } }); });
                bool back;
                try { back = await Show(to); }
                catch (Exception ex) when (IsProfileTrouble(ex)) { from.Put(); throw; }
                // Explorer throws out what it doesn't like without a word. Nobody should lose an icon that way.
                var dropped = back ? Pins.Dropped(from, to, PinnedBar.Read()) : new System.Collections.Generic.List<string>();
                if (dropped.Count > 0) back = await Show(from);
                Shell.Reopen(folders);
                if (dropped.Count > 0)
                {
                    Log(new IOException("Explorer dropped " + string.Join(", ", dropped)));
                    throw new IOException("Windows didn\u2019t accept the new icons, so your old taskbar was put back." + (back ? "" : " " + NotBack));
                }
                return back;
            }
            finally
            {
                Switching = false;
                if (_manager != null) _manager.IsEnabled = true;
                _badges?.Refresh();
            }
        }

        private void Use(Profile p, Profile instead, System.Collections.Generic.List<Group> groups, System.Collections.Generic.List<Group> others)
        {
            instead.Groups = others;
            p.Groups = null;
            Config.Groups = groups;
            Config.Profile = p.Id;
            SaveConfig();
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
                case "--group" when a.Length > 1 && Config.Groups.Count > 0 && Shortcuts.IsPinned(new Group { Id = a[1] }):
                    if (Confirm("This group was deleted, so its button doesn\u2019t open anything.\n\nRemove it? The taskbar disappears for a few seconds while Windows reloads it.")) TakeOff(a[1]);
                    return;
                default: ShowManager(group?.Id); return;
            }
        }

        /// <summary>Removes the button of a group that no longer exists.</summary>
        internal async void TakeOff(string id)
        {
            if (Switching) return;
            try { var c = Pins.Replace(new Group { Id = id }, false); await PutBar(c.Before, c.After); }
            catch (Exception ex) when (IsProfileTrouble(ex)) { Log(ex); Tell("The button is still there. " + ex.Message + "\n\nYou can also right-click it and choose Unpin from taskbar."); }
        }
        internal Action<string> Tell = text => MessageBox.Show(text, "TaskStack");
        internal Func<string, bool> Confirm = text => MessageBox.Show(text, "TaskStack", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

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
        private DropLine _line;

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
                _offer?.Close();
                _dragged = d.Button;
                _dragApp = _ontoApp = null; _onto = null;
                _label = new DragLabel { Glyph = null, Text = Hint(d) };
                _label.Show();
                _line = new DropLine();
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
            if (g == null && d.Onto != null && d.State == DragState.Moving) _line.At(d.Onto.Rect, true);
            else _line.At(g == null && d.State == DragState.Moving ? d.Line : null);
            if (d.State != DragState.Dropped) return;
            if (g == null && d.Onto == null) { EndDrag(0); return; }

            var app = _dragApp ?? Catalog.FromButton(d.Button, Stacker.OriginalAppId);
            if (g == null) { DropOnApp(app, _ontoApp, d); return; }
            if (app == null) _label.Text = "TaskStack can\u2019t tell which app that is. Right-click the group, choose Edit group, then Add apps.";
            else if (!AddTo(g, app)) _label.Text = app.Name + " is already in " + g.Name + ".";
            else
            {
                _label.Glyph = Icons.For(app, 48);
                _label.Text = "Added " + app.Name + " to " + g.Name + "." + (Catalog.Pinned().Any(app.SameAs) ? " You can unpin its own button now." : "");
            }
            EndDrag(app == null ? 6000 : 3000);
        }

        private static string Hint(TaskbarDrag d) => d.Sliding ? "Move here, or drop on a group or app" : d.Left ? "Drop on a group or another app" : "Drop on a group";

        private OfferWindow _offer;
        private DragLabel _note;

        private void DropOnApp(Member app, Member onto, TaskbarDrag d)
        {
            if (app == null || onto == null)
            {
                if (d.Move != null) { EndDrag(0); d.Move(); return; } // it can still be moved
                _label.Text = "TaskStack can\u2019t tell which app " + (app == null ? "you dragged" : "you dropped it on") + ". Open TaskStack and choose New group instead.";
                EndDrag(8000);
                return;
            }
            EndDrag(0);
            if (app.SameAs(onto)) { d.Move?.Invoke(); return; }
            if (Switching) return;
            var g = Group.Create(onto.Name + " and " + app.Name);
            g.Members.Add(onto);
            g.Members.Add(app);
            var profile = Config.Profiles.FirstOrDefault(p => p.Id == Config.Profile);
            _offer = new OfferWindow(g, profile?.Label, d.Onto, Shell.ByHand(), async () => await MakeGroup(g, d), d.Move);
            _offer.Closed += (s, e) => { if (_offer == s) _offer = null; };
            _offer.Show();
        }

        /// <summary>
        /// Makes a group of two apps and puts its button in place of theirs. It becomes part of the profile in
        /// use. If the taskbar can't be changed there's no group either, except where only the user can pin it.
        /// </summary>
        internal async System.Threading.Tasks.Task MakeGroup(Group g, TaskbarDrag d)
        {
            if (Switching) return;
            bool byHand = Shell.ByHand();
            Pins.Change pins = null;
            try
            {
                if (!byHand)
                {
                    if (Shell.Obstacle() is string why) throw new IOException(why);
                    Note("Making the group. The taskbar will be back in a few seconds.", null, d.At, 60000);
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); // let that be seen first
                    if (Switching) { _note?.Close(); return; }
                }
                for (int i = 0; i < g.Members.Count; i++) g.Members[i] = Catalog.Adopt(g.Members[i]);
                Config.Groups.Add(g);
                SaveConfig();
                Publish(g);
                Stacker.Refresh(); // before Explorer looks at the windows
                bool back = true;
                if (!byHand)
                {
                    pins = Pins.Gather(g, d.Onto, d.Button);
                    back = await PutBar(pins.Before, pins.After);
                    // Its profile's copy of the taskbar is saved when another one is chosen, but the group should be safe from now on.
                    if (Config.Profile != null) try { PinnedBar.Read().Save(Config.Profile); } catch (Exception ex) when (IsProfileTrouble(ex)) { Log(ex); }
                }
                _manager?.Updated(g);
                Note(!back ? NotBack : "Made the group \u201C" + g.Name + "\u201D." + (byHand ? " In the folder that opens, right-click its shortcut and choose Pin to taskbar." : " Click its button to open it, or right-click it to edit it."), Icons.ForGroup(g, 48), d.At, 8000);
                if (byHand) ShowShortcut(g);
            }
            catch (Exception ex) when (IsProfileTrouble(ex))
            {
                Log(ex);
                pins?.Forget();
                if (Config.Groups.Remove(g)) { SaveConfig(); Shortcuts.Unpublish(g); Stacker.Refresh(); }
                Note("The group wasn\u2019t made. " + ex.Message, null, d.At, 10000);
            }
        }

        /// <summary>Shows a message where the drag ended, in place of the one before it.</summary>
        private void Note(string text, System.Windows.Media.ImageSource glyph, Native.POINT at, int ms)
        {
            _note?.Close();
            var n = _note = new DragLabel { Glyph = glyph, Text = text };
            n.Closed += (s, e) => { if (_note == n) _note = null; };
            n.Show();
            n.MoveTo(at);
            n.CloseAfter(ms);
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
            _line?.Close();
            _label = null; _line = null; _dragged = null;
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
