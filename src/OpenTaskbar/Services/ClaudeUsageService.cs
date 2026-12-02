using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using OpenTaskbar.Core;

namespace OpenTaskbar.Services
{
    public sealed class ClaudeSnapshot
    {
        public bool HasData;
        public long TodayInput, TodayOutput, TodayCacheWrite, TodayCacheRead;
        public long TodayTokens => TodayInput + TodayOutput + TodayCacheWrite;
        public int TodayMessages;
        // weekly window (resets on the plan's weekly reset day/hour)
        public DateTime WeekStart, WeekEnd;
        public long WeekTokens;
        public long WeekBudget;            // 0 = not calibrated yet
        public double BurnPerMinute;       // average over the last hour
        public long[] Last7Days = new long[7];          // index 6 = today
        public Dictionary<string, long> TodayByModel = new();
        public string LastModel;
        public DateTime LastActivity;

        // Live plan limits (Claude Pro / Max), when available
        public bool LiveAvailable;
        public double SevenDayUtil = -1;   // 0..100
        public DateTime? SevenDayReset;

        private bool LiveWeekly => LiveAvailable && SevenDayUtil >= 0;
        /// <summary>True when a weekly percentage is known (official figure, or calibrated budget).</summary>
        public bool HasWeekly => LiveWeekly || WeekBudget > 0;
        /// <summary>Share of the weekly limit used, 0..1.</summary>
        public double WeeklyFraction => LiveWeekly ? SevenDayUtil / 100.0 : WeekBudget > 0 ? Math.Min(1.5, (double)WeekTokens / WeekBudget) : 0;
        public DateTime? WeeklyReset => LiveWeekly && SevenDayReset.HasValue ? SevenDayReset : WeekEnd == default ? null : WeekEnd;
    }

    /// <summary>
    /// Reads Claude Code's local session logs (~/.claude/projects/**/*.jsonl) incrementally and
    /// aggregates token usage into today / rolling 5-hour block / 7-day figures.
    /// Optionally queries the live plan-limit endpoint with the local Claude Code login.
    /// </summary>
    public sealed class ClaudeUsageService
    {
        public static ClaudeUsageService Instance { get; } = new();
        public ClaudeSnapshot Snapshot { get; private set; } = new();
        public event Action Updated;

        private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _seen = new();
        private readonly List<Entry> _entries = new();
        private readonly object _lock = new();
        private DispatcherTimer _timer;
        private int _busy;
        private DateTime _lastLive = DateTime.MinValue;
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

        private struct Entry { public DateTime Time; public long In, Out, CW, CR; public string Model, Key; }

        /// <summary>Refresh every 3 s instead of 10 s (while Claude is working, so live token counts move).</summary>
        public bool FastRefresh
        {
            get => _timer?.Interval.TotalSeconds < 5;
            set { if (_timer != null) _timer.Interval = TimeSpan.FromSeconds(value ? 3 : 10); }
        }

        public void Start()
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _timer.Tick += (s, e) => Refresh();
            _timer.Start();
            Refresh();
        }

        public static IEnumerable<string> CandidateFolders()
        {
            var custom = AppSettings.Current.Claude.DataFolder;
            if (!string.IsNullOrWhiteSpace(custom)) yield return custom;
            var env = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (!string.IsNullOrWhiteSpace(env))
                foreach (var p in env.Split(',', StringSplitOptions.RemoveEmptyEntries)) yield return Path.Combine(p.Trim(), "projects");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, ".claude", "projects");
            yield return Path.Combine(home, ".config", "claude", "projects");
        }

        public void Refresh()
        {
            if (!AppSettings.Current.Claude.Enabled) return;
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            var dispatcher = Dispatcher.CurrentDispatcher;
            Task.Run(async () =>
            {
                try
                {
                    ScanLogs();
                    var snap = Aggregate();
                    await QueryLiveAsync(snap);
                    _ = dispatcher.BeginInvoke(() => { Snapshot = snap; Updated?.Invoke(); });
                }
                catch { }
                finally { Interlocked.Exchange(ref _busy, 0); }
            });
        }

        private void ScanLogs()
        {
            var cutoff = DateTime.Now.AddDays(-8);
            foreach (var folder in CandidateFolders().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(folder)) continue;
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(folder, "*.jsonl", SearchOption.AllDirectories); }
                catch { continue; }
                foreach (var f in files)
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if (fi.LastWriteTime < cutoff) continue;
                        _offsets.TryGetValue(f, out long off);
                        if (fi.Length < off) off = 0;               // file rewritten
                        if (fi.Length == off) continue;
                        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        fs.Seek(off, SeekOrigin.Begin);
                        using var sr = new StreamReader(fs, Encoding.UTF8, false, 1 << 16);
                        long consumed = off;
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            // only commit fully-written lines (the writer may be mid-line)
                            if (sr.EndOfStream && !EndsWithNewline(fs)) break;
                            consumed += Encoding.UTF8.GetByteCount(line) + 1;
                            if (line.Length < 50 || !line.Contains("\"usage\"")) continue;
                            ParseLine(line);
                        }
                        _offsets[f] = Math.Min(consumed, fi.Length);
                    }
                    catch { }
                }
            }
        }

        private static bool EndsWithNewline(FileStream fs)
        {
            try
            {
                long pos = fs.Position;
                fs.Seek(-1, SeekOrigin.End);
                int b = fs.ReadByte();
                fs.Position = pos;
                return b == '\n';
            }
            catch { return true; }
        }

        /// <summary>
        /// Fast path: log lines can be hundreds of KB (they embed message content), so instead of
        /// parsing the whole line we pull out the few fields we need and parse only the small usage object.
        /// </summary>
        private void ParseLine(string line)
        {
            if (!line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal)) return;
            int msgIdx = line.IndexOf("\"message\":{", StringComparison.Ordinal);
            if (msgIdx < 0) return;
            int usageIdx = line.IndexOf("\"usage\":{", msgIdx, StringComparison.Ordinal);
            if (usageIdx < 0) return;
            int objStart = usageIdx + 8;
            int objEnd = MatchBrace(line, objStart);
            if (objEnd < 0) return;

            string id = Field(line, "\"id\":\"", msgIdx);
            string req = Field(line, "\"requestId\":\"", 0);
            string model = Field(line, "\"model\":\"", msgIdx) ?? "?";
            string ts = Field(line, "\"timestamp\":\"", 0);
            if (model == "<synthetic>" || ts == null) return;
            if (!DateTime.TryParse(ts, null, System.Globalization.DateTimeStyles.RoundtripKind, out var time)) return;
            string key = (id ?? Guid.NewGuid().ToString()) + "|" + req;

            using var doc = JsonDocument.Parse(line.AsMemory(objStart, objEnd - objStart + 1));
            var u = doc.RootElement;
            lock (_lock)
            {
                if (!_seen.Add(key)) return;
                _entries.Add(new Entry
                {
                    Time = time.ToLocalTime(),
                    In = L(u, "input_tokens"),
                    Out = L(u, "output_tokens"),
                    CW = L(u, "cache_creation_input_tokens"),
                    CR = L(u, "cache_read_input_tokens"),
                    Model = model,
                    Key = key
                });
            }
        }

        private static string Field(string s, string prefix, int from)
        {
            int i = s.IndexOf(prefix, from, StringComparison.Ordinal);
            if (i < 0) return null;
            i += prefix.Length;
            int j = s.IndexOf('"', i);
            return j > i ? s.Substring(i, j - i) : null;
        }

        private static int MatchBrace(string s, int start)
        {
            int depth = 0;
            bool inStr = false;
            for (int i = start; i < s.Length; i++)
            {
                char ch = s[i];
                if (inStr)
                {
                    if (ch == '\\') i++;
                    else if (ch == '"') inStr = false;
                    continue;
                }
                if (ch == '"') inStr = true;
                else if (ch == '{') depth++;
                else if (ch == '}' && --depth == 0) return i;
            }
            return -1;
        }

        private static long L(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

        private ClaudeSnapshot Aggregate()
        {
            var s = new ClaudeSnapshot();
            List<Entry> list;
            lock (_lock)
            {
                var cutoff = DateTime.Now.AddDays(-8);
                if (_entries.RemoveAll(x => x.Time < cutoff) > 0)
                {
                    // forget de-dup keys of entries that aged out, so the set doesn't grow forever
                    _seen.Clear();
                    foreach (var e in _entries) _seen.Add(e.Key);
                }
                list = _entries.OrderBy(x => x.Time).ToList();
            }
            if (list.Count == 0) return s;
            s.HasData = true;
            var now = DateTime.Now;
            var today = now.Date;
            foreach (var e in list)
            {
                int dayIdx = 6 - (int)(today - e.Time.Date).TotalDays;
                if (dayIdx >= 0 && dayIdx < 7) s.Last7Days[dayIdx] += e.In + e.Out + e.CW;
                if (e.Time.Date == today)
                {
                    s.TodayInput += e.In; s.TodayOutput += e.Out; s.TodayCacheWrite += e.CW; s.TodayCacheRead += e.CR;
                    s.TodayMessages++;
                    var model = PrettyModel(e.Model);
                    s.TodayByModel[model] = s.TodayByModel.GetValueOrDefault(model) + e.In + e.Out + e.CW;
                }
            }
            var last = list[^1];
            s.LastActivity = last.Time;
            s.LastModel = PrettyModel(last.Model);

            // weekly window: from the most recent reset point to the next one
            (s.WeekStart, s.WeekEnd) = WeekWindow(now);
            long hourTokens = 0;
            foreach (var e in list)
            {
                if (e.Time >= s.WeekStart) s.WeekTokens += e.In + e.Out + e.CW;
                if (now - e.Time <= TimeSpan.FromHours(1)) hourTokens += e.In + e.Out + e.CW;
            }
            s.BurnPerMinute = hourTokens / 60.0;
            s.WeekBudget = (long)Math.Max(0, AppSettings.Current.Claude.WeeklyTokenBudget);
            return s;
        }

        public static (DateTime start, DateTime end) WeekWindow(DateTime now)
        {
            var c = AppSettings.Current.Claude;
            var start = now.Date.AddHours(Math.Clamp(c.WeeklyResetHour, 0, 23));
            int back = ((int)now.DayOfWeek - (int)c.WeeklyResetDay + 7) % 7;
            start = start.AddDays(-back);
            if (start > now) start = start.AddDays(-7);
            return (start, start.AddDays(7));
        }

        /// <summary>
        /// Calibrates the weekly budget from the percentage claude.ai shows right now:
        /// budget = tokens used this week ÷ that percentage. Returns false if there is no usage yet.
        /// </summary>
        public bool Calibrate(double percent)
        {
            var s = Snapshot;
            if (percent <= 0 || percent > 100 || s.WeekTokens <= 0) return false;
            AppSettings.Current.Claude.WeeklyTokenBudget = Math.Round(s.WeekTokens / (percent / 100.0));
            AppSettings.Commit();
            Refresh();
            return true;
        }

        public static string PrettyModel(string id)
        {
            if (string.IsNullOrEmpty(id)) return "Claude";
            var l = id.ToLowerInvariant();
            string fam = l.Contains("opus") ? "Opus" : l.Contains("sonnet") ? "Sonnet" : l.Contains("haiku") ? "Haiku" : l.Contains("fable") ? "Fable" : id;
            var parts = l.Replace("claude-", "").Split('-');
            var nums = parts.Where(p => p.Length <= 2 && p.All(char.IsDigit)).Take(2).ToArray();
            return nums.Length > 0 ? fam + " " + string.Join(".", nums) : fam;
        }

        // ----------------------------------------------------------------- live limits
        private ClaudeSnapshot _liveCache;

        private async Task QueryLiveAsync(ClaudeSnapshot snap)
        {
            if (!AppSettings.Current.Claude.UseLiveLimits) return;
            if (DateTime.Now - _lastLive < TimeSpan.FromSeconds(110) && _liveCache != null)
            {
                CopyLive(_liveCache, snap);
                return;
            }
            _lastLive = DateTime.Now;
            string token = ReadOAuthToken();
            if (token == null) { _liveCache = null; return; }
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
                req.Headers.TryAddWithoutValidation("User-Agent", "OpenTaskbar/1.0");
                using var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) { KeepLastLive(snap); return; }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var live = new ClaudeSnapshot { LiveAvailable = true };
                ReadWindow(doc.RootElement, "seven_day", out live.SevenDayUtil, out live.SevenDayReset);
                _liveCache = live;
                _liveAt = DateTime.Now;
                CopyLive(live, snap);
            }
            catch { KeepLastLive(snap); }
        }

        private DateTime _liveAt;

        /// <summary>A failed / rate-limited refresh keeps the last good figure (for up to 15 min) instead of flickering.</summary>
        private void KeepLastLive(ClaudeSnapshot snap)
        {
            if (_liveCache != null && DateTime.Now - _liveAt < TimeSpan.FromMinutes(15)) CopyLive(_liveCache, snap);
            else _liveCache = null;
        }

        private static void CopyLive(ClaudeSnapshot from, ClaudeSnapshot to)
        {
            to.LiveAvailable = from.LiveAvailable;
            to.SevenDayUtil = from.SevenDayUtil; to.SevenDayReset = from.SevenDayReset;
        }

        private static void ReadWindow(JsonElement root, string name, out double util, out DateTime? reset)
        {
            util = -1; reset = null;
            if (!root.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return;
            if (w.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number) util = u.GetDouble();
            if (w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.String && DateTime.TryParse(r.GetString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t))
                reset = t.ToLocalTime();
        }

        private static string ReadOAuthToken()
        {
            try
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var path = Path.Combine(home, ".claude", ".credentials.json");
                if (!File.Exists(path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("claudeAiOauth", out var o) && o.TryGetProperty("accessToken", out var t))
                {
                    if (o.TryGetProperty("expiresAt", out var exp) && exp.ValueKind == JsonValueKind.Number &&
                        DateTimeOffset.FromUnixTimeMilliseconds(exp.GetInt64()) < DateTimeOffset.UtcNow) return null;
                    return t.GetString();
                }
            }
            catch { }
            return null;
        }

        public static string FormatTokens(double n)
        {
            if (n >= 1e9) return (n / 1e9).ToString("0.##") + "B";
            if (n >= 1e6) return (n / 1e6).ToString(n >= 1e7 ? "0.#" : "0.##") + "M";
            if (n >= 1e3) return (n / 1e3).ToString(n >= 1e4 ? "0" : "0.#") + "K";
            return ((long)n).ToString();
        }
    }
}
