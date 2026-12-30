using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Forms = System.Windows.Forms;

namespace TaskStack
{
    /// <summary>A button on one of the taskbars, in screen pixels.</summary>
    internal sealed class TaskbarButton { public string AppId, Name; public Native.RECT Rect; }

    internal enum DragState { Moving, Dropped, Cancelled }

    /// <summary>An app's button being dragged with the right mouse button.</summary>
    internal sealed class TaskbarDrag
    {
        public TaskbarButton Button;
        public Native.POINT At;
        /// <summary>App id of the group under the pointer, or null.</summary>
        public string Target;
        public DragState State;
    }

    /// <summary>
    /// Makes a plain left click on a group's button open its panel even while the group has open
    /// windows, when the taskbar would switch windows instead. As the mouse button goes down we put an
    /// invisible window over the taskbar button, so the click lands on us. That also earns us the right
    /// to take the keyboard focus. Hovering, left-dragging and middle clicks still reach the taskbar.
    /// Right presses on other apps' buttons are held the same way, so an app can be dragged onto a
    /// group; if the button is let go without leaving the icon, the taskbar gets its right-click.
    /// The mouse is only listened to while the pointer is on a taskbar, never inside a game.
    /// </summary>
    internal sealed class TaskbarClicks : IDisposable
    {
        private const int Marker = 0x54534B31; // tags the mouse events we send ourselves
        private readonly Action<string, int> _clicked;
        private readonly bool _watch;
        private readonly Native.MouseProc _hookProc; // must stay referenced while hooked
        private readonly ManualResetEvent _ready = new ManualResetEvent(false);
        private volatile HashSet<string> _ids = new HashSet<string>();  // groups that stack windows
        private volatile HashSet<string> _all = new HashSet<string>();  // every group
        private Cover _cover;
        private IntPtr _hook;

        // Buttons of the taskbar the pointer was last on, read on a worker thread.
        private sealed class Snapshot { public IntPtr Bar; public int Time; public List<TaskbarButton> Buttons; }
        private volatile Snapshot _seen;
        private int _reading;

        /// <summary>Calls back with a group's app id and a number for that click, on a private thread.</summary>
        public TaskbarClicks(Action<string, int> clicked, bool watch = true)
        {
            _clicked = clicked;
            _watch = watch;
            _hookProc = OnMouse;
            TargetAt = GroupAt;
            // Own thread: the mouse must never wait for the rest of the program.
            var t = new Thread(Loop) { IsBackground = true, Name = "Taskbar clicks", Priority = ThreadPriority.AboveNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            _ready.WaitOne();
        }

        /// <summary>
        /// The groups to look out for. Left clicks are only taken for stacked ones, as the others work
        /// without us; apps can be dragged onto any.
        /// </summary>
        public void Watch(IEnumerable<Group> groups)
        {
            var list = groups.ToList();
            _ids = new HashSet<string>(list.Where(g => g.StackWindows).Select(g => g.AppId));
            _all = new HashSet<string>(list.Select(g => g.AppId));
        }

        /// <summary>Told about each step of a right-drag, on a private thread.</summary>
        public Action<TaskbarDrag> Dragged = d => { };

        /// <summary>The panel opened by this click has closed, so uncover the button.</summary>
        public void Release(int click) => Post(() => { if (_cover.Click == click && !_cover.Pressed) _cover.Hide(); });

        /// <summary>Covers a button. Called as the mouse goes down on it.</summary>
        internal IntPtr Press(TaskbarButton b) { _cover.Show(b); return _cover.Handle; }
        internal void Post(Action a) => _cover.Post(a);
        internal bool Covering => _cover.Visible;
        /// <summary>Hands a press that turned into a drag back to the taskbar.</summary>
        internal Action<Native.POINT, Native.POINT> Replay = SendDrag;
        /// <summary>Hands a right press that wasn't a drag back to the taskbar, which opens its menu.</summary>
        internal Action<Native.POINT> ReplayRight = SendRightClick;
        /// <summary>The group whose button is at a point.</summary>
        internal Func<Native.POINT, string> TargetAt;
        internal Func<bool> EscapeDown = () => (Native.GetAsyncKeyState(0x1B) & 0x8000) != 0;

        private void Loop()
        {
            _cover = new Cover(this);
            Forms.Timer timer = null;
            if (_watch)
            {
                timer = new Forms.Timer { Interval = 60 };
                timer.Tick += (s, e) => { try { Look(); } catch (Exception ex) { timer.Stop(); Unhook(); App.Log(ex); } };
                timer.Start();
            }
            _ready.Set();
            Forms.Application.Run();
            timer?.Dispose();
            Unhook();
            _cover.DestroyHandle();
        }

        public void Dispose() => Post(Forms.Application.ExitThread);

        // ---- watching the pointer ----

        private void Look()
        {
            _cover.CheckEscape();
            var bar = _all.Count > 0 && Native.GetCursorPos(out var p) ? BarAt(p) : IntPtr.Zero;
            if (bar == IntPtr.Zero) { if (!_cover.Pressed) Unhook(); return; }
            if (_hook == IntPtr.Zero) _hook = Native.SetWindowsHookEx(14, _hookProc, Native.GetModuleHandle(null), 0);
            var seen = _seen;
            if ((seen == null || seen.Bar != bar || Environment.TickCount - seen.Time > 400) && Interlocked.Exchange(ref _reading, 1) == 0)
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { _seen = new Snapshot { Bar = bar, Buttons = Taskbar.Buttons(bar), Time = Environment.TickCount }; }
                    catch (COMException) { } // Explorer is busy or restarting; the next look tries again
                    catch (Exception ex) { App.Log(ex); _ids = _all = new HashSet<string>(); }
                    finally { _reading = 0; }
                });
        }

        private void Unhook() { if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }

        /// <summary>The taskbar at a point, unless something else is on top of it there.</summary>
        private IntPtr BarAt(Native.POINT p)
        {
            var h = Native.GetAncestor(Native.WindowFromPoint(p), Native.GA_ROOT);
            if (h == _cover.Handle && _cover.Visible) return _cover.Bar;
            return Taskbar.IsBar(h) ? h : IntPtr.Zero;
        }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            try
            {
                int m = (int)message;
                if (code == 0 && (m == 0x201 || m == 0x204 || m == 0x207)) // left, right, middle button down
                {
                    var e = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(data);
                    if (e.Extra != (IntPtr)Marker && !_cover.Pressed)
                    {
                        bool ours = _cover.Visible && Native.WindowFromPoint(e.Point) == _cover.Handle;
                        if (m == 0x201 && !CtrlDown) { if (!ours && Hit(e.Point, false) is TaskbarButton b) Press(b); }
                        else if (ours) _cover.Hide(); // these belong to the taskbar
                        else if (m == 0x204 && Hit(e.Point, true) is TaskbarButton app) Press(app);
                    }
                }
            }
            catch (Exception ex) { App.Log(ex); }
            // Always let the event through: where it lands depends on what's under the pointer now.
            return Native.CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        // Ctrl+click is Windows' own shortcut for cycling through a button's windows.
        private static bool CtrlDown => (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;

        private TaskbarButton Hit(Native.POINT p, bool app)
        {
            var seen = _seen;
            if (seen == null || Environment.TickCount - seen.Time > 1500 || BarAt(p) != seen.Bar) return null;
            _cover.Bar = seen.Bar;
            return app ? FindApp(seen.Buttons, p) : Find(seen.Buttons, p, _ids);
        }

        private string GroupAt(Native.POINT p)
        {
            var seen = _seen;
            return seen == null || BarAt(p) != seen.Bar ? null : FindTarget(seen.Buttons, p, _all);
        }

        /// <summary>The button at a point if it's an app's own, which can be dragged onto a group.</summary>
        internal static TaskbarButton FindApp(List<TaskbarButton> buttons, Native.POINT p)
        {
            var b = buttons.FirstOrDefault(x => Inside(x.Rect, p));
            return b == null || b.AppId.StartsWith(Group.AppIdPrefix) ? null : b;
        }

        internal static string FindTarget(List<TaskbarButton> buttons, Native.POINT p, ICollection<string> groups) =>
            buttons.FirstOrDefault(x => Inside(x.Rect, p) && groups.Contains(x.AppId))?.AppId;

        /// <summary>
        /// The group button at a point. If the taskbar is set not to combine buttons, a group has one
        /// button per window; those are for picking a window, so they're left alone.
        /// </summary>
        internal static TaskbarButton Find(List<TaskbarButton> buttons, Native.POINT p, ICollection<string> ids)
        {
            var b = buttons.FirstOrDefault(x => Inside(x.Rect, p));
            return b != null && ids.Contains(b.AppId) && buttons.Count(x => x.AppId == b.AppId) == 1 ? b : null;
        }

        private static bool Inside(Native.RECT r, Native.POINT p) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

        private static void SendDrag(Native.POINT from, Native.POINT to)
        {
            bool swapped = Forms.SystemInformation.MouseButtonsSwapped;
            uint down = swapped ? 0x8u : 0x2u, up = swapped ? 0x10u : 0x4u;
            Send(At(from, up), At(from, down), At(to, 0));
        }

        private static void SendRightClick(Native.POINT p)
        {
            bool swapped = Forms.SystemInformation.MouseButtonsSwapped;
            Send(At(p, swapped ? 0x2u : 0x8u), At(p, swapped ? 0x4u : 0x10u));
        }

        /// <summary>A mouse event at a point, marked as ours so we don't react to it.</summary>
        private static Native.INPUT At(Native.POINT p, uint flags)
        {
            var v = Forms.SystemInformation.VirtualScreen;
            return new Native.INPUT
            {
                X = (int)(((p.X - v.Left) * 65536L + 32768) / v.Width), Y = (int)(((p.Y - v.Top) * 65536L + 32768) / v.Height),
                Flags = 0x1 | 0x8000 | 0x4000 | flags, Extra = (IntPtr)Marker,
            };
        }

        private static void Send(params Native.INPUT[] events) => Native.SendInput((uint)events.Length, events, Marshal.SizeOf<Native.INPUT>());

        // ---- the invisible window ----

        private sealed class Cover : Forms.NativeWindow
        {
            private readonly TaskbarClicks _owner;
            private readonly Queue<Action> _work = new Queue<Action>();
            private TaskbarButton _button;
            private Native.POINT _start;
            private bool _right, _dragging, _cancelled;
            public bool Visible { get; private set; }
            public bool Pressed { get; private set; }
            public int Click { get; private set; }
            public IntPtr Bar;

            public Cover(TaskbarClicks owner)
            {
                _owner = owner;
                CreateHandle(new Forms.CreateParams
                {
                    Caption = "TaskStack click", Style = unchecked((int)0x80000000), // popup
                    ExStyle = 0x8 | Native.WS_EX_TOOLWINDOW | 0x80000 | Native.WS_EX_NOACTIVATE, // topmost, layered
                });
                Native.SetLayeredWindowAttributes(Handle, 0, 1, 2); // can't be seen, but can be clicked
            }

            public void Show(TaskbarButton b)
            {
                _button = b;
                Click++;
                Visible = true;
                Native.SetWindowPos(Handle, (IntPtr)(-1), b.Rect.Left, b.Rect.Top, b.Rect.Right - b.Rect.Left, b.Rect.Bottom - b.Rect.Top, 0x10 | 0x40);
            }

            /// <summary>Drops a right-drag. The mouse stays ours until it's let go, or the taskbar would open a menu.</summary>
            private void Cancel()
            {
                if (_dragging && !_cancelled) Tell(_start, DragState.Cancelled);
                _cancelled = true;
            }

            public void CheckEscape() { if (Pressed && _dragging && !_cancelled && _owner.EscapeDown()) Cancel(); }

            private void Tell(Native.POINT at, DragState state) =>
                _owner.Dragged(new TaskbarDrag { Button = _button, At = at, State = state, Target = state == DragState.Cancelled ? null : _owner.TargetAt(at) });

            public void Hide()
            {
                Visible = Pressed = false;
                Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x4 | 0x10 | 0x80);
            }

            public void Post(Action a)
            {
                lock (_work) _work.Enqueue(a);
                Native.PostMessage(Handle, 0x8001, IntPtr.Zero, IntPtr.Zero);
            }

            protected override void WndProc(ref Forms.Message m)
            {
                switch (m.Msg)
                {
                    case 0x8001:
                        Action a; lock (_work) a = _work.Dequeue();
                        a();
                        return;
                    case 0x21: m.Result = (IntPtr)3; return; // clicking us doesn't take focus by itself
                    case 0x204: case 0x206: // right button down
                        if (Pressed) return;
                        Pressed = _right = true; _dragging = _cancelled = false; _start = Screen(m.LParam); Native.SetCapture(Handle);
                        return;
                    case 0x200 when Pressed && _right:
                        var to = Screen(m.LParam);
                        // Leaving the icon starts the drag, so a shaky right-click still opens the menu.
                        if (!Inside(_button.Rect, to)) _dragging = true;
                        CheckEscape();
                        if (_dragging && !_cancelled) Tell(to, DragState.Moving);
                        return;
                    case 0x205 when Pressed && _right:
                        var end = Screen(m.LParam);
                        Pressed = false; Native.ReleaseCapture(); Hide();
                        if (_cancelled) return;
                        if (_dragging) Tell(end, DragState.Dropped); else _owner.ReplayRight(end);
                        return;
                    case 0x201 when Pressed && _right: // pressing the other button is the usual way to call off a drag
                        Cancel(); return;
                    case 0x202 when Pressed && _right: return;
                    case 0x201: case 0x203: // left button down, or the second down of a double-click
                        _right = _dragging = false;
                        Pressed = true; _start = Screen(m.LParam); Native.SetCapture(Handle);
                        return;
                    case 0x200 when Pressed:
                        var now = Screen(m.LParam);
                        var slack = Forms.SystemInformation.DragSize;
                        if (Math.Abs(now.X - _start.X) <= slack.Width && Math.Abs(now.Y - _start.Y) <= slack.Height) return;
                        // The user is moving the button, not clicking it.
                        Native.ReleaseCapture(); Hide();
                        _owner.Replay(_start, now);
                        return;
                    case 0x202 when Pressed:
                        Pressed = false; Native.ReleaseCapture();
                        _owner._clicked(_button.AppId, Click);
                        return;
                    case 0x215 when Pressed && m.LParam != Handle: // something else took the mouse
                        if (_right) Cancel();
                        Hide();
                        return;
                }
                base.WndProc(ref m);
            }

            private Native.POINT Screen(IntPtr l)
            {
                int v = unchecked((int)(long)l);
                return new Native.POINT { X = _button.Rect.Left + (short)v, Y = _button.Rect.Top + (short)(v >> 16) };
            }
        }
    }

    /// <summary>Reads the taskbar through the interface screen readers use.</summary>
    internal static class Taskbar
    {
        public static bool IsBar(IntPtr h)
        {
            var c = new StringBuilder(64);
            Native.GetClassName(h, c, 64);
            return c.ToString() == "Shell_TrayWnd" || c.ToString() == "Shell_SecondaryTrayWnd";
        }

        public static List<IntPtr> Bars()
        {
            var bars = new List<IntPtr>();
            Native.EnumWindows((h, _) => { if (IsBar(h)) bars.Add(h); return true; }, IntPtr.Zero);
            return bars;
        }

        /// <summary>
        /// Every app button. Windows 10 names each one with its app id. Other versions arrange the taskbar
        /// differently; the list is then empty and clicks work as Windows intended.
        /// </summary>
        public static List<TaskbarButton> Buttons(IntPtr bar)
        {
            var result = new List<TaskbarButton>();
            var list = IntPtr.Zero;
            Native.EnumChildWindows(bar, (h, _) =>
            {
                var c = new StringBuilder(64);
                Native.GetClassName(h, c, 64);
                if (c.ToString() == "MSTaskListWClass") list = h;
                return list == IntPtr.Zero;
            }, IntPtr.Zero);
            if (list == IntPtr.Zero) return result;

            var uia = (IUIAutomation)new CUIAutomation();
            var found = uia.ElementFromHandle(list).FindAll(2, uia.CreateTrueCondition()); // direct children
            for (int i = 0, n = found.Length; i < n; i++)
            {
                var e = found.GetElement(i);
                if (e.GetCurrentPropertyValue(30001) is double[] r && r.Length == 4 && e.GetCurrentPropertyValue(30011) is string id)
                    result.Add(new TaskbarButton { AppId = id, Name = e.GetCurrentPropertyValue(30005) as string, Rect = new Native.RECT { Left = (int)r[0], Top = (int)r[1], Right = (int)(r[0] + r[2]), Bottom = (int)(r[1] + r[3]) } });
            }
            return result;
        }

        // Only the methods used here are spelled out; the others hold their place in the table.
        [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] private class CUIAutomation { }

        [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomation
        {
            void CompareElements(); void CompareRuntimeIds(); void GetRootElement();
            IUIAutomationElement ElementFromHandle(IntPtr hwnd);
            void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache(); void ElementFromHandleBuildCache();
            void ElementFromPointBuildCache(); void GetFocusedElementBuildCache(); void CreateTreeWalker(); void ControlViewWalker();
            void ContentViewWalker(); void RawViewWalker(); void RawViewCondition(); void ControlViewCondition(); void ContentViewCondition();
            void CreateCacheRequest();
            [return: MarshalAs(UnmanagedType.IUnknown)] object CreateTrueCondition();
        }

        [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElement
        {
            void SetFocus(); void GetRuntimeId(); void FindFirst();
            IUIAutomationElementArray FindAll(int scope, [MarshalAs(UnmanagedType.IUnknown)] object condition);
            void FindFirstBuildCache(); void FindAllBuildCache(); void BuildUpdatedCache();
            object GetCurrentPropertyValue(int property);
        }

        [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElementArray { int Length { get; } IUIAutomationElement GetElement(int index); }
    }
}
