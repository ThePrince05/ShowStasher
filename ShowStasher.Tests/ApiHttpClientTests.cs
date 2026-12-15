using ShowStasher.MVVM.Models;
using ShowStasher.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static ShowStasher.MVVM.ViewModels.MainViewModel;

namespace ShowStasher.Tests
{
    public class ApiHttpClientTests
    {
        private static readonly Action<string, AppLogLevel> NoLog = (_, _) => { };

        [Fact]
        public async Task Retries_429_and_honours_retry_after()
        {
            var handler = new StubHandler(
                () =>
                {
                    var tooMany = new HttpResponseMessage((HttpStatusCode)429);
                    tooMany.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                    return tooMany;
                },
                () => Json(HttpStatusCode.OK, "{\"ok\":true}"));

            var delays = new List<TimeSpan>();
            ApiHttpClient api = CreateApi(handler, maxRetries: 2, delays);

            ApiResponse result = await api.GetStringAsync("https://example.test/a");

            Assert.True(result.IsSuccess);
            Assert.Equal(2, handler.Calls);
            Assert.Equal(TimeSpan.FromSeconds(2), Assert.Single(delays));
        }

        [Fact]
        public async Task Retries_transient_server_errors_up_to_the_limit()
        {
            var handler = new StubHandler(
                () => Status(HttpStatusCode.InternalServerError),
                () => Status(HttpStatusCode.ServiceUnavailable),
                () => Json(HttpStatusCode.OK, "{}"));

            var delays = new List<TimeSpan>();
            ApiHttpClient api = CreateApi(handler, maxRetries: 2, delays);

            ApiResponse result = await api.GetStringAsync("https://example.test/a");

            Assert.True(result.IsSuccess);
            Assert.Equal(3, handler.Calls);
            Assert.Equal(2, delays.Count);
        }

        [Fact]
        public async Task Returns_the_final_error_response_after_exhausting_retries()
        {
            var handler = new StubHandler(
                () => Status(HttpStatusCode.BadGateway),
                () => Status(HttpStatusCode.BadGateway));

            var delays = new List<TimeSpan>();
            ApiHttpClient api = CreateApi(handler, maxRetries: 1, delays);

            ApiResponse result = await api.GetStringAsync("https://example.test/a");

            Assert.Equal(HttpStatusCode.BadGateway, result.StatusCode);
            Assert.False(result.IsSuccess);
            Assert.Equal(2, handler.Calls);
            Assert.Single(delays);
            Assert.Throws<HttpRequestException>(() => result.EnsureSuccess());
        }

        [Fact]
        public async Task Does_not_retry_permanent_errors()
        {
            var handler = new StubHandler(() => Status(HttpStatusCode.NotFound));
            var delays = new List<TimeSpan>();
            ApiHttpClient api = CreateApi(handler, maxRetries: 2, delays);

            ApiResponse result = await api.GetStringAsync("https://example.test/a");

            Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
            Assert.Equal(1, handler.Calls);
            Assert.Empty(delays);
        }

        [Fact]
        public async Task Retries_network_exceptions()
        {
            var handler = new StubHandler(
                () => throw new HttpRequestException("connection reset"),
                () => Json(HttpStatusCode.OK, "{\"ok\":true}"));

            var delays = new List<TimeSpan>();
            ApiHttpClient api = CreateApi(handler, maxRetries: 1, delays);

            ApiResponse result = await api.GetStringAsync("https://example.test/a");

            Assert.True(result.IsSuccess);
            Assert.Equal(2, handler.Calls);
            Assert.Single(delays);
        }

        [Fact]
        public async Task Deserializes_json_with_web_defaults()
        {
            var handler = new StubHandler(
                () => Json(HttpStatusCode.OK, "{\"data\":[{\"mal_id\":7,\"title\":\"Frieren\"}]}"));

            ApiHttpClient api = CreateApi(handler, maxRetries: 0, new List<TimeSpan>());

            JikanEpisodeListResponse? parsed =
                await api.GetFromJsonAsync<JikanEpisodeListResponse>("https://example.test/a");

            Assert.NotNull(parsed);
            Assert.Single(parsed!.Data);
            Assert.Equal(7, parsed.Data[0].EpisodeId);
            Assert.Equal("Frieren", parsed.Data[0].Title);
        }

        [Fact]
        public async Task Applies_the_request_gate_to_every_attempt()
        {
            var handler = new StubHandler(
                () => Json(HttpStatusCode.OK, "{}"),
                () => Json(HttpStatusCode.OK, "{}"),
                () => Json(HttpStatusCode.OK, "{}"));

            var throttle = new ApiThrottle(2, TimeSpan.FromMilliseconds(300));
            var api = new ApiHttpClient(NoLog, new IRequestGate[] { throttle }, new HttpClient(handler), 0, null);

            var stopwatch = Stopwatch.StartNew();
            await api.GetStringAsync("https://example.test/a");
            await api.GetStringAsync("https://example.test/b");
            stopwatch.Stop();
            Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(300));

            stopwatch.Restart();
            await api.GetStringAsync("https://example.test/c");
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(200),
                $"Third request should wait for the gate, took {stopwatch.ElapsedMilliseconds} ms.");
        }

        private static ApiHttpClient CreateApi(
            HttpMessageHandler handler,
            int maxRetries,
            List<TimeSpan> delays) =>
            new(NoLog,
                null,
                new HttpClient(handler),
                maxRetries,
                (delay, _) =>
                {
                    delays.Add(delay);
                    return Task.CompletedTask;
                });

        private static HttpResponseMessage Json(HttpStatusCode statusCode, string body) =>
            new(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };

        private static HttpResponseMessage Status(HttpStatusCode statusCode) =>
            new(statusCode);

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Queue<Func<HttpResponseMessage>> _responses = new();

            public StubHandler(params Func<HttpResponseMessage>[] responses)
            {
                foreach (Func<HttpResponseMessage> response in responses)
                    _responses.Enqueue(response);
            }

            public int Calls { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                Calls++;

                if (_responses.Count == 0)
                    throw new InvalidOperationException("No stub responses left.");

                return Task.FromResult(_responses.Dequeue()());
            }
        }
    }
}
