using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Services
{
    public sealed class AppUsage
    {
        public string Name, Path;
        public double Cpu;          // 0..100 of whole machine
        public long Memory;         // bytes (private working set approx.)
        public int Count;
    }

    public sealed class SystemSnapshot
    {
        public double Cpu;              // 0..100
        public double Ram;              // 0..100
        public ulong RamUsed, RamTotal;
        public double NetDown, NetUp;   // bytes/s
        public int Battery = -1;        // percent, -1 = no battery
        public bool Charging, OnAc;
        public List<AppUsage> TopApps = new();
        public List<AppUsage> Watched = new();
        public double[] CpuHistory = new double[40];
    }

    /// <summary>Lightweight machine + per-app resource sampler.</summary>
    public sealed class SystemMonitor
    {
        public static SystemMonitor Instance { get; } = new();
        public SystemSnapshot Snapshot { get; private set; } = new();
        public event Action Updated;
        public event Action<bool> PowerChanged; // true when charger plugged

        /// <summary>When true, per-process sampling runs (only while the island panel is visible).</summary>
        public bool DetailedSampling { get; set; }

        private DispatcherTimer _timer;
        private ulong _lastIdle, _lastKernel, _lastUser;
        private readonly Dictionary<string, (long rx, long tx)> _netPrev = new();
        private DateTime _lastNetTime;
        private readonly Dictionary<int, TimeSpan> _lastProcTimes = new();
        private DateTime _lastProcSample;
        private readonly double[] _history = new double[40];
        private bool? _lastAc;
        private int _busy;

        public void Start()
        {
            Sample();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, AppSettings.Current.Monitor.RefreshSeconds)) };
            _timer.Tick += (s, e) => Sample();
            _timer.Start();
            // the refresh interval applies immediately when changed in settings
            AppSettings.Changed += () => _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, AppSettings.Current.Monitor.RefreshSeconds));
        }

        public void Sample()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            bool detailed = DetailedSampling;
            var watched = AppSettings.Current.Monitor.WatchedApps.ToList();
            var dispatcher = Dispatcher.CurrentDispatcher;
            Task.Run(() =>
            {
                try
                {
                    var s = new SystemSnapshot();
                    // CPU
                    if (Native.GetSystemTimes(out var idle, out var kernel, out var user))
                    {
                        ulong di = idle.Value - _lastIdle, dk = kernel.Value - _lastKernel, du = user.Value - _lastUser;
                        if (_lastKernel != 0 && dk + du > 0) s.Cpu = Math.Clamp(100.0 * (dk + du - di) / (dk + du), 0, 100);
                        _lastIdle = idle.Value; _lastKernel = kernel.Value; _lastUser = user.Value;
                    }
                    Array.Copy(_history, 1, _history, 0, _history.Length - 1);
                    _history[^1] = s.Cpu;
                    s.CpuHistory = (double[])_history.Clone();

                    // RAM
                    var mem = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
                    if (Native.GlobalMemoryStatusEx(ref mem))
                    {
                        s.RamTotal = mem.ullTotalPhys;
                        s.RamUsed = mem.ullTotalPhys - mem.ullAvailPhys;
                        s.Ram = mem.dwMemoryLoad;
                    }

                    // Network
                    // per-adapter deltas: an adapter that comes back up (Wi-Fi reconnect, VPN, resume) would
                    // otherwise add its whole lifetime byte count to one sample ("↓ 2 GB/s")
                    long drx = 0, dtx = 0;
                    var seenIds = new HashSet<string>();
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        try
                        {
                            var st = ni.GetIPStatistics();
                            seenIds.Add(ni.Id);
                            if (_netPrev.TryGetValue(ni.Id, out var prev))
                            {
                                drx += Math.Max(0, st.BytesReceived - prev.rx);
                                dtx += Math.Max(0, st.BytesSent - prev.tx);
                            }
                            _netPrev[ni.Id] = (st.BytesReceived, st.BytesSent);
                        }
                        catch { }
                    }
                    foreach (var gone in _netPrev.Keys.Where(k => !seenIds.Contains(k)).ToList()) _netPrev.Remove(gone);
                    var now = DateTime.UtcNow;
                    if (_lastNetTime != default)
                    {
                        double secs = Math.Max(0.2, (now - _lastNetTime).TotalSeconds);
                        s.NetDown = drx / secs;
                        s.NetUp = dtx / secs;
                    }
                    _lastNetTime = now;

                    // Battery
                    if (Native.GetSystemPowerStatus(out var ps))
                    {
                        s.OnAc = ps.ACLineStatus == 1;
                        bool hasBattery = ps.BatteryFlag != 128 && ps.BatteryFlag != 255 && ps.BatteryLifePercent <= 100;
                        s.Battery = hasBattery ? ps.BatteryLifePercent : -1;
                        // only what Windows reports (plugged in but held at a charge limit is not "charging")
                        s.Charging = hasBattery && (ps.BatteryFlag & 8) != 0;
                    }

                    if (detailed) SampleProcesses(s, watched, true);

                    dispatcher.BeginInvoke(() =>
                    {
                        var prevAc = _lastAc;
                        Snapshot = s;
                        Updated?.Invoke();
                        if (s.Battery >= 0)
                        {
                            if (prevAc.HasValue && prevAc.Value != s.OnAc) PowerChanged?.Invoke(s.OnAc);
                            _lastAc = s.OnAc;
                        }
                    });
                }
                catch { }
                finally { Interlocked.Exchange(ref _busy, 0); }
            });
        }

        private void SampleProcesses(SystemSnapshot s, List<string> watched, bool detailed)
        {
            var now = DateTime.UtcNow;
            double elapsed = _lastProcSample == default ? 0 : (now - _lastProcSample).TotalMilliseconds;
            // panel was closed for a while: the old baseline would average CPU over that whole time
            if (elapsed > Math.Max(1, AppSettings.Current.Monitor.RefreshSeconds) * 2500) { _lastProcTimes.Clear(); elapsed = 0; }
            _lastProcSample = now;
            int cores = Environment.ProcessorCount;
            var groups = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<int>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == 0 || p.Id == 4) continue;
                    string name = p.ProcessName;
                    if (!detailed && !watched.Any(w => string.Equals(w, name, StringComparison.OrdinalIgnoreCase))) continue;
                    TimeSpan t;
                    try { t = p.TotalProcessorTime; } catch { continue; }
                    seen.Add(p.Id);
                    double cpu = 0;
                    if (elapsed > 0 && _lastProcTimes.TryGetValue(p.Id, out var prev))
                        cpu = Math.Max(0, (t - prev).TotalMilliseconds / elapsed / cores * 100);
                    _lastProcTimes[p.Id] = t;
                    if (!groups.TryGetValue(name, out var g)) groups[name] = g = new AppUsage { Name = name };
                    g.Cpu += cpu;
                    try { g.Memory += p.WorkingSet64; } catch { }
                    g.Count++;
                }
                catch { }
                finally { p.Dispose(); }
            }
            foreach (var id in _lastProcTimes.Keys.Where(k => !seen.Contains(k)).ToList()) _lastProcTimes.Remove(id);
            if (detailed)
                s.TopApps = groups.Values.Where(g => !g.Name.Equals("Idle", StringComparison.OrdinalIgnoreCase))
                                         .OrderByDescending(g => g.Cpu * 4 + g.Memory / 50_000_000.0).Take(6).ToList();
            s.Watched = watched.Select(w => groups.TryGetValue(w, out var g) ? g : new AppUsage { Name = w }).ToList();
        }

        public static string FormatBytes(double b)
        {
            if (b >= 1L << 30) return (b / (1L << 30)).ToString("0.0") + " GB";
            if (b >= 1 << 20) return (b / (1 << 20)).ToString(b >= 100 << 20 ? "0" : "0.0") + " MB";
            if (b >= 1 << 10) return (b / (1 << 10)).ToString("0") + " KB";
            return ((long)b) + " B";
        }

        public static string FormatRate(double b) => FormatBytes(b) + "/s";
    }
}
