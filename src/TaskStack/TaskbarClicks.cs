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
    internal sealed class TaskbarButton { public string AppId, Name; public Native.RECT Rect, Bar; }

    internal enum DragState { Moving, Dropped, Cancelled }

    /// <summary>What moving the mouse with the left button down on an app's icon turned out to be.</summary>
    internal enum LeftMove { Undecided, Rearranging, PulledOff }

    /// <summary>An app's button being dragged with the right mouse button, or pulled off the taskbar with the left.</summary>
    internal sealed class TaskbarDrag
    {
        public TaskbarButton Button;
        public Native.POINT At;
        /// <summary>App id of the group under the pointer, or null.</summary>
        public string Target;
        /// <summary>Another app under the pointer, or null. Only looked for in a left-drag.</summary>
        public TaskbarButton Onto;
        public bool Left;
        public DragState State;
    }

    /// <summary>
    /// Makes a plain left click on a group's button open its panel even while the group has open
    /// windows, when the taskbar would switch windows instead, and lets apps be dragged onto groups:
    /// with the right button, or pulled off the taskbar with the left. Presses on the taskbar's buttons
    /// are held back until it's clear what they're for. A click on a group is then sent to an invisible
    /// window we put over its button, which earns us the right to take the keyboard focus. Anything that
    /// isn't for us is handed on: the taskbar gets its click, right-click, or the drag that rearranges
    /// its icons. Hovering is never held. Turning the wheel or middle-clicking on a group is ours as well.
    /// Windows waits for the listening thread at every mouse event, including those we send, and gives
    /// up after a second. So that thread never sends any itself; a second one does.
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
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _toSend = new System.Collections.Concurrent.BlockingCollection<Action>();
        private Cover _cover;
        private IntPtr _hook;
        private volatile bool _off; // the taskbar couldn't be read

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
            GroupAt = p => Hit(p, false);
            TargetAt = p => Under(p) is Snapshot s ? FindTarget(s.Buttons, p, _all) : null;
            AppAt = p => Under(p) is Snapshot s ? FindApp(s.Buttons, p) : null;
            // Own thread: the mouse must never wait for the rest of the program.
            var t = new Thread(Loop) { IsBackground = true, Name = "Taskbar clicks", Priority = ThreadPriority.AboveNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            new Thread(() => { foreach (var a in _toSend.GetConsumingEnumerable()) try { a(); } catch (Exception ex) { App.Log(ex); } }) { IsBackground = true, Name = "Taskbar input", Priority = ThreadPriority.AboveNormal }.Start();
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
            _off = false;
        }

        /// <summary>Told about each step of dragging an app, on a private thread.</summary>
        public Action<TaskbarDrag> Dragged = d => { };

        /// <summary>
        /// The wheel was turned over a group (1 for down, -1 for up) or it was middle-clicked (0). Comes on a
        /// private thread, at a moment when we may bring another program's window to the front.
        /// </summary>
        public Action<string, int> Gestured = (id, step) => { };
        public volatile bool Gestures = true;

        /// <summary>The panel opened by this click has closed, so uncover the button.</summary>
        public void Release(int click) => Post(() => { if (_cover.Click == click && !_cover.Pressed) _cover.Hide(); });

        /// <summary>Covers a button. Called as the mouse goes down on it.</summary>
        internal IntPtr Press(TaskbarButton b) { _cover.Show(b); return _cover.Handle; }
        internal void Post(Action a) => _cover.Post(a);
        internal bool Covering => _cover.Visible;
        /// <summary>The longest we've kept Windows waiting.</summary>
        internal double SlowestMs;
        internal bool Holding => _held != null;
        internal void CheckCover() => Post(_cover.CheckLanded);
        /// <summary>Hands a press that turned into a drag back to the taskbar.</summary>
        internal Action<Native.POINT, Native.POINT> Replay = SendDrag;
        /// <summary>Hands a right press that wasn't a drag back to the taskbar, which opens its menu.</summary>
        internal Action<Native.POINT> ReplayRight = SendRightClick;
        /// <summary>Hands a left press that was just a click back to the taskbar.</summary>
        internal Action<Native.POINT> ReplayLeft = SendClick;
        internal Action<Native.POINT> ReplayUp = SendUp;
        internal Action<Native.POINT> SendGroupClick = SendClick;
        /// <summary>The group whose button is at a point.</summary>
        internal Func<Native.POINT, string> TargetAt;
        /// <summary>The app whose button is at a point.</summary>
        internal Func<Native.POINT, TaskbarButton> AppAt;
        /// <summary>The group at a point if clicks on it are ours to take.</summary>
        internal Func<Native.POINT, TaskbarButton> GroupAt;
        // Tests put a stand-in here, so they never touch the real taskbar.
        internal Func<IntPtr, bool> IsBar = Taskbar.IsBar;
        internal Func<IntPtr, List<TaskbarButton>> ButtonsOf = Taskbar.Buttons;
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

        public void Dispose() { Post(Forms.Application.ExitThread); _toSend.CompleteAdding(); }

        private void Later(Action a) { if (!_toSend.IsAddingCompleted) _toSend.Add(a); }

        // ---- watching the pointer ----

        private void Look()
        {
            CheckEscape();
            _cover.CheckLanded();
            var bar = !_off && Native.GetCursorPos(out var p) ? BarAt(p) : IntPtr.Zero;
            if (bar == IntPtr.Zero) { if (!_cover.Pressed && _held == null) Unhook(); return; }
            if (_hook == IntPtr.Zero) _hook = Native.SetWindowsHookEx(14, _hookProc, Native.GetModuleHandle(null), 0);
            var seen = _seen;
            if ((seen == null || seen.Bar != bar || Environment.TickCount - seen.Time > 400) && Interlocked.Exchange(ref _reading, 1) == 0)
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { _seen = new Snapshot { Bar = bar, Buttons = ButtonsOf(bar), Time = Environment.TickCount }; }
                    catch (COMException) { } // Explorer is busy or restarting; the next look tries again
                    catch (Exception ex) { App.Log(ex); _off = true; }
                    finally { _reading = 0; }
                });
        }

        private void Unhook() { if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }

        /// <summary>The taskbar at a point, unless something else is on top of it there.</summary>
        private IntPtr BarAt(Native.POINT p)
        {
            var h = Native.GetAncestor(Native.WindowFromPoint(p), Native.GA_ROOT);
            if (h == _cover.Handle && _cover.Visible) return _cover.Bar;
            return IsBar(h) ? h : IntPtr.Zero;
        }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (code == 0)
                {
                    var e = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(data);
                    if (e.Extra != (IntPtr)Marker && Mouse((int)message, e.Point, (short)(e.Data >> 16))) return (IntPtr)1;
                }
            }
            catch (Exception ex) { App.Log(ex); }
            finally { SlowestMs = Math.Max(SlowestMs, (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency); }
            return Native.CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private const int Move = 0x200, LeftDown = 0x201, LeftUp = 0x202, RightDown = 0x204, RightUp = 0x205, MiddleDown = 0x207, MiddleUp = 0x208, Wheel = 0x20A;

        /// <summary>Looks at a mouse event before anyone else gets it. True to keep it from them.</summary>
        internal bool Mouse(int m, Native.POINT p, int wheel = 0)
        {
            if (_eatUp != 0 && m == _eatUp) { _eatUp = 0; return true; }
            if (_held == null && m == LeftUp)
                lock (_toSend) if (_handing) { _handedUp = OnScreen(p); return true; } // it goes after the drag we're about to hand on
            if (_held != null)
            {
                if (m != (_heldRight ? RightDown : LeftDown)) return Held(m, OnScreen(p));
                // Pressed again without having been let go, for example after the lock screen: start over.
                Cancel(); _held = null;
            }
            if ((m == Wheel || m == MiddleDown) && Gesture(m, p, wheel)) return true;
            if (m != LeftDown && m != RightDown && m != MiddleDown || _cover.Pressed) return false;
            bool ours = _cover.Visible && Native.WindowFromPoint(p) == _cover.Handle;
            if (m == LeftDown && (ours || Down(0x11))) return false;
            if (ours) { Post(_cover.Hide); return false; } // these belong to the taskbar
            if (m == LeftDown && Hit(p, false) is TaskbarButton group) { Hold(group, p, false); return true; }
            if (m == MiddleDown || m == LeftDown && KeyHeld || !(Hit(p, true) is TaskbarButton app)) return false;
            Hold(app, p, m == RightDown);
            return true;
        }

        private int _turned, _turnedAt, _steppedAt;

        private bool Gesture(int m, Native.POINT p, int wheel)
        {
            if (!Gestures || _cover.Pressed || Down(0x11) || KeyHeld || !(GroupAt(p) is TaskbarButton b)) return false;
            int step = 0, now = Environment.TickCount;
            if (m == MiddleDown) _eatUp = MiddleUp;
            else
            {
                // Touchpads turn in many small steps; a notch of an ordinary wheel is 120.
                if (now - _turnedAt > 400 || Math.Sign(wheel) != Math.Sign(_turned)) _turned = 0;
                _turnedAt = now;
                _turned += wheel;
                if (Math.Abs(_turned) < 120) return true;
                step = _turned > 0 ? -1 : 1;
                _turned = 0;
                if (now - _steppedAt < 120) return true; // windows can't come up faster than that
                _steppedAt = now;
            }
            Post(() => ClickCover(b, p, step));
            return true;
        }

        // ---- a press on an app's button, until we know what it's for ----

        private TaskbarButton _held;
        private Native.POINT _heldAt;
        private bool _heldRight, _dragging, _cancelled;
        private int _eatUp; // the end of a press nobody heard about
        private bool _handing; // a drag is about to be handed to the taskbar
        private Native.POINT? _handedUp; // and this is where the button was let go meanwhile

        internal void Hold(TaskbarButton b, Native.POINT p, bool right)
        {
            _held = b; _heldAt = p; _heldRight = right;
            _dragging = _cancelled = false;
        }

        private bool Held(int m, Native.POINT p)
        {
            var b = _held;
            if (m == Move)
            {
                if (_dragging || _cancelled) { }
                // Leaving the icon starts a right-drag, so a shaky right-click still opens the menu.
                else if (_heldRight) _dragging = !Inside(b.Rect, p);
                else
                {
                    var move = IsGroup(b) ? JudgeGroup(_heldAt, p) : Judge(b, _heldAt, p);
                    if (move == LeftMove.Rearranging) { _held = null; HandOver(_heldAt, p); return false; }
                    _dragging = move == LeftMove.PulledOff;
                }
                CheckEscape();
                if (_dragging && !_cancelled) Tell(p, DragState.Moving);
                return false; // the pointer always moves
            }
            if (m == (_heldRight ? RightUp : LeftUp))
            {
                if (!_cancelled && _dragging) Tell(p, DragState.Dropped);
                _held = null;
                var at = Inside(b.Rect, p) ? p : _heldAt;
                if (_cancelled || _dragging) { }
                else if (_heldRight) Later(() => ReplayRight(at));
                else if (IsGroup(b)) Post(() => ClickCover(b, at));
                else Later(() => ReplayLeft(at));
                return true;
            }
            // Pressing the other button is the usual way to call off a drag.
            if (m == LeftDown || m == RightDown) { Cancel(); _eatUp = m + 1; return true; }
            return false;
        }

        private static bool IsGroup(TaskbarButton b) => b.AppId.StartsWith(Group.AppIdPrefix);

        // A group can't be dropped on anything, so any real movement is for the taskbar.
        private static LeftMove JudgeGroup(Native.POINT from, Native.POINT to)
        {
            var slack = Forms.SystemInformation.DragSize;
            return Math.Abs(to.X - from.X) > slack.Width || Math.Abs(to.Y - from.Y) > slack.Height ? LeftMove.Rearranging : LeftMove.Undecided;
        }

        /// <summary>
        /// Gives the taskbar the press and the movement so far. The button's release is kept back until
        /// then, or the taskbar would hear of it first and never see the drag end.
        /// </summary>
        private void HandOver(Native.POINT from, Native.POINT to)
        {
            lock (_toSend) { _handing = true; _handedUp = null; }
            Later(() =>
            {
                Native.POINT? up;
                try { Replay(from, to); }
                finally { lock (_toSend) { _handing = false; up = _handedUp; } }
                if (up != null) ReplayUp(up.Value);
            });
        }

        /// <summary>Opens a group: the click goes to the cover, so that the panel may take the focus.</summary>
        private void ClickCover(TaskbarButton b, Native.POINT at, int? step = null)
        {
            _cover.Show(b, step);
            var cover = _cover.Handle;
            Later(() =>
            {
                if (Native.WindowFromPoint(at) == cover) SendGroupClick(at);
                else Post(() => { _cover.Hide(); if (step != null) Gestured(b.AppId, step.Value); else _clicked(b.AppId, _cover.Click); });
            });
        }

        /// <summary>Calls off a drag. The press stays ours until it's let go, or the taskbar would take it as a click.</summary>
        private void Cancel()
        {
            if (_dragging && !_cancelled) Tell(_heldAt, DragState.Cancelled);
            _cancelled = true;
        }

        private void CheckEscape() { if (_held != null && _dragging && !_cancelled && EscapeDown()) Cancel(); }

        private void Tell(Native.POINT at, DragState state)
        {
            var d = new TaskbarDrag { Button = _held, At = at, State = state, Left = !_heldRight };
            if (state != DragState.Cancelled)
            {
                d.Target = TargetAt(at);
                // Not for right-drags: a sloppy right-click could end on the icon next door.
                if (d.Left && d.Target == null && AppAt(at) is TaskbarButton other && other.AppId != _held.AppId) d.Onto = other;
            }
            Dragged(d);
        }

        /// <summary>Windows reports where the mouse was pushed to, which can be past the edge of the screen.</summary>
        private static Native.POINT OnScreen(Native.POINT p)
        {
            var mi = new Native.MONITORINFO { Size = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(Native.MonitorFromPoint(p, 2), ref mi)) return p;
            return new Native.POINT { X = Math.Max(mi.Monitor.Left, Math.Min(p.X, mi.Monitor.Right - 1)), Y = Math.Max(mi.Monitor.Top, Math.Min(p.Y, mi.Monitor.Bottom - 1)) };
        }

        // Ctrl+click is Windows' own shortcut for cycling through a button's windows, and on an app's
        // button Shift, Alt and the Windows key have meanings too, so those presses are left alone.
        private static bool KeyHeld => Down(0x10) || Down(0x12) || Down(0x5B) || Down(0x5C);
        private static bool Down(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;

        private TaskbarButton Hit(Native.POINT p, bool app)
        {
            var seen = _seen;
            if (_off || seen == null || Environment.TickCount - seen.Time > 1500 || BarAt(p) != seen.Bar) return null;
            // Windows drops the clicks we hand back while an administrator's window is in front.
            if (Native.IsOutOfReach(Native.GetForegroundWindow())) return null;
            _cover.Bar = seen.Bar;
            return app ? FindApp(seen.Buttons, p) : Find(seen.Buttons, p, _ids);
        }

        private Snapshot Under(Native.POINT p) => _seen is Snapshot s && BarAt(p) == s.Bar ? s : null;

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
            // Windows knows about a press that landed on the cover, so that one has to end first.
            if ((Native.GetAsyncKeyState(swapped ? 2 : 1) & 0x8000) != 0) Send(At(from, up), At(from, down), At(to, 0));
            else Send(At(from, down), At(to, 0));
        }

        private static void SendUp(Native.POINT p) => Send(At(p, Forms.SystemInformation.MouseButtonsSwapped ? 0x10u : 0x4u));

        private static void SendClick(Native.POINT p)
        {
            bool swapped = Forms.SystemInformation.MouseButtonsSwapped;
            Send(At(p, swapped ? 0x8u : 0x2u), At(p, swapped ? 0x10u : 0x4u));
        }

        /// <summary>
        /// Tells rearranging icons from pulling one off the taskbar. Only a movement that goes nearly
        /// straight out is a pull, once it's clearly past the edge: people often lift an icon a little
        /// while they slide it along.
        /// </summary>
        internal static LeftMove Judge(TaskbarButton b, Native.POINT from, Native.POINT to)
        {
            bool upright = b.Bar.Bottom - b.Bar.Top > b.Bar.Right - b.Bar.Left; // on the left or right of the screen
            int along = Math.Abs(upright ? to.Y - from.Y : to.X - from.X), across = Math.Abs(upright ? to.X - from.X : to.Y - from.Y);
            int Past(Native.RECT r) => upright ? Math.Max(r.Left - to.X, to.X - r.Right) : Math.Max(r.Top - to.Y, to.Y - r.Bottom);
            int slack = Math.Max(Forms.SystemInformation.DragSize.Width, (upright ? b.Rect.Right - b.Rect.Left : b.Rect.Bottom - b.Rect.Top) / 4);
            if (along > slack && 2 * along > across) return LeftMove.Rearranging;
            // An icon picked up by its top edge is past the taskbar almost at once, so wait for some distance too.
            if (Past(b.Bar) > slack && across > 3 * slack) return LeftMove.PulledOff;
            // A taskbar can have several rows, and icons are moved between them too.
            return Past(b.Bar) <= 0 && Past(b.Rect) > slack ? LeftMove.Rearranging : LeftMove.Undecided;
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
            private bool _landed;
            private int? _step; // the gesture this click stands for, if any
            private int _shownAt;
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

            public void Show(TaskbarButton b, int? step = null)
            {
                _button = b; _step = step;
                Click++;
                Visible = true;
                _landed = false; _shownAt = Environment.TickCount;
                Native.SetWindowPos(Handle, (IntPtr)(-1), b.Rect.Left, b.Rect.Top, b.Rect.Right - b.Rect.Left, b.Rect.Bottom - b.Rect.Top, 0x10 | 0x40);
            }

            /// <summary>If the press went to the taskbar after all, get out of its way.</summary>
            public void CheckLanded() { if (Visible && !_landed && Environment.TickCount - _shownAt > 250) Hide(); }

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
                    case 0x201: case 0x203: // left button down, or the second down of a double-click
                        Pressed = _landed = true; _start = Screen(m.LParam); Native.SetCapture(Handle);
                        return;
                    case 0x200 when Pressed:
                        var now = Screen(m.LParam);
                        var slack = Forms.SystemInformation.DragSize;
                        if (Math.Abs(now.X - _start.X) <= slack.Width && Math.Abs(now.Y - _start.Y) <= slack.Height) return;
                        // The user is moving the button, not clicking it.
                        Native.ReleaseCapture(); Hide();
                        _owner.HandOver(_start, now);
                        return;
                    case 0x202 when Pressed:
                        Pressed = false; Native.ReleaseCapture();
                        if (_step is int step) { Hide(); _owner.Gestured(_button.AppId, step); }
                        else _owner._clicked(_button.AppId, Click);
                        return;
                    case 0x215 when Pressed && m.LParam != Handle: // something else took the mouse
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

        /// <summary>Where a button is, looking first on the screen the pointer is on. Null if it isn't there.</summary>
        public static TaskbarButton Find(string appId)
        {
            Native.GetCursorPos(out var p);
            var here = Native.MonitorFromPoint(p, 2);
            return Bars().OrderBy(b => Native.MonitorFromWindow(b, 2) == here ? 0 : 1).SelectMany(Buttons).FirstOrDefault(b => b.AppId == appId);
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

            Native.GetWindowRect(bar, out var area);
            var uia = (IUIAutomation)new CUIAutomation();
            var found = uia.ElementFromHandle(list).FindAll(2, uia.CreateTrueCondition()); // direct children
            for (int i = 0, n = found.Length; i < n; i++)
            {
                var e = found.GetElement(i);
                if (e.GetCurrentPropertyValue(30001) is double[] r && r.Length == 4 && e.GetCurrentPropertyValue(30011) is string id)
                    result.Add(new TaskbarButton { AppId = id, Name = e.GetCurrentPropertyValue(30005) as string, Bar = area, Rect = new Native.RECT { Left = (int)r[0], Top = (int)r[1], Right = (int)(r[0] + r[2]), Bottom = (int)(r[1] + r[3]) } });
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
