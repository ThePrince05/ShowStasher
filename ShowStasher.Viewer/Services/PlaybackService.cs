using System;
using System.Diagnostics;

namespace ShowStasher.Viewer.Services
{
    /// <summary>
    /// Playback always goes through the OS default player association (usually VLC).
    /// WPF MediaElement / browser &lt;video&gt; cannot reliably play MKV, so we never
    /// try to decode in-process. See SCHEMA §6.
    /// </summary>
    public static class PlaybackService
    {
        public static bool PlayFile(string path, Action<string, string> log)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Could not open '{path}': {ex.Message}", "ERROR");
                return false;
            }
        }

        public static bool OpenFolder(string folderPath, Action<string, string> log)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folderPath)) return false;
                Process.Start(new ProcessStartInfo(folderPath) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Could not open folder '{folderPath}': {ex.Message}", "ERROR");
                return false;
            }
        }

        public static bool OpenUrl(string url, Action<string, string> log)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(url)) return false;
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Could not open url: {ex.Message}", "ERROR");
                return false;
            }
        }
    }
}
