using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TaskStack;

internal static partial class Tests
{
    private static int _redraws;
    private static void StandInPins() => Shortcuts.RedrawTaskbar = () => _redraws++;

    /// <summary>A taskbar with exactly these items, in the test's own corner of the registry.</summary>
    private static void SetBar(params string[] items)
    {
        byte[] Sized(byte[] b) => BitConverter.GetBytes((uint)b.Length).Concat(b).ToArray();
        var ids = items.Select(Pins.IdOf).ToList(); if (ids.Contains(null)) throw new Exception("an item for the test is missing");
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(PinnedBar.Key)) { k.SetValue("Favorites", ids.SelectMany(x => new byte[] { 0 }.Concat(Sized(x))).Concat(new byte[] { 0xFF }).ToArray()); k.SetValue("FavoritesResolve", ids.SelectMany(x => Sized(new byte[] { 1, 2, 3 })).ToArray()); }
    }
    /// <summary>The short names of what's on a taskbar, in order.</summary>
    private static string[] NamesOn(PinnedBar p) => PinnedBar.Items(p.Order, 1).Select(x => Pins.NameOf(x.Skip(5).ToArray())).Select(n => n.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(n) : n.Substring(n.LastIndexOf('\\') + 1).Split('!')[0]).ToArray();
    private const string SettingsId = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    private static void PinButtons()
    {
        Console.WriteLine("Group buttons and what deleting leaves");
        string sys = Environment.SystemDirectory; foreach (var f in Directory.GetFiles(Store.PinnedDir)) File.Delete(f);
        Member Exe(string name, string file) => new Member { Name = name, Launch = Path.Combine(sys, file), Exe = Path.Combine(sys, file) }; string Pin(string n) => Path.Combine(Store.PinnedDir, n + ".lnk");
        var map = Exe("Character Map", "charmap.exe"); var set = new Member { Name = "Settings", Launch = @"shell:AppsFolder\" + SettingsId, AppId = SettingsId };
        var tmp = Path.Combine(_out, "Odd name.lnk"); var oddExe = Exe("Odd name", "cmd.exe"); oddExe.Args = "/k title odd"; Shortcuts.WriteFor(oddExe, tmp); var odd = Catalog.Adopt(Catalog.FromFile(tmp));
        var g = Group.Create("Tools"); g.Members.AddRange(new[] { map, odd, set }); var other = Group.Create("Other"); other.Members.Add(Exe("Notepad", "notepad.exe"));
        var app = AppWith(g, other); app.SaveConfig(); var opened = new List<string>(); StandInShell(opened); app.ShowManager(null); Pump(200); var m = app.Manager;
        PinGroup(g); PinGroup(other); Shortcuts.WriteFor(Exe("First", "dfrgui.exe"), Pin("First")); SetBar(Pin("First"), Pin("Tools"), Pin("Other")); _redraws = 0; Shortcuts.Publish(g); Check(_redraws == 0, "nothing changed, so the taskbar isn't redrawn");
        void Delete(bool? split) => Wait(m.DeleteGroup(split).ContinueWith(t => { t.GetAwaiter().GetResult(); return ""; })); void Undo() => Wait(m.UndoDelete().ContinueWith(t => { t.GetAwaiter().GetResult(); return ""; })); string On() => string.Join(", ", NamesOn(PinnedBar.Read()));

        // Removing an app.
        string Icon() => Shortcuts.IconSource(Shortcuts.PinOf(g), out _); var was = Icon(); m.Select(g.Id); g.Members.Remove(odd); app.Changed(g); Pump(400);
        Check(Icon() != was && File.Exists(Icon()) && _redraws == 1, "removing an app gives the button a new picture, and the taskbar is told to show it"); g.Members.Insert(1, odd); app.Changed(g); Pump(400); Check(Icon() == was && _redraws == 2, "and so does putting it back");

        // Asking.
        var ask = new DeleteWindow(g); ask.Show(); Pump(200); Check(ask.Ask.Text == "Delete \u201CTools\u201D?" && ask.SplitNote.Text == "Its 3 apps get their own buttons again.", "it asks what to leave on the taskbar"); Shot(ask, "delete.png"); Theme.Apply(ask, true); Pump(50); Shot(ask, "delete-light.png"); ask.Close();
        ask = new DeleteWindow(Group.Create("Empty")); ask.Show(); Pump(100); Check(!ask.SplitButton.IsVisible && ask.NothingButton.IsFocused, "an empty group has nothing to split"); ask.Close();

        // Splitting.
        var whole = PinnedBar.Read(); m.Select(g.Id); Delete(true); var now = PinnedBar.Read();
        Check(On() == "First, Character Map, Odd name, windows.immersivecontrolpanel_cw5n1h2txyewy, Other", "splitting puts the apps where the group was, in its order, with their plain names: " + On());
        Check(_starts == 1 && _started.SameAs(now) && now.Count == 5 && now.Files.Count == 4 && opened.Count == 1, "Explorer is restarted once, finds the new list, and the folder that closed is opened again");
        Check(PinnedBar.Items(now.Order, 1)[0].SequenceEqual(PinnedBar.Items(whole.Order, 1)[0]) && PinnedBar.Items(now.Order, 1)[4].SequenceEqual(PinnedBar.Items(whole.Order, 1)[2]), "the other icons are left exactly as they were");
        var note = Path.Combine(_out, "note.lnk"); File.WriteAllBytes(note, PinnedBar.Items(now.Resolve, 0)[1].Skip(4).ToArray()); Check(Shortcuts.Read(note)?.Target.EndsWith("Character Map.lnk", StringComparison.OrdinalIgnoreCase) == true, "Windows' note on finding a new icon leads to it");
        var link = Shortcuts.Read(Pin("Odd name")); Check(link.Args == "/k title odd" && link.Target.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase), "a shortcut with options keeps them"); Check(Shortcuts.Read(Pin("Character Map")).Target.Equals(map.Launch, StringComparison.OrdinalIgnoreCase), "an app without a shortcut gets one");
        Check(m.UndoBar.IsVisible && m.UndoText.Text == "Deleted Tools" && m.UndoButton.IsVisible && m.IsEnabled && Store.Load().Groups.Count == 1, "and the group is gone"); Shot(m, "deleted.png");
        Undo(); Check(PinnedBar.Read().SameAs(whole) && _starts == 2 && Store.Load().Groups[0].Id == g.Id && File.Exists(Icon()) && !m.UndoBar.IsVisible, "Undo puts everything back to the last byte");

        // Explorer throws out shortcuts without these two notes, and doesn't say so.
        var made = Pins.IdOf(Pin("First")); var uni = System.Text.Encoding.Unicode; int Has(byte[] b, string s) { var x = uni.GetBytes(s + "\0"); for (int i = 0; i <= b.Length - x.Length; i++) if (b.Skip(i).Take(x.Length).SequenceEqual(x)) return i; return -1; }
        Check(Has(made, @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\dfrgui.exe") > 0 && Has(made, "UserPinned") > 0 && Pins.NameOf(made).EndsWith("First.lnk") && Has(Pins.LinkTo(made), "UserPinned") > 0, "a shortcut's record says which app it is and that the user pinned it"); Check(Has(Pins.IdOf(Pin("Tools")), g.AppId) > 0, "and a group's says which group"); var host = Path.Combine(_out, "host.lnk"); Shortcuts.WriteFor(Exe("Console", "mmc.exe"), host); Check(Pins.IdOf(host) == null, "a program Windows has no taskbar name for can't be pinned");
        var keep = Shell.Restart; int shown = 0; Shell.Restart = e => { e(); if (++shown == 1) { var b = PinnedBar.Read(); var o = PinnedBar.Items(b.Order, 1); var r = PinnedBar.Items(b.Resolve, 0); o.RemoveAt(2); r.RemoveAt(2); b.Files.Remove("Odd name.lnk"); b.Order = o.SelectMany(x => x).Concat(new byte[] { 0xFF }).ToArray(); b.Resolve = r.SelectMany(x => x).ToArray(); b.Put(); } return true; };
        m.Select(g.Id); Delete(true); Check(shown == 2 && PinnedBar.Read().SameAs(whole) && app.Config.Groups[0] == g && Store.Load().Groups.Count == 2 && m.UndoText.Text.Contains("old taskbar was put back") && !m.UndoButton.IsVisible && m.IsEnabled, "if Windows drops one of the icons, the old taskbar and the group come back: " + m.UndoText.Text); Shell.Restart = keep;

        // Leaving nothing.
        m.Select(g.Id); Delete(false); Check(On() == "First, Other" && PinnedBar.Read().Files.Count == 2, "the other choice leaves no icons"); Undo(); Check(PinnedBar.Read().SameAs(whole), "and can be undone too");

        // Apps that have their own button already, a name that's taken, and apps that can't get one.
        File.Copy(tmp, Pin("Odd name")); Shortcuts.WriteFor(Exe("x", "dfrgui.exe"), Pin("Character Map")); SetBar(Pin("Odd name"), Pin("Tools"), @"shell:AppsFolder\" + SettingsId, Pin("Character Map")); var gone = Exe("Gone", "no-such-program.exe"); g.Members.Add(gone); app.Changed(g); Pump(300); var busy = PinnedBar.Read();
        m.Select(g.Id); Delete(true); Check(On() == "Odd name, Character Map (2), windows.immersivecontrolpanel_cw5n1h2txyewy, Character Map" && m.UndoText.Text.EndsWith("put on the taskbar: Gone"), "apps with their own button keep that one, a taken name gets a number, and it says which app couldn't be put back: " + On()); Undo(); Check(PinnedBar.Read().SameAs(busy), "Undo leaves the buttons that were there before");
        var kept = g.Members.ToList(); g.Members.Clear(); g.Members.Add(gone); m.Select(g.Id); int n = _starts; Delete(true); Check(app.Config.Groups.Contains(g) && _starts == n && PinnedBar.Read().Files.ContainsKey("Tools.lnk") && m.UndoText.Text.Contains("None of its apps") && !m.UndoButton.IsVisible, "if none of them can be put back, nothing happens and it says so"); g.Members.Clear(); g.Members.AddRange(kept);

        // When it can't be done.
        SetBar(Pin("Tools"), Pin("Other")); foreach (var x in new[] { "Odd name", "Character Map", "First" }) File.Delete(Pin(x)); app.Changed(g); Pump(300); whole = PinnedBar.Read(); m.Select(g.Id); n = _starts;
        Shell.Obstacle = () => "Files are being copied."; Delete(true); Check(app.Config.Groups[0] == g && PinnedBar.Read().SameAs(whole) && _starts == n && m.UndoText.Text == "The group wasn\u2019t deleted. Files are being copied.", "while files are being copied it waits, and leaves no trace: " + m.UndoText.Text); Shell.Obstacle = () => null;
        var restart = Shell.Restart; Shell.Restart = e => throw new System.ComponentModel.Win32Exception("Access denied"); Delete(true); Check(app.Config.Groups[0] == g && Store.Load().Groups.Count == 2 && PinnedBar.Read().SameAs(whole) && m.IsEnabled && !app.Switching, "if Explorer can't be restarted, the taskbar and the group are put back"); Shell.Restart = restart;
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(PinnedBar.Key)) k.SetValue("FavoritesResolve", new byte[] { 9, 9 }); Delete(true); Check(app.Config.Groups[0] == g && Directory.GetFiles(Store.PinnedDir).Length == 2 && _starts == n, "a list that isn't understood is left alone"); whole.Put();
        Delete(true); File.Delete(Pin("Odd name")); Undo(); Check(app.Config.Groups[0] == g && m.UndoText.Text.Contains("Your taskbar has changed since") && File.Exists(Pin("Character Map")), "if the taskbar was changed since, Undo brings back the group but doesn't overwrite it"); whole.Put();

        // A group that isn't pinned, and the button of one that's gone.
        var loose = Group.Create("Loose"); app.Config.Groups.Add(loose); app.SaveConfig(); m.Reload(); m.Select(loose.Id); n = _starts; Delete(null); Check(!app.Config.Groups.Contains(loose) && _starts == n, "a group that isn't pinned is simply deleted"); Undo(); Check(app.Config.Groups.Contains(loose) && _starts == n, "and brought back");
        app.Config.Groups.Remove(g); app.SaveConfig(); int asked = 0; string told = null; app.Tell = t => told = t; app.Confirm = t => { asked++; return false; }; app.Run(new[] { "--group", g.Id }); Check(asked == 1 && On() == "Tools, Other", "clicking the button of a deleted group offers to remove it"); app.Confirm = t => true; app.Run(new[] { "--group", g.Id }); Until(() => _starts > n && !app.Switching); Check(On() == "Other" && told == null, "and does");
        Check(PinnedBar.Of(App.LastBar).Count == 2, "the taskbar from before is kept"); m.Close(); foreach (var x in app.Config.Groups) Shortcuts.Unpublish(x); app.Stacker.Dispose();
    }

    private static void Progress()
    {
        using (var f = new System.Windows.Forms.Form { ShowInTaskbar = false })
        {
            var s = new System.Text.StringBuilder(200); var h = f.Handle; Native.GetClassName(h, s, 200); var w = Stopwatch.StartNew();
            Check(!Shell.Busy("No such window") && w.ElapsedMilliseconds < 500, "no copy is running without a progress window"); Check(!Shell.Busy(s.ToString()), "nor when Explorer only kept a hidden one");
            var late = new Thread(() => { Thread.Sleep(600); f.BeginInvoke(new Action(f.Show)); }); late.Start(); bool? seen = null; var ask = new Thread(() => seen = Shell.Busy(s.ToString())); ask.Start(); Until(() => seen != null); Check(seen == true, "but one that's about to appear counts"); Check(Shell.Busy(s.ToString()), "and so does one on screen");
        }
    }

    private static void Sliding()
    {
        Console.WriteLine("Dragging an icon along the taskbar");
        foreach (var f in Directory.GetFiles(Store.PinnedDir)) File.Delete(f);
        string sys = Environment.SystemDirectory; Native.POINT P(int x, int y) => new Native.POINT { X = x, Y = y };
        string map = Path.Combine(sys, "charmap.exe"), pad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        Shortcuts.WriteFor(new Member { Name = "Character Map", Launch = map, Exe = map }, Path.Combine(Store.PinnedDir, "Character Map.lnk"));
        var g = Group.Create("Games"); g.Members.Add(new Member { Name = "Notepad", Launch = pad, Exe = pad }); var app = AppWith(g); app.SaveConfig(); PinGroup(g);
        var area = new Native.RECT { Left = 0, Top = 500, Right = 1000, Bottom = 540 }; TaskbarButton B(string id, int i, int w = 48) => new TaskbarButton { AppId = id, Name = id, Bar = area, Rect = new Native.RECT { Left = 100 + i * 48, Top = 500, Right = 100 + i * 48 + w, Bottom = 540 } };
        var row = new List<TaskbarButton> { B(map, 0), B("b", 1), B(g.AppId, 2), B("c", 3), B("d", 4) }; int Mid(int i) => 124 + i * 48;

        Check(TaskbarClicks.Row(row, row[1])?.Count == 5 && TaskbarClicks.Row(row.Concat(new[] { B("wide", 5, 160) }).ToList(), row[1]) == null, "icons in one row are ours; buttons with names are left to the taskbar");
        var two = B("e", 1); two.Rect.Top += 40; two.Rect.Bottom += 40; Check(TaskbarClicks.Row(row.Concat(new[] { two }).ToList(), row[1]) == null && TaskbarClicks.Row(new List<TaskbarButton> { row[0] }, row[0]) == null && TaskbarClicks.Row(row, B("gone", 9)) == null, "so are several rows");
        Check(TaskbarClicks.Slot(row, row[0], P(Mid(3) + 20, 520)) == 3 && TaskbarClicks.Slot(row, row[0], P(5000, 520)) == 4 && TaskbarClicks.Slot(row, row[0], P(-50, 520)) == 0, "the nearest place counts, also past the ends");

        Check(TaskbarClicks.Over(row, row[0], P(Mid(3) - 12, 520)) == row[3] && TaskbarClicks.Over(row, row[0], P(Mid(3) + 12, 520)) == row[3] && TaskbarClicks.Over(row, row[0], P(Mid(3) + 14, 520)) == null && TaskbarClicks.Over(row, row[0], P(Mid(2), 520)) == null && TaskbarClicks.Over(row, row[0], P(Mid(0), 520)) == null && TaskbarClicks.Over(row, row[0], P(5000, 520)) == null, "the middle of another app's icon is on it; the edges, a group and the icon itself aren't");
        int Goal(int i, int x) => TaskbarClicks.Goal(row, row[i], P(x, 520)); Check(Goal(0, Mid(3) - 16) == 2 && Goal(0, Mid(3) + 16) == 3 && Goal(3, Mid(1) - 16) == 1 && Goal(3, Mid(1) + 16) == 2 && Goal(2, Mid(1) + 16) == 2 && Goal(2, 5000) == 4 && Goal(2, -50) == 0, "between two icons it goes exactly there, from either side");

        var clicks = app.WatchTaskbar(false); var slid = new List<string>(); int handed = 0, clicked = 0; bool esc = false;
        clicks.RowOf = b => TaskbarClicks.Row(row, b); clicks.ReplaySlide = (a, b) => { lock (slid) slid.Add(a.X + ">" + b.X); }; clicks.Replay = (a, b) => handed++; clicks.ReplayLeft = p => clicked++; clicks.EscapeDown = () => esc; clicks.TargetAt = p => TaskbarClicks.FindTarget(row, p, new[] { g.AppId }); clicks.AppAt = p => TaskbarClicks.FindApp(row, p);
        object Private(string f) => typeof(App).GetField(f, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app); DragLabel Label() => (DragLabel)Private("_label"); DropLine Line() => (DropLine)Private("_line");
        void On(Action a) { var done = new ManualResetEvent(false); clicks.Post(() => { a(); done.Set(); }); done.WaitOne(); }
        void Press(int i, int y = 520) => On(() => clicks.Hold(row[i], P(Mid(i), y), false)); void Move(int x, int y = 520) { On(() => clicks.Mouse(0x200, P(x, y))); } void Up(int x, int y = 520) { On(() => clicks.Mouse(0x202, P(x, y))); Pump(200); }

        Press(1); Move(Mid(1) + 20); Move(Mid(3) + 16); Pump(300); Check(Label()?.Text == "Move here, or drop on a group or app" && Line()?.IsVisible == true && handed == 0, "sideways, a label and a line show where it would go");
        var h = new System.Windows.Interop.WindowInteropHelper(Line()).Handle; Native.GetWindowRect(h, out var at); Check(at.Left <= 292 && at.Right >= 292 && at.Top == 500 && at.Bottom == 540, "the line is past the icon it would land behind (" + at.Left + "-" + at.Right + ")");
        Up(Mid(3) + 16); Check(slid.SequenceEqual(new[] { Mid(1) + ">" + Mid(3) }) && Label() == null && Line() == null && g.Members.Count == 1 && clicked == 0 && !clicks.Holding, "letting go has the taskbar move it there");
        Press(3); Move(Mid(3) - 20); Move(Mid(1) - 16); Pump(100); Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(Line()).Handle, out at); Up(Mid(1) - 16); Check(slid.Last() == Mid(3) + ">" + Mid(1) && at.Left <= 148 && at.Right >= 148, "and the other way");
        slid.Clear(); Press(1); Move(Mid(1) + 20); Move(Mid(1) + 2); Pump(100); Check(Line()?.IsVisible != true, "over its own place there's no line"); Up(Mid(1) + 2); Check(slid.Count == 0 && clicked == 0, "and letting go there does nothing");

        Press(0); Move(Mid(0) + 20); Move(Mid(1)); Move(Mid(2)); Pump(300); Check(Label().Text == "Add to Games" && Line()?.IsVisible != true, "over a group it offers to add it"); var l = Label(); Up(Mid(2)); Pump(300);
        Check(g.Members.Count == 2 && g.Members[1].Name == "Character Map" && slid.Count == 0 && handed == 0 && clicked == 0, "letting go there puts it in the group"); Check(l.Text == "Added Character Map to Games. You can unpin its own button now." && File.Exists(Path.Combine(Store.PinnedDir, "Character Map.lnk")), "and says its own icon can be unpinned: " + l.Text); Check(File.Exists(g.Members[1].Launch), "the group keeps its own copy of the shortcut");

        Press(1); Move(Mid(1) + 20, 515); Move(Mid(3) + 16, 485); Up(Mid(3) + 16, 485); Check(slid.SequenceEqual(new[] { Mid(1) + ">" + Mid(3) }), "drifting a little off the taskbar doesn't matter");
        slid.Clear(); Press(1); Move(Mid(1) + 20); Move(Mid(1) + 30, 400); Pump(200); Check(Label().Text == "Drop on a group or another app", "lifting it well clear is the same as pulling it off"); Move(Mid(3), 520); Up(600, 300); Check(slid.Count == 0 && app.Config.Groups.Count == 1, "so letting go elsewhere then cancels");
        Press(1); Move(Mid(1) + 20); Move(Mid(3)); esc = true; Move(Mid(3) + 1); Pump(100); esc = false; Check(Label() == null && Line() == null, "Esc calls it off"); Up(Mid(3)); Check(slid.Count == 0 && clicked == 0 && !clicks.Holding, "and nothing moves");
        Press(2); Move(Mid(2) + 20); Up(Mid(3)); Check(handed == 1 && slid.Count == 0, "a group itself is still moved by the taskbar");

        // While the taskbar is being shown the drag, the hand on the mouse must not get in between.
        var go = new ManualResetEvent(false); clicks.ReplaySlide = (a, b) => go.WaitOne(); Press(1); Move(Mid(1) + 20); Move(Mid(3) + 16); Up(Mid(3) + 16); bool moveKept = false, downKept = false, upKept = false, after = true;
        On(() => { moveKept = clicks.Mouse(0x200, P(300, 520)); downKept = clicks.Mouse(0x201, P(300, 520)); upKept = clicks.Mouse(0x202, P(300, 520)); }); go.Set(); Pump(200); On(() => after = clicks.Mouse(0x200, P(300, 520))); Check(moveKept && downKept && upKept && !after, "real movements wait until the icon is in its place, and no longer");
        clicks.Dispose(); Shortcuts.Unpublish(g); app.Stacker.Dispose();
    }

    /// <summary>Dropping one icon on another: the question, both answers, and what's left when it can't be done.</summary>
    private static void Grouping()
    {
        Console.WriteLine("Dropping an icon on another to make a group");
        foreach (var f in Directory.GetFiles(Store.PinnedDir)) File.Delete(f); string sys = Environment.SystemDirectory; string Pin(string n) => Path.Combine(Store.PinnedDir, n + ".lnk"); var opened = new List<string>(); StandInShell(opened); OfferWindow.CalledOff = w => false;
        foreach (var (n, f) in new[] { ("First", "dfrgui.exe"), ("Character Map", "charmap.exe"), ("Steps", "psr.exe"), ("Last", "msinfo32.exe") }) Shortcuts.WriteFor(new Member { Name = n, Launch = Path.Combine(sys, f), Exe = Path.Combine(sys, f) }, Pin(n));
        var old = Group.Create("Old"); old.Members.Add(new Member { Name = "Notepad", Launch = Path.Combine(sys, "notepad.exe"), Exe = Path.Combine(sys, "notepad.exe") }); var app = AppWith(old); app.SaveConfig(); PinGroup(old);
        SetBar(Pin("First"), Pin("Character Map"), Pin("Old"), Pin("Steps"), @"shell:AppsFolder\" + SettingsId, Pin("Last")); string On() => string.Join(", ", NamesOn(PinnedBar.Read())); var whole = PinnedBar.Read();
        Check(PinnedBar.Items(whole.Order, 1).Select(x => Pins.NoteIn(x.Skip(5).ToArray(), 0x1D)).SequenceEqual(new[] { Pins.AppIdOf(Pin("First")), Pins.AppIdOf(Pin("Character Map")), old.AppId, Pins.AppIdOf(Pin("Steps")), null, Pins.AppIdOf(Pin("Last")) }) && Pins.NoteIn(new byte[0], 0x1D) == null && Pins.NoteIn(new byte[] { 9, 0, 1, 2 }, 0x1D) == null, "the app a pinned icon belongs to can be read back");
        var other = app.NewProfile(); var mine = app.Config.Profiles.First(x => x != other); Wait(app.SwitchTo(mine)); mine.Name = "Work"; app.SaveConfig(); whole = PinnedBar.Read(); _starts = 0; opened.Clear();

        var area = new Native.RECT { Left = 0, Top = 500, Right = 1000, Bottom = 540 }; TaskbarButton B(string id, string name, int i) => new TaskbarButton { AppId = id, Name = name, Bar = area, Rect = new Native.RECT { Left = 100 + i * 48, Top = 500, Right = 148 + i * 48, Bottom = 540 } };
        var row = new List<TaskbarButton> { B(Pins.AppIdOf(Pin("First")), "First", 0), B(Pins.AppIdOf(Pin("Character Map")), "Character Map", 1), B(old.AppId, "Old", 2), B(Pins.AppIdOf(Pin("Steps")), "Steps", 3), B(SettingsId, "Settings", 4), B(Pins.AppIdOf(Pin("Last")), "Last", 5), B("No.Such.App", "Mystery", 6) }; int Mid(int i) => 124 + i * 48; Native.POINT P(int x, int y) => new Native.POINT { X = x, Y = y };
        var clicks = app.WatchTaskbar(false); var slid = new List<string>(); clicks.RowOf = b => TaskbarClicks.Row(row, b); clicks.ReplaySlide = (a, b) => { lock (slid) slid.Add(a.X + ">" + b.X); }; clicks.TargetAt = p => null; clicks.AppAt = p => TaskbarClicks.FindApp(row, p); clicks.EscapeDown = () => false;
        object Private(string f) => typeof(App).GetField(f, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app); OfferWindow Offer() => (OfferWindow)Private("_offer"); DragLabel Label() => (DragLabel)Private("_label"); DragLabel Said() => (DragLabel)Private("_note"); DropLine Line() => (DropLine)Private("_line");
        void Post(Action a) { var done = new ManualResetEvent(false); clicks.Post(() => { a(); done.Set(); }); done.WaitOne(); } void Drag(int i, int to, bool drop = true) { Post(() => { clicks.Hold(row[i], P(Mid(i), 520), false); clicks.Mouse(0x200, P(Mid(i) + (to > i ? 20 : -20), 520)); clicks.Mouse(0x200, P(Mid(to) + 5, 520)); }); Pump(400); if (drop) { Post(() => clicks.Mouse(0x202, P(Mid(to) + 5, 520))); Pump(400); } }
        void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); } void Made() { Until(() => !app.Switching && Said()?.Text.StartsWith("Making") != true); Pump(200); }

        // While dragging, and the question.
        Drag(3, 1, false); Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(Line()).Handle, out var tint); Check(Label().Text == "Make a group with Character Map" && Line().IsVisible && Line().Opacity < 0.5 && tint.Left == 148 && tint.Right == 196, "holding it on another icon lights that one up: " + Label().Text); Post(() => clicks.Mouse(0x202, P(Mid(1) + 5, 520))); Pump(400);
        var o = Offer(); Check(o?.IsVisible == true && o.Ask.Text == "Make a group of Character Map and Steps?" && o.About.Text.Contains("your profile \u201CWork\u201D") && o.MoveButton.IsVisible && Label() == null && Line() == null && slid.Count == 0 && app.Config.Groups.Count == 1, "letting go asks first, and names the profile: " + o?.About.Text); Shot(o, "offer.png"); Theme.Apply(o, true); Pump(50); Shot(o, "offer-light.png");
        Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(o).Handle, out var at); Check(at.Bottom <= 500 || at.Top >= 540, "the question doesn't cover the taskbar");
        Click(o.CancelButton); Pump(200); Check(Offer() == null && app.Config.Groups.Count == 1 && slid.Count == 0 && PinnedBar.Read().SameAs(whole), "Cancel leaves everything as it was");
        Drag(3, 1); OfferWindow.CalledOff = w => true; Until(() => Offer() == null); OfferWindow.CalledOff = w => false; Check(Offer() == null && app.Config.Groups.Count == 1 && slid.Count == 0, "and so does clicking somewhere else");
        Drag(3, 1); Click(Offer().MoveButton); Pump(200); Check(slid.SequenceEqual(new[] { Mid(3) + ">" + Mid(1) }) && Offer() == null && app.Config.Groups.Count == 1, "it can also just be moved there");
        slid.Clear(); Drag(3, 6); Check(Offer() == null && slid.SequenceEqual(new[] { Mid(3) + ">" + Mid(6) }) && app.Config.Groups.Count == 1, "an app that can't be identified is only moved past"); slid.Clear();
        Drag(3, 1); var first = Offer(); Drag(5, 0, false); Check(!first.IsVisible && Offer() == null, "starting another drag takes the question away"); Post(() => clicks.Mouse(0x204, P(Mid(0), 520))); Post(() => clicks.Mouse(0x202, P(Mid(0), 520))); Pump(200);

        // Making it.
        app.ShowManager(null); Pump(300); Drag(3, 1); Click(Offer().MakeButton); Made(); var g = app.Config.Groups.Last(); var now = PinnedBar.Read();
        Check(On() == "First, Character Map and Steps, Old, windows.immersivecontrolpanel_cw5n1h2txyewy, Last", "its button replaces both icons, in the place of the one it was dropped on: " + On());
        Check(_starts == 1 && now.Files.Count == 4 && !File.Exists(Pin("Steps")) && File.Exists(Pin("First")) && opened.Count == 1, "in one restart of Explorer"); Check(g.Name == "Character Map and Steps" && g.Members.Select(x => x.Name).SequenceEqual(new[] { "Character Map", "Steps" }) && g.Members.All(x => File.Exists(x.Launch) && !x.Launch.StartsWith(Store.PinnedDir)) && g.StackWindows && ButtonsWork(app.Config), "the group keeps its own copies of both shortcuts, and its button works");
        Check(Said().Text.StartsWith("Made the group \u201CCharacter Map and Steps\u201D") && app.Manager.GroupList.Items.Count == 2 && app.Manager.IsEnabled, "it says so, and an open TaskStack window lists it: " + Said().Text); Shot(Said(), "offer-made.png");
        var saved = Store.Load(); Check(saved.Groups.Count == 2 && saved.Profile == mine.Id && saved.Profiles.First(x => x.Id == other.Id).Groups.Count == 1 && PinnedBar.Of(mine.Id).SameAs(now), "it's saved in the profile in use and not in the other, and so is the taskbar");
        Check(Wait(app.SwitchTo(app.Config.Profiles.First(x => x.Id == other.Id))) == null && On() == "First, Character Map, Old, Steps, windows.immersivecontrolpanel_cw5n1h2txyewy, Last" && app.Config.Groups.Count == 1, "the other profile still has both icons: " + On());
        Check(Wait(app.SwitchTo(app.Config.Profiles.First(x => x.Id == mine.Id))) == null && On().Contains("Character Map and Steps, Old") && app.Config.Groups.Count == 2 && ButtonsWork(app.Config), "and coming back brings the group back");

        // Splitting it gives the icons back; a Store app; an app that's only open.
        g = app.Config.Groups.Last(); app.Manager.Select(g.Id); Wait(app.Manager.DeleteGroup(true).ContinueWith(x => { x.GetAwaiter().GetResult(); return ""; })); Check(On() == "First, Character Map, Steps, Old, windows.immersivecontrolpanel_cw5n1h2txyewy, Last", "deleting it can give both their icons back: " + On());
        Drag(1, 4); Click(Offer().MakeButton); Made(); Check(On() == "First, Steps, Old, Settings and Character Map, Last" && PinnedBar.Read().Files.Count == 5, "a Store app works too, and dragging to the right: " + On());
        var c = Pins.Gather(app.Config.Groups.Last(), B("Only.Open", "x", 0), row[0]); Check(NamesOn(c.After)[0] == "Settings and Character Map (2)" && c.After.Count == 5 && c.Added.Count == 1, "an app that isn't pinned has no icon to replace, so it takes the other's place"); c.Forget(); c = Pins.Gather(app.Config.Groups.Last(), B("Only.Open", "x", 0)); Check(NamesOn(c.After).Last() == "Settings and Character Map (2)" && c.After.Count == 6, "if neither is, it goes at the end"); c.Forget();

        // When it can't be done.
        var before = PinnedBar.Read(); int n0 = app.Config.Groups.Count, s0 = _starts; void Fails(string why, string what) { Drag(5, 0); Click(Offer().MakeButton); Made(); Check(app.Config.Groups.Count == n0 && Store.Load().Groups.Count == n0 && PinnedBar.Read().SameAs(before) && !app.Switching && Said().Text.StartsWith("The group wasn\u2019t made. ") && Said().Text.Contains(why) && Directory.GetFiles(Store.Dir("Shortcuts")).Length == n0, what + ": " + Said().Text); }
        Shell.Obstacle = () => "Files are being copied."; Fails("Files are being copied", "while files are being copied nothing changes"); Check(_starts == s0, "and Explorer isn't touched"); Shell.Obstacle = () => null;
        var restart = Shell.Restart; Shell.Restart = e => throw new System.ComponentModel.Win32Exception("Access denied"); Fails("Access denied", "if Explorer can't be restarted, it's all put back");
        int shown = 0; Shell.Restart = e => { e(); if (++shown == 1) Without(PinnedBar.Read(), 0, "First and Last.lnk").Put(); return true; }; Fails("old taskbar was put back", "if Windows drops the new button, both icons come back"); Check(shown == 2, "with a second restart"); Shell.Restart = restart;

        // Without profiles there's nothing to say about them, and where it goes.
        var plain = new OfferWindow(g, null, row[1], false, () => { }, null); plain.Show(); Pump(150); Check(!plain.About.Text.Contains("profile") && !plain.MoveButton.IsVisible, "without profiles it doesn't mention them"); plain.Close();
        var screen = new Native.RECT { Right = 1920, Bottom = 1080 }; TaskbarButton Side(int l, int t, int r, int b, int x, int y) => new TaskbarButton { Bar = new Native.RECT { Left = l, Top = t, Right = r, Bottom = b }, Rect = new Native.RECT { Left = x, Top = y, Right = x + 48, Bottom = y + 40 } }; string Spot(TaskbarButton b) { var p = OfferWindow.Position(b, screen, 330, 200, 8); return p.X + "," + p.Y; }
        Check(Spot(Side(0, 1040, 1920, 1080, 900, 1040)) == "759,832" && Spot(Side(0, 0, 1920, 40, 0, 0)) == "0,48" && Spot(Side(0, 0, 62, 1080, 7, 500)) == "70,420" && Spot(Side(1858, 0, 1920, 1080, 1865, 1040)) == "1520,880", "the question fits on the screen next to a taskbar on any side");
        app.Manager.Close(); clicks.Dispose(); foreach (var x in app.Config.Groups) Shortcuts.Unpublish(x); app.Stacker.Dispose();
    }

    /// <summary>
    /// Puts a made-up group on the REAL taskbar, changes it, deletes it both ways with the program's own code,
    /// and compares everything with how it was. Explorer restarts four times, so the taskbar comes and goes
    /// for about a minute. Ask first. Run: TaskStack.Tests.exe --live-pins shortFolder
    /// </summary>
    private static int LivePins(string folder, bool grouping = false)
    {
        _out = Path.GetFullPath(folder); var home = Path.Combine(_out, "home");
        if (!string.Equals(Store.Home, home, StringComparison.OrdinalIgnoreCase))
        {
            var psi = new ProcessStartInfo(Me, (grouping ? "--live-group" : "--live-pins") + " \"" + _out + "\"") { UseShellExecute = false }; psi.EnvironmentVariables["TASKSTACK_HOME"] = home; psi.EnvironmentVariables.Remove("TASKSTACK_PINNED"); psi.EnvironmentVariables.Remove("TASKSTACK_TASKBAND");
            using (var p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; }
        }
        Directory.CreateDirectory(home); SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var log = new StreamWriter(Path.Combine(_out, "live-pins.log")) { AutoFlush = true }; var screen = Console.Out; void Say(string s) { screen.WriteLine(s); log.WriteLine(s); } void Is(bool ok, string what) { Say((ok ? "  ok    " : "  FAIL  ") + what); if (ok) _passed++; else _failed++; }
        List<TaskbarButton> Bar() { try { return Taskbar.Buttons(Native.FindWindow("Shell_TrayWnd", null)); } catch (Exception) { return new List<TaskbarButton>(); } } List<string> Ids() => Bar().Select(b => b.AppId).ToList(); bool Till(Func<bool> ok, int ms = 6000) { var w = Stopwatch.StartNew(); while (w.ElapsedMilliseconds < ms) { if (ok()) return true; Thread.Sleep(150); } return ok(); }
        // Only ever the test's own button.
        byte[] Look(string id, string save = null) { var b = Bar().FirstOrDefault(x => x.AppId == id); if (b == null) return new byte[0]; using (var pic = new System.Drawing.Bitmap(b.Rect.Right - b.Rect.Left, b.Rect.Bottom - b.Rect.Top)) { using (var d = System.Drawing.Graphics.FromImage(pic)) d.CopyFromScreen(b.Rect.Left, b.Rect.Top, 0, 0, pic.Size); using (var s = new MemoryStream()) { pic.Save(s, System.Drawing.Imaging.ImageFormat.Png); if (save != null) File.WriteAllBytes(Path.Combine(_out, save), s.ToArray()); return s.ToArray(); } } }

        // How far two pictures are apart, on average per pixel (0 to 255), where either of them has something to show. 999 if one is missing.
        double Apart(byte[] a, byte[] b)
        {
            if (a.Length == 0 || b.Length == 0) return 999; using (var s = new MemoryStream(a)) using (var t = new MemoryStream(b)) using (var x = new System.Drawing.Bitmap(s)) using (var y = new System.Drawing.Bitmap(t))
            { if (x.Size != y.Size) return 999; double sum = 0; int n = 0; for (int i = x.Width / 2 - 12; i < x.Width / 2 + 12; i++) for (int j = x.Height / 2 - 12; j < x.Height / 2 + 12; j++) { var p = x.GetPixel(i, j); var q = y.GetPixel(i, j); sum += Math.Max(Math.Abs(p.R - q.R), Math.Max(Math.Abs(p.G - q.G), Math.Abs(p.B - q.B))); n++; } return sum / n; }
        }

        Say(grouping ? "Making a group of two icons on the real taskbar" : "Deleting a group on the real taskbar"); if (!PinnedBar.IsReal || Shell.Obstacle() is string) { Say("  FAIL  not now: " + Shell.Obstacle() + "\nnothing was changed"); return 1; }
        const string id = "00000000000b"; var was = PinnedBar.Read(); was.Save(id); var before = Ids(); var names = NamesOn(was); if (!PinnedBar.Of(id).SameAs(was) || before.Count < was.Count) { Say("  FAIL  no backup; nothing was changed"); return 1; } Say("  backup made in " + PinnedBar.Folder(id));
        string sys = Environment.SystemDirectory; Member Exe(string n, string f) => new Member { Name = n, Launch = Path.Combine(sys, f), Exe = Path.Combine(sys, f) }; var apps = new[] { Exe("Steps Recorder", "psr.exe"), new Member { Name = "Settings", Launch = @"shell:AppsFolder\" + SettingsId, AppId = SettingsId }, Exe("System Information", "msinfo32.exe") };
        string[] mine = { "Steps Recorder", SettingsId.Split('!')[0], "System Information" }; if (names.Intersect(mine).Any()) { Say("  FAIL  one of the test's apps is pinned already; nothing was changed"); return 1; }
        File.Copy(typeof(App).Assembly.Location, Store.Exe, true); var g = Group.Create("TaskStack test"); g.Members.AddRange(apps); var app = AppWith(g); app.SaveConfig(); var m = new ManagerWindow(app); var sw = Stopwatch.StartNew(); const int place = 3; string[] With(params string[] x) => names.Take(place).Concat(x).Concat(names.Skip(place)).ToArray();
        void Run(System.Threading.Tasks.Task t) => Wait(t.ContinueWith(x => { x.GetAwaiter().GetResult(); return ""; })); void Step(string what, string[] want, int buttons) { var got = NamesOn(PinnedBar.Read()); bool shown = Till(() => Ids().Count == buttons, 15000); Is(got.SequenceEqual(want) && shown, $"{what} ({sw.Elapsed.TotalSeconds:0} s)"); if (!got.SequenceEqual(want) || !shown) Say("        list: " + string.Join(", ", got) + "\n        buttons: " + Ids().Count + " instead of " + buttons); sw.Restart(); if (!got.SequenceEqual(want) || !shown) throw new Exception("stopped here, so the taskbar isn't restarted for nothing"); }
        // Explorer lines up the windows of apps that aren't pinned in a different order each time it starts.
        bool Steady(params string[] added) { var now = Ids().Where(x => !added.Contains(x)).ToList(); return now.Take(was.Count).SequenceEqual(before.Take(was.Count)) && now.Skip(was.Count).OrderBy(x => x).SequenceEqual(before.Skip(was.Count).OrderBy(x => x)); }
        Group made = null;
        try
        {
            if (grouping)
            {
                // Three icons of our own at the end, one of them a Store app. Then the first two become a group, with the program's own code and the real buttons.
                app.Config.Groups.Remove(g); var c = Pins.Replace(g, true); Run(app.PutBar(c.Before, c.After)); Step("three icons to work with", names.Concat(mine).ToArray(), before.Count + 3);
                var onto = Bar().First(b => b.AppId.EndsWith("psr.exe", StringComparison.OrdinalIgnoreCase)); var held = Bar().First(b => b.AppId == SettingsId); made = Group.Create("Steps Recorder and Settings"); made.Members.Add(Catalog.FromButton(onto, app.Stacker.OriginalAppId)); made.Members.Add(Catalog.FromButton(held, app.Stacker.OriginalAppId)); Is(made.Members[0]?.Name == "Steps Recorder" && made.Members[1]?.Name == "Settings", "both apps are recognised from their buttons");
                Run(app.MakeGroup(made, new TaskbarDrag { Button = held, Onto = onto, At = new Native.POINT { X = onto.Rect.Left, Y = onto.Rect.Top } })); Say("        it says: " + ((DragLabel)typeof(App).GetField("_note", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app))?.Text);
                Step("one button replaces both, in their place", names.Concat(new[] { "Steps Recorder and Settings", "System Information" }).ToArray(), before.Count + 2); Is(Till(() => Steady(Ids().Except(before).ToArray())) && Ids().Contains(made.AppId), "and nothing else moved"); Thread.Sleep(1500); Is(Look(made.AppId, "group.png").Length > 0, "it has a button with a picture"); Is(Store.Load().Groups.Any(x => x.Id == made.Id), "the group is saved");
                Run(app.PutBar(PinnedBar.Read(), was)); Step("and your own taskbar is put back", names, before.Count);
            }
            else {
            // Put the group among the others, the way the program will later take it off.
            Shortcuts.Publish(g); var pin = Path.Combine(Store.PinnedDir, g.Name + ".lnk"); File.Copy(Shortcuts.ShortcutOf(g), pin); var probe = new Group { Id = g.Id }; byte[] Sized(byte[] b) => BitConverter.GetBytes((uint)b.Length).Concat(b).ToArray();
            var all = PinnedBar.Read(); var o = PinnedBar.Items(all.Order, 1); var r = PinnedBar.Items(all.Resolve, 0); o.Insert(place, new byte[] { 0 }.Concat(Sized(Pins.IdOf(pin))).ToArray()); r.Insert(place, Sized(Pins.LinkTo(Pins.IdOf(pin))));
            var with = new PinnedBar { Order = o.SelectMany(x => x).Concat(new byte[] { 0xFF }).ToArray(), Resolve = r.SelectMany(x => x).ToArray(), Files = all.Files }; Run(app.PutBar(was, with)); Step("a new item in the list becomes a button", With("TaskStack test"), before.Count + 1); Is(Till(() => Steady(g.AppId)) && Ids().Contains(g.AppId), "and nothing else moved");

            Thread.Sleep(1500); var full = Look(g.AppId, "1-three-apps.png"); Is(full.Length > 0 && Look(g.AppId).SequenceEqual(full), "its picture is steady"); var redraw = Shortcuts.RedrawTaskbar; var odd = apps[2];
            // First the way it was, to be sure this is what went wrong. The message much later also gives a sure picture of two apps.
            Shortcuts.RedrawTaskbar = () => { }; g.Members.Remove(odd); Shortcuts.Publish(g); bool old = Till(() => Apart(Look(g.AppId), full) > 2, 3000); Say("        without the new message, the taskbar " + (old ? "did" : "didn't") + " show that an app was removed"); Shortcuts.RedrawTaskbar = redraw;
            redraw(); Is(Till(() => Apart(Look(g.AppId), full) > 2), "with it, it does"); Thread.Sleep(2500); var two = Look(g.AppId, "2-two-apps.png");
            // Then the way the program does it: the change and the message at once. More than 1500 ms means it took the second message.
            for (int round = 1; round <= 3; round++) foreach (bool add in new[] { true, false })
            {
                if (add) g.Members.Add(odd); else g.Members.Remove(odd); byte[] want = add ? full : two, other = add ? two : full; sw.Restart(); Shortcuts.Publish(g); bool right = Till(() => Apart(Look(g.AppId), want) < 10); var took = sw.ElapsedMilliseconds; var seen = Look(g.AppId, "3-round-" + round + (add ? "-added" : "-removed") + ".png");
                Native.GetCursorPos(out var mouse); Is(right, $"{(add ? "adding" : "removing")} an app shows within {took} ms (off by {Apart(seen, want):0.00}, from the other picture by {Apart(seen, other):0.00}{(Bar().Any(b => b.AppId == g.AppId && mouse.X >= b.Rect.Left && mouse.X < b.Rect.Right && mouse.Y >= b.Rect.Top && mouse.Y < b.Rect.Bottom) ? ", with the mouse on it" : "")})"); Thread.Sleep(round == 2 ? 200 : 2000);
            }
            g.Members.Add(odd); Shortcuts.Publish(g); sw.Restart();

            m.Select(g.Id); Run(m.DeleteGroup(true)); Say("        it says: " + m.UndoText.Text); Step("deleting it puts its three apps in its place", With(mine), before.Count + 3); Is(Till(() => Steady(Ids().Except(before).ToArray())), "and nothing else moved: " + string.Join(", ", Ids().Except(before)));
            Run(m.UndoDelete()); Step("Undo puts the group back", With("TaskStack test"), before.Count + 1);
            m.Select(g.Id); Run(m.DeleteGroup(false)); Step("deleting it with no icons left", names, before.Count);
            }
        }
        catch (Exception ex) { Say("  FAIL  " + ex); _failed++; }
        var end = PinnedBar.Read(); bool Same(PinnedBar p) => NamesOn(p).SequenceEqual(names) && p.Files.Count == was.Files.Count && was.Files.All(f => p.Files.TryGetValue(f.Key, out var b) && b.SequenceEqual(f.Value));
        if (!Same(end)) { Say("  FAIL  putting the backup back"); _failed++; Run(app.PutBar(end, was)); }
        Shortcuts.Unpublish(g); if (made != null) Shortcuts.Unpublish(made); app.Stacker.Dispose(); Is(Same(PinnedBar.Read()) && Till(() => Steady(), 15000), "all " + before.Count + " buttons and " + was.Files.Count + " saved shortcuts are as they were"); Say($"\n{_passed} passed, {_failed} failed"); log.Dispose(); return _failed;
    }
}
