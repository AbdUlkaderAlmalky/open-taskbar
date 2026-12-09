using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace OpenTaskbar.HandControl
{
    /// <summary>One tracked hand: the 21 MediaPipe landmarks in camera-frame pixels.</summary>
    internal sealed class HandFrame
    {
        public readonly float[] X = new float[21], Y = new float[21], Z = new float[21];   // Z: depth, same scale as X/Y
        public int Width, Height;
        public float Score;
        public double Distance(int a, int b) => Math.Sqrt((X[a] - X[b]) * (X[a] - X[b]) + (Y[a] - Y[b]) * (Y[a] - Y[b]));
        /// <summary>3-D distance: doesn't shrink when the hand turns away from the camera.</summary>
        public double Distance3(int a, int b) => Math.Sqrt((X[a] - X[b]) * (X[a] - X[b]) + (Y[a] - Y[b]) * (Y[a] - Y[b]) + (Z[a] - Z[b]) * (Z[a] - Z[b]));
    }

    /// <summary>
    /// Webcam hand tracking with the MediaPipe two-stage pipeline, run by Windows ML (built into
    /// Windows): the palm detector finds a hand, then the landmark model follows it frame to frame
    /// from a rotated region of interest derived from the previous landmarks. Frames arrive on a
    /// worker thread; while one is being processed newer ones are dropped (always the latest frame).
    /// Models: OpenCV Zoo palm_detection_mediapipe / handpose_estimation_mediapipe (Apache-2.0).
    /// </summary>
    internal sealed class HandTracker : IDisposable
    {
        private const int PalmSize = 192, LandSize = 224;

        public event Action<HandFrame> Updated;   // null = no hand in view
        /// <summary>"denied", "nocamera", "camera" or "model".</summary>
        public event Action<string> Failed;

        private MediaCapture _capture;
        private MediaFrameReader _reader;
        private InferenceSession _palm, _land;
        private byte[] _palmModel, _landModel;
        private int _busy;
        private byte[] _frame;
        private int _w, _h;
        private bool _tracking;
        private float _cx, _cy, _size, _rot;   // region of interest (frame pixels, radians)
        private readonly float[] _palmIn = new float[PalmSize * PalmSize * 3];
        private readonly float[] _landIn = new float[LandSize * LandSize * 3];
        private static readonly (float x, float y)[] Anchors = MakeAnchors();
        private volatile bool _stopped;

        public async Task<bool> StartAsync()
        {
            // preparing the models (GPU compile) and opening the camera both take a moment: do them together
            var models = Task.Run(() =>
            {
                _palmModel = Resource("palm_detection_mediapipe_2023feb.onnx");
                _landModel = Resource("handpose_estimation_mediapipe_2023feb.onnx");
                // OPENTASKBAR_HAND_CPU=1 (diagnostics) forces the CPU path
                _palm = Session(_palmModel, gpu: Environment.GetEnvironmentVariable("OPENTASKBAR_HAND_CPU") == null);
                _land = Session(_landModel, gpu: OnGpu);
            });

            try
            {
                var groups = await MediaFrameSourceGroup.FindAllAsync();
                var group = groups.FirstOrDefault(g => g.SourceInfos.Any(s => s.SourceKind == MediaFrameSourceKind.Color));
                if (group == null) { Failed?.Invoke("nocamera"); return false; }
                _capture = new MediaCapture();
                try
                {
                    // exclusive control lets us pick a small, fast format…
                    await _capture.InitializeAsync(Settings(group, MediaCaptureSharingMode.ExclusiveControl));
                }
                catch (Exception)
                {
                    // …but if another app (Teams, Zoom) holds the camera, share its stream
                    _capture.Dispose();
                    _capture = new MediaCapture();
                    await _capture.InitializeAsync(Settings(group, MediaCaptureSharingMode.SharedReadOnly));
                }
                var source = _capture.FrameSources.Values
                    .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                    .OrderBy(s => s.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1).FirstOrDefault();
                if (source == null) { Failed?.Invoke("nocamera"); return false; }
                var fmt = source.SupportedFormats
                    .Where(f => f.VideoFormat != null && f.VideoFormat.Width >= 320 && f.VideoFormat.Width <= 1280)
                    .Where(f => f.VideoFormat.Width <= 960)
                    .OrderByDescending(f => Math.Min(60, f.FrameRate.Denominator == 0 ? 0 : (double)f.FrameRate.Numerator / f.FrameRate.Denominator))
                    .ThenBy(f => Math.Abs((int)f.VideoFormat.Width - 640))
                    .FirstOrDefault();
                if (fmt != null) { try { await source.SetFormatAsync(fmt); } catch { } }
                _reader = await _capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
                _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                try { await models; }
                catch (Exception ex) { App.Log(ex); Failed?.Invoke("model"); return false; }
                _reader.FrameArrived += OnFrame;
                if (await _reader.StartAsync() != MediaFrameReaderStartStatus.Success) { Failed?.Invoke("camera"); return false; }
                return true;
            }
            catch (UnauthorizedAccessException) { Failed?.Invoke("denied"); return false; }
            catch (Exception ex)
            {
                App.Log(ex);
                // E_ACCESSDENIED from the privacy settings surfaces as a COM error
                Failed?.Invoke((uint)ex.HResult == 0x80070005 ? "denied" : "camera");
                return false;
            }
        }

        private static MediaCaptureInitializationSettings Settings(MediaFrameSourceGroup g, MediaCaptureSharingMode mode) => new()
        {
            SourceGroup = g,
            SharingMode = mode,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            StreamingCaptureMode = StreamingCaptureMode.Video
        };

        /// <summary>
        /// ONNX Runtime ships with the app, so the models run the same on every Windows 10 / 11 build
        /// (the Windows ML built into older Windows 10 versions can't read them). On the GPU through
        /// DirectML when the graphics driver allows, otherwise on the CPU.
        /// </summary>
        private static InferenceSession Session(byte[] model, bool gpu)
        {
            if (gpu)
            {
                try
                {
                    var o = new SessionOptions
                    {
                        EnableMemoryPattern = false,
                        ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
                    };
                    o.AppendExecutionProvider_DML(0);
                    var s = new InferenceSession(model, o);
                    OnGpu = true;
                    return s;
                }
                catch (Exception ex) { App.Log(new Exception("Hand tracking: GPU inference unavailable, using the CPU", ex)); }
            }
            OnGpu = false;
            return new InferenceSession(model, new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
            });
        }

        public static bool OnGpu { get; private set; }

        /// <summary>Smoothed time to process one camera frame (ms), for diagnostics.</summary>
        public double AverageMs { get; private set; }
        /// <summary>Frames per second actually processed (cameras slow down in dim light).</summary>
        public double FrameRate { get; private set; }
        /// <summary>Average picture brightness 0..255 (a dim room makes tracking jittery).</summary>
        public double Brightness { get; private set; } = -1;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private double _lastFrameAt;
        private int _frameNo;

        private double MeasureBrightness()
        {
            long sum = 0; int n = 0;
            for (int i = 0; i + 2 < _frame.Length; i += 4 * 97) { sum += (_frame[i] * 29 + _frame[i + 1] * 150 + _frame[i + 2] * 77) >> 8; n++; }
            return n == 0 ? -1 : (double)sum / n;
        }

        /// <summary>The models ship inside the exe and load straight from memory (nothing written to disk).</summary>
        private static byte[] Resource(string file)
        {
            using var s = typeof(HandTracker).Assembly.GetManifestResourceStream("Models." + file) ?? throw new FileNotFoundException(file);
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        private void OnFrame(MediaFrameReader reader, MediaFrameArrivedEventArgs args)
        {
            if (_stopped || Interlocked.Exchange(ref _busy, 1) == 1) return;
            try
            {
                using var frame = reader.TryAcquireLatestFrame();
                var sb = frame?.VideoMediaFrame?.SoftwareBitmap;
                if (sb == null) return;
                var bgra = sb.BitmapPixelFormat == BitmapPixelFormat.Bgra8 ? sb : SoftwareBitmap.Convert(sb, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                int w = bgra.PixelWidth, h = bgra.PixelHeight;
                if (_frame == null || _frame.Length != w * h * 4) _frame = new byte[w * h * 4];
                bgra.CopyToBuffer(_frame.AsBuffer());
                if (!ReferenceEquals(bgra, sb)) bgra.Dispose();
                sb.Dispose();
                _w = w; _h = h;
                double now = _clock.Elapsed.TotalSeconds;
                if (_lastFrameAt > 0) { double fps = 1 / Math.Max(1e-3, now - _lastFrameAt); FrameRate = FrameRate <= 0 ? fps : FrameRate * 0.9 + fps * 0.1; }
                _lastFrameAt = now;
                if (++_frameNo % 15 == 0) Brightness = MeasureBrightness();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Process();
                double ms = sw.Elapsed.TotalMilliseconds;
                AverageMs = AverageMs <= 0 ? ms : AverageMs * 0.9 + ms * 0.1;
            }
            catch (Exception ex) { App.Log(ex); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        private void Process()
        {
            if (!_tracking && !DetectPalm()) { Updated?.Invoke(null); return; }
            var hand = Landmarks();
            if (hand == null) _tracking = false;
            Updated?.Invoke(hand);
        }

        // ------------------------------------------------------------------ stage 1: palm detection
        private bool DetectPalm()
        {
            float scale = (float)PalmSize / Math.Max(_w, _h);
            int nw = (int)Math.Round(_w * scale), nh = (int)Math.Round(_h * scale);
            int padX = (PalmSize - nw) / 2, padY = (PalmSize - nh) / 2;
            Array.Clear(_palmIn);
            for (int y = 0; y < nh; y++)
            {
                float fy = (y + 0.5f) / scale - 0.5f;
                for (int x = 0; x < nw; x++)
                {
                    float fx = (x + 0.5f) / scale - 0.5f;
                    Sample(fx, fy, out float r, out float g, out float b);
                    int o = ((y + padY) * PalmSize + x + padX) * 3;
                    _palmIn[o] = r; _palmIn[o + 1] = g; _palmIn[o + 2] = b;
                }
            }
            var outs = Run(palm: true, _palmIn, PalmSize);
            float[] reg = outs.a, scores = outs.b;
            int best = -1; float bestScore = float.MinValue;
            for (int i = 0; i < scores.Length; i++) if (scores[i] > bestScore) { bestScore = scores[i]; best = i; }
            if (best < 0 || Sigmoid(bestScore) < 0.55f) return false;

            var (ax, ay) = Anchors[best];
            int k = best * 18;
            (float x, float y) ToFrame(float nx, float ny) => ((nx * PalmSize - padX) / scale, (ny * PalmSize - padY) / scale);
            var center = ToFrame(reg[k] / PalmSize + ax, reg[k + 1] / PalmSize + ay);
            float bw = reg[k + 2] / scale, bh = reg[k + 3] / scale;
            var wrist = ToFrame(reg[k + 4] / PalmSize + ax, reg[k + 5] / PalmSize + ay);
            var middle = ToFrame(reg[k + 8] / PalmSize + ax, reg[k + 9] / PalmSize + ay);
            float rot = Normalize(MathF.PI / 2 - MathF.Atan2(-(middle.y - wrist.y), middle.x - wrist.x));
            // MediaPipe palm → hand region: shift half a box towards the fingers, grow ×2.6, square
            _cx = center.x + 0.5f * bh * MathF.Sin(rot);
            _cy = center.y - 0.5f * bh * MathF.Cos(rot);
            _size = Math.Max(bw, bh) * 2.6f;
            _rot = rot;
            _tracking = true;
            return true;
        }

        // ------------------------------------------------------------------ stage 2: hand landmarks
        private HandFrame Landmarks()
        {
            float cos = MathF.Cos(_rot), sin = MathF.Sin(_rot), s = _size;
            for (int v = 0; v < LandSize; v++)
            {
                float ly = ((v + 0.5f) / LandSize - 0.5f) * s;
                for (int u = 0; u < LandSize; u++)
                {
                    float lx = ((u + 0.5f) / LandSize - 0.5f) * s;
                    Sample(_cx + lx * cos - ly * sin, _cy + lx * sin + ly * cos, out float r, out float g, out float b);
                    int o = (v * LandSize + u) * 3;
                    _landIn[o] = r; _landIn[o + 1] = g; _landIn[o + 2] = b;
                }
            }
            var outs = Run(palm: false, _landIn, LandSize);
            float[] lm = outs.a;
            float presence = outs.b.Length > 0 ? outs.b[0] : 0;
            if (presence < 0 || presence > 1) presence = Sigmoid(presence);
            if (presence < 0.5f) return null;

            var hand = new HandFrame { Width = _w, Height = _h, Score = presence };
            for (int i = 0; i < 21; i++)
            {
                float lx = (lm[i * 3] / LandSize - 0.5f) * s, ly = (lm[i * 3 + 1] / LandSize - 0.5f) * s;
                hand.X[i] = _cx + lx * cos - ly * sin;
                hand.Y[i] = _cy + lx * sin + ly * cos;
                hand.Z[i] = lm[i * 3 + 2] / LandSize * s;
            }
            NextRegion(hand);
            return hand;
        }

        private static readonly int[] RoiPoints = { 0, 1, 2, 3, 5, 6, 9, 10, 13, 14, 17, 18 };

        /// <summary>MediaPipe "hand landmarks → rect": the region to crop in the next frame.</summary>
        private void NextRegion(HandFrame h)
        {
            float x0 = h.X[0], y0 = h.Y[0];
            float x1 = ((h.X[5] + h.X[13]) / 2 + h.X[9]) / 2, y1 = ((h.Y[5] + h.Y[13]) / 2 + h.Y[9]) / 2;
            float rot = Normalize(MathF.PI / 2 - MathF.Atan2(-(y1 - y0), x1 - x0));
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            foreach (int i in RoiPoints) { minX = Math.Min(minX, h.X[i]); maxX = Math.Max(maxX, h.X[i]); minY = Math.Min(minY, h.Y[i]); maxY = Math.Max(maxY, h.Y[i]); }
            float acx = (minX + maxX) / 2, acy = (minY + maxY) / 2;
            float rc = MathF.Cos(-rot), rs = MathF.Sin(-rot);
            float pminX = float.MaxValue, pmaxX = float.MinValue, pminY = float.MaxValue, pmaxY = float.MinValue;
            foreach (int i in RoiPoints)
            {
                float ox = h.X[i] - acx, oy = h.Y[i] - acy;
                float px = ox * rc - oy * rs, py = ox * rs + oy * rc;
                pminX = Math.Min(pminX, px); pmaxX = Math.Max(pmaxX, px); pminY = Math.Min(pminY, py); pmaxY = Math.Max(pmaxY, py);
            }
            float pcx = (pminX + pmaxX) / 2, pcy = (pminY + pmaxY) / 2;
            float cos = MathF.Cos(rot), sin = MathF.Sin(rot);
            float cx = pcx * cos - pcy * sin + acx, cy = pcx * sin + pcy * cos + acy;
            float w = pmaxX - pminX, hh = pmaxY - pminY;
            // scale ×2, shift 10 % towards the fingers, square
            _cx = cx + 0.1f * hh * sin;
            _cy = cy - 0.1f * hh * cos;
            _size = Math.Max(w, hh) * 2.0f;
            _rot = rot;
            // lost it (left the frame / collapsed): look for a palm again
            if (_size < 24 || _cx < -_w * 0.25f || _cx > _w * 1.25f || _cy < -_h * 0.25f || _cy > _h * 1.25f) _tracking = false;
        }

        // ------------------------------------------------------------------ helpers
        /// <summary>Bilinear RGB sample (0..1) of the BGRA frame; black outside.</summary>
        private void Sample(float x, float y, out float r, out float g, out float b)
        {
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
            if (x0 < 0 || y0 < 0 || x0 >= _w - 1 || y0 >= _h - 1) { r = g = b = 0; return; }
            float fx = x - x0, fy = y - y0;
            int i00 = (y0 * _w + x0) * 4, i10 = i00 + 4, i01 = i00 + _w * 4, i11 = i01 + 4;
            var f = _frame;
            float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            b = (f[i00] * w00 + f[i10] * w10 + f[i01] * w01 + f[i11] * w11) / 255f;
            g = (f[i00 + 1] * w00 + f[i10 + 1] * w10 + f[i01 + 1] * w01 + f[i11 + 1] * w11) / 255f;
            r = (f[i00 + 2] * w00 + f[i10 + 2] * w10 + f[i01 + 2] * w01 + f[i11 + 2] * w11) / 255f;
        }

        /// <summary>Runs one model; if the GPU fails mid-way (driver reset…) both models move to the CPU and carry on.</summary>
        private (float[] a, float[] b) Run(bool palm, float[] input, int size)
        {
            try { return Eval(palm ? _palm : _land, input, size); }
            catch (Exception ex) when (OnGpu)
            {
                App.Log(new Exception("Hand tracking: GPU inference failed, switching to the CPU", ex));
                var oldPalm = _palm; var oldLand = _land;
                _palm = Session(_palmModel, gpu: false);
                _land = Session(_landModel, gpu: false);
                try { oldPalm.Dispose(); oldLand.Dispose(); } catch { }
                return Eval(palm ? _palm : _land, input, size);
            }
        }

        private static (float[] a, float[] b) Eval(InferenceSession session, float[] input, int size)
        {
            var tensor = new DenseTensor<float>(input, new[] { 1, size, size, 3 });
            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), tensor) });
            float[] a = null, b = null;
            foreach (var r in results)
            {
                if (r.Name == "Identity") a = r.AsEnumerable<float>().ToArray();
                else if (r.Name == "Identity_1") b = r.AsEnumerable<float>().ToArray();
            }
            return (a ?? Array.Empty<float>(), b ?? Array.Empty<float>());
        }
        /// <summary>SSD anchors of the 192 px palm model: strides 8 (2 per cell) and 16 (6 per cell).</summary>
        private static (float x, float y)[] MakeAnchors()
        {
            var list = new System.Collections.Generic.List<(float, float)>(2016);
            foreach (var (stride, perCell) in new[] { (8, 2), (16, 6) })
            {
                int fm = PalmSize / stride;
                for (int y = 0; y < fm; y++)
                    for (int x = 0; x < fm; x++)
                        for (int a = 0; a < perCell; a++)
                            list.Add(((x + 0.5f) / fm, (y + 0.5f) / fm));
            }
            return list.ToArray();
        }

        private static float Sigmoid(float v) => 1f / (1f + MathF.Exp(-v));
        private static float Normalize(float a) => a - 2 * MathF.PI * MathF.Floor((a + MathF.PI) / (2 * MathF.PI));

        public void Dispose()
        {
            _stopped = true;
            try { if (_reader != null) { _reader.FrameArrived -= OnFrame; _ = _reader.StopAsync(); _reader.Dispose(); } } catch { }
            try { _capture?.Dispose(); } catch { }
            _reader = null; _capture = null;
            // let a frame that is still being processed finish before the models go away
            for (int i = 0; i < 50 && Volatile.Read(ref _busy) == 1; i++) Thread.Sleep(10);
            try { _palm?.Dispose(); _land?.Dispose(); } catch { }
            _palm = _land = null;
        }
    }
}
