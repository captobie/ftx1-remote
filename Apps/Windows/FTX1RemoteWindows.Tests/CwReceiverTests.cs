using FTX1RemoteWindows.Models;
using FTX1RemoteWindows.Services;
using NAudio.Wave;
using Xunit;

namespace FTX1RemoteWindows.Tests;

/// The CW window's receiver on synthesized CW, with both decoders.
public class CwReceiverTests
{
    private const int Rate = 44_100;

    private sealed class Bench : IDisposable
    {
        private readonly SingleThreadContext _context = new("cw test");
        public CwReceiverSettings Settings { get; } = new();
        public CwReceiver Receiver { get; private set; } = null!;
        public int Saves;
        public string? Error;

        public Bench(CwDecoderKind decoder, IWebSdrTap? tap = null)
        {
            Settings.Decoder = decoder;
            Do(() =>
            {
                Receiver = new CwReceiver(new CwReceiverOptions
                {
                    Settings = Settings,
                    SaveSettings = () => Saves++,
                    MakeWebSdrTap = tap is null ? null : (_, _) => tap,
                });
                Receiver.Error += why => Error = why;
                Receiver.Start();
            });
        }

        public void Do(Action action) => _context.InvokeAsync(() =>
        {
            action();
            return Task.CompletedTask;
        }).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();

        public T Get<T>(Func<CwReceiver, T> read)
        {
            T value = default!;
            Do(() => value = read(Receiver));
            return value;
        }

        /// As fast as it is decoded: the queue would drop what is too much for it.
        public void Hear(float[] main, float[] sub)
        {
            foreach (var (m, s) in main.Chunks().Zip(sub.Chunks()))
            {
                while (Receiver.Pending > 50)
                {
                    Thread.Sleep(1);
                }
                Receiver.Ingest(m, s, Rate);
                HeardSub |= Receiver.IsSubAudioAvailable;
            }
        }

        /// SUB counted as present at some point: only for 2 s after its last sound, and the
        /// silence that follows takes a Raspberry Pi longer than that to decode.
        public bool HeardSub { get; private set; }

        /// The text once everything heard has been decoded.
        public string Finish()
        {
            Do(Receiver.Stop);
            return Until(r => r.Pending == 0, "the end of the text");
        }

        public string Until(Func<CwReceiver, bool> done, string what)
        {
            for (var i = 0; !Get(done); i++)
            {
                Assert.True(i < 1500, "waited too long for " + what);
                Thread.Sleep(20);
            }
            return Get(r => r.DecodedText.Trim());
        }

        public void Dispose()
        {
            Do(Receiver.Dispose);
            _context.Dispose();
        }
    }

    [Theory]
    [InlineData(CwDecoderKind.Neural)]
    [InlineData(CwDecoderKind.Classic)]
    public void DecodesOnlyTheChosenSide(CwDecoderKind decoder)
    {
        using var bench = new Bench(decoder);
        var main = CwSignal.Make("CQ CQ DE W1AW W1AW K", Rate);
        var sub = CwSignal.Make("TEST DE TE5T TE5T KN", Rate)[..];
        Array.Resize(ref sub, main.Length);
        bench.Hear(main, sub);
        Assert.True(bench.HeardSub);
        Assert.Equal("CQ CQ DE W1AW W1AW K", bench.Finish());
        Assert.Null(bench.Get(r => r.NeuralUnavailableReason));
        Assert.Equal(decoder, bench.Get(r => r.EffectiveDecoder));
        Assert.InRange(bench.Get(r => r.Meters.ToneFrequency), 630, 670);
        Assert.InRange(bench.Get(r => r.Meters.Wpm), 18, 22);

        bench.Do(() =>
        {
            bench.Receiver.ClearText();
            bench.Receiver.Channel = CwAudioChannel.Sub;
            bench.Receiver.Start();
        });
        Assert.Equal(CwAudioChannel.Sub, bench.Settings.Channel);
        Assert.True(bench.Saves > 0);
        bench.Hear(main, sub);
        Assert.StartsWith("TEST DE TE5T TE5T", bench.Finish());
    }

    [Fact]
    public void HearsNothingClosedOrWhileTransmitting()
    {
        using var bench = new Bench(CwDecoderKind.Classic);
        var signal = CwSignal.Make("CQ CQ CQ", Rate);
        bench.Do(() => bench.Receiver.RigInfoChanged(new CwRigInfo(true, 650, RigMode.Usb, RigMode.Cw)));
        Assert.True(bench.Get(r => r.IsPausedForTransmit));
        Assert.Equal(RigMode.Usb, bench.Get(r => r.SourceModeIfNotCw));
        bench.Hear(signal, new float[signal.Length]);
        Assert.False(bench.Get(r => r.IsSubAudioAvailable));   // nothing but zeros
        bench.Do(() => bench.Receiver.RigInfoChanged(new CwRigInfo(false, 650, RigMode.Cw, RigMode.Cw)));
        Assert.Null(bench.Get(r => r.SourceModeIfNotCw));
        bench.Do(bench.Receiver.Stop);
        bench.Hear(signal, signal);
        bench.Until(r => r.Pending == 0, "nothing to do");
        Assert.False(bench.Get(r => r.HasText));

        bench.Do(() =>
        {
            bench.Receiver.UseRigPitch();
            bench.Receiver.Start();
        });
        Assert.Equal((650, false), (bench.Settings.ToneFrequency, bench.Settings.AutoTune));
        bench.Hear(signal, signal);
        Assert.Equal("CQ CQ CQ", bench.Finish());
    }

    [Theory]
    [InlineData(CwDecoderKind.Neural)]
    [InlineData(CwDecoderKind.Classic)]
    public void DecodesAFileUnderItsName(CwDecoderKind decoder)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ftx1-cw-{Guid.NewGuid():N}.wav");
        try
        {
            using (var file = new WaveFileWriter(path, new WaveFormat(12_000, 16, 2)))
            {
                foreach (var sample in CwSignal.Make("CQ DE TE5T K", 12_000))
                {
                    file.WriteSample(sample);
                    file.WriteSample(0);
                }
            }
            using var bench = new Bench(decoder);
            bench.Do(() => bench.Receiver.DecodeFile(path));
            var text = bench.Until(r => !r.IsDecodingFile, "the file");
            Assert.Equal($"— {Path.GetFileName(path)} —\nCQ DE TE5T K", text);
            Assert.Null(bench.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaysWhyAFileCantBeRead()
    {
        using var bench = new Bench(CwDecoderKind.Classic);
        bench.Do(() => bench.Receiver.DecodeFile("/nowhere/at-all.wav"));
        bench.Until(r => !r.IsDecodingFile, "the refusal");
        bench.Until(_ => bench.Error is not null, "the reason");
        Assert.Contains("at-all.wav", bench.Error);
    }

    private sealed class FakeTap : IWebSdrTap
    {
        public bool Running, Disposed;
        public void SetTarget(uint? processId) { }
        public void Start() => Running = true;
        public void Stop() => Running = false;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void CapturesTheWebPageOnlyWhileItIsTheSource()
    {
        var tap = new FakeTap();
        using (var bench = new Bench(CwDecoderKind.Classic, tap))
        {
            Assert.False(tap.Running);
            bench.Do(() => bench.Receiver.Channel = CwAudioChannel.WebSdr);
            Assert.True(tap.Running);
            bench.Do(bench.Receiver.Stop);
            Assert.False(tap.Running);
        }
        Assert.True(tap.Disposed);
    }
}
