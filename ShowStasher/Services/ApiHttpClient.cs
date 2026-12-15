using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static ShowStasher.MVVM.ViewModels.MainViewModel;

namespace ShowStasher.Services
{
    /// <summary>A fully read HTTP response; the connection is already released.</summary>
    public sealed record ApiResponse(HttpStatusCode StatusCode, string Body)
    {
        public bool IsSuccess => (int)StatusCode is >= 200 and < 300;

        public void EnsureSuccess()
        {
            if (!IsSuccess)
                throw new HttpRequestException($"Request failed with {(int)StatusCode} ({StatusCode}).");
        }
    }

    /// <summary>
    /// One shared, connection-reusing HTTP client for metadata providers. Requests
    /// pass through the configured <see cref="IRequestGate"/>s (provider rate limits)
    /// and transient failures are retried with backoff, honouring Retry-After.
    /// </summary>
    public sealed class ApiHttpClient
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
        private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(15);
        private static readonly HttpClient SharedClient = CreateSharedClient();

        private readonly HttpClient _client;
        private readonly IReadOnlyList<IRequestGate> _gates;
        private readonly Action<string, AppLogLevel> _log;
        private readonly int _maxRetries;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        public ApiHttpClient(Action<string, AppLogLevel> log, params IRequestGate[] gates)
            : this(log, gates, null, 2, null)
        {
        }

        public ApiHttpClient(
            Action<string, AppLogLevel> log,
            IRequestGate[]? gates,
            HttpClient? client,
            int maxRetries,
            Func<TimeSpan, CancellationToken, Task>? delay)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _gates = gates ?? Array.Empty<IRequestGate>();
            _client = client ?? SharedClient;
            _maxRetries = Math.Max(0, maxRetries);
            _delay = delay ?? ((time, token) => Task.Delay(time, token));
        }

        public async Task<ApiResponse> GetStringAsync(string url, CancellationToken cancellationToken = default)
        {
            using HttpResponseMessage response = await SendWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ApiResponse(response.StatusCode, body);
        }

        public async Task<T?> GetFromJsonAsync<T>(string url, CancellationToken cancellationToken = default)
        {
            ApiResponse response = await GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccess();

            if (string.IsNullOrWhiteSpace(response.Body))
                return default;

            return JsonSerializer.Deserialize<T>(response.Body, JsonOptions);
        }

        public async Task<byte[]> GetByteArrayAsync(string url, CancellationToken cancellationToken = default)
        {
            using HttpResponseMessage response = await SendWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<HttpResponseMessage> SendWithRetryAsync(string url, CancellationToken cancellationToken)
        {
            for (int attempt = 0; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                foreach (IRequestGate gate in _gates)
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

                HttpResponseMessage response;

                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    response = await _client
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (HttpRequestException ex) when (attempt < _maxRetries)
                {
                    TimeSpan retryDelay = GetBackoff(attempt);
                    _log($"Request failed ({ex.Message}); retrying in {retryDelay.TotalMilliseconds:0} ms.", AppLogLevel.Warning);
                    await _delay(retryDelay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!IsTransient(response.StatusCode) || attempt >= _maxRetries)
                    return response;

                TimeSpan wait = GetRetryAfter(response) ?? GetBackoff(attempt);
                if (wait > MaxRetryAfter)
                    wait = MaxRetryAfter;
                if (wait < TimeSpan.Zero)
                    wait = TimeSpan.Zero;

                _log($"Server returned {(int)response.StatusCode} ({response.ReasonPhrase}); retrying in {wait.TotalMilliseconds:0} ms.", AppLogLevel.Warning);
                response.Dispose();
                await _delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }

        private static bool IsTransient(HttpStatusCode status) =>
            status is HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;

        private static TimeSpan GetBackoff(int attempt)
        {
            double milliseconds = 400 * Math.Pow(2, Math.Min(attempt, 4)) + Random.Shared.Next(0, 150);
            return TimeSpan.FromMilliseconds(milliseconds);
        }

        private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
        {
            RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;

            if (retryAfter?.Delta is TimeSpan delta)
                return delta;

            if (retryAfter?.Date is DateTimeOffset date)
            {
                TimeSpan wait = date - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }

            return null;
        }

        private static HttpClient CreateSharedClient()
        {
            var handler = new SocketsHttpHandler
            {
                // Rotate idle connections occasionally while keeping them alive so
                // repeated metadata calls skip the TCP/TLS handshake.
                PooledConnectionLifetime = TimeSpan.FromMinutes(15),
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                MaxConnectionsPerServer = 16
            };

            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            client.DefaultRequestHeaders.UserAgent.ParseAdd("ShowStasher/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return client;
        }
    }
}
