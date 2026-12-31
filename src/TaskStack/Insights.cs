using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TaskStack
{
    /// <summary>An unbroken stretch of time in one app of one group. Never holds a window title.</summary>
    internal sealed class Stretch
    {
        public const string Other = "Other apps";
        public DateTimeOffset Start, End;
        /// <summary>Null for apps outside the groups; those are never named.</summary>
        public string GroupId;
        public string Group = Other, App = "", FocusId, Focus = "";
        /// <summary>"switched", "focus" (it was turned on or off), "away" or "stopped".</summary>
        public string Ended = "";
        public double Seconds => (End - Start).TotalSeconds;
        public bool SameAs(Stretch o) => GroupId == o.GroupId && App == o.App && FocusId == o.FocusId;
    }

    /// <summary>Turns a look at the front window once a second into stretches. Knows nothing about Windows, so it can be tested with made-up time.</summary>
    internal sealed class Tracker
    {
        /// <summary>Windows passed on the way to another one don't count as a switch.</summary>
        internal static readonly TimeSpan Passing = TimeSpan.FromSeconds(2);
        /// <summary>How long the desktop, Start menu or taskbar still counts as the app before it.</summary>
        internal static readonly TimeSpan Nowhere = TimeSpan.FromSeconds(15);
        internal static readonly TimeSpan Away = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan Asleep = TimeSpan.FromSeconds(60);

        private readonly Action<Stretch> _done;
        private Stretch _now, _next; // _next is in front, but not yet for long enough
        private DateTimeOffset _last;
        private bool _nextIsNowhere;

        public Tracker(Action<Stretch> done) { _done = done; }

        /// <summary>The stretch so far, or null.</summary>
        public Stretch Current => _now;

        /// <param name="what">What's in front, or null for nothing in particular. Its times are filled in here.</param>
        /// <param name="active">When the user last did something.</param>
        public void Look(DateTimeOffset now, Stretch what, DateTimeOffset active)
        {
            if (_last != default && (now - _last > Asleep || now < _last)) Stop("away", _last); // the PC slept, or the clock was changed
            _last = now;
            if (now - active >= Away) { Stop("away", active); return; }
            if (_now != null) _now.End = now;
            if (_now == null)
            {
                if (what != null) Begin(what, now);
                return;
            }
            bool nowhere = what == null;
            what = what ?? new Stretch { FocusId = _now.FocusId, Focus = _now.Focus };
            if (_now.SameAs(what)) { _next = null; return; }
            if (_next == null || !_next.SameAs(what) || _nextIsNowhere != nowhere) { _next = what; _next.Start = now; _nextIsNowhere = nowhere; }
            if (now - _next.Start < (nowhere ? Nowhere : Passing)) return;
            var next = _next;
            Stop(_now.GroupId == next.GroupId && _now.App == next.App ? "focus" : "switched", next.Start);
            Begin(next, next.Start);
            _now.End = now;
        }

        private void Begin(Stretch s, DateTimeOffset at) { s.Start = s.End = at; _now = s; _next = null; }

        public void Stop(string why, DateTimeOffset at)
        {
            var s = _now;
            _now = _next = null;
            if (s == null) return;
            s.End = at; s.Ended = why;
            if (s.Seconds >= 1) _done(s);
        }
    }

    /// <summary>The recorded stretches: one CSV file a month in the Insights folder, and nowhere else.</summary>
    internal static class InsightLog
    {
        public const string Header = "start,end,utc_offset,seconds,group_id,group,app,focus_group_id,focus_group,ended";
        private const string Time = "yyyy-MM-dd HH:mm:ss";
        private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;
        private static readonly List<string> _unsaved = new List<string>(); // Excel locks a file it has open

        public static string Folder => Path.Combine(Store.Home, "Insights");
        private static string Running => Path.Combine(Folder, "now.csv");
        private static string FileFor(string line) => Path.Combine(Folder, "activity-" + line.Substring(0, 7) + ".csv");
        private static string[] Files => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "activity-????-??.csv").OrderBy(f => f, StringComparer.Ordinal).ToArray() : new string[0];

        public static bool Any => _unsaved.Count > 0 || Files.Length > 0;

        internal static string Line(Stretch s)
        {
            string Q(string v) => v == null ? "" : v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? v : "\"" + v.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
            var o = s.Start.Offset;
            return string.Join(",", s.Start.ToString(Time, Plain), s.Start.AddSeconds(Math.Floor(s.Seconds)).ToString(Time, Plain),
                (o < TimeSpan.Zero ? "-" : "+") + o.ToString(@"hh\:mm", Plain), Math.Floor(s.Seconds).ToString(Plain), Q(s.GroupId), Q(s.Group), Q(s.App), Q(s.FocusId), Q(s.Focus), s.Ended);
        }

        internal static Stretch Parse(string line)
        {
            var f = new List<string>(); var v = new StringBuilder(); bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted) { if (c != '"') v.Append(c); else if (i + 1 < line.Length && line[i + 1] == '"') { v.Append(c); i++; } else quoted = false; }
                else if (c == '"') quoted = true;
                else if (c == ',') { f.Add(v.ToString()); v.Clear(); }
                else v.Append(c);
            }
            f.Add(v.ToString());
            if (f.Count != 10 || f[2].Length != 6 || !DateTime.TryParseExact(f[0], Time, Plain, DateTimeStyles.None, out var at)
                || !TimeSpan.TryParseExact(f[2].Substring(1), @"hh\:mm", Plain, out var o) || o.TotalHours > 14 || !double.TryParse(f[3], NumberStyles.None, Plain, out var n)) return null;
            string Id(string x) => x == "" ? null : x;
            var start = new DateTimeOffset(at, f[2][0] == '-' ? -o : o);
            return new Stretch { Start = start, End = start.AddSeconds(n), GroupId = Id(f[4]), Group = f[5], App = f[6], FocusId = Id(f[7]), Focus = f[8], Ended = f[9] };
        }

        /// <summary>Adds a finished stretch.</summary>
        public static void Add(Stretch s) { _unsaved.Add(Line(s)); Save(null); }

        /// <summary>Writes what's waiting, and notes the stretch under way so that a crash or power cut loses a minute at most.</summary>
        public static void Save(Stretch running)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                foreach (var month in _unsaved.GroupBy(FileFor).ToList())
                    try
                    {
                        if (!File.Exists(month.Key)) File.WriteAllText(month.Key, Header + "\r\n", new UTF8Encoding(true)); // with a mark, so Excel reads accents
                        File.AppendAllLines(month.Key, month);
                        foreach (var l in month.ToList()) _unsaved.Remove(l);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { } // open in Excel: try again in a minute
                var rest = _unsaved.ToList();
                if (running != null && running.Seconds >= 1) rest.Add(Line(running) + "stopped"); // it has no ending yet
                if (rest.Count > 0) File.WriteAllLines(Running, rest); else File.Delete(Running);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { App.Log(ex); }
        }

        /// <summary>Takes over what the last run couldn't finish.</summary>
        public static void Recover()
        {
            try
            {
                if (!File.Exists(Running)) return;
                foreach (var l in File.ReadAllLines(Running).Where(l => Parse(l) != null))
                    if (!File.Exists(FileFor(l)) || !Lines(FileFor(l)).Contains(l)) _unsaved.Add(l);
                Save(null);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { App.Log(ex); }
        }

        private static List<string> Lines(string file)
        {
            var all = new List<string>();
            using (var r = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8))
                while (r.ReadLine() is string l) all.Add(l);
            return all;
        }

        /// <summary>Everything recorded since a moment, oldest first.</summary>
        public static List<Stretch> Read(DateTimeOffset from)
        {
            // A stretch is filed under the month it began in, which can be the one before.
            var first = "activity-" + (from.Year < 2 ? from : from.AddDays(-2)).ToString("yyyy-MM", Plain) + ".csv";
            return Files.Where(f => string.CompareOrdinal(Path.GetFileName(f), first) >= 0).SelectMany(Lines).Concat(_unsaved)
                .Select(Parse).Where(s => s != null && s.End > from).OrderBy(s => s.Start).ToList();
        }

        /// <summary>One file with everything, for a spreadsheet, SQL or Python. Returns the number of rows.</summary>
        public static int Export(string file)
        {
            var rows = Files.SelectMany(Lines).Concat(_unsaved).Where(l => Parse(l) != null).ToList();
            File.WriteAllLines(file, new[] { Header }.Concat(rows), new UTF8Encoding(true));
            return rows.Count;
        }

        /// <summary>Deletes the recorded files, and nothing else that may be in the folder.</summary>
        public static void DeleteAll()
        {
            _unsaved.Clear();
            foreach (var f in Files) File.Delete(f);
            if (Directory.Exists(Folder)) File.Delete(Running);
        }
    }

    /// <summary>Records which group is in front while it's switched on.</summary>
    internal sealed class Insights : IDisposable
    {
        private readonly Func<Config> _config;
        private readonly Func<IntPtr, string> _originalId;
        private readonly FocusMode _focus;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private readonly Tracker _tracker = new Tracker(InsightLog.Add);
        private DateTimeOffset _screenOn;
        private bool _locked;
        private int _looks;

        // Tests put their own in place of these.
        internal Func<DateTimeOffset> Now = () => DateTimeOffset.Now;
        internal Func<IntPtr> Front = Native.GetForegroundWindow;
        internal Func<TimeSpan> Idle = SinceInput;
        internal Func<bool> ScreenKeptOn = IsScreenKeptOn;

        public Insights(Func<Config> config, Func<IntPtr, string> originalId, FocusMode focus)
        {
            _config = config; _originalId = originalId; _focus = focus;
            _timer.Tick += (s, e) => Look();
        }

        public Stretch Current => _tracker.Current;

        public bool On
        {
            get => _timer.IsEnabled;
            set
            {
                if (value == On) return;
                if (value) { InsightLog.Recover(); SystemEvents.SessionSwitch += OnSession; _timer.Start(); Look(); }
                else { _timer.Stop(); SystemEvents.SessionSwitch -= OnSession; _tracker.Stop("stopped", Now()); InsightLog.Save(null); _locked = false; }
            }
        }

        private void OnSession(object s, SessionSwitchEventArgs e) => _ui.BeginInvoke((Action)(() =>
        {
            if (!On) return;
            _locked = e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect || e.Reason == SessionSwitchReason.RemoteDisconnect;
            if (_locked) _tracker.Stop("away", Now());
        }));

        internal void Look()
        {
            if (_locked) return;
            var now = Now();
            var input = now - Idle();
            // Watching a video or playing with a controller isn't being away. After two hours without a key
            // or the mouse it is, or a video left running would count all night.
            if (ScreenKeptOn()) _screenOn = now;
            var watching = _screenOn < input.AddHours(2) ? _screenOn : input.AddHours(2);
            _tracker.Look(now, What(Front()), watching > input ? watching : input);
            if (++_looks % 60 == 0) InsightLog.Save(_tracker.Current);
        }

        /// <summary>The group and app a window belongs to; null for the desktop, the taskbar and our own windows.</summary>
        internal Stretch What(IntPtr front)
        {
            if (front == IntPtr.Zero) return null;
            var h = Native.GetAncestor(front, 3); // GA_ROOTOWNER: a dialog counts as the window it belongs to
            if (h == IntPtr.Zero) h = front;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == System.Diagnostics.Process.GetCurrentProcess().Id) return null;
            var w = WindowTools.Describe(h, _originalId(h));
            var on = _focus.Group;
            // An app can be in two groups. Then it counts for the one being worked in.
            var g = _config().Groups.Where(x => x.Members.Any(m => Matcher.Matches(m, w)))
                .OrderBy(x => x.Id == on?.Id ? 0 : x.Id == Current?.GroupId ? 1 : 2).FirstOrDefault();
            if (g == null && !WindowTools.HasTaskbarButton(h)) return null;
            var s = new Stretch { FocusId = on?.Id, Focus = on?.Name ?? "" };
            if (g != null) { s.GroupId = g.Id; s.Group = g.Name; s.App = g.Members.First(m => Matcher.Matches(m, w)).Name; }
            return s;
        }

        private static TimeSpan SinceInput()
        {
            var l = new Native.LASTINPUTINFO { Size = 8 };
            return Native.GetLastInputInfo(ref l) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - l.Time)) : TimeSpan.Zero;
        }

        private static bool IsScreenKeptOn() => Native.CallNtPowerInformation(16, IntPtr.Zero, 0, out uint flags, 4) == 0 && (flags & 2) != 0; // ES_DISPLAY_REQUIRED

        /// <summary>Forgets everything that was recorded.</summary>
        public void Clear() { bool on = On; On = false; try { InsightLog.DeleteAll(); } finally { On = on; } }

        public void Dispose() => On = false;
    }

    /// <summary>What the stretches add up to.</summary>
    internal sealed class Summary
    {
        /// <summary>Coming back within this time makes it an interruption rather than moving on.</summary>
        internal static readonly TimeSpan Back = TimeSpan.FromMinutes(10);

        public sealed class Row { public string Id, Name; public TimeSpan Time; public int Visits; }
        public sealed class Pull { public string From, By; public int Times; }
        /// <summary>Time in groups with or without Focus, and how often they were left for something else.</summary>
        public sealed class Side { public TimeSpan Time; public int Left; public double PerHour => Left / Time.TotalHours; }

        /// <summary>Most time first; apps outside the groups last.</summary>
        public List<Row> Rows = new List<Row>();
        public List<Pull> Pulls = new List<Pull>();
        public Side Focused = new Side(), Unfocused = new Side();
        public TimeSpan Total, InGroups;
        public int Switches;

        private sealed class Visit { public string Id; public DateTimeOffset Start, End; public Stretch Last; public bool Follows; }

        public static Summary Of(IEnumerable<Stretch> all, DateTimeOffset from, DateTimeOffset to)
        {
            var r = new Summary();
            var list = all.Where(s => s.End > from && s.Start < to).OrderBy(s => s.Start)
                .Select(s => new Stretch { Start = s.Start < from ? from : s.Start, End = s.End > to ? to : s.End, GroupId = s.GroupId, Group = s.Group, App = s.App, FocusId = s.FocusId, Focus = s.Focus, Ended = s.Ended }).ToList();
            // Going from app to app inside a group is one visit to it.
            var visits = new List<Visit>();
            foreach (var s in list)
            {
                var v = visits.LastOrDefault();
                bool follows = v != null && v.Last.Ended != "away" && v.Last.Ended != "stopped" && s.Start - v.End < TimeSpan.FromSeconds(3);
                if (follows && v.Id == s.GroupId) { v.End = s.End; v.Last = s; }
                else visits.Add(new Visit { Id = s.GroupId, Start = s.Start, End = s.End, Last = s, Follows = follows });
            }
            var names = list.GroupBy(s => s.GroupId ?? "").ToDictionary(g => g.Key, g => g.Last().Group); // the newest name
            r.Rows = list.GroupBy(s => s.GroupId ?? "").Select(g => new Row { Id = g.Key == "" ? null : g.Key, Name = names[g.Key], Time = Sum(g), Visits = visits.Count(v => (v.Id ?? "") == g.Key) })
                .OrderBy(x => x.Id == null).ThenByDescending(x => x.Time).ToList();
            r.Total = Sum(list);
            r.InGroups = Sum(list.Where(s => s.GroupId != null));
            r.Switches = visits.Count(v => v.Follows);

            var pulls = new Dictionary<string, Pull>();
            for (int i = 0; i + 1 < visits.Count; i++)
            {
                var v = visits[i];
                if (v.Id == null || !visits[i + 1].Follows) continue;
                if (v.Last.FocusId == v.Id) r.Focused.Left++; else if (v.Last.FocusId == null) r.Unfocused.Left++;
                for (int j = i + 1; j < visits.Count && visits[j].Follows && visits[j].Start - v.End <= Back; j++)
                {
                    if (visits[j].Id != v.Id) continue;
                    var by = visits[i + 1].Id ?? "";
                    if (!pulls.TryGetValue(v.Id + "|" + by, out var p)) pulls[v.Id + "|" + by] = p = new Pull { From = names[v.Id], By = names[by] };
                    p.Times++;
                    break;
                }
            }
            r.Pulls = pulls.Values.OrderByDescending(p => p.Times).ThenBy(p => p.From).ToList();
            r.Focused.Time = Sum(list.Where(s => s.GroupId != null && s.FocusId == s.GroupId));
            r.Unfocused.Time = Sum(list.Where(s => s.GroupId != null && s.FocusId == null));
            return r;
        }

        private static TimeSpan Sum(IEnumerable<Stretch> s) => TimeSpan.FromSeconds(s.Sum(x => x.Seconds));

        public static string Text(TimeSpan t) =>
            t.TotalMinutes < 1 ? "under a minute" : t.TotalHours < 1 ? (int)t.TotalMinutes + " min" : (int)t.TotalHours + " h" + (t.Minutes > 0 ? " " + t.Minutes + " min" : "");
    }
}
