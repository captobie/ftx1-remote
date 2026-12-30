namespace FTX1RemoteWindows.Services;

/// The WPSD Control Panel's words, for the Windows and Linux windows.
public static class WpsdText
{
    public static string ActionTitle(WpsdSystemAction action) => Loc.S(action switch
    {
        WpsdSystemAction.RestartServices => "wpsd.action.restartServices",
        WpsdSystemAction.UpdateHostFiles => "wpsd.action.updateHostFiles",
        WpsdSystemAction.Reboot => "wpsd.action.reboot",
        _ => "wpsd.action.shutdown",
    });

    public static string ActionConfirmation(WpsdSystemAction action) => Loc.S(action switch
    {
        WpsdSystemAction.RestartServices => "wpsd.confirm.restartServices",
        WpsdSystemAction.UpdateHostFiles => "wpsd.confirm.updateHostFiles",
        WpsdSystemAction.Reboot => "wpsd.confirm.reboot",
        _ => "wpsd.confirm.shutdown",
    });

    /// WpsdControlException in words (the Mac's WPSDErrorText).
    public static string ErrorText(WpsdControlException error) => error.Kind switch
    {
        WpsdControlErrorKind.NoHost => Loc.S("wpsd.noHost"),
        WpsdControlErrorKind.NoPassword => Loc.S("wpsd.error.noPassword"),
        WpsdControlErrorKind.Unauthorized => Loc.S("wpsd.error.unauthorized"),
        WpsdControlErrorKind.NotFound => Loc.S("wpsd.error.notFound"),
        WpsdControlErrorKind.HttpStatus => Loc.F("wpsd.error.httpStatus", error.Status),
        WpsdControlErrorKind.Network => Loc.F("wpsd.error.network", error.Detail),
        WpsdControlErrorKind.UnexpectedReply => Loc.S("wpsd.error.unexpectedReply"),
        WpsdControlErrorKind.YsfManagerUnavailable => Loc.S("wpsd.error.ysfManagerUnavailable"),
        _ => Loc.F("wpsd.error.linkRefused", error.Detail),
    };
}
