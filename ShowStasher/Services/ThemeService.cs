using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Application = System.Windows.Application;

namespace ShowStasher.Services
{
    /// <summary>
    /// Applies the light/dark palette and switches the MahApps base theme at runtime.
    /// </summary>
    public static class ThemeService
    {
        private const string LightThemeSource = "pack://application:,,,/ShowStasher;component/Themes/LightTheme.xaml";
        private const string DarkThemeSource = "pack://application:,,,/ShowStasher;component/Themes/DarkTheme.xaml";
        private const string LightMahAppsThemeSource = "pack://application:,,,/MahApps.Metro;component/Styles/Themes/Light.Blue.xaml";
        private const string DarkMahAppsThemeSource = "pack://application:,,,/MahApps.Metro;component/Styles/Themes/Dark.Blue.xaml";

        private static readonly string SettingsFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ShowStasher");

        private static readonly string SettingsFile = Path.Combine(SettingsFolder, "theme.cfg");

        public static bool IsDarkMode { get; private set; }

        public static void Initialize()
        {
            bool isDark = false;

            try
            {
                if (File.Exists(SettingsFile))
                {
                    isDark = string.Equals(File.ReadAllText(SettingsFile).Trim(), "Dark", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // A missing or unreadable preference is not fatal - fall back to light.
            }

            Apply(isDark);
        }

        public static void Toggle()
        {
            Apply(!IsDarkMode);
            SavePreference();
        }

        public static void Apply(bool isDark)
        {
            IsDarkMode = isDark;

            if (Application.Current is null)
                return;

            SwapMahAppsTheme(isDark);
            SwapPalette(isDark);
        }

        private static void SwapMahAppsTheme(bool isDark)
        {
            SwapDictionary(
                source => source.Contains("/Themes/Light.", StringComparison.OrdinalIgnoreCase) ||
                          source.Contains("/Themes/Dark.", StringComparison.OrdinalIgnoreCase),
                isDark ? DarkMahAppsThemeSource : LightMahAppsThemeSource);
        }

        private static void SwapPalette(bool isDark)
        {
            SwapDictionary(
                source => source.EndsWith("/Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                          source.EndsWith("/Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase),
                isDark ? DarkThemeSource : LightThemeSource);
        }

        private static void SwapDictionary(Func<string, bool> predicate, string replacementSource)
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries;

            for (int i = 0; i < dictionaries.Count; i++)
            {
                string source = dictionaries[i].Source?.OriginalString ?? string.Empty;
                if (!predicate(source))
                    continue;

                // Replacing the dictionary (instead of mutating it) makes every
                // DynamicResource that points at these keys refresh immediately.
                dictionaries[i] = new ResourceDictionary { Source = new Uri(replacementSource, UriKind.Absolute) };
                return;
            }

            // Fallback: the dictionary could not be found (for example if App.xaml
            // changes in the future), so add it at the end.
            dictionaries.Add(new ResourceDictionary { Source = new Uri(replacementSource, UriKind.Absolute) });
        }

        /// <summary>
        /// Applies the dark title bar to windows that still use the standard OS chrome
        /// (the themed dialogs draw their own title bar and do not need this).
        /// </summary>
        public static void ApplyWindowChrome(Window window)
        {
            if (window is null)
                return;

            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
                return;

            int value = IsDarkMode ? 1 : 0;

            // 20 is DWMWA_USE_IMMERSIVE_DARK_MODE on Windows 10 2004+; 19 is the fallback.
            if (DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref value, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private static void SavePreference()
        {
            try
            {
                Directory.CreateDirectory(SettingsFolder);
                File.WriteAllText(SettingsFile, IsDarkMode ? "Dark" : "Light");
            }
            catch
            {
                // Preference persistence is best-effort only.
            }
        }
    }
}
