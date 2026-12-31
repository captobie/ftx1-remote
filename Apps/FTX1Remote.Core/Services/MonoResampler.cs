using NAudio.Dsp;

namespace FTX1RemoteWindows.Services;

/// One channel of audio at another rate, by NAudio's WDL resampler in windowed-sinc
/// mode. Long-lived, so the filter's state carries from chunk to chunk. One caller at a
/// time.
/// <param name="sincSize">Filter length, in input samples.</param>
public sealed class MonoResampler(int outputRate, int sincSize)
{
    private const int SincInterpSize = 32;

    private WdlResampler? _resampler;
    private int _inputRate;
    private float[] _out = [];

    /// Valid until the next call. The first chunk after a change of rate comes out short:
    /// the filter is still filling.
    public ReadOnlySpan<float> Resample(ReadOnlySpan<float> samples, int inputRate)
    {
        if (_resampler is null || inputRate != _inputRate)
        {
            _resampler = new WdlResampler();
            _resampler.SetMode(true, 0, true, sincSize, SincInterpSize);
            _resampler.SetFeedMode(true);
            _resampler.SetRates(inputRate, outputRate);
            _inputRate = inputRate;
        }

        var resampler = _resampler;
        var outCapacity = (int)((long)samples.Length * outputRate / inputRate) + 16;
        if (_out.Length < outCapacity)
        {
            _out = new float[outCapacity];
        }

        var produced = 0;
        var remaining = samples;
        while (!remaining.IsEmpty)
        {
            var accepted = resampler.ResamplePrepare(remaining.Length, 1, out var inBuffer, out var inOffset);
            if (accepted <= 0)
            {
                break;
            }
            accepted = Math.Min(accepted, remaining.Length);
            remaining[..accepted].CopyTo(inBuffer.AsSpan(inOffset, accepted));
            remaining = remaining[accepted..];
            if (produced >= _out.Length)
            {
                Array.Resize(ref _out, _out.Length * 2);
            }
            produced += resampler.ResampleOut(_out, produced, accepted, _out.Length - produced, 1);
        }
        return _out.AsSpan(0, produced);
    }
}
