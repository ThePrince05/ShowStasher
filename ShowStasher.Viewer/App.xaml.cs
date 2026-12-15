using ShowStasher.Viewer.MVVM.ViewModels;
using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ShowStasher.Viewer
{
    public partial class App : System.Windows.Application
    {
        // Last-resort guards: a fault in background/animation code must not take the
        // whole browser down ("randomly crashes"). Everything is appended to
        // %APPDATA%\ShowStasher\viewer-errors.log for diagnosis.
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                LogError(args.ExceptionObject as Exception, "AppDomain");
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                LogError(args.Exception, "UnobservedTask");
                args.SetObserved();
            };

            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogError(e.Exception, "Dispatcher");
            try
            {
                if (MainWindow?.DataContext is MainViewModel vm)
                    vm.StatusText = $"Recovered from an error (see viewer-errors.log): {e.Exception.Message}";
            }
            catch { /* never throw inside the handler */ }
            e.Handled = true;
        }

        internal static void LogError(Exception? exception, string source)
        {
            if (exception == null) return;
            try
            {
                string folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShowStasher");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "viewer-errors.log");
                File.AppendAllText(path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {exception.GetType().Name}: {exception.Message}\n{exception}\n---\n");
            }
            catch { /* logging must never crash the app */ }
        }
    }
}
