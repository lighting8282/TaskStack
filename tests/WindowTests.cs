using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using TaskStack;

internal static partial class Tests
{
    [StructLayout(LayoutKind.Sequential)] private struct FLASHWINFO { public uint Size; public IntPtr Window; public uint Flags, Count, Timeout; }
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(IntPtr h, string s);

    /// <summary>Saved window layouts, with real windows on the hidden desktop's screens.</summary>
    private static void Layouts(HiddenDesktop desk)
    {
        Console.WriteLine("Window layouts");
        // Not this program itself: the TaskStack window would count as one of its own.
        var twin = Twin(); var third = Path.Combine(_out, "ThirdApp.exe"); File.Copy(Me, third, true); var g = Group.Create("Layout");
        Member a = new Member { Name = "A", Launch = third, Args = "--window Late", Exe = third }, b = new Member { Name = "B", Launch = twin, Exe = twin }; g.Members.Add(a); g.Members.Add(b);
        IntPtr one = FindWindow(desk.Start(third, "--window One")), two = FindWindow(desk.Start(third, "--window Two")), max = FindWindow(desk.Start(twin, "--window Max"));
        var app = AppWith(g);
        Native.RECT At(IntPtr h) { Native.GetWindowRect(h, out var r); return r; }
        bool Is(IntPtr h, int x, int y, int w, int t) { var r = At(h); return r.Left == x && r.Top == y && r.Right - r.Left == w && r.Bottom - r.Top == t; }
        void Go(IntPtr h, int x, int y, int w, int t) { Native.SetWindowPos(h, IntPtr.Zero, x, y, w, t, 0x14); }
        Go(one, 120, 90, 500, 300); Go(two, 700, 200, 420, 260); Go(max, 200, 150, 600, 400); Native.ShowWindowAsync(max, 3); Wait(() => Native.IsZoomed(max));
        Check(!Layout.Has(g) && Layout.Save(g, app.Stacker.WindowsOf) == 3 && Layout.Has(g), "three windows are noted");
        var mp = b.Places.Single(); Check(mp.Maximised && mp.X == 200 && mp.Y == 150 && mp.Width == 600, "a maximised one with the size it goes back to");
        app.SaveConfig(); Check(Store.Load().Groups[0].Members[0].Places.Count == 2, "and saved with the group");

        // Scramble, minimise, restore.
        Go(one, 10, 10, 300, 200); Go(two, 20, 20, 300, 200); Native.ShowWindowAsync(two, 6); Native.ShowWindowAsync(max, 9); Wait(() => Native.IsIconic(two) && !Native.IsZoomed(max));
        var keep = new LayoutKeeper(g, app.Stacker.WindowsOf, false);
        bool Both() => Is(one, 120, 90, 500, 300) && Is(two, 700, 200, 420, 260) || Is(two, 120, 90, 500, 300) && Is(one, 700, 200, 420, 260);
        for (int i = 0; i < 40 && !(Both() && Native.IsZoomed(max)); i++) Pump(50);
        Check(Both() && !Native.IsIconic(two), "open windows go back to their places, minimised ones too"); Check(Native.IsZoomed(max), "and the maximised one is maximised again");
        Pump(1900); IntPtr mover = one; Go(mover, 333, 222, 500, 300); Pump(1500); Check(Is(mover, 333, 222, 500, 300), "after that a window can be moved freely");
        for (int i = 0; i < 60 && keep.Running; i++) Pump(100); Check(!keep.Running, "and it stops looking after a few seconds");

        // Every screen this PC has.
        var screens = System.Windows.Forms.Screen.AllScreens;
        int ok = 0; foreach (var s in screens)
        {
            var w = s.WorkingArea; Go(one, w.Left + 60, w.Top + 70, 520, 340); Thread.Sleep(150); var r = At(one); var p = Layout.Read(one); Go(one, 5, 5, 320, 220); Thread.Sleep(150);
            Layout.Put(one, p); Pump(400); Layout.Settle(one, p); Pump(300); var n = At(one); if (n.Left == r.Left && n.Top == r.Top && n.Right == r.Right && n.Bottom == r.Bottom) ok++; else Console.WriteLine($"        {r.Left},{r.Top},{r.Right},{r.Bottom} became {n.Left},{n.Top},{n.Right},{n.Bottom}");
        }
        Check(ok == screens.Length, $"it works on every screen, whatever its scaling ({ok} of {screens.Length})");
        ok = 0; foreach (var s in screens)
        {
            var w = s.WorkingArea; Native.ShowWindowAsync(max, 9); Wait(() => !Native.IsZoomed(max)); Go(max, w.Left + 60, w.Top + 70, 520, 340); Thread.Sleep(100); Native.ShowWindowAsync(max, 3); Wait(() => Native.IsZoomed(max)); var p = Layout.Read(max);
            Native.ShowWindowAsync(max, 9); Wait(() => !Native.IsZoomed(max)); var home = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea; Go(max, home.Left + 5, home.Top + 5, 320, 220); Thread.Sleep(100);
            Layout.Put(max, p); Wait(() => Native.IsZoomed(max), 2000); Pump(200); if (Native.IsZoomed(max) && System.Windows.Forms.Screen.FromHandle(max).DeviceName == s.DeviceName) ok++;
        }
        Check(ok == screens.Length, $"also when maximised ({ok} of {screens.Length})");
        var before = At(one); Layout.Put(one, new Place { X = 90000, Y = 90000, Width = 300, Height = 200 }); Pump(200); var after = At(one);
        Check(before.Left == after.Left && before.Top == after.Top, "a screen that isn't connected now is ignored, so no window gets lost");

        // Starting apps: a splash screen comes and goes, then the real window opens.
        WindowTools.Close(one); WindowTools.Close(two); Wait(() => !Native.IsWindow(one) && !Native.IsWindow(two));
        keep = new LayoutKeeper(g, app.Stacker.WindowsOf, true); var p1 = a.Places[0];
        var splash = FindWindow(desk.Start(third, "--window Splash")); for (int i = 0; i < 40 && !Is(splash, p1.X, p1.Y, p1.Width, p1.Height); i++) Pump(50);
        bool placed = Is(splash, p1.X, p1.Y, p1.Width, p1.Height); WindowTools.Close(splash); Wait(() => !Native.IsWindow(splash));
        var realOne = FindWindow(desk.Start(third, "--window Real")); for (int i = 0; i < 40 && !Is(realOne, p1.X, p1.Y, p1.Width, p1.Height); i++) Pump(50);
        Check(placed && Is(realOne, p1.X, p1.Y, p1.Width, p1.Height), "a window that opens later is placed, even after a splash screen used its place");
        Go(realOne, 40, 40, 300, 200); Pump(1600); Check(Is(realOne, p1.X, p1.Y, p1.Width, p1.Height), "and once more if the program moved it while starting"); keep.Stop();

        // Through the window's buttons.
        app.ShowManager(null); Pump(300); var m = app.Manager;
        Check(m.ForgetLayout.IsVisible, "the window knows there's a layout"); Shot(m, "manager-layout.png");
        Click(m.ForgetLayout); Check(!Layout.Has(g) && !Layout.Has(Store.Load().Groups[0]) && !m.ForgetLayout.IsVisible, "Forget removes it");
        Click(m.SaveLayout); Check(Layout.Has(g) && m.LayoutNote.Text.StartsWith("Saved 2 windows"), "Save layout keeps it: " + m.LayoutNote.Text);
        m.Close(); Shortcuts.Unpublish(g); app.Stacker.Dispose();
    }

    private static void Attention(HiddenDesktop desk)
    {
        Console.WriteLine("Badges");
        Check(new[] { "(3) Inbox", "(12) Discord", "[7] Chat", "(1500+) x" }.Select(Badges.Number).SequenceEqual(new[] { 3, 12, 7, 1500 }), "a number at the start of a title counts");
        Check(new[] { "Report (2).docx", "2048", "(draft) x", "(3)", "", null, "(12345) x", "File 3" }.All(t => Badges.Number(t) == 0), "numbers that mean something else don't");
        Check(Badges.Text(3) == "3" && Badges.Text(150) == "99+" && Badges.Text(Badges.Flashing) == "", "how it's written");

        var twin = Twin(); Group g = Group.Create("Chat"), h = Group.Create("Quiet");
        Member a = new Member { Name = "A", Launch = Me, Exe = Me }, b = new Member { Name = "B", Launch = twin, Exe = twin }; g.Members.Add(a); g.Members.Add(b); h.Members.Add(new Member { Name = "N", Launch = @"C:\Windows\notepad.exe", Exe = @"C:\Windows\notepad.exe" });
        IntPtr one = FindWindow(desk.Start(Me, "--window \"(2) Mail\"")), two = FindWindow(desk.Start(twin, "--window Plain"));
        var app = AppWith(g, h); var area = new Native.RECT { Top = 500, Right = 1000, Bottom = 540 };
        TaskbarButton B(Group x, int left) => new TaskbarButton { AppId = x.AppId, Name = x.Name, Bar = area, Rect = new Native.RECT { Left = left, Top = 500, Right = left + 48, Bottom = 540 } };
        var bar = new List<TaskbarButton> { B(g, 100), B(h, 148) }; bool covered = false;
        var asked = new List<uint>(); bool taken = false; Signals.Register = (w, i, mods, key) => { asked.Add(key); return !taken; };
        app.Listen(); var badges = app.Badges; badges.ReadButtons = () => bar.ToList(); badges.BarAt = p => !covered;
        void Until(Func<bool> ok) { for (int i = 0; i < 80 && !ok(); i++) Pump(50); }
        string Shown() => string.Join("|", badges.Shown.Where(x => x.IsVisible).Select(x => x.Label == "" ? "dot" : x.Label));
        Until(() => Shown() == "2"); Check(Shown() == "2" && app.WantsOf(a) == 2 && app.WantsOf(b) == 0, "an app that already shows a number gets its group a badge: " + Shown());
        if (badges.Shown.Count > 0) { Draw((System.Windows.FrameworkElement)badges.Shown[0].Content, "badge.png"); var r = badges.Shown[0].Mark; Check(r.Left > 120 && r.Right <= 148 && r.Top >= 500 && r.Bottom < 525 && r.Width >= 10, "in the corner of its button (" + r + ")"); }

        // Does Windows itself tell us here? Only if so is the whole chain tested; the messages are the same either way.
        int heard = 0; var sig = (Signals)typeof(App).GetField("_signals", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app); var hear = sig.Shell; sig.Shell = (w, x) => { heard++; hear(w, x); };
        void News(int what, IntPtr x) { int was = heard; Pump(250); if (heard == was) { Native.PostMessage(sig.Handle, sig.ShellMessage, (IntPtr)what, x); Pump(50); } }
        SetWindowText(one, "(5) Mail"); News(6, one); Until(() => Shown() == "5"); Check(Shown() == "5", "it follows the title");
        Native.SetForegroundWindow(one); Pump(200); heard = 0;
        var fl = new FLASHWINFO { Size = (uint)Marshal.SizeOf<FLASHWINFO>(), Window = two, Flags = 3, Count = 2 }; FlashWindowEx(ref fl); News(0x8006, two);
        Until(() => app.WantsOf(b) == Badges.Flashing); Check(app.WantsOf(b) == Badges.Flashing && Shown() == "5", "a flashing app is noticed, and a number beats a dot");
        SetWindowText(one, "Mail"); News(6, one); Until(() => Shown() == "dot"); Check(Shown() == "dot", "without numbers it's a dot"); if (badges.Shown.Count > 0) Draw((System.Windows.FrameworkElement)badges.Shown[0].Content, "badge-dot.png");
        var f = new FlyoutWindow(app, g); f.Show(); Pump(300); Check(f.Tiles.Items.Cast<Tile>().Select(t => t.Wants).SequenceEqual(new[] { 0, -1 }), "the panel shows which app it is"); Shot(f, "panel-badge.png"); f.Dismiss();
        covered = true; Until(() => Shown() == ""); Check(Shown() == "", "it hides while something covers the taskbar"); covered = false; Until(() => Shown() == "dot"); Check(Shown() == "dot", "and comes back");
        bar.Insert(0, B(Group.Create("x"), 52)); bar[1].Rect.Left += 200; bar[1].Rect.Right += 200; int Left() { if (badges.Shown.Count == 0) return 0; Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(badges.Shown[0]).Handle, out var r); return r.Left; }
        Until(() => Left() > 300); Check(Left() > 300, "it moves with its button");
        Native.SetForegroundWindow(two); News(0x8004, two); Until(() => Shown() == ""); Check(Shown() == "" && app.WantsOf(b) == 0 && badges.Shown.Count == 0, "switching to the app clears it");
        SetWindowText(two, "(150) Plain"); News(6, two); Until(() => Shown() == "99+"); Check(Shown() == "99+", "big numbers stay short"); if (badges.Shown.Count > 0) Draw((System.Windows.FrameworkElement)badges.Shown[0].Content, "badge-many.png");
        app.Config.NoBadges = true; app.SaveConfig(); Pump(300); Check(badges.Shown.Count == 0 && app.WantsOf(b) == 0, "switched off, there are none"); app.Config.NoBadges = false; app.SaveConfig(); Until(() => Shown() == "99+"); Check(Shown() == "99+", "and switched on they're back");
        WindowTools.Close(two); Wait(() => !Native.IsWindow(two)); News(2, two); Until(() => Shown() == ""); Check(Shown() == "", "closing the app clears it");

        Console.WriteLine("Keyboard shortcuts");
        string K(int i) => "Ctrl+Alt+" + (Signals.FunctionKeys ? "F" : "") + i;
        Check(app.KeyOf(g) == K(1) && app.KeyOf(h) == K(2) && Signals.FunctionKeys == Signals.Typing.Overlaps(Enumerable.Range(0x31, 9)), "each group has a shortcut that types nothing on this PC: " + app.KeyOf(g));
        Check(asked.SequenceEqual(new uint[] { Signals.FunctionKeys ? 0x70u : 0x31, Signals.FunctionKeys ? 0x71u : 0x32 }), "and only those keys are asked for");
        FlyoutWindow Panel() => (FlyoutWindow)typeof(App).GetField("_flyout", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
        void Key(int i) { Native.PostMessage(sig.Handle, 0x312, (IntPtr)i, IntPtr.Zero); Pump(700); }
        Key(1); Check(Panel()?.Group == h && Panel().IsActive, "it opens that group's panel, ready for typing"); Key(1); Check(Panel() == null, "pressing it again closes it"); Key(0); Key(1); Check(Panel()?.Group == h, "from one group to another"); Panel()?.Dismiss(); Key(7); Check(Panel() == null, "a number without a group does nothing");
        app.ShowManager(null); Pump(200); Check(((GroupRow)app.Manager.GroupList.Items[1]).Summary == "1 app \u00B7 " + K(2), "the window shows it"); app.Config.Groups.RemoveAt(0); app.SaveConfig(); app.Manager.Reload(); Check(((GroupRow)app.Manager.GroupList.Items[0]).Summary == "1 app \u00B7 " + K(1) && !sig.HasKey(1), "and they follow the order of the groups"); app.Manager.Close();
        app.Config.NoHotkeys = true; app.SaveConfig(); Check(app.KeyOf(h) == null, "switched off, there are none"); taken = true; app.Config.NoHotkeys = false; app.SaveConfig(); Check(app.KeyOf(h) == null, "a shortcut another program has isn't shown as ours"); Signals.Register = Native.RegisterHotKey; sig.Dispose(); badges.Dispose(); app.Stacker.Dispose();
    }

    private static void Wheel(HiddenDesktop desk)
    {
        Console.WriteLine("Wheel and middle click on a group");
        var l = new List<IntPtr> { (IntPtr)30, (IntPtr)10, (IntPtr)20 };
        Check(App.NextWindow(l, (IntPtr)99, 0) == (IntPtr)30 && App.NextWindow(l, (IntPtr)99, 1) == (IntPtr)30, "from another app, the last used window comes first");
        Check(App.NextWindow(l, (IntPtr)30, 0) == (IntPtr)10, "a middle click swaps between the last two");
        Check(App.NextWindow(l, (IntPtr)10, 1) == (IntPtr)20 && App.NextWindow(l, (IntPtr)30, 1) == (IntPtr)10 && App.NextWindow(l, (IntPtr)10, -1) == (IntPtr)30, "the wheel goes round in a fixed order, both ways");
        Check(App.NextWindow(new List<IntPtr> { (IntPtr)5 }, (IntPtr)5, 1) == IntPtr.Zero, "with one window there's nowhere to go");

        var g = Group.Create("Wheel"); g.Members.Add(new Member { Name = "A", Launch = Me, Exe = Me }); var app = AppWith(g); var clicks = app.WatchTaskbar(false);
        var button = new TaskbarButton { AppId = g.AppId, Rect = new Native.RECT { Left = 100, Top = 500, Right = 148, Bottom = 540 } }; int clicked = 0; var gestures = new List<int>(); var act = clicks.Gestured; clicks.Gestured = (id, s) => { lock (gestures) gestures.Add(s); act(id, s); };
        clicks.GroupAt = p => p.X >= 100 && p.X < 148 ? button : null;
        IntPtr cover = IntPtr.Zero; { var d = new ManualResetEvent(false); clicks.Post(() => { cover = clicks.Press(button); d.Set(); }); d.WaitOne(); clicks.Release(1); }
        clicks.SendGroupClick = p => { clicked++; Native.PostMessage(cover, 0x201, IntPtr.Zero, (IntPtr)((10 << 16) | 10)); Native.PostMessage(cover, 0x202, IntPtr.Zero, (IntPtr)((10 << 16) | 10)); };
        bool Mouse(int m, int x, int wheel = 0) { bool r = false; var d = new ManualResetEvent(false); clicks.Post(() => { r = clicks.Mouse(m, new Native.POINT { X = x, Y = 520 }, wheel); d.Set(); }); d.WaitOne(); return r; }
        string Did() { Pump(200); lock (gestures) { var s = string.Join(",", gestures); gestures.Clear(); return s; } }
        FlyoutWindow Panel() => (FlyoutWindow)typeof(App).GetField("_flyout", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);

        Check(!Mouse(0x20A, 300, 120) && !Mouse(0x207, 300) && Did() == "", "elsewhere on the taskbar they aren't ours");
        Check(Mouse(0x20A, 120, -120) && Did() == "1" && clicked <= 1, "a notch down is one step on"); Thread.Sleep(130);
        Check(Mouse(0x20A, 120, 120) && Did() == "-1", "a notch up is one back"); Thread.Sleep(130);
        for (int i = 0; i < 3; i++) Mouse(0x20A, 120, -30); Check(Did() == "", "a touchpad's small steps add up"); Thread.Sleep(450);
        for (int i = 0; i < 4; i++) Mouse(0x20A, 120, -30); Check(Did() == "1", "to one step"); Thread.Sleep(130);
        for (int i = 0; i < 6; i++) Mouse(0x20A, 120, -120); Check(Did() == "1", "a fast spin doesn't race through"); Thread.Sleep(130);
        Check(Panel() == null, "without windows the wheel opens nothing");
        Check(Mouse(0x207, 120) && Mouse(0x208, 120) && Did() == "0" && Panel()?.Group == g, "a middle click then opens the panel, press and release both kept"); Panel()?.Dismiss(); Pump(100);
        IntPtr one = FindWindow(desk.Start(Me, "--window One")), two = FindWindow(desk.Start(Me, "--window Two")); Native.SetForegroundWindow(two); Pump(200);
        // Only a real click gives the right to switch windows, so that part is in the real-mouse test.
        var went = new List<IntPtr>(); IntPtr front = two; WindowTools.InFront = () => front; WindowTools.Activate = h => { went.Add(h); front = h; };
        Mouse(0x207, 120); Mouse(0x208, 120); Did(); Mouse(0x207, 120); Mouse(0x208, 120); Did();
        Check(went.SequenceEqual(new[] { one, two }) && Panel() == null, "with windows it goes to the other one, and back"); Thread.Sleep(130);
        Mouse(0x20A, 120, -120); Did(); Check(went.SequenceEqual(new[] { one, two, one }), "and so does the wheel"); Check(!clicks.Covering, "the button is left uncovered");
        app.Config.NoGestures = true; app.SaveConfig(); Check(!Mouse(0x20A, 120, -120) && !Mouse(0x207, 120) && Did() == "", "switched off, the taskbar gets them");
        clicks.Dispose(); app.Stacker.Dispose();
    }
}
