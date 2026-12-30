namespace FTX1RemoteWindows.Services.CwKey;

/// The CW Key window's settings, as each app saves them.
public sealed class CwKeySettings
{
    /// The Arduino key interface's serial port; empty = not set.
    public string InterfacePort { get; set; } = "";
    /// The rig's second USB port (the CP210x Standard COM port); never
    /// the CAT port rigctld uses.
    public string KeyingPort { get; set; } = "";
    public CwKeyingLine KeyingLine { get; set; } = CwKeyingLine.Rts;
    /// Line cleared = key down. Off by default (see ModemLineCwKeyer).
    public bool InvertedPolarity { get; set; }
    /// Local and Remote keep their own delay: Remote needs room for
    /// Tailscale's jitter.
    public int PlayoutDelayMs { get; set; } = 150;
    public int RemotePlayoutDelayMs { get; set; } = 300;
    public int RemoteHeartbeatTimeoutMs { get; set; } = 1000;
    public int MaxKeyDownSeconds { get; set; } = 5;
    public int KeyerWpm { get; set; } = 20;
    public bool KeyerFollowsRig { get; set; }
    public bool IambicModeB { get; set; } = true;
    public bool PaddleReversed { get; set; }
    public bool SidetoneOn { get; set; } = true;
    public bool UseMidi { get; set; }
    /// A MIDI input's name; empty = the first HaliKey found.
    public string MidiDevice { get; set; } = "";
    public CwKeyType KeyType { get; set; } = CwKeyType.Paddle;
    public double SidetoneLevel { get; set; } = 0.25;
}
