using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TaskStack;

internal static partial class Tests
{
    private static readonly string Me = Assembly.GetExecutingAssembly().Location;

    /// <summary>A second program of ours, so there are two different apps with windows.</summary>
    private static string Twin()
    {
        var twin = Path.Combine(_out, "OtherApp.exe");
        File.Copy(Me, twin, true);
        File.Copy(typeof(Group).Assembly.Location, Path.Combine(_out, "TaskStack.exe"), true);
        return twin;
    }

    private static App AppWith(params Group[] groups)
    {
        var app = (App)Application.Current ?? new App();
        var cfg = new Config(); cfg.Groups.AddRange(groups);
        typeof(App).GetProperty("Config").SetValue(app, cfg);
        typeof(App).GetProperty("Stacker").SetValue(app, new Stacker(cfg));
        return app;
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Panel(HiddenDesktop desk)
    {
        Console.WriteLine("Managing apps from the panel");
        var twin = Twin(); var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        var g = Group.Create("Panel");
        Member two = new Member { Name = "Two windows", Launch = Me, Exe = Me }, one = new Member { Name = "Other app", Launch = twin, Exe = twin },
            closed = new Member { Name = "Notepad", Launch = notepad, Exe = notepad }, gone = new Member { Name = "Lost thing", Launch = @"C:\no\such.exe", Exe = @"C:\no\such.exe" };
        g.Members.AddRange(new[] { two, one, closed, gone });
        IntPtr first = FindWindow(desk.Start(Me, "--window First")), second = FindWindow(desk.Start(Me, "--window Second")), other = FindWindow(desk.Start(twin, "--window Other"));
        var app = AppWith(g); var shown = new List<string>(); app.Reveal = shown.Add;
        FlyoutWindow Open() { var w = new FlyoutWindow(app, g); w.Show(); Pump(300); return w; }
        Button ButtonOf(FlyoutWindow w, int i) => Descendants(w.Tiles).OfType<Button>().ElementAt(i);
        List<Tile> TilesOf(FlyoutWindow w) => w.Tiles.Items.Cast<Tile>().ToList();
        string Order() => string.Join(",", g.Members.Select(m => m.Name[0]));
        string[] Menu(FlyoutWindow w, int i) => w.MenuFor(TilesOf(w)[i]).Items.OfType<MenuItem>().Select(x => (string)x.Header).ToArray();
        void Pick(FlyoutWindow w, int i, string entry) => w.MenuFor(TilesOf(w)[i]).Items.OfType<MenuItem>().Single(x => (string)x.Header == entry).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        // Choosing between windows. No window is ever in front on this desktop, so note which one is asked for.
        var went = new List<IntPtr>(); WindowTools.Activate = went.Add;
        var f = Open(); Shot(f, "panel.png");
        Check(TilesOf(f).Select(t => t.Windows.Count).SequenceEqual(new[] { 2, 1, 0, 0 }) && f.CloseAll.IsVisible, "the panel knows how many windows each app has");
        Click(ButtonOf(f, 0)); Pump(150);
        var rows = f.WindowList.Items.Cast<WindowRow>().ToList();
        Check(f.IsVisible && f.WindowsPage.IsVisible && !f.AppsPage.IsVisible && rows.Count == 2 && rows.Select(r => r.Title).OrderBy(x => x).SequenceEqual(new[] { "First", "Second" }), "an app with two windows lists them"); Shot(f, "panel-windows.png");
        Click(f.Back); Pump(100); Check(f.AppsPage.IsVisible && !f.WindowsPage.IsVisible, "Back returns to the apps");
        Click(ButtonOf(f, 0)); Pump(100);
        var row = f.WindowList.Items.Cast<WindowRow>().Single(r => r.Title == "First");
        Click(Descendants(f.WindowList).OfType<Button>().Single(b => b.DataContext == row)); Pump(300);
        Check(!f.IsVisible && went.SequenceEqual(new[] { first }), "picking one closes the panel and brings that window up");
        f = Open(); Click(ButtonOf(f, 1)); Pump(300);
        Check(!f.IsVisible && went.SequenceEqual(new[] { first, other }), "an app with one window is switched to at once");

        // The right-click menu.
        f = Open();
        Check(Menu(f, 0).SequenceEqual(new[] { "New window", "Run as administrator", "Open file location", "Close 2 windows", "Remove from group" }), "menu of an open app: " + string.Join(", ", Menu(f, 0)));
        Check(Menu(f, 2).SequenceEqual(new[] { "Open", "Run as administrator", "Open file location", "Remove from group" }), "of a closed one");
        Check(Menu(f, 3).SequenceEqual(new[] { "Fix it", "Remove from group" }), "and of one that has moved");
        Check(!App.CanRunAsAdmin(new Member { Name = "x", Launch = "https://example.com" }) && !App.CanRunAsAdmin(new Member { Name = "x", Launch = @"shell:AppsFolder\A!B", AppId = "A!B" }) && App.FileOf(new Member { Name = "x", Launch = "https://example.com" }) == null, "websites and Store apps don't offer what Windows can't do");
        var menu = f.MenuFor(TilesOf(f)[0]); menu.PlacementTarget = ButtonOf(f, 0); menu.IsOpen = true; Pump(250);
        Check(menu.IsVisible && f.IsVisible, "the panel stays open under its menu"); Draw(menu, "panel-menu.png"); menu.IsOpen = false; Pump(100);
        Pick(f, 2, "Open file location"); Check(shown.Count == 1 && string.Equals(shown[0], notepad, StringComparison.OrdinalIgnoreCase), "Open file location shows the program");

        // Typing.
        f = Open(); string Focused() => ((System.Windows.Input.Keyboard.FocusedElement as FrameworkElement)?.DataContext as Tile)?.Name;
        f.JumpTo("n"); Check(Focused() == "Notepad", "typing a letter jumps to the app");
        f.JumpTo("o"); Check(Focused() == "Notepad", "letters typed together are one word: 'no' stays on Notepad");
        System.Threading.Thread.Sleep(950); f.JumpTo("t"); Check(Focused() == "Two windows", "after a pause it starts again");
        f.JumpTo("t"); Check(Focused() == "Lost thing", "the same letter goes to the next match, also inside a name");
        f.JumpTo("t"); Check(Focused() == "Two windows", "and round again");
        System.Threading.Thread.Sleep(950); Check(!f.JumpTo(" ") && f.JumpTo("z") && Focused() == "Two windows", "space still presses the button, and an unknown letter does nothing");

        // Reordering, called off, and removing.
        Check(Order() == "T,O,N,L", "starting order");
        f.Lift(TilesOf(f)[0]); f.DragTo(new Point(92 * 2 + 40, 40)); Check(TilesOf(f)[2].Name == "Two windows" && Order() == "T,O,N,L", "a dragged app makes room for itself");
        f.CancelDrag(); Check(string.Join(",", TilesOf(f).Select(t => t.Name[0])) == "T,O,N,L" && TilesOf(f)[0].Fade == 1, "calling it off puts it back");
        f.Lift(TilesOf(f)[0]); f.DragTo(new Point(92 * 2 + 40, 40)); f.LetGo(); Pump(300);
        Check(Order() == "O,N,T,L" && string.Join(",", Store.Load().Groups[0].Members.Select(m => m.Name[0])) == "O,N,T,L", "letting go keeps the new order and saves it");
        f.Lift(TilesOf(f)[1]); f.DragTo(new Point(40, -200)); Pump(100);
        var label = (DragLabel)typeof(FlyoutWindow).GetField("_label", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f);
        Check(label?.IsVisible == true && label.Text == "Let go to remove it from Panel" && f.IsVisible, "outside the panel it offers to remove"); Shot(label, "panel-remove.png");
        f.DragTo(new Point(40, 40)); f.LetGo(); Check(g.Members.Count == 4 && !label.IsVisible, "going back in keeps it");
        f.Lift(f.Tiles.Items.Cast<Tile>().Single(t => t.Name == "Notepad")); int was = g.Members.IndexOf(closed); f.DragTo(new Point(40, -200)); f.LetGo(); Pump(300);
        Check(!g.Members.Contains(closed) && TilesOf(f).Count == 3 && f.UndoBar.IsVisible && Store.Load().Groups[0].Members.Count == 3, "letting go outside removes it"); Shot(f, "panel-undo.png");
        Click(f.Undo); Pump(300);
        Check(g.Members.IndexOf(closed) == was && TilesOf(f).Count == 4 && !f.UndoBar.IsVisible && Store.Load().Groups[0].Members.Count == 4, "Undo puts it back where it was");
        Pick(f, g.Members.IndexOf(gone), "Remove from group"); Check(!g.Members.Contains(gone) && f.IsVisible, "the menu removes too");

        // Closing.
        Pick(f, g.Members.IndexOf(two), "Close 2 windows");
        Check(Wait(() => !Native.IsWindow(first) && !Native.IsWindow(second)) && Native.IsWindow(other), "closing an app closes its windows and no others");
        var stubborn = FindWindow(desk.Start(Me, "--window Unsaved"));
        f = Open(); Click(f.CloseAll); Pump(100);
        Check(f.IsVisible && (string)f.CloseAll.Content == "Close 2 apps?" && Native.IsWindow(other), "Close all asks first"); Shot(f, "panel-close.png");
        Click(f.CloseAll);
        Check(Wait(() => !Native.IsWindow(other)), "the second click closes everything");
        Pump(500); Check(Native.IsWindow(stubborn), "but a program that wants to ask something first can stay");
        f = Open(); Click(f.CloseAll); Pump(4300); Check((string)f.CloseAll.Content == "Close all", "the question goes away by itself"); f.Dismiss();
        Shortcuts.Unpublish(g); app.Stacker.Dispose();
    }

    private static void Draw(FrameworkElement c, string name)
    {
        c.UpdateLayout();
        var r = new RenderTargetBitmap((int)Math.Ceiling(c.ActualWidth), (int)Math.Ceiling(c.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        r.Render(c); Png(r, name);
    }

    private static void Backups()
    {
        Console.WriteLine("Backups");
        // One app through a copied shortcut, one plain; a picture as icon; a saved layout.
        var g = Group.Create("Kept"); var pin = _pinned.First(m => m.Launch.EndsWith(".lnk"));
        g.Members.Add(Catalog.Adopt(pin)); g.Members.Add(new Member { Name = "Plain", Launch = @"C:\Windows\notepad.exe", Exe = @"C:\Windows\notepad.exe", Args = "/x", Places = new List<Place> { new Place { X = -1200, Y = 30, Width = 640, Height = 480, Maximised = true } } });
        var pic = Path.Combine(Store.Dir("Icons"), "custom-" + g.Id + "-abc123.png");
        { var v = new DrawingVisual(); using (var dc = v.RenderOpen()) dc.DrawRectangle(Brushes.Green, null, new Rect(0, 0, 64, 64)); var r = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32); r.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(r)); using (var s = File.Create(pic)) e.Save(s); }
        g.CustomIcon = pic;
        var app = AppWith(g); app.SaveConfig(); app.Publish(g);
        var link = g.Members[0].Launch; var linkBytes = File.ReadAllBytes(link); var json = File.ReadAllText(Store.ConfigFile);
        var file = Path.Combine(_out, "backup.zip");
        app.ShowManager(null); Pump(200); var mgr = app.Manager; var set = new SettingsWindow(app) { Owner = mgr }; set.Show(); Pump(200); Shot(set, "settings.png"); Shot(mgr, "manager-new.png");
        set.SaveTo(file);
        using (var z = System.IO.Compression.ZipFile.OpenRead(file))
        {
            var names = z.Entries.Select(x => x.FullName).ToList(); string text; using (var r = new StreamReader(z.GetEntry("groups.json").Open())) text = r.ReadToEnd();
            Check(names.Count == 3 && set.BackupNote.Text == "Saved 1 group to backup.zip.", "a backup holds the groups, shortcuts and pictures: " + names.Count + " files");
            Check(text.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0 || g.Members.Any(m => m.Exe != null && m.Exe.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) >= 0), "TaskStack's own folder isn't written into it");
        }
        // Lose everything, as on a new PC, then restore next to a group made since.
        var newer = Group.Create("Newer"); app.Config.Groups.Clear(); app.Config.Groups.Add(newer); app.SaveConfig(); File.Delete(link); File.Delete(pic); mgr.Reload();
        string asked = null; set.RestoreFrom(file, t => { asked = t; return false; });
        Check(asked != null && asked.StartsWith("1 group is added.") && app.Config.Groups.Count == 1, "it asks first, and No changes nothing");
        set.RestoreFrom(file, t => true); Pump(300);
        var b = app.Config.Groups.FirstOrDefault(x => x.Id == g.Id);
        Check(app.Config.Groups.Count == 2 && app.Config.Groups[0] == newer && b != null && b.Name == "Kept", "a lost group comes back and newer ones stay");
        Check(b.Members[0].Launch == link && File.ReadAllBytes(link).SequenceEqual(linkBytes) && b.CustomIcon == pic && Icons.LoadPicture(pic, 48) != null, "with its shortcut and picture");
        var p = b.Members[1].Places?.Single(); Check(p != null && p.X == -1200 && p.Maximised && b.Members[1].Args == "/x", "its options and layout");
        Check(Shortcuts.ShortcutOf(b) != null && mgr.GroupList.Items.Count == 2, "and a shortcut to pin; the window lists it: " + set.BackupNote.Text);
        b.Name = "Changed since"; set.RestoreFrom(file, t => { asked = t; return true; }); Pump(200);
        Check(asked.StartsWith("1 group goes back") && app.Config.Groups.Count == 2 && app.Config.Find(g.Id).Name == "Kept", "restoring over a changed group puts it back, not beside it");
        Check(Directory.GetFiles(Backup.Folder, "Before restoring *.zip").Length >= 1, "what was there before is kept as a backup too");

        // Things that aren't backups, or are up to no good.
        void Bad(string why, Action<System.IO.Compression.ZipArchive> fill)
        {
            var f = Path.Combine(_out, "bad.zip"); File.Delete(f); int n = app.Config.Groups.Count;
            using (var z = System.IO.Compression.ZipFile.Open(f, System.IO.Compression.ZipArchiveMode.Create)) fill(z);
            set.RestoreFrom(f, t => true); Check(app.Config.Groups.Count == n && set.BackupNote.Text.Contains("isn\u2019t a TaskStack backup"), why);
        }
        void Put(System.IO.Compression.ZipArchive z, string name, string text) { using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(text); }
        Bad("some other zip is refused", z => Put(z, "readme.txt", "hello"));
        Bad("so is a damaged list", z => Put(z, "groups.json", "{ nope"));
        Bad("and an id that could lead elsewhere", z => Put(z, "groups.json", "{\"Groups\":[{\"Id\":\"..\\\\..\\\\x\",\"Name\":\"n\",\"Members\":[]}]}"));
        File.WriteAllText(Path.Combine(_out, "bad.zip"), "not a zip"); set.RestoreFrom(Path.Combine(_out, "bad.zip"), t => true); Check(set.BackupNote.Text.Contains("isn\u2019t a TaskStack backup"), "and a file that isn't a zip at all");
        var sly = Path.Combine(_out, "sly.zip"); File.Delete(sly);
        using (var z = System.IO.Compression.ZipFile.Open(sly, System.IO.Compression.ZipArchiveMode.Create)) { Put(z, "groups.json", "{\"Groups\":[{\"Id\":\"0123456789ab\",\"Name\":\"Sly\",\"Members\":[]}]}"); Put(z, "files/Apps/../../escaped.lnk", "x"); Put(z, "files/TaskStack.exe", "x"); Put(z, "files/Apps/run.exe", "x"); }
        Check(Backup.Read(sly).Files.Count == 0, "files meant for other places are never unpacked");

        // Daily copies.
        foreach (var f in Directory.GetFiles(Backup.Folder)) File.Delete(f);
        for (int i = 1; i <= 16; i++) File.WriteAllText(Path.Combine(Backup.Folder, $"Automatic 2020-01-{i:00}.zip"), "old");
        app.Config.Groups[0].Name = "Edited"; app.SaveConfig();
        var kept = Directory.GetFiles(Backup.Folder, "Automatic *.zip").OrderBy(x => x).ToList(); var stamp = File.GetLastWriteTimeUtc(kept.Last());
        Check(kept.Count == 14 && Backup.Read(kept.Last()).Config.Groups[0].Name == "Newer", "the first change of a day keeps the groups as they were, and old copies go");
        app.Config.Groups[0].Name = "Edited again"; app.SaveConfig(); Check(File.GetLastWriteTimeUtc(kept.Last()) == stamp, "later changes that day leave that copy alone");

        // Switches.
        var again = Store.Load(); Check(!again.NoHotkeys && !again.NoBadges && !again.NoGestures && !again.NoUpdateCheck && !File.ReadAllText(Store.ConfigFile).Contains("NoHotkeys"), "everything is on unless it was switched off");
        set.Gestures.IsChecked = false; set.UpdateSwitch.IsChecked = false; again = Store.Load(); Check(again.NoGestures && again.NoUpdateCheck && !again.NoHotkeys, "switching something off is saved");
        set.Gestures.IsChecked = true; Check(!Store.Load().NoGestures, "and on again");
        set.Close(); mgr.Close(); foreach (var x in app.Config.Groups) Shortcuts.Unpublish(x); app.Stacker.Dispose();
        NewVersions(app);
    }

    private static void NewVersions(App app)
    {
        Console.WriteLine("Updates");
        var built = typeof(Group).Assembly.Location; var now = Updates.Current; var old = new Version(1, 0, 0);
        byte[] Zip(byte[] exe, string name = "TaskStack.exe") { var m = new MemoryStream(); using (var z = new System.IO.Compression.ZipArchive(m, System.IO.Compression.ZipArchiveMode.Create, true)) using (var s = z.CreateEntry(name).Open()) s.Write(exe, 0, exe.Length); return m.ToArray(); }
        string Sha(byte[] b) { using (var h = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(h.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }
        byte[] file = Zip(File.ReadAllBytes(built)); string Url(Version v) => $"https://github.com/lighting8282/TaskStack/releases/download/v{v}/TaskStack-{v}.zip";
        string Answer(string tag, string url, string digest, string more = "") => "{\"tag_name\":\"" + tag + "\"," + more + "\"assets\":[{\"name\":\"other.txt\",\"browser_download_url\":\"https://example.com/x\"},{\"name\":\"a\",\"browser_download_url\":\"" + url + "\",\"digest\":\"" + digest + "\"}]}";
        string reply = null; var asked = new List<string>(); var real = Updates.Get;
        Updates.Get = (u, max) => { asked.Add(u); return u.StartsWith("https://api.github.com/") ? System.Text.Encoding.UTF8.GetBytes(reply) : file; };
        try
        {
            reply = Answer("v" + now, Url(now), "sha256:" + Sha(file));
            var u = Updates.Check(old); Check(u != null && u.Version == now && asked.Count == 1, "a newer version is noticed: " + now);
            Check(Updates.Check(now) == null && Updates.Check(new Version(99, 0, 0)) == null, "the same or an older one isn't offered");
            reply = Answer("v" + now, Url(now), "sha256:" + Sha(file), "\"prerelease\":true,"); Check(Updates.Check(old) == null, "nor is a test version");
            reply = Answer("v" + now, "https://example.com/TaskStack-" + now + ".zip", "sha256:" + Sha(file)); Check(Updates.Check(old) == null, "nor a file from anywhere else");
            reply = Answer("v" + now, Url(now), ""); Check(Updates.Check(old) == null, "nor one without a checksum");
            var exe = Updates.Download(u); Check(File.ReadAllBytes(exe).SequenceEqual(File.ReadAllBytes(built)) && exe.StartsWith(Store.Home), "the download is unpacked in TaskStack's folder");
            bool Refused(byte[] bytes, Version v, string sum = null) { file = bytes; try { Updates.Download(new Updates.Update { Version = v, Url = Url(v), Sha256 = sum ?? Sha(bytes) }); return false; } catch (InvalidDataException) { return true; } }
            var good = file;
            Check(Refused(good.Concat(new byte[] { 1 }).ToArray(), now, Sha(good)), "a download that was tampered with is refused");
            Check(Refused(good, new Version(9, 9, 9)) && !File.Exists(exe), "so is a program of another version");
            Check(Refused(Zip(File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "whoami.exe"))), now) && Refused(Zip(new byte[9], "x.exe"), now), "and another program");
            file = good; Updates.CleanUp(); Check(!Directory.Exists(Path.Combine(Store.Home, "Update")), "leftovers are cleaned up");

            // Through the window.
            app = AppWith(Group.Create("U")); app.ShowManager(null); Pump(200);
            typeof(App).GetProperty("Update", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(app, u); app.Manager.ShowUpdate(); string ran = null; app.RunUpdate = x => ran = x; Pump(100);
            Check(app.Manager.UpdateBar.IsVisible && app.Manager.UpdateText.Text.Contains(now.ToString()), "the window offers it"); Shot(app.Manager, "manager-update.png");
            Click(app.Manager.UpdateButton); for (int i = 0; i < 40 && ran == null; i++) Pump(50); Check(ran != null && File.Exists(ran), "Update downloads and runs it");
            file = good.Take(100).ToArray(); ran = null; Click(app.Manager.UpdateButton); Pump(500); Check(ran == null && app.Manager.UpdateText.Text.StartsWith("The update didn\u2019t work"), "a bad download says so and runs nothing"); app.Manager.Close();
            app.Stacker.Dispose();
        }
        finally { Updates.Get = real; Updates.CleanUp(); }
    }

    /// <summary>Asks the real GitHub for the newest release and checks its download. Installs nothing.</summary>
    private static int RealUpdate()
    {
        if (Environment.GetEnvironmentVariable("TASKSTACK_HOME") == null) { Console.WriteLine("Set TASKSTACK_HOME to a scratch folder first."); return 1; }
        var u = Updates.Check(new Version(1, 0, 0)); Console.WriteLine("newest: " + u?.Version + "; compared with this build: " + (Updates.Check(Updates.Current)?.Version.ToString() ?? "nothing newer"));
        var exe = Updates.Download(u); Console.WriteLine("downloaded and checked: " + FileVersionInfo.GetVersionInfo(exe).FileVersion); Updates.CleanUp(); return 0;
    }
}
