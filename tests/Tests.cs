using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TaskStack;

internal static partial class Tests
{
    private static int _failed, _passed;
    private static string _out;

    private static void Check(bool ok, string what)
    {
        if (ok) _passed++; else _failed++;
        Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what);
    }

    [STAThread]
    private static int Main(string[] a)
    {
        if (a.Length > 1 && a[0] == "--window") return DummyWindow(a);
        if (a.Length > 1 && a[0] == "--bar") return FakeBar(a[1]);
        if (a.Length > 1 && a[0] == "--live-bar") return LiveBar(a[1]);
        if (a.Length == 2 && a[0] == "--live-mouse") return LiveMouse(a[1]);
        if (a.Length == 2 && a[0] == "--live-switch") return LiveSwitch(a[1]);
        if (a.Length == 2 && a[0] == "--live-pins") return LivePins(a[1]);
        if (a.Length == 2 && a[0] == "--live-group") return LivePins(a[1], true);
        if (a.Length == 1 && a[0] == "--real-update") return RealUpdate();
        if (a.Length == 1 && a[0] == "--open-now") return OpenNow();
        if (a.Length == 1 && a[0] == "--taskbar") return ReadTaskbar();
        var log = Path.Combine(Path.GetFullPath(a.Length > 0 ? a[0] : "test-output"), (a.Length > 1 ? a[1] : "all") + ".log");
        if (Environment.GetEnvironmentVariable("TASKSTACK_DESKTOP") == null)
        {
            // Run again on the hidden desktop, then show what that run printed.
            Directory.CreateDirectory(Path.GetDirectoryName(log));
            // Set before the test process exists: TaskStack reads these once, possibly before Main runs.
            var own = Path.Combine(Path.GetDirectoryName(log), a.Length > 1 ? a[1] : "all");
            Environment.SetEnvironmentVariable("TASKSTACK_HOME", Path.Combine(own, "home"));
            Environment.SetEnvironmentVariable("TASKSTACK_PINNED", Path.Combine(own, "pins"));
            Environment.SetEnvironmentVariable("TASKSTACK_TASKBAND", @"Software\TaskStackTests\" + Process.GetCurrentProcess().Id);
            using (var desk = new HiddenDesktop())
            using (var p = desk.Start(System.Reflection.Assembly.GetExecutingAssembly().Location, string.Join(" ", a.Select(x => "\"" + x + "\""))))
            {
                var handle = p.Handle; // keeps the exit code readable
                bool done = p.WaitForExit(180000); // usually under a minute, but all parts share the PC
                using (var r = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) Console.Write(r.ReadToEnd()); // it may still be written to
                if (!done) Console.WriteLine("  FAIL  timed out");
                return done ? p.ExitCode : 1;
            }
        }
        Console.SetOut(new StreamWriter(new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
        // Parts are independent and use separate folders, so they can run at the same time (see run.sh).
        var part = a.Length > 1 ? a[1] : "all";
        _out = Path.Combine(Path.GetFullPath(a.Length > 0 ? a[0] : "test-output"), part);
        Directory.CreateDirectory(_out);
        // Everything below reads and writes here, never the real groups or taskbar pins.
        var home = Path.Combine(_out, "home");
        OnlyOurFolders();
        if (Directory.Exists(home)) Directory.Delete(home, true);
        var realPins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        var pins = Path.Combine(_out, "pins");
        if (Directory.Exists(pins)) Directory.Delete(pins, true);
        Directory.CreateDirectory(pins);
        foreach (var f in Directory.GetFiles(realPins, "*.lnk")) File.Copy(f, Path.Combine(pins, Path.GetFileName(f)));
        OnlyOurFolders();

        StandInPins();
        // Things started from a button carry on afterwards on this thread, as they do in the real program.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using (var desk = new HiddenDesktop { Folder = _out })
        {
            try
            {
                bool On(string p) => part == p || part == "all";
                if (On("rules")) { Matching(); Placement(); Storage(); }
                if (On("finding")) Finding();
                _pinned = Catalog.Pinned();
                if (On("publishing")) Publishing();
                if (On("screens")) Screens(desk);
                if (On("moving")) Moving(desk);
                if (On("clicks")) Clicks();
                if (On("drags")) Drags(desk);
                if (On("pulls")) Pulls();
                if (On("cover")) OnTop(desk);
                if (On("panel")) Panel(desk);
                if (On("backups")) Backups();
                if (On("layouts")) Layouts(desk);
                if (On("badges")) Attention(desk);
                if (On("wheel")) Wheel(desk);
                if (On("focus")) Focusing(desk);
                if (On("insights")) { Tracking(); Recording(); AddingUp(); InsightScreen(desk); }
                if (On("pins")) { PinButtons(); Progress(); Sliding(); }
                if (On("grouping")) Grouping();
                if (On("profiles")) { PinnedFormat(); Switching(desk); ProfileScreen(); }
                if (On("program")) EndToEnd(desk);
                if (part == "pictures") Pictures(desk);
            }
            catch (Exception ex) { Console.WriteLine(ex); _failed++; }
        }
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(PinnedBar.Key, false);
        Console.WriteLine($"\n{_passed} passed, {_failed} failed");
        return _failed;
    }

    /// <summary>Read-only: how each app that's open right now would be recognised. Prints no window titles.</summary>
    private static int OpenNow()
    {
        var sw = Stopwatch.StartNew();
        var pinned = Catalog.Pinned();
        long t1 = sw.ElapsedMilliseconds;
        foreach (var m in Catalog.Open(pinned, Native.GetWindowAppId)) Console.WriteLine($"{(pinned.Contains(m) ? "pinned" : "open  ")} {m.Name} | id={m.AppId} | exe={m.Exe} | {m.Launch}");
        Console.WriteLine($"pinned {t1} ms, open {sw.ElapsedMilliseconds - t1} ms");
        for (int i = 0; i < 2; i++) { sw.Restart(); int n = Catalog.Installed().Count; Console.WriteLine($"installed: {n} in {sw.ElapsedMilliseconds} ms"); }
        return 0;
    }

    /// <summary>These tests delete and overwrite groups. Refuse to run against the user's real ones.</summary>
    private static void OnlyOurFolders()
    {
        foreach (var d in new[] { Store.Home, Store.PinnedDir })
            if (!d.StartsWith(_out + "\\", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("  FAIL  stopped before touching real data: " + d);
                Environment.Exit(99);
            }
        if (PinnedBar.IsReal || !PinnedBar.Key.StartsWith(@"Software\TaskStackTests\")) { Console.WriteLine("  FAIL  stopped before touching the real taskbar"); Environment.Exit(99); }
    }

    private static int DummyWindow(string[] a)
    {
        var f = new System.Windows.Forms.Form { Text = a[1], Width = 200, Height = 100 };
        if (a[1] == "Unsaved") f.FormClosing += (s, e) => e.Cancel = true; // as if it asked about unsaved work
        if (a.Length > 2) { var h = f.Handle; Native.SetWindowAppId(h, a[2]); }
        System.Windows.Forms.Application.Run(f);
        return 0;
    }

    private static void Matching()
    {
        Console.WriteLine("Matching windows to apps");
        bool M(string mExe, string mId, string wExe, string wId) => Matcher.Matches(new Member { Exe = mExe, AppId = mId }, new WindowInfo { Exe = wExe, AppId = wId });
        Check(M(@"C:\A\app.exe", null, @"c:\a\APP.exe", null), "same exe, any letter case");
        Check(!M(@"C:\A\app.exe", null, @"C:\B\app.exe", null), "same file name in another folder is a different app");
        Check(M(@"C:\D\*\Discord.exe", null, @"C:\D\app-1.0.9\Discord.exe", null), "self-updating app after an update");
        Check(!M(@"C:\D\*\Discord.exe", null, @"C:\D\x\y\Discord.exe", null), "* covers one folder only");
        Check(M(@"C:\chrome.exe", "Chrome", @"C:\chrome.exe", "Chrome.UserData.Profile1"), "browser profile window belongs to the browser");
        Check(!M(@"C:\chrome.exe", "Chrome", @"C:\chrome.exe", "Chrome._crx_abc"), "installed website isn't the browser");
        Check(M(@"C:\chrome_proxy.exe", "Chrome._crx_abc", @"C:\chrome.exe", "Chrome._crx_abc"), "installed website matches by id");
        Check(!M(null, "Calc!App", @"C:\Windows\System32\ApplicationFrameHost.exe", "Photos!App"), "two Store apps stay apart");
        Check(M(@"C:\Steam\steam.exe", null, @"C:\Steam\bin\cef\steamwebhelper.exe", null), "Steam's helper window counts as Steam");
        Check(!M(@"C:\Steam\steam.exe", null, @"C:\Steam\steamapps\common\Game\game.exe", null), "a Steam game isn't Steam");
        Check(M(@"A:\blender-launcher.exe", null, @"A:\blender.exe", null), "Blender's launcher shortcut matches Blender");
        Check(Catalog.ExePattern(@"C:\D\Update.exe", "--processStart Discord.exe") == @"C:\D\*\Discord.exe", "updater shortcut resolves to the real app");
        Check(Catalog.ExePattern(@"C:\Windows\explorer.exe", null) == null, "explorer.exe never matches by path");
        var off = new Group { StackWindows = false, Members = { new Member { Exe = @"C:\a.exe" } } };
        Check(Matcher.FindGroup(new[] { off }, new WindowInfo { Exe = @"C:\a.exe" }) == null, "groups with stacking off claim nothing");
    }

    private static void Placement()
    {
        Console.WriteLine("Flyout placement");
        Native.RECT R(int l, int t, int r, int b) => new Native.RECT { Left = l, Top = t, Right = r, Bottom = b };
        Native.POINT P(int x, int y) => new Native.POINT { X = x, Y = y };
        var mon = R(0, 0, 1920, 1080);
        var p = FlyoutWindow.Position(P(900, 1060), mon, R(0, 0, 1920, 1040), 300, 200, 8, 48);
        Check(p.X == 750 && p.Y == 832, "taskbar at the bottom");
        p = FlyoutWindow.Position(P(5, 1060), mon, R(0, 0, 1920, 1040), 300, 200, 8, 48);
        Check(p.X == 8, "stays on screen at the left edge");
        p = FlyoutWindow.Position(P(900, 10), mon, R(0, 40, 1920, 1080), 300, 200, 8, 48);
        Check(p.Y == 48, "taskbar at the top");
        p = FlyoutWindow.Position(P(20, 500), mon, R(60, 0, 1920, 1080), 300, 200, 8, 48);
        Check(p.X == 68 && p.Y == 400, "taskbar on the left");
        p = FlyoutWindow.Position(P(1900, 500), mon, R(0, 0, 1860, 1080), 300, 200, 8, 48);
        Check(p.X == 1552, "taskbar on the right");
        p = FlyoutWindow.Position(P(900, 1079), mon, mon, 300, 200, 8, 48);
        Check(p.Y == 824, "auto-hidden taskbar");
        p = FlyoutWindow.Position(P(-900, 1060), R(-1920, 0, 0, 1080), R(-1920, 0, 0, 1040), 300, 200, 8, 48);
        Check(p.X == -1050, "monitor to the left of the main one");
    }

    private static void Storage()
    {
        Console.WriteLine("Saving and loading");
        var c = new Config();
        var g = Group.Create("Games ✓");
        g.Members.Add(new Member { Name = "A \"b\"", Launch = @"C:\x y\a.exe", Exe = @"C:\x y\a.exe" });
        c.Groups.Add(g);
        Store.Save(c); Store.Save(c);
        var r = Store.Load();
        Check(r.Groups.Count == 1 && r.Groups[0].Name == g.Name && r.Groups[0].StackWindows && r.Groups[0].Members[0].Name == "A \"b\"", "groups survive a round trip");
        g.Name = "Later"; Store.Save(c);
        Check(File.ReadAllText(Path.Combine(Store.Home, "groups.previous.json")).Contains("Games") && Store.Load().Groups[0].Name == "Later", "the previous version is kept");
        File.WriteAllText(Store.ConfigFile, "{ broken");
        Check(Store.Load().Groups.Count == 0 && Directory.GetFiles(Store.Home, "*.unreadable-*").Length == 1, "a damaged file is kept aside, not overwritten");
        File.Delete(Store.ConfigFile);
    }

    private static List<Member> _pinned, _installed;
    private static void Finding()
    {
        Console.WriteLine("Finding apps on this PC");
        _pinned = Catalog.Pinned();
        // Groups the user has pinned are ours, and are left out on purpose.
        var files = Directory.GetFiles(Store.PinnedDir, "*.lnk").Count(f => Shortcuts.Read(f)?.AppId?.StartsWith(Group.AppIdPrefix) != true);
        Check(_pinned.Count == files, $"read every pinned shortcut ({_pinned.Count} of {files})");
        var sw = Stopwatch.StartNew();
        _installed = Catalog.Installed();
        Check(_installed.Count > 20, $"read the Start menu's list: {_installed.Count} apps in {sw.ElapsedMilliseconds} ms");
        File.WriteAllLines(Path.Combine(_out, "apps.txt"), _pinned.Concat(new[] { new Member { Name = "-----" } }).Concat(_installed).Select(m => $"{m.Name} | id={m.AppId} | exe={m.Exe} | {m.Launch}"));
        Check(_pinned.All(m => Icons.Shell(m.Launch, 48) != null), "every pinned app has an icon: missing " + string.Join(", ", _pinned.Where(m => Icons.Shell(m.Launch, 48) == null).Select(m => m.Name)));
    }

    private static Group Sample(string name, int n)
    {
        var g = Group.Create(name);
        g.Members.AddRange(_pinned.Where(m => m.Exe != null).Take(n).Select(Catalog.Adopt));
        return g;
    }

    private static void Publishing()
    {
        Console.WriteLine("Shortcut, icon and right-click menu");
        var g = Sample("Work: A/B", 3);
        try
        {
            Shortcuts.Publish(g);
            var lnk = Shortcuts.ShortcutOf(g);
            Check(lnk != null && Shortcuts.Read(lnk).AppId == g.AppId, "shortcut carries the group's id (" + Path.GetFileName(lnk) + ")");
            Check(Shortcuts.Read(lnk).Args == "--group " + g.Id, "shortcut opens the group");
            Check(!Shortcuts.IsPinned(g), "not pinned yet");
            var pin = Path.Combine(Store.PinnedDir, "Work.lnk");
            File.Copy(lnk, pin);
            Check(Shortcuts.IsPinned(g), "pinned copy is recognised");
            Check(!Catalog.Pinned().Any(m => m.AppId == g.AppId), "a group isn't offered as an app");
            var before = File.ReadAllBytes(pin);
            g.Members.RemoveAt(0);
            g.Name = "Renamed";
            Shortcuts.Publish(g);
            Check(!before.SequenceEqual(File.ReadAllBytes(pin)) && Shortcuts.IsPinned(g), "pinned copy gets the new icon");
            Check(Path.GetFileName(Shortcuts.ShortcutOf(g)) == "Renamed.lnk" && !File.Exists(lnk), "renaming replaces the shortcut");
            var twin = Sample("Renamed", 2);
            Shortcuts.Publish(twin);
            Check(Shortcuts.ShortcutOf(twin) != null && Shortcuts.ShortcutOf(g) != null, "two groups can share a name");
            Shortcuts.Unpublish(twin);
            File.Delete(pin);
            var ico = Directory.GetFiles(Path.Combine(Store.Home, "Icons"), "g-" + g.Id + "*.ico").Single();
            using (var s = File.OpenRead(ico)) Check(new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count == 8, "icon file has all 8 sizes");
            using (var ic = new System.Drawing.Icon(ico, 24, 24)) Check(ic.Width == 24, "Windows can load the 24px taskbar size");
        }
        finally { Shortcuts.Unpublish(g); }
        Check(Shortcuts.ShortcutOf(g) == null, "deleting a group removes its shortcut");
        Sheet();
    }

    /// <summary>Group icons at taskbar size on dark and light bars, for looking at.</summary>
    private static void Sheet()
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
            for (int row = 0; row < 2; row++)
            {
                dc.DrawRectangle(row == 0 ? Brushes.Black : Brushes.Gainsboro, null, new Rect(0, row * 90, 720, 90));
                for (int n = 0; n <= 5; n++)
                {
                    var g = Sample("s", n);
                    dc.DrawImage(Icons.ForGroup(g, 24), new Rect(n * 115 + 10, row * 90 + 30, 24, 24));
                    dc.DrawImage(Icons.ForGroup(g, 64), new Rect(n * 115 + 42, row * 90 + 13, 64, 64));
                }
            }
        var r = new RenderTargetBitmap(720, 180, 96, 96, PixelFormats.Pbgra32);
        r.Render(v);
        Png(r, "icons.png");
    }

    private static void Png(BitmapSource b, string name)
    {
        var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b));
        using (var s = File.Create(Path.Combine(_out, name))) e.Save(s);
    }

    /// <summary>Waits for something to happen, for up to 5 seconds. Better than a fixed pause on a busy PC.</summary>
    private static bool Until(Func<bool> ok) { for (int i = 0; i < 100 && !ok(); i++) Pump(50); return ok(); }

    private static void Pump(int ms)
    {
        var f = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (s, e) => { t.Stop(); f.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(f);
    }

    private static void Shot(Window w, string name)
    {
        w.UpdateLayout();
        var c = (FrameworkElement)w.Content;
        var r = new RenderTargetBitmap((int)Math.Ceiling(c.ActualWidth), (int)Math.Ceiling(c.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        r.Render(c);
        Png(r, name);
    }

    private static void Screens(HiddenDesktop desk)
    {
        Console.WriteLine("Windows open and draw (on a hidden desktop)");
        var app = new App();
        var cfg = new Config();
        typeof(App).GetProperty("Config").SetValue(app, cfg);
        typeof(App).GetProperty("Stacker").SetValue(app, new Stacker(cfg));

        var m = new ManagerWindow(app); m.Show(); Pump(200); Shot(m, "manager-empty.png"); m.Close();
        cfg.Groups.Add(Sample("Games", 6)); cfg.Groups.Add(Sample("Chat", 2)); cfg.Groups.Add(Sample("Streaming", 1));
        m = new ManagerWindow(app); m.Show(); Pump(300); Shot(m, "manager.png");
        Check(m.AppList.Items.Count == 6, "manager lists the group's apps");
        Theme.Apply(m, true); Pump(50); Shot(m, "manager-light.png");

        m.DeleteButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(cfg.Groups.Count == 2 && m.UndoBar.IsVisible, "delete offers undo");
        Shot(m, "manager-undo.png");
        m.UndoButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(cfg.Groups.Count == 3 && cfg.Groups[0].Name == "Games", "undo puts the group back in place");
        var flip = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(m.StackSwitch);
        flip.Toggle();
        Check(!Store.Load().Groups[0].StackWindows, "the stacking switch works from a screen reader");
        flip.Toggle();
        m.GroupList.SelectedIndex = 1; m.GroupList.SelectedIndex = 0;
        Check(Store.Load().Groups.All(x => x.StackWindows), "and switching between groups doesn't change it");
        m.NameBox.Text = "Play"; Pump(900);
        Check(Store.Load().Groups[0].Name == "Play" && Path.GetFileName(Shortcuts.ShortcutOf(cfg.Groups[0])) == "Play.lnk", "a new name is saved and reaches the shortcut");
        m.Close();

        var p = new PickerWindow(cfg.Groups[1], app.Stacker.OriginalAppId); p.Show(); Pump(1500);
        Check(p.List.Items.Count == _pinned.Count - 2, $"picker leaves out apps already in the group ({p.List.Items.Count})");
        ((PickRow)p.List.Items[0]).Chosen = true; ((PickRow)p.List.Items[2]).Chosen = true; Pump(100);
        Shot(p, "picker.png");
        p.TabAll.IsChecked = true; for (int i = 0; i < 40 && p.List.Items.Count == 0; i++) Pump(250);
        Pump(800);
        Check(p.List.Items.Count > 20 && Equals(p.Ok.Content, "Add 2"), "choices are kept when switching tabs");
        Shot(p, "picker-all.png");
        p.Search.Text = "zzzz"; Pump(100); Shot(p, "picker-none.png"); p.Close();

        foreach (var n in new[] { 0, 2, 6, 11 })
        {
            var g = Sample(n == 2 ? "Chat" : "Games", n);
            var f = new FlyoutWindow(app, g); f.Show(); Pump(400);
            Shot(f, "flyout-" + n + ".png");
            f.Dismiss();
        }
        var me = System.Reflection.Assembly.GetExecutingAssembly().Location;
        FindWindow(desk.Start(me, "--window Open"));
        var open = Sample("Mixed", 3);
        open.Members.Insert(1, new Member { Name = "Test window", Launch = me, Exe = me });
        var fo = new FlyoutWindow(app, open); fo.Show(); Pump(400);
        Check(fo.Tiles.Items.Cast<Tile>().Select(x => x.Running).SequenceEqual(new[] { false, true, false, false }), "flyout marks the app that's open");
        Shot(fo, "flyout-running.png"); fo.Dismiss();

        foreach (var g in cfg.Groups) Shortcuts.Unpublish(g);
        app.Stacker.Dispose();
        File.Delete(Store.ConfigFile);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    private static IntPtr FindWindow(Process p)
    {
        for (int i = 0; i < 60; i++)
        {
            foreach (var h in WindowTools.TaskbarWindows()) { Native.GetWindowThreadProcessId(h, out uint pid); if (pid == p.Id) return h; }
            Thread.Sleep(100);
        }
        return IntPtr.Zero;
    }

    private static bool Wait(Func<bool> ok, int ms = 8000)
    {
        for (int i = 0; i < ms / 50; i++) { if (ok()) return true; Thread.Sleep(50); }
        return ok();
    }

    private static void EndToEnd(HiddenDesktop desk)
    {
        Console.WriteLine("The real program, regrouping windows of other programs (on a hidden desktop)");
        var me = System.Reflection.Assembly.GetExecutingAssembly().Location;
        var built = typeof(Group).Assembly.Location;
        var twin = Path.Combine(_out, "OtherApp.exe");
        File.Copy(me, twin, true);
        foreach (var dep in new[] { built }) File.Copy(dep, Path.Combine(_out, Path.GetFileName(dep)), true);

        var g = Group.Create("E2E");
        g.Members.Add(new Member { Name = "First", Launch = me, Args = "--window First", Exe = me });
        g.Members.Add(new Member { Name = "Second", Launch = twin, Args = "--window Second", Exe = twin });
        Store.Save(new Config { Groups = { g } });

        var one = FindWindow(desk.Start(me, "--window First"));
        var starter = desk.Start(built, "--agent");
        Check(starter.WaitForExit(8000), "started from a download folder, it hands over to its installed copy");
        Process Installed() => Process.GetProcessesByName("TaskStack").FirstOrDefault(x => string.Equals(Native.ProcessPath((uint)x.Id), Store.Exe, StringComparison.OrdinalIgnoreCase));
        Check(Wait(() => Installed() != null), "and the installed copy is the one that keeps running");
        var res = desk.Adopt(Installed());
        Check(Wait(() => Native.GetWindowAppId(one) == g.AppId), "a window that was already open is stacked");
        Check(File.Exists(Store.Exe), "the program put a copy of itself in its data folder");
        var two = FindWindow(desk.Start(twin, "--window Second Its.Own.Id"));
        Check(Wait(() => Native.GetWindowAppId(two) == g.AppId), "a different app opened later joins the same button");
        var second = desk.Start(built, "--group nope"); // no such group: opens the manager
        Check(second.WaitForExit(6000) && !res.HasExited, "a second launch hands over to the running copy and exits");
        Check(Wait(() => WindowTools.TaskbarWindows().Any(h => { Native.GetWindowThreadProcessId(h, out uint pid); return pid == res.Id; })), "and the running copy opens the manager");
        var mgr = WindowTools.TaskbarWindows().First(h => { Native.GetWindowThreadProcessId(h, out uint pid); return pid == res.Id; });
        Check(Native.GetWindowAppId(mgr) != g.AppId, "windows that aren't in the group are left alone");

        // The app changes its own id after we stacked it; the next time it's shown it goes back.
        Native.SetWindowAppId(two, "Changed.By.App");
        Native.ShowWindowAsync(two, 0); Thread.Sleep(200); Native.ShowWindowAsync(two, 5);
        Check(Wait(() => Native.GetWindowAppId(two) == g.AppId), "stays stacked when an app resets its own id");

        int before = WindowTools.TaskbarWindows().Count;
        var sw = Stopwatch.StartNew();
        desk.Start(Store.Exe, "--launch " + g.Id + " 1");
        Thread.Sleep(1500);
        Check(WindowTools.TaskbarWindows().Count == before, "choosing an app that's open switches to it instead of opening another");

        // Flyout speed from click to visible. Nothing gets focus on a hidden desktop, so close it by message.
        IntPtr Fly() { var f = IntPtr.Zero; Native.EnumWindows((h, _) => { var t = new StringBuilder(64); Native.GetWindowText(h, t, 64); if (t.ToString() == "E2E" && Native.IsWindowVisible(h)) f = h; return true; }, IntPtr.Zero); return f; }
        for (int i = 0; i < 3; i++)
        {
            sw.Restart();
            desk.Start(Store.Exe, "--group " + g.Id);
            bool up = Wait(() => Fly() != IntPtr.Zero);
            Check(up, $"flyout opens {sw.ElapsedMilliseconds} ms after the click");
            PostMessage(Fly(), 0x10, IntPtr.Zero, IntPtr.Zero);
            Check(Wait(() => Fly() == IntPtr.Zero), "and closes");
            Thread.Sleep(800);
        }

        sw.Restart(); desk.Start(Store.Exe, "--quit"); bool gone = Wait(() => res.HasExited, 20000); // on a busy PC, starting the second copy takes most of it
        Check(gone, $"quits when asked ({sw.ElapsedMilliseconds} ms)");
        Check(Native.GetWindowAppId(one) == null && Native.GetWindowAppId(two) == "Changed.By.App", "quitting gives every window its own button back");

        // A killed copy can't clean up; the next one must.
        var r2 = desk.Start(Store.Exe, "--agent");
        Wait(() => Native.GetWindowAppId(one) == g.AppId);
        r2.Kill(); r2.WaitForExit();
        g.StackWindows = false; Store.Save(new Config { Groups = { g } });
        var r3 = desk.Start(Store.Exe, "--agent");
        Check(Wait(() => Native.GetWindowAppId(one) == null), "leftovers from a crash are cleaned up at the next start");
        desk.Start(Store.Exe, "--quit"); Wait(() => r3.HasExited);
        var log = Path.Combine(Store.Home, "errors.log");
        Check(!File.Exists(log), "no errors logged" + (File.Exists(log) ? ": " + File.ReadAllText(log) : ""));
    }
}
