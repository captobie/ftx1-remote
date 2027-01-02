namespace FTX1RemoteWindows.Services;

/// websdr.org, the directory of the classic WebSDRs, which each app's
/// Stations window shows as the web page it is. Its list may not be used by
/// other software without its maintainer's permission, so no app reads it:
/// clicking a station there leaves the site, and that address is the pick.
public static class WebSdrOrg
{
    public const string HomeUrl = "http://websdr.org/";

    /// websdr.org is a frameset around websdr.ewi.utwente.nl/org/ (port 80;
    /// the Twente receiver itself is on :8901, which is a station pick).
    public static bool IsDirectoryPage(Uri url)
    {
        var host = url.Host.ToLowerInvariant();
        if (host.Length == 0 || host is "websdr.org" or "www.websdr.org")
        {
            return true;
        }
        return host == "websdr.ewi.utwente.nl" && (url.IsDefaultPort || url.Port == 80);
    }
}
