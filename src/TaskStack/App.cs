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
            _clicks.Watch(Config.Groups);
            return _clicks;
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
