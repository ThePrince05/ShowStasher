using MahApps.Metro.Controls;
using ShowStasher.MVVM.ViewModels;
using ShowStasher.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using MahApps.Metro.IconPacks;
using Image = System.Windows.Controls.Image;
using Brushes = System.Windows.Media.Brushes;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using DataFormats = System.Windows.DataFormats;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;



namespace ShowStasher
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            this.StateChanged += MainWindow_StateChanged;
            UpdateThemeButton();
        }


        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Maximized)
            {
                BorderThickness = new Thickness(8);
                MaximizeButton.ToolTip = "Restore";
            }
            else
            {
                BorderThickness = new Thickness(0);
                MaximizeButton.ToolTip = "Maximize";
            }
        }
        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
           
        }
    
    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            WindowState = WindowState.Normal;
        else
            WindowState = WindowState.Maximized;
    }

        private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }



        private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

        protected override void OnClosed(EventArgs e)
        {
            (DataContext as MainViewModel)?.Shutdown();
            base.OnClosed(e);
        }
    private void TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {

        }

        private void OptionsButton_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                // The options button lives in the footer now, so anchor the menu above it.
                var menu = new ContextMenu
                {
                    PlacementTarget = sender as UIElement,
                    Placement = PlacementMode.Top
                };

                var settingsItem = new MenuItem
                {
                    Header = "Settings",
                    Command = vm.OpenSettingsCommand
                };

                var historyItem = new MenuItem
                {
                    Header = "Open History",
                    Command = vm.OpenHistoryCommand
                };

                var apiKeyItem = new MenuItem
                {
                    Header = "Edit API Key",
                    Command = vm.OpenApiKeyDialogCommand
                };

                menu.Items.Add(settingsItem);
                menu.Items.Add(new Separator());
                menu.Items.Add(historyItem);
                menu.Items.Add(apiKeyItem);

                menu.IsOpen = true;
            }
        }

        private void DarkMode_Click(object sender, RoutedEventArgs e)
        {
            ThemeService.Toggle();
            UpdateThemeButton();
        }

        private void UpdateThemeButton()
        {
            bool isDark = ThemeService.IsDarkMode;

            MoonIcon.Visibility = isDark ? Visibility.Collapsed : Visibility.Visible;
            SunIcon.Visibility = isDark ? Visibility.Visible : Visibility.Collapsed;
            DarkModeButton.ToolTip = isDark ? "Switch to light mode" : "Switch to dark mode";
        }

        private void TextBox_TextChanged_1()
        {

        }

        private void ToggleButton_Checked(object sender, RoutedEventArgs e)
        {

        }

        // ------------------------------------------------------------------
        // Drag & drop folders
        // ------------------------------------------------------------------

        private void Source_DragOver(object sender, DragEventArgs e) => HandleDragOver(SourceDropBorder, e);

        private void Destination_DragOver(object sender, DragEventArgs e) => HandleDragOver(DestinationDropBorder, e);

        private static void HandleDragOver(Border dropZone, DragEventArgs e)
        {
            bool isValid = GetDroppedDirectory(e) != null;
            e.Effects = isValid ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;

            dropZone.SetResourceReference(
                Border.BorderBrushProperty,
                isValid ? "ThemeAccent" : "ThemeInputBorder");
            dropZone.BorderThickness = isValid ? new Thickness(2) : new Thickness(1);
        }

        private void DropZone_DragLeave(object sender, DragEventArgs e)
        {
            if (sender is Border dropZone)
                ResetDropZone(dropZone);
        }

        private async void Source_Drop(object sender, DragEventArgs e)
        {
            ResetDropZone(SourceDropBorder);
            e.Handled = true;

            string? directory = GetDroppedDirectory(e);
            if (directory != null && DataContext is MainViewModel vm)
                await vm.ApplySourcePathAsync(directory);
        }

        private async void Destination_Drop(object sender, DragEventArgs e)
        {
            ResetDropZone(DestinationDropBorder);
            e.Handled = true;

            string? directory = GetDroppedDirectory(e);
            if (directory != null && DataContext is MainViewModel vm)
                await vm.ApplyDestinationPathAsync(directory);
        }

        private static void ResetDropZone(Border dropZone)
        {
            dropZone.BorderThickness = new Thickness(1);
            dropZone.SetResourceReference(Border.BorderBrushProperty, "ThemeInputBorder");
        }

        private static string? GetDroppedDirectory(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return null;

            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
                return null;

            return paths.FirstOrDefault(Directory.Exists);
        }

        // ------------------------------------------------------------------
        // Recent folder menus
        // ------------------------------------------------------------------

        private void RecentSource_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
                ShowRecentMenu(RecentSourceButton, vm.RecentSourceFolders, vm.ApplySourcePathAsync);
        }

        private void RecentDestination_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
                ShowRecentMenu(RecentDestinationButton, vm.RecentDestinationFolders, vm.ApplyDestinationPathAsync);
        }

        private static void ShowRecentMenu(
            Button anchor,
            IEnumerable<string> folders,
            Func<string, Task> apply)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom
            };

            var recent = folders.ToList();

            if (recent.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "No recent folders yet", IsEnabled = false });
            }
            else
            {
                foreach (string folder in recent)
                {
                    var item = new MenuItem
                    {
                        Header = folder,
                        ToolTip = folder
                    };

                    item.Click += async (_, _) => await apply(folder);
                    menu.Items.Add(item);
                }
            }

            menu.IsOpen = true;
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {

        }

        private void ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {

        }
    }
}