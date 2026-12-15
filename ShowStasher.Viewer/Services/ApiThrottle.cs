using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// A request gate slows down calls to one API host. Implementations must be safe
    /// to call from multiple threads.
    /// </summary>
    public interface IRequestGate
    {
        Task WaitAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Sliding-window rate limit: at most <c>maxRequests</c> calls in any
    /// <c>window</c> period. Used to stay inside provider limits instead of
    /// relying on a fixed delay between calls.
    /// </summary>
    public sealed class ApiThrottle : IRequestGate
    {
        private readonly int _maxRequests;
        private readonly long _windowMilliseconds;
        private readonly Queue<long> _sent = new();
        private readonly SemaphoreSlim _gate = new(1, 1);

        public ApiThrottle(int maxRequests, TimeSpan window)
        {
            if (maxRequests < 1)
                throw new ArgumentOutOfRangeException(nameof(maxRequests));

            if (window <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(window));

            _maxRequests = maxRequests;
            _windowMilliseconds = (long)window.TotalMilliseconds;
        }

        public async Task WaitAsync(CancellationToken cancellationToken = default)
        {
            while (true)
            {
                TimeSpan delay;

                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    // Monotonic clock: a system time change must not stall or burst calls.
                    long now = Environment.TickCount64;

                    while (_sent.Count > 0 && now - _sent.Peek() >= _windowMilliseconds)
                        _sent.Dequeue();

                    if (_sent.Count < _maxRequests)
                    {
                        _sent.Enqueue(now);
                        return;
                    }

                    delay = TimeSpan.FromMilliseconds(_windowMilliseconds - (now - _sent.Peek()));
                }
                finally
                {
                    _gate.Release();
                }

                // Never spin; even a fully elapsed window needs one scheduler tick.
                if (delay < TimeSpan.FromMilliseconds(1))
                    delay = TimeSpan.FromMilliseconds(1);

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
