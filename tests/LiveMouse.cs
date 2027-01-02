using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TaskStack;
using Forms = System.Windows.Forms;

/// <summary>
/// Moves the real mouse for about 45 seconds, so it's only run by hand, with the user's agreement:
/// TaskStack.Tests.exe --live-mouse outputFolder. Everything happens on a stand-in taskbar in the middle
/// of the screen. It stops at once if anything else is under the pointer or someone moves the mouse.
/// </summary>
internal static partial class Tests
{
    private const int LiveX = 900, LiveY = 640, LiveW = 48;

    /// <summary>The stand-in: notes the mouse buttons it's sent, and comes to the front when used.</summary>
    private static int LiveBar(string log)
    {
        var f = new LiveForm { Log = log, Text = log, FormBorderStyle = Forms.FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, BackColor = System.Drawing.Color.DimGray, StartPosition = Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(LiveX, LiveY, LiveW * 6, 40) };
        f.Paint += (s, e) => { for (int i = 0; i < 6; i++) e.Graphics.DrawRectangle(System.Drawing.Pens.White, i * LiveW, 0, LiveW - 1, 39); };
        var end = new Forms.Timer { Interval = 120000 }; end.Tick += (s, e) => f.Close(); end.Start(); // never left behind
        Forms.Application.Run(f);
        return 0;
    }

    private sealed class LiveForm : Forms.Form
    {
        public string Log;
        private int _lastMove = -1;
        protected override void WndProc(ref Forms.Message m)
        {
            string what = m.Msg == 0x201 || m.Msg == 0x203 ? "down" : m.Msg == 0x202 ? "up" : m.Msg == 0x204 ? "rdown" : m.Msg == 0x205 ? "rup" : null;
            int x = (short)(long)m.LParam;
            if (m.Msg == 0x200 && ((int)m.WParam & 1) != 0 && x != _lastMove) { what = "drag"; _lastMove = x; }
            if (what != null) File.AppendAllText(Log, what + " " + x + "\n");
            if (what == "down") BringToFront();
            base.WndProc(ref m);
        }
    }

    private static readonly List<double> waits = new List<double>();
    private static int LiveMouse(string folder)
    {
        Directory.CreateDirectory(folder); _out = Path.GetFullPath(folder);
        OnlyOurFolders();
        var log = Path.Combine(_out, "live-bar.txt"); File.WriteAllText(log, "");
        // Start once the mouse has been left alone for two seconds.
        Native.GetCursorPos(out var home); int still = 0;
        for (int i = 0; i < 200 && still < 20; i++) { Thread.Sleep(100); Native.GetCursorPos(out var c); still = c.X == home.X && c.Y == home.Y ? still + 1 : 0; home = c; }
        if (still < 20) { Console.WriteLine("  FAIL  the mouse never stopped moving, nothing was tested"); return 1; }
        Native.POINT P(int x, int y) => new Native.POINT { X = x, Y = y };
        int Mid(int i) => LiveX + i * LiveW + 24; const int MidY = LiveY + 20;
        using (var bar = Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "--live-bar \"" + log + "\"") { UseShellExecute = false }))
        try
        {
            IntPtr hwnd = IntPtr.Zero;
            if (!Wait(() => { Native.EnumWindows((h, _) => { var s = new StringBuilder(300); GetWindowText(h, s, 300); if (s.ToString() == log) hwnd = h; return true; }, IntPtr.Zero); return hwnd != IntPtr.Zero && Native.IsWindowVisible(hwnd); })) throw new Exception("the stand-in didn't open");
            Thread.Sleep(300);
            // Icons 0, 1, 2 and 4 are apps; 3 is a group.
            var area = new Native.RECT { Left = LiveX, Top = LiveY, Right = LiveX + 6 * LiveW, Bottom = LiveY + 40 };
            var icons = Enumerable.Range(0, 5).Select(i => new TaskbarButton { AppId = i == 3 ? Group.AppIdPrefix + "live" : "app" + i, Name = "app" + i, Bar = area, Rect = new Native.RECT { Left = LiveX + i * LiveW, Top = LiveY, Right = LiveX + (i + 1) * LiveW, Bottom = LiveY + 40 } }).ToList();
            int panels = 0, reads = 0; waits.Clear(); var drags = new List<TaskbarDrag>();
            TaskbarClicks clicks = null;
            clicks = new TaskbarClicks((id, n) => { panels++; clicks.Release(n); }) { IsBar = h => h == hwnd, ButtonsOf = h => reads++ < 2 ? throw new TimeoutException() : icons, // Windows may be slow at first
                Dragged = d => { lock (drags) drags.Add(d); } };
            var g = Group.Create("live"); g.Id = "live"; clicks.Watch(new[] { g });

            void To(int x, int y, bool onBar)
            {
                if (onBar && Native.GetAncestor(Native.WindowFromPoint(P(x, y)), Native.GA_ROOT) is IntPtr w && w != hwnd && !(clicks.Covering)) throw new Exception("something else is in the way; stopped");
                var sw = Stopwatch.StartNew(); Inject(x, y, 0);
                Native.POINT now;
                do { Native.GetCursorPos(out now); if (Math.Abs(now.X - x) <= 3 && Math.Abs(now.Y - y) <= 3) break; Thread.Sleep(1); } while (sw.ElapsedMilliseconds < 400);
                waits.Add(sw.Elapsed.TotalMilliseconds); Thread.Sleep(8);
                if (Math.Abs(now.X - x) > 3 || Math.Abs(now.Y - y) > 3) throw new Exception($"the mouse was moved by someone else; stopped (asked for {x},{y}, it is at {now.X},{now.Y})");
            }
            void Btn(uint flag) { Native.GetCursorPos(out var c); Inject(c.X, c.Y, flag); Thread.Sleep(25); }
            void Slide(int x0, int y0, int x1, int y1) { for (int i = 1; i <= 14; i++) To(x0 + (x1 - x0) * i / 14, y0 + (y1 - y0) * i / 14, false); }
            // "down 24, drag 24, up 24": moves on the spot don't matter, and positions can be a pixel off.
            bool Is(string got, string what, int x) => got.StartsWith(what + " ") && Math.Abs(int.Parse(got.Split(' ')[1]) - x) <= 1;
            bool Click(string[] t, int x, string d = "down", string u = "up") { t = t.Where(e => !Is(e, "drag", x)).ToArray(); return t.Length == 2 && Is(t[0], d, x) && Is(t[1], u, x); }
            string[] Got() { Thread.Sleep(120); var t = File.ReadAllLines(log); File.WriteAllText(log, ""); return t; }
            const uint LD = 2, LU = 4, RD = 8, RU = 16;

            To(Mid(5), MidY, true); Thread.Sleep(700); Got(); // let it notice the taskbar
            Console.WriteLine("Real mouse events on a stand-in taskbar");

            int landed = 0;
            for (int i = 0; i < 6; i++)
            {
                To(Mid(3), MidY, true); int before = panels; Btn(LD); Btn(LU); Thread.Sleep(80); if (panels > before) landed++;
                To(Mid(5), MidY, true); Btn(LD); Btn(LU); // use the stand-in itself in between
            }
            var seen = Got(); Check(landed == 6 && seen.Count(e => e.StartsWith("down")) == 6, $"clicks on a group open its panel and don't reach the taskbar ({landed} of 6)");
            // May we take the focus after such a click? The panel needs it, and closes when it loses it.
            var before2 = Native.GetForegroundWindow(); bool focus = false; bool? asked = null;
            var ui = new Thread(() => { using (var f = new Forms.Form { Text = "focus", ShowInTaskbar = false, FormBorderStyle = Forms.FormBorderStyle.None, StartPosition = Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(LiveX, LiveY + 60, 60, 20) }) { var h = f.Handle; while (asked != true) Thread.Sleep(5); f.Show(); Native.SetForegroundWindow(h); Forms.Application.DoEvents(); Thread.Sleep(50); focus = Native.GetForegroundWindow() == h; if (before2 != IntPtr.Zero) Native.SetForegroundWindow(before2); } });
            ui.SetApartmentState(ApartmentState.STA); ui.Start(); Thread.Sleep(100);
            int had = panels; To(Mid(3), MidY, true); Btn(LD); Btn(LU); Thread.Sleep(60); asked = panels > had ? true : (bool?)null; if (asked == null) { asked = true; }
            ui.Join(3000); Check(focus, "and the panel may take the focus"); Got();
            { int x1 = Mid(3) + 60; To(Mid(3), MidY, true); Btn(LD); Slide(Mid(3), MidY, x1, MidY); Btn(LU); var t = Got(); Check(t.Length > 4 && Is(t[0], "down", 3 * LiveW + 24) && Is(t.Last(), "up", x1 - LiveX) && !clicks.Covering, "a group can be dragged sideways too"); }

            int clean = 0; for (int i = 0; i < 6; i++) { int k = i % 3; To(Mid(k), MidY, true); Btn(LD); bool heldBack = !File.ReadAllText(log).Contains("down"); Btn(LU); var t = Got(); if (heldBack && Click(t, k * LiveW + 24)) clean++; else Console.WriteLine("        got " + string.Join(", ", t)); }
            Check(clean == 6, $"clicks on apps arrive once each, when let go ({clean} of 6)");
            To(Mid(0), MidY, true); Btn(LD); Btn(LU); Btn(LD); Btn(LU); Check(Got().Count(x => x.StartsWith("up")) == 2, "a double click arrives as two");

            int moved = 0; var places = new[] { (0, 2), (1, 0), (2, 1), (4, 2), (0, 4), (4, 0) };
            foreach (var (k, to) in places)
            {
                int x1 = Mid(to) + (to > k ? 17 : -17), y1 = MidY - (to % 2) * 12;
                To(Mid(k), MidY, true); Btn(LD); Slide(Mid(k), MidY, x1, y1); bool early = File.ReadAllText(log) != ""; Btn(LU); Thread.Sleep(350); var t = Got(); Native.GetCursorPos(out var hand);
                bool ok = !early && t.Length > 5 && Is(t[0], "down", k * LiveW + 24) && Is(t.Last(), "up", to * LiveW + 24) && t.Skip(1).Take(t.Length - 2).All(x => x.StartsWith("drag")) && Math.Abs(hand.X - x1) <= 3 && Math.Abs(hand.Y - y1) <= 3;
                if (ok) moved++; else Console.WriteLine("        got " + string.Join(", ", t) + "; pointer " + hand.X + "," + hand.Y + " instead of " + x1 + "," + y1);
            }
            Check(moved == 6, $"dragging an app along the taskbar moves it to the place where it's let go ({moved} of 6)");

            int into = 0;
            foreach (var k in new[] { 0, 2, 4, 1, 4, 2 })
            {
                lock (drags) drags.Clear();
                To(Mid(k), MidY, true); Btn(LD); Slide(Mid(k), MidY, Mid(3) + (k < 3 ? -12 : 12), MidY); Btn(LU); Thread.Sleep(200); var t = Got(); TaskbarDrag last; lock (drags) last = drags.LastOrDefault();
                if (t.Length == 0 && last?.State == DragState.Dropped && last.Target == g.AppId && last.Sliding && last.Button.AppId == "app" + k) into++; else Console.WriteLine("        got " + string.Join(", ", t) + " / " + last?.State + " " + last?.Target);
            }
            Check(into == 6, $"dragging it straight onto a group puts it in the group ({into} of 6)");

            int onto = 0; clicks.Dragged = d => { lock (drags) drags.Add(d); };
            foreach (var (k, to) in new[] { (0, 2), (4, 1), (1, 0), (2, 4), (0, 4), (4, 2), (2, 1), (1, 2) })
            {
                lock (drags) drags.Clear();
                To(Mid(k), MidY, true); Thread.Sleep(150); /* back from elsewhere: TaskStack looks every 60 ms */ Btn(LD); Slide(Mid(k), MidY, Mid(to) + 6, MidY); Btn(LU); Thread.Sleep(200); var t = Got(); TaskbarDrag last; lock (drags) last = drags.LastOrDefault();
                bool asked2 = t.Length == 0 && last?.State == DragState.Dropped && last.Onto?.AppId == "app" + to && last.Button.AppId == "app" + k && last.Move != null;
                // "Just move it here", chosen with the pointer already off the taskbar.
                To(Mid(to), MidY - 90, false); Thread.Sleep(150); Got(); last?.Move?.Invoke(); Thread.Sleep(450); t = Got();
                if (asked2 && t.Length > 4 && Is(t[0], "down", k * LiveW + 24) && Is(t.Last(), "up", to * LiveW + 24)) onto++; else Console.WriteLine("        got " + string.Join(", ", t) + " / " + last?.State + " " + last?.Onto?.AppId);
            }
            Check(onto == 8, $"dropping it on another app asks first, and it can still be moved there ({onto} of 8)");
            To(Mid(0), MidY, true); Thread.Sleep(150);

            int pulled = 0;
            for (int i = 0; i < 3; i++)
            {
                lock (drags) drags.Clear();
                To(Mid(i), MidY, true); Btn(LD); Slide(Mid(i), MidY, Mid(i) + 3, MidY - 60); Slide(Mid(i) + 3, MidY - 60, Mid(3), MidY); Btn(LU); var t = Got();
                TaskbarDrag last; lock (drags) last = drags.LastOrDefault();
                if (t.Length == 0 && last?.State == DragState.Dropped && last.Target == g.AppId && last.Button.AppId == "app" + i) pulled++; else Console.WriteLine("        got " + string.Join(", ", t) + " / " + last?.State + " " + last?.Target);
            }
            Check(pulled == 3, $"pulling an app up and onto the group works ({pulled} of 3)");
            lock (drags) drags.Clear();
            To(Mid(0), MidY, true); Btn(LD); Slide(Mid(0), MidY, Mid(0), MidY - 60); Slide(Mid(0), MidY - 60, Mid(4), MidY); Btn(LU);
            Check(Got().Length == 0 && drags.LastOrDefault()?.Onto?.AppId == "app4", "and onto another app");
            To(Mid(0), MidY, true); Btn(RD); Btn(RU); { var t = Got(); Check(Click(t, 24, "rdown", "rup"), "a right-click arrives as usual (" + string.Join(", ", t) + ")"); }
            lock (drags) drags.Clear();
            To(Mid(1), MidY, true); Btn(RD); Slide(Mid(1), MidY, Mid(3), MidY); Btn(RU); Check(Got().Length == 0 && drags.LastOrDefault()?.Target == g.AppId, "a right-drag onto the group works");
            To(Mid(2), MidY, true); Btn(LD); Btn(LU); Check(Click(Got(), 2 * LiveW + 24) && !clicks.Holding && !clicks.Covering && (Native.GetAsyncKeyState(1) & 0x8000) == 0, "afterwards everything is let go and clicks still work");
            Console.WriteLine($"  Windows never waited longer than {clicks.SlowestMs:0.0} ms for the mouse listener");
            Check(clicks.SlowestMs < 100, "the listener is quick enough");
            clicks.Dispose();
            LivePanel(hwnd, icons, home);
        }
        catch (Exception ex) { Console.WriteLine("  FAIL  " + ex.Message); _failed++; }
        finally
        {
            if ((Native.GetAsyncKeyState(1) & 0x8000) != 0) Inject(LiveX + 5 * LiveW + 24, MidY, 4);
            Inject(home.X, home.Y, 0);
            if (!bar.HasExited) bar.Kill();
        }
        if (waits.Count > 0) Console.WriteLine($"  the pointer took {waits.Average():0.0} ms on average and {waits.Max():0.0} ms at most to move ({waits.Count} moves)");
        Console.WriteLine($"\n{_passed} passed, {_failed} failed");
        return _failed;
    }

    private static void Inject(int x, int y, uint flags)
    {
        var v = Forms.SystemInformation.VirtualScreen;
        var e = new Native.INPUT { X = (int)(((x - v.Left) * 65536L + 32768) / v.Width), Y = (int)(((y - v.Top) * 65536L + 32768) / v.Height), Flags = 0x1 | 0x8000 | 0x4000 | flags };
        Native.SendInput(1, new[] { e }, Marshal.SizeOf<Native.INPUT>());
    }
}
