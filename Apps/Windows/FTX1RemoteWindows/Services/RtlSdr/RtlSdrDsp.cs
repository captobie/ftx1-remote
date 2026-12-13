using System.Numerics;
using System.Runtime.InteropServices;

namespace FTX1RemoteWindows.Services;

// The receiver for an RTL-SDR's raw IQ (RtlSdrSession): what a KiwiSDR does
// on its own board — demodulate one channel and draw the waterfall — done
// here. A port of the Mac's RTLSDRDSP.swift (the Swift file stays the source
// of truth): the same filters, rates and constants, with System.Numerics
// vectors in place of vDSP. Not thread-safe: the session uses it under its
// own lock only.

/// Windowed-sinc filter design.
public static class RtlFilterDesign
{
    /// A lowpass with unity gain at DC, Blackman window. cutoffHz is the
    /// −6 dB point; the transition is about 5.5 × sampleRate / taps wide.
    public static float[] Lowpass(double cutoffHz, double sampleRate, int taps)
    {
        var count = taps | 1;
        var middle = (count - 1) / 2.0;
        var fc = cutoffHz / sampleRate;
        var h = new double[count];
        var sum = 0.0;
        for (var n = 0; n < count; n++)
        {
            var x = n - middle;
            var sinc = x == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * x) / (Math.PI * x);
            var w = 0.42 - 0.5 * Math.Cos(2 * Math.PI * n / (count - 1)) + 0.08 * Math.Cos(4 * Math.PI * n / (count - 1));
            h[n] = sinc * w;
            sum += h[n];
        }
        return h.Select(v => (float)(v / sum)).ToArray();
    }
}

/// A real FIR that keeps every factor-th output (1 = plain filtering),
/// carrying its history across blocks (vDSP_desamp's sum, not reversed —
/// the taps are symmetric).
public sealed class RtlDecimator
{
    private float[] _taps;
    private float[] _buffer;
    private int _count;

    public int Factor { get; }
    public int Length => _taps.Length;

    public RtlDecimator(float[] taps, int factor)
    {
        _taps = taps;
        Factor = factor;
        _buffer = new float[Math.Max(taps.Length * 4, 4096)];
        _count = taps.Length - 1;
    }

    /// New taps of the same length keep the history (a passband change
    /// mid-stream); another length restarts it.
    public void SetTaps(float[] taps)
    {
        if (taps.Length != _taps.Length)
        {
            Array.Clear(_buffer);
            _count = taps.Length - 1;
        }
        _taps = taps;
    }

    public void Reset()
    {
        Array.Clear(_buffer);
        _count = _taps.Length - 1;
    }

    public float[] Process(ReadOnlySpan<float> input)
    {
        if (_count + input.Length > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _count + input.Length));
        }
        input.CopyTo(_buffer.AsSpan(_count));
        _count += input.Length;
        var length = _taps.Length;
        if (_count < length)
        {
            return [];
        }
        var outputs = (_count - length) / Factor + 1;
        var output = new float[outputs];
        var taps = _taps.AsSpan();
        for (var k = 0; k < outputs; k++)
        {
            output[k] = Dot(_buffer.AsSpan(k * Factor, length), taps);
        }
        var consumed = outputs * Factor;
        _buffer.AsSpan(consumed, _count - consumed).CopyTo(_buffer);
        _count -= consumed;
        return output;
    }

    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var n = a.Length;
        var sum = 0f;
        var i = 0;
        if (Vector.IsHardwareAccelerated && n >= Vector<float>.Count)
        {
            var va = MemoryMarshal.Cast<float, Vector<float>>(a);
            var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
            var acc = Vector<float>.Zero;
            for (var v = 0; v < va.Length; v++)
            {
                acc += va[v] * vb[v];
            }
            sum = Vector.Dot(acc, Vector<float>.One);
            i = va.Length * Vector<float>.Count;
        }
        for (; i < n; i++)
        {
            sum += a[i] * b[i];
        }
        return sum;
    }
}

/// One channel out of the IQ, as 32 kHz mono audio. Narrow modes: mixed to
/// baseband, decimated to 32 kHz, filtered to the passband, demodulated
/// (USB/LSB/CW real part, AM envelope, FM discriminator), AGC'd (not FM).
/// Wide FM: decimated to 256 kHz instead, discriminated there, lowpassed to
/// 15 kHz (mono), decimated to 32 kHz and de-emphasised (75 µs). Both FM
/// modes have a noise squelch (Squelch), opened by how far the
/// discriminator's noise has quieted.
public sealed class RtlChannelReceiver
{
    public const double ChannelRate = 32_000;
    public const double WideRate = 256_000;
    public const double AudioRate = 32_000;

    private const int ChannelTaps = 255;
    /// Pure noise through the discriminator: the first difference of a
    /// uniform phase step has a mean square of ~2π²/3 (≈ 8.2 dB).
    private static readonly double NoiseReferenceDb = 10 * Math.Log10(2 * Math.PI * Math.PI / 3);

    public double InputRate { get; }
    /// The tuner's centre; the carrier sits CarrierHz − CentreHz from it.
    public int CentreHz { get; set; }
    public KiwiTuning Tuning { get; private set; } = KiwiTuning.Of(0, KiwiSdrMode.Usb);
    /// 0 = always open; 1 = only a fully quieted carrier opens it.
    public double Squelch { get; set; }
    /// Whether FM audio is passing (the squelch is open).
    public bool SquelchOpen { get; private set; } = true;

    private double _ncoPhase;
    private readonly RtlDecimator _stage1I, _stage1Q, _stage2I, _stage2Q;
    private readonly RtlDecimator _channelI, _channelQ, _audioLowpass;
    private readonly RtlDecimator _wideI, _wideQ, _wideChannelI, _wideChannelQ, _wideAudio;
    private float _deemphasis;
    private double _channelShiftPhase;
    private double _unshiftPhase;
    private float _previousI, _previousQ, _previousPhaseStep;
    private float _amDc;
    private float _agcPeak;
    private int _agcHold;
    private double _noiseDb = 10;
    private int _squelchHang;
    private double _powerSum;
    private int _powerCount;

    public RtlChannelReceiver(double inputRate)
    {
        InputRate = inputRate;
        // 1.024 MHz → 128 kHz: flat to 40 kHz, gone well before 112 kHz.
        var s1 = RtlFilterDesign.Lowpass(50_000, inputRate, 63);
        _stage1I = new RtlDecimator(s1, 8);
        _stage1Q = new RtlDecimator(s1, 8);
        // 128 kHz → 32 kHz: flat to ~14 kHz, gone by ~20 kHz.
        var s2 = RtlFilterDesign.Lowpass(16_000, inputRate / 8, 95);
        _stage2I = new RtlDecimator(s2, 4);
        _stage2Q = new RtlDecimator(s2, 4);
        var ch = RtlFilterDesign.Lowpass(1_200, ChannelRate, ChannelTaps);
        _channelI = new RtlDecimator(ch, 1);
        _channelQ = new RtlDecimator(ch, 1);
        _audioLowpass = new RtlDecimator(RtlFilterDesign.Lowpass(7_000, ChannelRate, 63), 1);
        // 1.024 MHz → 256 kHz for broadcast FM (±100 kHz kept).
        var w1 = RtlFilterDesign.Lowpass(120_000, inputRate, 127);
        _wideI = new RtlDecimator(w1, (int)(inputRate / WideRate));
        _wideQ = new RtlDecimator(w1, (int)(inputRate / WideRate));
        var wc = RtlFilterDesign.Lowpass(100_000, WideRate, 63);
        _wideChannelI = new RtlDecimator(wc, 1);
        _wideChannelQ = new RtlDecimator(wc, 1);
        // 15 kHz mono, everything from the 19 kHz pilot up gone before ÷8.
        _wideAudio = new RtlDecimator(RtlFilterDesign.Lowpass(15_500, WideRate, 401), (int)(WideRate / AudioRate));
    }

    public void SetTuning(KiwiTuning tuning)
    {
        var widthChanged = tuning.HighCut - tuning.LowCut != Tuning.HighCut - Tuning.LowCut;
        var modeChanged = tuning.Mode != Tuning.Mode;
        Tuning = tuning;
        if (widthChanged || modeChanged)
        {
            var half = Math.Max(tuning.HighCut - tuning.LowCut, 60) / 2.0;
            if (tuning.Mode == KiwiSdrMode.Wfm)
            {
                var taps = RtlFilterDesign.Lowpass(Math.Min(half, 120_000), WideRate, 63);
                _wideChannelI.SetTaps(taps);
                _wideChannelQ.SetTaps(taps);
            }
            else
            {
                var taps = RtlFilterDesign.Lowpass(Math.Min(half, 14_000), ChannelRate, ChannelTaps);
                _channelI.SetTaps(taps);
                _channelQ.SetTaps(taps);
            }
        }
        if (modeChanged)
        {
            _agcPeak = 0;
            _amDc = 0;
            _deemphasis = 0;
            _noiseDb = NoiseReferenceDb;
            SquelchOpen = !IsFm;
        }
    }

    private bool IsFm => Tuning.Mode is KiwiSdrMode.Fm or KiwiSdrMode.Wfm;

    /// The carrier's offset from the tuner's centre.
    public int OffsetHz => Tuning.CarrierHz - CentreHz;

    /// A retune of the tuner: filters keep running, the AGC restarts.
    public void ResetForRetune()
    {
        _agcPeak = 0;
        _agcHold = 0;
    }

    /// Mean channel power since the last call, dB relative to full scale
    /// (null if no samples went through).
    public double? TakePowerDbfs()
    {
        if (_powerCount <= 0)
        {
            return null;
        }
        var mean = _powerSum / _powerCount;
        _powerSum = 0;
        _powerCount = 0;
        return 10 * Math.Log10(mean + 1e-20);
    }

    /// One block of IQ (±1 full scale) in; audio at 32 kHz out.
    public float[] Process(float[] i, float[] q)
    {
        if (i.Length == 0)
        {
            return [];
        }
        var (mixedI, mixedQ) = MixToBaseband(i, q);
        if (Tuning.Mode == KiwiSdrMode.Wfm)
        {
            return ProcessWide(_wideI.Process(mixedI), _wideQ.Process(mixedQ));
        }
        var i2 = _stage2I.Process(_stage1I.Process(mixedI));
        var q2 = _stage2Q.Process(_stage1Q.Process(mixedQ));
        return ProcessNarrow(i2, q2);
    }

    /// The carrier to 0 Hz: a rotator at the IQ rate (exact phase restarted
    /// each block, so its rounding can't drift).
    private (float[] I, float[] Q) MixToBaseband(float[] i, float[] q)
    {
        var count = i.Length;
        var step = -2 * Math.PI * OffsetHz / InputRate;
        var c = Math.Cos(_ncoPhase);
        var s = Math.Sin(_ncoPhase);
        var dc = Math.Cos(step);
        var ds = Math.Sin(step);
        var mixedI = new float[count];
        var mixedQ = new float[count];
        for (var k = 0; k < count; k++)
        {
            // (i + jq)(c + js) = (ic − qs) + j(is + qc)
            mixedI[k] = (float)(i[k] * c - q[k] * s);
            mixedQ[k] = (float)(i[k] * s + q[k] * c);
            var nc = c * dc - s * ds;
            s = c * ds + s * dc;
            c = nc;
        }
        _ncoPhase = Math.IEEERemainder(_ncoPhase + step * count, 2 * Math.PI);
        return (mixedI, mixedQ);
    }

    private void AccumulatePower(float[] fi, float[] fq)
    {
        var m = Math.Min(fi.Length, fq.Length);
        if (m == 0)
        {
            return;
        }
        double sum = 0;
        for (var k = 0; k < m; k++)
        {
            sum += fi[k] * fi[k] + fq[k] * fq[k];
        }
        _powerSum += sum;
        _powerCount += m;
    }

    /// Phase steps between successive samples (radians).
    private float[] Discriminate(float[] fi, float[] fq)
    {
        var m = Math.Min(fi.Length, fq.Length);
        var steps = new float[m];
        var li = _previousI;
        var lq = _previousQ;
        for (var k = 0; k < m; k++)
        {
            // z[n]·conj(z[n−1]) = (i·li + q·lq) + j(q·li − i·lq)
            var re = fi[k] * li + fq[k] * lq;
            var im = fq[k] * li - fi[k] * lq;
            steps[k] = MathF.Atan2(im, re);
            li = fi[k];
            lq = fq[k];
        }
        if (m > 0)
        {
            _previousI = li;
            _previousQ = lq;
        }
        return steps;
    }

    /// Updates the squelch from a block of phase steps.
    private void UpdateSquelch(float[] steps, double rate)
    {
        if (steps.Length == 0)
        {
            return;
        }
        // Mean square of the first difference: high-frequency noise, which a
        // carrier quiets.
        double sum = 0;
        var previous = _previousPhaseStep;
        foreach (var step in steps)
        {
            var d = step - previous;
            sum += d * d;
            previous = step;
        }
        _previousPhaseStep = previous;
        var blockDb = 10 * Math.Log10(sum / steps.Length + 1e-12);
        var blockSeconds = steps.Length / rate;
        var alpha = Math.Min(1, blockSeconds / 0.03);
        _noiseDb += (blockDb - _noiseDb) * alpha;
        if (Squelch <= 0)
        {
            SquelchOpen = true;
            _squelchHang = 0;
            return;
        }
        var quieting = NoiseReferenceDb - _noiseDb;
        var threshold = Squelch * 30;
        if (quieting >= threshold)
        {
            SquelchOpen = true;
            _squelchHang = (int)(0.15 * rate);
        }
        else if (quieting < threshold - 2)
        {
            if (_squelchHang > 0)
            {
                _squelchHang -= steps.Length;
            }
            else
            {
                SquelchOpen = false;
            }
        }
    }

    private float[] ProcessNarrow(float[] i2, float[] q2)
    {
        var n = Math.Min(i2.Length, q2.Length);
        if (n == 0)
        {
            return [];
        }
        // Centre the passband on 0 Hz, lowpass it, shift it back.
        var centreOffset = (Tuning.LowCut + Tuning.HighCut) / 2.0;
        var shift = 2 * Math.PI * centreOffset / ChannelRate;
        var shiftedI = new float[n];
        var shiftedQ = new float[n];
        if (centreOffset == 0)
        {
            Array.Copy(i2, shiftedI, n);
            Array.Copy(q2, shiftedQ, n);
        }
        else
        {
            var phase = _channelShiftPhase;
            for (var k = 0; k < n; k++)
            {
                var cs = (float)Math.Cos(phase);
                var sn = (float)Math.Sin(phase);
                shiftedI[k] = i2[k] * cs + q2[k] * sn;
                shiftedQ[k] = q2[k] * cs - i2[k] * sn; // × e^(−j·phase)
                phase += shift;
            }
            _channelShiftPhase = Math.IEEERemainder(phase, 2 * Math.PI);
        }
        var fi = _channelI.Process(shiftedI);
        var fq = _channelQ.Process(shiftedQ);
        var m = Math.Min(fi.Length, fq.Length);
        if (m == 0)
        {
            return [];
        }
        AccumulatePower(fi, fq);

        float[] demodulated;
        switch (Tuning.Mode)
        {
            case KiwiSdrMode.Usb or KiwiSdrMode.Lsb or KiwiSdrMode.Cw:
                demodulated = new float[m];
                var phase = _unshiftPhase;
                for (var k = 0; k < m; k++)
                {
                    // Real part of the passband moved back to its audio place.
                    demodulated[k] = fi[k] * (float)Math.Cos(phase) - fq[k] * (float)Math.Sin(phase);
                    phase += shift;
                }
                _unshiftPhase = Math.IEEERemainder(phase, 2 * Math.PI);
                break;
            case KiwiSdrMode.Am:
                demodulated = new float[m];
                for (var k = 0; k < m; k++)
                {
                    var envelope = MathF.Sqrt(fi[k] * fi[k] + fq[k] * fq[k]);
                    _amDc += (envelope - _amDc) * 0.0005f;
                    demodulated[k] = envelope - _amDc;
                }
                break;
            default:
                var steps = Discriminate(fi, fq);
                UpdateSquelch(steps, ChannelRate);
                // 1.0 at 5 kHz deviation, halved for headroom.
                var scale = (float)(ChannelRate / (2 * Math.PI * 5_000)) * 0.5f;
                demodulated = new float[steps.Length];
                for (var k = 0; k < steps.Length; k++)
                {
                    demodulated[k] = steps[k] * scale;
                }
                break;
        }

        var output = _audioLowpass.Process(demodulated);
        if (Tuning.Mode == KiwiSdrMode.Fm)
        {
            if (!SquelchOpen)
            {
                Array.Clear(output);
            }
        }
        else
        {
            ApplyAgc(output);
        }
        return output;
    }

    private float[] ProcessWide(float[] wi, float[] wq)
    {
        var fi = _wideChannelI.Process(wi);
        var fq = _wideChannelQ.Process(wq);
        if (fi.Length == 0 || fq.Length == 0)
        {
            return [];
        }
        AccumulatePower(fi, fq);
        var steps = Discriminate(fi, fq);
        UpdateSquelch(steps, WideRate);
        // 1.0 at 75 kHz deviation, halved for headroom.
        var scale = (float)(WideRate / (2 * Math.PI * 75_000)) * 0.5f;
        var audio = new float[steps.Length];
        for (var k = 0; k < steps.Length; k++)
        {
            audio[k] = steps[k] * scale;
        }
        var output = _wideAudio.Process(audio);
        // 75 µs de-emphasis at 32 kHz.
        var a = (float)(1 - Math.Exp(-1 / (AudioRate * 75e-6)));
        for (var k = 0; k < output.Length; k++)
        {
            _deemphasis += (output[k] - _deemphasis) * a;
            output[k] = _deemphasis;
        }
        if (!SquelchOpen)
        {
            Array.Clear(output);
        }
        return output;
    }

    /// Peak-following AGC: fast attack, 0.3 s hang, slow decay, at most
    /// 70 dB of gain.
    private void ApplyAgc(float[] samples)
    {
        const float target = 0.35f;
        const float maxGain = 3_000;
        var hangSamples = (int)(AudioRate * 0.3);
        var decay = (float)Math.Pow(0.9997, 16_000 / AudioRate);
        for (var k = 0; k < samples.Length; k++)
        {
            var level = Math.Abs(samples[k]);
            if (level > _agcPeak)
            {
                _agcPeak = level;
                _agcHold = hangSamples;
            }
            else if (_agcHold > 0)
            {
                _agcHold--;
            }
            else
            {
                _agcPeak *= decay;
            }
            var gain = Math.Min(target / Math.Max(_agcPeak, 1e-9f), maxGain);
            samples[k] *= gain;
        }
    }
}

/// The waterfall's rows from the IQ: Hann-windowed FFTs of FftSize points,
/// power averaged over each row's span of samples, then the columns the view
/// shows, as dB relative to a full-scale tone.
public sealed class RtlSpectrum
{
    public int Columns { get; }
    public int FftSize { get; private set; }
    private float[] _window = [];
    private float[] _fillI = [];
    private float[] _fillQ = [];
    private float[] _re = [];
    private float[] _im = [];
    private float[] _accumulator = [];
    private float[] _cos = [];
    private float[] _sin = [];
    private int[] _bitReverse = [];
    private int _filled;
    private int _frames;
    private int _samplesInRow;
    /// Samples to skip after a retune (still in flight from the old centre).
    private int _settle;

    public RtlSpectrum(int columns = 1024)
    {
        Columns = columns;
    }

    public void Configure(int fftSize)
    {
        if (fftSize == FftSize)
        {
            return;
        }
        FftSize = fftSize;
        _window = new float[fftSize];
        for (var n = 0; n < fftSize; n++)
        {
            // vDSP_HANN_DENORM: 0.5(1 − cos(2πn/N)).
            _window[n] = (float)(0.5 * (1 - Math.Cos(2 * Math.PI * n / fftSize)));
        }
        _fillI = new float[fftSize];
        _fillQ = new float[fftSize];
        _re = new float[fftSize];
        _im = new float[fftSize];
        _accumulator = new float[fftSize];
        _cos = new float[fftSize / 2];
        _sin = new float[fftSize / 2];
        for (var k = 0; k < fftSize / 2; k++)
        {
            _cos[k] = (float)Math.Cos(-2 * Math.PI * k / fftSize);
            _sin[k] = (float)Math.Sin(-2 * Math.PI * k / fftSize);
        }
        var bits = (int)Math.Round(Math.Log2(fftSize));
        _bitReverse = new int[fftSize];
        for (var k = 0; k < fftSize; k++)
        {
            var r = 0;
            for (var b = 0; b < bits; b++)
            {
                r |= ((k >> b) & 1) << (bits - 1 - b);
            }
            _bitReverse[k] = r;
        }
        Restart(0);
    }

    public void Restart(int settleSamples)
    {
        _filled = 0;
        _frames = 0;
        _samplesInRow = 0;
        _settle = settleSamples;
        Array.Clear(_accumulator);
    }

    /// Adds a block; returns the averaged, DC-centred power spectrum (index 0
    /// = −rate/2) whenever a row's worth of samples has gone in.
    public float[]? Process(float[] i, float[] q, int rowSamples)
    {
        if (FftSize <= 0)
        {
            return null;
        }
        var offset = 0;
        var count = i.Length;
        if (_settle > 0)
        {
            var skip = Math.Min(_settle, count);
            _settle -= skip;
            offset = skip;
        }
        float[]? row = null;
        while (offset < count)
        {
            var take = Math.Min(FftSize - _filled, count - offset);
            Array.Copy(i, offset, _fillI, _filled, take);
            Array.Copy(q, offset, _fillQ, _filled, take);
            _filled += take;
            offset += take;
            _samplesInRow += take;
            if (_filled == FftSize)
            {
                TransformAndAccumulate();
                _filled = 0;
            }
            if (_samplesInRow >= rowSamples && _frames > 0)
            {
                row = TakeRow();
            }
        }
        return row;
    }

    private void TransformAndAccumulate()
    {
        var n = FftSize;
        for (var k = 0; k < n; k++)
        {
            var r = _bitReverse[k];
            _re[r] = _fillI[k] * _window[k];
            _im[r] = _fillQ[k] * _window[k];
        }
        // Iterative radix-2 FFT.
        for (var size = 2; size <= n; size <<= 1)
        {
            var half = size >> 1;
            var stride = n / size;
            for (var start = 0; start < n; start += size)
            {
                for (var k = 0; k < half; k++)
                {
                    var wr = _cos[k * stride];
                    var wi = _sin[k * stride];
                    var a = start + k;
                    var b = a + half;
                    var tr = _re[b] * wr - _im[b] * wi;
                    var ti = _re[b] * wi + _im[b] * wr;
                    _re[b] = _re[a] - tr;
                    _im[b] = _im[a] - ti;
                    _re[a] += tr;
                    _im[a] += ti;
                }
            }
        }
        for (var k = 0; k < n; k++)
        {
            _accumulator[k] += _re[k] * _re[k] + _im[k] * _im[k];
        }
        _frames++;
    }

    private float[] TakeRow()
    {
        var n = FftSize;
        // Average, normalised so a full-scale tone reads 0 dB (a Hann
        // window's coherent gain is n/2).
        var scale = 1f / (_frames * (n / 2f) * (n / 2f));
        var shifted = new float[n];
        for (var k = 0; k < n; k++)
        {
            // fftshift: index 0 = −rate/2.
            shifted[(k + n / 2) % n] = _accumulator[k] * scale;
        }
        // The tuner's DC spike: the neighbours' mean.
        var dc = n / 2;
        if (n >= 4)
        {
            shifted[dc] = (shifted[dc - 2] + shifted[dc + 2]) / 2;
            shifted[dc - 1] = (shifted[dc - 2] + shifted[dc]) / 2;
            shifted[dc + 1] = (shifted[dc] + shifted[dc + 2]) / 2;
        }
        Array.Clear(_accumulator);
        _frames = 0;
        _samplesInRow = 0;
        return shifted;
    }

    /// columns bytes from firstBin of a shifted spectrum: dB + 255, clamped
    /// (so the waterfall's calibration 0 reads dBFS).
    public static byte[] Bytes(float[] spectrum, int firstBin, int columns)
    {
        var bytes = new byte[columns];
        for (var k = 0; k < columns; k++)
        {
            var index = firstBin + k;
            var power = index >= 0 && index < spectrum.Length ? Math.Max(spectrum[index], 1e-20f) : 1e-20f;
            var db = 10 * Math.Log10(power);
            bytes[k] = (byte)Math.Clamp(db + 255, 0, 255);
        }
        return bytes;
    }
}
