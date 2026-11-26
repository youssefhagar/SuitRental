namespace SuitRental.Application;

public enum UiSound { Click, Success, Warning }

/// <summary>Original, synthesized interface sounds as 16-bit mono WAV data.</summary>
public static class SoundSynth
{
    private const int Rate = 44100;

    public static byte[] Render(UiSound sound, int volume)
    {
        // (frequency Hz, start s, length s, strength)
        var notes = sound switch
        {
            UiSound.Click => new[] { (1500.0, 0.0, 0.028, 0.35) },
            UiSound.Success => new[] { (659.25, 0.0, 0.14, 0.55), (987.77, 0.075, 0.22, 0.5) },
            _ => new[] { (440.0, 0.0, 0.13, 0.6), (369.99, 0.11, 0.2, 0.6) }
        };
        var length = notes.Max(n => n.Item2 + n.Item3);
        var samples = new double[(int)(length * Rate) + 1];
        foreach (var (freq, start, dur, strength) in notes)
        {
            int first = (int)(start * Rate), count = (int)(dur * Rate);
            for (int i = 0; i < count && first + i < samples.Length; i++)
            {
                double t = (double)i / Rate;
                double attack = Math.Min(1, t / 0.004);
                double release = Math.Min(1, (dur - t) / 0.012);
                double envelope = attack * Math.Max(0, release) * Math.Exp(-4.0 * t / dur);
                samples[first + i] += Math.Sin(2 * Math.PI * freq * t) * envelope * strength;
            }
        }
        double gain = Math.Clamp(volume, 0, 100) / 100.0;

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataLength = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + dataLength); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(dataLength);
        foreach (var s in samples) w.Write((short)(Math.Clamp(s * gain, -1, 1) * short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }
}
