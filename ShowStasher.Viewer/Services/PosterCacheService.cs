using ShowStasher.Viewer.Models;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Downloads poster/backdrop/profile images once into
    /// %APPDATA%\ShowStasher\images and hands out decoded BitmapImages from disk.
    /// Downloads are throttled (4 at a time) and de-duplicated by file existence.
    /// </summary>
    public class PosterCacheService
    {
        public static readonly string ImagesFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ShowStasher", "images");

        private const string PlaceholderPackUri = "pack://application:,,,/ShowStasher.Viewer;component/Assets/Images/placeholder.png";

        private readonly ApiHttpClient _api;
        private readonly Action<string, string> _log;
        private readonly SemaphoreSlim _gate = new(4, 4);

        public PosterCacheService(ApiHttpClient api, Action<string, string> log)
        {
            _api = api;
            _log = log;
            Directory.CreateDirectory(ImagesFolder);
        }

        public ImageSource? PlaceholderImage
        {
            get
            {
                try
                {
                    var bmp = new BitmapImage(new Uri(PlaceholderPackUri));
                    bmp.Freeze();
                    return bmp;
                }
                catch { return null; }
            }
        }

        public string LocalPathForPoster(LibraryTitle title)
        {
            string safe = title.TmdbId.HasValue
                ? $"{title.TmdbMediaType}_{title.TmdbId.Value}"
                : $"key_{Sanitize(title.LookupKey)}";
            return Path.Combine(ImagesFolder, $"poster_{safe}.jpg");
        }

        public string LocalPathForBackdrop(LibraryTitle title)
        {
            string safe = title.TmdbId.HasValue
                ? $"{title.TmdbMediaType}_{title.TmdbId.Value}"
                : $"key_{Sanitize(title.LookupKey)}";
            return Path.Combine(ImagesFolder, $"backdrop_{safe}.jpg");
        }

        public string LocalPathForProfile(CastMember cast) =>
            Path.Combine(ImagesFolder, $"person_{cast.TmdbPersonId}.jpg");

        public async Task<ImageSource?> GetPosterImageAsync(LibraryTitle title, int decodeWidth = 200)
        {
            if (title == null) return PlaceholderImage;
            if (string.IsNullOrWhiteSpace(title.PosterUrl)) return PlaceholderImage;
            string local = LocalPathForPoster(title);
            string? ok = await EnsureDownloadedAsync(title.PosterUrl, local);
            return ok == null ? PlaceholderImage : LoadBitmap(ok, decodeWidth);
        }

        /// <summary>Poster for a bare TMDb candidate (trending-not-owned rail). Shares the file naming with library posters.</summary>
        public async Task<ImageSource?> GetCandidatePosterImageAsync(TmdbCandidate candidate, int decodeWidth = 200)
        {
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.PosterUrl)) return PlaceholderImage;
            string local = Path.Combine(ImagesFolder, $"poster_{candidate.MediaType}_{candidate.Id}.jpg");
            string? ok = await EnsureDownloadedAsync(candidate.PosterUrl, local);
            return ok == null ? PlaceholderImage : LoadBitmap(ok, decodeWidth);
        }

        public async Task<ImageSource?> GetBackdropImageAsync(LibraryTitle title, int decodeWidth = 780)
        {
            if (title == null || string.IsNullOrWhiteSpace(title.BackdropUrl)) return null;
            string local = LocalPathForBackdrop(title);
            string? ok = await EnsureDownloadedAsync(title.BackdropUrl, local);
            return ok == null ? null : LoadBitmap(ok, decodeWidth);
        }

        public async Task<ImageSource?> GetProfileImageAsync(CastMember cast, int decodeWidth = 92)
        {
            if (cast == null || string.IsNullOrWhiteSpace(cast.ProfileUrl)) return null;
            string local = LocalPathForProfile(cast);
            string? ok = await EnsureDownloadedAsync(cast.ProfileUrl, local);
            return ok == null ? null : LoadBitmap(ok, decodeWidth);
        }

        public async Task<string?> EnsureDownloadedAsync(string url, string localPath)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            try
            {
                if (File.Exists(localPath) && new FileInfo(localPath).Length > 0)
                    return localPath;

                await _gate.WaitAsync();
                try
                {
                    if (File.Exists(localPath) && new FileInfo(localPath).Length > 0)
                        return localPath;
                    byte[] bytes = await _api.GetByteArrayAsync(url);
                    if (bytes == null || bytes.Length == 0) return null;
                    string tmp = localPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await File.WriteAllBytesAsync(tmp, bytes);
                    File.Move(tmp, localPath, overwrite: true);
                    return localPath;
                }
                finally { _gate.Release(); }
            }
            catch (Exception ex)
            {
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
