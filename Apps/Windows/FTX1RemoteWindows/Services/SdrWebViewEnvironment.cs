using Microsoft.Web.WebView2.Core;

namespace FTX1RemoteWindows.Services;

/// The one WebView2 environment every web view in this app shares (the
/// WebSDR page and the Stations window's websdr.org tab). WebView2 refuses
/// a second environment with different options on the same profile folder,
/// hence one shared instance.
/// - Profile in %LOCALAPPDATA%\FTX1RemoteWindows\WebView2 (an unpackaged
///   app's default is next to the .exe), persistent, so the Kiwi's own
///   localStorage — its saved name/callsign, `last_mode`, `last_zoom`,
///   volume — survives reloads and restarts, like WebKit's default store
///   on the Mac.
/// - Autoplay without a user gesture: Kiwis gate audio behind a "click to
///   start" overlay for the browser's autoplay policy; lifting it is what
///   lets a reload after a retune keep playing (the Mac's
///   mediaTypesRequiringUserActionForPlayback = []).
public static class SdrWebViewEnvironment
{
    private static Task<CoreWebView2Environment>? _environment;

    public static Task<CoreWebView2Environment> GetAsync() =>
        _environment ??= CoreWebView2Environment.CreateWithOptionsAsync(
            null,
            AppFolder.File("WebView2"),
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required" }).AsTask();
}
