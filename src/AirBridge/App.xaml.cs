using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using AirBridge.Services;

namespace AirBridge;

public partial class App : Application
{
    private SingleInstanceIpcService? _ipc;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        List<string> initialSendPaths = SingleInstanceIpcService.ExtractSendPathsFromArgs(e.Args);
        _ipc = new SingleInstanceIpcService();

        if (!_ipc.TryAcquirePrimaryInstance())
        {
            var msg = new IpcMessage
            {
                Action = initialSendPaths.Count > 0 ? "send" : "activate",
                Paths = initialSendPaths
            };
            SingleInstanceIpcService.TrySendToRunningInstance(msg);
            _ipc.Dispose();
            Shutdown();
            return;
        }

        var preloadedSettings = new SettingsService().Load();
        LocalizationService.ApplyLanguage(preloadedSettings.Language, notify: false);

        var mainWindow = new MainWindow(initialSendPaths, startMinimized);
        MainWindow = mainWindow;

        _ipc.MessageReceived += msg =>
        {
            Dispatcher.BeginInvoke(() => mainWindow.HandleExternalIpcMessage(msg));
        };
        _ipc.StartListening();

        if (startMinimized && initialSendPaths.Count == 0)
        {
            // Boot silently in system tray (no window flash on Windows login)
            mainWindow.StartServicesSilently();
        }
        else
        {
            mainWindow.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _ipc?.Dispose();
        base.OnExit(e);
    }

    public static void ApplyTheme(bool isDark)
    {
        if (Current?.Resources.MergedDictionaries is not { Count: >= 1 } dicts)
            return;

        string uri = isDark
            ? "pack://application:,,,/Themes/DarkTheme.xaml"
            : "pack://application:,,,/Themes/LightTheme.xaml";

        dicts[0] = new ResourceDictionary { Source = new Uri(uri, UriKind.Absolute) };
    }
}
