using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TaskStack;

internal static partial class Tests
{
    /// <summary>Left presses on an app's taskbar button: clicks, rearranging, and pulling it off onto something.</summary>
    private static void Pulls()
    {
        Console.WriteLine("Pull an app off the taskbar with the left button");
        var screenBottom = new Native.RECT { Left = 0, Top = 500, Right = 1000, Bottom = 540 };
        TaskbarButton B(string id, string name, int x) => new TaskbarButton { AppId = id, Name = name, Rect = new Native.RECT { Left = x, Top = 500, Right = x + 48, Bottom = 540 }, Bar = screenBottom };
        Native.POINT P(int x, int y) => new Native.POINT { X = x, Y = y };

        // Which movement is it? Start in the middle of an icon at 100-148.
        var icon = B("a", "a", 100);
        LeftMove J(int x, int y) => TaskbarClicks.Judge(icon, P(124, 520), P(x, y));
        Check(J(124, 520) == LeftMove.Undecided && J(130, 516) == LeftMove.Undecided && J(116, 526) == LeftMove.Undecided, "a click with a shaky hand is neither");
        Check(J(136, 520) == LeftMove.Rearranging && J(100, 510) == LeftMove.Rearranging && J(300, 530) == LeftMove.Rearranging, "sideways is rearranging, either way");
        Check(J(300, 470) == LeftMove.Rearranging, "so is a fast swipe that drifts off the taskbar");
        Check(J(124, 505) == LeftMove.Undecided && J(124, 495) == LeftMove.Undecided && J(124, 489) == LeftMove.PulledOff, "straight up is a pull, once it's clearly off the taskbar");
        Check(J(133, 485) == LeftMove.PulledOff && J(138, 480) == LeftMove.PulledOff && J(110, 480) == LeftMove.PulledOff, "nearly straight up is a pull too");
        Check(J(136, 508) == LeftMove.Rearranging && J(150, 485) == LeftMove.Rearranging && J(90, 480) == LeftMove.Rearranging, "lifting an icon while sliding it still rearranges");
        // Whole movements, a few pixels at a time, from anywhere on the icon.
        LeftMove Go(int x0, int y0, double dx, double dy) { for (int i = 1; i < 60; i++) { var m = TaskbarClicks.Judge(icon, P(x0, y0), P(x0 + (int)(dx * i * 3), y0 + (int)(dy * i * 3))); if (m != LeftMove.Undecided) return m; } return LeftMove.Undecided; }
        var starts = new[] { P(103, 503), P(124, 520), P(145, 537), P(103, 537), P(145, 503) };
        var slants = new[] { 0, 10, 20, 30, 40, 50, 60 }.SelectMany(deg => new[] { 1, -1 }.Select(side => new { X = side * Math.Cos(deg * Math.PI / 180), Y = -Math.Sin(deg * Math.PI / 180) })).ToList();
        Check(starts.All(s => slants.All(d => Go(s.X, s.Y, d.X, d.Y) == LeftMove.Rearranging)), "sliding up to 60 degrees off level rearranges, wherever the icon was picked up");
        Check(starts.All(s => new[] { -0.2, -0.1, 0, 0.1, 0.2 }.All(x => Go(s.X, s.Y, x, -1) == LeftMove.PulledOff)), "and pulling within 10 degrees of straight up always picks it up");
        var left = new TaskbarButton { Rect = new Native.RECT { Top = 100, Right = 62, Bottom = 148 }, Bar = new Native.RECT { Right = 62, Bottom = 1000 } };
        Check(TaskbarClicks.Judge(left, P(30, 124), P(90, 124)) == LeftMove.PulledOff && TaskbarClicks.Judge(left, P(30, 124), P(32, 150)) == LeftMove.Rearranging, "it works the other way round on a taskbar at the side");
        var rows = new TaskbarButton { Rect = new Native.RECT { Left = 100, Top = 540, Right = 148, Bottom = 580 }, Bar = new Native.RECT { Top = 500, Right = 1000, Bottom = 580 } };
        Check(TaskbarClicks.Judge(rows, P(124, 560), P(124, 520)) == LeftMove.Rearranging, "moving to another row is rearranging");
        Check(Native.CanOpen((uint)System.Diagnostics.Process.GetCurrentProcess().Id) && !Native.CanOpen(4) && !Native.IsOutOfReach(IntPtr.Zero), "programs Windows keeps us away from are noticed");

        // The real app, with mouse messages posted to the cover.
        var self = typeof(Group).Assembly.Location; var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        var one = Group.Create("Games");
        var app1 = B(self, "x", 100); var g1 = B(one.AppId, "Games", 148); var app2 = B(notepad, "Notepad", 196); var odd = B("No.Such.App.Anywhere", "Mystery", 244);
        var bar = new List<TaskbarButton> { app1, g1, app2, odd };
        var app = new App(); var cfg = new Config { Groups = { one } };
        typeof(App).GetProperty("Config").SetValue(app, cfg);
        typeof(App).GetProperty("Stacker").SetValue(app, new Stacker(cfg));
        var shown = new List<string>(); app.Reveal = shown.Add;
        var clicks = app.WatchTaskbar(false);
        int menus = 0; bool esc = false; var clicked = new List<Native.POINT>(); var moved = new List<Native.POINT>();
        clicks.ReplayRight = p => menus++; clicks.ReplayLeft = clicked.Add; clicks.Replay = (a, b) => { moved.Add(a); moved.Add(b); };
        clicks.TargetAt = p => TaskbarClicks.FindTarget(bar, p, new[] { one.AppId });
        clicks.AppAt = p => TaskbarClicks.FindApp(bar, p);
        clicks.EscapeDown = () => esc;
        object Private(string f) => typeof(App).GetField(f, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
        DragLabel Label() => (DragLabel)Private("_label");
        // Events in the order they come; "kept" counts those the taskbar and other programs never saw.
        int kept = 0;
        void Mouse(uint msg, int x, int y) { var done = new System.Threading.ManualResetEvent(false); clicks.Post(() => { if (clicks.Mouse((int)msg, P(x, y))) kept++; done.Set(); }); done.WaitOne(); }
        void Press(TaskbarButton b, uint msg = 0x201) { var done = new System.Threading.ManualResetEvent(false); clicks.Post(() => { clicks.Hold(b, P(b.Rect.Left + 24, 520), msg == 0x204); done.Set(); }); done.WaitOne(); }
        const uint Move = 0x200, Up = 0x202, RightDown = 0x204, RightUp = 0x205;

        // Ordinary clicks.
        Press(app1); Pump(100);
        Check(clicked.Count == 0 && clicks.Holding, "a press is held while the button is down");
        Mouse(Up, 124, 520); Pump(100);
        Check(clicked.Count == 1 && clicked[0].X == 124 && clicked[0].Y == 520 && !clicks.Holding, "and the taskbar gets its click when it's let go");
        Press(app1); Mouse(Move, 128, 517); Mouse(Up, 128, 517); Press(app1); Mouse(Up, 124, 520); Press(app2); Mouse(Up, 220, 520); Pump(100);
        Check(clicked.Count == 4 && clicked[1].X == 128 && clicked[3].X == 220, "quick and shaky clicks all get through, once each");
        Press(app1); Mouse(Move, 124, 495); Mouse(Up, 124, 495); Pump(100);
        Check(clicked.Count == 5 && clicked[4].Y == 520 && Label() == null, "letting go just past the edge still clicks the icon");
        Check(moved.Count == 0 && menus == 0 && Label() == null && Private("_flyout") == null, "none of those did anything else");

        // Rearranging.
        Press(app1); Mouse(Move, 128, 520); Mouse(Move, 140, 522); Mouse(Move, 180, 522); Mouse(Up, 180, 522); Pump(200);
        Check(moved.Count == 2 && moved[0].X == 124 && moved[1].X == 140 && clicked.Count == 5 && Label() == null && !clicks.Holding, "dragging sideways goes to the taskbar, from where it started");

        // A quick flick: the button is let go before the taskbar has been given the drag.
        var order = new List<string>(); var replay = clicks.Replay; clicks.Replay = (f, t) => order.Add("drag"); clicks.ReplayUp = q => order.Add("up " + q.X);
        { var done = new System.Threading.ManualResetEvent(false); clicks.Post(() => { clicks.Hold(app1, P(124, 520), false); clicks.Mouse(0x200, P(160, 520)); clicks.Mouse(0x202, P(170, 520)); done.Set(); }); done.WaitOne(); Pump(100); }
        Check(order.SequenceEqual(new[] { "drag", "up 170" }) && !clicks.Holding, "a quick flick still reaches the taskbar in the right order"); clicks.Replay = replay;
        // A group's button: any real movement is the taskbar's.
        Press(g1); Mouse(Move, 174, 520); Mouse(Move, 172, 500); Mouse(Up, 172, 500); Pump(200);
        Check(moved.Count == 4 && Label() == null && Private("_flyout") == null, "a group can be moved but not pulled off");

        // Onto a group.
        Press(app1); Mouse(Move, 126, 500); Mouse(Move, 128, 460); Pump(500);
        Check(Label()?.IsVisible == true && Label().Text == "Drop on a group or another app" && !Label().IsActive, "pulling it up shows the label");
        Mouse(Move, 170, 520); Pump(200);
        Check(Label().Text == "Add to Games", "over a group it says which one");
        var l = Label(); Mouse(Up, 170, 520); Pump(500);
        Check(one.Members.Count == 1 && one.Members[0].Exe == self && l.Text.StartsWith("Added ") && cfg.Groups.Count == 1, "letting go adds it: " + l.Text);
        Check(clicked.Count == 5 && moved.Count == 4 && !clicks.Holding, "without clicking anything");

        // Called off.
        Press(app2); Mouse(Move, 220, 460); Mouse(Move, 400, 300); Mouse(Up, 400, 300); Pump(200);
        Check(Label() == null && one.Members.Count == 1 && clicked.Count == 5, "letting go elsewhere cancels");
        Press(app2); Mouse(Move, 220, 460); Mouse(Move, 220, 520); Pump(200);
        Check(Label().Text == "Drop on a group or another app", "its own icon isn't a place to drop it");
        Mouse(Up, 220, 520); Pump(200);
        Check(Label() == null && clicked.Count == 5 && cfg.Groups.Count == 1, "so putting it back does nothing");
        Press(app2); Mouse(Move, 220, 460); Mouse(Move, 170, 520); Pump(100); esc = true; Mouse(Move, 171, 520); Pump(100); esc = false;
        Check(Label() == null && clicks.Holding, "Esc cancels"); Mouse(Up, 171, 520); Pump(200);
        Check(one.Members.Count == 1 && clicked.Count == 5 && !clicks.Holding, "and nothing is added or clicked afterwards");
        Press(app2); Mouse(Move, 220, 460); Mouse(Move, 170, 520); Mouse(RightDown, 170, 520); Mouse(RightUp, 170, 520); Mouse(Up, 170, 520); Pump(200);
        Check(one.Members.Count == 1 && menus == 0 && Label() == null && !clicks.Holding, "so does pressing the right button");
        Press(app2); Mouse(Up, 220, 520); Pump(100);
        Check(clicked.Count == 6, "the next click works as usual");

        // Onto another app.
        app.ShowManager(null); Pump(300); var manager = (ManagerWindow)Private("_manager");
        Press(app2); Mouse(Move, 220, 460); Mouse(Move, 124, 520); Pump(400);
        var name = Catalog.FromButton(app1, Native.GetWindowAppId).Name; var other = Catalog.FromButton(app2, Native.GetWindowAppId).Name;
        Check(Label().Text == "Make a group with " + name, "over another app it offers a new group: " + Label().Text); Shot(Label(), "pull-offer.png");
        // As on Windows 11, where only the user can pin something.
        Shell.ByHand = () => true; OfferWindow.CalledOff = w => false; OfferWindow Offer() => (OfferWindow)Private("_offer");
        Mouse(Up, 124, 520); Pump(300); Check(Offer()?.IsVisible == true && !Offer().MoveButton.IsVisible && Offer().About.Text == "You can pin its button in the next step." && cfg.Groups.Count == 1, "letting go asks first; an icon that was pulled off isn't moved"); Shot(Offer(), "pull-ask.png");
        Offer().MakeButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); Pump(1200); l = (DragLabel)Private("_note");
        var made = cfg.Groups.LastOrDefault();
        Check(cfg.Groups.Count == 2 && made.Name == name + " and " + other && made.Members.Count == 2 && made.Members[0].Exe == self && made.Members[1].Exe == notepad && made.StackWindows, "saying yes makes a group of the two: " + made.Name);
        Check(l.Text.StartsWith("Made the group \u201C" + made.Name), "the label says what to do next"); Shot(l, "pull-made.png");
        Until(() => shown.Count > 0);
        Check(shown.Count == 1 && shown[0] == Shortcuts.ShortcutOf(made) && File.Exists(shown[0]), "its shortcut is shown, ready to pin");
        Check(Store.Load().Groups.Count == 2 && manager.GroupList.Items.Count == 2, "it's saved, and an open TaskStack window lists it");
        manager.Close();

        l = null; Press(odd); Mouse(Move, 268, 460); Mouse(Move, 220, 520); Pump(300); l = Label(); Mouse(Up, 220, 520); Pump(200);
        Check(cfg.Groups.Count == 2 && l.Text.StartsWith("TaskStack can\u2019t tell which app you dragged"), "an app it can't identify isn't grouped");
        Press(app2); Mouse(Move, 220, 460); Mouse(Move, 268, 520); Pump(300); l = Label();
        Check(l.Text == "Make a group with this app", "nor is anything grouped with one"); Mouse(Up, 268, 520); Pump(200);
        Check(cfg.Groups.Count == 2 && l.Text.StartsWith("TaskStack can\u2019t tell which app you dropped it on") && shown.Count == 1, "and it says so"); Shot(l, "pull-unknown.png");

        // The right button still only adds to groups.
        Press(app2, RightDown); Mouse(Move, 124, 520); Pump(300);
        Check(Label().Text == "Drop on a group", "a right-drag onto an app offers nothing");
        Mouse(RightUp, 124, 520); Pump(200);
        Check(cfg.Groups.Count == 2 && Label() == null, "so a sloppy right-click can't make a group");
        clicks.Dispose(); app.Stacker.Dispose();
    }
}
