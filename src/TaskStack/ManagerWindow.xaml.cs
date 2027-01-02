using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskStack
{
    internal sealed class GroupRow : INotifyPropertyChanged
    {
        public Group Group;
        public string Name => string.IsNullOrWhiteSpace(Group.Name) ? "Unnamed group" : Group.Name;
        /// <summary>Its keyboard shortcut, or null.</summary>
        public string Key;
        public string Summary => (Group.Members.Count == 1 ? "1 app" : Group.Members.Count + " apps") + (Key != null ? " \u00B7 " + Key : "");
        public ImageSource Icon => Icons.ForGroup(Group, 64);
        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        public override string ToString() => Name; // read by screen readers
    }

    internal sealed class AppRow
    {
        public Member Member;
        public string Name => Member.Name;
        public ImageSource Icon { get; set; }
        public string Problem { get; set; }
        public bool Missing { get; set; }
        /// <summary>Where a missing program seems to be now.</summary>
        public string Found { get; set; }
        public Visibility LocateShown => Missing ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FoundShown => Found != null ? Visibility.Visible : Visibility.Collapsed;
        public string LocateLabel => "Locate " + Name;
        public string UseLabel => "Use the new location for " + Name;
        public string RemoveLabel => "Remove " + Name;
        public string UpLabel => "Move " + Name + " up";
        public string DownLabel => "Move " + Name + " down";
        public override string ToString() => Name;
    }

    internal partial class ManagerWindow : Window
    {
        private readonly App _app;
        private readonly ObservableCollection<GroupRow> _groups;
        private readonly DispatcherTimer _publish, _pinCheck, _undoTimer;
        private readonly HashSet<Group> _dirty = new HashSet<Group>();
        private Group _deleted;
        private Pins.Change _made; // what deleting it did to the taskbar
        private int _deletedAt;
        private bool _loading;

        private Group Current => (GroupList.SelectedItem as GroupRow)?.Group;

        public ManagerWindow(App app)
        {
            _app = app;
            InitializeComponent();
            Theme.Follow(this);
            _groups = new ObservableCollection<GroupRow>(app.Config.Groups.Select(Row));
            GroupList.ItemsSource = _groups;

            _publish = Timer(500, Flush);
            _undoTimer = Timer(10000, () => { UndoBar.Visibility = Visibility.Collapsed; _deleted = null; });
            _pinCheck = Timer(1500, ShowPinState);
            _pinCheck.Tick += (s, e) => _pinCheck.Start();
            IsVisibleChanged += (s, e) => { if (IsVisible) _pinCheck.Start(); else _pinCheck.Stop(); };

            GroupList.SelectionChanged += (s, e) => ShowGroup();
            NewButton.Click += (s, e) => NewGroup();
            EmptyNew.Click += (s, e) => NewGroup();
            AddButton.Click += (s, e) => AddApps();
            DeleteButton.Click += async (s, e) =>
            {
                if (!Shortcuts.IsPinned(Current)) { await DeleteGroup(null); return; }
                var ask = new DeleteWindow(Current) { Owner = this };
                if (ask.ShowDialog() == true) await DeleteGroup(ask.Split);
            };
            UndoButton.Click += async (s, e) => await UndoDelete();
            PinButton.Click += (s, e) => ShowShortcut();
            IconButton.Click += (s, e) => ChooseIcon();
            ResetIcon.Click += (s, e) => { Current.CustomIcon = null; Changed(); ShowGroup(); };
            NameBox.TextChanged += (s, e) => { if (_loading || Current == null) return; Current.Name = NameBox.Text.Trim(); Changed(); ShowPinState(); };
            // Checked/Unchecked rather than Click: screen readers and voice control flip a switch without clicking it.
            OnFlip(StackSwitch, on => { if (_loading) return; Current.StackWindows = on; ShowStackNote(); Changed(); });
            AutoStart.IsChecked = AutoStartEntry.Enabled;
            OnFlip(AutoStart, on => AutoStartEntry.Enabled = on);
            SettingsButton.Click += (s, e) => new SettingsWindow(app) { Owner = this }.ShowDialog();
            ProfilesButton.Click += (s, e) => new ProfilesWindow(app) { Owner = this }.ShowDialog();
            InsightsButton.Click += (s, e) => new InsightsWindow(app) { Owner = this }.ShowDialog();
            SaveLayout.Click += (s, e) => KeepLayout();
            ForgetLayout.Click += (s, e) => { Layout.Forget(Current); _app.SaveConfig(); ShowLayout(); };
            UpdateButton.Click += async (s, e) => await InstallUpdate();
            AppList.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnAppButton));
            AppList.PreviewKeyDown += OnAppKey;
            DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && Current != null ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
            Drop += (s, e) => { if (Current != null && e.Data.GetData(DataFormats.FileDrop) is string[] files) Add(files.Select(Catalog.FromFile).Where(m => m != null)); };
            app.Stacker.BlockedChanged += ShowApps;
            Closed += (s, e) => { app.Stacker.BlockedChanged -= ShowApps; Flush(); _pinCheck.Stop(); };

            Activated += (s, e) => Recheck();

            if (_groups.Count > 0) GroupList.SelectedIndex = 0;
            ShowGroup();
            ShowUpdate();
        }

        private GroupRow Row(Group g) => new GroupRow { Group = g, Key = _app.KeyOf(g) };

        /// <summary>The order of the groups or the choice of shortcuts changed.</summary>
        public void ShowKeys()
        {
            foreach (var r in _groups) { var key = _app.KeyOf(r.Group); if (key != r.Key) { r.Key = key; r.Refresh(); } }
        }

        /// <summary>Shows all groups anew, after a backup was restored or the profile changed.</summary>
        public void Reload()
        {
            var at = Current?.Id;
            _undoTimer.Stop(); _deleted = null; UndoBar.Visibility = Visibility.Collapsed; // it belonged to the old list
            _groups.Clear();
            foreach (var g in _app.Config.Groups) _groups.Add(Row(g));
            GroupList.SelectedItem = _groups.FirstOrDefault(r => r.Group.Id == at) ?? _groups.FirstOrDefault();
            ShowGroup();
        }

        public void ShowUpdate()
        {
            UpdateBar.Visibility = _app.Update != null ? Visibility.Visible : Visibility.Collapsed;
            if (_app.Update == null) return;
            UpdateText.Text = "TaskStack " + _app.Update.Version + " is available";
            UpdateButton.IsEnabled = true;
        }

        private async System.Threading.Tasks.Task InstallUpdate()
        {
            UpdateButton.IsEnabled = false;
            UpdateText.Text = "Downloading\u2026";
            Flush();
            try { await _app.InstallUpdate(); UpdateText.Text = "Installing\u2026"; }
            catch (Exception ex) when (App.IsUpdateTrouble(ex) || ex is Win32Exception)
            {
                UpdateText.Text = "The update didn\u2019t work. " + ex.Message;
                UpdateButton.IsEnabled = true;
            }
        }

        // ---- window layout ----

        private void ShowLayout()
        {
            bool has = Layout.Has(Current);
            LayoutPanel.Visibility = Current.Members.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ForgetLayout.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            LayoutNote.Text = has ? "Open all puts the windows back where you saved them." : "Arrange the open windows, then save. Open all will put them back there.";
        }

        private void KeepLayout()
        {
            int n = Layout.Save(Current, _app.Stacker.WindowsOf);
            if (n > 0) _app.SaveConfig();
            ShowLayout();
            LayoutNote.Text = n == 0 ? "None of these apps is open. Open them, put the windows where you want them, then save."
                : "Saved " + (n == 1 ? "1 window" : n + " windows") + ". Open all puts " + (n == 1 ? "it" : "them") + " back there.";
        }

        private static void OnFlip(CheckBox box, Action<bool> act)
        {
            box.Checked += (s, e) => act(true);
            box.Unchecked += (s, e) => act(false);
        }

        private DispatcherTimer Timer(int ms, Action act)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); act(); };
            return t;
        }

        public void Select(string id)
        {
            var row = _groups.FirstOrDefault(r => r.Group.Id == id);
            if (row != null) GroupList.SelectedItem = row;
        }

        // ---- showing things ----

        private void ShowGroup()
        {
            var g = Current;
            EmptyPane.Visibility = _groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EditPane.Visibility = g != null ? Visibility.Visible : Visibility.Collapsed;
            if (g == null) return;
            _loading = true;
            if (NameBox.Text.Trim() != g.Name) NameBox.Text = g.Name;
            StackSwitch.IsChecked = g.StackWindows;
            _loading = false;
            ShowStackNote();
            ShowIcon();
            ShowApps();
            ShowPinState();
            ShowLayout();
        }

        private void ShowStackNote() => StackNote.Text = Current.StackWindows
            ? "Click the button to open an app or switch to one that\u2019s open. Point at it to see the open windows."
            : "Click the button to pick an app. Open windows keep their own taskbar buttons.";

        private void ShowIcon()
        {
            Strip.Background = new SolidColorBrush(Theme.TaskbarLight ? Color.FromRgb(0xE6, 0xE6, 0xE6) : Color.FromRgb(0x10, 0x10, 0x10));
            PreviewIcon.Source = Icons.ForGroup(Current, 24 * (int)Math.Ceiling(VisualTreeHelper.GetDpi(this).DpiScaleX));
            ResetIcon.Visibility = Current.CustomIcon != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowApps()
        {
            var g = Current;
            if (g == null) return;
            var selected = AppList.SelectedIndex;
            AppList.ItemsSource = g.Members.Select(m => Broken(m) ?? new AppRow
            {
                Member = m,
                Icon = Icons.For(m, 48),
                Problem = g.StackWindows && m.Exe != null && _app.Stacker.Blocked.Any(x => Matcher.PathMatches(m.Exe, x))
                    ? "Runs as administrator, so Windows won't let its windows be stacked." : null,
            }).ToList();
            AppList.SelectedIndex = Math.Min(selected, g.Members.Count - 1);
            NoApps.Visibility = g.Members.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static AppRow Broken(Member m)
        {
            var path = Repair.MissingPath(m);
            if (path == null) return null;
            var found = Repair.Suggest(m);
            var show = found != null && found.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcuts.Read(found)?.Target ?? found : found;
            return new AppRow
            {
                Member = m, Icon = Icons.For(m, 48), Missing = true, Found = found,
                Problem = found != null ? "This has moved. It looks like it\u2019s now at " + show
                    : path.StartsWith("shell:") ? "This app isn\u2019t installed any more. Remove it, or locate its replacement."
                    : "Nothing at " + path + " any more. Locate it, or remove it from the group.",
            };
        }

        /// <summary>Looks again for moved programs, for example after an update finished in another window.</summary>
        public void Recheck()
        {
            if (AppList.ItemsSource is List<AppRow> rows && rows.Any(r => r.Missing != Repair.IsMissing(r.Member))) ShowApps();
        }

        private void ShowPinState()
        {
            if (Current == null) return;
            PinSteps.Text = "Choose Show shortcut. In the folder that opens, right-click \u201C" + System.IO.Path.GetFileNameWithoutExtension(Shortcuts.PathFor(Current))
                + "\u201D and choose Pin to taskbar. Pinning this window\u2019s own button only pins TaskStack, not the group.";
            PinPanel.Visibility = Current.Members.Count == 0 || Shortcuts.IsPinned(Current) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- changing things ----

        /// <summary>Saves now; rebuilds the icon, shortcut and stacking once the edits settle.</summary>
        private void Changed()
        {
            _dirty.Add(Current);
            _app.SaveConfig();
            (GroupList.SelectedItem as GroupRow)?.Refresh();
            _publish.Stop();
            _publish.Start();
        }

        internal void Flush()
        {
            _publish.Stop();
            foreach (var g in _dirty.ToList()) if (_app.Config.Groups.Contains(g)) _app.Publish(g);
            if (_dirty.Count > 0) _app.Stacker.Refresh();
            _dirty.Clear();
        }

        private void NewGroup()
        {
            var picked = Pick(new Group());
            if (picked == null) return;
            int n = 1;
            while (_groups.Any(r => r.Group.Name == "Group " + n)) n++;
            var g = Group.Create("Group " + n);
            _app.Config.Groups.Add(g);
            _app.ApplySettings(); // gives it its keyboard shortcut
            var row = Row(g);
            _groups.Add(row);
            GroupList.SelectedItem = row;
            Add(picked);
            NameBox.Focus();
            NameBox.SelectAll();
        }

        private void AddApps()
        {
            var picked = Pick(Current);
            if (picked != null) Add(picked);
        }

        private List<Member> Pick(Group g)
        {
            var w = new PickerWindow(g, _app.Stacker.OriginalAppId) { Owner = this };
            return w.ShowDialog() == true ? w.Picked : null;
        }

        private void Add(IEnumerable<Member> apps)
        {
            foreach (var m in apps)
                if (!Current.Members.Any(x => x.SameAs(m))) Current.Members.Add(Catalog.Adopt(m));
            MembersChanged();
        }

        /// <summary>A group was changed or added from outside this window.</summary>
        public void Updated(Group g)
        {
            var row = _groups.FirstOrDefault(r => r.Group == g);
            if (row == null) _groups.Add(Row(g)); else row.Refresh();
            if (Current == null) GroupList.SelectedIndex = _groups.Count - 1;
            if (Current == g) { ShowIcon(); ShowApps(); ShowPinState(); ShowLayout(); }
        }

        private void MembersChanged() { Changed(); ShowIcon(); ShowApps(); ShowPinState(); ShowLayout(); }

        private void OnAppButton(object s, RoutedEventArgs e)
        {
            if (!(e.OriginalSource is Button b) || !(b.DataContext is AppRow row)) return;
            int i = Current.Members.IndexOf(row.Member);
            switch ((string)b.Tag)
            {
                case "remove": Remove(i); break;
                case "use": Repoint(row.Member, row.Found); break;
                case "locate": Locate(row.Member); break;
                default: Move(i, (string)b.Tag == "up" ? -1 : 1); break;
            }
        }

        private void Locate(Member m)
        {
            var d = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Where is " + m.Name + " now?", DereferenceLinks = false,
                Filter = "Apps and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd|All files|*.*",
            };
            // Start in the nearest folder that still exists.
            var dir = m.Exe != null && !m.Exe.Contains("*") ? System.IO.Path.GetDirectoryName(m.Exe) : null;
            while (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir)) dir = System.IO.Path.GetDirectoryName(dir);
            if (!string.IsNullOrEmpty(dir)) d.InitialDirectory = dir;
            if (d.ShowDialog(this) == true) Repoint(m, d.FileName);
        }

        private void Repoint(Member m, string file)
        {
            Repair.Repoint(m, file);
            MembersChanged();
            FocusRow(Current.Members.IndexOf(m));
        }

        private void OnAppKey(object s, KeyEventArgs e)
        {
            int i = AppList.SelectedIndex;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (i < 0 || !(e.OriginalSource is ListBoxItem)) return;
            if (key == Key.Delete) Remove(i);
            else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Up) Move(i, -1);
            else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Down) Move(i, 1);
            else return;
            e.Handled = true;
        }

        private void Remove(int i)
        {
            if (i < 0) return;
            Current.Members.RemoveAt(i);
            MembersChanged();
            FocusRow(Math.Min(i, Current.Members.Count - 1));
        }

        private void Move(int i, int by)
        {
            int to = i + by;
            if (i < 0 || to < 0 || to >= Current.Members.Count) return;
            var m = Current.Members[i];
            Current.Members.RemoveAt(i);
            Current.Members.Insert(to, m);
            MembersChanged();
            FocusRow(to);
        }

        private void FocusRow(int i)
        {
            if (i < 0) return;
            AppList.SelectedIndex = i;
            AppList.UpdateLayout();
            (AppList.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem)?.Focus();
        }

        /// <param name="split">Whether its apps get their own taskbar buttons again. Null if it isn't on the taskbar.</param>
        internal async System.Threading.Tasks.Task DeleteGroup(bool? split)
        {
            var g = Current;
            if (g == null || _app.Switching) return;
            Flush();
            int at = GroupList.SelectedIndex, place = _app.Config.Groups.IndexOf(g);
            Pins.Change made = null;
            bool back = true;
            if (split != null)
                try
                {
                    made = Pins.Replace(g, split.Value);
                    if (made.Failed.Count > 0 && made.Failed.Count == g.Members.Count) throw new System.IO.IOException("None of its apps can be put on the taskbar. To delete it anyway, choose Leave no icons.");
                    _app.Config.Groups.Remove(g);
                    _app.Stacker.Refresh(); // before Explorer looks at the windows, so they get their own buttons
                    Say("Changing the taskbar. It\u2019ll be back in a few seconds.", false);
                    back = await _app.PutBar(made.Before, made.After);
                }
                catch (Exception ex) when (App.IsProfileTrouble(ex))
                {
                    App.Log(ex);
                    made?.Forget();
                    if (!_app.Config.Groups.Contains(g)) { _app.Config.Groups.Insert(place, g); _app.Stacker.Refresh(); }
                    Say("The group wasn\u2019t deleted. " + ex.Message, false);
                    return;
                }
            _app.Config.Groups.Remove(g);
            _app.SaveConfig();
            Shortcuts.Unpublish(g);
            _app.Stacker.Refresh();
            _deleted = g; _deletedAt = at; _made = made;
            _groups.RemoveAt(at);
            GroupList.SelectedIndex = Math.Min(at, _groups.Count - 1);
            ShowGroup();
            ShowKeys();
            Say(!back ? App.NotBack : made?.Failed.Count > 0 ? "Deleted. These can\u2019t be put on the taskbar: " + string.Join(", ", made.Failed) : "Deleted " + g.Name, true);
        }

        private void Say(string text, bool undo)
        {
            UndoText.Text = text;
            UndoButton.Visibility = undo ? Visibility.Visible : Visibility.Collapsed;
            UndoBar.Visibility = Visibility.Visible;
            _undoTimer.Stop();
            _undoTimer.Start();
        }

        internal async System.Threading.Tasks.Task UndoDelete()
        {
            var g = _deleted;
            if (g == null || _app.Switching) return;
            _undoTimer.Stop();
            _deleted = null;
            UndoBar.Visibility = Visibility.Collapsed;
            int at = Math.Min(_deletedAt, _groups.Count);
            _app.Config.Groups.Insert(at, g);
            _groups.Insert(at, Row(g));
            GroupList.SelectedIndex = at;
            Changed();
            Flush(); // its picture has to be there before its button is
            if (_made != null)
                try
                {
                    var now = PinnedBar.Read();
                    if (!_made.StillFits(now)) throw new System.IO.IOException("Your taskbar has changed since.");
                    Say("Changing the taskbar. It\u2019ll be back in a few seconds.", false);
                    if (await _app.PutBar(now, _made.Before)) UndoBar.Visibility = Visibility.Collapsed; else Say(App.NotBack, false);
                }
                catch (Exception ex) when (App.IsProfileTrouble(ex)) { App.Log(ex); Say("The group is back, but not its button. " + ex.Message + " Choose Show shortcut to pin it again.", false); }
            ShowPinState();
            ShowKeys();
        }

        private void ShowShortcut()
        {
            Flush();
            _app.ShowShortcut(Current);
        }

        private void ChooseIcon()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose an icon for " + Current.Name, Filter = "Pictures|*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            if (d.ShowDialog(this) != true) return;
            if (Icons.LoadPicture(d.FileName, 256) == null)
            {
                MessageBox.Show(this, "That file couldn't be opened as a picture. Try a .png or .ico file.", "TaskStack");
                return;
            }
            // Keep our own copy, so moving the original doesn't lose the icon.
            var copy = System.IO.Path.Combine(Store.Dir("Icons"), "custom-" + Current.Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + System.IO.Path.GetExtension(d.FileName));
            System.IO.File.Copy(d.FileName, copy);
            Current.CustomIcon = copy;
            Changed();
            ShowIcon();
        }
    }
}
