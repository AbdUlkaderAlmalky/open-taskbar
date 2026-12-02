using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace OpenTaskbar.Services
{
    public sealed class MediaInfo
    {
        public bool HasSession;
        public bool IsPlaying;
        public string Title = "", Artist = "", Album = "", AppId = "";
        public BitmapImage Art;
        public TimeSpan Position, Duration;
        public DateTimeOffset PositionUpdated;
        public bool CanNext, CanPrev;

        public TimeSpan LivePosition
        {
            get
            {
                if (!IsPlaying || Duration <= TimeSpan.Zero) return Position;
                var p = Position + (DateTimeOffset.Now - PositionUpdated);
                return p > Duration ? Duration : p;
            }
        }
    }

    /// <summary>Now-playing information and transport control via the system media session (SMTC).</summary>
    public sealed class MediaService
    {
        public static MediaService Instance { get; } = new();
        public MediaInfo Current { get; private set; } = new();
        public event Action Updated;
        public event Action TrackChanged;

        private GlobalSystemMediaTransportControlsSessionManager _mgr;
        private GlobalSystemMediaTransportControlsSession _session;
        private Dispatcher _ui;
        private string _lastTrackKey;

        public async void Start()
        {
            _ui = Dispatcher.CurrentDispatcher;
            try
            {
                _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _mgr.CurrentSessionChanged += (s, e) => Attach();
                _mgr.SessionsChanged += (s, e) => Attach();
                Attach();
            }
            catch { }
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            t.Tick += (s, e) => _ = RefreshAsync(false);
            t.Start();
        }

        private void Attach()
        {
            try
            {
                var s = _mgr?.GetCurrentSession();
                if (!ReferenceEquals(s, _session))
                {
                    if (_session != null)
                    {
                        _session.MediaPropertiesChanged -= OnMedia;
                        _session.PlaybackInfoChanged -= OnPlayback;
                        _session.TimelinePropertiesChanged -= OnTimeline;
                    }
                    _session = s;
                    if (_session != null)
                    {
                        _session.MediaPropertiesChanged += OnMedia;
                        _session.PlaybackInfoChanged += OnPlayback;
                        _session.TimelinePropertiesChanged += OnTimeline;
                    }
                }
            }
            catch { }
            _ = RefreshAsync(true);
        }

        private void OnMedia(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = RefreshAsync(true);
        private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _ = RefreshAsync(false);
        private void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e) => _ = RefreshAsync(false);

        private Task<BitmapImage> _artTask;
        private string _artKey;

        private async Task RefreshAsync(bool props)
        {
            var info = new MediaInfo();
            try
            {
                var s = _session;
                if (s != null)
                {
                    info.HasSession = true;
                    info.AppId = s.SourceAppUserModelId ?? "";
                    var pb = s.GetPlaybackInfo();
                    info.IsPlaying = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    info.CanNext = pb?.Controls?.IsNextEnabled ?? false;
                    info.CanPrev = pb?.Controls?.IsPreviousEnabled ?? false;
                    var tl = s.GetTimelineProperties();
                    if (tl != null)
                    {
                        info.Position = tl.Position;
                        info.Duration = tl.EndTime - tl.StartTime;
                        info.PositionUpdated = tl.LastUpdatedTime;
                    }
                    var mp = await s.TryGetMediaPropertiesAsync();
                    if (mp != null)
                    {
                        info.Title = mp.Title ?? "";
                        info.Artist = mp.Artist ?? "";
                        info.Album = mp.AlbumTitle ?? "";
                        string key = info.Title + "|" + info.Artist;
                        // several refreshes can race on a track change: all of them await the same
                        // artwork load, so none publishes the new title with the previous cover
                        if (key != _artKey)
                        {
                            _artKey = key;
                            _artTask = mp.Thumbnail != null ? LoadThumbAsync(mp.Thumbnail) : Task.FromResult<BitmapImage>(null);
                        }
                        var artTask = _artTask;
                        info.Art = artTask != null ? await artTask : null;
                        if (key != _artKey) return;   // a newer track arrived meanwhile; its refresh will publish
                    }
                    if (string.IsNullOrWhiteSpace(info.Title)) info.HasSession = false;
                }
            }
            catch { }

            await _ui.InvokeAsync(() =>
            {
                Current = info;
                Updated?.Invoke();
                string tk = info.HasSession ? info.Title + "|" + info.Artist : null;
                // the banner fires on any refresh that first sees a new track (not only metadata events)
                if (tk != null && tk != _lastTrackKey) TrackChanged?.Invoke();
                _lastTrackKey = tk;
            });
        }

        private static async Task<BitmapImage> LoadThumbAsync(Windows.Storage.Streams.IRandomAccessStreamReference r)
        {
            try
            {
                using var ras = await r.OpenReadAsync();
                using var stream = ras.AsStreamForRead();
                var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 160;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        public async void PlayPause() { try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { } }
        public async void Next() { try { if (_session != null) await _session.TrySkipNextAsync(); } catch { } }
        public async void Previous() { try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { } }
    }
}
