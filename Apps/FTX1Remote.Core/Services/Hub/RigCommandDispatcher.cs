using System.Threading.Channels;
using FTX1RemoteWindows.Models;

namespace FTX1RemoteWindows.Services.Hub;

/// Runs the iPad's commands (Apps/Windows/README.md, "Desktop hub for the
/// iPad", phase 2): one FIFO for every client, as the Mac's
/// RigWebSocketServer orders everything through one stream, each command
/// run to completion on the session's thread before the next. Each goes
/// through the RigSession method a window's own control uses, so the window
/// shows what the iPad changed and the two can't drift apart; where there is
/// no such control, the Mac's HubService/CommandQueue behaviour.
///
/// Before a command runs: the transmit gate and value checks
/// (HubCommandPolicy.RefusalReason), then the memory-scan stop-before rule
/// (HubCommandPolicy.MemoryScanStop, through the session's own scan stop).
/// Refused and unmapped commands are logged ("hub: …") and dropped, and the
/// client is told why (CommandRefusedWire).
public sealed class RigCommandDispatcher(RigSession session, HubHost host)
{
    /// Deep enough for a burst of slider releases; a client that floods
    /// past it has its commands dropped (logged) rather than the receive
    /// loop blocking.
    private const int QueueLimit = 256;

    /// What goes through the FIFO: commands, the PTT holder's TX audio
    /// (phase 5) — in the same queue, so a client's ptt=true has keyed the
    /// rig before its first frame is looked at — and unkeys the app
    /// synthesizes (holder disconnect, the silence watchdog).
    private abstract record Item(int ClientId);
    private sealed record CommandItem(int ClientId, RigCommand Command) : Item(ClientId);
    private sealed record TxAudioItem(int ClientId, byte[] Pcm) : Item(ClientId);
    private sealed record UnkeyItem(int ClientId, string Reason) : Item(ClientId);
    private sealed record KeyerStopItem(int ClientId, string Reason) : Item(ClientId);

    private readonly Channel<Item> _queue = Channel.CreateBounded<Item>(
        new BoundedChannelOptions(QueueLimit) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    /// From the hub's receive loops, on any thread.
    public void Enqueue(int clientId, RigCommand command)
    {
        if (!_queue.Writer.TryWrite(new CommandItem(clientId, command)))
        {
            AppLog.Write($"hub: client {clientId}: {command} dropped (command queue full)");
            Tell(clientId, command, "too many commands at once");
        }
    }

    /// The PTT holder's TX audio (HubServer.TxAudioReceived), on any thread.
    public void EnqueueTxAudio(int clientId, byte[] pcm)
    {
        if (!_queue.Writer.TryWrite(new TxAudioItem(clientId, pcm)))
        {
            AppLog.Write($"hub: client {clientId}: TX audio frame dropped (command queue full)");
        }
    }

    /// The PTT holder disconnected (HubServer.PttHolderDisconnected).
    public void EnqueueHolderDisconnected(int clientId) =>
        EnqueueUnkey(clientId, $"client {clientId}, holder disconnect");

    /// An unkey the app decided on (the silence watchdog), behind whatever is
    /// queued already. Always accepted: the queue's limit is for clients.
    public void EnqueueUnkey(int clientId, string reason)
    {
        if (!_queue.Writer.TryWrite(new UnkeyItem(clientId, reason)))
        {
            // Full of a flood from some client; unkey out of order rather
            // than not at all.
            AppLog.Write($"hub: command queue full — unkeying at once ({reason})");
            _ = host.UnkeyAsync(reason);
        }
    }

    /// The client that last played the keyer disconnected
    /// (HubServer.KeyerPlayerDisconnected): a confirmed "KY00", behind its
    /// last command so a play still queued can't start after it.
    public void EnqueueKeyerPlayerDisconnected(int clientId)
    {
        var reason = $"client {clientId}, keyer player disconnect";
        if (!_queue.Writer.TryWrite(new KeyerStopItem(clientId, reason)))
        {
            AppLog.Write($"hub: command queue full — stopping the keyer at once ({reason})");
            _ = host.StopKeyerConfirmedAsync(reason);
        }
    }

    /// The FIFO. Start once, on the session's thread: its awaits resume there.
    public async Task RunAsync()
    {
        await foreach (var item in _queue.Reader.ReadAllAsync())
        {
            try
            {
                switch (item)
                {
                    case CommandItem c:
                        await ExecuteAsync(c.ClientId, c.Command);
                        break;
                    case TxAudioItem a:
                        host.TransmitAudio(a.ClientId, a.Pcm);
                        break;
                    case UnkeyItem u:
                        await host.UnkeyAsync(u.Reason);
                        break;
                    case KeyerStopItem k:
                        await host.StopKeyerConfirmedAsync(k.Reason);
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"hub: client {item.ClientId}: {item} failed: {ex.Message}");
            }
        }
    }

    private void Tell(int clientId, RigCommand command, string reason, string? code = null) =>
        host.Server.SendRefusal(clientId, new CommandRefusedWire { Command = command.Name, Reason = reason, Code = code });

    /// What the session or its controls say while a command runs is that command's: a
    /// refusal of their own, or a failure on the way to the radio.
    private async Task ExecuteAsync(int clientId, RigCommand command)
    {
        string? said = null;
        void Hear(string message) => said = message;
        session.Message += Hear;
        session.Menu.StatusMessage += Hear;
        session.Filter.StatusMessage += Hear;
        try
        {
            await RunCommandAsync(clientId, command);
        }
        finally
        {
            session.Message -= Hear;
            session.Menu.StatusMessage -= Hear;
            session.Filter.StatusMessage -= Hear;
        }
        if (said is { Length: > 0 })
        {
            Tell(clientId, command, said);
        }
    }

    private async Task RunCommandAsync(int clientId, RigCommand command)
    {
        void Log(string message) => AppLog.Write($"hub: client {clientId}: {command} — {message}");
        void Refuse(string reason, string? code = null)
        {
            Log($"refused: {reason}");
            Tell(clientId, command, reason, code);
        }
        // The gate's first check, and the one a client can put in its own words.
        string? CodeOfGate() => HubCommandPolicy.TransmitActionFor(command) is not null && !session.Options.TransmitEnabled()
            ? CommandRefusedWire.TransmitLocked : null;

        // The hub's own settings: no rig needed.
        switch (command)
        {
            case SetTransmitEnabled t:
                Log($"Enable Transmit {(t.On ? "on" : "off")}");
                await host.Options.SetTransmitEnabledAsync(t.On);
                return;
            case SetAudioChannelsSwapped s:
                Log("audio channel override");
                session.SwapTracker.SetManually(s.On, "manual toggle from a hub client");
                return;
            case RefreshMemoryList:
                // The Mem List window's Refresh; a read already running
                // isn't started again (the iPad asks on its own when it has
                // no list yet).
                if (host.RefreshMemoryList())
                {
                    Log("reading the list");
                }
                else
                {
                    Refuse("not connected to the rig", CommandRefusedWire.NotConnected);
                }
                return;
        }

        if (HubCommandPolicy.RefusalReason(command, session.Options.TransmitEnabled(), session.Transmitter, session.Privileges) is { } reason)
        {
            Refuse(reason, CodeOfGate());
            return;
        }
        // Not over another transmitter: a keyer play would key on top of
        // it (or, for a straight key through the Pi, under it).
        if (command is PlayCwTextMemory { Value: not 0 } && host.KeyerPlayRefusal() is { } busy)
        {
            Refuse(busy);
            return;
        }
        if (session.Client is not { } client)
        {
            Refuse("not connected to the rig", CommandRefusedWire.NotConnected);
            return;
        }
        AppLog.Write($"hub: client {clientId}: {command}");
        if (session.State.MemoryScanActive && HubCommandPolicy.MemoryScanStop(command, session.State.MemoryScanSub) is { } stop)
        {
            await session.StopMemoryScanForAsync(client, null,
                stop == HubScanStop.Keep ? ScanStopTxSide.Keep : ScanStopTxSide.Restore);
            // The lock may have gone on, or the hub be stopping, meanwhile.
            if (HubCommandPolicy.RefusalReason(command, session.Options.TransmitEnabled(), session.Transmitter, session.Privileges) is { } late)
            {
                Refuse(late, CodeOfGate());
                return;
            }
        }

        var menu = session.Menu;
        var filter = session.Filter;
        switch (command)
        {
            // VFOs, mode, band, power
            case SetFrequency c: await session.SetMainFrequencyAsync(c.Hz); break;
            case SetSecondaryFrequency c: await session.SetSubFrequencyAsync(c.Hz); break;
            case SwapActiveVfo: await session.SwapVfoAsync(); break;
            case SetMode { Mode: HubMode.C4fm }: await session.SetMainModeC4fmAsync(); break;
            case SetMode c: await session.SetMainModeAsync(RigModeExtensions.FromRawValue(c.Mode)!.Value); break;
            case SetSecondaryMode c: await session.SetSubModeAsync(RigModeExtensions.FromRawValue(c.Mode), c.Mode == HubMode.C4fm); break;
            case SetBand c: await session.SetBandAsync(BandPlan.BandNamed(c.Band)!); break;
            // Through the gate and scan stop above; keys like a window's
            // PTT button.
            case SetPtt { On: true }: await host.KeyAsync(clientId); break;
            // Any client's release unkeys (the Mac forwards it too); only
            // the holder's clears the holder (HubServer).
            case SetPtt:
                await host.UnkeyAsync(host.KeyedBy == clientId
                    ? $"client {clientId}, holder release"
                    : $"release from client {clientId}");
                break;
            case SetPowerLevel c: await session.SetPowerLevelAsync(c.Value); break;
            case SetTxSide c: await session.SetTxSideAsync(c.Side == FilterSide.Sub); break;

            // MENU grid, SSB page
            case SetDisplayLevel c: await menu.SetDisplayLevelAsync(c.Value); break;
            case SetDisplayPeak c: await menu.SetDisplayPeakAsync(c.Value); break;
            case SetDisplayMarker c: await menu.SetDisplayMarkerAsync(c.On); break;
            case SetDisplayColor c: await menu.SetDisplayColorAsync(c.Value); break;
            case SetDisplayContrast c: await menu.SetDisplayContrastAsync(c.Value); break;
            case SetDisplayDimmer c: await menu.SetDisplayDimmerAsync(c.Value); break;
            case SetMox c: await host.SetMoxAsync(c.On); break;
            case SetAtt c: await menu.SetAttAsync(c.On); break;
            case SetPreamp c: await menu.SetPreampAsync(c.Value); break;
            case SetDnf c: await menu.SetDnfAsync(c.On); break;
            case SetAgc c: await menu.SetAgcAsync(c.Value); break;
            case SetMicEq c: await menu.SetMicEqAsync(c.On); break;
            case SetProcLevel c: await menu.SetProcLevelAsync(c.Value); break;
            case TriggerAntennaTune: await menu.TriggerAntennaTuneAsync(); break;
            case SetTuner c: await menu.SetTunerAsync(c.On); break;
            case SetNbLevel c: await menu.SetNbLevelAsync(c.Value); break;
            case SetDnrLevel c: await menu.SetDnrLevelAsync(c.Value); break;
            case SetAntSelect c: await menu.SetAntSelectAsync(c.Value); break;
            case SetMicGain c: await menu.SetMicGainAsync(c.Value); break;
            case SetAmcLevel c: await menu.SetAmcLevelAsync(c.Value); break;
            case SetVox c: await menu.SetVoxAsync(c.On); break;
            case SetVoxGain c: await menu.SetVoxGainAsync(c.Value); break;
            case SetVoxDelay c: await menu.SetVoxDelayAsync(c.Value); break;
            case SetTxw c: await menu.SetTxwAsync(c.On); break;
            // The window's SPLIT button (the Mac's RigCommand.setSplit). The
            // iPad doesn't send it yet.
            case SetSplit c: await session.SetSplitAsync(c.On); break;

            // MENU grid, CW page
            case SetMoniLevel c: await menu.SetMoniLevelAsync(c.Value); break;
            case SetKeyer c: await menu.SetKeyerAsync(c.On); break;
            case SetBreakIn c: await menu.SetBreakInAsync(c.On); break;
            case SetCwSpeed c: await menu.SetCwSpeedAsync(c.Value); break;
            case SetCwPitch c: await menu.SetCwPitchAsync(c.Value); break;
            case SetBreakInDelay c: await menu.SetBreakInDelayAsync(c.Value); break;
            case TriggerZeroIn: await menu.TriggerZeroInAsync(); break;
            case SetCwSpot c: await menu.SetCwSpotAsync(c.On); break;
            // CW MESSAGE memory: a disabled placeholder in every grid, so no
            // client sends these today; the Mac's CommandQueue mapping. The
            // play is gated above, and the scan was stopped (Keep).
            case SelectCwMessageChannel c: await client.SetRawIntAsync("LM0", c.Value, 1); break;
            case SetCwMessageRecording c: await client.SetRawBoolAsync("LM1", c.On); break;
            case PlayCwMessage c: await client.SetRawIntAsync("KY1", c.Value, 1); break;
            // The CW send pane's own "KY0n" (CwSender). The keyer memory
            // write that goes before it is cw_keyer (HubServer, phase 6).
            case PlayCwTextMemory c:
                if (c.Value != 0)
                {
                    // Before it goes out, as with PTT.
                    host.KeyerPlayed();
                }
                await client.SetRawIntAsync("KY0", c.Value, 1);
                if (c.Value == 0)
                {
                    host.KeyerStopped();
                }
                break;

            // MENU grid, FM page
            case SetRepeaterShift c: await menu.SetRepeaterShiftAsync(c.Value); break;
            case SetAprsBeaconType c: await menu.SetAprsBeaconTypeAsync(c.Value); break;
            case SetFmChannelStep c: await menu.SetFmChannelStepAsync(c.Value); break;
            case SetSquelchType c: await menu.SetSquelchTypeAsync(c.Value); break;
            case SetToneFrequency c: await menu.SetToneIndexAsync(c.Value); break;
            case SetDcsCode c: await menu.SetDcsIndexAsync(c.Value); break;
            // Deep Settings: the dialog's own write (DeepSettingsDialog).
            case SetMenuItem c: await client.SetMenuItemAsync(c.P1, c.P2, c.P3, c.RawValue); break;

            // Filter rows
            case SetFilterWidth c: await filter.SetWidthAsync(c.Value); break;
            case SetIfShift c: await filter.SetShiftAsync(c.Value); break;
            case SetNotch c: await filter.SetNotchAsync(c.On); break;
            case SetNotchFrequency c: await filter.SetNotchFrequencyAsync(c.Value); break;
            case SetContour c: await filter.SetContourAsync(c.On); break;
            case SetContourFrequency c: await filter.SetContourFrequencyAsync(c.Value); break;
            case SetApf c: await filter.SetApfAsync(c.On); break;
            case SetApfOffset c: await filter.SetApfOffsetAsync(c.Value); break;
            case SetNarrow c: await filter.SetNarrowAsync(c.On); break;
            // The clarifier row's setters (refused there while keyed).
            case SetClarifierOffset c: await filter.SetClarifierOffsetAsync(c.Side, c.Hz); break;
            case SetClarifierRx c: await filter.SetClarifierRxAsync(c.Side, c.On); break;
            case SetClarifierTx c: await filter.SetClarifierTxAsync(c.Side, c.On); break;
            case SetFilterSide c:
                if (!filter.SelectSide(c.Side))
                {
                    Refuse("SUB isn't shown in single-receive display");
                }
                break;

            // Memory channels and scan
            case SetVfoMemoryMode c: await session.SetVfoMemoryModeAsync(c.On); break;
            case SetSubVfoMemoryMode c: await session.SetSubVfoMemoryModeAsync(c.On); break;
            case SetMemoryChannel c: await session.SetMemoryChannelAsync(sub: false, c.Value); break;
            case SetSubMemoryChannel c: await session.SetMemoryChannelAsync(sub: true, c.Value); break;
            case StepMemoryChannel c: await session.StepMemoryChannelAsync(sub: false, up: c.On); break;
            case StepSubMemoryChannel c: await session.StepMemoryChannelAsync(sub: true, up: c.On); break;
            case RecallMemoryChannel c: await session.RecallMemoryChannelAsync(c.Channel, c.Sub); break;
            case SetMemoryScan { Direction: MemoryScanDirection.Off }: await session.StopMemoryScanFromButtonAsync(); break;
            // Also the iPad's Skip: the same scan again resumes past a busy
            // channel (the Mac sends it the same way).
            case SetMemoryScan c: await session.StartMemoryScanAsync(c.Side == FilterSide.Sub, c.Direction == MemoryScanDirection.Up); break;

            default:
                Refuse("this hub doesn't know the command");
                break;
        }
    }
}
