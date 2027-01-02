using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TaskStack;

internal static partial class Tests
{
    /// <summary>
    /// Switches the REAL taskbar to a very different one and back, with the program's own code. The taskbar
    /// disappears twice for a few seconds and folder windows are reopened. Ask whoever is using the PC first.
    /// Run: TaskStack.Tests.exe --live-switch folder
    /// </summary>
    private static int LiveSwitch(string folder)
    {
        _out = Path.GetFullPath(folder); Directory.CreateDirectory(_out);
        var home = Path.Combine(_out, "home");
        if (!string.Equals(Store.Home, home, StringComparison.OrdinalIgnoreCase))
        {
            // The program reads its folder once, so start again with one of our own. The taskbar stays the real one.
            var psi = new ProcessStartInfo(Me, "--live-switch \"" + _out + "\"") { UseShellExecute = false };
            psi.EnvironmentVariables["TASKSTACK_HOME"] = home; psi.EnvironmentVariables.Remove("TASKSTACK_PINNED"); psi.EnvironmentVariables.Remove("TASKSTACK_TASKBAND");
            using (var p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; }
        }
        var log = new StreamWriter(Path.Combine(_out, "live-switch.log")) { AutoFlush = true }; var screen = Console.Out; void Say(string s) { screen.WriteLine(s); log.WriteLine(s); }
        void Is(bool ok, string what) { Say((ok ? "  ok    " : "  FAIL  ") + what); if (ok) _passed++; else _failed++; }
        List<string> Buttons() => Taskbar.Buttons(Native.FindWindow("Shell_TrayWnd", null)).Select(b => b.AppId).ToList();

        // What's really on screen; Explorer's own list forgets windows after a restart.
        List<(IntPtr h, uint pid, string title)> OnScreen()
        {
            var l = new List<(IntPtr, uint, string)>();
            Native.EnumWindows((h, _) => { var c = new StringBuilder(64); Native.GetClassName(h, c, 64); if (c.ToString() == "CabinetWClass") { var t = new StringBuilder(260); Native.GetWindowText(h, t, 260); Native.GetWindowThreadProcessId(h, out var pid); l.Add((h, pid, t.ToString())); } return true; }, IntPtr.Zero);
            return l;
        }

        Say("Switching the real taskbar");
        if (!PinnedBar.IsReal || Shell.Obstacle() is string) { Say("  FAIL  not now: " + Shell.Obstacle()); return 1; }
        const string id = "00000000000a"; var was = PinnedBar.Read(); was.Save(id); if (!PinnedBar.Of(id).SameAs(was)) { Say("  FAIL  no backup, so nothing was changed"); return 1; }
        var before = Buttons(); var folders = Shell.OpenFolders(); int count = was.Count; if (before.Count < count || count < 6) { Say("  FAIL  can't tell the buttons apart, so nothing was changed"); return 1; }
        Say("  backup made in " + PinnedBar.Folder(id));

        // Every other icon, the last one first.
        var keep = Enumerable.Range(0, count).Where(i => i % 2 == 0).Reverse().ToList(); List<byte[]> o = PinnedBar.Items(was.Order, 1), r = PinnedBar.Items(was.Resolve, 0);
        var other = new PinnedBar { Order = keep.SelectMany(i => o[i]).Concat(new byte[] { 0xFF }).ToArray(), Resolve = keep.SelectMany(i => r[i]).ToArray() };
        bool Holds(byte[] b, string name) { var n = Encoding.Unicode.GetBytes(name + "\0"); for (int i = 0; i + n.Length <= b.Length; i++) { int k = 0; while (k < n.Length && b[i + k] == n[k]) k++; if (k == n.Length) return true; } return false; }
        foreach (var f in was.Files.Where(f => keep.Any(i => Holds(o[i], f.Key)))) other.Files[f.Key] = f.Value;
        var windows = Native.FindWindow("Shell_TrayWnd", null); var programs = Process.GetProcesses().Where(p => p.MainWindowHandle != IntPtr.Zero && p.ProcessName != "explorer" && p.ProcessName != "TextInputHost").Select(p => p.Id).ToList();
        // Two folder windows: one in a process of its own, which lives on, and one inside Explorer, if Windows puts it there.
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows); string[] mine = { "Web", "Media" }; if (OnScreen().Any(w => mine.Contains(w.title))) { Say("  FAIL  close the Web and Media folders first; nothing was changed"); return 1; }
        Shell.Open(Path.Combine(win, mine[0])); using (Process.Start(new ProcessStartInfo(Path.Combine(win, mine[1])) { UseShellExecute = true })) { }
        bool OneEach() => mine.All(m => OnScreen().Count(w => w.title == m) == 1); void Until(Func<bool> ok) { for (int i = 0; i < 80 && !ok(); i++) Thread.Sleep(100); }
        Until(() => OneEach() && Shell.OpenFolders().Count >= folders.Count + 2); var open = Shell.OpenFolders(); Is(OneEach() && mine.All(m => open.Any(f => f.Path.Equals(Path.Combine(win, m), StringComparison.OrdinalIgnoreCase) && OnScreen().Any(w => w.h == f.Window && w.title == m))), "both open folder windows are noticed");
        Native.GetWindowThreadProcessId(windows, out var shell); Say("        inside Explorer: " + string.Join(", ", OnScreen().Where(w => w.pid == shell).Select(w => w.title)) + "; on their own: " + string.Join(", ", OnScreen().Where(w => w.pid != shell).Select(w => w.title)));
        try
        {
            var sw = Stopwatch.StartNew(); other.Put(); bool back = Shell.Restart(other.Put); Is(back, $"the taskbar was back after {sw.Elapsed.TotalSeconds:0.0} s, {keep.Count} icons instead of {count}");
            var now = Buttons(); Is(now.Take(keep.Count).SequenceEqual(keep.Select(i => before[i])), "with exactly the chosen icons, in the new order"); if (!now.Take(keep.Count).SequenceEqual(keep.Select(i => before[i]))) Say("        " + string.Join(" | ", now));
            Is(PinnedBar.Read().SameAs(other), "and Explorer left the saved list as it was");
            var gone = open.Where(f => !Shell.StillOpen(f)).Select(f => Path.GetFileName(f.Path)).ToList(); Shell.Reopen(open); Until(OneEach); Thread.Sleep(1500); Is(OneEach(), "each folder is open exactly once after the switch (closed and opened again: " + (gone.Count == 0 ? "none" : string.Join(", ", gone)) + ")"); if (!OneEach()) Say("        " + string.Join(" | ", OnScreen()));
        }
        catch (Exception ex) { Say("  FAIL  " + ex); _failed++; }
        finally { was.Put(); Is(Shell.Restart(was.Put), "the taskbar is back after switching back"); Shell.Reopen(folders); }
        // Close what this test opened: only processes that hold nothing but its windows.
        Native.GetWindowThreadProcessId(Native.FindWindow("Shell_TrayWnd", null), out shell); foreach (var g in OnScreen().GroupBy(w => w.pid).Where(g => g.Key != shell && g.All(w => mine.Contains(w.title))).ToList()) using (var p = Process.GetProcessById((int)g.Key)) { p.Kill(); p.WaitForExit(3000); }
        Is(!OnScreen().Any(w => mine.Contains(w.title)), "the test's own folder windows are closed"); Thread.Sleep(1000);
        var after = Buttons(); Is(after.Take(count).SequenceEqual(before.Take(count)), "all " + count + " icons are where they were"); Is(after.OrderBy(x => x).SequenceEqual(before.OrderBy(x => x)), "and so is everything that's open");
        Is(PinnedBar.Read().SameAs(was), "what Windows has saved is the same to the last byte"); var alive = new HashSet<int>(Process.GetProcesses().Select(p => p.Id)); Is(programs.All(alive.Contains), programs.Count + " open programs kept running");
        Say($"\n{_passed} passed, {_failed} failed"); log.Dispose(); return _failed;
    }
}
