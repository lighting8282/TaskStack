using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using TaskStack;

internal static partial class Tests
{
    /// <summary>Left clicks on a group's taskbar button. The hidden desktop has no taskbar, so buttons are made up.</summary>
    private static void Clicks()
    {
        Console.WriteLine("Left click on a group's button");
        TaskbarButton B(string id, int x) => new TaskbarButton { AppId = id, Rect = new Native.RECT { Left = x, Top = 500, Right = x + 48, Bottom = 540 } };
        Native.POINT P(int x, int y) => new Native.POINT { X = x, Y = y };

        Group New(string name, bool stack) { var g = Group.Create(name); g.StackWindows = stack; g.Members.Add(new Member { Name = "Notepad", Launch = @"C:\Windows\notepad.exe", Exe = @"C:\Windows\notepad.exe" }); return g; }
        Group one = New("One", true), two = New("Two", true);
        var bar = new List<TaskbarButton> { B("Other.App", 100), B(one.AppId, 148), B(two.AppId, 196), B(two.AppId, 244) };
        var ids = new[] { one.AppId, two.AppId };
        Check(TaskbarClicks.Find(bar, P(148, 520), ids)?.AppId == one.AppId && TaskbarClicks.Find(bar, P(195, 539), ids)?.AppId == one.AppId, "a click on a group's button is ours");
        Check(TaskbarClicks.Find(bar, P(147, 520), ids) == null && TaskbarClicks.Find(bar, P(170, 540), ids) == null && TaskbarClicks.Find(bar, P(900, 520), ids) == null, "clicks beside it aren't");
        Check(TaskbarClicks.Find(bar, P(200, 520), ids) == null, "uncombined buttons still pick their own window");
        Check(System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>() == 40 && System.Runtime.InteropServices.Marshal.SizeOf<Native.MSLLHOOKSTRUCT>() == 32, "mouse structures have Windows' sizes");

        // The real app and cover window, with mouse messages posted to it.
        var app = new App(); var cfg = new Config { Groups = { one, two, New("Loose", false) } };
        typeof(App).GetProperty("Config").SetValue(app, cfg);
        typeof(App).GetProperty("Stacker").SetValue(app, new Stacker(cfg));
        var clicks = app.WatchTaskbar(false);
        FlyoutWindow Panel() => (FlyoutWindow)typeof(App).GetField("_flyout", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
        HashSet<string> Watched() => (HashSet<string>)typeof(TaskbarClicks).GetField("_ids", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(clicks);
        IntPtr cover = IntPtr.Zero;
        void Mouse(uint msg, int x, int y) => Native.PostMessage(cover, msg, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xffff)));
        void Down(TaskbarButton b) { var done = new System.Threading.ManualResetEvent(false); clicks.Post(() => { cover = clicks.Press(b); done.Set(); }); done.WaitOne(); Mouse(0x201, 10, 10); }
        Check(Watched().SetEquals(ids), "only stacked groups are watched");

        Down(bar[1]); Pump(150);
        Check(clicks.Covering && Panel() == null, "nothing opens until the button is let go");
        Mouse(0x202, 11, 10); Pump(400);
        Check(Panel()?.Group == one && Panel().IsActive, "a click opens the group's panel, with the focus");
        Check(clicks.Covering, "the button stays covered so previews don't hide the panel");
        Mouse(0x201, 10, 10); Mouse(0x202, 10, 10); Pump(300);
        Check(Panel() == null && !clicks.Covering, "a second click closes it and uncovers the button");
        Down(bar[1]); Mouse(0x202, 10, 10); Pump(300);
        Check(Panel()?.Group == one, "an immediate third click opens it again");
        Down(bar[2]); Mouse(0x202, 10, 10); Pump(400);
        Check(Panel()?.Group == two && clicks.Covering, "clicking another group switches panels and keeps the new button covered");
        Panel().Dismiss(); Pump(150);
        Check(!clicks.Covering, "closing the panel uncovers the button");

        Native.POINT from = default(Native.POINT), to = default(Native.POINT); int drags = 0;
        clicks.Replay = (a, b) => { from = a; to = b; drags++; };
        Down(bar[1]); Mouse(0x200, 11, 11); Mouse(0x200, 40, 12); Mouse(0x202, 40, 12); Pump(300);
        Check(drags == 1 && from.X == 158 && from.Y == 510 && to.X == 188 && to.Y == 512, "dragging the button is handed back to the taskbar");
        Check(Panel() == null && !clicks.Covering, "and doesn't open the panel");

        one.StackWindows = false; app.SaveConfig();
        Check(Watched().SetEquals(new[] { two.AppId }), "turning stacking off stops watching that group");
        cfg.Groups.Remove(two); app.SaveConfig();
        Down(bar[2]); Mouse(0x202, 10, 10); Pump(300);
        Check(Panel() == null && !clicks.Covering, "a deleted group's leftover button does no harm");
        clicks.Dispose(); Check(Wait(() => !Native.IsWindow(cover)), "the cover goes when TaskStack quits");
        app.Stacker.Dispose();
    }

    /// <summary>Read-only: the real taskbars as TaskStack sees them. Run it on the normal desktop.</summary>
    private static int ReadTaskbar()
    {
        foreach (var h in Taskbar.Bars())
        {
            var sw = Stopwatch.StartNew(); var b = Taskbar.Buttons(h);
            Console.WriteLine($"taskbar with {b.Count} buttons in {sw.ElapsedMilliseconds} ms");
            if (b.Count > 0) Console.WriteLine($"  bar {b[0].Bar.Left},{b[0].Bar.Top} to {b[0].Bar.Right},{b[0].Bar.Bottom}; first button {b[0].Rect.Left},{b[0].Rect.Top} to {b[0].Rect.Right},{b[0].Rect.Bottom}");
            foreach (var x in b.Where(x => x.AppId.StartsWith(Group.AppIdPrefix))) Console.WriteLine($"  {x.AppId} at {x.Rect.Left},{x.Rect.Top} to {x.Rect.Right},{x.Rect.Bottom}");
        }
        var bar = Taskbar.Bars().FirstOrDefault();
        var apps = bar == IntPtr.Zero ? new List<TaskbarButton>() : Taskbar.Buttons(bar).Where(x => !x.AppId.StartsWith(Group.AppIdPrefix)).ToList();
        foreach (var x in apps)
        {
            var sw = Stopwatch.StartNew(); var m = Catalog.FromButton(x, Native.GetWindowAppId);
            Console.WriteLine($"  {(m == null ? "UNKNOWN" : "ok     ")} '{x.Name}' -> {m?.Name} ({sw.ElapsedMilliseconds} ms)");
        }
        return 0;
    }
}
