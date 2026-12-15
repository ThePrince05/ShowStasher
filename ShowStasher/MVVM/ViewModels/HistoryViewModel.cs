using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using System.Threading.Tasks;
using ShowStasher.Services;
using ShowStasher.MVVM.Models;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace ShowStasher.MVVM.ViewModels
{
    public partial class HistoryViewModel : ObservableObject
    {
        private readonly SqliteDbService _dbService;

        public ObservableCollection<MoveHistory> MoveHistories { get; } = new();

        [ObservableProperty]
        private string searchText = "";

        [ObservableProperty]
        private string statusMessage = "";

        public ICollectionView CollectionView { get; }

        public HistoryViewModel(SqliteDbService dbService)
        {
            _dbService = dbService ?? throw new ArgumentNullException(nameof(dbService));

            CollectionView = CollectionViewSource.GetDefaultView(MoveHistories);
            CollectionView.Filter = FilterHistory;

            // Auto-refresh filtering when SearchText changes
            PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SearchText))
                    CollectionView.Refresh();
            };
        }

        private bool FilterHistory(object obj)
        {
            if (obj is not MoveHistory history) return false;
            if (string.IsNullOrWhiteSpace(SearchText)) return true;

            var search = SearchText.ToLowerInvariant();
            return (history.OriginalFileName?.ToLowerInvariant().Contains(search) ?? false)
                || (history.NewFileName?.ToLowerInvariant().Contains(search) ?? false)
                || (history.SourcePath?.ToLowerInvariant().Contains(search) ?? false)
                || (history.DestinationPath?.ToLowerInvariant().Contains(search) ?? false);
        }

        public async Task LoadAsync()
        {
            MoveHistories.Clear();
            var allItems = await _dbService.GetAllMoveHistoryAsync();
            foreach (var item in allItems)
                MoveHistories.Add(item);
        }

        [RelayCommand]
        private async Task Refresh()
        {
            await LoadAsync();
        }

  
        [RelayCommand]
        private async Task Undo(MoveHistory item)
        {
            if (item == null)
                return;

            var confirm = System.Windows.MessageBox.Show(
                $"Move '{item.NewFileName}' back to:\n{item.SourcePath}?\n\nSubtitles and artwork added by ShowStasher will be removed.",
                "Undo this move",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);

            if (confirm != System.Windows.MessageBoxResult.Yes)
                return;

            var result = await Task.Run(() => MoveUndoService.UndoMove(item));

            if (!result.Success)
            {
                StatusMessage = result.Message;
                System.Windows.MessageBox.Show(result.Message, "Undo failed",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            await _dbService.DeleteMoveHistoryRecordAsync(item.Id);
            MoveHistories.Remove(item);
            StatusMessage = result.Message;
        }

        [RelayCommand]
        private async Task Delete(MoveHistory item)
        {
            if (item != null)
            {
                // Pass the entire metadata tracking item instead of item.Id
                await _dbService.DeleteMoveHistoryAsync(item);
                MoveHistories.Remove(item);
            }
        }

        [RelayCommand]
        private async Task ClearAll()
        {
            await _dbService.ClearAllHistoryAsync();
            MoveHistories.Clear();
        }

        [RelayCommand]
        private void ExportCsv()
        {
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                    FileName = $"ShowStasher_History_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
                };

                if (dialog.ShowDialog() == true)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("OriginalFileName,NewFileName,SourcePath,DestinationPath,Type,Season,Episode,MovedAt");

                    foreach (var h in MoveHistories)
                    {
                        sb.AppendLine($"\"{EscapeCsv(h.OriginalFileName)}\",\"{EscapeCsv(h.NewFileName)}\",\"{EscapeCsv(h.SourcePath)}\",\"{EscapeCsv(h.DestinationPath)}\",\"{EscapeCsv(h.Type)}\",{h.Season},{h.Episode},\"{h.MovedAt:yyyy-MM-dd HH:mm:ss}\"");
                    }

                    File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
                    StatusMessage = $"History exported successfully to {Path.GetFileName(dialog.FileName)}";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Export failed: {ex.Message}";
                System.Windows.MessageBox.Show(ex.Message, "Export failed", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private static string EscapeCsv(string? val) =>
            val == null ? string.Empty : val.Replace("\"", "\"\"");

        [RelayCommand]
        private void OpenDestination(MoveHistory item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.DestinationPath))
                return;

            try
            {
                if (Directory.Exists(item.DestinationPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = item.DestinationPath,
                        UseShellExecute = true
                    });
                }
                else
                {
                    // Optional: log or alert user
                    Debug.WriteLine("Destination folder does not exist.");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error opening folder: {ex.Message}");
            }
        }

    }



}
