using Avalonia.Controls;
using Avalonia.Media;
using FTX1Remote.Desktop.Controls;
using FTX1RemoteWindows;
using FTX1RemoteWindows.Tests;

namespace FTX1Remote.Desktop.Tests;

/// Web pages without WebKit, which these tests have no screen for.
internal sealed class StandInPages : SdrPages
{
    /// As with the package installed.
    public bool Works { get; set; }
    /// The system's default output is the radio.
    public volatile bool SoundAtRadio;
    /// What answers at an address; nobody does elsewhere.
    public Dictionary<string, StandInPage> Sites { get; } = [];
    public List<View> Made { get; } = [];
    public List<Uri> Outside { get; } = [];

    public override bool Available => Works;

    public override bool SoundStaysOffTheRadio() => !SoundAtRadio;

    public override ISdrPage Create()
    {
        var view = new View(this);
        Made.Add(view);
        return view;
    }

    public override void OpenOutside(Uri link) => Outside.Add(link);

    public sealed class View(StandInPages pages) : ISdrPage
    {
        private StandInPage? _site;

        private readonly Control _view = new Border { Background = Brushes.SteelBlue };
        Control ISdrPage.View => _view;
        public string? Url { get; private set; }
        public event Action? Loaded;
        public event Action<string>? Failed;
        public Func<Uri, bool>? Leaving { get; set; }

        public async void Show(string? url)
        {
            (Url, _site) = (url, null);
            if (url is null)
            {
                return;
            }
            await Task.Delay(100);
            if (Url != url)
            {
                return;
            }
            _site = pages.Sites.FirstOrDefault(site => url.StartsWith(site.Key, StringComparison.Ordinal)).Value;
            if (_site is null)
            {
                Failed?.Invoke(Loc.S("webSdrWindow.couldntConnect"));
            }
            else
            {
                Loaded?.Invoke();
            }
        }

        public Task<string> RunAsync(string script) => _site?.RunAsync(script) ?? Task.FromResult("null");
    }
}
