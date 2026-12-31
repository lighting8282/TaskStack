using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace TaskStack
{
    internal sealed class BarRow { public string Name { get; set; } public string Time { get; set; } public string Tip { get; set; } public double Width { get; set; } public bool IsOther { get; set; } }
    internal sealed class PullRow { public string Text { get; set; } public string Times { get; set; } }

    /// <summary>Where the time went, and the switch that records it.</summary>
    internal partial class InsightsWindow : Window
    {
        private const double Longest = 218;
        private readonly App _app;
        private readonly DispatcherTimer _again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };

        public InsightsWindow(App app)
        {
            _app = app;
            InitializeComponent();
            Theme.Follow(this);
            Record.IsChecked = app.Config.Insights;
            Record.Checked += (s, e) => Switch(true);
            Record.Unchecked += (s, e) => Switch(false);
            foreach (var t in new[] { Today, Week, Month }) t.Checked += (s, e) => Refresh();
            Export.Click += (s, e) =>
            {
                var d = new Microsoft.Win32.SaveFileDialog { Title = "Export Work insights", FileName = "TaskStack insights " + DateTime.Now.ToString("yyyy-MM-dd") + ".csv", Filter = "CSV file|*.csv" };
                if (d.ShowDialog(this) == true) ExportTo(d.FileName);
            };
            Delete.Click += (s, e) => DeleteAll(text => MessageBox.Show(this, text, "Delete all recorded data", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK);
            _again.Tick += (s, e) => Refresh();
            _again.Start();
            Closed += (s, e) => _again.Stop();
            Refresh();
        }

        private void Switch(bool on) { _app.Config.Insights = on; _app.SaveConfig(); Refresh(); }

        private void Refresh()
        {
            var now = _app.Insights.Now();
            int days = Month.IsChecked == true ? 30 : Week.IsChecked == true ? 7 : 1;
            var first = now.LocalDateTime.Date.AddDays(1 - days);
            var from = new DateTimeOffset(first); // midnight here, whatever the clocks did since
            List<Stretch> all;
            try { all = InsightLog.Read(from); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Note("The recorded data couldn\u2019t be read. " + ex.Message); return; }
            if (_app.Insights.Current is Stretch s) all.Add(s);
            var sum = Summary.Of(all, from, now);
            bool any = sum.Total.TotalSeconds >= 1, ever = any || InsightLog.Any;
            Results.Visibility = ever || _app.Config.Insights ? Visibility.Visible : Visibility.Collapsed;
            DataButtons.Visibility = ever ? Visibility.Visible : Visibility.Collapsed;
            Nothing.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            Found.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            Nothing.Text = !_app.Config.Insights ? "Nothing was recorded in this time." : "Nothing recorded yet. Use your apps for a while, then look here again.";
            if (!any) return;

            Headline.Text = Summary.Text(sum.InGroups) + " in your groups";
            Sub.Text = "Out of " + Summary.Text(sum.Total) + " at this PC, with " + Times(sum.Switches, "switch", "switches") + " between groups and other apps.";
            var top = sum.Rows.Max(r => r.Time.TotalSeconds);
            Bars.ItemsSource = sum.Rows.Select(r => new BarRow
            {
                Name = r.Name, Time = Summary.Text(r.Time), IsOther = r.Id == null, Width = Math.Max(2, Longest * r.Time.TotalSeconds / top),
                Tip = r.Name + ": " + Math.Round(100 * r.Time.TotalSeconds / sum.Total.TotalSeconds) + "% of the time, in " + Times(r.Visits, "stretch", "stretches") + " of " + Summary.Text(TimeSpan.FromSeconds(r.Time.TotalSeconds / Math.Max(1, r.Visits))) + (r.Visits > 1 ? " on average" : ""),
            }).ToList();

            PullNote.Text = sum.Pulls.Count == 0 ? "None. That means no group you left and came back to within " + (int)Summary.Back.TotalMinutes + " minutes." : "Groups you left and came back to within " + (int)Summary.Back.TotalMinutes + " minutes.";
            PullList.ItemsSource = sum.Pulls.Take(5).Select(p => new PullRow { Text = "Left " + p.From + " for " + p.By, Times = Times(p.Times, "time", "times") }).ToList();

            var hour = TimeSpan.FromHours(1);
            bool enough = sum.Focused.Time >= hour && sum.Unfocused.Time >= hour;
            FocusResult.Text = enough
                ? "With Focus on, you left a group " + sum.Focused.PerHour.ToString("0.0") + " times an hour. Without it, " + sum.Unfocused.PerHour.ToString("0.0") + " times."
                : "This needs at least an hour in your groups with Focus on and an hour without. So far: " + Summary.Text(sum.Focused.Time) + " with, " + Summary.Text(sum.Unfocused.Time) + " without.";
            FocusNote.Visibility = enough ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string Times(int n, string one, string many) => n + " " + (n == 1 ? one : many);
        private void Note(string text) { DataNote.Text = text; DataNote.Visibility = Visibility.Visible; }

        internal void ExportTo(string file)
        {
            try { Note("Saved " + Times(InsightLog.Export(file), "row", "rows") + " to " + Path.GetFileName(file) + ". It holds the names of your groups and apps, so check it before you share it."); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Note("The file wasn\u2019t saved. " + ex.Message); }
        }

        internal void DeleteAll(Func<string, bool> agree)
        {
            if (!agree("This deletes everything Work insights has recorded. It can\u2019t be undone, and backups don\u2019t include it.\n\nYour groups aren\u2019t affected.")) return;
            try { _app.Insights.Clear(); Note("Deleted."); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Note("Not everything could be deleted. Close any program that has the files open, then try again. " + ex.Message); }
            Refresh();
        }
    }
}
