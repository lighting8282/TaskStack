using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskStack
{
    internal sealed class ProfileRow
    {
        public Profile Profile;
        public bool Used;
        public Action Renamed;
        public string Name { get => Profile.Name; set { Profile.Name = value; Renamed(); } }
        public string Summary { get; set; }
        public List<ImageSource> Icons { get; set; }
        public Visibility OtherShown => Used ? Visibility.Collapsed : Visibility.Visible;
        public Visibility UsedShown => Used ? Visibility.Visible : Visibility.Collapsed;
        public string SwitchLabel => "Switch to " + Profile.Label;
        public string DeleteLabel => "Delete " + Profile.Label;
        public override string ToString() => Profile.Label;
    }

    /// <summary>Whole taskbars to switch between.</summary>
    internal partial class ProfilesWindow : Window
    {
        private readonly App _app;

        public ProfilesWindow(App app)
        {
            _app = app;
            InitializeComponent();
            Theme.Follow(this);
            NewButton.Click += (s, e) => Make();
            List.AddHandler(Button.ClickEvent, new RoutedEventHandler(async (s, e) =>
            {
                if (!(e.OriginalSource is Button b) || !(b.DataContext is ProfileRow row)) return;
                if ((string)b.Tag == "switch") await Switch(row.Profile);
                else Delete(row.Profile, text => MessageBox.Show(this, text, "Delete profile", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK);
            }));
            // The switch carries on without this window, but closing it would leave nothing to say how it went.
            Closing += (s, e) => e.Cancel = _app.Switching;
            Refresh();
            if (app.Config.Profiles.Count == 0) Status.Text = "Your taskbar as it is now becomes the first profile. The new one starts as a copy of it, for you to change.";
        }

        private void Refresh()
        {
            List.ItemsSource = _app.Config.Profiles.Select(p =>
            {
                bool used = p.Id == _app.Config.Profile;
                var groups = (used ? _app.Config.Groups : p.Groups) ?? new List<Group>();
                return new ProfileRow
                {
                    Profile = p, Used = used, Renamed = _app.SaveConfig, Summary = Describe(p, used, groups),
                    Icons = groups.Take(6).Select(g => (ImageSource)TaskStack.Icons.ForGroup(g, 40)).ToList(),
                };
            }).ToList();
        }

        private static string Describe(Profile p, bool used, List<Group> groups)
        {
            var text = Times(groups.Count, "group", "groups");
            try { return text + ", " + Times((used ? PinnedBar.Read() : PinnedBar.Of(p.Id)).Count, "icon", "icons") + " on the taskbar"; }
            catch (Exception ex) when (App.IsProfileTrouble(ex)) { return text + ". " + ex.Message; }
        }

        private static string Times(int n, string one, string many) => n + " " + (n == 1 ? one : many);

        internal void Make()
        {
            try
            {
                var before = _app.Config.Profiles.FirstOrDefault(p => p.Id == _app.Config.Profile);
                var made = _app.NewProfile();
                before = before ?? _app.Config.Profiles[0];
                Refresh();
                Status.Text = "\u201C" + made.Label + "\u201D is in use now. Give it a name, then change the taskbar the way you want it: pin and unpin icons, and change or delete groups. Everything is kept when you switch. \u201C" + before.Label + "\u201D stays as it was.";
                // Ready to be named.
                List.UpdateLayout();
                var box = Find<TextBox>(List.ItemContainerGenerator.ContainerFromIndex(List.Items.Count - 1));
                box?.Focus(); box?.SelectAll();
            }
            catch (Exception ex) when (App.IsProfileTrouble(ex)) { App.Log(ex); Status.Text = "The profile wasn\u2019t made. " + ex.Message; }
        }

        internal async Task Switch(Profile p)
        {
            List.IsEnabled = NewButton.IsEnabled = false;
            Status.Text = "Switching to \u201C" + p.Label + "\u201D. The taskbar will be back in a few seconds.";
            string trouble;
            try { trouble = await _app.SwitchTo(p); }
            finally { List.IsEnabled = NewButton.IsEnabled = true; }
            Refresh();
            Status.Text = trouble ?? "\u201C" + p.Label + "\u201D is in use now.";
        }

        internal void Delete(Profile p, Func<string, bool> agree)
        {
            if (!agree("This deletes the profile \u201C" + p.Label + "\u201D with its groups and its choice of icons. It can\u2019t be undone.\n\nYour programs and the taskbar you\u2019re using now aren\u2019t affected.")) return;
            try { _app.DeleteProfile(p); Status.Text = "Deleted \u201C" + p.Label + "\u201D."; }
            catch (Exception ex) when (App.IsProfileTrouble(ex)) { App.Log(ex); Status.Text = "Some of the profile\u2019s files couldn\u2019t be deleted. " + ex.Message; }
            Refresh();
        }

        private static T Find<T>(DependencyObject o) where T : DependencyObject
        {
            if (o == null || o is T) return (T)o;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) if (Find<T>(VisualTreeHelper.GetChild(o, i)) is T t) return t;
            return null;
        }
    }
}
