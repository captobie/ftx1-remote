using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using FTX1Remote.Desktop;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FTX1Remote.Desktop.Tests;

/// Runs a test on Avalonia's UI thread. One application for the whole run.
internal static class Ui
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(Ui));

    /// Found by name by Avalonia. Drawn with Skia, so pictures can be saved.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont();

    public static Task RunAsync(Func<Task> test) => Session.Dispatch(async () =>
    {
        await test();
        return 0;
    }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

    public static Task UntilAsync(Func<bool> done, string what) => UntilAsync(done, () => what);

    /// <paramref name="what"/> is read when the time is over.
    public static async Task UntilAsync(Func<bool> done, Func<string> what)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 750, i < 750 ? null : "waited 15 s for " + what());
            await Task.Delay(20);
        }
    }

    public static T Find<T>(this Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException($"no {name}");

    /// Clicks the way a mouse does, at the control's middle.
    public static void Click(this Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, Avalonia.Input.MouseButton.Left);
        window.MouseUp(at, Avalonia.Input.MouseButton.Left);
    }

    public static SettingsWindow OpenSettings(this MainWindow window)
    {
        window.Click(window.Find<Button>("SettingsButton"));
        return window.SettingsWindow!;
    }

    /// FTX1_UI_PICTURES=<folder> saves what the window looks like, to look at.
    public static void Picture(this Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("FTX1_UI_PICTURES") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
        }
    }
}
