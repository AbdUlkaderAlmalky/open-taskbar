using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using OpenTaskbar.Core;

namespace OpenTaskbar.HandControl
{
    /// <summary>
    /// OpenTaskbar --handtest: runs the camera + hand models for 8 seconds and writes handtest.log
    /// (frame rate, time per frame, hands seen, finger ratios). Doesn't move the mouse or keep images.
    /// </summary>
    internal static class HandTest
    {
        /// <summary>OpenTaskbar --handsim: scripted finger movements through the gesture engine (dry run).</summary>
        public static void Simulate(Application app)
        {
            var log = new StringBuilder("hand gesture simulation\n");
            var mouse = new HandMouse { DryRun = true };
            double now = 0;
            mouse.Injected += e => log.AppendLine($"  {now:0.00}s  {e}");
            HandFrame Hand(double index, double middle)
            {
                var h = new HandFrame { Width = 640, Height = 480, Score = 0.9f };
                void P(int i, double x, double y) { h.X[i] = (float)x; h.Y[i] = (float)y; }
                P(0, 320, 420); P(5, 310, 320); P(9, 330, 318); P(13, 350, 322);
                P(6, 308, 270); P(10, 332, 268);                     // middle joints 150 px from the wrist
                P(8, 306, 420 - 150 * index); P(12, 334, 420 - 150 * middle);
                return h;
            }
            void Run(string what, double seconds, double index, double middle)
            {
                log.AppendLine($"{now:0.00}s {what} (index {index:0.00}, middle {middle:0.00})");
                for (double t = 0; t < seconds; t += 1 / 30.0) { now += 1 / 30.0; mouse.Update(Hand(index, middle), now); }
            }
            Run("hand resting on the mouse", 1.5, 1.12, 1.0);
            Run("index points (pointer takes over)", 0.6, 1.45, 0.95);
            Run("quick dip", 0.15, 1.08, 0.95);
            Run("back up", 0.4, 1.45, 0.95);
            Run("dip", 0.12, 1.08, 0.95); Run("up", 0.12, 1.45, 0.95);
            Run("dip again (double click)", 0.12, 1.08, 0.95); Run("up", 0.5, 1.45, 0.95);
            Run("dip and hold (drag)", 0.9, 1.08, 0.95);
            Run("lift (drop)", 0.5, 1.45, 0.95);
            Run("middle raised too", 0.5, 1.45, 1.45);
            Run("middle dips", 0.15, 1.45, 1.08);
            Run("middle back up (right click)", 0.4, 1.45, 1.45);
            Run("hand leaves", 0.1, 1.45, 1.45);
            mouse.Update(null, now);
            try { File.WriteAllText(Path.Combine(AppSettings.Folder, "handsim.log"), log.ToString()); } catch { }
            app.Shutdown();
        }

        public static async Task RunAsync(Application app)
        {
            var log = new StringBuilder($"OpenTaskbar hand test {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
            var tracker = new HandTracker();
            string failure = null;
            tracker.Failed += r => failure = r;
            int frames = 0, hands = 0;
            double last = -1, sumGap = 0;
            var clock = Stopwatch.StartNew();
            var gate = new object();
            tracker.Updated += h =>
            {
                lock (gate)
                {
                    double t = clock.Elapsed.TotalMilliseconds;
                    if (last >= 0) sumGap += t - last;
                    last = t;
                    frames++;
                    if (h == null) return;
                    hands++;
                    if (hands % 15 == 1)
                        log.AppendLine($"  hand {h.Score:0.00}  wrist=({h.X[0]:0},{h.Y[0]:0}) index tip=({h.X[8]:0},{h.Y[8]:0})  " +
                                       $"index ratio={h.Distance(8, 0) / Math.Max(1, h.Distance(6, 0)):0.00} middle ratio={h.Distance(12, 0) / Math.Max(1, h.Distance(10, 0)):0.00}");
                }
            };
            var start = Stopwatch.StartNew();
            bool ok = await tracker.StartAsync();
            log.AppendLine($"start: {(ok ? "ok" : "FAILED " + failure)} in {start.ElapsedMilliseconds} ms");
            if (ok) await Task.Delay(8000);
            tracker.Dispose();
            lock (gate)
            {
                log.AppendLine($"frames processed: {frames}  ({(frames > 1 ? 1000.0 / (sumGap / (frames - 1)) : 0):0.0} per second)");
                log.AppendLine($"frames with a hand: {hands}");
            }
            try { File.WriteAllText(Path.Combine(AppSettings.Folder, "handtest.log"), log.ToString()); } catch { }
            app.Shutdown();
        }
    }
}
