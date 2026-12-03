using System.Collections.Generic;
using UnityEngine;

/// <summary>Small sound effects synthesized in code (no audio files), played in 3D at a point.</summary>
public static class Sfx
{
    public enum Kind { Place, Capture, Check, Win, Select, Error, Click, Twang, Thunk, Hit, Pop, Spawn, Laser, Boom, Coin }

    const int Rate = 44100;
    static readonly Dictionary<Kind, AudioClip> clips = new Dictionary<Kind, AudioClip>();

    /// <param name="spatial">0 = same in both ears, 1 = fully 3D (you hear where it comes from)</param>
    public static void Play(Kind k, Vector3 at, float volume = 0.8f, float spatial = 0.7f)
    {
        if (!clips.TryGetValue(k, out var clip)) clips[k] = clip = Make(k);
        var go = new GameObject("sfx " + k);
        go.transform.position = at;
        var src = go.AddComponent<AudioSource>();
        src.clip = clip;
        src.volume = volume;
        src.spatialBlend = spatial;
        src.minDistance = spatial > 0.9f ? 1.5f : 0.5f;
        src.Play();
        Object.Destroy(go, clip.length + 0.1f);
    }

    static AudioClip Make(Kind k)
    {
        float len;
        switch (k)
        {
            case Kind.Win: len = 1.4f; break;
            case Kind.Check: len = 0.6f; break;
            case Kind.Hit: len = 0.6f; break;
            case Kind.Twang: len = 0.4f; break;
            case Kind.Spawn: len = 0.45f; break;
            case Kind.Error: len = 0.3f; break;
            case Kind.Thunk: len = 0.22f; break;
            case Kind.Laser: len = 0.25f; break;
            case Kind.Boom: len = 0.7f; break;
            case Kind.Coin: len = 0.35f; break;
            default: len = 0.18f; break;
        }
        float lp = 0; // one-pole low-pass state (thunk)
        int n = (int)(len * Rate);
        var d = new float[n];
        var rnd = new System.Random(7);
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate, s = 0;
            switch (k)
            {
                case Kind.Place:   // wooden "tock": short resonant body + click
                    s = Mathf.Sin(2 * Mathf.PI * 520 * t) * Mathf.Exp(-t * 55) * 0.7f
                      + Mathf.Sin(2 * Mathf.PI * 1250 * t) * Mathf.Exp(-t * 90) * 0.3f
                      + (float)(rnd.NextDouble() * 2 - 1) * Mathf.Exp(-t * 400) * 0.4f;
                    break;
                case Kind.Capture: // two knocks
                    s = Knock(t, 380) + Knock(t - 0.06f, 300) * 0.8f;
                    break;
                case Kind.Click:
                    s = Mathf.Sin(2 * Mathf.PI * 1800 * t) * Mathf.Exp(-t * 120) * 0.5f;
                    break;
                case Kind.Select:
                    s = Mathf.Sin(2 * Mathf.PI * (880 + 600 * t) * t) * Mathf.Exp(-t * 25) * 0.35f;
                    break;
                case Kind.Error:
                    s = Mathf.Sign(Mathf.Sin(2 * Mathf.PI * 160 * t)) * 0.18f * Mathf.Clamp01(1 - t / len);
                    break;
                case Kind.Check:   // two bell tones
                    s = Bell(t, 988) + Bell(t - 0.15f, 1318);
                    break;
                case Kind.Twang:   // bow string: low plucked tone + short noise
                    s = (Mathf.Sin(2 * Mathf.PI * 98 * t) + 0.5f * Mathf.Sin(2 * Mathf.PI * 196 * t) + 0.25f * Mathf.Sin(2 * Mathf.PI * 294 * t))
                        * Mathf.Exp(-t * 11) * 0.4f
                      + (float)(rnd.NextDouble() * 2 - 1) * Mathf.Exp(-t * 80) * 0.25f;
                    break;
                case Kind.Thunk:   // arrow into a wall: low-passed noise + low knock
                    lp += ((float)(rnd.NextDouble() * 2 - 1) - lp) * 0.08f;
                    s = lp * Mathf.Exp(-t * 25) * 2.2f + Mathf.Sin(2 * Mathf.PI * 120 * t) * Mathf.Exp(-t * 30) * 0.6f;
                    break;
                case Kind.Hit:     // arrow into the target: thunk + bright ding
                    lp += ((float)(rnd.NextDouble() * 2 - 1) - lp) * 0.1f;
                    s = lp * Mathf.Exp(-t * 30) * 1.8f + Bell(t - 0.03f, 1568) * 1.2f + Bell(t - 0.03f, 2093) * 0.5f;
                    break;
                case Kind.Pop:     // balloon
                    s = (float)(rnd.NextDouble() * 2 - 1) * Mathf.Exp(-t * 45) * 0.9f + Mathf.Sin(2 * Mathf.PI * 300 * t) * Mathf.Exp(-t * 60) * 0.4f;
                    break;
                case Kind.Spawn:   // a target appears: rising chirp
                    s = Mathf.Sin(2 * Mathf.PI * (500 + 900 * t) * t) * Mathf.Exp(-t * 7) * 0.4f + Bell(t - 0.12f, 1175) * 0.6f;
                    break;
                case Kind.Laser:   // falling zap
                    s = Mathf.Sign(Mathf.Sin(2 * Mathf.PI * (1400 - 3500 * t) * t)) * Mathf.Exp(-t * 14) * 0.22f;
                    break;
                case Kind.Boom:    // low rumble: low-passed noise + falling tone
                    lp += ((float)(rnd.NextDouble() * 2 - 1) - lp) * 0.05f;
                    s = lp * Mathf.Exp(-t * 5) * 3f + Mathf.Sin(2 * Mathf.PI * (90 - 50 * t) * t) * Mathf.Exp(-t * 6) * 0.5f;
                    break;
                case Kind.Coin:    // two quick high notes
                    s = Bell(t, 1760) + Bell(t - 0.08f, 2637);
                    break;
                case Kind.Win:     // rising arpeggio C E G C
                    float[] f = { 523, 659, 784, 1046 };
                    for (int j = 0; j < 4; j++) s += Bell(t - j * 0.13f, f[j]) * 0.8f;
                    break;
            }
            d[i] = Mathf.Clamp(s, -1f, 1f);
        }
        var clip = AudioClip.Create("sfx_" + k, n, 1, Rate, false);
        clip.SetData(d, 0);
        return clip;
    }

    static float Knock(float t, float f) => t < 0 ? 0 : Mathf.Sin(2 * Mathf.PI * f * t) * Mathf.Exp(-t * 60) * 0.6f;
    static float Bell(float t, float f) => t < 0 ? 0 :
        (Mathf.Sin(2 * Mathf.PI * f * t) + 0.4f * Mathf.Sin(2 * Mathf.PI * f * 2.76f * t) * Mathf.Exp(-t * 6)) * Mathf.Exp(-t * 4) * 0.35f;
}
