using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using TaskStack;

internal static partial class Tests
{
    /// <summary>Programs that are updated, moved or renamed while they're in a group.</summary>
    private static void Moving(HiddenDesktop desk)
    {
        Console.WriteLine("Programs that move or change");
        var iconed = Program("one", System.Windows.Media.Brushes.Red);
        var second = Program("two", System.Windows.Media.Brushes.Blue);
        var root = Path.Combine(_out, "programs");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        string Put(string dir, string from) { Directory.CreateDirectory(Path.Combine(root, dir)); var f = Path.Combine(root, dir, "tool.exe"); File.Copy(from, f, true); return f; }
        Member Linked(string exe, string name)
        {
            var lnk = Path.Combine(root, name + ".lnk");
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var s = sh.CreateShortcut(lnk); s.TargetPath = exe; s.Arguments = "--window \"" + name + "\""; s.WorkingDirectory = Path.GetDirectoryName(exe); s.Save();
            return Catalog.Adopt(Catalog.FromFile(lnk));
        }

        var v1 = Put("tool_1-0_win64", iconed);
        var tool = Linked(v1, "Versioned");
        var g = Group.Create("Moves"); g.Members.Add(tool);
        Check(!Repair.IsMissing(tool), "a program in its place raises no alarm");
        Shortcuts.Publish(g);
        Check(!Shortcuts.IsStale(g), "icons are up to date after saving");

        // Updated in place, with a new icon.
        byte[] Pixels(BitmapSource b) { var px = new byte[b.PixelWidth * b.PixelHeight * 4]; new FormatConvertedBitmap(b, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(px, b.PixelWidth * 4, 0); return px; }
        BitmapSource Drawn() => Icons.LoadPicture(Directory.GetFiles(Path.Combine(Store.Home, "Icons"), "g-" + g.Id + "*.ico").Single(), 48);
        var before = Pixels(Drawn());
        File.Copy(second, v1, true); File.SetLastWriteTimeUtc(v1, DateTime.UtcNow);
        Check(Shortcuts.IsStale(g), "an update in place is noticed");
        Shortcuts.Publish(g);
        Check(!Pixels(Drawn()).SequenceEqual(before), "and the new icon replaces the old one");
        File.Copy(iconed, v1, true); File.SetLastWriteTimeUtc(v1, DateTime.UtcNow.AddSeconds(1));
        Shortcuts.Publish(g);
        Check(Pixels(Drawn()).SequenceEqual(before), "and back again");

        // New version in a new folder, old one deleted.
        Put("tool_1-1-2_win64", iconed); Put("other_1-1_win64", iconed);
        Directory.Delete(Path.GetDirectoryName(v1), true);
        Check(Repair.IsMissing(tool), "a deleted old version is noticed");
        Check(!Shortcuts.IsStale(g) && Pixels(Icons.For(tool, 48)).SequenceEqual(Pixels(Icons.LoadPicture(Shortcuts.SavedIcon(tool), 48))), "the group keeps its icon meanwhile");
        var hint = Repair.Suggest(tool);
        Check(hint == Path.Combine(root, @"tool_1-1-2_win64\tool.exe"), "the new version's folder is suggested, not a different program's");

        // Through the real windows.
        var app = new App(); var cfg = new Config { Groups = { g } };
        typeof(App).GetProperty("Config").SetValue(app, cfg);
        typeof(App).GetProperty("Stacker").SetValue(app, new Stacker(cfg));
        // A name of its own, or the same program left by an earlier run in a folder beside this one gets suggested.
        var lost = Linked(Put("gone " + new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).ToArray()), iconed), "Lost"); g.Members.Add(lost);
        File.Delete(lost.Exe); File.Delete(Path.Combine(root, "Lost.lnk"));
        var f = new FlyoutWindow(app, g); f.Show(); Pump(300);
        Check(f.Tiles.Items.Cast<Tile>().All(t => t.Missing), "the panel fades programs it can't find"); Shot(f, "flyout-moved.png"); f.Dismiss();
        app.Open(tool, false); Pump(500);
        var m = (ManagerWindow)typeof(App).GetField("_manager", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(app);
        Check(m != null && m.IsVisible, "choosing one opens the group to fix it, not an error"); Shot(m, "manager-moved.png");
        var rows = m.AppList.Items.Cast<AppRow>().ToList();
        Check(rows[0].Found == hint && rows[1].Missing && rows[1].Found == null, "one has a suggestion, the other only Locate");
        var use = Descendants(m.AppList).OfType<Button>().First(b => (string)b.Tag == "use");
        use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(900);
        var link = Shortcuts.Read(tool.Launch);
        Check(string.Equals(link.Target, hint, StringComparison.OrdinalIgnoreCase) && link.Args == "--window \"Versioned\"" && tool.Name == "Versioned", "Use it moves the app over and keeps its name and options");
        Check(Store.Load().Groups[0].Members[0].Exe == tool.Exe && !((AppRow)m.AppList.Items[0]).Missing, "the fix is saved and the warning goes");
        File.Copy(iconed, lost.Exe); m.Recheck();
        Check(!((AppRow)m.AppList.Items[1]).Missing, "a program that comes back clears its own warning");
        m.Close();

        app.Open(tool, false);
        var moved = Wait(() => WindowTools.TaskbarWindows().Any(h => string.Equals(WindowTools.Describe(h, null).Exe, hint, StringComparison.OrdinalIgnoreCase)));
        Check(moved, "it opens from its new location");
        foreach (var p in Process.GetProcessesByName("tool")) if (string.Equals(Native.ProcessPath((uint)p.Id), hint, StringComparison.OrdinalIgnoreCase)) p.Kill();
        app.Stacker.Dispose();

        // Folder renamed: Windows' own file tracking knows where it went.
        var named = Linked(Put("Old name", iconed), "Renamed");
        Directory.Move(Path.Combine(root, "Old name"), Path.Combine(root, "New name"));
        Check(string.Equals(Repair.Suggest(named), Path.Combine(root, @"New name\tool.exe"), StringComparison.OrdinalIgnoreCase), "a renamed folder is followed (" + Repair.Suggest(named) + ")");

        // Plain exe with options, and things that can't be checked.
        var plain = new Member { Name = "Plain", Launch = @"C:\nowhere\a.exe", Args = "-x", Exe = @"C:\nowhere\a.exe" };
        Repair.Repoint(plain, hint);
        Check(plain.Launch == hint && plain.Args == "-x" && !Repair.IsMissing(plain), "a program added by file can be pointed elsewhere");
        Check(Repair.IsMissing(new Member { Name = "x", Launch = @"shell:AppsFolder\No.Such.App_123!App" }), "an uninstalled Store app is noticed");
        Check(!Repair.IsMissing(new Member { Name = "x", Launch = "https://example.com" }) && !Repair.IsMissing(new Member { Name = "x", Launch = @"\\server\share\a.exe" }), "web links and network files raise no alarm");
        var sw = Stopwatch.StartNew();
        var alarms = _pinned.Concat(Catalog.Installed()).Where(Repair.IsMissing).Select(x => x.Name + " -> " + Repair.MissingPath(x)).ToList();
        Console.WriteLine($"        on this PC, reported as missing ({sw.ElapsedMilliseconds} ms): " + (alarms.Count == 0 ? "none" : "\n          " + string.Join("\n          ", alarms)));
        Shortcuts.Unpublish(g);
    }

    /// <summary>Builds a tiny program that shows a window and has a plain coloured icon.</summary>
    private static string Program(string name, System.Windows.Media.Brush colour)
    {
        var ico = Path.Combine(_out, name + ".ico"); var exe = Path.Combine(_out, name + ".exe");
        Icons.WriteIco(ico, size =>
        {
            var v = new System.Windows.Media.DrawingVisual();
            using (var dc = v.RenderOpen()) dc.DrawRectangle(colour, null, new Rect(0, 0, size, size));
            var r = new RenderTargetBitmap(size, size, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); r.Render(v); return r;
        });
        var p = new System.CodeDom.Compiler.CompilerParameters(new[] { "System.dll", "System.Windows.Forms.dll" }, exe) { GenerateExecutable = true, CompilerOptions = "/target:winexe \"/win32icon:" + ico + "\"" };
        var res = new Microsoft.CSharp.CSharpCodeProvider().CompileAssemblyFromSource(p, "class P { static void Main(string[] a) { System.Windows.Forms.Application.Run(new System.Windows.Forms.Form { Text = string.Join(\" \", a) }); } }");
        if (res.Errors.HasErrors) throw new Exception(res.Errors[0].ToString());
        return exe;
    }

    private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descendants(c)) yield return x;
        }
    }
}
