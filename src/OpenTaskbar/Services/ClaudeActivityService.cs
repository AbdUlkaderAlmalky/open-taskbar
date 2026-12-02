using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Threading;
using OpenTaskbar.Core;

namespace OpenTaskbar.Services
{
    public enum ClaudeWorkState { Idle, Thinking, RunningTool }

    /// <summary>
    /// Watches Claude Code's session logs to know, live, when Claude is working on a task
    /// (any session file being written), which project it is in, and when the task finishes.
    /// </summary>
    public sealed class ClaudeActivityService
    {
        public static ClaudeActivityService Instance { get; } = new();

        public ClaudeWorkState State { get; private set; }
        public bool Working => State != ClaudeWorkState.Idle;
        public string Project { get; private set; } = "";
        public DateTime Started { get; private set; }
        public long TokensAtStart { get; private set; }
        public long Tokens => TokensAtStart < 0 ? 0 : Math.Max(0, ClaudeUsageService.Instance.Snapshot.TodayTokens - TokensAtStart);
        /// <summary>How many Claude Code sessions wrote to their log in the last few seconds.</summary>
        public int ActiveSessions { get; private set; }
        private readonly System.Collections.Generic.Dictionary<string, DateTime> _writes = new(StringComparer.OrdinalIgnoreCase);

        public event Action Changed;
        /// <summary>project, duration, tokens</summary>
        public event Action<string, TimeSpan, long> Completed;

        private readonly List<FileSystemWatcher> _watchers = new();
        private DateTime _lastWrite = DateTime.MinValue;
        private string _activeFile;
        private DispatcherTimer _timer;
        private bool _endTurn;

        public void Start()
        {
            EnsureWatchers();
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (s, e) => Evaluate(), Dispatcher.CurrentDispatcher);
            _timer.Start();
        }

        private readonly HashSet<string> _watched = new(StringComparer.OrdinalIgnoreCase);
        private DateTime _watchersCheckedAt;

        /// <summary>Watches every Claude Code log folder — including ones created after we started
        /// (e.g. Claude Code installed / first used later, or the data folder changed in settings).</summary>
        private void EnsureWatchers()
        {
            _watchersCheckedAt = DateTime.Now;
            foreach (var folder in ClaudeUsageService.CandidateFolders().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (_watched.Contains(folder) || !Directory.Exists(folder)) continue;
                try
                {
                    var w = new FileSystemWatcher(folder, "*.jsonl")
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024
                    };
                    w.Changed += (s, e) => OnWrite(e.FullPath);
                    w.Created += (s, e) => OnWrite(e.FullPath);
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                    _watched.Add(folder);
                }
                catch { }
            }
        }

        private void OnWrite(string path)
        {
            lock (this) { _lastWrite = DateTime.Now; _activeFile = path; _writes[SessionKey(path)] = DateTime.Now; }
        }

        private void Evaluate()
        {
            if ((DateTime.Now - _watchersCheckedAt).TotalSeconds > 60) EnsureWatchers();
            if (!AppSettings.Current.Claude.LiveActivity) { if (Working) SetIdle(false); return; }
            DateTime last; string file;
            lock (this)
            {
                last = _lastWrite; file = _activeFile;
                foreach (var k in _writes.Where(kv => DateTime.Now - kv.Value > TimeSpan.FromSeconds(20)).Select(kv => kv.Key).ToList()) _writes.Remove(k);
                int n = _writes.Count;
                if (n != ActiveSessions) { ActiveSessions = n; Changed?.Invoke(); }
            }
            // baseline for "tokens used by this task" once usage data is available
            if (Working && TokensAtStart < 0 && ClaudeUsageService.Instance.Snapshot.HasData) TokensAtStart = ClaudeUsageService.Instance.Snapshot.TodayTokens;
            var quiet = DateTime.Now - last;

            if (quiet < TimeSpan.FromSeconds(4))
            {
                var (stop, cwd) = ReadTail(file);
                if (!Working)
                {
                    Started = DateTime.Now;
                    TokensAtStart = ClaudeUsageService.Instance.Snapshot.HasData ? ClaudeUsageService.Instance.Snapshot.TodayTokens : -1;
                    ClaudeUsageService.Instance.FastRefresh = true;
                }
                if (!string.IsNullOrEmpty(cwd)) Project = Path.GetFileName(cwd.TrimEnd('\\', '/'));
                _endTurn = stop == "end_turn";
                var st = stop == "tool_use" ? ClaudeWorkState.RunningTool : ClaudeWorkState.Thinking;
                if (st != State || !Working) { State = st; Changed?.Invoke(); }
            }
            else if (Working)
            {
                // a turn that ended normally finishes quickly; otherwise allow long tools / thinking
                bool finished = _endTurn ? quiet > TimeSpan.FromSeconds(4) : quiet > TimeSpan.FromSeconds(45);
                if (finished) SetIdle(true);
                else if (!_endTurn && State != ClaudeWorkState.RunningTool && quiet > TimeSpan.FromSeconds(8))
                {
                    State = ClaudeWorkState.RunningTool;
                    Changed?.Invoke();
                }
            }
        }

        private void SetIdle(bool completed)
        {
            var dur = DateTime.Now - Started;
            State = ClaudeWorkState.Idle;
            ClaudeUsageService.Instance.FastRefresh = false;
            ClaudeUsageService.Instance.Refresh();
            Changed?.Invoke();
            if (completed && dur > TimeSpan.FromSeconds(8)) Completed?.Invoke(Project, dur, Tokens);
        }

        /// <summary>Subagent logs live under the parent session folder; count them as that session.</summary>
        private static string SessionKey(string path)
        {
            var dir = Path.GetDirectoryName(path) ?? "";
            if (Path.GetFileName(dir).Equals("subagents", StringComparison.OrdinalIgnoreCase)) return Path.GetDirectoryName(dir);
            return Path.ChangeExtension(path, null);
        }

        /// <summary>Reads the last complete line of the log: stop reason + working directory.</summary>
        private static (string stop, string cwd) ReadTail(string path)
        {
            if (path == null) return (null, null);
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long len = fs.Length;
                int take = (int)Math.Min(len, 96 * 1024);
                fs.Seek(len - take, SeekOrigin.Begin);
                var buf = new byte[take];
                int n = fs.Read(buf, 0, take);
                var text = Encoding.UTF8.GetString(buf, 0, n);
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                string stop = null, cwd = null;
                for (int i = lines.Length - 1; i >= 0 && (stop == null || cwd == null); i--)
                {
                    var l = lines[i];
                    cwd ??= Field(l, "\"cwd\":\"");
                    if (stop == null && l.Contains("\"type\":\"assistant\"", StringComparison.Ordinal))
                        stop = Field(l, "\"stop_reason\":\"") ?? "streaming";
                    if (stop == null && l.Contains("\"type\":\"user\"", StringComparison.Ordinal)) stop = "user";
                }
                return (stop, cwd?.Replace("\\\\", "\\"));
            }
            catch { return (null, null); }
        }

        private static string Field(string s, string prefix)
        {
            int i = s.LastIndexOf(prefix, StringComparison.Ordinal);
            if (i < 0) return null;
            i += prefix.Length;
            int j = s.IndexOf('"', i);
            return j > i ? s.Substring(i, j - i) : null;
        }
    }
}
