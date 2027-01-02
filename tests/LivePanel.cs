using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TaskStack;

internal static partial class Tests
{
    /// <summary>
    /// The second half of --live-mouse: the real panel, opened from the stand-in taskbar and used with the
    /// real mouse. This is the only place where Windows' rules about which program may come to the front apply.
    /// </summary>
    private static void LivePanel(IntPtr bar, List<TaskbarButton> icons, Native.POINT home)
    {
        Console.WriteLine("The real panel and other programs' windows");
        var twin = Twin(); var third = Path.Combine(_out, "ThirdApp.exe"); File.Copy(Me, third, true);
        var g = Group.Create("Live test"); var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        Member pair = new Member { Name = "Pair", Launch = twin, Exe = twin }, single = new Member { Name = "Single", Launch = third, Exe = third }, closed = new Member { Name = "Closed", Launch = notepad + "x", Exe = null };
        closed.Launch = "https://example.com/never-opened"; g.Members.AddRange(new[] { pair, single, closed });
        icons[3].AppId = g.AppId;
        var started = new List<Process>();
        IntPtr Window(string exe, string title, int x) { var p = Process.Start(new ProcessStartInfo(exe, "--window \"" + title + "\"") { UseShellExecute = false }); started.Add(p); var h = FindWindow(p); Native.SetWindowPos(h, IntPtr.Zero, x, LiveY - 260, 200, 120, 0x14); return h; }
        App app = null; Dispatcher ui = null; Signals signals = null; var ready = new ManualResetEvent(false);
        try
        {
            IntPtr one = Window(twin, "Live one", LiveX - 240), two = Window(twin, "Live two", LiveX), three = Window(third, "Live three", LiveX + 240);
            var fourth = Path.Combine(_out, "FourthApp.exe"); File.Copy(Me, fourth, true); var outside = Window(fourth, "Live outside", LiveX + 480);
            var t = new Thread(() =>
            {
                app = AppWith(g); ui = Dispatcher.CurrentDispatcher; Signals.Register = (w, i, m, k) => true;
                var c = app.WatchTaskbar(true); c.IsBar = h => h == bar; c.ButtonsOf = h => icons;
                app.Focus.All = () => new List<IntPtr> { one, two, three, outside }; // never the user's own windows
                app.Listen(); app.Badges.ReadButtons = () => icons; app.Badges.BarAt = p => true;
                signals = (Signals)typeof(App).GetField("_signals", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
                ready.Set(); Dispatcher.Run();
            }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start(); ready.WaitOne();
            T Ui<T>(Func<T> f) => (T)ui.Invoke(f);
            FlyoutWindow Panel() => Ui(() => (FlyoutWindow)typeof(App).GetField("_flyout", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app));

            var ours = new HashSet<uint>(started.Select(p => (uint)p.Id)) { (uint)Process.GetCurrentProcess().Id }; Native.GetWindowThreadProcessId(bar, out uint barId); ours.Add(barId);
            void To(int x, int y)
            {
                Inject(x, y, 0); var sw = Stopwatch.StartNew(); Native.POINT now;
                do { Native.GetCursorPos(out now); if (Math.Abs(now.X - x) <= 3 && Math.Abs(now.Y - y) <= 3) break; Thread.Sleep(1); } while (sw.ElapsedMilliseconds < 400);
                if (Math.Abs(now.X - x) > 3 || Math.Abs(now.Y - y) > 3) throw new Exception("the mouse was moved by someone else; stopped"); Thread.Sleep(8);
            }
            // Never press on anything that isn't part of this test.
            void Btn(uint flag, int wheel = 0)
            {
                Native.GetCursorPos(out var c); Native.GetWindowThreadProcessId(Native.WindowFromPoint(c), out uint id);
                if (!ours.Contains(id) && (flag == 2 || flag == 8 || flag == 0x20 || flag == 0x800)) throw new Exception("something else is under the pointer; stopped");
                if (wheel == 0) Inject(c.X, c.Y, flag); else InjectWheel(wheel); Thread.Sleep(30);
            }
            void Slide(int x0, int y0, int x1, int y1) { for (int i = 1; i <= 16; i++) To(x0 + (x1 - x0) * i / 16, y0 + (y1 - y0) * i / 16); }
            bool Till(Func<bool> ok, int ms = 1500) { for (int i = 0; i < ms / 25; i++) { if (ok()) return true; Thread.Sleep(25); } return ok(); }
            Native.POINT Mid(Func<FrameworkElement> e) => Ui(() => { var x = e(); var p = x.PointToScreen(new Point(x.ActualWidth / 2, x.ActualHeight / 2)); return new Native.POINT { X = (int)p.X, Y = (int)p.Y }; });
            void Click(Native.POINT p, uint down = 2) { To(p.X, p.Y); Btn(down); Btn(down * 2); }
            Native.POINT TileAt(string name) => Mid(() => Descendants(((FlyoutWindow)typeof(App).GetField("_flyout", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app)).Tiles).OfType<Button>().First(b => ((Tile)b.DataContext).Name == name));
            string Order() => Ui(() => string.Join(",", g.Members.Select(m => m.Name)));
            var group = new Native.POINT { X = LiveX + 3 * LiveW + 24, Y = LiveY + 20 }; var beside = new Native.POINT { X = LiveX + 5 * LiveW + 24, Y = LiveY + 20 };
            bool Open() { To(beside.X, beside.Y); Thread.Sleep(250); To(group.X, group.Y); Thread.Sleep(120); Click(group); bool up = Till(() => Panel() != null); Thread.Sleep(250); if (up && Till(() => Ui(() => Panel()?.IsActive == true))) return true;
                // Say who's in the way: someone using the PC looks like a fault otherwise.
                var w = Native.GetForegroundWindow(); var c = new System.Text.StringBuilder(64); Native.GetClassName(w, c, 64); Native.GetCursorPos(out var at); Console.WriteLine("        the panel " + (up ? "opened but lost the focus" : "didn't open") + "; in front: " + (w == one ? "one" : w == two ? "two" : w == three ? "three" : w == outside ? "outside" : c.ToString()) + "; pointer " + (at.X == group.X && at.Y == group.Y ? "where it was put" : "moved by someone")); return false; }
            To(beside.X, beside.Y); Thread.Sleep(700);

            Check(Open(), "a click opens the real panel, with the focus");
            var a = TileAt("Pair"); var b2 = TileAt("Closed"); To(a.X, a.Y); Btn(2); Slide(a.X, a.Y, b2.X, b2.Y); Btn(4); Thread.Sleep(250);
            Check(Order() == "Single,Closed,Pair" && Panel() != null, "dragging an app inside it reorders and opens nothing (" + Order() + ")");
            a = TileAt("Closed"); To(a.X, a.Y); Btn(2); Slide(a.X, a.Y, a.X, a.Y - 260); Btn(4); Thread.Sleep(250);
            Check(Order() == "Single,Pair" && Panel() != null, "dragging one out removes it, and the panel stays");
            Click(Mid(() => app.Flyout.Undo)); Thread.Sleep(250); Check(Order() == "Single,Closed,Pair", "Undo brings it back");

            Click(TileAt("Closed"), 8); Thread.Sleep(350);
            MenuItem Item(string text) => Ui(() => PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).Where(v => v != null).SelectMany(Descendants).OfType<MenuItem>().FirstOrDefault(m => (string)m.Header == text));
            var item = Item("Remove from group"); Check(item != null && Panel() != null, "a right-click opens its menu and the panel stays open");
            if (item != null) { Click(Mid(() => item)); Thread.Sleep(300); Check(Order() == "Single,Pair", "and the menu's items can be clicked"); Click(Mid(() => app.Flyout.Undo)); Thread.Sleep(250); }

            Click(TileAt("Single")); Check(Till(() => Native.GetForegroundWindow() == three) && Till(() => Panel() == null), "clicking an open app brings its window to the front");
            Check(Open(), "the panel opens again"); Click(TileAt("Pair")); Thread.Sleep(250); Check(Ui(() => app.Flyout != null && app.Flyout.WindowsPage.IsVisible), "an app with two windows lists them");
            Click(Mid(() => Descendants(app.Flyout.WindowList).OfType<Button>().First(x => ((WindowRow)x.DataContext).Window == one))); Check(Till(() => Native.GetForegroundWindow() == one) && Till(() => Panel() == null), "and the one that's picked comes to the front");

            To(beside.X, beside.Y); Thread.Sleep(300); To(group.X, group.Y); Thread.Sleep(150);
            var seen = new List<IntPtr>(); for (int i = 0; i < 4; i++) { var was = Native.GetForegroundWindow(); Btn(0x800, -120); Till(() => Native.GetForegroundWindow() != was, 700); seen.Add(Native.GetForegroundWindow()); Thread.Sleep(150); }
            Check(seen.Take(3).Distinct().Count() == 3 && seen.All(h => h == one || h == two || h == three) && seen[3] == seen[0], "the wheel brings up each window in turn");
            var last = Native.GetForegroundWindow(); Btn(0x800, 120); Check(Till(() => Native.GetForegroundWindow() == seen[2], 700), "and back the other way"); Thread.Sleep(150);
            var x0 = Native.GetForegroundWindow(); Btn(0x20); Btn(0x40); Till(() => Native.GetForegroundWindow() != x0, 700); var x1 = Native.GetForegroundWindow(); Thread.Sleep(150); Btn(0x20); Btn(0x40); Till(() => Native.GetForegroundWindow() != x1, 700);
            Check(x1 != x0 && Native.GetForegroundWindow() == x0 && Panel() == null, "a middle click swaps between the last two");

            Check(Open(), "the panel opens for Focus"); Click(Mid(() => app.Flyout.FocusButton));
            Check(Till(() => Native.IsIconic(outside)) && !Native.IsIconic(one) && Till(() => new[] { one, two, three }.Contains(Native.GetForegroundWindow())) && Till(() => Panel() == null), "Focus minimizes the window outside the group and puts the group in front");
            Check(Ui(() => app.Insights.What(Native.GetForegroundWindow()))?.FocusId == g.Id, "Work insights would see the group, with Focus on"); var kept = Native.GetForegroundWindow();
            Check(Open(), "the panel opens to end it"); Click(Mid(() => app.Flyout.EndFocus)); Thread.Sleep(600); Check(!Native.IsIconic(outside) && Native.GetForegroundWindow() == kept, "End focus brings it back behind the window in use");

            // The usual way to start: from another program's window. That one tries to take the front again when it comes back.
            int right = 0; for (int i = 0; i < 3; i++)
            {
                WindowTools.Activate(outside); Till(() => Native.GetForegroundWindow() == outside); if (!Open()) continue; Click(Mid(() => app.Flyout.FocusButton)); Till(() => Native.IsIconic(outside)); Thread.Sleep(600); kept = Native.GetForegroundWindow();
                if (!Open()) continue; Click(Mid(() => app.Flyout.EndFocus)); Thread.Sleep(600); if (kept != outside && !Native.IsIconic(outside) && Native.GetForegroundWindow() == kept) right++;
            }
            Check(right == 3, "and so it does when Focus was started from that window (" + right + " of 3)");

            // Does Windows really tell us about flashing?
            var idle = new[] { one, two, three }.First(h => h != Native.GetForegroundWindow()); var fl = new FLASHWINFO { Size = (uint)Marshal.SizeOf<FLASHWINFO>(), Window = idle, Flags = 3, Count = 2 }; FlashWindowEx(ref fl);
            Check(Till(() => Ui(() => app.WantsOf(idle == three ? single : pair)) == Badges.Flashing, 3000), "a window that really flashes is noticed"); Check(Till(() => Ui(() => app.Badges.Shown.Count) == 1, 2000), "and its group gets a badge");
            Check(Open(), "and the panel still opens under the badge"); Click(Mid(() => app.Flyout.CloseAll)); Thread.Sleep(150); Check(Native.IsWindow(one) && Native.IsWindow(two) && Native.IsWindow(three), "one click on Close all closes nothing"); Click(Mid(() => app.Flyout.CloseAll));
            Check(Till(() => !Native.IsWindow(one) && !Native.IsWindow(two) && !Native.IsWindow(three), 3000), "the second closes the windows");
        }
        finally
        {
            foreach (var f in new uint[] { 1, 2, 4 }) if ((Native.GetAsyncKeyState((int)f) & 0x8000) != 0) Inject(LiveX + 5 * LiveW + 24, LiveY + 20, f == 1 ? 4u : f == 2 ? 0x10u : 0x40u);
            ui?.Invoke(() => { app.Flyout?.Dismiss(); signals.Dispose(); app.Badges.Dispose(); app.Focus.Dispose(); ((TaskbarClicks)typeof(App).GetField("_clicks", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app)).Dispose(); app.Stacker.Dispose(); Shortcuts.Unpublish(g); });
            ui?.InvokeShutdown();
            foreach (var p in started) { if (!p.HasExited) p.Kill(); p.Dispose(); }
        }
    }

    private static void InjectWheel(int turn)
    {
        var e = new Native.INPUT { Data = unchecked((uint)turn), Flags = 0x800 };
        Native.SendInput(1, new[] { e }, Marshal.SizeOf<Native.INPUT>());
    }
}
