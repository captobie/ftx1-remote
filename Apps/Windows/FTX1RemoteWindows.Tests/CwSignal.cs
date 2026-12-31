namespace FTX1RemoteWindows.Tests;

/// Synthesized CW: a keyed 5 ms-edged tone over light noise.
internal static class CwSignal
{
    private static readonly Dictionary<char, string> Morse = new()
    {
        ['A'] = ".-", ['B'] = "-...", ['G'] = "--.", ['L'] = ".-..", ['P'] = ".--.", ['3'] = "...--", ['C'] = "-.-.", ['D'] = "-..", ['E'] = ".", ['F'] = "..-.", ['H'] = "....", ['K'] = "-.-", ['M'] = "--", ['N'] = "-.",
        ['O'] = "---", ['Q'] = "--.-", ['R'] = ".-.", ['S'] = "...", ['T'] = "-", ['W'] = ".--", ['X'] = "-..-", ['1'] = ".----", ['5'] = ".....",
    };

    public static float[] Make(string text, int rate = 44_100, double wpm = 20, double tone = 650, double level = 0.2, double noise = 0.02)
    {
        var dit = 1.2 / wpm;
        var samples = new List<float>();
        var random = new Random(1);
        double phase = 0;
        void Add(double seconds, bool on)
        {
            var count = (int)(seconds * rate);
            for (var i = 0; i < count; i++)
            {
                phase += 2 * Math.PI * tone / rate;
                var envelope = on ? Math.Min(1, Math.Min(i, count - i) / (0.005 * rate)) : 0;
                var hiss = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                samples.Add((float)(level * envelope * Math.Sin(phase) + noise * hiss));
            }
        }
        Add(1, false);
        foreach (var word in text.Split(' '))
        {
            foreach (var c in word)
            {
                foreach (var element in Morse[c])
                {
                    Add(element == '.' ? dit : 3 * dit, true);
                    Add(dit, false);
                }
                Add(2 * dit, false);
            }
            Add(4 * dit, false);
        }
        Add(1, false);
        return [.. samples];
    }

    public static float[] Silence(float[] like) => new float[like.Length];

    public static IEnumerable<float[]> Chunks(this float[] samples, int size = 2048) => samples.Chunk(size);
}
