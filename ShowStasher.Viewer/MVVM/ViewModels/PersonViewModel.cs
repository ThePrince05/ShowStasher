using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using ShowStasher.Viewer.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using Application = System.Windows.Application;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    /// <summary>
    /// Cast/person page opened from a Detail cast member: shows every owned
    /// title (movie or series) featuring that person. Local top-billed cast
    /// matches paint immediately and work offline; TMDb combined credits are
    /// intersected with the library to find owned titles where the person was
    /// credited lower in the cast list.
    /// </summary>
    public partial class PersonViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private CancellationTokenSource? _loadCts;

        [ObservableProperty] private CastMember? _person;
        [ObservableProperty] private string _personName = string.Empty;
        [ObservableProperty] private string _subtitle = string.Empty;
        [ObservableProperty] private ImageSource? _profileImage;
        [ObservableProperty] private double _scrollOffset;

        public double PendingScrollOffset { get; set; }

        public ObservableCollection<LibraryTitle> Titles { get; } = new();

        public bool HasTitles => Titles.Count > 0;
        public bool IsEmpty => Titles.Count == 0;
        public string EmptyText => $"No titles featuring {PersonName} are in your library yet. Titles you own with this person will appear here.";

        public PersonViewModel(MainViewModel owner) => _owner = owner;

        [RelayCommand]
        private void OpenTitle(LibraryTitle? title) => _owner.OpenTitle(title);

        [RelayCommand]
        private void Back() => _owner.GoBackCommand.Execute(null);

        public static string DisplayName(CastMember? person)
        {
            if (person == null) return string.Empty;
            string raw = person.Name ?? string.Empty;
            string cleaned = Regex.Replace(raw, @"\s*\([^)]*\)\s*$", "").Trim();
            return cleaned.Length > 0 ? cleaned : raw.Trim();
        }

        public async Task LoadAsync(CastMember person, double restoreOffset = 0)
        {
            if (person == null) return;
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            Person = person;
            PersonName = DisplayName(person);
            ProfileImage = null;
            ScrollOffset = 0;
            PendingScrollOffset = restoreOffset;

            await OnUiAsync(() =>
            {
                Titles.Clear();
                NotifyCounts();
            });

            if (person.TmdbPersonId > 0 && _owner.Posters != null)
                _ = LoadProfileAsync(person, ct);

            var library = _owner.LibrarySnapshot();
            var local = RecommendationService.GetTitlesFeaturing(person, library);
            await OnUiAsync(() => ReplaceTitles(local));
            _owner.RequestPosters(local);

            if (person.TmdbPersonId > 0 && _owner.Recommendations != null)
            {
                List<LibraryTitle> merged;
                try
                {
                    merged = await _owner.Recommendations.GetOwnedTitlesForPersonAsync(person, library, ct);
                }
                catch (OperationCanceledException) { return; }
                catch { merged = local; }

                if (ct.IsCancellationRequested) return;
                await OnUiAsync(() => ReplaceTitles(merged));
                _owner.RequestPosters(merged);
            }
        }

        private void ReplaceTitles(List<LibraryTitle> titles)
        {
            Titles.Clear();
            foreach (var title in titles) Titles.Add(title);
            NotifyCounts();
        }

        private void NotifyCounts()
        {
            OnPropertyChanged(nameof(HasTitles));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyText));
            Subtitle = Titles.Count == 0
                ? "Owned titles featuring this person"
                : $"{Titles.Count} owned title{(Titles.Count == 1 ? "" : "s")} featuring {PersonName}";
        }

        private async Task LoadProfileAsync(CastMember person, CancellationToken ct)
        {
            var image = await _owner.Posters.GetProfileImageAsync(person);
            if (image == null || ct.IsCancellationRequested) return;
            await OnUiAsync(() =>
            {
                if (ReferenceEquals(Person, person)) ProfileImage = image;
            });
        }

        private static Task OnUiAsync(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) { action(); return Task.CompletedTask; }
            if (dispatcher.CheckAccess()) { action(); return Task.CompletedTask; }
            return dispatcher.InvokeAsync(action).Task;
        }
    }
}
