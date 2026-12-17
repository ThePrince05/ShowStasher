using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ShowStasher.Viewer.Tests
{
    public class DiscoveryApiTests
    {
        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
            public List<Uri> Requests { get; } = new();

            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request.RequestUri!);
                return Task.FromResult(_respond(request));
            }
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private static TmdbClient MakeClient(StubHandler handler, Func<bool>? isOnline = null)
        {
            var api = new ApiHttpClient(
                (_, _) => { },
                gates: null,
                client: new HttpClient(handler),
                maxRetries: 0,
                delay: (_, _) => Task.CompletedTask);
            return new TmdbClient("test-key", api, (_, _) => { }, isOnline ?? (() => true));
        }

        [Fact]
        public async Task DiscoverAsync_SendsFiltersAndParsesMovieCandidates()
        {
            var handler = new StubHandler(_ => Json("""
                {"page":1,"results":[
                  {"id":149,"title":"Akira","release_date":"1988-07-16","poster_path":"/akira.jpg","backdrop_path":"/akira_bg.jpg",
                   "overview":"Neo-Tokyo","vote_average":8.2,"popularity":42.5,"genre_ids":[16,878],"original_language":"ja"}
                ]}
                """));
            var client = MakeClient(handler);
            var filters = new Dictionary<string, string>
            {
                ["with_genres"] = "16",
                ["with_original_language"] = "ja",
                ["sort_by"] = "popularity.desc",
            };

            var results = await client.DiscoverAsync("movie", filters, pages: 1);

            var candidate = Assert.Single(results);
            Assert.Equal(149, candidate.Id);
            Assert.Equal("movie", candidate.MediaType);
            Assert.Equal("Akira", candidate.Title);
            Assert.Equal(1988, candidate.Year);
            Assert.Equal("ja", candidate.OriginalLanguage);
            Assert.Contains(16, candidate.GenreIds);
            Assert.True(HotFeedService.IsAnime(candidate));
            Assert.Equal("https://image.tmdb.org/t/p/w185/akira.jpg", candidate.PosterUrl);
            Assert.Equal("https://image.tmdb.org/t/p/w780/akira_bg.jpg", candidate.BackdropUrl);

            var uri = Assert.Single(handler.Requests).ToString();
            Assert.Contains("/discover/movie", uri);
            Assert.Contains("with_genres=16", uri);
            Assert.Contains("with_original_language=ja", uri);
            Assert.Contains("sort_by=popularity.desc", uri);
            Assert.Contains("page=1", uri);
            Assert.Contains("api_key=test-key", uri);
        }

        [Fact]
        public async Task DiscoverAsync_ParsesTvNameAndFirstAirDate()
        {
            var handler = new StubHandler(_ => Json("""
                {"results":[
                  {"id":209867,"name":"Frieren: Beyond Journey's End","first_air_date":"2023-09-29","genre_ids":[16],"original_language":"ja","popularity":90}
                ]}
                """));
            var client = MakeClient(handler);

            var results = await client.DiscoverAsync("tv", new Dictionary<string, string> { ["with_genres"] = "16" });

            var candidate = Assert.Single(results);
            Assert.Equal("tv", candidate.MediaType);
            Assert.Equal("Frieren: Beyond Journey's End", candidate.Title);
            Assert.Equal(2023, candidate.Year);
            Assert.True(HotFeedService.IsAnime(candidate));
        }

        [Fact]
        public async Task DiscoverAsync_OfflineReturnsEmptyWithoutRequests()
        {
            var handler = new StubHandler(_ => Json("""{"results":[]}"""));
            var client = MakeClient(handler, isOnline: () => false);

            var results = await client.DiscoverAsync("tv", new Dictionary<string, string> { ["with_genres"] = "16" });

            Assert.Empty(results);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task GetPersonCombinedCreditsAsync_ParsesCastMoviesAndTvAndSkipsOtherTypes()
        {
            var handler = new StubHandler(_ => Json("""
                {"cast":[
                  {"id":603,"title":"The Matrix","release_date":"1999-03-30","media_type":"movie","genre_ids":[28,878],"popularity":70,"vote_average":8.2,"poster_path":"/matrix.jpg","original_language":"en"},
                  {"id":1399,"name":"Game of Thrones","first_air_date":"2011-04-17","media_type":"tv","genre_ids":[18,10765],"popularity":80,"vote_average":8.4,"original_language":"en"},
                  {"id":999,"title":"Some Movie","release_date":"2020-01-01","media_type":"movie","genre_ids":[18],"popularity":10,"vote_average":6.0},
                  {"id":888,"name":"Extra","media_type":"person"}
                ]}
                """));
            var client = MakeClient(handler);

            var credits = await client.GetPersonCombinedCreditsAsync(6384);

            Assert.Equal(3, credits.Count);
            Assert.Equal("The Matrix", credits[0].Title);
            Assert.Equal("movie", credits[0].MediaType);
            Assert.Equal("tv", credits[1].MediaType);
            Assert.Equal("Game of Thrones", credits[1].Title);
            Assert.Equal(2011, credits[1].Year);
            Assert.Equal("Some Movie", credits[2].Title);
            Assert.Contains("/person/6384/combined_credits", Assert.Single(handler.Requests).ToString());
        }

        [Fact]
        public async Task GetPersonCombinedCreditsAsync_OfflineReturnsEmptyWithoutRequests()
        {
            var handler = new StubHandler(_ => Json("""{"cast":[]}"""));
            var client = MakeClient(handler, isOnline: () => false);

            var credits = await client.GetPersonCombinedCreditsAsync(6384);

            Assert.Empty(credits);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task GetWatchProvidersAsync_ReturnsZaRegionProvidersAndSummary()
        {
            var handler = new StubHandler(_ => Json("""
                {"id":603,"results":{
                  "US":{"link":"https://www.themoviedb.org/movie/603/watch?locale=US"},
                  "ZA":{"link":"https://www.themoviedb.org/movie/603/watch?locale=ZA",
                        "flatrate":[{"provider_id":8,"provider_name":"Netflix","logo_path":"/netflix.png"}],
                        "free":[{"provider_id":613,"provider_name":"SABC+"}],
                        "ads":[{"provider_id":73,"provider_name":"Tubi"}],
                        "rent":[{"provider_id":2,"provider_name":"Apple TV"}],
                        "buy":[{"provider_id":3,"provider_name":"Google Play Movies"}]}
                }}
                """));
            var client = MakeClient(handler);

            var info = await client.GetWatchProvidersAsync("movie", 603, "ZA");

            Assert.NotNull(info);
            Assert.Equal("https://www.themoviedb.org/movie/603/watch?locale=ZA", info!.Link);
            Assert.Equal("Netflix", Assert.Single(info.Flatrate).Name);
            Assert.True(info.HasAny);
            Assert.Equal("Netflix, SABC+, Tubi", string.Join(", ", info.StreamProviders.ConvertAll(p => p.Name)));
            string summary = info.SummaryText;
            Assert.Contains("Stream: Netflix", summary);
            Assert.Contains("Free: SABC+, Tubi", summary);
            Assert.Contains("Rent: Apple TV", summary);
            Assert.Contains("Buy: Google Play Movies", summary);
            Assert.Contains("/movie/603/watch/providers", Assert.Single(handler.Requests).ToString());
        }

        [Fact]
        public async Task GetWatchProvidersAsync_MissingRegionReturnsNull()
        {
            var handler = new StubHandler(_ => Json("""{"id":603,"results":{"US":{"link":"https://example.test/us"}}}"""));
            var client = MakeClient(handler);

            var info = await client.GetWatchProvidersAsync("movie", 603, "ZA");

            Assert.Null(info);
        }

        [Fact]
        public async Task GetWatchProvidersAsync_OfflineReturnsNullWithoutRequests()
        {
            var handler = new StubHandler(_ => Json("""{"results":{}}"""));
            var client = MakeClient(handler, isOnline: () => false);

            var info = await client.GetWatchProvidersAsync("tv", 1399, "ZA");

            Assert.Null(info);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public void WatchProviderInfo_SummaryText_IsEmptyWhenNoProviders()
        {
            var info = new WatchProviderInfo { Link = "https://www.themoviedb.org/movie/1/watch" };
            Assert.False(info.HasAny);
            Assert.Equal(string.Empty, info.SummaryText);
        }

        [Fact]
        public async Task HotFeedService_FetchAsync_OfflineReturnsNullWithoutRequests()
        {
            var handler = new StubHandler(_ => Json("""{"results":[]}"""));
            var client = MakeClient(handler, isOnline: () => false);
            var service = new HotFeedService(client);

            var snapshot = await service.FetchAsync();

            Assert.Null(snapshot);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task HotFeedService_FetchAsync_BuildsTrendingAndAnimeRails()
        {
            var handler = new StubHandler(request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path.Contains("/trending/"))
                    return Json("""
                        {"results":[
                          {"id":1,"title":"Hot Movie","release_date":"2025-01-01","media_type":"movie","genre_ids":[28],"popularity":90,"vote_average":7.5,"backdrop_path":"/bg.jpg"},
                          {"id":2,"name":"Hot Anime","first_air_date":"2025-04-01","media_type":"tv","genre_ids":[16],"original_language":"ja","popularity":95,"vote_average":8.5}
                        ]}
                        """);
                if (path.Contains("/discover/tv"))
                    return Json("""
                        {"results":[
                          {"id":2,"name":"Hot Anime","first_air_date":"2025-04-01","genre_ids":[16],"original_language":"ja","popularity":95,"vote_average":8.5}
                        ]}
                        """);
                return Json("""
                    {"results":[
                      {"id":1,"title":"Hot Movie","release_date":"2025-01-01","genre_ids":[28],"original_language":"en","popularity":90,"vote_average":7.5}
                    ]}
                    """);
            });
            var client = MakeClient(handler);
            var service = new HotFeedService(client);

            var snapshot = await service.FetchAsync();

            Assert.NotNull(snapshot);
            Assert.Contains(snapshot!.Sections, s => s.Key == "trending" && s.Title == "Trending this week");
            Assert.Contains(snapshot.Sections, s => s.Key == "hot-anime" && s.Items.Count > 0);
            Assert.Contains(snapshot.Sections, s => s.Key == "airing-anime");
            Assert.Contains(snapshot.Sections, s => s.Key == "top-anime");
            Assert.Contains(snapshot.Sections, s => s.Key == "popular-movies");
            Assert.Contains(snapshot.Sections, s => s.Key == "popular-tv");
        }

        [Fact]
        public void HotFeedService_IsAnime_RequiresAnimationAndJapanese()
        {
            Assert.True(HotFeedService.IsAnime(new TmdbCandidate
            {
                GenreIds = new List<int> { 16, 10759 },
                OriginalLanguage = "ja",
            }));
            Assert.False(HotFeedService.IsAnime(new TmdbCandidate
            {
                GenreIds = new List<int> { 16, 10751 },
                OriginalLanguage = "en",
            }));
            Assert.False(HotFeedService.IsAnime(new TmdbCandidate
            {
                GenreIds = new List<int> { 18 },
                OriginalLanguage = "ja",
            }));
            Assert.False(HotFeedService.IsAnime(null));
        }

        [Fact]
        public void HotFeedService_MergeByPopularity_DedupesWithinMediaTypeButKeepsMovieAndTvApart()
        {
            var first = new[]
            {
                new TmdbCandidate { Id = 1, MediaType = "movie", Title = "Movie", Popularity = 10 },
                new TmdbCandidate { Id = 2, MediaType = "movie", Title = "Low", Popularity = 5 },
            };
            var second = new[]
            {
                new TmdbCandidate { Id = 1, MediaType = "movie", Title = "Movie duplicate", Popularity = 99 },
                new TmdbCandidate { Id = 1, MediaType = "tv", Title = "TV", Popularity = 50 },
            };

            var merged = HotFeedService.MergeByPopularity(first, second);

            Assert.Equal(3, merged.Count);
            Assert.Equal("TV", merged[0].Title);
            Assert.Equal("Movie", merged[1].Title);
            Assert.Equal("Low", merged[2].Title);
        }

        [Fact]
        public async Task GetOwnedTitlesForPersonAsync_MergesLocalMatchesWithOwnedRemoteCredits()
        {
            var handler = new StubHandler(request =>
            {
                Assert.Contains("/person/6384/combined_credits", request.RequestUri!.ToString());
                return Json("""
                    {"cast":[
                      {"id":603,"title":"The Matrix","release_date":"1999-03-30","media_type":"movie","popularity":80},
                      {"id":1399,"name":"Game of Thrones","first_air_date":"2011-04-17","media_type":"tv","popularity":90},
                      {"id":99999,"title":"Not Owned","release_date":"2024-01-01","media_type":"movie","popularity":50}
                    ]}
                    """);
            });
            var client = MakeClient(handler);
            var service = new RecommendationService(client, null!, (_, _) => { });

            var matrix = new LibraryTitle
            {
                FolderPath = @"E:\Movies\M\The Matrix (1999)",
                Type = "Movie",
                Title = "The Matrix",
                ParsedTitle = "The Matrix",
                FolderTitle = "The Matrix",
                Year = 1999,
                TmdbId = 603,
                Cast = new List<CastMember> { new() { TmdbPersonId = 6384, Name = "Keanu Reeves" } },
            };
            var series = new LibraryTitle
            {
                FolderPath = @"E:\TV Series\G\Game of Thrones",
                Type = "Series",
                Title = "Game of Thrones",
                ParsedTitle = "Game of Thrones",
                FolderTitle = "Game of Thrones",
                Year = 2011,
                TmdbId = 1399,
                Cast = new List<CastMember>(),
            };
            var library = new List<LibraryTitle> { matrix, series };
            var person = new CastMember { TmdbPersonId = 6384, Name = "Keanu Reeves" };

            var titles = await service.GetOwnedTitlesForPersonAsync(person, library);

            Assert.Equal(2, titles.Count);
            Assert.Equal("Game of Thrones", titles[0].DisplayTitle); // newest first (2011)
            Assert.Equal("The Matrix", titles[1].DisplayTitle);
            Assert.Contains("/person/6384/combined_credits", Assert.Single(handler.Requests).ToString());
        }

        [Fact]
        public void ResolveCandidates_BadgesOwnedAndLeavesOnlineHitsNull()
        {
            var owned = new LibraryTitle
            {
                FolderPath = @"E:\Movies\I\Inception (2010)",
                Title = "Inception",
                ParsedTitle = "Inception",
                FolderTitle = "Inception",
                Type = "Movie",
                Year = 2010,
                TmdbId = 27205,
            };
            var library = new List<LibraryTitle> { owned };
            var candidates = new[]
            {
                new TmdbCandidate { Id = 27205, MediaType = "movie", Title = "Inception", Year = 2010 },
                new TmdbCandidate { Id = 999999, MediaType = "movie", Title = "Not Owned", Year = 2025 },
                new TmdbCandidate { Id = 27205, MediaType = "movie", Title = "Inception", Year = 2010 },
                new TmdbCandidate { Id = 27205, MediaType = "tv", Title = "Inception Series", Year = 2010 },
            };

            var resolved = RecommendationService.ResolveCandidates(candidates, library);

            Assert.Equal(3, resolved.Count);
            Assert.Same(owned, resolved[0].Owned);
            Assert.Null(resolved[1].Owned);
            Assert.Null(resolved[2].Owned);
        }
    }
}
