using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services;

/// TUNE — the Mac's TuneTone (CLAUDE.md "TUNE button"). Switches
/// MAIN to CW, keys a plain carrier so an external auto-tuner (ATU-100 Plus)
/// sees RF, and on the next press or after 20 s unkeys and puts the previous
/// mode back (only if the mode is still CW). No audio is sent. RF POWER is
/// set to 15 W for the carrier and put back afterwards (only if it still
/// reads 15 W, so a change made while tuning stays). Goes through
/// TransmitGate, judged as CW.
public sealed partial class RigSession
{
    public const int TuneTimeoutSeconds = 20;
    private const long TuneKeyLossGraceMs = 2000;
    private const long TuneKeyLossLimitMs = 1000;
    /// 15 W on the RFPOWER level scale (0–1 of 100 W).
    private const double TunePowerLevel = 0.15;
    private const double TunePowerTolerance = 0.005;

    private readonly RigPollTimer _tuneTimer;
    private long _tuneStartedMs;
    private long? _tuneKeyLostAtMs;
    private RigMode? _tunePreviousMode;
    private double? _tunePreviousPower;
    private TuneGuard? _tuneGuard;

    public bool IsTuning { get; private set; }
    public int TuneSecondsLeft { get; private set; } = TuneTimeoutSeconds;
    /// Why the last TUNE stopped or didn't start; null when it just ended.
    public string? TuneMessage { get; private set; }

    /// Why TUNE would be refused now; null when it would start.
    public string? TuneBlockReason() => IsTuning ? null : TuneRefusal();

    private string? TuneRefusal()
    {
        if (!IsConnected)
        {
            return Loc.S("digiLink.notConnected");
        }
        if (PttHeld || State.Ptt || State.MoxEnabled == true || SenderTransmits)
        {
            return Loc.S("digiLink.alreadyTransmitting");
        }
        if (_splitOn != true && _txSideSub == true)
        {
            return Loc.S("tune.txOnSub");
        }
        // The gate judges the transmission as it will be: in CW.
        var tx = Transmitter with { Mode = RigMode.Cw, IsC4fm = false };
        return TransmitGate.BlockReason(TransmitAction.PttOn, TransmitEnabled, tx, _privileges);
    }

    /// The TUNE button: starts, or stops a running one.
    public Task ToggleTuneAsync() => IsTuning ? StopTuneAsync(null) : StartTuneAsync();

    private async Task StartTuneAsync()
    {
        if (IsTuning || !IsConnected)
        {
            return;
        }
        // Null: through a hub.
        var client = Client;
        if (TuneBlockReason() is { } reason)
        {
            TuneMessage = reason;
            Say(reason);
            Notify(RigChange.Tune);
            return;
        }
        TuneMessage = null;
        TuneSecondsLeft = TuneTimeoutSeconds;
        if (Options.OpenTuneLink is { } open && !await OpenTuneGuardAsync(open))
        {
            return;
        }
        _tunePreviousMode = State.Mode;
        string powerNote;
        if (State.PowerLevel is not { } power)
        {
            _tunePreviousPower = null;
            powerNote = "power unknown, left alone";
        }
        else if (Math.Abs(power - TunePowerLevel) <= TunePowerTolerance)
        {
            _tunePreviousPower = null;
            powerNote = "already 15 W";
        }
        else
        {
            _tunePreviousPower = power;
            powerNote = $"power {Math.Round(power * 100)} W";
        }
        _tuneStartedMs = Environment.TickCount64;
        _tuneKeyLostAtMs = null;
        IsTuning = true;
        Notify(RigChange.Tune);
        AppLog.Write($"tune: started (was {_tunePreviousMode?.DisplayName() ?? "?"}, {powerNote})");
        try
        {
            await StopMemoryScanBeforeTransmitAsync();
            if (!IsTuning)
            {
                return;
            }
            // In order: mode, power, then key.
            if (_tunePreviousMode != RigMode.Cw)
            {
                await SendTuneModeAsync(client, RigMode.Cw);
            }
            if (_tunePreviousPower is not null && IsTuning)
            {
                // Same local update as the power slider, so the next poll
                // can't fight it; a failure here stops the tune before keying.
                await SendTunePowerAsync(client, TunePowerLevel);
            }
            if (!IsTuning)
            {
                // Stopped while the mode or power change was going out.
                await RestoreTuneModeAsync(client);
                await RestoreTunePowerAsync(client);
                return;
            }
            if (client is not null)
            {
                _keyedCount++;
                _mayBeKeyed = true;
                await client.SetPttAsync(true);
            }
            else if (!KeyThroughHub())
            {
                throw new InvalidOperationException(Loc.S("connection.connectionLost"));
            }
            _tuneTimer.Start();
        }
        catch (Exception ex)
        {
            AppLog.Write($"tune: start failed: {ex.Message}");
            await StopTuneAsync(Loc.F("mainWindow.setPTTFailedX", ex.Message));
        }
    }

    private async Task SendTuneModeAsync(RigctldClient? client, RigMode mode)
    {
        if (client is null)
        {
            SetHubMode(sub: false, mode.RawValue());
            return;
        }
        _commandGeneration++;
        await client.SetModeAsync(mode);
        State.Mode = mode;
    }

    /// Shown at once, so the next poll can't fight it.
    private async Task SendTunePowerAsync(RigctldClient? client, double level)
    {
        if (client is null)
        {
            await SetPowerLevelAsync(level);
            return;
        }
        ShowSentPowerLevel(level);
        await client.SetPowerLevelAsync(level);
    }

    /// The link must be open before anything is changed or keyed. That can take seconds,
    /// so the rules are checked again after it.
    private async Task<bool> OpenTuneGuardAsync(Func<Hub.ITxAudioLink> open)
    {
        IsTuning = true;   // a second press takes it back
        var guard = _tuneGuard = new TuneGuard(open());
        Notify(RigChange.Tune);
        var failure = await guard.Connected;
        if (_tuneGuard != guard)
        {
            return false;
        }
        if ((failure is null ? TuneRefusal() : Loc.F("voicePtt.audioLinkFailed", failure)) is not { } reason)
        {
            return true;
        }
        // Nothing to unkey: if the radio is keyed now, it isn't by this.
        AppLog.Write($"tune: not started: {reason}");
        IsTuning = false;
        _tuneGuard = null;
        guard.Finish();
        TuneMessage = reason;
        Say(reason);
        Notify(RigChange.Tune);
        return false;
    }

    /// Unkeys and restores the mode. <paramref name="reason"/> becomes the
    /// button's tooltip and the status line.
    private async Task StopTuneAsync(string? reason)
    {
        if (!IsTuning)
        {
            return;
        }
        IsTuning = false;
        _tuneTimer.Stop();
        TuneMessage = reason;
        if (reason is not null)
        {
            Say(reason);
        }
        Notify(RigChange.Tune);
        AppLog.Write($"tune: stopped{(reason is null ? "" : $": {reason}")}");
        var guard = _tuneGuard;
        _tuneGuard = null;
        var client = Client;
        if (client is null && (_hub is null || _linkLost))
        {
            guard?.Finish();
            return;
        }
        // Never gated, like every unkey.
        await SendPttOffAsync();
        guard?.Finish();
        await RestoreTuneModeAsync(client);
        await RestoreTunePowerAsync(client);
        if (client is null && reason is not null)
        {
            Say(reason);   // sending through a hub cleared it
        }
    }

    /// Only if the power still reads 15 W, so a change the operator made
    /// while tuning stays.
    private async Task RestoreTunePowerAsync(RigctldClient? client)
    {
        var previous = _tunePreviousPower;
        _tunePreviousPower = null;
        if (previous is { } level && TunePowerStillSet())
        {
            try
            {
                await SendTunePowerAsync(client, level);
            }
            catch (Exception ex)
            {
                Say(Loc.F("mainWindow.setPowerFailedX", ex.Message));
            }
        }
    }

    private bool TunePowerStillSet() =>
        State.PowerLevel is { } now && Math.Abs(now - TunePowerLevel) <= TunePowerTolerance;

    /// Only if the operator hasn't changed the mode meanwhile.
    private async Task RestoreTuneModeAsync(RigctldClient? client)
    {
        var previous = _tunePreviousMode;
        _tunePreviousMode = null;
        if (previous is { } mode && mode != RigMode.Cw && State.Mode == RigMode.Cw)
        {
            try
            {
                await SendTuneModeAsync(client, mode);
            }
            catch (Exception ex)
            {
                Say(Loc.F("mainWindow.setModeFailedX", ex.Message));
            }
        }
    }

    private async Task TuneTickAsync()
    {
        if (!IsTuning)
        {
            _tuneTimer.Stop();
            return;
        }
        var now = Environment.TickCount64;
        var elapsed = now - _tuneStartedMs;
        if (elapsed >= TuneTimeoutSeconds * 1000L)
        {
            await StopTuneAsync(Loc.F("tune.timeout", TuneTimeoutSeconds));
            return;
        }
        var left = (int)Math.Ceiling((TuneTimeoutSeconds * 1000L - elapsed) / 1000.0);
        if (left != TuneSecondsLeft)
        {
            TuneSecondsLeft = left;
            Notify(RigChange.Tune);
        }
        if (!IsConnected)
        {
            await StopTuneAsync(Loc.S("digiLink.notConnected"));
            return;
        }
        if (_tuneGuard?.Failure is { } broken)
        {
            await StopTuneAsync(Loc.F("voicePtt.audioLinkFailed", broken));
            return;
        }
        if (!TransmitEnabled)
        {
            await StopTuneAsync(Loc.S("tune.transmitOff"));
            return;
        }
        if (elapsed > TuneKeyLossGraceMs && !State.Ptt)
        {
            if (_tuneKeyLostAtMs is { } lostAt)
            {
                if (now - lostAt > TuneKeyLossLimitMs)
                {
                    await StopTuneAsync(Loc.S("tune.keyingEnded"));
                }
            }
            else
            {
                _tuneKeyLostAtMs = now;
            }
        }
        else
        {
            _tuneKeyLostAtMs = null;
        }
    }

    /// Disconnect or closing mid-tune: unkey and restore before the client
    /// goes.
    private void StopTuneBeforeDetach()
    {
        if (!IsTuning)
        {
            return;
        }
        IsTuning = false;
        _tuneTimer.Stop();
        AppLog.Write("tune: stopped by disconnect");
        var previous = _tunePreviousMode;
        _tunePreviousMode = null;
        var previousPower = _tunePreviousPower;
        _tunePreviousPower = null;
        if (_hub is not null)
        {
            UnkeyThroughHub();
            if (previous is { } mode && mode != RigMode.Cw && State.Mode == RigMode.Cw)
            {
                SetHubMode(sub: false, mode.RawValue());
            }
            if (previousPower is { } level && TunePowerStillSet())
            {
                _ = SetPowerLevelAsync(level);
            }
        }
        if (Client is { } client)
        {
            try
            {
                _mayBeKeyed = !client.SetPttAsync(false).Wait(TimeSpan.FromSeconds(1));
                if (previous is { } mode && mode != RigMode.Cw && State.Mode == RigMode.Cw)
                {
                    client.SetModeAsync(mode).Wait(TimeSpan.FromSeconds(1));
                }
                if (previousPower is { } level && TunePowerStillSet())
                {
                    ShowSentPowerLevel(level);
                    client.SetPowerLevelAsync(level).Wait(TimeSpan.FromSeconds(1));
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"tune: unkey before disconnect failed: {ex.Message}");
            }
        }
        _tuneGuard?.Finish();
        _tuneGuard = null;
        Notify(RigChange.Tune);
    }
}
