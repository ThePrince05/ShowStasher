using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ShowStasher.MVVM.Models;
using static ShowStasher.MVVM.ViewModels.MainViewModel;

namespace ShowStasher.Services
{
    public sealed class WatchFolderErrorEventArgs : EventArgs
    {
        public WatchFolderErrorEventArgs(string message)
        {
            Message = message;
        }

        public string Message { get; }
    }

    /// <summary>
    /// Monitors a source folder using FileSystemWatcher and automatically organizes
    /// new video arrivals as they appear on disk.
    /// </summary>
    public sealed class WatchFolderService : IDisposable
    {
        // The same file often raises Created and Renamed (e.g. ".part" → ".mkv"),
        // so identical paths are ignored for a short window.
        private static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan SettleInterval = TimeSpan.FromMilliseconds(500);

        // A large file can keep growing for a while; give it ~45 seconds to settle.
        private const int SettleChecks = 90;

        private readonly Action<string, AppLogLevel> _log;
        private readonly Func<Task<FileOrganizerService?>> _organizerFactory;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _pendingLock = new();
        private readonly Dictionary<string, DateTime> _pending = new(StringComparer.OrdinalIgnoreCase);

        private FileSystemWatcher? _watcher;
        private CancellationTokenSource? _cts;
        private string? _sourcePath;
        private string? _destinationPath;
        private volatile bool _isOfflineMode;
        private volatile bool _isRunning;
        private volatile bool _ignoreDestinationSubtree;
        private int _organizedCount;
        private bool _disposed;

        public bool IsRunning => _isRunning;

        public string? SourcePath => _sourcePath;

        public string? DestinationPath => _destinationPath;

        public int OrganizedCount => _organizedCount;

        /// <summary>Raised once for every file that was successfully moved.</summary>
        public event EventHandler? FileOrganized;

        /// <summary>Raised when a watch-folder organization run starts, so the UI can show progress.</summary>
        public event EventHandler? TransferStarted;

        /// <summary>Raised when a watch-folder organization run ends, whether it moved, skipped or failed.</summary>
        public event EventHandler? TransferFinished;

        /// <summary>Raised with the overall percent complete of a watch-folder run.</summary>
        public event EventHandler<int>? TransferProgressChanged;

        /// <summary>Raised for every per-file status update of a watch-folder run.</summary>
        public event EventHandler<FileStatusUpdate>? TransferStatusChanged;

        /// <summary>Raised when the watcher cannot recover and has to stop.</summary>
        public event EventHandler<WatchFolderErrorEventArgs>? Failed;

        public WatchFolderService(Action<string, AppLogLevel> log, Func<Task<FileOrganizerService?>> organizerFactory)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _organizerFactory = organizerFactory ?? throw new ArgumentNullException(nameof(organizerFactory));
        }

        /// <summary>
        /// Starts watching. Returns false (and logs why) when the folders are missing
        /// or when the watcher could not be created, so the UI can switch itself back off.
        /// </summary>
        public bool Start(string sourcePath, string destinationPath, bool isOfflineMode)
        {
            if (_disposed)
                return false;

            // A start always replaces the current watcher, even when the new folders
            // are invalid — otherwise a stale watcher would keep running.
            Stop(announce: false);

            string? source = NormalizeFolder(sourcePath);
            string? destination = NormalizeFolder(destinationPath);

            if (source == null)
            {
                _log("Watch Folder needs an existing source folder.", AppLogLevel.Warning);
                return false;
            }

            if (destination == null)
            {
                _log("Watch Folder needs an existing destination folder.", AppLogLevel.Warning);
                return false;
            }

            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                _log("Watch Folder needs different source and destination folders, otherwise organized files would be picked up again.", AppLogLevel.Warning);
                return false;
            }

            _sourcePath = source;
            _destinationPath = destination;
            _isOfflineMode = isOfflineMode;
            _ignoreDestinationSubtree = IsUnderFolder(destination, source);
            _cts = new CancellationTokenSource();

            if (!TryStartWatcher(out string? error))
            {
                _cts.Dispose();
                _cts = null;
                _isRunning = false;
                _log($"Watch Folder could not start: {error}", AppLogLevel.Error);
                return false;
            }

            _isRunning = true;
            _log($"Watch Folder started on '{source}' → '{destination}'.", AppLogLevel.Success);
            return true;
        }

        /// <summary>Keeps the watcher in sync when Offline mode is toggled at runtime.</summary>
        public void UpdateOfflineMode(bool isOfflineMode) => _isOfflineMode = isOfflineMode;

        public void Stop() => Stop(announce: true);

        private void Stop(bool announce)
        {
            bool wasRunning = _isRunning;
            _isRunning = false;

            if (_cts != null)
            {
                try
                {
                    _cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already torn down by a previous Stop call.
                }

                _cts.Dispose();
                _cts = null;
            }

            FileSystemWatcher? watcher = _watcher;
            _watcher = null;

            if (watcher != null)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Created -= OnFileCreated;
                watcher.Renamed -= OnFileRenamed;
                watcher.Error -= OnWatcherError;
                watcher.Dispose();
            }

            if (wasRunning && announce)
                _log("Watch Folder stopped.", AppLogLevel.Info);
        }

        private bool TryStartWatcher(out string? error)
        {
            error = null;

            try
            {
                var watcher = new FileSystemWatcher(_sourcePath!)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                    InternalBufferSize = 64 * 1024
                };

                watcher.Created += OnFileCreated;
                watcher.Renamed += OnFileRenamed;
                watcher.Error += OnWatcherError;
                watcher.EnableRaisingEvents = true;

                _watcher = watcher;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void OnFileCreated(object sender, FileSystemEventArgs e) => Queue(e.FullPath);

        private void OnFileRenamed(object sender, RenamedEventArgs e) => Queue(e.FullPath);

        private void Queue(string filePath)
        {
            if (!_isRunning || _disposed)
                return;

            _ = QueueProcessAsync(filePath);
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            if (!_isRunning || _disposed)
                return;

            string reason = e.GetException()?.Message ?? "unknown error";
            _log($"Watch Folder watcher error ({reason}). Restarting...", AppLogLevel.Warning);

            FileSystemWatcher? watcher = _watcher;
            _watcher = null;

            if (watcher != null)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Created -= OnFileCreated;
                watcher.Renamed -= OnFileRenamed;
                watcher.Error -= OnWatcherError;
                watcher.Dispose();
            }

            if (TryStartWatcher(out string? error))
                return;

            _isRunning = false;
            Failed?.Invoke(this, new WatchFolderErrorEventArgs(error ?? reason));
        }

        private async Task QueueProcessAsync(string filePath)
        {
            if (!_isRunning)
                return;

            if (!DestinationPlanner.IsMediaFile(filePath) || ShouldSkip(filePath) || IsInsideDestination(filePath))
                return;

            CancellationToken token = _cts?.Token ?? CancellationToken.None;

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(filePath);
            }
            catch
            {
                return;
            }

            if (!TryMarkPending(fullPath))
                return;

            try
            {
                bool ready = await WaitForFileReadyAsync(fullPath, token).ConfigureAwait(false);
                if (!ready)
                {
                    if (!token.IsCancellationRequested)
                        _log($"Watch Folder gave up waiting for '{Path.GetFileName(fullPath)}' to finish copying.", AppLogLevel.Warning);
                    return;
                }

                await _gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (!_isRunning || !File.Exists(fullPath))
                        return;

                    FileOrganizerService? organizer = await _organizerFactory().ConfigureAwait(false);
                    string? destination = _destinationPath;

                    if (organizer == null || string.IsNullOrWhiteSpace(destination))
                    {
                        _log($"Watch folder could not organize '{Path.GetFileName(fullPath)}': organizer not ready.", AppLogLevel.Warning);
                        return;
                    }

                    _log($"Watch Folder detected new arrival: '{Path.GetFileName(fullPath)}'. Organizing...", AppLogLevel.Action);

                    var previewItem = new PreviewItem
                    {
                        SourcePath = fullPath,
                        IsFile = true,
                        IsChecked = true
                    };

                    // Bracket the run so the UI can show its progress bar and
                    // transfer row exactly like a manual Organize run. Without
                    // these callbacks the organizer worked silently.
                    TransferStarted?.Invoke(this, EventArgs.Empty);
                    try
                    {
                        OrganizationResult result = await organizer
                            .OrganizeFilesAsync(
                                new[] { previewItem },
                                destination,
                                _isOfflineMode,
                                progress: new InlineProgress<int>(percent =>
                                    TransferProgressChanged?.Invoke(this, percent)),
                                onStatus: update => TransferStatusChanged?.Invoke(this, update))
                            .ConfigureAwait(false);

                        if (result.Moved.Count > 0)
                        {
                            _organizedCount++;
                            FileOrganized?.Invoke(this, EventArgs.Empty);
                        }
                    }
                    finally
                    {
                        TransferFinished?.Invoke(this, EventArgs.Empty);
                    }
                }
                finally
                {
                    try
                    {
                        _gate.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Shutting down.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Watch Folder was switched off while the file was still settling.
            }
            catch (Exception ex)
            {
                _log($"Error auto-organizing watch folder file '{Path.GetFileName(fullPath)}': {ex.Message}", AppLogLevel.Error);
            }
        }

        /// <summary>
        /// Waits until the file has stopped growing and is no longer held open by
        /// the download client, so half-written videos are not organized.
        /// </summary>
        private static async Task<bool> WaitForFileReadyAsync(string path, CancellationToken token)
        {
            long lastLength = -1;
            int stableChecks = 0;

            for (int i = 0; i < SettleChecks; i++)
            {
                await Task.Delay(SettleInterval, token).ConfigureAwait(false);

                if (!File.Exists(path))
                    return false;

                long length;
                try
                {
                    length = new FileInfo(path).Length;
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                bool locked;
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.None);
                    locked = false;
                }
                catch (IOException)
                {
                    locked = true;
                }
                catch (UnauthorizedAccessException)
                {
                    locked = true;
                }

                if (!locked && length > 0 && length == lastLength)
                {
                    if (++stableChecks >= 2)
                        return true;
                }
                else
                {
                    stableChecks = 0;
                }

                lastLength = length;
            }

            return false;
        }

        private bool IsInsideDestination(string path)
        {
            if (!_ignoreDestinationSubtree)
                return false;

            string? destination = _destinationPath;
            if (string.IsNullOrWhiteSpace(destination))
                return false;

            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetFullPath(destination);

                if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    root += Path.DirectorySeparatorChar;

                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsUnderFolder(string path, string folder)
        {
            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetFullPath(folder);

                if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    root += Path.DirectorySeparatorChar;

                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool ShouldSkip(string path)
        {
            string name = Path.GetFileName(path);

            return string.IsNullOrEmpty(name)
                || name.StartsWith("~$", StringComparison.Ordinal)
                || name.StartsWith(".", StringComparison.Ordinal)
                || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase);
        }

        private bool TryMarkPending(string path)
        {
            lock (_pendingLock)
            {
                DateTime now = DateTime.UtcNow;

                if (_pending.TryGetValue(path, out DateTime seen) && now - seen < DuplicateWindow)
                    return false;

                if (_pending.Count > 512)
                {
                    var stale = new List<string>();
                    foreach (KeyValuePair<string, DateTime> entry in _pending)
                    {
                        if (now - entry.Value > DuplicateWindow)
                            stale.Add(entry.Key);
                    }

                    foreach (string key in stale)
                        _pending.Remove(key);
                }

                _pending[path] = now;
                return true;
            }
        }

        private static string? NormalizeFolder(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            try
            {
                string full = Path.GetFullPath(path.Trim());
                return Directory.Exists(full) ? full : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reports synchronously. Progress&lt;T&gt; would post asynchronously on
        /// watcher threads (no SynchronizationContext there), so its callbacks
        /// could be delivered after TransferFinished or out of order.
        /// </summary>
        private sealed class InlineProgress<T> : IProgress<T>
        {
            private readonly Action<T> _report;

            public InlineProgress(Action<T> report) => _report = report;

            public void Report(T value) => _report(value);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            Stop(announce: false);
            _gate.Dispose();
        }
    }
}
