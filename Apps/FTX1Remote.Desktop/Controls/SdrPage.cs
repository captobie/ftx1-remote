using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using FTX1Remote.Desktop.Audio;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Services;

namespace FTX1Remote.Desktop.Controls;

/// A web page inside a window: a receiver's own, or websdr.org.
public interface ISdrPage
{
    Control View { get; }
    /// A page is there and its scripts have run.
    event Action? Loaded;
    /// Why there is none.
    event Action<string>? Failed;
    /// Asked before the page goes to another address; true keeps it where it is.
    Func<Uri, bool>? Leaving { get; set; }
    /// Loads a page; null unloads the one there is, which ends its connections.
    void Show(string? url);
    /// A script's result as JSON.
    Task<string> RunAsync(string script);
}

/// Where pages come from; the tests bring their own.
public class SdrPages
{
    /// What to install where they don't work.
    public const string Package = "libwebkit2gtk-4.1-0";

    private static readonly Lazy<bool> Installed = new(() =>
    {
        foreach (var name in (string[])["libwebkit2gtk-4.1.so.0", "libwebkit2gtk-4.0.so.37"])
        {
            if (NativeLibrary.TryLoad(name, out var library))
            {
                NativeLibrary.Free(library);
                return true;
            }
        }
        AppLog.Write($"web pages: {Package} isn't installed");
        return false;
    });

    public virtual bool Available => Installed.Value;

    /// A page plays on the system's default output, whatever the app's own is: that must not be
    /// the radio's USB audio, which feeds its transmitter. Asks the sound server, so it can take
    /// a while: not for the UI thread.
    public virtual bool SoundStaysOffTheRadio() => RadioSoundCard.Find() is not { Count: > 0 } radio || SoundServer.DefaultIsNot(radio);

    public virtual ISdrPage Create()
    {
        var page = new WebKitPage();
        page.LinkOpened += OpenOutside;
        return page;
    }

    /// A link that isn't for this window: the computer's browser.
    public virtual void OpenOutside(Uri link)
    {
        if (link.Scheme is not ("http" or "https" or "mailto"))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { link.AbsoluteUri } })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            AppLog.Write($"web pages: couldn't open a link: {ex.Message}");
        }
    }
}

/// WebKitGTK's. Once in a window the view must stay in it until the window closes: taken out
/// of a living window it ends the whole program.
internal sealed class WebKitPage : ISdrPage
{
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(250), Patience = TimeSpan.FromSeconds(30);

    /// The web view says "completed", and successfully, as soon as an answer comes, or none: so
    /// the page is asked. A page that only waits for a picture counts after a while.
    private const string State = """
        location.href === 'about:blank' ? 'blank' : window.ftx1Seen ? 'seen'
          : document.readyState === 'loading' ? 'loading'
          : document.readyState === 'complete' || performance.now() > 10000 ? (window.ftx1Seen = true, 'loaded') : 'loading'
        """;

    private readonly NativeWebView _view = new();
    private string? _url;
    private int _watch;
    private bool _watching, _answered;

    public WebKitPage()
    {
        _view.EnvironmentRequested += (_, e) =>
        {
            if (e is GtkWebViewEnvironmentRequestedEventArgs gtk)
            {
                (gtk.BaseDataDirectory, gtk.BaseCacheDirectory) = (Path.Combine(DesktopFolders.Data, "web"), Path.Combine(DesktopFolders.Cache, "web"));
            }
        };
        _view.NavigationStarted += (_, e) =>
        {
            if (e.Request is { } url && url.Scheme != "about" && Leaving?.Invoke(url) == true)
            {
                e.Cancel = true;
            }
        };
        // Also the page's own doing: it went on to another.
        _view.NavigationCompleted += (_, _) =>
        {
            _answered = true;
            if (_url is not null && !_watching)
            {
                Watch(asked: false);
            }
        };
        _view.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.Request is { } link)
            {
                LinkOpened?.Invoke(link);
            }
        };
        _view.ProcessTerminated += (_, _) =>
        {
            AppLog.Write("web pages: the page's process ended");
            if (_url is not null)
            {
                _watch++;
                _watching = false;
                Failed?.Invoke(Loc.S("desktopSdr.pageEnded"));
            }
        };
    }

    public Control View => _view;

    public event Action? Loaded;
    public event Action<string>? Failed;
    internal event Action<Uri>? LinkOpened;
    public Func<Uri, bool>? Leaving { get; set; }

    public void Show(string? url)
    {
        (_url, _answered) = (url, false);
        _view.Navigate(new Uri(url ?? "about:blank"));
        if (url is null)
        {
            _watch++;
            _watching = false;
        }
        else
        {
            Watch(asked: true);
        }
    }

    public async Task<string> RunAsync(string script) =>
        // One that a page leaves unanswered when it goes must not hold anyone up.
        await _view.InvokeScript($"JSON.stringify(\n{script}\n)").WaitAsync(TimeSpan.FromSeconds(10)) ?? "null";

    /// Until the new page is ready. asked: it has to come, so none is a failure.
    private async void Watch(bool asked)
    {
        var mine = ++_watch;
        _watching = true;
        var (since, blank) = (Stopwatch.StartNew(), 0);
        while (true)
        {
            await Task.Delay(Look);
            if (mine != _watch)
            {
                return;
            }
            string? state;
            try
            {
                state = (await RunAsync(State)).Trim('"');
            }
            catch (Exception)
            {
                state = null;   // between two pages
            }
            if (mine != _watch)
            {
                return;
            }
            // An address with nobody there leaves an empty page.
            blank = state == "blank" && _answered ? blank + 1 : 0;
            var failure = blank * Look > TimeSpan.FromSeconds(6) ? Loc.S("webSdrWindow.couldntConnect") : since.Elapsed > Patience ? Loc.S("webSdrWindow.timedOut") : null;
            if (state == "loaded" || failure is not null || (state == "seen" && !asked))
            {
                _watching = false;
                if (state == "loaded")
                {
                    Loaded?.Invoke();
                }
                else if (asked)
                {
                    Failed?.Invoke(failure!);
                }
                return;
            }
        }
    }
}
