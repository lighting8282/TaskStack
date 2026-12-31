using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using TaskStack;
using Forms = System.Windows.Forms;

internal static partial class Tests
{
    /// <summary>
    /// Stands in for the taskbar: another program's window that's always on top and comes to the front
    /// of those whenever it's used, as the real one does.
    /// </summary>
    private static int FakeBar(string title)
    {
        var f = new Forms.Form { Text = title, FormBorderStyle = Forms.FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, StartPosition = Forms.FormStartPosition.Manual, Left = 0, Top = 500, Width = 600, Height = 40 };
        var t = new Forms.Timer { Interval = 20 };
        t.Tick += (s, e) => { if (System.IO.File.Exists(title)) { f.Activate(); f.BringToFront(); System.IO.File.Delete(title); } };
        t.Start();
        var end = new Forms.Timer { Interval = 60000 }; end.Tick += (s, e) => f.Close(); end.Start(); // never left behind
        Forms.Application.Run(f);
        return 0;
    }

    /// <summary>The cover only works if presses land on it, so it has to be above the taskbar every time.</summary>
    private static void OnTop(HiddenDesktop desk)
    {
        Console.WriteLine("The cover over a taskbar button");
        var flag = System.IO.Path.Combine(_out, "use-bar");
        using (var p = desk.Start(System.Reflection.Assembly.GetExecutingAssembly().Location, "--bar \"" + flag + "\""))
        {
            IntPtr bar = IntPtr.Zero;
            Check(Wait(() => { Native.EnumWindows((h, _) => { var s = new StringBuilder(300); GetWindowText(h, s, 300); if (s.ToString() == flag) bar = h; return true; }, IntPtr.Zero); return bar != IntPtr.Zero; }), "a stand-in taskbar is up");
            void UseBar() { System.IO.File.WriteAllText(flag, ""); if (!Wait(() => !System.IO.File.Exists(flag))) throw new Exception("the stand-in taskbar didn't answer"); Thread.Sleep(60); }
            TaskbarClicks clicks = null; clicks = new TaskbarClicks((id, n) => clicks.Release(n), false);
            var area = new Native.RECT { Top = 500, Right = 600, Bottom = 540 };
            IntPtr cover = IntPtr.Zero;
            // As in the hook: put the cover up, then see at once where a click would land.
            bool Lands(int x)
            {
                var b = new TaskbarButton { AppId = Group.AppIdPrefix + x, Rect = new Native.RECT { Left = x, Top = 500, Right = x + 48, Bottom = 540 }, Bar = area };
                bool hit = false; var done = new ManualResetEvent(false);
                clicks.Post(() => { cover = clicks.Press(b); hit = Native.WindowFromPoint(new Native.POINT { X = x + 20, Y = 520 }) == cover; done.Set(); });
                done.WaitOne(); return hit;
            }
            void LetGo() { Native.PostMessage(cover, 0x201, IntPtr.Zero, (IntPtr)((10 << 16) | 10)); Native.PostMessage(cover, 0x202, IntPtr.Zero, (IntPtr)((10 << 16) | 10)); Wait(() => !clicks.Covering); }
            Check(Lands(100), "the first press lands on the cover"); LetGo();
            UseBar();
            Check(Native.WindowFromPoint(new Native.POINT { X = 120, Y = 520 }) == bar, "using the taskbar brings it to the front");
            Check(Lands(100), "the next press still lands on the cover"); LetGo();
            var all = new List<bool>();
            for (int i = 0; i < 8; i++) { UseBar(); all.Add(Lands(i * 50)); LetGo(); }
            Check(all.All(x => x), $"and so does every one after that ({all.Count(x => x)} of {all.Count})");
            Lands(100); UseBar();
            Check(Lands(200), "even when the last press was never let go"); LetGo();
            Lands(100); Thread.Sleep(300); clicks.CheckCover();
            Check(Wait(() => !clicks.Covering, 1000), "a cover the press missed doesn't stay in the way");
            clicks.Dispose();
            p.Kill();
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
}
