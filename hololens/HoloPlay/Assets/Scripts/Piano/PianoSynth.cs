using System;

/// <summary>
/// Instrument sounds made in code (additive synthesis), one sample buffer per MIDI note.
///  - Piano: slightly inharmonic partials, each decaying faster the higher it is, two detuned strings, hammer noise.
///  - Organ: drawbar harmonics, steady (loops seamlessly: whole number of periods).
///  - Synth: bright plucked saw with a closing filter.
/// Pure C# (no Unity API) so it can run on a background thread.
/// </summary>
public static class PianoSynth
{
    public enum Instrument { Piano, Organ, Synth }

    public const int Rate = 22050;

    public static float Frequency(int midi) => 440f * (float)Math.Pow(2, (midi - 69) / 12.0);

    /// <summary>Loops (organ) are held while the key is down; the others decay by themselves.</summary>
    public static bool Loops(Instrument i) => i == Instrument.Organ;

    public static float[] Render(Instrument inst, int midi)
    {
        switch (inst)
        {
            case Instrument.Organ: return Organ(midi);
            case Instrument.Synth: return Synth(midi);
            default: return Piano(midi);
        }
    }

    static float[] Piano(int midi)
    {
        double f = Frequency(midi);
        double len = Math.Max(1.2, 3.2 - (midi - 48) * 0.045);   // high notes ring shorter
        int n = (int)(len * Rate);
        var d = new float[n];
        const double B = 0.00035;                                 // string stiffness (inharmonicity)
        int partials = Math.Max(3, Math.Min(10, (int)(Rate / 2.2 / f)));
        var rnd = new Random(midi);
        double noiseLp = 0;
        for (int k = 1; k <= partials; k++)
        {
            double fk = k * f * Math.Sqrt(1 + B * k * k);
            if (fk > Rate * 0.45) break;
            double amp = 1.0 / Math.Pow(k, 1.15) * (k == 1 ? 1.0 : 0.8);
            double decay = 0.9 + 0.45 * k + f / 700.0;
            for (int s = 0; s < 2; s++)                            // two strings, slightly detuned
            {
                double fs = fk * (s == 0 ? 0.9996 : 1.0004);
                AddSine(d, 2 * Math.PI * fs / Rate, rnd.NextDouble() * 0.2, amp * 0.5, decay);
            }
        }
        // hammer: short filtered noise + attack
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / Rate;
            if (t < 0.03)
            {
                noiseLp += ((rnd.NextDouble() * 2 - 1) - noiseLp) * 0.25;
                d[i] += (float)(noiseLp * 0.35 * Math.Exp(-t * 160));
            }
            double attack = Math.Min(1.0, t / 0.004);
            double tail = i > n - 2000 ? (n - i) / 2000.0 : 1.0;   // no click at the end
            d[i] *= (float)(attack * tail);
        }
        Normalize(d, 0.85f);
        return d;
    }

    static float[] Organ(int midi)
    {
        double f = Frequency(midi);
        // whole number of periods for a seamless loop (~0.5 s)
        int periods = Math.Max(1, (int)Math.Round(0.5 * f));
        int n = (int)Math.Round(periods * Rate / f);
        double fl = periods * (double)Rate / n;                  // frequency adjusted to fit the loop exactly
        int[] harm = { 1, 2, 3, 4, 6, 8 };
        double[] amp = { 1.0, 0.7, 0.45, 0.35, 0.2, 0.12 };
        var d = new float[n];
        for (int h = 0; h < harm.Length; h++)
        {
            if (harm[h] * fl > Rate * 0.45) break;
            AddSine(d, 2 * Math.PI * harm[h] * fl / Rate, 0, amp[h], 0);
        }
        Normalize(d, 0.6f);
        return d;
    }

    static float[] Synth(int midi)
    {
        double f = Frequency(midi);
        int n = (int)(1.8 * Rate);
        var d = new float[n];
        for (int k = 1; k <= 16; k++)
        {
            double fk = k * f;
            if (fk > Rate * 0.45) break;
            double decay = 1.5 + 0.9 * k;                          // filter closing: high harmonics fade first
            AddSine(d, 2 * Math.PI * fk / Rate, 0, 1.0 / k, decay);
        }
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / Rate;
            d[i] *= (float)(Math.Min(1.0, t / 0.003) * (i > n - 1500 ? (n - i) / 1500.0 : 1.0));
        }
        Normalize(d, 0.7f);
        return d;
    }

    /// <summary>d += amp * e^(-decay t) * sin(w i + phase), with a rotating phasor (no sin/exp per sample).</summary>
    static void AddSine(float[] d, double w, double phase, double amp, double decayPerSecond)
    {
        double c = Math.Cos(w), s = Math.Sin(w), g = Math.Exp(-decayPerSecond / Rate);
        double x = amp * Math.Cos(phase), y = amp * Math.Sin(phase);
        double gc = g * c, gs = g * s;
        for (int i = 0; i < d.Length; i++)
        {
            d[i] += (float)y;
            double nx = x * gc - y * gs;
            y = x * gs + y * gc;
            x = nx;
            if (decayPerSecond > 0 && (i & 1023) == 0 && Math.Abs(x) + Math.Abs(y) < 1e-7) break; // silent
        }
    }

    static void Normalize(float[] d, float peak)
    {
        float max = 1e-6f;
        foreach (var v in d) max = Math.Max(max, Math.Abs(v));
        float k = peak / max;
        for (int i = 0; i < d.Length; i++) d[i] *= k;
    }
}
