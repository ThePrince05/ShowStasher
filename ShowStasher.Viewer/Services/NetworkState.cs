using System;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Cheap "is there any network at all" probe. It is only a fast-path hint
    /// (an interface being up does not guarantee internet), so callers still
    /// combine it with the request circuit breakers in <see cref="TmdbClient"/>
    /// and <see cref="PosterCacheService"/>.
    ///
    /// <see cref="ProbeAsync"/> is run once during startup: a machine can have a
    /// live Wi-Fi/Ethernet interface with no route to the internet (captive
    /// portal, dead uplink). Without this check the loading screen would wait
    /// out a full HTTP connect/retry timeout per request before the circuit
    /// breakers open. When the probe fails, <see cref="IsOnline"/> is false and
    /// all network work is skipped (cached artwork/metadata still render); after
    /// a short cooldown IsOnline tentatively returns true again so a later
    /// request can recover if connectivity came back mid-session.
    /// </summary>
    public static class NetworkState
    {
        private const string ProbeHost = "api.themoviedb.org";
        private const int ProbePort = 443;
        private static readonly TimeSpan OfflineCooldown = TimeSpan.FromSeconds(45);

        private static int _online = 1;
        private static long _probeTicks;

        public static bool IsNetworkAvailable()
        {
            try { return NetworkInterface.GetIsNetworkAvailable(); }
            catch { return true; }
        }

        /// <summary>
        /// False when the interface is down, or when the startup probe failed
        /// and the cooldown has not elapsed yet. True before any probe.
        /// </summary>
        public static bool IsOnline
        {
            get
            {
                if (!IsNetworkAvailable()) return false;
                if (Volatile.Read(ref _online) == 1) return true;
                long probed = Interlocked.Read(ref _probeTicks);
                if (probed == 0) return true;
                return DateTime.UtcNow.Ticks - probed > OfflineCooldown.Ticks;
            }
        }

        /// <summary>
        /// Opens (and immediately closes) one TCP connection to the metadata API
        /// with a short timeout. Records the result for <see cref="IsOnline"/>.
        /// Never throws.
        /// </summary>
        public static async Task<bool> ProbeAsync(int timeoutMilliseconds = 2500)
        {
            Interlocked.Exchange(ref _probeTicks, DateTime.UtcNow.Ticks);
            if (!IsNetworkAvailable())
            {
                Volatile.Write(ref _online, 0);
                return false;
            }
            try
            {
                using var timeout = new CancellationTokenSource(Math.Max(500, timeoutMilliseconds));
                using var client = new TcpClient();
                await client.ConnectAsync(ProbeHost, ProbePort, timeout.Token).ConfigureAwait(false);
                Volatile.Write(ref _online, 1);
                return true;
            }
            catch
            {
                Volatile.Write(ref _online, 0);
                return false;
            }
        }
    }
}
