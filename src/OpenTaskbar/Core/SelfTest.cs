using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace OpenTaskbar.Core
{
    /// <summary>
    /// Diagnostics (OpenTaskbar --selftest): applies every setting live — each toggle on/off, every
    /// option of each choice, slider extremes — exactly as the settings window does, records any error
    /// raised while the app reacts, restores each value right away, and writes selftest.log.
    /// </summary>
    public static class SelfTest
    {
        private static readonly HashSet<string> Skip = new()
        {
            "FirstRun", "HandVersion", "ImportedPins", "AddedDownloadsStack", "Pinned", "Shelf", "WatchedApps", "DataFolder"
        };

        // slider ranges, as offered by the settings window
        private static readonly Dictionary<string, (double min, double max)> Ranges = new()
        {
            ["AnimationSpeed"] = (0.5, 2), ["Dock.IconSize"] = (28, 80), ["Dock.MagnifyScale"] = (1.1, 2.2),
            ["Dock.Spacing"] = (0, 22), ["Dock.Padding"] = (4, 20), ["Dock.BottomMargin"] = (0, 40), ["Dock.CornerRadius"] = (0, 40),
            ["Island.TopOffset"] = (0, 40), ["Island.CompactWidth"] = (120, 340), ["Island.CompactHeight"] = (26, 46),
            ["Island.ExpandedWidth"] = (460, 760), ["Island.ClaudeAlertPercent"] = (50, 100), ["MenuBar.Height"] = (26, 44),
            ["Monitor.RefreshSeconds"] = (1, 10), ["Claude.WeeklyResetHour"] = (0, 23),
            ["TintOpacity"] = (0, 0.9), ["HandSensitivity"] = (0.5, 1.5), ["HandSpeed"] = (0.3, 2.5), ["Gloss"] = (0, 0.5), ["Border"] = (0, 1), ["Shadow"] = (0, 0.8)
        };

        public static async Task Run()
        {
            var log = new StringBuilder($"OpenTaskbar self-test {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n\n");
            string errorLog = Path.Combine(AppSettings.Folder, "error.log");
            long ErrSize() => File.Exists(errorLog) ? new FileInfo(errorLog).Length : 0;
            var original = AppSettings.Snapshot();
            int passed = 0, failed = 0;

            foreach (var (path, owner, prop) in Walk(AppSettings.Current, ""))
            {
                var initial = prop.GetValue(owner);
                foreach (var value in Values(path, prop))
                {
                    if (Equals(value, initial)) continue;
                    long before = ErrSize();
                    string error = null;
                    try
                    {
                        prop.SetValue(owner, value);
                        AppSettings.Commit();
                        await Task.Delay(260);                     // let windows react / animate
                        prop.SetValue(owner, initial);
                        AppSettings.Commit();
                        await Task.Delay(140);
                    }
                    catch (Exception ex) { error = ex.GetBaseException().Message; prop.SetValue(owner, initial); }
                    if (error == null && ErrSize() > before) error = "error logged while applying (see error.log)";
                    if (error == null) passed++;
                    else { failed++; log.AppendLine($"FAIL  {path} = {value}: {error}"); }
                }
            }

            AppSettings.Restore(original);
            AppSettings.Commit();
            AppSettings.SaveNow();

            // file shelf: an added file must survive a save, and removing it must persist too
            string tmp = Path.Combine(Path.GetTempPath(), "opentaskbar-shelf-test.txt");
            try
            {
                File.WriteAllText(tmp, "shelf test");
                AppSettings.Current.Shelf.Add(tmp);
                AppSettings.SaveNow();
                bool saved = ShelfOnDisk().Contains(tmp, StringComparer.OrdinalIgnoreCase);
                AppSettings.Current.Shelf.RemoveAll(p => string.Equals(p, tmp, StringComparison.OrdinalIgnoreCase));
                AppSettings.SaveNow();
                bool removed = !ShelfOnDisk().Contains(tmp, StringComparer.OrdinalIgnoreCase);
                if (saved && removed) { passed++; log.AppendLine("OK    Shelf persistence (add, save, remove)"); }
                else { failed++; log.AppendLine($"FAIL  Shelf persistence: saved={saved} removed={removed}"); }
            }
            catch (Exception ex) { failed++; log.AppendLine($"FAIL  Shelf persistence: {ex.GetBaseException().Message}"); }
            finally { try { File.Delete(tmp); } catch { } }

            log.AppendLine($"\n{passed} changes applied without errors, {failed} failed.");
            File.WriteAllText(Path.Combine(AppSettings.Folder, "selftest.log"), log.ToString());
        }

        private static List<string> ShelfOnDisk()
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppSettings.Folder, "settings.json")));
            return doc.RootElement.TryGetProperty("Shelf", out var s) ? s.EnumerateArray().Select(x => x.GetString()).ToList() : new();
        }

        private static IEnumerable<(string path, object owner, PropertyInfo prop)> Walk(object o, string prefix)
        {
            foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanWrite || Skip.Contains(p.Name)) continue;
                string path = prefix + p.Name;
                var t = p.PropertyType;
                if (t == typeof(bool) || t.IsEnum || t == typeof(double) || t == typeof(int) || t == typeof(string))
                    yield return (path, o, p);
                else if (t.IsClass && t.Namespace == typeof(AppSettings).Namespace && p.GetValue(o) is object child)
                    foreach (var x in Walk(child, path + ".")) yield return x;
            }
        }

        private static IEnumerable<object> Values(string path, PropertyInfo p)
        {
            var t = p.PropertyType;
            if (t == typeof(bool)) return new object[] { true, false };
            if (t.IsEnum) return Enum.GetValues(t).Cast<object>();
            var range = Ranges.FirstOrDefault(r => path == r.Key || path.EndsWith("." + r.Key) || path.EndsWith(r.Key)).Value;
            if (t == typeof(double) && range != default) return new object[] { range.min, range.max };
            if (t == typeof(int) && range != default) return new object[] { (int)range.min, (int)range.max };
            if (t == typeof(string) && p.Name == "Language") return new object[] { "ar", "en" };
            if (t == typeof(string) && p.Name == "Accent") return new object[] { "#FF375F", "#30D158" };
            if (t == typeof(string) && p.Name == "Tint") return new object[] { "#F2F2F7", "#000000" };
            return Array.Empty<object>();
        }
    }
}
