using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskStack
{
    internal sealed class PickRow : INotifyPropertyChanged
    {
        public Member Member;
        public Action<PickRow> LoadIcon;
        private ImageSource _icon;
        private bool _asked, _chosen;

        public string Name => Member.Name;
        public string Note { get; set; }
        /// <summary>Loaded in the background the first time the row scrolls into view.</summary>
        public ImageSource Icon
        {
            get { if (!_asked) { _asked = true; LoadIcon?.Invoke(this); } return _icon; }
            set { _icon = value; Raise(nameof(Icon)); }
        }
        public bool Chosen { get => _chosen; set { if (_chosen == value) return; _chosen = value; Raise(nameof(Chosen)); } }
        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        public override string ToString() => Name;
    }

    internal partial class PickerWindow : Window
    {
        private readonly BlockingCollection<Action> _work = new BlockingCollection<Action>();
        private readonly Group _group;
        private readonly List<PickRow> _taskbar;
        private List<PickRow> _all; // null until the app list has loaded

        public List<Member> Picked { get; private set; }

        public PickerWindow(Group group, Func<IntPtr, string> originalAppId)
        {
            _group = group;
            InitializeComponent();
            Theme.Follow(this);

            // The shell's icon and app-list calls need a single-threaded COM thread.
            OnShellThread(() => { foreach (var job in _work.GetConsumingEnumerable()) job(); });
            Closed += (s, e) => _work.CompleteAdding();

            var pinned = Catalog.Pinned();
            var open = Catalog.Open(pinned, originalAppId);
            _taskbar = pinned.Concat(open.Where(o => !pinned.Contains(o)))
                .Where(NotInGroup)
                .Select(m => Row(m, open.Contains(m) ? "Open now" : null))
                .OrderBy(r => r.Note == null).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            OnShellThread(() =>
            {
                List<Member> apps;
                try { apps = Catalog.Installed(); }
                catch (System.Runtime.InteropServices.COMException ex) { App.Log(ex); apps = new List<Member>(); }
                Dispatcher.BeginInvoke((Action)(() => { _all = apps.Where(NotInGroup).Select(m => Row(m, null)).ToList(); Filter(); }));
            });

            Search.TextChanged += (s, e) => Filter();
            TabTaskbar.Checked += (s, e) => Filter();
            TabAll.Checked += (s, e) => Filter();
            Browse.Click += (s, e) => BrowseFile();
            Ok.Click += (s, e) => Finish(Chosen().Select(r => r.Member));
            Loaded += (s, e) => Search.Focus();
            Filter();
            Count();
        }

        private static void OnShellThread(ThreadStart act)
        {
            var t = new Thread(act) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private bool NotInGroup(Member m) => !_group.Members.Any(x => x.SameAs(m));

        private PickRow Row(Member m, string note)
        {
            var row = new PickRow { Member = m, Note = note, LoadIcon = LoadIcon };
            row.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(PickRow.Chosen)) Count(); };
            return row;
        }

        private void LoadIcon(PickRow r)
        {
            if (_work.IsAddingCompleted) return;
            _work.Add(() =>
            {
                var img = Icons.For(r.Member, 48);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() => r.Icon = img));
            });
        }

        private IEnumerable<PickRow> Chosen() => _taskbar.Concat(_all ?? Enumerable.Empty<PickRow>()).Where(r => r.Chosen);

        private void Count()
        {
            int n = Chosen().Count();
            Ok.IsEnabled = n > 0;
            Ok.Content = n < 2 ? "Add" : "Add " + n;
        }

        private void Filter()
        {
            var source = TabAll.IsChecked == true ? _all : _taskbar;
            var words = Search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var rows = source?.Where(r => words.All(w => r.Name.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToList();
            List.ItemsSource = rows;
            Message.Text = rows == null ? "Loading your apps…"
                : rows.Count > 0 ? ""
                : words.Length == 0 ? "Everything here is already in the group."
                : TabAll.IsChecked == true ? "No app matches. Use Browse for a file to add it directly."
                : "Nothing on your taskbar matches. Try All apps.";
        }

        private void BrowseFile()
        {
            var d = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose apps or files", Multiselect = true, DereferenceLinks = false,
                Filter = "Apps and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd|All files|*.*",
            };
            if (d.ShowDialog(this) != true) return;
            Finish(Chosen().Select(r => r.Member).Concat(d.FileNames.Select(Catalog.FromFile).Where(m => m != null)));
        }

        private void Finish(IEnumerable<Member> apps) { Picked = apps.ToList(); DialogResult = true; }
    }
}
