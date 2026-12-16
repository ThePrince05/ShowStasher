using Newtonsoft.Json.Linq;
using ShowStasher.Viewer.Helpers;
using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    /// <summary>Normalised playback status from MPC-HC's web interface.</summary>
    public sealed class MpcStatus
    {
        /// <summary>0 = stopped, 1 = paused, 2 = playing (MPC convention).</summary>
        public int? State { get; set; }
        public string? FilePath { get; set; }
        public double? PositionSeconds { get; set; }
        public double? DurationSeconds { get; set; }
    }

    /// <summary>
    /// Parses both MPC-HC web payloads: `/variables.json` (MPC-BE/HC forks) and
    /// `/variables.html` (classic MPC-HC JS vars). Field names/units vary between
    /// forks, so parsing is deliberately forgiving: state may be numeric or text,
    /// positions may be milliseconds, seconds, percent, or "h:mm:ss" strings.
    /// </summary>
    public static class MpcStatusParser
    {
        public static MpcStatus? ParseJson(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                var obj = JObject.Parse(body);
                // Some forks nest the payload under a "data" object.
                if (obj["data"] is JObject nested) obj = nested;
                var fields = new Dictionary<string, JToken>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in obj.Properties())
                    fields[prop.Name] = prop.Value;

                var status = new MpcStatus
                {
                    State = ParseState(Get(fields, "state", "status", "playstate", "playerstate")),
                    FilePath = FirstString(fields, "filepath", "file", "filename", "path", "displayname"),
                };

                // Numeric fields first (millisecond precision); clock strings are
                // rounded to seconds and kept as fallback for builds without them.
                status.DurationSeconds = FirstSeconds(fields, "duration", "durationstring", "length", "totallength");
                status.PositionSeconds = FirstSeconds(fields, "position", "positionstring", "pos", "currentposition");
                if (status.PositionSeconds == null && status.DurationSeconds.HasValue)
                {
                    double? percent = FirstDouble(fields, "percent", "percentage", "progress");
                    if (percent.HasValue)
                        status.PositionSeconds = status.DurationSeconds.Value * (percent.Value > 1 ? percent.Value / 100.0 : percent.Value);
                }
                return status.FilePath == null && status.State == null ? null : status;
            }
            catch { return null; }
        }

        public static MpcStatus? ParseHtml(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Current MPC-HC (2.8.x) format: <p id="filepath">...</p> elements,
            // no JS variables at all. Parse those first (JS-var builds below win
            // on key collisions, which don't occur in practice).
            foreach (Match m in Regex.Matches(body, @"<p\s+id=""([^""]+)""[^>]*>([^<]*)</p>", RegexOptions.IgnoreCase))
            {
                vars[m.Groups[1].Value] = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim());
            }

            foreach (Match m in Regex.Matches(body, @"var\s+(\w+)\s*=\s*(?:""([^""]*)""|([\d.\-]+))\s*;", RegexOptions.IgnoreCase))
            {
                string name = m.Groups[1].Value;
                string value = m.Groups[2].Success ? UnescapeJs(m.Groups[2].Value) : m.Groups[3].Value;
                vars[name] = value;
            }
            if (vars.Count == 0) return null;

            var status = new MpcStatus
            {
                State = ParseState(Get(vars, "state", "status")),
                FilePath = FirstString(vars, "filepath", "file", "filename", "path", "displayname"),
            };
            status.DurationSeconds = FirstSeconds(vars, "duration", "durationstring", "length");
            status.PositionSeconds = FirstSeconds(vars, "position", "positionstring", "pos");
            if (status.PositionSeconds == null && status.DurationSeconds.HasValue &&
                vars.TryGetValue("percent", out string? pctRaw) &&
                double.TryParse(pctRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out double pct))
            {
                status.PositionSeconds = status.DurationSeconds.Value * (pct > 1 ? pct / 100.0 : pct);
            }
            if (string.IsNullOrWhiteSpace(status.FilePath) &&
                vars.TryGetValue("filepatharg", out string? encoded) && !string.IsNullOrWhiteSpace(encoded))
            {
                // URL-encoded path variant some builds emit alongside filepath.
                try { status.FilePath = Uri.UnescapeDataString(encoded); } catch { }
            }
            if (string.IsNullOrWhiteSpace(status.FilePath))
            {
                // Fallback: some builds only embed the path in page text/markup.
                // (The <p id="filepath"> element above already matches this regex
                // too, but only reaches here if that element was absent.)
                var pathMatch = Regex.Match(body, @"[A-Za-z]:\\[^""<>\r\n]+\.(?:mkv|mp4|avi|mov|wmv|m4v|ts|mpg|mpeg|webm)", RegexOptions.IgnoreCase);
                if (pathMatch.Success)
                    status.FilePath = UnescapeJs(pathMatch.Value);
            }
            return status.FilePath == null && status.State == null ? null : status;
        }

        private static string UnescapeJs(string s) => s.Replace("\\\"", "\"").Replace("\\\\", "\\");

        private static JToken? Get(Dictionary<string, JToken> fields, params string[] names)
        {
            foreach (string n in names)
                if (fields.TryGetValue(n, out var v)) return v;
            return null;
        }

        private static string? Get(Dictionary<string, string> fields, params string[] names)
        {
            foreach (string n in names)
                if (fields.TryGetValue(n, out var v)) return v;
            return null;
        }

        private static string? FirstString(Dictionary<string, JToken> fields, params string[] names)
        {
            foreach (string n in names)
            {
                var v = Get(fields, n);
                string? s = v?.ToString();
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
            return null;
        }

        private static string? FirstString(Dictionary<string, string> fields, params string[] names) =>
            Get(fields, names);

        private static double? FirstDouble(Dictionary<string, JToken> fields, params string[] names)
        {
            foreach (string n in names)
            {
                var v = Get(fields, n);
                if (v == null) continue;
                try { return v.ToObject<double>(); } catch { }
                if (double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double d)) return d;
            }
            return null;
        }

        private static double? FirstSeconds(Dictionary<string, JToken> fields, params string[] names)
        {
            foreach (string n in names)
            {
                var v = Get(fields, n);
                if (v == null) continue;
                double? parsed = ParseSecondsValue(v.ToString());
                if (parsed.HasValue) return parsed;
            }
            return null;
        }

        private static double? FirstSeconds(Dictionary<string, string> fields, params string[] names)
        {
            foreach (string n in names)
            {
                if (!fields.TryGetValue(n, out string? raw)) continue;
                double? parsed = ParseSecondsValue(raw);
                if (parsed.HasValue) return parsed;
            }
            return null;
        }

        /// <summary>"1:23:45" clock strings, plain seconds, or millisecond counts (&gt;6h in seconds).</summary>
        public static double? ParseSecondsValue(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();
            if (TimeSpan.TryParse(raw, out TimeSpan ts) && raw.Contains(":"))
                return ts.TotalSeconds;
            if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out double d))
                return d > 21600 ? d / 1000.0 : d;
            return null;
        }

        public static int? ParseState(JToken? token) => ParseState(token?.ToString());
        public static int? ParseState(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();
            if (int.TryParse(raw, out int n)) return n;
            string lower = raw.ToLowerInvariant();
            if (lower.Contains("paus")) return 1;
            if (lower.Contains("play")) return 2;
            if (lower.Contains("stop")) return 0;
            return null;
        }
    }

    /// <summary>
    /// Talks to MPC-HC's localhost web interface (default http://127.0.0.1:13579).
    /// Enable in MPC-HC: Options → Player → "Web interface" (Listen on port 13579).
    /// All failure modes (app closed, interface disabled) simply return null.
    /// </summary>
    public sealed class MpcHcClient
    {
        public const string BaseUrl = "http://127.0.0.1:13579";
        private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(2) };
        private static readonly string[] Hosts = { "127.0.0.1", "localhost" };

        public async Task<MpcStatus?> GetStatusAsync(CancellationToken ct = default)
        {
            // Some builds bind IPv4 only, others answer on "localhost" (::1) -
            // try both spellings before declaring MPC unreachable.
            foreach (string host in Hosts)
            {
                string baseUrl = $"http://{host}:13579";
                var json = await TryGetAsync($"{baseUrl}/variables.json", ct);
                if (json != null)
                {
                    var parsed = MpcStatusParser.ParseJson(json);
                    if (parsed != null) return parsed;
                }
                var html = await TryGetAsync($"{baseUrl}/variables.html", ct);
                if (html != null)
                {
                    var parsed = MpcStatusParser.ParseHtml(html);
                    if (parsed != null) return parsed;
                }
            }
            return null;
        }

        private static async Task<string?> TryGetAsync(string url, CancellationToken ct)
        {
            try
            {
                using var response = await Client.GetAsync(url, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch { return null; }
        }
    }

    public sealed class PlaybackSession
    {
        public string FilePath { get; set; } = string.Empty;
        public string FolderPath { get; set; } = string.Empty;
        public LibraryTitle? Title { get; set; }
        public int? Season { get; set; }
        public int? Episode { get; set; }
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public double MaxPositionSeconds { get; set; }
        public double? DurationSeconds { get; set; }
    }

    /// <summary>
    /// Watches MPC-HC playback sessions and reports finished watches
    /// (≥85% watched, or ≤3 minutes remaining). Poll via <see cref="PollOnceAsync"/>.
    /// </summary>
    public sealed class PlaybackTrackerService
    {
        private static readonly Regex SeasonFolderRegex = new(@"Season\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] MpcProcessNames = { "mpc-hc64", "mpc-hc", "mpc-be64", "mpc-be", "mpchc" };
        private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
            { ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".ts", ".mpg", ".mpeg", ".webm" };

        private readonly MpcHcClient _mpc;
        private readonly Func<string, LibraryTitle?> _resolveByPath;
        private readonly Func<string, (LibraryTitle? Title, string? FilePath)> _resolveByFileName;
        private readonly Func<PlaybackSession, Task> _onFinished;
        private readonly Action<string, string> _log;
        private PlaybackSession? _session;

        // Window-title fallback (web interface unreachable): accumulate wall-clock
        // while the same MPC window title stays up, judge against TMDb runtime.
        private PlaybackSession? _windowSession;
        private DateTime? _windowLastPollUtc;
        private bool _windowFinishFired;

        public PlaybackTrackerService(MpcHcClient mpc, Func<string, LibraryTitle?> resolveByPath,
            Func<string, (LibraryTitle? Title, string? FilePath)> resolveByFileName,
            Func<PlaybackSession, Task> onFinished, Action<string, string> log)
        {
            _mpc = mpc;
            _resolveByPath = resolveByPath;
            _resolveByFileName = resolveByFileName;
            _onFinished = onFinished;
            _log = log;
        }

        public PlaybackSession? CurrentSession => _session ?? _windowSession;

        /// <summary>"web" when position comes from the web interface, "window" for title tracking, else null.</summary>
        public string? LastMode { get; private set; }

        public string? LastWindowFile { get; private set; }

        public static bool IsFinished(double watchedSeconds, double? durationSeconds) =>
            durationSeconds is > 0 &&
            (watchedSeconds >= durationSeconds.Value * 0.85 || durationSeconds.Value - watchedSeconds <= 180);

        /// <summary>
        /// Extracts the media file name from an MPC-HC/BE window title
        /// ("Movie.mkv - MPC-HC"), or null when no file is loaded.
        /// </summary>
        public static string? ParseWindowTitle(string? windowTitle)
        {
            if (string.IsNullOrWhiteSpace(windowTitle)) return null;
            string title = windowTitle.Trim();

            int dash = title.LastIndexOf(" - ", StringComparison.Ordinal);
            if (dash >= 0)
            {
                string suffix = title.Substring(dash + 3);
                if (suffix.StartsWith("MPC", StringComparison.OrdinalIgnoreCase) ||
                    suffix.StartsWith("Media Player Classic", StringComparison.OrdinalIgnoreCase))
                    title = title.Substring(0, dash).Trim();
            }

            // Strip leading decorations some builds add (e.g. "[Paused] file.mkv").
            title = Regex.Replace(title, @"^\[[^\]]+\]\s*", "").Trim();

            int dot = title.LastIndexOf('.');
            if (dot <= 0) return null;
            string ext = title.Substring(dot);
            return VideoExtensions.Contains(ext) ? title : null;
        }

        private static (string ProcessName, string FileName)? FindMpcWindowFile()
        {
            foreach (string name in MpcProcessNames)
            {
                System.Diagnostics.Process[] processes;
                try { processes = System.Diagnostics.Process.GetProcessesByName(name); }
                catch { continue; }
                foreach (var proc in processes)
                {
                    try
                    {
                        string? fileName = ParseWindowTitle(proc.MainWindowTitle);
                        if (fileName != null) return (name, fileName);
                    }
                    catch { /* process exited mid-enumeration */ }
                    finally { proc.Dispose(); }
                }
            }
            return null;
        }

        /// <summary>Polls once; returns the raw status (null when MPC-HC is unreachable).</summary>
        public async Task<MpcStatus?> PollOnceAsync(CancellationToken ct = default)
        {
            MpcStatus? status;
            try { status = await _mpc.GetStatusAsync(ct).ConfigureAwait(false); }
            catch { status = null; }

            if (status == null || string.IsNullOrWhiteSpace(status.FilePath) || status.State == 0)
            {
                await EndSessionAsync().ConfigureAwait(false);
                if (status == null)
                    await PollWindowFallbackAsync().ConfigureAwait(false);
                return status;
            }

            // Web interface answered: it is authoritative (real position), so any
            // window-title session is superseded without a finish evaluation.
            LastMode = "web";
            LastWindowFile = null;
            _windowSession = null;
            _windowLastPollUtc = null;
            _windowFinishFired = false;

            if (_session == null || !string.Equals(_session.FilePath, status.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                await EndSessionAsync().ConfigureAwait(false);
                _session = StartSession(status.FilePath);
                if (_session != null)
                    _log($"MPC-HC tracking: '{Path.GetFileName(_session.FilePath)}' (S{_session.Season}E{_session.Episode}).", "INFO");
            }

            if (_session != null)
            {
                if (status.PositionSeconds.HasValue)
                    _session.MaxPositionSeconds = Math.Max(_session.MaxPositionSeconds, status.PositionSeconds.Value);
                if (status.DurationSeconds.HasValue)
                    _session.DurationSeconds = status.DurationSeconds.Value;
            }
            return status;
        }

        /// <summary>
        /// Fallback when the web interface is unreachable: watch MPC-HC process
        /// window titles, accumulate wall-clock time per file, and judge against
        /// the TMDb runtime. Pauses inflate the estimate, hence the same 85%
        /// threshold as the (accurate) web path.
        /// </summary>
        private async Task PollWindowFallbackAsync()
        {
            var found = FindMpcWindowFile();
            if (found == null)
            {
                await EndWindowSessionAsync().ConfigureAwait(false);
                LastMode = null;
                LastWindowFile = null;
                return;
            }

            LastMode = "window";
            LastWindowFile = found.Value.FileName;
            var resolved = _resolveByFileName(found.Value.FileName);
            string key = resolved.FilePath ?? found.Value.FileName;

            if (_windowSession == null || !string.Equals(_windowSession.FilePath, key, StringComparison.OrdinalIgnoreCase))
            {
                // Upgrade-in-place case (filename-only session now resolved):
                // keep accumulated time instead of restarting the session.
                bool upgrade = _windowSession != null && _windowSession.Title == null &&
                               resolved.FilePath != null &&
                               string.Equals(Path.GetFileName(resolved.FilePath), found.Value.FileName, StringComparison.OrdinalIgnoreCase);
                if (upgrade)
                {
                    _windowSession!.FilePath = resolved.FilePath!;
                    _windowSession.Title = resolved.Title;
                    _windowSession.FolderPath = resolved.Title?.FolderPath ?? _windowSession.FolderPath;
                    _windowSession.DurationSeconds = RuntimeSeconds(resolved.Title);
                }
                else
                {
                    await EndWindowSessionAsync().ConfigureAwait(false);
                    var parsed = FilenameParser.Parse(key);
                    _windowSession = new PlaybackSession
                    {
                        FilePath = key,
                        FolderPath = resolved.Title?.FolderPath ?? Path.GetDirectoryName(key) ?? string.Empty,
                        Title = resolved.Title,
                        Season = parsed.Season,
                        Episode = parsed.Episode,
                        DurationSeconds = RuntimeSeconds(resolved.Title),
                    };
                    _windowFinishFired = false;
                    _log($"MPC-HC window tracking: '{found.Value.FileName}' (web interface unavailable).", "INFO");
                }
            }

            var now = DateTime.UtcNow;
            if (_windowSession != null && _windowLastPollUtc.HasValue)
            {
                double delta = (now - _windowLastPollUtc.Value).TotalSeconds;
                if (delta > 0 && delta < 60)
                    _windowSession.MaxPositionSeconds += delta;
            }
            _windowLastPollUtc = now;

            if (_windowSession != null && !_windowFinishFired &&
                _windowSession.DurationSeconds is > 0 &&
                _windowSession.MaxPositionSeconds >= _windowSession.DurationSeconds.Value)
            {
                _windowFinishFired = true;
                try { await _onFinished(_windowSession).ConfigureAwait(false); }
                catch (Exception ex) { _log($"Finished-watch handling failed: {ex.Message}", "ERROR"); }
            }
        }

        private static double? RuntimeSeconds(LibraryTitle? title) =>
            title?.RuntimeMinutes is > 0 ? title.RuntimeMinutes.Value * 60.0 : null;

        private async Task EndWindowSessionAsync()
        {
            var session = _windowSession;
            _windowSession = null;
            _windowLastPollUtc = null;
            if (session == null || _windowFinishFired) return;
            if (!IsFinished(session.MaxPositionSeconds, session.DurationSeconds))
                return;
            _windowFinishFired = false;
            try { await _onFinished(session).ConfigureAwait(false); }
            catch (Exception ex) { _log($"Finished-watch handling failed: {ex.Message}", "ERROR"); }
        }

        private PlaybackSession? StartSession(string filePath)
        {
            try
            {
                var title = _resolveByPath(filePath);
                var parsed = FilenameParser.Parse(filePath);
                int? season = parsed.Season, episode = parsed.Episode;

                string parent = Path.GetDirectoryName(filePath) ?? string.Empty;
                string folder = title?.FolderPath ?? parent;
                var seasonMatch = SeasonFolderRegex.Match(Path.GetFileName(parent));
                if (seasonMatch.Success && int.TryParse(seasonMatch.Groups[1].Value, out int folderSeason))
                {
                    season = folderSeason;
                    if (title == null)
                        folder = Path.GetDirectoryName(parent) ?? parent;
                }

                return new PlaybackSession
                {
                    FilePath = filePath,
                    FolderPath = folder,
                    Title = title,
                    Season = season,
                    Episode = episode,
                };
            }
            catch (Exception ex)
            {
                _log($"MPC-HC session start failed: {ex.Message}", "WARN");
                return null;
            }
        }

        private async Task EndSessionAsync()
        {
            var session = _session;
            _session = null;
            if (session == null) return;

            double duration = session.DurationSeconds ?? 0;
            double watched = session.MaxPositionSeconds;
            bool finished = IsFinished(watched, session.DurationSeconds);
            if (!finished)
            {
                _log($"MPC-HC session ended before finishing '{Path.GetFileName(session.FilePath)}' ({watched:0}s).", "INFO");
                return;
            }

            try { await _onFinished(session).ConfigureAwait(false); }
            catch (Exception ex) { _log($"Finished-watch handling failed: {ex.Message}", "ERROR"); }
        }
    }
}
