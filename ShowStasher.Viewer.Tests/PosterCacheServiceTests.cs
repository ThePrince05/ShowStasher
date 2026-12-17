using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class PosterCacheServiceTests : IDisposable
    {
        // 1x1 transparent PNG (WIC sniffs the real image format, not the extension).
        private const string OnePixelPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

        private readonly string _imagesDir;

        public PosterCacheServiceTests()
        {
            _imagesDir = Path.Combine(Path.GetTempPath(), "ShowStasherPosterTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_imagesDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_imagesDir, recursive: true); } catch { }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
            private int _calls;
            public int Calls => Volatile.Read(ref _calls);

            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _calls);
                return Task.FromResult(_respond(request));
            }
        }

        private PosterCacheService MakeService(StubHandler handler, Func<bool> isOnline)
        {
            var api = new ApiHttpClient(
                (_, _) => { },
                gates: null,
                client: new HttpClient(handler),
                maxRetries: 0,
                delay: (_, _) => Task.CompletedTask);
            return new PosterCacheService(api, (_, _) => { }, _imagesDir, isOnline);
        }

        private static LibraryTitle Title(string lookupKey, string title, int? year, int? tmdbId = null,
            string type = "Series", string folder = "", string formatHint = "")
        {
            return new LibraryTitle
            {
                FolderPath = string.IsNullOrEmpty(folder) ? $@"E:\Library\{title} ({year})" : folder,
                RootPath = @"E:\Library",
                Type = type,
                FolderTitle = title,
                ParsedTitle = title,
                LookupKey = lookupKey,
                ParsedYear = year,
                Year = year,
                TmdbId = tmdbId,
                FormatHint = formatHint,
            };
        }

        private static T RunOnSta<T>(Func<Task<T>> action)
        {
            T result = default!;
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { result = action().GetAwaiter().GetResult(); }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            return result;
        }

        private string WritePng(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPngBase64));
            return path;
        }

        [Fact]
        public void LocalPaths_UseStableTmdbIdentityOrDiscriminatedIdentityKey()
        {
            var unmatched = Title("avatar", "Avatar", 2005, tmdbId: null, formatHint: "animated");
            var matched = Title("avatar", "Avatar", 2005, tmdbId: 123, type: "Series");
            var handler = new StubHandler(_ => throw new InvalidOperationException("no network expected"));
            var service = MakeService(handler, () => false);

            Assert.EndsWith("poster_key_avatar_series_2005_animated.jpg", service.LocalPathForPoster(unmatched));
            Assert.EndsWith("backdrop_key_avatar_series_2005_animated.jpg", service.LocalPathForBackdrop(unmatched));
            Assert.EndsWith("poster_tv_123.jpg", service.LocalPathForPoster(matched));
            Assert.EndsWith("backdrop_tv_123.jpg", service.LocalPathForBackdrop(matched));
            Assert.EndsWith("person_99.jpg", service.LocalPathForProfile(new CastMember { TmdbPersonId = 99 }));
        }

        [Fact]
        public void LocalPaths_SameNameTwinsUnmatched_DoNotCollide()
        {
            var animated = Title("avatar", "Avatar", 2005, tmdbId: null, formatHint: "animated", folder: @"E:\TV\Avatar (Animated)");
            var liveAction = Title("avatar", "Avatar", 2005, tmdbId: null, formatHint: "live-action", folder: @"E:\TV\Avatar (Live-Action)");
            var handler = new StubHandler(_ => throw new InvalidOperationException("no network expected"));
            var service = MakeService(handler, () => false);

            Assert.NotEqual(service.LocalPathForPoster(animated), service.LocalPathForPoster(liveAction));
            Assert.NotEqual(service.LocalPathForBackdrop(animated), service.LocalPathForBackdrop(liveAction));
        }

        [Fact]
        public async Task PrefetchImagesAsync_Offline_NeverTouchesNetwork_AndCountsCachedFilesOnly()
        {
            var handler = new StubHandler(_ => throw new InvalidOperationException("offline prefetch must not hit the network"));
            var service = MakeService(handler, () => false);

            var cachedTitle = Title("avatar", "Avatar", 2005, tmdbId: 199, folder: @"E:\TV\Avatar (2005)");
            cachedTitle.PosterUrl = "https://image.test/poster.jpg";
            cachedTitle.BackdropUrl = "https://image.test/backdrop.jpg";
            File.WriteAllBytes(service.LocalPathForPoster(cachedTitle), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(service.LocalPathForBackdrop(cachedTitle), new byte[] { 4, 5, 6 });

            var uncachedTitle = Title("dune", "Dune", 2021, tmdbId: 438631, type: "Movie", folder: @"E:\Movies\Dune (2021)");
            uncachedTitle.PosterUrl = "https://image.test/dune-poster.jpg";
            uncachedTitle.BackdropUrl = "https://image.test/dune-backdrop.jpg";

            var (cached, total) = await service.PrefetchImagesAsync(
                new[] { cachedTitle, uncachedTitle }, allowNetwork: false, includeBackdrops: true);

            Assert.Equal(2, cached);
            Assert.Equal(4, total);
            Assert.Equal(0, handler.Calls);
            Assert.True(service.HasPosterFile(cachedTitle));
            Assert.False(service.HasPosterFile(uncachedTitle));
            Assert.False(await service.PrefetchPosterAsync(uncachedTitle, allowNetwork: false));
            Assert.Equal(0, handler.Calls);
        }

        [Fact]
        public async Task PrefetchImagesAsync_Online_DownloadsMissingFilesOnce_ThenServesFromDisk()
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 9, 8, 7, 6 }),
            });
            var service = MakeService(handler, () => true);

            var a = Title("dune", "Dune", 2021, tmdbId: 438631, type: "Movie", folder: @"E:\Movies\Dune (2021)");
            a.PosterUrl = "https://image.test/a-poster.jpg";
            a.BackdropUrl = "https://image.test/a-backdrop.jpg";
            var b = Title("avatar", "Avatar", 2005, tmdbId: 199, folder: @"E:\TV\Avatar (2005)");
            b.PosterUrl = "https://image.test/b-poster.jpg";
            b.BackdropUrl = "https://image.test/b-backdrop.jpg";

            var (cached, total) = await service.PrefetchImagesAsync(
                new[] { a, b }, allowNetwork: true, includeBackdrops: true);

            Assert.Equal(4, cached);
            Assert.Equal(4, total);
            Assert.Equal(4, handler.Calls);
            Assert.True(service.HasPosterFile(a));
            Assert.True(service.HasBackdropFile(a));
            Assert.True(service.HasPosterFile(b));
            Assert.True(service.HasBackdropFile(b));

            // Second pass is a pure disk stat: no network calls.
            var (cachedAgain, totalAgain) = await service.PrefetchImagesAsync(
                new[] { a, b }, allowNetwork: true, includeBackdrops: true);
            Assert.Equal(4, cachedAgain);
            Assert.Equal(4, totalAgain);
            Assert.Equal(4, handler.Calls);
        }

        [Fact]
        public async Task CircuitBreaker_OpensAfterRepeatedDownloadFailures_AndFailsFast()
        {
            var handler = new StubHandler(_ => throw new HttpRequestException("image CDN unreachable"));
            var service = MakeService(handler, () => true);
            var title = Title("dune", "Dune", 2021, tmdbId: 438631, type: "Movie");
            string path = service.LocalPathForPoster(title);

            for (int i = 0; i < 6; i++)
                Assert.Null(await service.EnsureDownloadedAsync("https://image.test/poster.jpg", path));

            Assert.Equal(6, handler.Calls);

            // Circuit open: the 7th attempt returns immediately without a request.
            Assert.Null(await service.EnsureDownloadedAsync("https://image.test/poster.jpg", path));
            Assert.Equal(6, handler.Calls);
        }

        [Fact]
        public void GetPosterImageAsync_ServesCachedFileOffline_WithNoNetworkCall()
        {
            var handler = new StubHandler(_ => throw new InvalidOperationException("cached image must not hit the network"));
            var service = MakeService(handler, () => false);
            var title = Title("dune", "Dune", 2021, tmdbId: 438631, type: "Movie");
            title.PosterUrl = "https://image.test/poster.jpg";
            WritePng(service.LocalPathForPoster(title));

            var image = RunOnSta(() => service.GetPosterImageAsync(title, decodeWidth: 1));

            Assert.NotNull(image);
            Assert.Equal(0, handler.Calls);
        }

        [Fact]
        public void GetBackdropImageAsync_ServesCachedFileOffline_WithNoNetworkCall()
        {
            var handler = new StubHandler(_ => throw new InvalidOperationException("cached backdrop must not hit the network"));
            var service = MakeService(handler, () => false);
            var title = Title("dune", "Dune", 2021, tmdbId: 438631, type: "Movie");
            title.BackdropUrl = "https://image.test/backdrop.jpg";
            WritePng(service.LocalPathForBackdrop(title));

            var image = RunOnSta(() => service.GetBackdropImageAsync(title, decodeWidth: 1));

            Assert.NotNull(image);
            Assert.Equal(0, handler.Calls);
        }

        [Fact]
        public void GetCandidatePosterImageAsync_ServesCachedFileOffline_WithNoNetworkCall()
        {
            var handler = new StubHandler(_ => throw new InvalidOperationException("cached candidate poster must not hit the network"));
            var service = MakeService(handler, () => false);
            var candidate = new TmdbCandidate { Id = 42, MediaType = "movie", Title = "Dune", PosterPath = "/dune.jpg" };
            WritePng(Path.Combine(_imagesDir, "poster_movie_42.jpg"));

            var image = RunOnSta(() => service.GetCandidatePosterImageAsync(candidate, decodeWidth: 1));

            Assert.NotNull(image);
            Assert.Equal(0, handler.Calls);
        }

        [Fact]
        public async Task GetPosterImageAsync_OfflineUncached_ReturnsNullWithoutNetwork()
        {
            var handler = new StubHandler(_ => throw new InvalidOperationException("offline download must not be attempted"));
            var service = MakeService(handler, () => false);
            var title = Title("dune", "Dune", 2021, tmdbId: 438631, type: "Movie");
            title.PosterUrl = "https://image.test/poster.jpg";

            var image = await service.GetPosterImageAsync(title);

            Assert.Null(image);
            Assert.Equal(0, handler.Calls);
        }

        [Fact]
        public void LegacyUnmatchedCacheFile_IsStillServedOffline_AfterKeyNamingChange()
        {
            var handler = new StubHandler(_ => throw new InvalidOperationException("legacy cached image must not hit the network"));
            var service = MakeService(handler, () => false);
            var title = Title("avatar", "Avatar", 2005, tmdbId: null, folder: @"E:\TV\Avatar (Animated)", formatHint: "animated");
            WritePng(Path.Combine(_imagesDir, "poster_key_avatar.jpg"));

            Assert.True(service.HasPosterFile(title));
            var image = RunOnSta(() => service.GetPosterImageAsync(title, decodeWidth: 1));

            Assert.NotNull(image);
            Assert.Equal(0, handler.Calls);
        }
    }
}
