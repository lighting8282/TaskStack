using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TaskStack
{
    /// <summary>What can be switched off, backups and updates.</summary>
    internal partial class SettingsWindow : Window
    {
        private readonly App _app;

        public SettingsWindow(App app)
        {
            _app = app;
            InitializeComponent();
            Theme.Follow(this);
            var c = app.Config;
            Hotkeys.IsChecked = !c.NoHotkeys; Gestures.IsChecked = !c.NoGestures; BadgeSwitch.IsChecked = !c.NoBadges; UpdateSwitch.IsChecked = !c.NoUpdateCheck;
            OnFlip(Hotkeys, on => c.NoHotkeys = !on);
            OnFlip(Gestures, on => c.NoGestures = !on);
            OnFlip(BadgeSwitch, on => c.NoBadges = !on);
            OnFlip(UpdateSwitch, on => c.NoUpdateCheck = !on);
            Save.Click += (s, e) => SaveBackup();
            Restore.Click += (s, e) => RestoreBackup();
            CheckNow.Click += async (s, e) =>
            {
                CheckNow.IsEnabled = false; VersionNote.Text = "Checking\u2026";
                try { await _app.LookForUpdate(); ShowVersion("This is the newest version, " + Updates.Current + "."); }
                catch (Exception ex) when (App.IsUpdateTrouble(ex)) { VersionNote.Text = "Couldn\u2019t reach GitHub. Check your connection and try again."; }
                CheckNow.IsEnabled = true;
            };
            ShowKeys();
            ShowVersion("Version " + Updates.Current + ".");
        }

        private void OnFlip(CheckBox box, Action<bool> set)
        {
            void Set(bool on) { set(on); _app.SaveConfig(); _app.Manager?.ShowKeys(); ShowKeys(); }
            box.Checked += (s, e) => Set(true);
            box.Unchecked += (s, e) => Set(false);
        }

        private void ShowKeys()
        {
            var groups = _app.Config.Groups.Take(9).ToList();
            var taken = _app.Config.NoHotkeys ? new string[0] : groups.Select((g, i) => _app.KeyOf(g) == null ? Signals.NameOf(i) : null).Where(k => k != null).ToArray();
            HotkeysNote.Text = Signals.NameOf(0) + " opens the first group, " + Signals.NameOf(1) + " the second, and so on. Then type a letter to jump to an app."
                + (taken.Length > 0 ? " Not available: " + string.Join(", ", taken) + ", which another program uses." : "");
        }

        private void ShowVersion(string newest) => VersionNote.Text = _app.Update != null ? "Version " + _app.Update.Version + " is available. Choose Update in the TaskStack window." : newest;

        private void Note(string text) { BackupNote.Text = text; BackupNote.Visibility = Visibility.Visible; }

        private void SaveBackup()
        {
            var d = new Microsoft.Win32.SaveFileDialog { Title = "Save a backup", FileName = "TaskStack groups " + DateTime.Now.ToString("yyyy-MM-dd") + ".zip", Filter = "TaskStack backup|*.zip" };
            if (d.ShowDialog(this) == true) SaveTo(d.FileName);
        }

        internal void SaveTo(string file)
        {
            try
            {
                Backup.Write(_app.Config, file);
                Note("Saved " + Count(_app.Config.Groups.Count) + " to " + Path.GetFileName(file) + ".");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Note("The backup wasn\u2019t saved. " + ex.Message); }
        }

        private void RestoreBackup()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Restore a backup", Filter = "TaskStack backup|*.zip", InitialDirectory = Backup.Folder };
            if (d.ShowDialog(this) == true) RestoreFrom(d.FileName, text => MessageBox.Show(this, text, "Restore a backup", MessageBoxButton.OKCancel) == MessageBoxResult.OK);
        }

        internal void RestoreFrom(string file, Func<string, bool> agree)
        {
            try
            {
                var b = Backup.Read(file);
                int back = b.Config.Groups.Count(g => _app.Config.Find(g.Id) != null), added = b.Config.Groups.Count - back;
                var what = (back > 0 ? Count(back) + (back == 1 ? " goes" : " go") + " back to how " + (back == 1 ? "it was" : "they were") + " in the backup. " : "")
                    + (added > 0 ? Count(added) + (added == 1 ? " is" : " are") + " added. " : "");
                if (b.Config.Groups.Count == 0) { Note("There are no groups in that backup."); return; }
                if (!agree(what + "Your other groups stay as they are.\n\nOnly restore a backup you made or trust: its groups can start any program.")) return;
                var done = _app.Restore(b);
                var unpinned = done.Count(g => !Shortcuts.IsPinned(g));
                Note("Restored " + Count(done.Count) + "." + (unpinned > 0 ? " To put " + (unpinned == 1 ? "one that isn\u2019t" : "those that aren\u2019t") + " on the taskbar there, choose Show shortcut in the group." : ""));
                _app.Manager?.ShowKeys(); ShowKeys();
            }
            catch (InvalidDataException ex) { Note("That file isn\u2019t a TaskStack backup, or it\u2019s damaged. " + ex.Message); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Note("The backup couldn\u2019t be restored. " + ex.Message); }
        }

        private static string Count(int n) => n == 1 ? "1 group" : n + " groups";
    }
}
