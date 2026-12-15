using ShowStasher.MVVM.Models;
using ShowStasher.MVVM.ViewModels;
using ShowStasher.MVVM.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShowStasher.Services
{
    public class MetadataSelectionService : IMetadataSelectionService
    {
        private const string MovieMediaType = "movie";
        private const string SeriesMediaType = "series";

        // Session cache: avoids repeated lookups within one run, including "user cancelled".
        private readonly Dictionary<string, int?> _seriesSelectionCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int?> _movieSelectionCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly SqliteDbService _dbService;

        public MetadataSelectionService(SqliteDbService dbService)
        {
            _dbService = dbService;
        }

        public Task<int?> PromptUserToSelectMovieAsync(string originalTitle, IReadOnlyList<SearchCandidate> candidates) =>
            ResolveAsync(originalTitle, candidates, _movieSelectionCache, MovieMediaType, "movie");

        public Task<int?> PromptUserToSelectSeriesAsync(string originalTitle, IReadOnlyList<SearchCandidate> candidates) =>
            ResolveAsync(originalTitle, candidates, _seriesSelectionCache, SeriesMediaType, "series");

        private async Task<int?> ResolveAsync(
            string originalTitle,
            IReadOnlyList<SearchCandidate> candidates,
            Dictionary<string, int?> sessionCache,
            string mediaType,
            string promptKind)
        {
            if (sessionCache.TryGetValue(originalTitle, out int? sessionChoice))
                return sessionChoice;

            // 1. A choice the user made on an earlier run wins over asking again.
            MetadataMatch? saved = await _dbService.GetMetadataMatchAsync(originalTitle, mediaType);
            if (saved != null)
            {
                sessionCache[originalTitle] = saved.ProviderId;
                return saved.ProviderId;
            }

            // 2. A single search result needs no dialog. Do not persist it: it was
            //    not a user decision, and a later search may return something better.
            if (candidates.Count == 1)
            {
                int onlyId = candidates[0].Id;
                sessionCache[originalTitle] = onlyId;
                return onlyId;
            }

            // 3. Ask the user and remember the answer.
            int? result = await ShowSelectionDialogAsync($"Select a {promptKind} for: {originalTitle}", candidates);
            sessionCache[originalTitle] = result;

            if (result != null)
            {
                SearchCandidate? chosen = candidates.FirstOrDefault(c => c.Id == result.Value);

                await _dbService.SaveMetadataMatchAsync(new MetadataMatch
                {
                    LookupKey = originalTitle,
                    MediaType = mediaType,
                    ProviderId = result.Value,
                    Title = chosen?.Title,
                    Year = chosen?.Year,
                    UpdatedAt = DateTime.UtcNow
                });
            }

            return result;
        }

        /// <summary>Clears the per-session cache; persisted matches are kept.</summary>
        public void ClearSessionCache()
        {
            _seriesSelectionCache.Clear();
            _movieSelectionCache.Clear();
        }

        private Task<int?> ShowSelectionDialogAsync(string promptMessage, IReadOnlyList<SearchCandidate> candidates)
        {
            // The organizer may call this from a background thread; WPF windows must
            // be created and shown on the dispatcher thread.
            var tcs = new TaskCompletionSource<int?>();

            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var vm = new SearchSelectionDialogViewModel(promptMessage, candidates);
                var dialog = new SearchSelectionDialog
                {
                    DataContext = vm,
                    Owner = System.Windows.Application.Current.MainWindow
                };

                // Closing the window by any route (button, X, Esc, Alt+F4) resolves
                // the selection with "no choice" instead of leaving the caller waiting.
                dialog.Closed += (_, _) =>
                {
                    if (!vm.SelectionTask.IsCompleted)
                        vm.Cancel();

                    tcs.TrySetResult(vm.SelectionTask.IsCompletedSuccessfully ? vm.SelectionTask.Result : null);
                };

                vm.SelectionTask.ContinueWith(_ =>
                {
                    dialog.Dispatcher.BeginInvoke(() =>
                    {
                        if (dialog.IsVisible)
                            dialog.Close();
                    });
                });

                dialog.ShowDialog();
            });

            return tcs.Task;
        }
    }
}
