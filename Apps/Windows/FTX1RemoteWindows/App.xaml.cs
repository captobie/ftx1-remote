using FTX1RemoteWindows.Services;
using FTX1RemoteWindows.Settings;
using Microsoft.UI.Xaml;

namespace FTX1RemoteWindows;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        // First, so nothing that logs runs before it.
        AppLog.SetDestination(new FileLog(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FTX1RemoteWindows",
            "app.log")).Write);
        Loc.ApplyNumberFormat();
        Loc.ApplyDebugLanguageOverride();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Before any XAML loads: MainWindow's refers to the theme's brushes.
        ThemeEngine.Load();
        _window = new MainWindow();
        _window.Activate();
    }
}
