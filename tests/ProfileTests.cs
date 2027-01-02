using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskStack;

internal static partial class Tests
{
    private static byte[] RealBar(string name) { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband")) return (byte[])k.GetValue(name); }
    private static T Refused<T>(Func<T> f) where T : class { try { return f(); } catch (InvalidDataException) { return null; } }

    /// <summary>The same taskbar without one of its items.</summary>
    private static PinnedBar Without(PinnedBar p, int item, string file = null)
    {
        byte[] Join(List<byte[]> l) => l.Where((x, i) => i != item).SelectMany(x => x).ToArray();
        var q = new PinnedBar { Order = Join(PinnedBar.Items(p.Order, 1)).Concat(new byte[] { 0xFF }).ToArray(), Resolve = Join(PinnedBar.Items(p.Resolve, 0)) };
        foreach (var f in p.Files.Where(f => f.Key != file)) q.Files[f.Key] = f.Value;
        return q;
    }

    private static void PinnedFormat()
    {
        Console.WriteLine("Reading and keeping the pinned icons (a copy of the real ones)");
        byte[] o = RealBar("Favorites"), r = RealBar("FavoritesResolve");
        var items = PinnedBar.Items(o, 1); Check(items.Count > 2 && items.SelectMany(x => x).Concat(new byte[] { 0xFF }).SequenceEqual(o) && PinnedBar.Items(r, 0).SelectMany(x => x).SequenceEqual(r), "the real list of " + items.Count + " icons is understood to the last byte"); Check(items.All(x => Pins.NoteIn(x.Skip(5).ToArray(), 0x1D)?.Length > 2), "and so is which app each of them belongs to");
        Check(Refused(PinnedBar.Read) == null, "shortcuts without a list are refused"); Directory.Move(Store.PinnedDir, Store.PinnedDir + "-aside"); Check(PinnedBar.Read().Count == 0, "a taskbar where nothing was ever pinned is fine"); Directory.Move(Store.PinnedDir + "-aside", Store.PinnedDir);
        var p = new PinnedBar { Order = o, Resolve = r }; foreach (var f in Directory.GetFiles(Store.PinnedDir)) p.Files[Path.GetFileName(f)] = File.ReadAllBytes(f);
        File.WriteAllText(Path.Combine(Store.PinnedDir, "desktop.ini"), "x"); p.Put(); var back = PinnedBar.Read(); Check(back.SameAs(p) && !back.Files.ContainsKey("desktop.ini"), "written and read back the same");
        var fewer = Without(p, 1, p.Files.Keys.First()); Check(fewer.Count == p.Count - 1 && !fewer.SameAs(p), "one icon fewer"); fewer.Put(); Check(PinnedBar.Read().SameAs(fewer) && File.Exists(Path.Combine(Store.PinnedDir, "desktop.ini")), "putting it there also removes the shortcut that isn't in it, and nothing else"); p.Put(); Check(PinnedBar.Read().SameAs(p), "and back");

        // Anything that isn't as expected must be refused, never half used.
        PinnedBar Bad(byte[] a, byte[] b) => Refused(() => { var q = new PinnedBar { Order = a, Resolve = b }; q.Check(); return q; });
        Check(Bad(o.Take(o.Length - 1).ToArray(), r) == null && Bad(o, r.Take(r.Length - 3).ToArray()) == null && Bad(o, new byte[0]) == null && Bad(null, r) == null && Bad(new byte[0], new byte[0]) == null && Bad(o, null) == null && Bad(o.Concat(new byte[] { 1 }).ToArray(), r) == null, "damaged data is refused");
        var rnd = new Random(5); int refused = 0, other = 0; for (int i = 0; i < 1500; i++) { var x = (byte[])o.Clone(); for (int n = rnd.Next(1, 4); n > 0; n--) x[rnd.Next(rnd.Next(2) == 0 ? 6 : x.Length)] = (byte)rnd.Next(256); if (rnd.Next(3) == 0) x = x.Take(rnd.Next(x.Length)).ToArray(); try { if (Bad(x, r) == null) refused++; } catch (Exception) { other++; } }
        Check(other == 0 && refused > 300, "1500 randomly damaged copies cause no crash (" + refused + " refused; the rest only changed inside an item)");
        var before = PinnedBar.Read(); Refused(() => { new PinnedBar { Order = new byte[] { 0, 9, 0, 0, 0 }, Resolve = r }.Put(); return ""; }); Check(PinnedBar.Read().SameAs(before), "damaged data never reaches the taskbar");

        const string id = "0123456789ab"; p.Save(id); Check(PinnedBar.Of(id).SameAs(p), "a kept copy is complete"); var dir = PinnedBar.Folder(id); p.Save(id); Check(!Directory.Exists(dir + ".previous"), "saving the same again changes nothing");
        fewer.Save(id); Check(PinnedBar.Of(id).SameAs(fewer) && File.ReadAllBytes(Path.Combine(dir + ".previous", "order.bin")).SequenceEqual(o), "a changed one is kept and so is the one before it");
        Directory.Move(dir, dir + ".new"); Check(PinnedBar.Of(id).SameAs(fewer), "if the PC goes off while saving, the finished copy is still found"); Directory.Move(dir + ".new", dir);
        File.Delete(Path.Combine(dir, "resolve.bin")); Check(Refused(() => PinnedBar.Of(id)) == null, "an incomplete copy isn't used"); PinnedBar.Forget(id); Check(Directory.GetDirectories(Store.Dir("Profiles")).Length == 0, "forgetting it removes everything");
        Check(new[] { "..", @"..\x", "", null, "0123456789AB", "0123456789abc" }.All(x => Refused(() => PinnedBar.Folder(x)) == null), "an id can't lead to another folder");
        bool threw = false; try { Shell.Restart(() => { }); } catch (InvalidOperationException) { threw = true; } Check(threw, "with a stand-in taskbar Explorer is never restarted");

        var old = Store.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"Groups\":[]}"))); Check(old.Profiles.Count == 0 && old.Profile == null, "groups saved by an older version still open");
        old = Store.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"Groups\":[],\"Profiles\":[{\"Id\":\"0123456789ab\",\"Name\":\"A\"}],\"Profile\":\"gone\"}"))); Check(old.Profiles.Count == 2 && old.Profiles[0].Id == old.Profile && old.Profiles[1].Groups != null, "and a damaged list of profiles is put right");
    }

    private static PinnedBar _started; // what a restarted Explorer would have read
    private static int _starts;
    private static void StandInShell(List<string> opened)
    {
        _starts = 0; Shell.Obstacle = () => null; Shell.OpenFolders = () => new List<OpenFolder> { new OpenFolder { Path = @"C:\Windows", Window = (IntPtr)1 }, new OpenFolder { Path = @"C:\Users", Window = (IntPtr)2 } }; Shell.StillOpen = f => f.Window == (IntPtr)2; Shell.Open = opened.Add;
        Shell.Restart = ended => { ended(); _started = PinnedBar.Read(); _starts++; return true; };
    }
    private static string Wait(Task<string> t) { var f = new DispatcherFrame(); t.ContinueWith(_ => f.Continue = false); if (!t.IsCompleted) Dispatcher.PushFrame(f); return t.GetAwaiter().GetResult(); }

    /// <summary>Every group's button on the taskbar must have a picture and start the right group.</summary>
    private static bool ButtonsWork(Config c) => Directory.GetFiles(Store.PinnedDir, "*.lnk").Select(f => (f, l: Shortcuts.Read(f))).Where(x => x.l?.AppId?.StartsWith(Group.AppIdPrefix) == true)
        .All(x => File.Exists(Shortcuts.IconSource(x.f, out _)) && c.Groups.Any(g => g.AppId == x.l.AppId && x.l.Args == "--group " + g.Id));
    private static void PinGroup(Group g) { Shortcuts.Publish(g); File.Copy(Shortcuts.ShortcutOf(g), Path.Combine(Store.PinnedDir, g.Name + ".lnk"), true); }

    private static void Switching(HiddenDesktop desk)
    {
        Console.WriteLine("Switching profiles (Explorer is a stand-in)");
        // The copied pins may include groups of whoever runs this; here they'd be buttons of groups that don't exist.
        foreach (var f in Directory.GetFiles(Store.PinnedDir, "*.lnk").Where(f => Shortcuts.Read(f)?.AppId?.StartsWith(Group.AppIdPrefix) == true)) File.Delete(f);
        var twin = Twin(); var third = Path.Combine(_out, "ThirdApp.exe"); File.Copy(Me, third, true);
        IntPtr sheet = FindWindow(desk.Start(twin, "--window Sheet")), chat = FindWindow(desk.Start(third, "--window Chat"));
        Member Sheet() => new Member { Name = "Sheet", Launch = twin, Exe = twin }; Member Chat() => new Member { Name = "Chat", Launch = third, Exe = third };
        var work = Group.Create("Work"); work.Members.Add(Sheet()); work.Members.Add(Chat());
        var app = AppWith(work); app.SaveConfig(); PinGroup(work); var opened = new List<string>(); StandInShell(opened); WindowTools.Activate = h => { };
        var whole = PinnedBar.Read(); app.Stacker.Refresh(); Check(Native.GetWindowAppId(sheet) == work.AppId && Native.GetWindowAppId(chat) == work.AppId, "at first both apps are in one group");

        var two = app.NewProfile(); var one = app.Config.Profiles[0];
        Check(app.Config.Profiles.Count == 2 && one.Name == "My taskbar" && app.Config.Profile == two.Id && _starts == 0 && PinnedBar.Read().SameAs(whole), "the first profile is the taskbar as it was; the new one looks the same and needs no restart");
        Check(app.Config.Groups[0] == work && one.Groups.Count == 1 && one.Groups[0] != work && one.Groups[0].Id == work.Id && two.Groups == null, "each has groups of its own");

        // Rearrange the second: the sheet stands alone, chat moves to another group, and an icon is unpinned.
        work.Members.RemoveAt(0); app.Changed(work); var talk = Group.Create("Talk"); talk.Members.Add(Chat()); app.Config.Groups.Clear(); app.Config.Groups.Add(talk); app.SaveConfig(); Shortcuts.Unpublish(work); PinGroup(talk);
        Without(PinnedBar.Read(), 0, "Work.lnk").Put(); app.Stacker.Refresh(); var second = PinnedBar.Read();
        Check(Native.GetWindowAppId(sheet) == null && Native.GetWindowAppId(chat) == talk.AppId, "in the second the sheet has its own button and chat is in another group");

        var said = Wait(app.SwitchTo(one)); var cfg = Store.Load();
        Check(said == null && _starts == 1 && _started.Count == whole.Count && _started.Order.SequenceEqual(whole.Order) && _started.Files.Keys.OrderBy(x => x).SequenceEqual(whole.Files.Keys.OrderBy(x => x)), "switching back shows Explorer exactly the first set of icons" + (said == null ? "" : ": " + said));
        Check(_started.Files.Where(f => f.Key != "Work.lnk").All(f => whole.Files[f.Key].SequenceEqual(f.Value)), "with every other shortcut unchanged");
        Check(app.Config.Groups.Count == 1 && app.Config.Groups[0].Id == work.Id && app.Config.Groups[0].Members.Count == 2 && one.Groups == null && two.Groups.Single() == talk, "and brings back its groups");
        Check(Native.GetWindowAppId(sheet) == work.AppId && Native.GetWindowAppId(chat) == work.AppId, "open windows move under the right button");
        Check(cfg.Profile == one.Id && cfg.Groups[0].Members.Count == 2 && cfg.Profiles.Single(p => p.Id == two.Id).Groups.Single().Name == "Talk", "it's saved"); Check(ButtonsWork(app.Config), "every group's button has its picture and opens its group");
        Check(Shortcuts.ShortcutOf(talk) == null && Shortcuts.ShortcutOf(app.Config.Groups[0]) != null, "only the groups in use can be pinned"); Check(opened.SequenceEqual(new[] { @"C:\Windows" }), "a folder window that closed is opened again, and one that stayed open isn't doubled");
        said = Wait(app.SwitchTo(two)); Check(said == null && _started.Order.SequenceEqual(second.Order) && _started.Files.Count == second.Files.Count && !_started.Files.ContainsKey("Work.lnk") && ButtonsWork(app.Config) && Native.GetWindowAppId(sheet) == null && Native.GetWindowAppId(chat) == talk.AppId, "and the second comes back the way it was left");

        // Changes made while a profile is in use belong to it.
        Without(PinnedBar.Read(), 0).Put(); int left = PinnedBar.Read().Count; Wait(app.SwitchTo(one)); Wait(app.SwitchTo(two)); Check(PinnedBar.Read().Count == left && left == second.Count - 1, "an icon unpinned meanwhile stays unpinned there");
        Wait(app.SwitchTo(one)); Check(PinnedBar.Read().Count == whole.Count, "and only there");

        // Focus has windows minimised; they must come back before the taskbar goes.
        app.Focus.All = () => new List<IntPtr> { sheet, chat }; app.Focus.Start(app.Config.Groups[0]); Wait(app.SwitchTo(two)); Check(app.Focus.Group == null, "a switch ends Focus");

        // When something is in the way or goes wrong, everything stays or returns.
        string State() => app.Config.Profile + string.Join(",", app.Config.Groups.Select(g => g.Name + g.Members.Count)) + string.Join(",", app.Config.Profiles.Select(p => p.Name + (p.Groups == null ? "*" : string.Join("+", p.Groups.Select(g => g.Name + g.Members.Count))))) + Native.GetWindowAppId(sheet) + Native.GetWindowAppId(chat);
        var bar = PinnedBar.Read(); var state = State(); int n = _starts; string Talk() { var l = Shortcuts.Read(Path.Combine(Store.PinnedDir, "Talk.lnk")); return string.Join("|", l.Target, l.Args, l.AppId, Shortcuts.IconSource(l.File, out int at), at); } var talkWas = Talk();
        // TaskStack writes its own groups' shortcuts anew, so those are compared by what they do and everything else byte for byte.
        bool Same() => PinnedBar.Read() is PinnedBar x && x.Order.SequenceEqual(bar.Order) && x.Resolve.SequenceEqual(bar.Resolve) && x.Files.Count == bar.Files.Count && bar.Files.All(f => f.Key == "Talk.lnk" ? Talk() == talkWas : x.Files[f.Key].SequenceEqual(f.Value)) && State() == state && ButtonsWork(app.Config) && Store.Load().Profile == app.Config.Profile && !app.Switching;
        Shell.Obstacle = () => "Files are being copied."; Check(Wait(app.SwitchTo(one)) == "Files are being copied." && _starts == n && Same(), "it waits while files are being copied"); Shell.Obstacle = () => null;
        var fine = Shell.Restart; Shell.Restart = e => throw new System.ComponentModel.Win32Exception(5); said = Wait(app.SwitchTo(one)); Check(said != null && said.StartsWith("The profile wasn\u2019t switched.") && Same(), "if Explorer can't be restarted, all is put back"); Shell.Restart = fine;
        var dir = PinnedBar.Folder(one.Id); File.Move(Path.Combine(dir, "order.bin"), Path.Combine(dir, "x")); said = Wait(app.SwitchTo(one)); Check(said != null && said.Contains("isn\u2019t complete") && _starts == n && Same(), "a damaged profile isn't put on the taskbar"); File.Move(Path.Combine(dir, "x"), Path.Combine(dir, "order.bin"));
        using (var hold = new FileStream(Path.Combine(Store.PinnedDir, "Talk.lnk"), FileMode.Open, FileAccess.Read, FileShare.Read)) said = Wait(app.SwitchTo(one)); Check(said != null && Same(), "nor is one that can't be written completely");
        { var hold = new FileStream(Path.Combine(Store.PinnedDir, "Talk.lnk"), FileMode.Open, FileAccess.Read, FileShare.Read); Task.Delay(400).ContinueWith(_ => hold.Dispose()); said = Wait(app.SwitchTo(one)); Check(said == null && app.Config.Profile == one.Id && ButtonsWork(app.Config), "but one that's only locked for a moment is"); Wait(app.SwitchTo(two)); n = _starts; }
        Shell.Open = f => throw new System.ComponentModel.Win32Exception(2); said = Wait(app.SwitchTo(one)); Check(said == null && app.Config.Profile == one.Id && ButtonsWork(app.Config), "a folder that can't be opened again doesn't undo the switch"); Shell.Open = opened.Add; Wait(app.SwitchTo(two)); n = _starts;
        Check(new Exception[] { new TimeoutException(), new NullReferenceException(), new ArgumentException(), new System.Runtime.InteropServices.COMException() }.All(x => Shell.Look(() => throw x) == 0) && Shell.Look(() => 7) == 7, "no answer from a taskbar that's still starting can stop a switch");
        Shell.Restart = e => { fine(e); return false; }; said = Wait(app.SwitchTo(one)); Check(said != null && said.Contains("type explorer") && app.Config.Profile == one.Id, "if the taskbar doesn't come back it says what to do"); Shell.Restart = fine;
        Check(Wait(app.SwitchTo(one)) == null && _starts == n + 1, "choosing the one in use does nothing");
        var a = app.SwitchTo(two); var b = app.SwitchTo(two); Wait(b); Check(b.Result == null && app.Config.Profile == two.Id | app.Switching, "a second click while switching is ignored"); Wait(a); Check(_starts == n + 2 && !app.Switching, "so it's done once");

        var file = Path.Combine(_out, "with-profiles.zip"); Backup.Write(app.Config, file); var held = Backup.Read(file).Config; Check(held.Groups.Single().Name == "Talk" && held.Profiles.Count == 0 && app.Config.Profiles.Count == 2, "a backup holds the groups in use");

        // Many random edits and switches, compared with a simple record of what each profile should be.
        var three = app.NewProfile(); var rnd = new Random(9); string Groups(IEnumerable<Group> g) => string.Join(";", g.Select(x => x.Name + ":" + string.Join(",", x.Members.Select(m => m.Name))));
        var icons = app.Config.Profiles.ToDictionary(p => p.Id, p => PinnedBar.Of(p.Id).Order); var groups = app.Config.Profiles.ToDictionary(p => p.Id, p => Groups(p.Groups ?? app.Config.Groups)); int wrong = 0, switches = 0;
        for (int i = 0; i < 40; i++)
        {
            if (rnd.Next(2) == 0)
            {
                var g = app.Config.Groups[rnd.Next(app.Config.Groups.Count)];
                if (rnd.Next(3) == 0) { g = Group.Create("G" + i); g.Members.Add(rnd.Next(2) == 0 ? Sheet() : Chat()); app.Config.Groups.Add(g); app.SaveConfig(); PinGroup(g); }
                else { if (g.Members.Count > 1) g.Members.RemoveAt(0); else g.Members.Add(g.Members.Count == 1 && g.Members[0].Name == "Chat" ? Sheet() : Chat()); app.SaveConfig(); app.Publish(g); }
                if (rnd.Next(4) == 0 && PinnedBar.Read() is PinnedBar x && x.Count > 5) Without(x, rnd.Next(x.Count)).Put();
                icons[app.Config.Profile] = PinnedBar.Read().Order; groups[app.Config.Profile] = Groups(app.Config.Groups); continue;
            }
            var to = app.Config.Profiles[rnd.Next(3)]; if (to.Id == app.Config.Profile) continue; switches++;
            if (Wait(app.SwitchTo(to)) != null || !_started.Order.SequenceEqual(icons[to.Id]) || !ButtonsWork(app.Config) || app.Config.Profiles.Any(p => Groups(p.Groups ?? app.Config.Groups) != groups[p.Id])) wrong++;
        }
        Check(wrong == 0 && switches > 8, switches + " switches between random changes: every profile is always what it should be" + (wrong > 0 ? ", but " + wrong + " weren't" : ""));
        var faults = File.ReadAllLines(Path.Combine(Store.Home, "errors.log")).Where(l => l.StartsWith("20")).Select(l => l.Split(' ')[1].TrimEnd(':')).ToList();
        Check(faults.SequenceEqual(new[] { "System.ComponentModel.Win32Exception", "System.IO.InvalidDataException", "System.IO.IOException", "System.IO.FileLoadException", "System.ComponentModel.Win32Exception" }), "only the faults made on purpose were logged: " + string.Join(", ", faults.Select(f => f.Split('.').Last())));
        app.Focus.Dispose(); app.Stacker.Dispose();
    }

    private static void ProfileScreen()
    {
        Console.WriteLine("The profiles window");
        Group G(string name, int from) { var g = Group.Create(name); g.Members.AddRange(_pinned.Skip(from).Take(3)); return g; }
        foreach (var d in Directory.GetDirectories(Store.Dir("Profiles"))) Directory.Delete(d, true);
        var app = AppWith(G("Month-end close", 0), G("Reporting", 3), G("Research", 5)); app.SaveConfig(); foreach (var g in app.Config.Groups) PinGroup(g); StandInShell(new List<string>());
        app.ShowManager(null); Pump(200); var mgr = app.Manager; Shot(mgr, "manager-profiles.png"); var w = new ProfilesWindow(app); w.Show(); Pump(200); Check(w.List.Items.Count == 0 && w.Status.Text.StartsWith("Your taskbar as it is now"), "it starts by explaining what will happen"); Shot(w, "profiles-empty.png");
        Click(w.NewButton); Pump(200); var rows = w.List.Items.Cast<ProfileRow>().ToList(); Check(rows.Count == 2 && !rows[0].Used && rows[1].Used && rows[1].Icons.Count == 3, "New profile: " + rows[0].Summary); var box = Descendants(w.List).OfType<TextBox>().ToList(); box[0].Text = "Work"; box[1].Text = "Evenings"; Pump(100); Check(Store.Load().Profiles.Select(p => p.Name).SequenceEqual(new[] { "Work", "Evenings" }), "names are saved as they're typed"); Shot(w, "profiles.png");
        app.Config.Groups.RemoveRange(1, 2); app.SaveConfig(); mgr.Reload();
        Button Act(string tag, int row) => Descendants(w.List).OfType<Button>().Where(x => (string)x.Tag == tag).ElementAt(row);
        Click(Act("switch", 0)); Until(() => !app.Switching); Pump(200); Check(app.Config.Profile == rows[0].Profile.Id && w.Status.Text.Contains("Work\u201D is in use now") && mgr.GroupList.Items.Count == 3 && mgr.IsEnabled, "Switch does it, and the main window shows the other groups"); Shot(w, "profiles-switched.png");
        rows = w.List.Items.Cast<ProfileRow>().ToList(); Check(rows[0].Used && rows[1].Summary.StartsWith("1 group,") && rows[0].Summary.StartsWith("3 groups,"), "each row says what's in it: " + rows[1].Summary);
        string asked = null; w.Delete(rows[1].Profile, t => { asked = t; return false; }); Check(asked.Contains("Evenings") && app.Config.Profiles.Count == 2, "deleting asks first"); w.Delete(rows[1].Profile, t => true); Check(app.Config.Profiles.Count == 1 && Directory.GetDirectories(Store.Dir("Profiles")).All(d => Path.GetFileName(d).StartsWith(rows[0].Profile.Id)), "then removes it completely");
        app.DeleteProfile(app.Config.Profiles[0]); Check(app.Config.Profiles.Count == 1, "the one in use can't be deleted");
        Theme.Apply(w, true); Click(w.NewButton); Pump(200); Shot(w, "profiles-light.png"); w.Close(); mgr.Close(); app.Stacker.Dispose();
    }
}
