using ShowStasher.Services;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ShowStasher.Tests
{
    public class ApiThrottleTests
    {
        [Fact]
        public async Task Allows_a_burst_up_to_the_limit()
        {
            var throttle = new ApiThrottle(3, TimeSpan.FromMilliseconds(400));

            var stopwatch = Stopwatch.StartNew();
            for (int i = 0; i < 3; i++)
                await throttle.WaitAsync();
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(300),
                $"Burst should not wait, took {stopwatch.ElapsedMilliseconds} ms.");
        }

        [Fact]
        public async Task Waits_when_the_window_is_full()
        {
            var throttle = new ApiThrottle(2, TimeSpan.FromMilliseconds(300));

            await throttle.WaitAsync();
            await throttle.WaitAsync();

            var stopwatch = Stopwatch.StartNew();
            await throttle.WaitAsync();
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(200),
                $"Third call should wait for the window, took {stopwatch.ElapsedMilliseconds} ms.");
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3),
                $"Third call waited far too long: {stopwatch.ElapsedMilliseconds} ms.");
        }

        [Fact]
        public async Task Sliding_window_lets_new_calls_through_after_the_period()
        {
            var throttle = new ApiThrottle(2, TimeSpan.FromMilliseconds(250));

            await throttle.WaitAsync();
            await throttle.WaitAsync();
            await Task.Delay(300);

            var stopwatch = Stopwatch.StartNew();
            await throttle.WaitAsync();
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(200),
                $"Window should be free again, took {stopwatch.ElapsedMilliseconds} ms.");
        }

        [Fact]
        public async Task Cancellation_is_observed_while_waiting()
        {
            var throttle = new ApiThrottle(1, TimeSpan.FromSeconds(5));
            await throttle.WaitAsync();

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throttle.WaitAsync(cts.Token));
        }

        [Fact]
        public void Rejects_invalid_limits()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ApiThrottle(0, TimeSpan.FromSeconds(1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ApiThrottle(1, TimeSpan.Zero));
        }
    }
}
