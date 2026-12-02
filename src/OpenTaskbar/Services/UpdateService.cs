using System;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using OpenTaskbar.Core;

namespace OpenTaskbar.Services
{
    /// <summary>
    /// Checks the project's GitHub releases for a newer version (shortly after start, then every few
    /// hours) and offers the download. Nothing is installed automatically: the user gets a banner in
    /// the island, a menu entry and a button in Settings › About that open the release on GitHub.
    /// </summary>
    public sealed class UpdateService
    {
        public static UpdateService Instance { get; } = new();

        public const string Repo = "AbdUlkaderAlmalky/open-taskbar";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases";

        private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

        public static Version Current { get; } = Trim(Assembly.GetExecutingAssembly().GetName().Version);

        public Version Latest { get; private set; }
        /// <summary>Release page on GitHub (notes + every asset).</summary>
        public string PageUrl { get; private set; } = ReleasesPage;
        /// <summary>Direct link to the installer asset, or the release page if there is none.</summary>
        public string DownloadUrl { get; private set; } = ReleasesPage;
        public bool Available => Latest != null && Latest > Current;
        public bool Checking { get; private set; }
        public bool Failed { get; private set; }
        public DateTime LastChecked { get; private set; }

        /// <summary>State changed (checking / result).</summary>
        public event Action Changed;
        /// <summary>A newer version was found by an automatic check (a reminder every few hours until updated).</summary>
        public event Action Found;

        private DispatcherTimer _timer;
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd($"OpenTaskbar/{Current}");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        public void Start()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstCheck };
            _timer.Tick += async (s, e) =>
            {
                _timer.Interval = Interval;
                if (AppSettings.Current.CheckForUpdates) await CheckAsync();
            };
            _timer.Start();
        }

        /// <summary>Asks GitHub for the latest release. Safe to call any time; overlapping calls are ignored.</summary>
        /// <param name="announce">Raise <see cref="Found"/> (the island banner); false for a check the user started in Settings.</param>
        public async Task CheckAsync(bool announce = true)
        {
            if (Checking) return;
            Checking = true; Failed = false;
            Changed?.Invoke();
            try
            {
                var json = await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var tag = root.GetProperty("tag_name").GetString() ?? "";
                if (!TryParse(tag, out var v)) throw new FormatException("unrecognised tag " + tag);
                Latest = v;
                PageUrl = SafeUrl(root.TryGetProperty("html_url", out var h) ? h.GetString() : null) ?? ReleasesPage;
                DownloadUrl = PageUrl;
                if (root.TryGetProperty("assets", out var assets))
                    foreach (var a in assets.EnumerateArray())
                    {
                        var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        DownloadUrl = SafeUrl(a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null) ?? PageUrl;
                        break;
                    }
                LastChecked = DateTime.Now;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException)
            {
                Failed = true;   // offline, rate-limited or no release yet: stay quiet and try again later
            }
            finally
            {
                Checking = false;
                Changed?.Invoke();
            }
            if (announce && Available) Found?.Invoke();
        }

        public void OpenDownload() => Open(DownloadUrl);
        public void OpenReleasePage() => Open(PageUrl);

        private static void Open(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        /// <summary>Only ever open links on github.com, whatever the API returns.</summary>
        private static string SafeUrl(string url) =>
            url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
            (u.Host == "github.com" || u.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)) ? url : null;

        public static bool TryParse(string tag, out Version v)
        {
            v = null;
            var s = tag.Trim().TrimStart('v', 'V');
            int dash = s.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) s = s[..dash];
            if (!s.Contains('.')) s += ".0";
            if (!Version.TryParse(s, out var parsed)) return false;
            v = Trim(parsed);
            return true;
        }

        /// <summary>Major.Minor.Build only, so 1.0.0 and 1.0.0.0 compare equal.</summary>
        private static Version Trim(Version v) => v == null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        public static string Format(Version v) => v == null ? "" : $"{v.Major}.{v.Minor}.{v.Build}";
    }
}
