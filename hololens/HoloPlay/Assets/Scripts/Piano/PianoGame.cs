using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

/// <summary>
/// Piano with 2 octaves (25 keys) at real key size, played with your FINGERTIPS (HoloLens 2 hand tracking, all 10
/// fingers, several keys at once). Pressing harder (faster) is louder. You can also air-tap keys from far away.
/// Sounds are synthesized in code (PianoSynth): piano, organ, synth. Extras: sustain, octave up/down,
/// demo songs and "teach me" (the next key to play lights up).
/// </summary>
public class PianoGame : PlayGame
{
    public override string Title => "Piano";
    public override string Description => "play with your fingers\n2 octaves, 3 sounds";
    public override float PlaceDistance => 0.42f;
    public override float PlaceBelowEyes => 0.4f;

    const int WhiteCount = 15;                       // C .. C (2 octaves + 1)
    const float WhitePitch = 0.0235f, WhiteWidth = 0.0222f, WhiteLength = 0.15f, WhiteHeight = 0.022f;
    const float BlackWidth = 0.0128f, BlackLength = 0.095f, BlackHeight = 0.013f;
    const float PressAngle = 3.5f;
    const float PressAbove = 0.004f, ReleaseAbove = 0.012f; // fingertip joint height above the key top (m)

    static readonly string[] Names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
    static readonly bool[] IsBlack = { false, true, false, true, false, false, true, false, true, false, true, false };

    class Key
    {
        public int index;          // 0..24 from the lowest
        public bool black;
        public float x0, x1, z0, z1, top;
        public Transform pivot;
        public Renderer rend;
        public Color baseColor;
        public AudioSource src;
        public int holders;        // fingers / pointers holding it down
        public Coroutine fade;
        public TextMesh label;
        public bool lit;           // "teach me" target
    }

    readonly List<Key> keys = new List<Key>();
    PianoSynth.Instrument instrument = PianoSynth.Instrument.Piano;
    int baseMidi = 60;                                  // C4
    bool sustain;
    bool labels = true;
    readonly Dictionary<(PianoSynth.Instrument, int), AudioClip> clips = new Dictionary<(PianoSynth.Instrument, int), AudioClip>();
    bool loading;
    TextMesh status;
    bool built;

    // fingertips: (hand, joint) -> key pressed + previous height (velocity)
    static readonly TrackedHandJoint[] Tips =
        { TrackedHandJoint.ThumbTip, TrackedHandJoint.IndexTip, TrackedHandJoint.MiddleTip, TrackedHandJoint.RingTip, TrackedHandJoint.PinkyTip };
    static readonly Handedness[] Hands = { Handedness.Left, Handedness.Right };
    readonly Key[,] fingerKey = new Key[2, 5];
    readonly float[,] fingerPrevY = new float[2, 5];

    // songs
    Coroutine song;
    int[] lesson; int lessonPos = -1;

    // ---------------- PlayGame ----------------

    public override IEnumerable<(string phrase, Action action)> Commands() => new (string, Action)[]
    {
        ("piano sound", () => SetInstrument(PianoSynth.Instrument.Piano)),
        ("organ sound", () => SetInstrument(PianoSynth.Instrument.Organ)),
        ("synth sound", () => SetInstrument(PianoSynth.Instrument.Synth)),
        ("sustain on", () => SetSustain(true)), ("sustain off", () => SetSustain(false)),
        ("octave up", () => Octave(+12)), ("octave down", () => Octave(-12)),
        ("show notes", () => SetLabels(true)), ("hide notes", () => SetLabels(false)),
        ("play song", () => PlaySong(Songs.OdeToJoy)), ("play twinkle", () => PlaySong(Songs.Twinkle)),
        ("teach me", () => Teach(Songs.OdeToJoy)), ("teach twinkle", () => Teach(Songs.Twinkle)),
        ("stop song", StopSong), ("stop", StopSong),
    };

    public override IEnumerable<(string label, Action action)> MenuItems() => new (string, Action)[]
    {
        ("Sound", () => SetInstrument((PianoSynth.Instrument)(((int)instrument + 1) % 3))),
        ("Sustain", () => SetSustain(!sustain)),
        ("Octave +", () => Octave(+12)), ("Octave -", () => Octave(-12)),
        ("Song", () => PlaySong(Songs.OdeToJoy)), ("Teach me", () => Teach(Songs.OdeToJoy)), ("Stop", StopSong),
    };

    const string H = "<color=#FFD633>", E = "</color>";
    public override string HelpEn =>
        H + "PIANO" + E + "\n" +
        "Press the keys with your fingertips (all 10\n" +
        "fingers, chords too); faster = louder.\n" +
        "Or air-tap a key from far away.\n" +
        H + "SOUND" + E + "  piano sound / organ sound / synth sound\n" +
        "     sustain on / off - octave up / down\n" +
        "     show notes / hide notes\n" +
        H + "SONGS" + E + "  play song - play twinkle - stop\n" +
        "     teach me / teach twinkle: the next key\n" +
        "     lights up yellow, play it to go on";
    public override string HelpPt =>
        H + "PIANO" + E + "\n" +
        "Aperte as teclas com as pontas dos dedos (os 10\n" +
        "dedos, acordes também); mais rápido = mais forte.\n" +
        "Ou dê air-tap numa tecla de longe.\n" +
        H + "SOM" + E + "  piano sound / organ sound / synth sound\n" +
        "     sustain on / off - octave up / down\n" +
        "     show notes / hide notes\n" +
        H + "MÚSICAS" + E + "  play song - play twinkle - stop\n" +
        "     teach me / teach twinkle: a próxima tecla\n" +
        "     acende amarela, toque-a para seguir";

    public override void OnOpen()
    {
        EnsureBuilt();
        LoadClips();
        UpdateStatus();
    }

    public override void OnClose()
    {
        StopSong();
        foreach (var k in keys) { k.holders = 0; Release(k, true); }
        Array.Clear(fingerKey, 0, fingerKey.Length);
    }

    // ---------------- building ----------------

    void EnsureBuilt()
    {
        if (built) return;
        built = true;
        float width = WhiteCount * WhitePitch;
        float x0 = -width / 2;

        // case: base under the keys + back panel
        Box(transform, "base", new Vector3(0, 0.004f, 0.02f), new Vector3(width + 0.04f, 0.008f, WhiteLength + 0.08f), new Color(0.14f, 0.12f, 0.16f));
        Box(transform, "back", new Vector3(0, 0.03f, WhiteLength / 2 + 0.035f), new Vector3(width + 0.04f, 0.06f, 0.05f), new Color(0.18f, 0.15f, 0.22f));
        Box(transform, "left cheek", new Vector3(-width / 2 - 0.012f, 0.02f, 0), new Vector3(0.016f, 0.04f, WhiteLength + 0.01f), new Color(0.18f, 0.15f, 0.22f));
        Box(transform, "right cheek", new Vector3(width / 2 + 0.012f, 0.02f, 0), new Vector3(0.016f, 0.04f, WhiteLength + 0.01f), new Color(0.18f, 0.15f, 0.22f));
        var brand = Text(transform, "<b>HoloPiano</b>", new Vector3(0, 0.061f, WhiteLength / 2 + 0.035f), 0.004f, new Color(1f, 0.85f, 0.4f));
        brand.transform.localRotation = Quaternion.Euler(90, 0, 0);
        status = Text(transform, "", new Vector3(0, 0.12f, WhiteLength / 2 + 0.04f), 0.0035f, Color.white);

        float keyBase = 0.008f; // keys start on top of the base
        int w = 0;
        for (int i = 0; i < 25; i++)
        {
            bool black = IsBlack[i % 12];
            var k = new Key { index = i, black = black };
            if (!black)
            {
                k.x0 = x0 + w * WhitePitch + (WhitePitch - WhiteWidth) / 2; k.x1 = k.x0 + WhiteWidth;
                k.z0 = -WhiteLength / 2; k.z1 = WhiteLength / 2;
                k.top = keyBase + WhiteHeight;
                k.baseColor = new Color(0.96f, 0.96f, 0.93f);
                w++;
            }
            else
            {
                float cx = x0 + w * WhitePitch; // between the previous and the next white key
                k.x0 = cx - BlackWidth / 2; k.x1 = cx + BlackWidth / 2;
                k.z0 = WhiteLength / 2 - BlackLength; k.z1 = WhiteLength / 2;
                k.top = keyBase + WhiteHeight + BlackHeight;
                k.baseColor = new Color(0.16f, 0.17f, 0.26f); // not pure black: black is invisible on HoloLens
            }
            // pivot at the back edge so the front goes down when pressed
            var pivot = new GameObject("key " + i).transform;
            pivot.SetParent(transform, false);
            pivot.localPosition = new Vector3((k.x0 + k.x1) / 2, k.top, k.z1);
            float h = black ? WhiteHeight + BlackHeight - 0.004f : WhiteHeight;
            var box = Box(pivot, "cap", new Vector3(0, -h / 2, -(k.z1 - k.z0) / 2), new Vector3(k.x1 - k.x0, h, k.z1 - k.z0), k.baseColor, collider: true);
            box.AddComponent<KeyView>().Init(this, i);
            k.pivot = pivot;
            k.rend = box.GetComponent<Renderer>();
            k.src = pivot.gameObject.AddComponent<AudioSource>();
            k.src.playOnAwake = false;
            k.src.spatialBlend = 0.5f;
            k.src.minDistance = 0.6f;
            if (!black)
            {
                k.label = Text(transform, "", new Vector3((k.x0 + k.x1) / 2, k.top + 0.0006f, k.z0 + 0.012f), 0.0018f, new Color(0.3f, 0.3f, 0.4f));
                k.label.transform.localRotation = Quaternion.Euler(90, 0, 0);
            }
            keys.Add(k);
        }
        CreateMoveHandle(new Vector3(0, 0.012f, -WhiteLength / 2 - 0.035f), new Vector3(0.22f, 0.014f, 0.02f));
        RefreshLabels();
    }

    // ---------------- sound ----------------

    void LoadClips()
    {
        if (loading) return;
        var inst = instrument;
        var missing = new List<int>();
        for (int i = 0; i < 25; i++) if (!clips.ContainsKey((inst, baseMidi + i))) missing.Add(baseMidi + i);
        if (missing.Count == 0) return;
        StartCoroutine(LoadRoutine(inst, missing));
    }

    IEnumerator LoadRoutine(PianoSynth.Instrument inst, List<int> notes)
    {
        loading = true;
        UpdateStatus();
        var task = Task.Run(() =>
        {
            var data = new float[notes.Count][];
            Parallel.For(0, notes.Count, i => data[i] = PianoSynth.Render(inst, notes[i]));
            var result = new List<(int, float[])>();
            for (int i = 0; i < notes.Count; i++) result.Add((notes[i], data[i]));
            return result;
        });
        while (!task.IsCompleted) yield return null;
        if (task.Exception == null)
            foreach (var (midi, data) in task.Result)
            {
                var clip = AudioClip.Create($"{inst}_{midi}", data.Length, 1, PianoSynth.Rate, false);
                clip.SetData(data, 0);
                clips[(inst, midi)] = clip;
            }
        else Debug.LogWarning("[CubeVoice] piano synth: " + task.Exception.GetBaseException().Message);
        loading = false;
        UpdateStatus();
        LoadClips(); // the instrument/octave may have changed meanwhile
    }

    void NoteOn(Key k, float volume)
    {
        if (!clips.TryGetValue((instrument, baseMidi + k.index), out var clip)) return;
        if (k.fade != null) { StopCoroutine(k.fade); k.fade = null; }
        k.src.Stop();
        k.src.clip = clip;
        k.src.loop = PianoSynth.Loops(instrument);
        k.src.volume = volume;
        k.src.Play();
        StartCoroutine(Flyer(k));
        if (lesson != null) LessonPressed(k);
    }

    void Release(Key k, bool force = false)
    {
        if (k.holders > 0 && !force) return;
        k.pivot.localRotation = Quaternion.identity;
        k.rend.material.color = k.lit ? Color.Lerp(k.baseColor, new Color(1f, 0.85f, 0.2f), 0.7f) : k.baseColor;
        if (k.src.isPlaying && (!sustain || PianoSynth.Loops(instrument)))
        {
            if (k.fade != null) StopCoroutine(k.fade);
            k.fade = StartCoroutine(FadeOut(k.src, PianoSynth.Loops(instrument) ? 0.08f : 0.3f));
        }
    }

    IEnumerator FadeOut(AudioSource src, float time)
    {
        float v0 = src.volume;
        for (float t = 0; t < time; t += Time.deltaTime) { src.volume = v0 * (1 - t / time); yield return null; }
        src.Stop();
        src.volume = v0;
    }

    // ---------------- input: fingertips ----------------

    void Update()
    {
        if (!built) return;
        for (int h = 0; h < 2; h++)
            for (int f = 0; f < 5; f++)
            {
                Key current = fingerKey[h, f];
                if (!HandJointUtils.TryGetJointPose(Tips[f], Hands[h], out MixedRealityPose pose))
                {
                    if (current != null) { fingerKey[h, f] = null; Up(current); }
                    continue;
                }
                Vector3 p = transform.InverseTransformPoint(pose.Position);
                float speed = (fingerPrevY[h, f] - p.y) / Mathf.Max(Time.deltaTime, 0.005f); // downward m/s
                fingerPrevY[h, f] = p.y;

                if (current != null)
                {
                    // still on the same key?
                    bool inside = p.x >= current.x0 - 0.003f && p.x <= current.x1 + 0.003f && p.z >= current.z0 - 0.01f && p.z <= current.z1 + 0.01f;
                    if (inside && p.y < current.top + ReleaseAbove) continue;
                    fingerKey[h, f] = null;
                    Up(current);
                }
                var k = KeyUnder(p);
                if (k != null && p.y < k.top + PressAbove && p.y > k.top - 0.05f)
                {
                    fingerKey[h, f] = k;
                    Down(k, Mathf.Clamp(0.35f + speed * 1.5f, 0.35f, 1f));
                }
            }
    }

    Key KeyUnder(Vector3 p)
    {
        foreach (var k in keys) if (k.black && p.x >= k.x0 && p.x <= k.x1 && p.z >= k.z0 && p.z <= k.z1 && p.y > k.top - BlackHeight - 0.03f) return k;
        foreach (var k in keys) if (!k.black && p.x >= k.x0 && p.x <= k.x1 && p.z >= k.z0 && p.z <= k.z1) return k;
        return null;
    }

    void Down(Key k, float volume)
    {
        k.holders++;
        if (k.holders > 1) return;
        k.pivot.localRotation = Quaternion.Euler(PressAngle, 0, 0);
        k.rend.material.color = Color.Lerp(k.baseColor, NoteColor(k.index), 0.6f);
        NoteOn(k, volume);
    }

    void Up(Key k)
    {
        k.holders = Mathf.Max(0, k.holders - 1);
        Release(k);
    }

    // air-tap / hand ray
    public void PointerDown(int i) => Down(keys[i], 0.8f);
    public void PointerUp(int i) => Up(keys[i]);

    static Color NoteColor(int i) => Color.HSVToRGB((i % 12) / 12f, 0.75f, 1f);

    /// <summary>A small colored ball rises from the key and fades out.</summary>
    IEnumerator Flyer(Key k)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(transform, false);
        Vector3 start = new Vector3((k.x0 + k.x1) / 2, k.top + 0.01f, k.z1 + 0.01f);
        go.transform.localPosition = start;
        go.transform.localScale = Vector3.one * 0.012f;
        var r = go.GetComponent<Renderer>();
        r.sharedMaterial = unlitMaterial;
        Color c = NoteColor(k.index);
        r.material.color = c;
        for (float t = 0; t < 0.9f; t += Time.deltaTime)
        {
            float e = t / 0.9f;
            go.transform.localPosition = start + new Vector3(Mathf.Sin(e * 9f) * 0.004f, e * 0.12f, e * 0.02f);
            go.transform.localScale = Vector3.one * Mathf.Lerp(0.012f, 0.004f, e);
            r.material.color = Color.Lerp(c, Color.black, e); // black = transparent on HoloLens: fades out
            yield return null;
        }
        Destroy(go);
    }

    // ---------------- settings ----------------

    void SetInstrument(PianoSynth.Instrument i)
    {
        instrument = i;
        foreach (var k in keys) { k.holders = 0; Release(k, true); }
        LoadClips();
        UpdateStatus();
    }

    void SetSustain(bool on) { sustain = on; UpdateStatus(); }

    void Octave(int delta)
    {
        int m = Mathf.Clamp(baseMidi + delta, 36, 84);
        if (m == baseMidi) { Sfx.Play(Sfx.Kind.Error, transform.position); return; }
        baseMidi = m;
        StopSong();
        LoadClips();
        RefreshLabels();
        UpdateStatus();
    }

    void SetLabels(bool on) { labels = on; RefreshLabels(); }

    void RefreshLabels()
    {
        foreach (var k in keys)
        {
            if (k.label == null) continue;
            int midi = baseMidi + k.index;
            bool c = midi % 12 == 0;
            k.label.text = labels ? (c ? $"<b>C{midi / 12 - 1}</b>" : Names[midi % 12]) : "";
            k.label.color = c ? new Color(0.85f, 0.3f, 0.2f) : new Color(0.35f, 0.35f, 0.45f);
        }
    }

    void UpdateStatus()
    {
        if (status == null) return;
        string range = $"C{baseMidi / 12 - 1} - C{(baseMidi + 24) / 12 - 1}";
        string extra = loading ? "  <color=#FFD633>loading sounds...</color>" : "";
        string lessonText = lesson != null ? $"\n<color=#FFD633>teach me: {lessonPos}/{lesson.Length} - play the yellow key</color>" : "";
        status.text = $"<b>{instrument}</b>  |  {range}  |  sustain {(sustain ? "ON" : "off")}{extra}{lessonText}";
        Status($"piano: {instrument}, {range}, sustain {(sustain ? "on" : "off")}" + (loading ? " (loading)" : ""));
    }

    // ---------------- songs ----------------

    static class Songs
    {
        // (semitones from C4, beats); public-domain melodies
        public static readonly (int n, float b)[] OdeToJoy =
        {
            (4,1),(4,1),(5,1),(7,1),(7,1),(5,1),(4,1),(2,1),(0,1),(0,1),(2,1),(4,1),(4,1.5f),(2,0.5f),(2,2),
            (4,1),(4,1),(5,1),(7,1),(7,1),(5,1),(4,1),(2,1),(0,1),(0,1),(2,1),(4,1),(2,1.5f),(0,0.5f),(0,2),
        };
        public static readonly (int n, float b)[] Twinkle =
        {
            (0,1),(0,1),(7,1),(7,1),(9,1),(9,1),(7,2),(5,1),(5,1),(4,1),(4,1),(2,1),(2,1),(0,2),
            (7,1),(7,1),(5,1),(5,1),(4,1),(4,1),(2,2),(7,1),(7,1),(5,1),(5,1),(4,1),(4,1),(2,2),
            (0,1),(0,1),(7,1),(7,1),(9,1),(9,1),(7,2),(5,1),(5,1),(4,1),(4,1),(2,1),(2,1),(0,2),
        };
    }

    int KeyIndex(int semitonesFromC4) => Mathf.Clamp(60 + semitonesFromC4 - baseMidi, 0, 24);

    void PlaySong((int n, float b)[] notes)
    {
        StopSong();
        song = StartCoroutine(SongRoutine(notes));
    }

    IEnumerator SongRoutine((int n, float b)[] notes)
    {
        while (loading) yield return null;
        const float beat = 0.5f; // 120 bpm
        foreach (var (n, b) in notes)
        {
            var k = keys[KeyIndex(n)];
            Down(k, 0.7f);
            yield return new WaitForSeconds(b * beat * 0.85f);
            Up(k);
            yield return new WaitForSeconds(b * beat * 0.15f);
        }
        song = null;
    }

    void Teach((int n, float b)[] notes)
    {
        StopSong();
        lesson = Array.ConvertAll(notes, x => KeyIndex(x.n));
        lessonPos = 0;
        LightLesson();
        UpdateStatus();
    }

    void LessonPressed(Key k)
    {
        if (lesson == null || lessonPos >= lesson.Length) return;
        if (k.index != lesson[lessonPos]) return; // wrong notes simply sound
        lessonPos++;
        if (lessonPos >= lesson.Length)
        {
            Sfx.Play(Sfx.Kind.Win, transform.position + Vector3.up * 0.1f);
            DebugPanel.SetAction("song complete - well done!");
            lesson = null;
            ClearLights();
        }
        else LightLesson();
        UpdateStatus();
    }

    void LightLesson()
    {
        ClearLights();
        if (lesson == null || lessonPos >= lesson.Length) return;
        var k = keys[lesson[lessonPos]];
        k.lit = true;
        if (k.holders == 0) k.rend.material.color = Color.Lerp(k.baseColor, new Color(1f, 0.85f, 0.2f), 0.7f);
    }

    void ClearLights()
    {
        foreach (var k in keys)
            if (k.lit) { k.lit = false; if (k.holders == 0) k.rend.material.color = k.baseColor; }
    }

    void StopSong()
    {
        if (song != null) { StopCoroutine(song); song = null; foreach (var k in keys) { k.holders = 0; Release(k, true); } }
        if (lesson != null) { lesson = null; ClearLights(); UpdateStatus(); }
    }

    // ---------------- key component (air tap / hand ray) ----------------

    public class KeyView : MonoBehaviour, IMixedRealityPointerHandler
    {
        PianoGame game; int index; bool down;
        public void Init(PianoGame g, int i) { game = g; index = i; }
        public void OnPointerDown(MixedRealityPointerEventData e) { if (down) return; down = true; game.PointerDown(index); }
        public void OnPointerUp(MixedRealityPointerEventData e) { if (!down) return; down = false; game.PointerUp(index); }
        public void OnPointerClicked(MixedRealityPointerEventData e) { }
        public void OnPointerDragged(MixedRealityPointerEventData e) { }
    }
}
