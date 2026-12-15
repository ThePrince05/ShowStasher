using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.MVVM.Models;
using ShowStasher.MVVM.Views;
using ShowStasher.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using Clipboard = System.Windows.Clipboard;
using Application = System.Windows.Application;

namespace ShowStasher.MVVM.ViewModels
{
    public partial class MainViewModel : ObservableObject
    {
        private const int MaxRecentFolders = 6;
        private const string RecentSourceKey = "RecentSourceFolders";
        private const string RecentDestinationKey = "RecentDestinationFolders";

        private FileOrganizerService? _fileOrganizerService;
        private MetadataSelectionService? _selectionService;
        private readonly SqliteDbService _dbService;
        private readonly OrganizationOptions _options = new();
        private CancellationTokenSource? _cts;
        private readonly List<MoveHistory> _lastBatch = new();
        private bool _settingsLoaded;
        private CancellationTokenSource? _templateSaveCts;
        private WatchFolderService? _watchFolderService;
        private int _watchOrganizedCount;
        private bool _isWatchTransferActive;
        private bool _isShuttingDown;

        [ObservableProperty] private bool isWatchFolderActive;

        /// <summary>Second line shown inside the Watch Folder toggle.</summary>
        public string WatchFolderDetail =>
            !IsWatchFolderActive
                ? "Auto-organize new files"
                : _watchOrganizedCount == 0
                    ? "Monitoring for new files"
                    : $"{_watchOrganizedCount} file{(_watchOrganizedCount == 1 ? "" : "s")} organized";

        /// <summary>Explains what Watch Folder does and which folders it is using.</summary>
        public string WatchFolderTooltip
        {
            get
            {
                string state = IsWatchFolderActive
                    ? "New videos are organized into the destination automatically as they arrive."
                    : "Turn this on to organize new videos automatically as they arrive.";

                if (string.IsNullOrWhiteSpace(SourcePath) || string.IsNullOrWhiteSpace(DestinationPath))
                    return $"Watch Folder\n\n{state}\n\nSelect a source and destination folder first.";

                return $"Watch Folder\n\n{state}\n\nSource: {SourcePath}\nDestination: {DestinationPath}";
            }
        }

        private readonly Serilog.ILogger _logger = new Serilog.LoggerConfiguration()
            .CreateLogger();

        [ObservableProperty] private string sourcePath;
        [ObservableProperty] private string destinationPath;
        [ObservableProperty] private string statusMessage;
        [ObservableProperty] private string statusColor = "#94A3B8";
        [ObservableProperty]
        private LogEntry? selectedLogMessage;

        [ObservableProperty] private bool isOfflineMode;
        [ObservableProperty] private bool notificationsEnabled = true;
        [ObservableProperty] private int progress;
        [ObservableProperty] private bool isBusy;

        // Organization settings (templates + conflicts)
        [ObservableProperty] private string movieFolderTemplate = OrganizationOptions.DefaultMovieFolderTemplate;
        [ObservableProperty] private string seriesFolderTemplate = OrganizationOptions.DefaultSeriesFolderTemplate;
        [ObservableProperty] private string movieFileTemplate = OrganizationOptions.DefaultMovieFileTemplate;
        [ObservableProperty] private string seriesFileTemplate = OrganizationOptions.DefaultSeriesFileTemplate;
        [ObservableProperty] private ConflictPolicyOption? selectedConflictPolicy;
        [ObservableProperty] private string templateValidationMessage = string.Empty;
        [ObservableProperty] private bool hasTemplateError;
        [ObservableProperty] private string savedMatchesSummary = "No saved matches.";

        // Transfer list state
        [ObservableProperty] private bool hasTransfers;
        [ObservableProperty] private bool hasFailures;
        [ObservableProperty] private bool isUndoAvailable;
        [ObservableProperty] private string transfersSummary = string.Empty;

        // UI Bindings for the button
        [ObservableProperty] private System.Windows.Media.Brush actionButtonColor = (SolidColorBrush)new BrushConverter().ConvertFrom("#FF3B82F6"); // Default Blue
        [ObservableProperty] private string actionButtonText = "ORGANIZE FILES";
        [ObservableProperty] private string actionIconPath = "/Assets/SVG/play.svg";

        // State trackers
        private bool _isPaused;
        public bool IsPaused
        {
            get => _isPaused;
            set => SetProperty(ref _isPaused, value);
        }

        private bool _isOrganizing;
        public bool IsOrganizing
        {
            get => _isOrganizing;
            set => SetProperty(ref _isOrganizing, value);
        }

        public ObservableCollection<LogEntry> LogMessages { get; } = new();
        public ObservableCollection<LogEntry> SelectedLogMessages { get; } = new();
        public ObservableCollection<TransferFile> TransferFiles { get; } = new();
        public ObservableCollection<string> RecentSourceFolders { get; } = new();
        public ObservableCollection<string> RecentDestinationFolders { get; } = new();
        public ObservableCollection<MetadataMatch> SavedMatches { get; } = new();

        public IReadOnlyList<ConflictPolicyOption> ConflictPolicyOptions { get; } = new List<ConflictPolicyOption>
        {
            new ConflictPolicyOption(
                ConflictPolicy.Skip,
                "Skip existing",
                "Leave the file already in the library and mark the incoming file as skipped."),
            new ConflictPolicyOption(
                ConflictPolicy.Overwrite,
                "Overwrite existing",
                "Replace the file in the library. The replaced file cannot be recovered by Undo."),
            new ConflictPolicyOption(
                ConflictPolicy.Rename,
                "Keep both (rename)",
                "Add a number to the incoming file, e.g. '01 - Pilot (2).mkv'.")
        };

        public string AppVersion
        {
            get
            {
                Version? version = Assembly.GetExecutingAssembly().GetName().Version;
                return version == null
                    ? "V1.0.0 STABLE"
                    : $"V{version.Major}.{version.Minor}.{version.Build} STABLE";
            }
        }

        public MainViewModel()
        {
            _dbService = new SqliteDbService(Log);
            SelectedConflictPolicy = ConflictPolicyOptions[0];

            Task.Run(async () =>
            {
                string tmdbApiKey = await EnsureTmdbApiKeyAsync();

                // 1. Fetch the last used paths from the settings database table
                string? savedSource = await _dbService.GetSettingAsync("LastSourcePath");
                string? savedDest = await _dbService.GetSettingAsync("LastDestinationPath");
                string? savedOffline = await _dbService.GetSettingAsync("OfflineMode");
                string? savedNotifications = await _dbService.GetSettingAsync("CompletionNotifications");
                string? savedMovieFolder = await _dbService.GetSettingAsync("TemplateMovieFolder");
                string? savedSeriesFolder = await _dbService.GetSettingAsync("TemplateSeriesFolder");
                string? savedMovieFile = await _dbService.GetSettingAsync("TemplateMovieFile");
                string? savedSeriesFile = await _dbService.GetSettingAsync("TemplateSeriesFile");
                string? savedConflictPolicy = await _dbService.GetSettingAsync("ConflictPolicy");
                var recentsSource = await LoadRecentFoldersAsync(RecentSourceKey);
                var recentsDestination = await LoadRecentFoldersAsync(RecentDestinationKey);

                bool offlineMode = bool.TryParse(savedOffline, out bool offlineValue) && offlineValue;
                bool notifications = !bool.TryParse(savedNotifications, out bool notificationsValue) || notificationsValue;
                ConflictPolicy conflictPolicy = Enum.TryParse(savedConflictPolicy, ignoreCase: true, out ConflictPolicy parsedPolicy)
                    ? parsedPolicy
                    : ConflictPolicy.Skip;

                Application.Current.Dispatcher.Invoke(() =>
                {
                    InitializeServices(tmdbApiKey);

                    // 2. Assign the loaded paths to your properties on the UI thread
                    if (!string.IsNullOrEmpty(savedSource)) SourcePath = savedSource;
                    if (!string.IsNullOrEmpty(savedDest)) DestinationPath = savedDest;

                    IsOfflineMode = offlineMode;
                    NotificationsEnabled = notifications;

                    MovieFolderTemplate = string.IsNullOrWhiteSpace(savedMovieFolder)
                        ? OrganizationOptions.DefaultMovieFolderTemplate : savedMovieFolder;
                    SeriesFolderTemplate = string.IsNullOrWhiteSpace(savedSeriesFolder)
                        ? OrganizationOptions.DefaultSeriesFolderTemplate : savedSeriesFolder;
                    MovieFileTemplate = string.IsNullOrWhiteSpace(savedMovieFile)
                        ? OrganizationOptions.DefaultMovieFileTemplate : savedMovieFile;
                    SeriesFileTemplate = string.IsNullOrWhiteSpace(savedSeriesFile)
                        ? OrganizationOptions.DefaultSeriesFileTemplate : savedSeriesFile;

                    SelectedConflictPolicy = ConflictPolicyOptions.FirstOrDefault(o => o.Value == conflictPolicy)
                        ?? ConflictPolicyOptions[0];

                    _settingsLoaded = true;
                    ValidateTemplates();

                    foreach (string path in recentsSource) RecentSourceFolders.Add(path);
                    foreach (string path in recentsDestination) RecentDestinationFolders.Add(path);
                });
            });
        }

        public class LogEntry
        {
            public string Timestamp { get; set; }
            public string Level { get; set; }
            public string Message { get; set; }

            public string LevelColor { get; set; }   // <-- string instead of Brush
            public string Icon { get; set; }
        }

        private void SetStatusMessage(string message, string color = "#94A3B8")
        {
            StatusMessage = $"Status: {message}";
            StatusColor = color;
        }

        // ------------------------------------------------------------------
        // Recent folders / drag & drop entry points
        // ------------------------------------------------------------------

        public async Task ApplySourcePathAsync(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                SetStatusMessage("That source folder does not exist.", "#F87171");
                return;
            }

            SourcePath = path;
            Log("Selected source folder: " + SourcePath);
            await _dbService.SaveOrUpdateSettingAsync("LastSourcePath", SourcePath);
            await RememberRecentFolderAsync(RecentSourceFolders, RecentSourceKey, SourcePath);
        }

        public async Task ApplyDestinationPathAsync(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                SetStatusMessage("That destination folder does not exist.", "#F87171");
                return;
            }

            DestinationPath = path;
            Log("Selected destination folder: " + DestinationPath);
            await _dbService.SaveOrUpdateSettingAsync("LastDestinationPath", DestinationPath);
            await RememberRecentFolderAsync(RecentDestinationFolders, RecentDestinationKey, DestinationPath);
        }

        private async Task RememberRecentFolderAsync(ObservableCollection<string> recents, string settingKey, string path)
        {
            var stale = recents.FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (stale != null)
                recents.Remove(stale);

            recents.Insert(0, path);

            while (recents.Count > MaxRecentFolders)
                recents.RemoveAt(recents.Count - 1);

            await _dbService.SaveOrUpdateSettingAsync(settingKey, string.Join("|", recents));
        }

        private async Task<List<string>> LoadRecentFoldersAsync(string settingKey)
        {
            string? stored = await _dbService.GetSettingAsync(settingKey);
            if (string.IsNullOrWhiteSpace(stored))
                return new List<string>();

            return stored
                .Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxRecentFolders)
                .ToList();
        }

        [RelayCommand]
        private async Task ClearRecentFoldersAsync()
        {
            RecentSourceFolders.Clear();
            RecentDestinationFolders.Clear();
            await _dbService.SaveOrUpdateSettingAsync(RecentSourceKey, string.Empty);
            await _dbService.SaveOrUpdateSettingAsync(RecentDestinationKey, string.Empty);
            SetStatusMessage("Cleared recent folders.");
        }

        partial void OnIsWatchFolderActiveChanged(bool value)
        {
            if (_isShuttingDown)
                return;

            if (value)
            {
                if (!Directory.Exists(SourcePath) || !Directory.Exists(DestinationPath))
                {
                    IsWatchFolderActive = false;
                    SetStatusMessage("Watch Folder needs an existing source and destination folder.", "#F87171");
                    return;
                }

                if (_watchFolderService == null)
                {
                    _watchFolderService = new WatchFolderService(Log, async () => _fileOrganizerService);
                    _watchFolderService.FileOrganized += OnWatchFolderFileOrganized;
                    _watchFolderService.Failed += OnWatchFolderFailed;
                    _watchFolderService.TransferStarted += OnWatchTransferStarted;
                    _watchFolderService.TransferFinished += OnWatchTransferFinished;
                    _watchFolderService.TransferProgressChanged += OnWatchTransferProgressChanged;
                    _watchFolderService.TransferStatusChanged += OnWatchTransferStatusChanged;
                }

                _watchOrganizedCount = 0;

                if (!_watchFolderService.Start(SourcePath, DestinationPath, IsOfflineMode))
                {
                    IsWatchFolderActive = false;
                    SetStatusMessage("Watch Folder could not start — see the log for details.", "#F87171");
                    return;
                }

                SetStatusMessage($"Watch Folder active — monitoring '{SourcePath}' for new arrivals.", "#34D399");
            }
            else
            {
                _watchFolderService?.Stop();
                SetStatusMessage("Watch Folder stopped.");
            }

            OnPropertyChanged(nameof(WatchFolderDetail));
            OnPropertyChanged(nameof(WatchFolderTooltip));
        }

        partial void OnSourcePathChanged(string value)
        {
            OnPropertyChanged(nameof(WatchFolderTooltip));
            RestartWatchFolderIfActive();
        }

        partial void OnDestinationPathChanged(string value)
        {
            OnPropertyChanged(nameof(WatchFolderTooltip));
            RestartWatchFolderIfActive();
        }

        private void RestartWatchFolderIfActive()
        {
            if (!IsWatchFolderActive || _watchFolderService == null)
                return;

            if (!_watchFolderService.Start(SourcePath, DestinationPath, IsOfflineMode))
            {
                IsWatchFolderActive = false;
                SetStatusMessage("Watch Folder stopped — the selected folders are not valid.", "#F87171");
                return;
            }

            SetStatusMessage($"Watch Folder active — monitoring '{SourcePath}' for new arrivals.", "#34D399");
        }

        private void OnWatchFolderFileOrganized(object? sender, EventArgs e)
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsWatchFolderActive)
                        return;

                    _watchOrganizedCount++;
                    OnPropertyChanged(nameof(WatchFolderDetail));
                    SetStatusMessage(
                        $"Watch Folder organized {_watchOrganizedCount} file{(_watchOrganizedCount == 1 ? "" : "s")} automatically.",
                        "#34D399");
                }));
            }
            catch (InvalidOperationException)
            {
                // The app is shutting down; nothing to update.
            }
        }

        private void OnWatchFolderFailed(object? sender, WatchFolderErrorEventArgs e)
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    IsWatchFolderActive = false;
                    SetStatusMessage($"Watch Folder stopped: {e.Message}", "#F87171");
                }));
            }
            catch (InvalidOperationException)
            {
                // The app is shutting down; nothing to update.
            }
        }

        // Watch-folder runs come in on watcher/organizer threads, so every
        // handler marshals to the UI thread before touching bound state.
        // Invoke (not BeginInvoke) keeps Started -> status/progress -> Finished
        // in the order the organizer raised them.
        private void OnWatchTransferStarted(object? sender, EventArgs e)
        {
            DispatchToUi(() =>
            {
                _isWatchTransferActive = true;

                if (!IsOrganizing)
                {
                    IsBusy = true;
                    Progress = 0;
                }
            });
        }

        private void OnWatchTransferProgressChanged(object? sender, int percent)
        {
            DispatchToUi(() =>
            {
                if (_isWatchTransferActive && !IsOrganizing)
                {
                    IsBusy = true;
                    Progress = percent;
                }
            });
        }

        private void OnWatchTransferStatusChanged(object? sender, FileStatusUpdate update)
        {
            // Appends a new row for each arrival, so successive watch-folder
            // files accumulate in the transfer panel instead of replacing it.
            DispatchToUi(() => ApplyFileStatus(update));
        }

        private void OnWatchTransferFinished(object? sender, EventArgs e)
        {
            DispatchToUi(() =>
            {
                _isWatchTransferActive = false;

                // Never hide the progress bar of a manual run still in flight.
                if (!IsOrganizing)
                    IsBusy = false;
            });
        }

        private static void DispatchToUi(Action action)
        {
            try
            {
                System.Windows.Threading.Dispatcher? dispatcher = Application.Current?.Dispatcher;

                if (dispatcher == null)
                    return;

                if (dispatcher.CheckAccess())
                    action();
                else
                    dispatcher.Invoke(action);
            }
            catch (InvalidOperationException)
            {
                // The app is shutting down; nothing to update.
            }
        }

        partial void OnIsOfflineModeChanged(bool value)
        {
            _watchFolderService?.UpdateOfflineMode(value);
            _ = PersistSettingAsync("OfflineMode", value ? "true" : "false");
        }

        partial void OnNotificationsEnabledChanged(bool value) =>
            _ = PersistSettingAsync("CompletionNotifications", value ? "true" : "false");

        private async Task PersistSettingAsync(string key, string value)
        {
            try
            {
                await _dbService.SaveOrUpdateSettingAsync(key, value);
            }
            catch (Exception ex)
            {
                Log($"Failed to save setting '{key}': {ex.Message}", AppLogLevel.Error);
            }
        }

        // ------------------------------------------------------------------
        // Templates, conflict policy and saved matches
        // ------------------------------------------------------------------

        partial void OnMovieFolderTemplateChanged(string value) => TemplateChanged();

        partial void OnSeriesFolderTemplateChanged(string value) => TemplateChanged();

        partial void OnMovieFileTemplateChanged(string value) => TemplateChanged();

        partial void OnSeriesFileTemplateChanged(string value) => TemplateChanged();

        partial void OnSelectedConflictPolicyChanged(ConflictPolicyOption? value)
        {
            if (value == null)
                return;

            _options.ConflictPolicy = value.Value;

            if (_settingsLoaded)
                _ = PersistSettingAsync("ConflictPolicy", value.Value.ToString());
        }

        private void TemplateChanged()
        {
            ValidateTemplates();

            if (!_settingsLoaded || HasTemplateError)
                return;

            // Debounce: the settings text boxes update on every keystroke, but only
            // the final value should be written (and logged).
            _templateSaveCts?.Cancel();
            _templateSaveCts = new CancellationTokenSource();
            _ = SaveTemplatesDebouncedAsync(_templateSaveCts.Token);
        }

        private async Task SaveTemplatesDebouncedAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(500, token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested)
                return;

            await PersistSettingAsync("TemplateMovieFolder", MovieFolderTemplate);
            await PersistSettingAsync("TemplateSeriesFolder", SeriesFolderTemplate);
            await PersistSettingAsync("TemplateMovieFile", MovieFileTemplate);
            await PersistSettingAsync("TemplateSeriesFile", SeriesFileTemplate);
        }

        private void ValidateTemplates()
        {
            var errors = new List<string>();

            void Check(string label, string template, bool isSeries)
            {
                string? error = DestinationPlanner.ValidateTemplate(template, isSeries);
                if (error != null)
                    errors.Add($"{label}: {error}");
            }

            Check("Movie folder", MovieFolderTemplate, isSeries: false);
            Check("Movie file", MovieFileTemplate, isSeries: false);
            Check("Series folder", SeriesFolderTemplate, isSeries: true);
            Check("Series file", SeriesFileTemplate, isSeries: true);

            TemplateValidationMessage = string.Join("  ", errors);
            HasTemplateError = errors.Count > 0;

            // The planner falls back to defaults for invalid templates, but the
            // options object should also never keep a broken template around.
            if (HasTemplateError)
                return;

            _options.MovieFolderTemplate = MovieFolderTemplate;
            _options.SeriesFolderTemplate = SeriesFolderTemplate;
            _options.MovieFileTemplate = MovieFileTemplate;
            _options.SeriesFileTemplate = SeriesFileTemplate;
        }

        [RelayCommand]
        private void ResetTemplates()
        {
            MovieFolderTemplate = OrganizationOptions.DefaultMovieFolderTemplate;
            SeriesFolderTemplate = OrganizationOptions.DefaultSeriesFolderTemplate;
            MovieFileTemplate = OrganizationOptions.DefaultMovieFileTemplate;
            SeriesFileTemplate = OrganizationOptions.DefaultSeriesFileTemplate;
            SetStatusMessage("Templates reset to defaults.");
        }

        [RelayCommand]
        private async Task LoadSavedMatchesAsync()
        {
            var matches = await _dbService.GetAllMetadataMatchesAsync();

            SavedMatches.Clear();
            foreach (MetadataMatch match in matches)
                SavedMatches.Add(match);

            RefreshSavedMatchesSummary();
        }

        [RelayCommand]
        private async Task DeleteSavedMatchAsync(MetadataMatch match)
        {
            if (match == null)
                return;

            await _dbService.DeleteMetadataMatchAsync(match.LookupKey, match.MediaType);
            _selectionService?.ClearSessionCache();
            SavedMatches.Remove(match);
            RefreshSavedMatchesSummary();
            SetStatusMessage($"Forgot saved match for '{match.DisplayName}'.");
        }

        [RelayCommand]
        private async Task ClearSavedMatchesAsync()
        {
            await _dbService.ClearMetadataMatchesAsync();
            _selectionService?.ClearSessionCache();
            SavedMatches.Clear();
            RefreshSavedMatchesSummary();
            SetStatusMessage("Cleared all saved matches. Titles will be searched again.");
        }

        private void RefreshSavedMatchesSummary()
        {
            SavedMatchesSummary = SavedMatches.Count == 0
                ? "No saved matches."
                : $"{SavedMatches.Count} saved match{(SavedMatches.Count == 1 ? "" : "es")}.";
        }

        [RelayCommand]
        private void CopyAllLogs()
        {
            if (LogMessages.Count > 0)
            {
                string allLogs = string.Join(
                    Environment.NewLine,
                    LogMessages.Select(x =>
                        $"{x.Timestamp} {x.Icon} {x.Level} {x.Message}")
                );
                Clipboard.SetText(allLogs);
                SetStatusMessage("Copied all logs to clipboard.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanCopySelectedLog))]
        private void CopySelectedLog()
        {
            if (SelectedLogMessages.Any())
            {
                var combined = string.Join(
                Environment.NewLine,
                SelectedLogMessages.Select(x =>
                    $"{x.Timestamp} {x.Icon} {x.Level} {x.Message}")
            );
                Clipboard.SetText(combined);
                SetStatusMessage("Copied selected logs to clipboard.");
            }
        }

        private bool CanCopySelectedLog() => SelectedLogMessages.Any();

        [RelayCommand]
        private void ClearLogs()
        {
            if (LogMessages.Count > 0)
            {
                LogMessages.Clear();
                SetStatusMessage("Logs cleared.");
            }
            else
            {
                SetStatusMessage("No logs to clear.");
            }
        }

        [RelayCommand]
        private async Task BrowseSource()
        {
            using var dialog = new FolderBrowserDialog();
            if (dialog.ShowDialog() == DialogResult.OK)
                await ApplySourcePathAsync(dialog.SelectedPath);
        }

        [RelayCommand]
        private async Task BrowseDestination()
        {
            using var dialog = new FolderBrowserDialog();
            if (dialog.ShowDialog() == DialogResult.OK)
                await ApplyDestinationPathAsync(dialog.SelectedPath);
        }

        // ------------------------------------------------------------------
        // Organize / preview
        // ------------------------------------------------------------------

        [RelayCommand(AllowConcurrentExecutions = true)]
        private async Task PreviewAndOrganizeAsync()
        {
            // 1. If already organizing, toggle Pause/Resume
            if (IsOrganizing)
            {
                TogglePause();
                return;
            }

            if (_fileOrganizerService == null)
            {
                SetStatusMessage("ShowStasher is still starting up. Try again in a moment.", "#FBBF24");
                return;
            }

            if (string.IsNullOrEmpty(SourcePath) || string.IsNullOrEmpty(DestinationPath))
            {
                SetStatusMessage("Please select both source and destination folders.", "#F87171");
                Log("Missing source or destination path.", AppLogLevel.Error);
                return;
            }

            if (string.Equals(
                    Path.GetFullPath(SourcePath).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(DestinationPath).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                SetStatusMessage("Source and destination must be different folders.", "#F87171");
                Log("Source and destination are the same folder.", AppLogLevel.Error);
                return;
            }

            SetStatusMessage("Preparing preview...", "#60A5FA");
            Log("Generating dry run preview...", AppLogLevel.Action);
            IsBusy = true;
            Progress = 0;

            try
            {
                var previewItems = await _fileOrganizerService.GetDryRunTreeAsync(SourcePath, IsOfflineMode, DestinationPath);

                if (previewItems == null || previewItems.Count == 0)
                {
                    SetStatusMessage("No media files were found to organize.", "#FBBF24");
                    Log("No valid files were found in the selected source folder.", AppLogLevel.Warning);
                    return;
                }

                var previewViewModel = new PreviewViewModel();
                previewViewModel.RootItems.Clear();
                foreach (var item in previewItems)
                    previewViewModel.RootItems.Add(item);

                var dialog = new PreviewDialog
                {
                    DataContext = previewViewModel,
                    Owner = Application.Current.MainWindow
                };

                previewViewModel.RequestClose = () => dialog.Close();

                var tcs = new TaskCompletionSource<IList<PreviewItem>>();
                previewViewModel.OnConfirm = _ =>
                {
                    var checkedFiles = previewViewModel.GetCheckedFiles(previewViewModel.RootItems);
                    tcs.TrySetResult(checkedFiles);
                };
                previewViewModel.OnCancel = () => tcs.TrySetResult(new List<PreviewItem>());

                dialog.ShowDialog();
                var selectedFilesToOrganize = await tcs.Task;

                if (selectedFilesToOrganize.Count == 0)
                {
                    SetStatusMessage("Organization canceled.");
                    Log("Organization canceled by user (no files selected).", AppLogLevel.Warning);
                    return;
                }

                TransferFiles.Clear();
                RefreshTransferSummary();

                await RunOrganizationAsync(selectedFilesToOrganize);
            }
            catch (Exception ex)
            {
                SetStatusMessage("Error occurred while preparing the preview.", "#F87171");
                Log($"Error during preview: {ex.Message}", AppLogLevel.Error);
            }
            finally
            {
                if (!IsOrganizing)
                    IsBusy = false;
            }
        }

        private async Task RunOrganizationAsync(IList<PreviewItem> filesToOrganize)
        {
            if (_fileOrganizerService == null)
                return;

            SetStatusMessage($"Organizing {filesToOrganize.Count} files...", "#60A5FA");
            Log($"Starting organization of {filesToOrganize.Count} files...", AppLogLevel.Action);

            var progressReporter = new Progress<int>(percent => Progress = percent);
            var statusReporter = new Progress<FileStatusUpdate>(ApplyFileStatus);

            IsOrganizing = true;
            IsPaused = false;
            IsBusy = true;
            Progress = 0;
            ActionButtonText = "PAUSE TRANSFER";
            ActionButtonColor = (SolidColorBrush)new BrushConverter().ConvertFrom("#EAB308"); // Yellow
            ActionIconPath = "/Assets/SVG/pause.svg";

            _cts = new CancellationTokenSource();

            try
            {
                OrganizationResult result = await _fileOrganizerService.OrganizeFilesAsync(
                    filesToOrganize,
                    DestinationPath,
                    IsOfflineMode,
                    progressReporter,
                    CheckPauseAsync,
                    _cts.Token,
                    update => ((IProgress<FileStatusUpdate>)statusReporter).Report(update));

                SetLastBatch(result.Moved);

                int moved = result.Moved.Count;
                int skipped = result.Skipped.Count;
                int failed = result.Failed.Count;

                if (failed > 0)
                {
                    SetStatusMessage(
                        $"Finished with {failed} failure(s) — {moved} moved, {skipped} skipped.",
                        "#F87171");
                    Log($"{failed} file(s) failed. Use 'Copy error report' for details.", AppLogLevel.Error);
                }
                else if (moved == 0 && skipped > 0)
                {
                    SetStatusMessage($"Nothing new to move — {skipped} file(s) skipped.", "#FBBF24");
                }
                else
                {
                    SetStatusMessage(
                        $"Done — {moved} file(s) moved, {skipped} skipped.",
                        "#34D399");
                }

                Log("Finished organizing selected files.", AppLogLevel.Success);

                if (NotificationsEnabled)
                {
                    string summary = failed > 0
                        ? $"{moved} moved, {skipped} skipped, {failed} failed."
                        : $"{moved} moved, {skipped} skipped.";

                    NotificationService.Notify("ShowStasher finished", summary);
                }
            }
            catch (OperationCanceledException)
            {
                SetStatusMessage("Organization stopped.", "#FBBF24");
                Log("Organization stopped by user.", AppLogLevel.Warning);
            }
            catch (Exception ex)
            {
                SetStatusMessage("Error occurred during organizing.", "#F87171");
                Log($"Error during organization: {ex.Message}", AppLogLevel.Error);
            }
            finally
            {
                IsBusy = false;
                IsOrganizing = false;
                IsPaused = false;
                UndoLastBatchCommand.NotifyCanExecuteChanged();
                ActionButtonText = "ORGANIZE FILES";
                ActionButtonColor = (SolidColorBrush)new BrushConverter().ConvertFrom("#FF3B82F6"); // Default Blue
                ActionIconPath = "/Assets/SVG/play.svg";
                _cts?.Dispose();
                _cts = null;
            }
        }

        // ------------------------------------------------------------------
        // Transfer list
        // ------------------------------------------------------------------

        private void ApplyFileStatus(FileStatusUpdate update)
        {
            var item = TransferFiles.FirstOrDefault(t =>
                string.Equals(t.SourcePath, update.SourcePath, StringComparison.OrdinalIgnoreCase));

            if (item == null)
            {
                item = new TransferFile(update.SourcePath);
                TransferFiles.Add(item);
            }

            item.Apply(update);
            RefreshTransferSummary();
        }

        private void RefreshTransferSummary()
        {
            int total = TransferFiles.Count;
            int done = TransferFiles.Count(t => t.Status == TransferStatus.Done);
            int skipped = TransferFiles.Count(t => t.Status == TransferStatus.Skipped);
            int failed = TransferFiles.Count(t => t.Status == TransferStatus.Failed);

            HasTransfers = total > 0;
            HasFailures = failed > 0;

            var summary = new StringBuilder();
            summary.Append($"{done + skipped + failed} of {total} files");

            if (done > 0) summary.Append($" · {done} done");
            if (skipped > 0) summary.Append($" · {skipped} skipped");
            if (failed > 0) summary.Append($" · {failed} failed");

            TransfersSummary = summary.ToString();
        }

        [RelayCommand]
        private async Task RetryFailedAsync()
        {
            if (IsOrganizing)
                return;

            var failedPaths = TransferFiles
                .Where(t => t.Status == TransferStatus.Failed)
                .Select(t => t.SourcePath)
                .ToList();

            if (failedPaths.Count == 0)
            {
                SetStatusMessage("There are no failed files to retry.");
                return;
            }

            var retryItems = failedPaths.Select(path => new PreviewItem
            {
                Name = Path.GetFileName(path),
                IsFile = true,
                SourcePath = path
            }).ToList();

            Log($"Retrying {retryItems.Count} failed file(s)...", AppLogLevel.Action);
            await RunOrganizationAsync(retryItems);
        }

        [RelayCommand]
        private void CopyErrorReport()
        {
            var failures = TransferFiles
                .Where(t => t.Status == TransferStatus.Failed)
                .ToList();

            if (failures.Count == 0)
            {
                SetStatusMessage("There are no errors to copy.");
                return;
            }

            string report = string.Join(
                Environment.NewLine,
                failures.Select(f => $"{f.SourcePath}\t{f.Message}"));

            Clipboard.SetText($"ShowStasher errors ({DateTime.Now:yyyy-MM-dd HH:mm}){Environment.NewLine}{report}");
            SetStatusMessage($"Copied {failures.Count} error(s) to clipboard.", "#34D399");
        }

        private void SetLastBatch(List<MoveHistory> moved)
        {
            _lastBatch.Clear();
            _lastBatch.AddRange(moved);

            IsUndoAvailable = _lastBatch.Count > 0;
            UndoLastBatchCommand.NotifyCanExecuteChanged();
        }

        private bool CanUndoLastBatch() => _lastBatch.Count > 0 && !IsOrganizing;

        [RelayCommand(CanExecute = nameof(CanUndoLastBatch))]
        private async Task UndoLastBatchAsync()
        {
            if (_lastBatch.Count == 0)
                return;

            var confirm = System.Windows.MessageBox.Show(
                $"Move the last batch ({_lastBatch.Count} file(s)) back to their original folders?\n\n" +
                "Subtitles and artwork added by ShowStasher will be removed. " +
                "Existing files in the source folders are never overwritten.",
                "Undo last batch",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;

            SetStatusMessage("Undoing last batch...", "#60A5FA");
            IsBusy = true;

            int restored = 0;
            int failed = 0;
            var failures = new List<string>();

            try
            {
                foreach (var history in _lastBatch)
                {
                    var undo = await Task.Run(() => MoveUndoService.UndoMove(history));

                    if (undo.Success)
                    {
                        restored++;
                        await _dbService.DeleteMoveHistoryRecordAsync(history.Id);
                        Log(undo.Message, AppLogLevel.Success);
                    }
                    else
                    {
                        failed++;
                        failures.Add($"{history.NewFileName}: {undo.Message}");
                        Log($"Undo failed for '{history.NewFileName}': {undo.Message}", AppLogLevel.Error);
                    }
                }
            }
            finally
            {
                IsBusy = false;
            }

            if (failed == 0)
            {
                SetStatusMessage($"Undid {restored} file(s).", "#34D399");
                _lastBatch.Clear();
                IsUndoAvailable = false;
                UndoLastBatchCommand.NotifyCanExecuteChanged();
            }
            else
            {
                SetStatusMessage($"Undid {restored} file(s); {failed} could not be restored.", "#F87171");
                _lastBatch.RemoveAll(h => failures.Any(f => f.StartsWith(h.NewFileName + ":", StringComparison.OrdinalIgnoreCase)));
                IsUndoAvailable = _lastBatch.Count > 0;
                UndoLastBatchCommand.NotifyCanExecuteChanged();
            }
        }

        [RelayCommand]
        private void TogglePause()
        {
            if (IsOrganizing)
            {
                IsPaused = !IsPaused;
                if (IsPaused)
                {
                    ActionButtonText = "RESUME TRANSFER";
                    ActionButtonColor = (SolidColorBrush)new BrushConverter().ConvertFrom("#34D399"); // Green for resume
                    ActionIconPath = "/Assets/SVG/play.svg";
                    SetStatusMessage("Transfer paused...", "#FBBF24");
                    Log("Organization paused.", AppLogLevel.Warning);
                }
                else
                {
                    ActionButtonText = "PAUSE TRANSFER";
                    ActionButtonColor = (SolidColorBrush)new BrushConverter().ConvertFrom("#FFBE00"); // Yellow for pause
                    ActionIconPath = "/Assets/SVG/pause.svg";
                    SetStatusMessage("Organizing selected files...", "#60A5FA");
                    Log("Organization resumed.", AppLogLevel.Action);
                }
            }
        }

        [RelayCommand]
        private void StopOrganize()
        {
            if (IsOrganizing && _cts != null)
            {
                _cts.Cancel();
                Log("Stopping organization session...", AppLogLevel.Warning);
                SetStatusMessage("Stopping transfer...", "#FBBF24");
            }
        }

        [RelayCommand]
        private Task OpenHistoryAsync()
        {
            var historyWindow = new HistoryWindow(_dbService);
            historyWindow.Show();
            return Task.CompletedTask;
        }

        [RelayCommand]
        private async Task OpenSettingsAsync()
        {
            await LoadSavedMatchesAsync();

            var window = new SettingsWindow
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                DataContext = this
            };

            window.ShowDialog();
        }

        [RelayCommand]
        private void OpenApiKeyDialog()
        {
            // When invoked from the (modal) settings window, that window must own the
            // dialog, otherwise it would be blocked by the modal settings window.
            Window owner = Application.Current.Windows
                .OfType<SettingsWindow>()
                .FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;

            var window = new TmdbApiKeyWindow
            {
                Owner = owner,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Topmost = true
            };

            var viewModel = new TmdbApiKeyViewModel(_dbService, window);
            window.DataContext = viewModel;

            window.ShowDialog();
        }

        // Method to hold the loop in the service
        private async Task CheckPauseAsync()
        {
            while (IsPaused)
            {
                await Task.Delay(250); // Check every 250ms if we should resume
            }
        }

        private void InitializeServices(string tmdbApiKey)
        {
            var cacheService = new SqliteDbService(Log);
            var selectionService = new MetadataSelectionService(cacheService);
            _selectionService = selectionService;

            TMDbService? tmdbService = null;
            if (string.IsNullOrWhiteSpace(tmdbApiKey))
            {
                Log("TMDb API key is missing.", AppLogLevel.Error);
            }
            else
            {
                tmdbService = new TMDbService(tmdbApiKey, cacheService, Log, selectionService);
                Log("TMDb Service initialized successfully.", AppLogLevel.Success);
            }

            var jikanService = new JikanService(cacheService, Log);
            var displayTitleResolverService = new DisplayTitleResolverService(tmdbService, jikanService, Log);
            var planner = new DestinationPlanner(_options);

            _fileOrganizerService = new FileOrganizerService(
                Log, tmdbService, jikanService, cacheService, displayTitleResolverService, planner, _options);

            Log("Services initialized.", AppLogLevel.Info);
        }

        private async Task<string> EnsureTmdbApiKeyAsync()
        {
            string? apiKey = await _dbService.GetSettingAsync("TMDbApiKey");

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                await Task.Delay(2000); // Let MainWindow fully render

                Application.Current.Dispatcher.Invoke(() =>
                {
                    var window = new TmdbApiKeyWindow
                    {
                        Owner = Application.Current.MainWindow,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Topmost = true
                    };

                    var viewModel = new TmdbApiKeyViewModel(_dbService, window);
                    window.DataContext = viewModel;

                    window.Activate();
                    window.ShowDialog();
                });

                apiKey = await _dbService.GetSettingAsync("TMDbApiKey");

                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    Log("ERROR: TMDb API key is still missing after prompt.");
                }
            }

            return apiKey ?? string.Empty;
        }

        public enum AppLogLevel
        {
            Info,
            Success,
            Warning,
            Error,
            Debug,
            Action
        }

        /// <summary>
        /// Stops the background watcher so the process can exit without leaving
        /// file system handles (or log callbacks) behind.
        /// </summary>
        public void Shutdown()
        {
            _isShuttingDown = true;

            if (_watchFolderService != null)
            {
                _watchFolderService.FileOrganized -= OnWatchFolderFileOrganized;
                _watchFolderService.Failed -= OnWatchFolderFailed;
                _watchFolderService.TransferStarted -= OnWatchTransferStarted;
                _watchFolderService.TransferFinished -= OnWatchTransferFinished;
                _watchFolderService.TransferProgressChanged -= OnWatchTransferProgressChanged;
                _watchFolderService.TransferStatusChanged -= OnWatchTransferStatusChanged;
                _watchFolderService.Dispose();
                _watchFolderService = null;
            }

            IsWatchFolderActive = false;
        }

        private void Log(string message, AppLogLevel level = AppLogLevel.Info)
        {
            string color;
            string icon;
            string levelText;

            switch (level)
            {
                case AppLogLevel.Success:
                    color = "#34D399";
                    icon = "✔";
                    levelText = "SUCCESS";
                    _logger.Information("{Level}: {Message}", levelText, message);
                    break;

                case AppLogLevel.Error:
                    color = "#F87171";
                    icon = "✖";
                    levelText = "ERROR";
                    _logger.Error("{Level}: {Message}", levelText, message);
                    break;

                case AppLogLevel.Warning:
                    color = "#FBBF24";
                    icon = "⚠";
                    levelText = "WARN";
                    _logger.Warning("{Level}: {Message}", levelText, message);
                    break;

                case AppLogLevel.Debug:
                    color = "#F59E0B";
                    icon = "🐞";
                    levelText = "DEBUG";
                    _logger.Debug("{Level}: {Message}", levelText, message);
                    break;

                case AppLogLevel.Action:
                    color = "#60A5FA";
                    icon = "🚀";
                    levelText = "ACTION";
                    _logger.Information("{Level}: {Message}", levelText, message);
                    break;

                default:
                    color = "#94A3B8";
                    icon = "ℹ";
                    levelText = "INFO";
                    _logger.Information("{Level}: {Message}", levelText, message);
                    break;
            }

            var log = new LogEntry
            {
                Timestamp = $"[{DateTime.Now:HH:mm:ss}]",
                Level = levelText,
                Message = message,
                LevelColor = color,
                Icon = icon
            };

            Application.Current.Dispatcher.Invoke(() =>
            {
                LogMessages.Add(log);
            });
        }
    }
}
