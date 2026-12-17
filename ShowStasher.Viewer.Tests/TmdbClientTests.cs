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
    public class TmdbClientTests
    {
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

        private static TmdbCandidate Candidate(int id, string title, int? year, params int[] genres) => new()
        {
            Id = id,
            MediaType = "tv",
            Title = title,
            Year = year,
            GenreIds = new List<int>(genres),
        };

        [Fact]
        public void ScoreCandidate_ExactTitleAndYearBeatsPartialOrWrongYear()
        {
            string wanted = "dune";
            double exact = TmdbClient.ScoreCandidate(Candidate(1, "Dune", 2021), wanted, 2021, null);
            double offByOne = TmdbClient.ScoreCandidate(Candidate(2, "Dune", 2020), wanted, 2021, null);
            double wrongYear = TmdbClient.ScoreCandidate(Candidate(3, "Dune", 1984), wanted, 2021, null);
            double partial = TmdbClient.ScoreCandidate(Candidate(4, "Dune Part Two", 2024), wanted, 2021, null);

            Assert.True(exact > offByOne);
            Assert.True(offByOne > wrongYear);
            Assert.True(exact > partial);
        }

        [Fact]
        public void ScoreCandidate_FormatHintSeparatesAnimatedFromLiveAction()
        {
            var animated = Candidate(1, "Avatar", 2005, TmdbCandidate.AnimationGenreId, 10759);
            var liveAction = Candidate(2, "Avatar", 2005, 18, 10759);

            double animatedForAnimatedHint = TmdbClient.ScoreCandidate(animated, "avatar", 2005, "animated");
            double liveForAnimatedHint = TmdbClient.ScoreCandidate(liveAction, "avatar", 2005, "animated");
            Assert.True(animatedForAnimatedHint > liveForAnimatedHint + 50);

            double liveForLiveHint = TmdbClient.ScoreCandidate(liveAction, "avatar", 2005, "live-action");
            double animatedForLiveHint = TmdbClient.ScoreCandidate(animated, "avatar", 2005, "live-action");
            Assert.True(liveForLiveHint > animatedForLiveHint + 50);
        }

        [Fact]
        public void ScoreCandidate_DoesNotGuessFormatWhenGenreIdsAreMissing()
        {
            var unknown = new TmdbCandidate { Id = 1, MediaType = "tv", Title = "Avatar", Year = 2005 };
            double withAnimatedHint = TmdbClient.ScoreCandidate(unknown, "avatar", 2005, "animated");
            double withLiveHint = TmdbClient.ScoreCandidate(unknown, "avatar", 2005, "live-action");
            double noHint = TmdbClient.ScoreCandidate(unknown, "avatar", 2005, null);

            Assert.False(unknown.HasGenreInfo);
            Assert.False(unknown.IsAnimation);
            Assert.Equal(noHint, withAnimatedHint);
            Assert.Equal(noHint, withLiveHint);
        }

        [Fact]
        public async Task SearchBestAsync_PicksCandidateMatchingFolderYear()
        {
            var handler = new StubHandler(_ => Json("""
                {"results":[
                  {"id":841,"title":"Dune","release_date":"1984-12-14","genre_ids":[878],"popularity":30,"vote_average":6.2},
                  {"id":438631,"title":"Dune","release_date":"2021-09-15","genre_ids":[878],"popularity":80,"vote_average":7.8}
                ]}
                """));
            var client = MakeClient(handler);

            var best = await client.SearchBestAsync("Dune", 2021, "movie");

            Assert.NotNull(best);
            Assert.Equal(438631, best!.Id);
        }

        [Theory]
        [InlineData("animated", 10)]
        [InlineData("live-action", 11)]
        public async Task SearchBestAsync_UsesFormatHintToSeparateSameNameSameYear(string hint, int expectedId)
        {
            var handler = new StubHandler(_ => Json("""
                {"results":[
                  {"id":10,"name":"Avatar: The Last Airbender","first_air_date":"2005-02-21","genre_ids":[16,10759],"popularity":60,"vote_average":8.3},
                  {"id":11,"name":"Avatar: The Last Airbender","first_air_date":"2005-02-21","genre_ids":[18,10759],"popularity":60,"vote_average":5.9}
                ]}
                """));
            var client = MakeClient(handler);

            var best = await client.SearchBestAsync("Avatar: The Last Airbender", 2005, "tv", formatHint: hint);

            Assert.NotNull(best);
            Assert.Equal(expectedId, best!.Id);
        }

        [Fact]
        public async Task SearchBestAsync_ExcludesTmdbIdsAlreadyOwnedBySiblingFolder()
        {
            var handler = new StubHandler(_ => Json("""
                {"results":[
                  {"id":10,"title":"The Office","release_date":"2005-03-24","genre_ids":[35],"popularity":60,"vote_average":8.0},
                  {"id":11,"title":"The Office","release_date":"2001-07-09","genre_ids":[35],"popularity":50,"vote_average":7.5}
                ]}
                """));
            var client = MakeClient(handler);

            var best = await client.SearchBestAsync("The Office", null, "movie", excludeTmdbIds: new[] { 10 });
            Assert.NotNull(best);
            Assert.Equal(11, best!.Id);

            var none = await client.SearchBestAsync("The Office", null, "movie", excludeTmdbIds: new[] { 10, 11 });
            Assert.Null(none);
        }

        [Fact]
        public async Task SearchBestAsync_UsesOnDiskSeasonCountWhenCandidatesAreNearTied()
        {
            var handler = new StubHandler(_ => Json("""
                {"results":[
                  {"id":20,"name":"Avatar","first_air_date":"2005-02-21","genre_ids":[16],"popularity":60,"vote_average":7.0},
                  {"id":21,"name":"Avatar","first_air_date":"2005-02-21","genre_ids":[16],"popularity":60,"vote_average":7.0}
                ]}
                """));
            var client = MakeClient(handler);
            int detailCalls = 0;

            var best = await client.SearchBestAsync(
                "Avatar", 2005, "tv",
                seasonsOnDisk: 3,
                detailFetcher: (_, id, _) =>
                {
                    detailCalls++;
                    return Task.FromResult<TmdbDetail?>(new TmdbDetail
                    {
                        NumberOfSeasons = id == 20 ? 1 : 3,
                    });
                });

            Assert.NotNull(best);
            Assert.Equal(21, best!.Id);
            Assert.Equal(2, detailCalls);
        }

        [Fact]
        public async Task CircuitBreaker_OpensAfterConsecutiveFailures_AndSkipsFurtherRequests()
        {
            var handler = new StubHandler(_ => throw new HttpRequestException("network down"));
            var client = MakeClient(handler);

            for (int i = 0; i < 5; i++)
                Assert.Empty(await client.SearchAsync("anything", "movie"));

            Assert.Equal(5, handler.Calls);
            Assert.Equal(5, client.ConsecutiveFailures);
            Assert.True(client.IsCircuitOpen);
            Assert.True(client.IsOffline);

            // Circuit open: requests fail fast without touching the network.
            Assert.Empty(await client.SearchAsync("anything", "movie"));
            Assert.Null(await client.GetDetailsAsync("movie", 1));
            Assert.Equal(5, handler.Calls);
        }

        [Fact]
        public async Task CircuitBreaker_SuccessResetsFailureCount()
        {
            int call = 0;
            var handler = new StubHandler(_ =>
            {
                int n = Interlocked.Increment(ref call);
                if (n == 1) throw new HttpRequestException("temporary failure");
                return Json("""{"results":[{"id":1,"title":"Dune","release_date":"2021-09-15","genre_ids":[878]}]}""");
            });
            var client = MakeClient(handler);

            Assert.Empty(await client.SearchAsync("Dune", "movie"));
            Assert.Equal(1, client.ConsecutiveFailures);

            var results = await client.SearchAsync("Dune", "movie");
            Assert.Single(results);
            Assert.Equal(0, client.ConsecutiveFailures);
            Assert.False(client.IsCircuitOpen);
            Assert.Equal(1, client.SuccessfulRequests);
            Assert.False(client.IsOffline);
        }

        [Fact]
        public async Task Offline_ShortCircuitsAllRequestsWithoutCallingNetwork()
        {
            var handler = new StubHandler(_ => Json("""{"results":[{"id":1,"title":"Dune","release_date":"2021-09-15"}]}"""));
            var client = MakeClient(handler, isOnline: () => false);

            Assert.True(client.IsOffline);
            Assert.Empty(await client.SearchAsync("Dune", "movie"));
            Assert.Null(await client.GetDetailsAsync("movie", 438631));
            Assert.Empty(await client.GetTrendingAsync("week", 1));
            Assert.Empty(await client.GetSeasonEpisodeTitlesAsync(1396, 1));
            Assert.Equal(0, handler.Calls);
        }
    }
}
