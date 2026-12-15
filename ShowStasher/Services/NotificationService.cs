using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ShowStasher.Services
{
    /// <summary>
    /// Shows a Windows tray notification when a batch finishes, so the user can
    /// leave the app in the background and still know when it is done.
    /// </summary>
    public static class NotificationService
    {
        private static NotifyIcon? _trayIcon;
        private static CancellationTokenSource? _hideCts;

        public static void Notify(string title, string message)
        {
            try
            {
                _trayIcon ??= CreateTrayIcon();

                _trayIcon.Visible = true;
                _trayIcon.BalloonTipTitle = title;
                _trayIcon.BalloonTipText = message;
                _trayIcon.BalloonTipIcon = ToolTipIcon.Info;
                _trayIcon.ShowBalloonTip(5000);

                _ = HideTrayIconLaterAsync();
            }
            catch
            {
                // Notifications are a convenience; never break a finished run over one.
            }
        }

        private static NotifyIcon CreateTrayIcon()
        {
            return new NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Information,
                Text = "ShowStasher"
            };
        }

        /// <summary>Hides the tray icon again once the balloon has had time to appear.</summary>
        private static async Task HideTrayIconLaterAsync()
        {
            _hideCts?.Cancel();
            _hideCts = new CancellationTokenSource();
            CancellationToken token = _hideCts.Token;

            try
            {
                await Task.Delay(6000, token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            if (_trayIcon != null)
                _trayIcon.Visible = false;
        }

        public static void Dispose()
        {
            _hideCts?.Cancel();
            _hideCts?.Dispose();
            _hideCts = null;

            if (_trayIcon == null)
                return;

            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }
}
