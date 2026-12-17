using ShowStasher.Viewer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Downloads poster/backdrop/profile images once into
    /// %APPDATA%\ShowStasher\images and hands out decoded BitmapImages from disk.
    /// Downloads are concurrency-limited (8 at a time) on a dedicated HTTP client
    /// with no API throttle (image CDN != TMDb API) and de-duplicated by file existence.
    ///
    /// Offline contract: a physically cached file is served with NO network at
    /// all - for matched titles the file name is derived from the TMDb id alone,
    /// so even a title whose metadata URLs could not be loaded (e.g. detail
    /// cache expired) still shows its poster/backdrop offline. Prefetch methods
    /// exist so the loading screen can make sure the files are actually there
    /// before the library is shown; with allowNetwork=false a prefetch never
    /// touches the network (missing files are simply counted as not cached).
    ///
    /// Failure contract: poster getters return null on download failure (caller
    /// shows the shared placeholder WITHOUT marking the title's poster as loaded,
    /// so it retries later); a cached file that fails to decode is deleted and
    /// re-downloaded once.
    /// </summary>
    public class PosterCacheService
    {
        public static readonly string ImagesFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ShowStasher", "images");

        private const string PlaceholderPackUri = "pack://application:,,,/ShowStasher.Viewer;component/Assets/Images/placeholder.png";

        // One shared frozen placeholder for every title: decoding a fresh copy per
        // title retained hundreds of full-size bitmaps (~memory pressure/crashes).
        private static readonly Lazy<ImageSource?> SharedPlaceholder = new(CreatePlaceholder);

        private const int CircuitFailureThreshold = 6;
        private static readonly TimeSpan CircuitCooldown = TimeSpan.FromSeconds(20);

        private readonly ApiHttpClient _api;
        private readonly Action<string, string> _log;
        private readonly string _imagesFolder;
        private readonly Func<bool> _isOnline;
        private readonly SemaphoreSlim _gate = new(8, 8);
        private int _consecutiveFailures;
        private long _circuitOpenedTicks;

        /// <summary>
        /// While the image CDN is unreachable (offline), every uncached card
        /// would otherwise wait out the HTTP retry/timeout chain. Open the
        /// circuit after a handful of failures so missing files fail fast and
        /// cached files keep being served; after a short cooldown one probe is
        /// allowed through again.
        /// </summary>
        private bool IsCircuitOpen
        {
            get
            {
                if (Volatile.Read(ref _consecutiveFailures) < CircuitFailureThreshold) return false;
                long opened = Interlocked.Read(ref _circuitOpenedTicks);
                if (opened != 0 && DateTime.UtcNow.Ticks - opened > CircuitCooldown.Ticks)
                {
                    Interlocked.Exchange(ref _consecutiveFailures, 0);
                    Interlocked.Exchange(ref _circuitOpenedTicks, 0);
                    return false;
                }
                return true;
            }
        }

        private void NoteDownloadSuccess() => Volatile.Write(ref _consecutiveFailures, 0);

        private void NoteDownloadFailure()
        {
            int failures = Interlocked.Increment(ref _consecutiveFailures);
            if (failures >= CircuitFailureThreshold)
                Interlocked.Exchange(ref _circuitOpenedTicks, DateTime.UtcNow.Ticks);
        }

        public PosterCacheService(ApiHttpClient api, Action<string, string> log, string? imagesFolder = null, Func<bool>? isOnline = null)
        {
            _api = api;
            _log = log;
            _imagesFolder = string.IsNullOrWhiteSpace(imagesFolder) ? ImagesFolder : imagesFolder;
            _isOnline = isOnline ?? (() => NetworkState.IsOnline);
            Directory.CreateDirectory(_imagesFolder);
        }

        public ImageSource? PlaceholderImage => SharedPlaceholder.Value;

        private static ImageSource? CreatePlaceholder()
        {
            try
            {
                var bmp = new BitmapImage(new Uri(PlaceholderPackUri));
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        // Matched titles are named by TMDb identity (stable + offline-usable).
        // Unmatched titles fall back to the folder IdentityKey, which includes
        // year/format - unlike the bare LookupKey it cannot collide between two
        // same-name folders.
        private static string SafeName(LibraryTitle title) =>
            title.TmdbId.HasValue
                ? $"{title.TmdbMediaType}_{title.TmdbId.Value}"
                : $"key_{Sanitize(title.IdentityKey)}";

        public string LocalPathForPoster(LibraryTitle title) =>
            Path.Combine(_imagesFolder, $"poster_{SafeName(title)}.jpg");

        public string LocalPathForBackdrop(LibraryTitle title) =>
            Path.Combine(_imagesFolder, $"backdrop_{SafeName(title)}.jpg");

        public string LocalPathForProfile(CastMember cast) =>
            Path.Combine(_imagesFolder, $"person_{cast.TmdbPersonId}.jpg");

        /// <summary>
        /// Pre-upgrade cache file name for an UNMATCHED title (was keyed by the
        /// bare LookupKey before format/year discrimination existed). Served
        /// read-only so existing offline artwork survives the upgrade.
        /// </summary>
        private string? LegacyUnmatchedPath(LibraryTitle title, string prefix)
        {
            if (title.TmdbId.HasValue || string.IsNullOrWhiteSpace(title.LookupKey)) return null;
            return Path.Combine(_imagesFolder, $"{prefix}_key_{Sanitize(title.LookupKey)}.jpg");
        }

        public bool HasPosterFile(LibraryTitle title)
        {
            if (FileExists(LocalPathForPoster(title))) return true;
            string? legacy = LegacyUnmatchedPath(title, "poster");
            return legacy != null && FileExists(legacy);
        }

        public bool HasBackdropFile(LibraryTitle title)
        {
            if (FileExists(LocalPathForBackdrop(title))) return true;
            string? legacy = LegacyUnmatchedPath(title, "backdrop");
            return legacy != null && FileExists(legacy);
        }

        private static bool FileExists(string path)
        {
            try { return File.Exists(path) && new FileInfo(path).Length > 0; }
            catch { return false; }
        }

        public async Task<ImageSource?> GetPosterImageAsync(LibraryTitle title, int decodeWidth = 320)
        {
            if (title == null) return PlaceholderImage;
            string local = LocalPathForPoster(title);

            // Physical cache first: serves offline and needs no URL at all.
            if (FileExists(local))
            {
                var cached = LoadBitmap(local, decodeWidth);
                if (cached != null) return cached;
                await HealCorruptFileAsync(title.PosterUrl, local);
                if (string.IsNullOrWhiteSpace(title.PosterUrl)) return null;
            }
            else
            {
                string? legacy = LegacyUnmatchedPath(title, "poster");
                if (legacy != null && FileExists(legacy))
                {
                    var legacyImage = LoadBitmap(legacy, decodeWidth);
                    if (legacyImage != null) return legacyImage;
                }
                if (string.IsNullOrWhiteSpace(title.PosterUrl)) return PlaceholderImage;
            }

            string? ok = await EnsureDownloadedAsync(title.PosterUrl, local);
            return ok == null ? null : LoadBitmap(ok, decodeWidth);
        }

        /// <summary>Local cache file for a bare TMDb candidate poster (same naming as owned titles).</summary>
        public string LocalPathForCandidatePoster(TmdbCandidate candidate) =>
            Path.Combine(_imagesFolder, $"poster_{candidate.MediaType}_{candidate.Id}.jpg");

        /// <summary>Local cache file for a bare TMDb candidate backdrop (same naming as owned titles).</summary>
        public string LocalPathForCandidateBackdrop(TmdbCandidate candidate) =>
            Path.Combine(_imagesFolder, $"backdrop_{candidate.MediaType}_{candidate.Id}.jpg");

        /// <summary>Poster for a bare TMDb candidate (trending-not-owned rail / What's Hot). Shares the file naming with library posters.</summary>
        public async Task<ImageSource?> GetCandidatePosterImageAsync(TmdbCandidate candidate, int decodeWidth = 320)
        {
            if (candidate == null) return PlaceholderImage;
            string local = LocalPathForCandidatePoster(candidate);
            if (FileExists(local))
            {
                var cached = LoadBitmap(local, decodeWidth);
                if (cached != null) return cached;
                await HealCorruptFileAsync(candidate.PosterUrl, local);
            }
            if (string.IsNullOrWhiteSpace(candidate.PosterUrl)) return PlaceholderImage;
            string? ok = await EnsureDownloadedAsync(candidate.PosterUrl, local);
            if (ok == null) return PlaceholderImage;
            return LoadBitmap(ok, decodeWidth) ?? PlaceholderImage;
        }

        /// <summary>Backdrop for a bare TMDb candidate (What's Hot hero). Null when unavailable.</summary>
        public async Task<ImageSource?> GetCandidateBackdropImageAsync(TmdbCandidate candidate, int decodeWidth = 1280)
        {
            if (candidate == null) return null;
            string local = LocalPathForCandidateBackdrop(candidate);
            if (FileExists(local))
            {
                var cached = LoadBitmap(local, decodeWidth);
                if (cached != null) return cached;
                await HealCorruptFileAsync(candidate.BackdropUrl, local);
                if (string.IsNullOrWhiteSpace(candidate.BackdropUrl)) return null;
            }
            else if (string.IsNullOrWhiteSpace(candidate.BackdropUrl)) return null;
            string? ok = await EnsureDownloadedAsync(candidate.BackdropUrl, local);
            return ok == null ? null : LoadBitmap(ok, decodeWidth);
        }

        public async Task<ImageSource?> GetBackdropImageAsync(LibraryTitle title, int decodeWidth = 780)
        {
            if (title == null) return null;
            string local = LocalPathForBackdrop(title);
            if (FileExists(local))
            {
                var cached = LoadBitmap(local, decodeWidth);
                if (cached != null) return cached;
                await HealCorruptFileAsync(title.BackdropUrl, local);
                if (string.IsNullOrWhiteSpace(title.BackdropUrl)) return null;
            }
            else
            {
                string? legacy = LegacyUnmatchedPath(title, "backdrop");
                if (legacy != null && FileExists(legacy))
                {
                    var legacyImage = LoadBitmap(legacy, decodeWidth);
                    if (legacyImage != null) return legacyImage;
                }
                if (string.IsNullOrWhiteSpace(title.BackdropUrl)) return null;
            }

            string? ok = await EnsureDownloadedAsync(title.BackdropUrl, local);
            return ok == null ? null : LoadBitmap(ok, decodeWidth);
        }

        public async Task<ImageSource?> GetProfileImageAsync(CastMember cast, int decodeWidth = 92)
        {
            if (cast == null) return null;
            string local = LocalPathForProfile(cast);
            if (FileExists(local))
            {
                var cached = LoadBitmap(local, decodeWidth);
                if (cached != null) return cached;
                await HealCorruptFileAsync(cast.ProfileUrl, local);
                if (string.IsNullOrWhiteSpace(cast.ProfileUrl)) return null;
            }
            else if (string.IsNullOrWhiteSpace(cast.ProfileUrl)) return null;

            string? ok = await EnsureDownloadedAsync(cast.ProfileUrl, local);
            return ok == null ? null : LoadBitmap(ok, decodeWidth);
        }

        /// <summary>Drops a cached file that would not decode so the next download is fresh.</summary>
        private static Task HealCorruptFileAsync(string? url, string localPath)
        {
            try { if (File.Exists(localPath)) File.Delete(localPath); } catch { }
            return Task.CompletedTask;
        }

        // ---------------- Prefetch (loading-screen cache warming) ----------------

        /// <summary>Downloads (but does not decode) the poster's file if missing. True when the file is on disk afterwards.</summary>
        public async Task<bool> PrefetchPosterAsync(LibraryTitle title, bool allowNetwork = true)
        {
            if (title == null) return false;
            string local = LocalPathForPoster(title);
            if (FileExists(local)) return true;
            if (!allowNetwork || string.IsNullOrWhiteSpace(title.PosterUrl)) return false;
            return await EnsureDownloadedAsync(title.PosterUrl, local) != null;
        }

        /// <summary>Downloads (but does not decode) the backdrop's file if missing. True when the file is on disk afterwards.</summary>
        public async Task<bool> PrefetchBackdropAsync(LibraryTitle title, bool allowNetwork = true)
        {
            if (title == null) return false;
            string local = LocalPathForBackdrop(title);
            if (FileExists(local)) return true;
            if (!allowNetwork || string.IsNullOrWhiteSpace(title.BackdropUrl)) return false;
            return await EnsureDownloadedAsync(title.BackdropUrl, local) != null;
        }

        /// <summary>
        /// Ensures poster files (then backdrop files) for every title exist in
        /// the physical cache. Already-cached files are a stat call - no
        /// network, no decode - so a warm library passes through in well under
        /// a second; a cold one downloads in parallel (8 at a time). When
        /// allowNetwork is false nothing is fetched. If every fetch starts
        /// failing (network died after the caller's check), the pass aborts
        /// early instead of queueing a doomed request per title.
        /// Returns (cached, total) where total counts files considered.
        /// </summary>
        public async Task<(int Cached, int Total)> PrefetchImagesAsync(
            IReadOnlyList<LibraryTitle> titles,
            bool allowNetwork = true,
            bool includeBackdrops = true,
            Action<int, int>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (titles == null || titles.Count == 0) return (0, 0);

            var distinct = titles
                .Where(t => t != null)
                .GroupBy(t => string.IsNullOrEmpty(t.FolderPath) ? t.IdentityKey + "|" + t.TmdbId : t.FolderPath,
                    StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            using var abort = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            int done = 0, cached = 0, failures = 0, successes = 0;
            int total = distinct.Count * (includeBackdrops ? 2 : 1);

            async Task PrefetchOneAsync(LibraryTitle title, bool poster)
            {
                bool absolute;
                if (poster)
                {
                    absolute = HasPosterFile(title)
                        || (allowNetwork && !string.IsNullOrWhiteSpace(title.PosterUrl)
                            && await PrefetchPosterAsync(title, allowNetwork: true));
                }
                else
                {
                    absolute = HasBackdropFile(title)
                        || (allowNetwork && !string.IsNullOrWhiteSpace(title.BackdropUrl)
                            && await PrefetchBackdropAsync(title, allowNetwork: true));
                }

                if (absolute)
                {
                    Interlocked.Increment(ref cached);
                    Interlocked.Increment(ref successes);
                }
                else if (allowNetwork)
                {
                    Interlocked.Increment(ref failures);
                    if (Volatile.Read(ref successes) == 0 && Volatile.Read(ref failures) >= 16)
                    {
                        try { abort.Cancel(); } catch { }
                    }
                }

                int n = Interlocked.Increment(ref done);
                onProgress?.Invoke(n, total);
            }

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = 8,
                CancellationToken = abort.Token,
            };

            try
            {
                await Parallel.ForEachAsync(distinct, options, async (title, token) =>
                {
                    await PrefetchOneAsync(title, poster: true);
                    if (includeBackdrops && !token.IsCancellationRequested)
                        await PrefetchOneAsync(title, poster: false);
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _log("Image prefetch stopped early (network unreachable); cached files remain usable offline.", "WARN");
            }

            return (cached, total);
        }

        public async Task<string?> EnsureDownloadedAsync(string url, string localPath, bool force = false)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            try
            {
                if (!force && FileExists(localPath))
                    return localPath;
                if (IsCircuitOpen || !_isOnline()) return null;

                await _gate.WaitAsync();
                try
                {
                    if (!force && FileExists(localPath))
                        return localPath;
                    if (IsCircuitOpen || !_isOnline()) return null;
                    byte[] bytes = await _api.GetByteArrayAsync(url);
                    if (bytes == null || bytes.Length == 0)
                    {
                        NoteDownloadFailure();
                        return null;
                    }
                    NoteDownloadSuccess();
                    string tmp = localPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await File.WriteAllBytesAsync(tmp, bytes);
                    try
                    {
                        File.Move(tmp, localPath, overwrite: true);
                    }
                    catch (IOException) when (FileExists(localPath))
                    {
                        // Destination momentarily locked by a concurrent decode:
                        // the existing cached copy is fine to use.
                        try { File.Delete(tmp); } catch { }
                        return localPath;
                    }
                    return localPath;
                }
                finally { _gate.Release(); }
            }
            catch (Exception ex)
            {
                NoteDownloadFailure();
                _log($"Image download failed ({Path.GetFileName(localPath)}): {ex.Message}", "WARN");
                return null;
            }
        }

        public static ImageSource? LoadBitmap(string path, int decodeWidth = 200)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = decodeWidth;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        private static string Sanitize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "unknown";
            var chars = s.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (!char.IsLetterOrDigit(chars[i])) chars[i] = '_';
            return new string(chars);
        }
    }
}
