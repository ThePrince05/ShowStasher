using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShowStasher.Viewer.Models;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Application = System.Windows.Application;

namespace ShowStasher.Viewer.MVVM.ViewModels
{
    public partial class WatchLaterViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;

        [ObservableProperty] private double _scrollOffset;

        public double PendingScrollOffset { get; set; }

        public ObservableCollection<WatchLaterCardItem> Items { get; } = new();

        public bool HasItems => Items.Count > 0;
        public bool IsEmpty => Items.Count == 0;
        public string CountText => Items.Count == 0
            ? string.Empty
            : $"{Items.Count} title{(Items.Count == 1 ? "" : "s")} saved";

        public WatchLaterViewModel(MainViewModel owner) => _owner = owner;

        [RelayCommand]
        private void OpenTitle(WatchLaterCardItem? item)
        {
            if (item?.Title != null) _owner.OpenTitle(item.Title);
        }

        [RelayCommand]
        private async Task RemoveItemAsync(WatchLaterCardItem? item)
        {
            if (item == null) return;
            await _owner.Db.RemoveWatchLaterAsync(item.Key);
            Items.Remove(item);
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(CountText));
            _owner.StatusText = $"Removed '{item.Title.DisplayTitle}' from Watch Later.";
        }

        public async Task RefreshAsync()
        {
            if (_owner.Db == null) return;
            var entries = await _owner.Db.GetWatchLaterAsync();
            var resolved = WatchLaterResolver.Resolve(entries, _owner.LibrarySnapshot());

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Items.Clear();
                foreach (var item in resolved) Items.Add(item);
                OnPropertyChanged(nameof(HasItems));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(CountText));
            });

            await _owner.LoadPostersAsync(resolved.Select(r => r.Title).ToList());
        }
    }
}
