using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TaskStack;

internal static partial class Tests
{
    /// <summary>Dragging an app's taskbar button onto a group with the right mouse button.</summary>
    private static void Drags(HiddenDesktop desk)
    {
        Console.WriteLine("Right-drag an app onto a group");
        TaskbarButton B(string id, string name, int x) => new TaskbarButton { AppId = id, Name = name, Rect = new Native.RECT { Left = x, Top = 500, Right = x + 48, Bottom = 540 } };
        Native.POINT P(int x, int y) => new Native.POINT { X = x, Y = y };

        // Which app is it?
        var missed = new List<string>(); int usable = 0;
        foreach (var m in _pinned.Where(m => (m.AppId ?? m.Exe) != null && m.Exe?.Contains("*") != true))
        {
            usable++;
            var got = Catalog.FromButton(B(m.AppId ?? m.Exe, m.Name + " pinned", 0), Native.GetWindowAppId);
            if (got?.Name != m.Name) missed.Add(m.Name + " -> " + got?.Name);
        }
        Check(usable > 2 && missed.Count == 0, $"every pinned app is recognised from its button ({usable}) " + string.Join(", ", missed));
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        Check(string.Equals(Catalog.ExpandId(@"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\notepad.exe"), notepad, StringComparison.OrdinalIgnoreCase), "Windows' shortened paths are expanded");
        Check(Catalog.ExpandId("Microsoft.Windows.Explorer") == null && Catalog.ExpandId(@"C:\x\y.exe") == @"C:\x\y.exe", "other ids are left as they are");
        var self = typeof(Group).Assembly.Location;
        Check(Catalog.FromButton(B(self, "x", 0), Native.GetWindowAppId)?.Exe == self, "a program that's in no list is recognised by its path");
        Check(Catalog.FromButton(B("No.Such.App.Anywhere", "Mystery", 0), Native.GetWindowAppId) == null, "an unknown id gives nothing rather than a guess");

        // Two pins of one program with different options, as with a normal and a cheats build.
        void Pin(string name, string args)
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var s = sh.CreateShortcut(Path.Combine(Store.PinnedDir, name + ".lnk")); s.TargetPath = self; s.Arguments = args; s.Save();
        }
        Pin("Twin", ""); Pin("Twin (cheats)", "--cheats");
        Check(Catalog.FromButton(B(self, "Twin (cheats) pinned", 0), Native.GetWindowAppId)?.Name == "Twin (cheats)" && Catalog.FromButton(B(self, "Twin pinned", 0), Native.GetWindowAppId)?.Name == "Twin", "two pins of one program are told apart by name");

        // Where is the pointer?
        Group one = Group.Create("Games"), loose = Group.Create("Loose"); loose.StackWindows = false;
        var app1 = B(self, "Twin (cheats) pinned", 100); var g1 = B(one.AppId, "Games", 148); var g2 = B(loose.AppId, "Loose", 196); var odd = B("No.Such.App.Anywhere", "Mystery", 244);
        var bar = new List<TaskbarButton> { app1, g1, g2, odd };
        var all = new[] { one.AppId, loose.AppId };
        Check(TaskbarClicks.FindApp(bar, P(110, 510)) == app1 && TaskbarClicks.FindApp(bar, P(160, 510)) == null && TaskbarClicks.FindApp(bar, P(900, 510)) == null, "apps can be picked up; groups and empty space can't");
        Check(TaskbarClicks.FindTarget(bar, P(160, 510), all) == one.AppId && TaskbarClicks.FindTarget(bar, P(200, 510), all) == loose.AppId && TaskbarClicks.FindTarget(bar, P(110, 510), all) == null, "only groups accept a drop, stacked or not");

        // The real app, with mouse messages posted to the cover.
        var app = new App(); var cfg = new Config { Groups = { one, loose } };
        typeof(App).GetProperty("Config").SetValue(app, cfg);
        typeof(App).GetProperty("Stacker").SetValue(app, new Stacker(cfg));
        var clicks = app.WatchTaskbar(false);
        int menus = 0; bool esc = false;
        clicks.ReplayRight = p => menus++;
        clicks.TargetAt = p => TaskbarClicks.FindTarget(bar, p, all);
        clicks.EscapeDown = () => esc;
        DragLabel Label() => (DragLabel)typeof(App).GetField("_label", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
        // Events in the order they come; "kept" counts those the taskbar and other programs never saw.
        int kept = 0;
        void Mouse(uint msg, int x, int y) { var done = new System.Threading.ManualResetEvent(false); clicks.Post(() => { if (clicks.Mouse((int)msg, P(x, y))) kept++; done.Set(); }); done.WaitOne(); }
        void Press(TaskbarButton b) { var done = new System.Threading.ManualResetEvent(false); clicks.Post(() => { clicks.Hold(b, P(b.Rect.Left + 10, 510), true); done.Set(); }); done.WaitOne(); }

        Press(app1); Mouse(0x200, 120, 520); Mouse(0x200, 135, 515); Mouse(0x205, 135, 515); Pump(200);
        Check(menus == 1 && Label() == null && !clicks.Holding, "a shaky right-click still opens the usual menu");
        Press(app1); Mouse(0x205, 110, 510); Press(app1); Mouse(0x205, 110, 510); Pump(200);
        Check(menus == 3, "quick right-clicks all get through");

        Press(app1); Mouse(0x200, 130, 450); Pump(500);
        Check(Label()?.IsVisible == true && Label().Text == "Drop on a group" && !Label().IsActive, "dragging shows a label without taking the focus");
        Mouse(0x200, 165, 515); Pump(300);
        Check(Label().Text == "Add to Games", "over a group it says which one"); Shot(Label(), "drag-label.png");
        Mouse(0x200, 200, 515); Pump(100);
        Check(Label().Text == "Add to Loose", "and follows along to the next");
        var l = Label(); Mouse(0x200, 165, 515); Mouse(0x205, 165, 515); Pump(600);
        Check(one.Members.Count == 1 && one.Members[0].Name == "Twin (cheats)" && loose.Members.Count == 0, "letting go adds the app to that group");
        Check(l.Text == "Added Twin (cheats) to Games. You can unpin its own button now.", "the label says so: " + l.Text); Shot(l, "drag-added.png");
        Until(() => Shortcuts.ShortcutOf(one) != null);
        Check(Store.Load().Groups[0].Members.Count == 1 && one.Members[0].Launch.StartsWith(Store.Home) && Shortcuts.ShortcutOf(one) != null, "it's saved, with the group's own copy of the shortcut");
        Check(menus == 3 && !clicks.Holding, "no menu pops up after a drop");

        Press(app1); Mouse(0x200, 165, 515); Pump(300); l = Label(); Mouse(0x205, 165, 515); Pump(300);
        Check(one.Members.Count == 1 && l.Text == "Twin (cheats) is already in Games.", "dropping it again doesn't add it twice");
        Press(odd); Mouse(0x200, 165, 515); Pump(300); l = Label(); Mouse(0x205, 165, 515); Pump(300);
        Check(one.Members.Count == 1 && l.Text.StartsWith("TaskStack can\u2019t tell"), "an app it can't identify isn't added, and it says what to do"); Shot(l, "drag-unknown.png");

        Press(app1); Mouse(0x200, 200, 515); Pump(200); Mouse(0x200, 400, 300); Mouse(0x205, 400, 300); Pump(200);
        Check(loose.Members.Count == 0 && Label() == null, "letting go elsewhere cancels");
        Press(app1); Mouse(0x200, 200, 515); Pump(200); esc = true; Mouse(0x200, 201, 515); Pump(100); esc = false;
        Check(Label() == null && clicks.Holding, "Esc cancels, and the button is held until the mouse is let go");
        Mouse(0x200, 202, 515); Mouse(0x205, 202, 515); Pump(200);
        Check(loose.Members.Count == 0 && menus == 3 && Label() == null && !clicks.Holding, "after Esc nothing is added and no menu opens");
        Press(app1); Mouse(0x200, 200, 515); Mouse(0x201, 200, 515); Mouse(0x202, 200, 515); Mouse(0x205, 200, 515); Pump(200);
        Check(loose.Members.Count == 0 && Label() == null && !clicks.Holding, "so does pressing the left button");

        // An open manager window keeps up.
        app.ShowManager(loose.Id); Pump(300);
        var manager = (ManagerWindow)typeof(App).GetField("_manager", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
        Press(app1); Mouse(0x200, 200, 515); Mouse(0x205, 200, 515); Pump(500);
        Check(loose.Members.Count == 1 && manager.AppList.Items.Count == 1, "an open TaskStack window shows the new app straight away");
        manager.Close();

        var mon = new Native.RECT { Right = 1920, Bottom = 1080 };
        var low = DragLabel.Position(P(1900, 1060), mon, 200, 40, 36); var high = DragLabel.Position(P(5, 20), mon, 200, 40, 36);
        Check(low.X == 1720 && low.Y == 984 && high.X == 0 && high.Y == 56, "the label stays on the screen and clear of the taskbar");
        clicks.Dispose(); app.Stacker.Dispose();
    }
}
