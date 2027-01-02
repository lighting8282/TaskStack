using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using TaskStack;

internal static partial class Tests
{
    private static void Focusing(HiddenDesktop desk)
    {
        Console.WriteLine("Focus");
        var twin = Twin(); string third = Path.Combine(_out, "ThirdApp.exe"), fourth = Path.Combine(_out, "FourthApp.exe"); File.Copy(Me, third, true); File.Copy(Me, fourth, true);
        Group work = Group.Create("Work"), chat = Group.Create("Chat");
        work.Members.Add(new Member { Name = "Editor", Launch = twin, Exe = twin }); chat.Members.Add(new Member { Name = "Talk", Launch = third, Exe = third });
        IntPtr W(string exe, string title) => FindWindow(desk.Start(exe, "--window " + title));
        IntPtr ed1 = W(twin, "Ed1"), ed2 = W(twin, "Ed2"), talk = W(third, "Talk"), big = W(fourth, "Big"), plain = W(fourth, "Plain"), small = W(fourth, "Small");
        Native.ShowWindowAsync(big, 3); Native.ShowWindowAsync(small, 6); Wait(() => Native.IsZoomed(big) && Native.IsIconic(small));
        var app = AppWith(work, chat); var went = new List<IntPtr>(); WindowTools.Activate = went.Add; app.ShowManager(null); Pump(300);
        var ours = new System.Windows.Interop.WindowInteropHelper(app.Manager).Handle;
        bool Down(params IntPtr[] w) => w.All(Native.IsIconic); bool Up(params IntPtr[] w) => w.All(h => !Native.IsIconic(h));
        string Order() => string.Join(",", WindowTools.TaskbarWindows().Where(h => h == talk || h == big || h == plain).Select(h => h == talk ? "talk" : h == big ? "big" : "plain"));
        // Known order, front to back: plain, talk, big.
        foreach (var h in new[] { big, talk, plain }) Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x13); Pump(200); var before = Order();

        var f = new FlyoutWindow(app, work); f.Show(); Pump(300);
        Check(f.FocusButton.IsVisible && !f.FocusBar.IsVisible, "the panel offers Focus"); Shot(f, "panel-focus-off.png"); Click(f.FocusButton);
        Check(Until(() => Down(talk, big, plain)) && Up(ed1, ed2), "everything outside the group is minimized, the group stays");
        Check(went.Count == 1 && (went[0] == ed1 || went[0] == ed2) && Up(ours), "the group comes to the front; TaskStack's own window is left alone");
        Check(app.Focus.Hidden == 3, "the one the user had minimized isn't counted");
        f = new FlyoutWindow(app, work); f.Show(); Pump(300); Check(f.FocusBar.IsVisible && !f.FocusButton.IsVisible && f.FocusText.Text == "Focus is on. 3 windows are minimized.", "the panel says so: " + f.FocusText.Text); Shot(f, "panel-focus-on.png");
        var late = W(fourth, "Late"); Pump(200); Check(Up(late), "a window opened meanwhile is left alone");
        Click(f.EndFocus); Check(Until(() => Up(talk, big, plain)) && Down(small), "End focus brings back exactly those");
        Check(Until(() => Native.IsZoomed(big)) && !Native.IsZoomed(plain), "a maximized one is maximized again"); Until(() => Order() == before); Check(before.Split(',').Length == 3 && Order() == before, "in the order they were (" + before + " / " + Order() + ")");
        Check(app.Focus.Group == null && app.Focus.Hidden == 0, "and nothing is remembered");
        // A window that comes back may push itself to the front. The group's window must get it back; a click on anything else must not be undone.
        var inFront = WindowTools.InFront; app.Focus.Start(work); Until(() => Down(talk, big, plain)); went.Clear(); app.EndFocus(); var first = went.Single(); WindowTools.InFront = () => went.Count < 2 ? talk : first; Until(() => went.Count > 1); Pump(400);
        Check((first == ed1 || first == ed2) && went.Count == 2 && went[1] == first, "a window that pushes itself to the front is put back behind the group's, once");
        app.Focus.Start(work); Until(() => Down(talk, big, plain)); went.Clear(); WindowTools.InFront = () => small; app.EndFocus(); Pump(500); Check(went.Count == 1, "a window that Focus never minimized may stay in front"); WindowTools.InFront = inFront; Until(() => Up(talk, big, plain)); went.Clear();
        WindowTools.Close(late); Wait(() => !Native.IsWindow(late));

        app.Run(new[] { "--focus", work.Id }); Check(Until(() => Down(talk, big, plain)), "the right-click menu does the same");
        Native.ShowWindowAsync(plain, 9); Until(() => Up(plain)); Pump(200); Native.ShowWindowAsync(plain, 6); Until(() => Down(plain)); Check(app.Focus.Hidden == 2, "a window the user brought back is theirs again (" + app.Focus.Hidden + ")");
        app.ToggleFocus(chat); Check(Until(() => Up(talk) && Down(ed1, ed2, big)), "moving Focus to another group swaps them"); Check(app.Focus.IsOn(chat) && app.Focus.Hidden == 3, "with only that group left");
        WindowTools.Close(ed2); Wait(() => !Native.IsWindow(ed2)); app.Config.Groups.Remove(chat); app.SaveConfig(); Check(Until(() => Up(ed1, big)) && Down(plain, small) && app.Focus.Group == null, "deleting the group ends it, also if a window has been closed");
        app.Config.Groups.Add(chat); app.ToggleFocus(chat); Until(() => Down(ed1, big)); app.Focus.Dispose(); Check(Until(() => Up(ed1, big)), "and so does quitting TaskStack");
        var empty = Group.Create("Empty"); empty.Members.Add(new Member { Name = "N", Launch = @"C:\no.exe", Exe = @"C:\no.exe" }); app.Config.Groups.Add(empty);
        app.ToggleFocus(empty); Pump(300); Check(Up(ed1, big, talk) && app.Flyout != null && !app.Flyout.FocusButton.IsVisible, "with nothing open it shows the panel and hides nothing"); app.Flyout?.Dismiss();
        app.Manager.Close(); app.Stacker.Dispose();
    }

    private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.FromHours(-5));
    private static Stretch In(string g, string app = "x", string focus = null) => new Stretch { GroupId = g, Group = g ?? Stretch.Other, App = g == null ? "" : app, FocusId = focus, Focus = focus ?? "" };

    private static void Tracking()
    {
        Console.WriteLine("Turning what's in front into stretches");
        var done = new List<Stretch>(); Tracker t = null; DateTimeOffset now = T0;
        void New() { done.Clear(); t = new Tracker(done.Add); now = T0; }
        // Looks once a second for a while. "idle" starts counting from the last look with input.
        DateTimeOffset active = T0;
        void Go(int seconds, Func<Stretch> what, bool input = true) { for (int i = 0; i < seconds; i++) { if (input) active = now; t.Look(now, what(), active); now = now.AddSeconds(1); } }
        string Got() => string.Join(" ", done.Select(s => (s.GroupId ?? "other") + (s.App == "x" || s.App == "" ? "" : "/" + s.App) + ":" + s.Seconds + ":" + s.Ended));

        New(); Go(100, () => In("A")); Go(50, () => In("B")); t.Stop("stopped", now);
        Check(Got() == "A:100:switched B:50:stopped", "a switch ends one stretch and starts the next at the same moment: " + Got());
        New(); Go(100, () => In("A")); Go(1, () => In("B")); Go(100, () => In("A")); t.Stop("stopped", now); Check(Got() == "A:201:stopped", "passing a window for a second isn't a switch");
        New(); Go(100, () => In("A")); Go(1, () => In("C")); Go(50, () => In("B")); t.Stop("stopped", now); Check(Got() == "A:101:switched B:50:stopped", "nor on the way to another one");
        New(); Go(100, () => In("A")); Go(10, () => null); Go(50, () => In("B")); t.Stop("stopped", now); Check(Got() == "A:110:switched B:50:stopped", "the taskbar belongs to what came before");
        New(); Go(100, () => In("A")); Go(60, () => null); Go(50, () => In("B")); t.Stop("stopped", now); Check(Got() == "A:100:switched other:60:switched B:50:stopped", "but not for long");
        New(); Go(100, () => In("A")); Go(50, () => In("A", "y")); Go(50, () => In("A", "y", "A")); t.Stop("stopped", now); Check(Got() == "A:100:switched A/y:50:focus A/y:50:stopped", "apps in a group and Focus are told apart");
        New(); Go(100, () => In("A")); Go(400, () => In("A"), false); Go(50, () => In("A")); t.Stop("stopped", now); Check(Got() == "A:99:away A:50:stopped", "without input the stretch ends when the user last did something: " + Got());
        New(); Go(100, () => In("A")); Go(200, () => In("A"), false); Go(50, () => In("A")); t.Stop("stopped", now); Check(Got() == "A:350:stopped", "a short pause is part of it");
        New(); Go(100, () => In("A")); now = now.AddHours(8); Go(50, () => In("A")); t.Stop("stopped", now); Check(Got() == "A:99:away A:50:stopped", "sleep isn't counted");
        New(); Go(100, () => In("A")); now = now.AddHours(-1); Go(50, () => In("A")); t.Stop("stopped", now); Check(done.All(s => s.Seconds >= 0 && s.Seconds <= 100), "a clock set back does no harm: " + Got());

        // Any day at all: no second may be lost or counted twice.
        var rnd = new Random(7); int bad = 0;
        for (int day = 0; day < 200; day++)
        {
            New(); int inUse = 0; var ids = new[] { "A", "B", "C", null };
            for (int k = 0; k < 60; k++) { var id = ids[rnd.Next(4)]; bool shell = k > 0 && rnd.Next(6) == 0; int n = rnd.Next(4) == 0 ? rnd.Next(1, 4) : rnd.Next(3, 240); Go(n, () => shell ? null : In(id)); inUse += n; }
            t.Stop("stopped", now);
            bool joined = done.Zip(done.Skip(1), (a, b) => a.End == b.Start && !a.SameAs(b)).All(x => x);
            if (!joined || done.Sum(s => s.Seconds) != inUse) bad++;
        }
        Check(bad == 0, "200 random days add up to the second, without gaps or overlaps" + (bad > 0 ? ": " + bad + " don't" : ""));
    }

    private static Stretch Row(double fromMinute, double minutes, string g, string ended = "switched", string focus = null) { var s = In(g, "x", focus); s.Start = T0.AddMinutes(fromMinute); s.End = s.Start.AddMinutes(minutes); s.Ended = ended; return s; }

    private static void Recording()
    {
        Console.WriteLine("The recorded files");
        var odd = In("a1", "Say \"hi\", you"); odd.Group = "Z\u00FCrich, Q1"; odd.Start = T0; odd.End = T0.AddSeconds(61.7); odd.Ended = "switched"; odd.FocusId = "a1"; odd.Focus = odd.Group;
        var back = InsightLog.Parse(InsightLog.Line(odd));
        Check(back.Start == odd.Start && back.Start.Offset == odd.Start.Offset && back.Seconds == 61 && back.SameAs(odd) && back.Group == odd.Group && back.Focus == odd.Focus && back.Ended == "switched", "a row reads back the same, with commas, quotes and accents");
        Check(new[] { "", InsightLog.Header, "a,b,c", "2026-13-01 00:00:00,,+00:00,5,,,,,,", "2026-01-01 00:00:00,,+99:00,5,,,,,," }.All(l => InsightLog.Parse(l) == null), "damaged rows are skipped");
        Check(!Directory.Exists(InsightLog.Folder), "nothing exists before anything is recorded");
        InsightLog.Add(odd); InsightLog.Add(Row(60 * 24 * 40, 5, "b2"));
        string March = Path.Combine(InsightLog.Folder, "activity-2026-03.csv"), April = Path.Combine(InsightLog.Folder, "activity-2026-04.csv");
        Check(File.ReadAllLines(March).Length == 2 && File.ReadAllLines(April).Length == 2 && File.ReadAllLines(March)[0] == InsightLog.Header, "one file a month, with headings");
        using (File.Open(March, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) InsightLog.Add(Row(10, 5, "b2"));
        Check(File.ReadAllLines(March).Length == 2 && File.ReadAllText(Path.Combine(InsightLog.Folder, "now.csv")).Contains("b2"), "while Excel has the file open, rows wait"); InsightLog.Save(null);
        Check(File.ReadAllLines(March).Length == 3 && !File.Exists(Path.Combine(InsightLog.Folder, "now.csv")), "and are added afterwards");
        InsightLog.Save(Row(20, 7, "a1", "")); InsightLog.Recover(); InsightLog.Recover();
        Check(File.ReadAllLines(March).Length == 4 && File.ReadAllLines(March)[3].EndsWith(",stopped"), "after a crash the stretch under way is still there, once");
        Check(InsightLog.Read(T0.AddDays(-1)).Count == 4 && InsightLog.Read(T0.AddDays(35)).Count == 1 && InsightLog.Read(T0.AddMinutes(12)).Count == 3, "reading starts where it's asked to");
        var csv = Path.Combine(_out, "export.csv"); Check(InsightLog.Export(csv) == 4 && File.ReadAllLines(csv).Length == 5 && File.ReadAllBytes(csv)[0] == 0xEF, "export puts all of it in one file");
        var own = Path.Combine(InsightLog.Folder, "my analysis.csv"); File.WriteAllText(own, "mine"); InsightLog.DeleteAll(); Check(Directory.GetFiles(InsightLog.Folder).SequenceEqual(new[] { own }), "deleting removes only what was recorded"); File.Delete(own); Directory.Delete(InsightLog.Folder);
    }

    private static void AddingUp()
    {
        Console.WriteLine("What it adds up to");
        // A 30, B 2, A 20, other 1, B 1, A 10 | away | B 30, A 5 (12 minutes elsewhere is too long to be an interruption) other 12, A 3
        var day = new[] { Row(0, 30, "A"), Row(30, 2, "B"), Row(32, 20, "A"), Row(52, 1, null), Row(53, 1, "B"), Row(54, 10, "A", "away"), Row(100, 30, "B"), Row(130, 5, "A"), Row(135, 12, null), Row(147, 3, "A", "stopped") };
        var s = Summary.Of(day, T0, T0.AddDays(1));
        string Rows() => string.Join(" ", s.Rows.Select(r => (r.Id ?? "other") + ":" + r.Time.TotalMinutes + ":" + r.Visits));
        Check(Rows() == "A:68:5 B:33:3 other:13:2", "time and number of stretches: " + Rows()); Check(s.Total.TotalMinutes == 114 && s.InGroups.TotalMinutes == 101 && s.Switches == 8, "totals and switches: " + s.Switches);
        var pulls = string.Join(" ", s.Pulls.Select(p => p.From + ">" + p.By + ":" + p.Times)); Check(pulls == "A>B:1 A>Other apps:1", "interruptions count the group first left for: " + pulls);
        Check(Summary.Of(day.Reverse(), T0, T0.AddDays(1)).Switches == 8, "the order of the rows doesn't matter");
        s = Summary.Of(day, T0.AddMinutes(20), T0.AddMinutes(50)); Check(s.Total.TotalMinutes == 30 && s.Rows[0].Time.TotalMinutes == 28, "a stretch that crosses the edge is cut there");
        var apps = Row(10, 5, "A"); apps.App = "y"; s = Summary.Of(new[] { Row(0, 10, "A"), apps, Row(15, 5, "A", "focus"), Row(20, 5, "A", "stopped", "A") }, T0, T0.AddDays(1)); Check(s.Rows.Single().Visits == 1 && s.Switches == 0 && s.Focused.Left == 0, "changing apps inside a group or turning Focus on isn't leaving it");
        s = Summary.Of(new[] { Row(0, 60, "A", "switched", "A"), Row(60, 5, "B", "switched", "A"), Row(65, 60, "A", "away", "A"), Row(200, 30, "A"), Row(230, 30, "B"), Row(260, 60, "A"), Row(320, 1, null, "stopped") }, T0, T0.AddDays(1));
        Check(s.Focused.Time.TotalHours == 2 && s.Focused.Left == 1 && s.Focused.PerHour == 0.5 && s.Unfocused.Time.TotalHours == 2 && s.Unfocused.Left == 3 && s.Unfocused.PerHour == 1.5, "leaving per hour, with Focus and without");
        s = Summary.Of(new Stretch[0], T0, T0.AddDays(1)); Check(s.Rows.Count == 0 && s.Total == TimeSpan.Zero, "an empty day is fine");
        Check(new[] { 20.0, 60, 3599, 3600, 9000 }.Select(x => Summary.Text(TimeSpan.FromSeconds(x))).SequenceEqual(new[] { "under a minute", "1 min", "59 min", "1 h", "2 h 30 min" }), "how times are written");
    }

    private static void InsightScreen(HiddenDesktop desk)
    {
        Console.WriteLine("Work insights in the program");
        var old = Store.Read(new MemoryStream(Encoding.UTF8.GetBytes("{\"Groups\":[]}"))); Check(!old.Insights && !new Config().Insights, "off unless it's switched on, also after an update");
        var twin = Twin(); var third = Path.Combine(_out, "ThirdApp.exe"); File.Copy(Me, third, true); Group g = Group.Create("Reports"), both = Group.Create("Also");
        g.Members.Add(new Member { Name = "Editor", Launch = twin, Exe = twin }); both.Members.Add(new Member { Name = "Editor", Launch = twin, Exe = twin });
        IntPtr ed = FindWindow(desk.Start(twin, "--window SecretTitle")), other = FindWindow(desk.Start(third, "--window HiddenName"));
        var app = AppWith(both, g); var ins = app.Insights; var now = DateTimeOffset.Now.Date.AddHours(9); var clock = new DateTimeOffset(now); IntPtr front = ed;
        ins.Now = () => clock; ins.Front = () => front; ins.Idle = () => TimeSpan.Zero; ins.ScreenKeptOn = () => false;
        void Run(int seconds, IntPtr h) { front = h; for (int i = 0; i < seconds; i++) { ins.Look(); clock = clock.AddSeconds(1); } }
        app.ApplySettings(); Check(!ins.On && !Directory.Exists(InsightLog.Folder), "while it's off nothing is noted");
        Check(ins.What(ed).App == "Editor" && ins.What(other).GroupId == null && ins.What(other).App == "" && ins.What(IntPtr.Zero) == null, "windows are recognised; others stay unnamed");
        var sw = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 300; i++) ins.What(ed); Check(sw.ElapsedMilliseconds < 1500, "a look takes " + (sw.ElapsedMilliseconds / 300.0).ToString("0.00") + " ms, once a second");
        app.ShowManager(null); Pump(200); Check(ins.What(new System.Windows.Interop.WindowInteropHelper(app.Manager).Handle) == null, "TaskStack's own window isn't an app"); Shot(app.Manager, "manager-insights.png");
        WindowTools.Activate = h => { }; app.Focus.All = () => new List<IntPtr> { ed }; app.Focus.Start(g); Check(ins.What(ed).GroupId == g.Id && ins.What(ed).FocusId == g.Id, "an app in two groups counts for the one in Focus"); app.Focus.End(); Check(ins.What(ed).GroupId == both.Id, "otherwise for the first"); app.Config.Groups.Remove(both);

        var w = new InsightsWindow(app); w.Show(); Pump(200); Check(w.Record.IsChecked == false && !w.Results.IsVisible, "the window starts with just the switch"); Shot(w, "insights-off.png");
        var flip = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(w.Record); front = IntPtr.Zero; flip.Toggle(); Check(ins.On && Store.Load().Insights, "switching it on is saved and starts recording");
        Run(1800, ed); Run(120, other); Run(600, ed); var left = clock; ins.Idle = () => clock - left; Run(400, ed);
        Check(ins.Current == null, "stepping away ends the stretch"); ins.ScreenKeptOn = () => true; Run(10, ed); Check(ins.Current != null, "but not while a video or game keeps the screen on"); ins.Idle = () => TimeSpan.FromHours(3); Run(400, ed); Check(ins.Current == null, "for two hours at most"); ins.Idle = () => TimeSpan.Zero; ins.ScreenKeptOn = () => false;
        w.Close(); w = new InsightsWindow(app); w.Show(); Pump(200); var bars = w.Bars.Items.Cast<BarRow>().ToList();
        Check(bars.Count == 2 && bars[0].Name == "Reports" && bars[1].IsOther && w.PullList.Items.Count == 1, "it shows the time in each: " + string.Join(", ", bars.Select(b => b.Name + " " + b.Time)) + "; " + w.Sub.Text);
        var file = Directory.GetFiles(InsightLog.Folder, "activity-*.csv").Single(); var text = File.ReadAllText(file); Check(text.Contains("Editor") && !text.Contains("SecretTitle") && !text.Contains("HiddenName") && !text.Contains("ThirdApp"), "no titles, and no names of apps outside the groups");
        w.ExportTo(Path.Combine(_out, "from-window.csv")); Check(File.Exists(Path.Combine(_out, "from-window.csv")) && w.DataNote.Text.StartsWith("Saved "), "export: " + w.DataNote.Text);
        w.DeleteAll(x => false); Check(File.Exists(file), "deleting asks first"); w.DeleteAll(x => true); Check(!File.Exists(file) && ins.On && w.DataNote.Text == "Deleted.", "then removes everything and keeps recording"); w.Close();

        // A made-up month, to look at.
        ins.On = false; app.Config.Insights = false; var rnd = new Random(3); string[] names = { "Month-end close", "Research", "Chat and email", "Reports with quite a long name" };
        for (int d = 0; d < 20; d++) { var at = new DateTimeOffset(DateTime.Today.AddDays(-d)).AddMinutes(d == 0 ? 0 : 540); for (int k = 0; k < 40; k++) { int n = rnd.Next(5); var s = In(n == 4 ? null : "id" + n); if (n < 4) { s.Group = names[n]; if (d % 2 == 0) s.FocusId = s.GroupId; } s.Start = at; at = at.AddMinutes(rnd.Next(1, n == 0 ? 30 : n == 2 ? 4 : 12) * (d == 0 ? 0.02 : 1)); s.End = at; s.Ended = "switched"; InsightLog.Add(s); } }
        ins.Now = () => DateTimeOffset.Now; w = new InsightsWindow(app); w.Show(); w.Month.IsChecked = true; Pump(200); Check(w.Bars.Items.Count == 5 && w.FocusNote.IsVisible, "a month shows every group and compares Focus: " + w.FocusResult.Text); Shot(w, "insights.png"); Theme.Apply(w, true); Pump(50); Shot(w, "insights-light.png");
        w.Close(); app.Manager.Close(); InsightLog.DeleteAll(); app.Focus.Dispose(); app.Stacker.Dispose();
    }
}
