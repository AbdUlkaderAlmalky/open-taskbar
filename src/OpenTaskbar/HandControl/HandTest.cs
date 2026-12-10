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
        [System.Runtime.InteropServices.DllImport("user32")] private static extern int GetSystemMetrics(int i);
        /// <summary>OpenTaskbar --handsim: scripted hand movements through the gesture engine (dry run).</summary>
        public static void Simulate(Application app)
        {
            var log = new StringBuilder("hand gesture simulation (pinch mode)\n");
            AppSettings.Current.HandClickMode = HandClickMode.Pinch;
            AppSettings.Current.HandRightClick = true;
            var mouse = new HandMouse { DryRun = true };
            double now = 0;
            mouse.Injected += e => log.AppendLine($"    → {now:0.00}s  {e}");
            // a right hand, palm to the camera: wrist at the bottom, fingers up (palm length ≈ 100 px)
            HandFrame Hand(double index, double middle, int thumbTo, double gap, double dy, bool fist = false)
            {
                var h = new HandFrame { Width = 640, Height = 480, Score = 0.9f };
                void P(int i, double x, double y) { h.X[i] = (float)x; h.Y[i] = (float)(y + dy); }
                P(0, 320, 420); P(5, 310, 320); P(9, 330, 318); P(13, 350, 322); P(17, 368, 332);
                P(6, 308, 270); P(10, 332, 268); P(14, 352, 274); P(18, 370, 292);
                if (fist) { index = 0.9; middle = 0.9; }
                P(8, 306, 420 - 150 * index); P(12, 334, 420 - 150 * middle);
                P(16, 354, fist ? 330 : 205); P(20, 372, fist ? 340 : 240);
                if (fist) { P(8, 312, 345); P(12, 332, 343); }   // fingertips folded into the palm
                if (thumbTo > 0) P(4, h.X[thumbTo] + gap * 100, h.Y[thumbTo] - dy);   // thumb tip next to that finger tip
                else P(4, 255, 330);
                return h;
            }
            void Run(string what, double seconds, double index, double middle, int thumbTo = 0, double gap = 1, double dyFrom = 0, double dyTo = 0, bool fist = false)
            {
                log.AppendLine($"{now:0.00}s {what}");
                int n = (int)Math.Round(seconds * 30);
                for (int i = 0; i < n; i++) { now += 1 / 30.0; mouse.Update(Hand(index, middle, thumbTo, gap, dyFrom + (dyTo - dyFrom) * i / Math.Max(1, n - 1), fist), now); }
            }
            Run("hand resting on the mouse (expect nothing)", 1.5, 1.12, 1.0);
            Run("index points: pointer takes over", 0.6, 1.45, 0.95);
            Run("middle finger moves about on its own (expect nothing)", 0.6, 1.45, 1.1);
            Run("open hand, middle dips (expect nothing)", 0.3, 1.45, 1.45); Run("", 0.2, 1.45, 1.05); Run("", 0.3, 1.45, 1.45);
            Run("quick pinch thumb + index (expect click)", 0.15, 1.3, 0.95, 8, 0.08); Run("release", 0.45, 1.45, 0.95);
            Run("pinch", 0.12, 1.3, 0.95, 8, 0.08); Run("release", 0.12, 1.45, 0.95);
            Run("pinch again (expect double click)", 0.12, 1.3, 0.95, 8, 0.08); Run("release", 0.5, 1.45, 0.95);
            Run("pinch and hold while moving (expect drag)", 0.9, 1.3, 0.95, 8, 0.08, 0, 40); Run("release (drop)", 0.5, 1.45, 0.95, 0, 1, 40, 40);
            Run("thumb + middle quick pinch (expect right click)", 0.15, 1.45, 1.1, 12, 0.08); Run("release", 0.5, 1.45, 0.95);
            Run("thumb + middle hold, hand moves up (expect scrolling up)", 1.0, 1.45, 1.1, 12, 0.08, 0, -60); Run("release (expect no right click)", 0.5, 1.45, 0.95, 0, 1, -60, -60);
            Run("whole hand closes, thumb near both fingers (expect nothing)", 0.3, 1.2, 1.18, 8, 0.12); Run("open", 0.4, 1.45, 0.95);
            Run("one quick fist (expect nothing)", 0.25, 0.9, 0.9, 0, 1, 0, 0, true); Run("open", 1.5, 1.45, 0.95);
            Run("two quick fists (expect center)", 0.25, 0.9, 0.9, 0, 1, 0, 0, true); Run("open", 0.3, 1.45, 0.95);
            Run("", 0.25, 0.9, 0.9, 0, 1, 0, 0, true); Run("open", 0.5, 1.45, 0.95);
            Run("fist held (expect pause)", 1.2, 0.9, 0.9, 0, 1, 0, 0, true);
            Run("pinch while paused (expect nothing)", 0.15, 1.0, 0.95, 8, 0.08); Run("release", 0.3, 1.0, 0.95);
            Run("index points again: resumes", 0.5, 1.45, 0.95);
            Run("quick pinch (expect click)", 0.15, 1.3, 0.95, 8, 0.08); Run("release", 0.4, 1.45, 0.95);
            Run("hand leaves", 0.1, 1.45, 0.95);
            mouse.Update(null, now);

            // precision: the same hand travel, slowly and quickly (precise mode)
            AppSettings.Current.HandPointerMode = HandPointerMode.Precise;
            double lastX = 0;
            mouse.Moved += (x, y, s, p) => lastX = x;
            double Travel(double viewFraction, double seconds)
            {
                var m2 = mouse; double start = double.NaN;
                int n = (int)Math.Round(seconds * 30);
                Run("point", 0.5, 1.45, 0.95);
                start = lastX;
                for (int i = 0; i < n; i++)
                {
                    now += 1 / 30.0;
                    var h = Hand(1.45, 0.95, 0, 1, 0);
                    double shift = -viewFraction * 640 * (i + 1) / n;   // camera is mirrored: moving left in the image = right on screen
                    for (int k = 0; k < 21; k++) h.X[k] += (float)shift;
                    mouse.Update(h, now);
                }
                for (int i = 0; i < 10; i++) { now += 1 / 30.0; var h = Hand(1.45, 0.95, 0, 1, 0); for (int k = 0; k < 21; k++) h.X[k] -= (float)(viewFraction * 640); mouse.Update(h, now); }
                double moved = lastX - start;
                mouse.Update(null, now);
                return moved;
            }
            double slow = Travel(0.02, 1.0), fast = Travel(0.02, 0.06);
            log.AppendLine($"precision: hand moves 2 % of the camera view → slowly: {slow:0} px, quickly: {fast:0} px");
            double big = Travel(0.25, 0.35);
            log.AppendLine($"           hand moves 25 % of the view quickly → {big:0} px");

            // tremor: a still hand with ±2 px of tracking noise for 3 s — how far does the pointer wander?
            {
                var rnd = new Random(7);
                double path = 0, px0 = double.NaN, py0 = double.NaN;
                Action<double, double, HandState, double> probe = (x, y, s, p) => { if (!double.IsNaN(px0)) path += Math.Abs(x - px0) + Math.Abs(y - py0); px0 = x; py0 = y; };
                Run("point", 0.6, 1.45, 0.95);
                mouse.Moved += probe;
                for (int i = 0; i < 90; i++)
                {
                    now += 1 / 30.0;
                    var h = Hand(1.45, 0.95, 0, 1, 0);
                    for (int k = 0; k < 21; k++) { h.X[k] += (float)(rnd.NextDouble() * 4 - 2); h.Y[k] += (float)(rnd.NextDouble() * 4 - 2); }
                    mouse.Update(h, now);
                }
                mouse.Moved -= probe;
                mouse.Update(null, now);
                log.AppendLine($"tremor: still hand with ±2 px camera noise for 3 s → pointer wandered {path:0} px in total");
            }

            // distance: the same physical movement from twice as far (hand half the size, moving half as many pixels)
            double Far(double viewFraction, double seconds)
            {
                Run("point", 0.5, 1.45, 0.95);
                double start = lastX;
                int n = (int)Math.Round(seconds * 30);
                HandFrame Small(double shift)
                {
                    var h = Hand(1.45, 0.95, 0, 1, 0);
                    for (int k = 0; k < 21; k++) { h.X[k] = (float)(320 + (h.X[k] - 320) * 0.5 + shift); h.Y[k] = (float)(300 + (h.Y[k] - 300) * 0.5); h.Z[k] *= 0.5f; }
                    return h;
                }
                for (int i = 0; i < n; i++) { now += 1 / 30.0; mouse.Update(Small(-viewFraction * 640 * (i + 1) / n), now); }
                for (int i = 0; i < 10; i++) { now += 1 / 30.0; mouse.Update(Small(-viewFraction * 640), now); }
                double moved = lastX - start;
                mouse.Update(null, now);
                return moved;
            }
            double near = Travel(0.06, 1.0), far = Far(0.03, 1.0);
            log.AppendLine($"distance: same arm movement near the camera → {near:0} px, twice as far → {far:0} px");

            // follows the hand: the hand's place in the view = the pointer's place on the screen
            AppSettings.Current.HandPointerMode = HandPointerMode.Direct;
            double lx = 0, ly = 0;
            mouse.Moved += (x, y, s, p) => { lx = x; ly = y; };
            string Where(double viewX, double viewY)   // where the palm centre is in the (mirrored) view, 0..1
            {
                for (int i = 0; i < 25; i++)
                {
                    now += 1 / 30.0;
                    var h = Hand(1.45, 0.95, 0, 1, 0);
                    double cx = (h.X[0] + h.X[5] + h.X[9] + h.X[13] + h.X[17]) / 5, cy = (h.Y[0] + h.Y[5] + h.Y[9] + h.Y[13] + h.Y[17]) / 5;
                    double dx = (1 - viewX) * 640 - cx, dy = viewY * 480 - cy;   // camera image is mirrored
                    for (int k = 0; k < 21; k++) { h.X[k] += (float)dx; h.Y[k] += (float)dy; }
                    mouse.Update(h, now);
                }
                return $"({lx:0}, {ly:0})";
            }
            var screen = $"{GetSystemMetrics(0)}x{GetSystemMetrics(1)}";
            log.AppendLine($"follows the hand (screen {screen}): centre of view → {Where(0.5, 0.45)}, top-right → {Where(0.88, 0.12)}, top-left → {Where(0.12, 0.12)}, bottom-right → {Where(0.88, 0.8)}");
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
                                       $"index ratio={h.Distance(8, 0) / Math.Max(1, h.Distance(6, 0)):0.00} pinch index={h.Distance3(4, 8) / Math.Max(1, h.Distance3(0, 9)):0.00} pinch middle={h.Distance3(4, 12) / Math.Max(1, h.Distance3(0, 9)):0.00}");
                }
            };
            var start = Stopwatch.StartNew();
            bool ok = await tracker.StartAsync();
            log.AppendLine($"start: {(ok ? "ok" : "FAILED " + failure)} in {start.ElapsedMilliseconds} ms, inference on {(HandTracker.OnGpu ? "GPU" : "CPU")}");
            if (ok) await Task.Delay(8000);
            double avg = tracker.AverageMs, fps = tracker.FrameRate, light = tracker.Brightness;
            tracker.Dispose();
            lock (gate)
            {
                log.AppendLine($"frames processed: {frames}  ({(frames > 1 ? 1000.0 / (sumGap / (frames - 1)) : 0):0.0} per second)");
                log.AppendLine($"frames with a hand: {hands}");
                log.AppendLine($"processing per frame: {avg:0.0} ms   camera: {fps:0} fps   brightness: {light:0}/255");
            }
            try { File.WriteAllText(Path.Combine(AppSettings.Folder, "handtest.log"), log.ToString()); } catch { }
            app.Shutdown();
        }
    }
}
