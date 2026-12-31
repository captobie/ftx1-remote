namespace FTX1RemoteWindows.Services;

/// Tuning in steps, by a wheel or arrow keys. Steps can come faster than the
/// radio takes them, so they add up on a target that is shown at once, and only
/// the newest one is sent.
public sealed partial class RigSession
{
    private sealed class Tuning
    {
        /// The frequency has been read since connecting: before that the state
        /// still holds the last session's.
        public bool Read;
        /// The VFO's own frequency, without the clarifier.
        public long? Target;
        public bool Sending;
        /// Counts the sends, for a poll to tell that its reading is older than one.
        public int Sends;
        /// _commandGeneration after the last send. Another command since then may
        /// have moved the VFO, and the target means nothing any more.
        public int Generation;
    }

    private readonly Tuning _mainTuning = new();
    private readonly Tuning _subTuning = new();

    private Tuning TuningOf(bool sub) => sub ? _subTuning : _mainTuning;

    /// What "FA" adds to MAIN's VFO while RX CLAR is on. Stepping from the
    /// frequency as read would add it again on every step.
    private long ReceiveOffsetHz(bool sub) =>
        !sub && State.MainClarifier is { RxOn: true } clarifier ? clarifier.OffsetHz : 0;

    private long? TargetHz(bool sub)
    {
        var tuning = TuningOf(sub);
        return tuning.Sending || tuning.Generation == _commandGeneration ? tuning.Target : null;
    }

    /// A box's frequency: where it is being tuned to, else as last read. Null
    /// before the first read and while not connected.
    public long? ShownFrequencyHz(bool sub)
    {
        if (!IsConnected)
        {
            return null;
        }
        if (TargetHz(sub) is { } target)
        {
            return target + ReceiveOffsetHz(sub);
        }
        var hz = sub ? State.SecondaryFrequencyHz ?? 0 : State.FrequencyHz;
        return TuningOf(sub).Read && hz > 0 ? hz : null;
    }

    public async Task StepFrequencyAsync(bool sub, long deltaHz)
    {
        if (ShownFrequencyHz(sub) is not { } shown || shown - ReceiveOffsetHz(sub) + deltaHz <= 0)
        {
            return;
        }
        var tuning = TuningOf(sub);
        tuning.Target = shown - ReceiveOffsetHz(sub) + deltaHz;
        tuning.Generation = _commandGeneration;
        var change = sub ? RigChange.SubFrequency : RigChange.MainFrequency;
        Notify(change);
        if (tuning.Sending)
        {
            return;   // sent when the one before it has landed
        }
        tuning.Sending = true;
        try
        {
            long? sent = null;
            while (tuning.Target is { } hz && hz != sent)
            {
                var expected = _commandGeneration + 1;
                tuning.Sends++;
                await (sub ? SetSubFrequencyAsync(hz) : SetMainFrequencyAsync(hz));
                if (_commandGeneration != expected)
                {
                    break;   // something else moved a VFO meanwhile: the poll tells
                }
                sent = hz;
                tuning.Generation = expected;
                // For whatever starts from the frequency next, before a poll reads it.
                if (sub)
                {
                    State.SecondaryFrequencyHz = hz;
                }
                else
                {
                    State.FrequencyHz = hz + ReceiveOffsetHz(sub);
                }
                if (_hub is not null)
                {
                    await Task.Delay(HubTuningPause);
                }
            }
        }
        catch (Exception ex)
        {
            tuning.Target = null;
            Say(Loc.F("mainWindow.setFrequencyFailedX", ex.Message));
        }
        finally
        {
            tuning.Sending = false;
        }
        Notify(change);
    }

    /// A poll read this side's frequency, with <paramref name="sends"/> steps sent when
    /// it began. False: a step has landed since, and the reading, though answered before
    /// it, got here after it. Showing it would take the step back until the next poll.
    /// One begun after the send is the frequency that was set, or a refusal shows.
    private bool FrequencyWasRead(bool sub, int sends)
    {
        var tuning = TuningOf(sub);
        if (sends != tuning.Sends && !tuning.Sending)
        {
            return false;
        }
        tuning.Read = true;
        if (!tuning.Sending)
        {
            tuning.Target = null;
        }
        return true;
    }

    private void ForgetTuning()
    {
        foreach (var tuning in new[] { _mainTuning, _subTuning })
        {
            tuning.Read = false;
            tuning.Target = null;
        }
    }
}
