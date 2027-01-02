using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TaskStack;

internal static partial class Tests
{
    /// <summary>
    /// Draws the pictures for the README with the program's own windows, on the hidden desktop. The groups and
    /// numbers are made up. Not a test: run "TaskStack.Tests.exe folder pictures".
    /// </summary>
    private static void Pictures(HiddenDesktop desk)
    {
        var twin = Twin(); var third = Path.Combine(_out, "ThirdApp.exe"); File.Copy(Me, third, true);
        var all = Catalog.Installed();
        Member A(string name, string exe = null) { var m = all.FirstOrDefault(x => x.Name == name) ?? all.FirstOrDefault(x => x.Name.StartsWith(name + " ")); if (m == null) { Console.WriteLine("  not here: " + name); return null; } return new Member { Name = name, Launch = m.Launch, Args = m.Args, Exe = exe }; }
        Group G(string name, params Member[] m) { var g = Group.Create(name); g.Members.AddRange(m.Where(x => x != null)); return g; }
        Group close = G("Month-end close", A("Excel", twin), A("Calculator"), A("File Explorer"), A("Notepad", third)), report = G("Reporting", A("Word"), A("PowerPoint"), A("Snipping Tool")), web = G("Research", A("Microsoft Edge"), A("OneNote"), A("Paint"));
        FindWindow(desk.Start(twin, "--window Ledger")); FindWindow(desk.Start(third, "--window Notes"));
        var app = AppWith(close, report, web); WindowTools.Activate = h => { }; app.Focus.All = () => new List<IntPtr>();
        foreach (var g in app.Config.Groups) File.Copy(PublishFor(g), Path.Combine(Store.PinnedDir, g.Id + ".lnk"));

        var f = new FlyoutWindow(app, close); f.Show(); Pump(400); var panel = Sharp(f, "panel.png"); f.Dismiss();
        app.ShowManager(null); Pump(400); Sharp(app.Manager, "window.png"); app.Manager.Close();

        // Before and after: the same apps as taskbar buttons.
        var apps = app.Config.Groups.SelectMany(g => g.Members).ToList(); const int W = 840; double bar = 56;
        var white = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)); var grey = new SolidColorBrush(Color.FromRgb(0xC4, 0xCC, 0xD4)); var strip = new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x10));
        var v = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality); double total;
        using (var dc = v.RenderOpen())
        {
            void Say(string s, double x, double y, double size, Brush b, bool bold = false) => dc.DrawText(new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, 2), new Point(x, y));
            double pw = panel.PixelWidth / 2.0, ph = panel.PixelHeight / 2.0, y0 = 92, y1 = y0 + bar + 84 + ph + 10; total = y1 + bar + 28;
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x3A, 0x4A)), null, new Rect(0, 0, W, total));
            Say("Before: " + apps.Count + " buttons, in no particular order", 28, y0 - 50, 20, white, true); dc.DrawRectangle(strip, null, new Rect(0, y0, W, bar));
            var mixed = apps.Select((m, i) => (m, k: i * 7 % apps.Count)).OrderBy(x => x.k).Select(x => x.m).ToList();
            for (int i = 0; i < mixed.Count; i++) dc.DrawImage(Icons.For(mixed[i], 64), new Rect(28 + i * 58, y0 + 12, 32, 32));
            Say("After: one button per task", 28, y0 + bar + 34, 20, white, true); dc.DrawRectangle(strip, null, new Rect(0, y1, W, bar));
            dc.DrawImage(panel, new Rect(28, y1 - ph - 10, pw, ph));
            for (int i = 0; i < 3; i++) { double x = 36 + i * 74; dc.DrawImage(Icons.ForGroup(app.Config.Groups[i], 64), new Rect(x, y1 + 12, 32, 32)); if (i == 0) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, new Rect(x - 8, y1 + bar - 3, 48, 3)); }
            double tx = 28 + pw + 48; Say("Click a button to open its panel", tx, y1 - ph + 2, 18, white, true); Say("Switch to an app, open them all, or choose Focus", tx, y1 - ph + 32, 16, grey); Say("to minimize everything that isn\u2019t part of the task.", tx, y1 - ph + 54, 16, grey);
        }
        Save(v, W, total, "before-after.png");

        // Work insights, with made-up numbers and a line that says so in the picture itself.
        var rnd = new Random(11); var gs = app.Config.Groups; int[] mean = { 24, 14, 9 };
        for (int d = 0; d < 7; d++) { var at = new DateTimeOffset(DateTime.Today.AddDays(-d)).AddMinutes(1); if (d == 0) continue; at = at.AddHours(9); for (int k = 0; k < 26; k++) { int n = rnd.Next(4); var s = In(n == 3 ? null : gs[n].Id, n == 3 ? "" : gs[n].Members[0].Name); if (n < 3) s.Group = gs[n].Name; s.Start = at; at = at.AddMinutes(rnd.Next(2, n == 3 ? 7 : mean[n])); s.End = at; s.Ended = "switched"; InsightLog.Add(s); } }
        app.Config.Insights = true; var w = new InsightsWindow(app); w.Show(); w.Week.IsChecked = true; Pump(300); var shot = Sharp(w, "insights-raw.png"); w.Close();
        double iw = shot.PixelWidth / 2.0, ih = shot.PixelHeight / 2.0; v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x3A, 0x4A)), null, new Rect(0, 0, iw, ih + 36)); dc.DrawText(new FormattedText("Sample data, made up for this picture", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 14, white, 2), new Point(24, 8)); dc.DrawImage(shot, new Rect(0, 36, iw, ih)); }
        Save(v, iw, ih + 36, "insights.png");
        // Two profiles.
        app.Config.Insights = false; foreach (var pin in Directory.GetFiles(Store.PinnedDir)) File.Delete(pin); StandInShell(new List<string>()); PinnedBar Bar(int n) { var x = new PinnedBar { Order = PinnedBar.Items(RealBar("Favorites"), 1).Take(n).SelectMany(i => i).Concat(new byte[] { 0xFF }).ToArray(), Resolve = PinnedBar.Items(RealBar("FavoritesResolve"), 0).Take(n).SelectMany(i => i).ToArray() }; return x; }
        Bar(12).Put(); app.NewProfile(); app.Config.Profiles[0].Name = "Work"; app.Config.Profiles[1].Name = "Study"; app.Config.Groups.RemoveAt(0); Bar(9).Put(); var profilesWin = new ProfilesWindow(app); profilesWin.Show(); System.Windows.Input.Keyboard.ClearFocus(); Pump(300); Sharp(profilesWin, "profiles.png"); profilesWin.Close();
        foreach (var g in gs) Shortcuts.Unpublish(g); InsightLog.DeleteAll(); app.Focus.Dispose(); app.Stacker.Dispose();
        _passed++;
    }

    private static string PublishFor(Group g) { Shortcuts.Publish(g); return Shortcuts.ShortcutOf(g); }

    private static void Save(Visual v, double w, double h, string name) { var r = new RenderTargetBitmap((int)Math.Ceiling(w * 2), (int)Math.Ceiling(h * 2), 192, 192, PixelFormats.Pbgra32); r.Render(v); Png(r, name); }

    /// <summary>A window at twice its size, for screens with fine pixels.</summary>
    private static BitmapSource Sharp(Window w, string name)
    {
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Ideal); w.UpdateLayout(); Pump(100);
        var c = (FrameworkElement)w.Content; var r = new RenderTargetBitmap((int)Math.Ceiling(c.ActualWidth * 2), (int)Math.Ceiling(c.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32); r.Render(c); Png(r, name); return r;
    }
}
