using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// Stargaze: rocks drift toward you from space; LOOK at one (real eye tracking) to lock it, then BLINK TWICE to
/// fire (or pinch, or say "fire"). Gold stars are collected just by looking at them. A rock that reaches you takes
/// a shield; 3 shields. "dwell mode": looking at a rock for 1 s destroys it (no blinking).
/// An eye meter shows what the HoloLens sees of your eyes: tracked or not, blinks with their length and a 3 s
/// timeline (high = fresh eye data, low = no data - a blink shows as a short dip).
/// </summary>
public class StargazeGame : PlayGame
{
    public override string Title => "Stargaze";
    public override string Description => "destroy space rocks\nwith your eyes";

    const float LockTime = 0.25f, LockHold = 0.9f, DwellTime = 1.0f, StarTime = 0.4f;
    const float SpawnDist = 4.5f, HitDist = 0.7f, Spread = 13f, SpreadUp = 8f;
    const int MaxShields = 3;

    EyeGaze eyes;
    bool built, paused, over, dwellMode, meterOn = true;
    int score, shields, destroyed, best;
    float nextSpawn;
    float wave => 1f + destroyed / 8 * 0.25f;

    class Rock { public Transform t; public float r, speed; public Vector3 spin; public bool star; public float look; public Renderer rend; public Color color; }
    readonly List<Rock> rocks = new List<Rock>();
    Rock locked; float lockedUntil;
    Mesh[] rockMeshes;

    Transform cursor; LineRenderer cursorRing; Material cursorMat;
    TextMesh hud, meter;
    LineRenderer timeline;
    readonly Queue<bool> history = new Queue<bool>();
    LineRenderer laser; float laserUntil;
    string flash; float flashUntil;
    bool pinchedL, pinchedR;

    // ---------------- PlayGame ----------------

    public override IEnumerable<(string phrase, Action action)> Commands() => new (string, Action)[]
    {
        ("new game", NewGame), ("restart game", NewGame), ("fire", Fire), ("shoot", Fire),
        ("dwell mode", () => SetDwell(true)), ("blink mode", () => SetDwell(false)),
        ("show meter", () => SetMeter(true)), ("hide meter", () => SetMeter(false)),
        ("pause game", () => SetPause(true)), ("resume game", () => SetPause(false)),
    };

    public override IEnumerable<(string label, Action action)> MenuItems() => new (string, Action)[]
    {
        ("New game", NewGame), ("Fire", Fire), ("Mode", () => SetDwell(!dwellMode)),
        ("Meter", () => SetMeter(!meterOn)), ("Pause", () => SetPause(!paused)),
    };

    const string H = "<color=#FFD633>", E = "</color>";
    public override string HelpEn =>
        H + "STARGAZE" + E + "  (eye tracking)\n" +
        "LOOK at a rock: it locks (red ring).\n" +
        "BLINK TWICE quickly to fire - or pinch, or say \"fire\".\n" +
        "Gold stars: just look at them.\n" +
        "A rock that reaches you costs a shield (3).\n" +
        H + "GAME" + E + "  new game - pause game / resume game\n" +
        H + "MODE" + E + "  dwell mode (look 1 s = destroy)\n" +
        "     blink mode - show meter / hide meter\n" +
        "Eyes not found? Settings > System > Calibration.";
    public override string HelpPt =>
        H + "STARGAZE" + E + "  (rastreamento dos olhos)\n" +
        "OLHE para uma pedra: ela trava (anel vermelho).\n" +
        "PISQUE DUAS VEZES rápido para atirar - ou pinça, ou \"fire\".\n" +
        "Estrelas douradas: basta olhar para elas.\n" +
        "Pedra que chega em você tira um escudo (3).\n" +
        H + "JOGO" + E + "  new game - pause game / resume game\n" +
        H + "MODO" + E + "  dwell mode (olhar 1 s = destrói)\n" +
        "     blink mode - show meter / hide meter\n" +
        "Olhos não detectados? Configurações > Sistema > Calibração.";

    /// <summary>The play area is a fixed spot of "space" in front of you.</summary>
    public override void PlaceInFront()
    {
        var head = Camera.main.transform;
        Vector3 fwd = head.forward; fwd.y = 0;
        fwd = fwd.sqrMagnitude < 1e-4f ? Vector3.forward : fwd.normalized;
        transform.SetPositionAndRotation(head.position, Quaternion.LookRotation(fwd));
    }

    public override void PlaceOn(Vector3 point) => PlaceInFront();

    public override void OnOpen()
    {
        if (eyes == null)
        {
            eyes = new EyeGaze();
            eyes.DoubleBlink += () => { if (!dwellMode) Fire(); };
        }
        EnsureBuilt();
        best = PlayerPrefs.GetInt("stargaze_best", 0);
        NewGame();
    }

    public override void OnClose() => ClearRocks();

    // ---------------- building ----------------

    void EnsureBuilt()
    {
        if (built) return;
        built = true;
        rockMeshes = new Mesh[4];
        for (int i = 0; i < rockMeshes.Length; i++) rockMeshes[i] = LumpySphere(i * 17.3f);

        // eye cursor: small ring where you look
        cursor = new GameObject("Eye cursor").transform;
        cursor.SetParent(transform, false);
        cursorRing = cursor.gameObject.AddComponent<LineRenderer>();
        cursorRing.useWorldSpace = false;
        cursorRing.loop = true;
        cursorRing.positionCount = 24;
        for (int i = 0; i < 24; i++)
        {
            float a = i * Mathf.PI * 2 / 24;
            cursorRing.SetPosition(i, new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0));
        }
        cursorRing.widthMultiplier = 0.004f;
        cursorRing.sharedMaterial = unlitMaterial;
        cursorMat = cursorRing.material;

        hud = Text(transform, "", new Vector3(0, 0.42f, 2.5f), 0.008f, Color.white);
        meter = Text(transform, "", new Vector3(-0.8f, -0.4f, 2.0f), 0.005f, new Color(0.85f, 0.9f, 1f), TextAnchor.MiddleLeft);
        meter.alignment = TextAlignment.Left;
        meter.transform.localRotation = Quaternion.Euler(11, -22, 0); // faces you (lower left of the play area)

        var tl = new GameObject("Eye timeline");
        tl.transform.SetParent(meter.transform, false);
        timeline = tl.AddComponent<LineRenderer>();
        timeline.useWorldSpace = false;
        timeline.widthMultiplier = 0.006f;
        timeline.sharedMaterial = unlitMaterial;
        timeline.material.color = new Color(0.3f, 1f, 0.5f);

        var lz = new GameObject("Laser");
        lz.transform.SetParent(transform, false);
        laser = lz.AddComponent<LineRenderer>();
        laser.useWorldSpace = true;
        laser.positionCount = 2;
        laser.widthMultiplier = 0.01f;
        laser.sharedMaterial = unlitMaterial;
        laser.material.color = new Color(1f, 0.35f, 0.2f);
        laser.enabled = false;
    }

    /// <summary>Sphere with its vertices pushed in/out by noise along their direction (seams stay closed).</summary>
    static Mesh LumpySphere(float seed)
    {
        var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        var src = tmp.GetComponent<MeshFilter>().sharedMesh;
        var v = src.vertices;
        for (int i = 0; i < v.Length; i++)
        {
            Vector3 d = v[i].normalized;
            float n = Mathf.PerlinNoise(d.x * 1.7f + seed, d.y * 1.7f + d.z * 1.3f + seed * 0.5f);
            float n2 = Mathf.PerlinNoise(d.z * 4f + seed, d.x * 4f - d.y * 2f);
            v[i] = d * 0.5f * (0.72f + 0.45f * n + 0.12f * n2);
        }
        var m = new Mesh { name = "rock" };
        m.vertices = v;
        m.triangles = src.triangles;
        m.RecalculateNormals();
        m.RecalculateBounds();
        Destroy(tmp);
        return m;
    }

    // ---------------- game flow ----------------

    void NewGame()
    {
        ClearRocks();
        score = 0; destroyed = 0; shields = MaxShields; over = false; paused = false;
        nextSpawn = Time.time + 1.5f;
        Flash(dwellMode ? "look at a rock for 1 s to destroy it" : "look at a rock, then BLINK TWICE to fire", 5f);
        Status("stargaze: playing");
    }

    void SetDwell(bool on) { dwellMode = on; Flash(on ? "dwell mode: look 1 s to destroy" : "blink mode: blink twice to fire"); }
    void SetMeter(bool on) { meterOn = on; meter.gameObject.SetActive(on); }
    void SetPause(bool on) { paused = on && !over; Flash(paused ? "paused - say \"resume game\"" : "go!"); }
    void Flash(string s, float time = 2.5f) { flash = s; flashUntil = Time.time + time; }

    void ClearRocks()
    {
        foreach (var r in rocks) if (r.t != null) Destroy(r.t.gameObject);
        rocks.Clear();
        locked = null;
    }

    void Spawn()
    {
        bool star = Random.value < 0.15f;
        float yaw = Random.Range(-Spread, Spread), pitch = Random.Range(-SpreadUp, SpreadUp);
        Vector3 dir = transform.rotation * (Quaternion.Euler(-pitch, yaw, 0) * Vector3.forward);
        var head = Camera.main.transform;
        var go = new GameObject(star ? "Star" : "Rock");
        go.transform.SetParent(transform, false);
        go.transform.position = head.position + dir * SpawnDist;
        var rock = new Rock
        {
            t = go.transform, star = star,
            r = star ? 0.09f : Random.Range(0.12f, 0.24f),
            speed = (star ? 0.35f : Random.Range(0.25f, 0.45f)) * wave,
            spin = Random.onUnitSphere * Random.Range(20f, 70f),
        };
        go.transform.localScale = Vector3.one * rock.r * 2;
        go.AddComponent<MeshFilter>().sharedMesh = star ? StarMesh() : rockMeshes[Random.Range(0, rockMeshes.Length)];
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = star ? unlitMaterial : material;
        rock.color = star ? new Color(1f, 0.85f, 0.2f) : Color.HSVToRGB(Random.Range(0.05f, 0.11f), Random.Range(0.25f, 0.5f), Random.Range(0.45f, 0.65f));
        mr.material.color = rock.color;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        rock.rend = mr;
        rocks.Add(rock);
    }

    static Mesh starMesh;
    static Mesh StarMesh()
    {
        if (starMesh != null) return starMesh;
        // flat 5-point star, two-sided
        var v = new List<Vector3> { Vector3.zero };
        for (int i = 0; i < 10; i++)
        {
            float a = Mathf.PI / 2 + i * Mathf.PI / 5, r = i % 2 == 0 ? 0.5f : 0.2f;
            v.Add(new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, 0));
        }
        var tri = new List<int>();
        for (int i = 0; i < 10; i++)
        {
            int a = 1 + i, b = 1 + (i + 1) % 10;
            tri.AddRange(new[] { 0, a, b, 0, b, a });
        }
        starMesh = new Mesh { name = "star" };
        starMesh.SetVertices(v);
        starMesh.SetTriangles(tri, 0);
        starMesh.RecalculateNormals();
        return starMesh;
    }

    void Fire()
    {
        if (over || paused) return;
        var target = locked != null && locked.t != null && Time.time < lockedUntil ? locked : null;
        var head = Camera.main.transform;
        Vector3 from = head.position - head.up * 0.15f;
        if (target == null)
        {
            Sfx.Play(Sfx.Kind.Error, head.position + head.forward, 0.4f, 0f);
            Flash("nothing locked - look at a rock first");
            return;
        }
        laser.enabled = true;
        laser.SetPosition(0, from);
        laser.SetPosition(1, target.t.position);
        laserUntil = Time.time + 0.12f;
        Sfx.Play(Sfx.Kind.Laser, from, 0.6f, 0.3f);
        Explode(target, true);
    }

    void Explode(Rock r, bool byPlayer)
    {
        rocks.Remove(r);
        if (locked == r) locked = null;
        if (r.t == null) return;
        Vector3 p = r.t.position;
        if (byPlayer)
        {
            int pts = Mathf.RoundToInt(10 + 20 * Mathf.Clamp01(Vector3.Distance(Camera.main.transform.position, p) / SpawnDist));
            score += pts;
            destroyed++;
            StartCoroutine(FloatText(p, $"+{pts}", new Color(1f, 0.7f, 0.4f)));
        }
        Sfx.Play(Sfx.Kind.Boom, p, 0.8f, 1f);
        StartCoroutine(Debris(p, r.color, r.r));
        Destroy(r.t.gameObject);
    }

    void Collect(Rock s)
    {
        rocks.Remove(s);
        score += 25;
        Sfx.Play(Sfx.Kind.Coin, s.t.position, 0.8f, 1f);
        StartCoroutine(FloatText(s.t.position, "+25 star", new Color(1f, 0.9f, 0.3f)));
        Destroy(s.t.gameObject);
    }

    IEnumerator Debris(Vector3 at, Color c, float size)
    {
        var parts = new List<(Transform t, Vector3 v)>();
        for (int i = 0; i < 10; i++)
        {
            var b = Box(transform, "debris", Vector3.zero, Vector3.one * size * Random.Range(0.2f, 0.45f), c);
            b.transform.position = at + Random.insideUnitSphere * size * 0.5f;
            b.transform.rotation = Random.rotation;
            parts.Add((b.transform, Random.onUnitSphere * Random.Range(0.6f, 1.6f)));
        }
        for (float t = 0; t < 0.9f; t += Time.deltaTime)
        {
            foreach (var (tr, v) in parts)
            {
                tr.position += v * Time.deltaTime;
                tr.localScale *= 1 - Time.deltaTime * 1.5f;
            }
            yield return null;
        }
        foreach (var (tr, _) in parts) Destroy(tr.gameObject);
    }

    IEnumerator FloatText(Vector3 at, string text, Color c)
    {
        var tm = Text(transform, text, at, 0.01f, c);
        var head = Camera.main.transform;
        for (float t = 0; t < 1.2f; t += Time.deltaTime)
        {
            tm.transform.position = at + Vector3.up * (0.2f + t * 0.3f);
            tm.transform.rotation = Quaternion.LookRotation(tm.transform.position - head.position);
            yield return null;
        }
        Destroy(tm.gameObject);
    }

    // ---------------- frame ----------------

    void Update()
    {
        if (!built || eyes == null) return;
        eyes.Poll();
        var head = Camera.main.transform;
        float dt = Time.deltaTime;
        if (laser.enabled && Time.time > laserUntil) laser.enabled = false;

        // what you look at: the rock whose direction is closest to your gaze (eye tracking ~1.5 deg accuracy)
        Rock looked = null; float bestScore = 1f;
        foreach (var r in rocks)
        {
            if (r.t == null) continue;
            Vector3 to = r.t.position - eyes.Origin;
            float ang = Vector3.Angle(eyes.Direction, to);
            float radius = Mathf.Atan2(r.r, to.magnitude) * Mathf.Rad2Deg + 2f;
            float s = ang / radius;
            if (s < bestScore) { bestScore = s; looked = r; }
        }

        if (!paused && !over)
        {
            if (Time.time >= nextSpawn)
            {
                Spawn();
                nextSpawn = Time.time + Mathf.Max(1.1f, 3f / wave) * Random.Range(0.8f, 1.2f);
            }
            for (int i = rocks.Count - 1; i >= 0; i--)
            {
                var r = rocks[i];
                if (r.t == null) { rocks.RemoveAt(i); continue; }
                Vector3 to = head.position - r.t.position;
                r.t.position += to.normalized * r.speed * dt;
                if (r.star) r.t.rotation = Quaternion.LookRotation(r.t.position - head.position) * Quaternion.Euler(0, 0, Time.time * 60f);
                else r.t.Rotate(r.spin * dt, Space.Self);

                r.look = r == looked ? r.look + dt : Mathf.Max(0, r.look - dt * 2f);
                if (r.star && r.look >= StarTime) { Collect(r); continue; }
                if (!r.star)
                {
                    if (r.look >= LockTime && (locked != r)) { locked = r; Sfx.Play(Sfx.Kind.Click, r.t.position, 0.4f, 1f); }
                    if (locked == r && r == looked) lockedUntil = Time.time + LockHold; // stays locked a moment (for the blinks)
                    if (dwellMode && r.look >= DwellTime) { Explode(r, true); continue; }
                }
                if (to.magnitude < HitDist)
                {
                    if (r.star) { rocks.RemoveAt(i); Destroy(r.t.gameObject); continue; }
                    Explode(r, false);
                    shields--;
                    Sfx.Play(Sfx.Kind.Error, head.position, 0.8f, 0f);
                    Flash($"<color=#FF5555>HIT! shields {shields}</color>");
                    if (shields <= 0) { GameOver(); break; }
                }
            }
            CheckPinch();
        }

        // rock looks: looked = brighter, locked = red tint
        if (locked != null && Time.time > lockedUntil) locked = null;
        foreach (var r in rocks)
        {
            if (r.rend == null || r.star) continue;
            Color c = r == locked ? Color.Lerp(r.color, new Color(1f, 0.25f, 0.2f), 0.6f)
                    : r == looked ? Color.Lerp(r.color, Color.white, 0.35f) : r.color;
            r.rend.material.color = c;
        }

        UpdateCursor(head, looked);
        UpdateTexts(head);
    }

    void CheckPinch()
    {
        foreach (var h in new[] { Handedness.Left, Handedness.Right })
        {
            bool p = false;
            if (HandJointUtils.TryGetJointPose(TrackedHandJoint.IndexTip, h, out MixedRealityPose a) &&
                HandJointUtils.TryGetJointPose(TrackedHandJoint.ThumbTip, h, out MixedRealityPose b))
            {
                float d = Vector3.Distance(a.Position, b.Position);
                bool was = h == Handedness.Left ? pinchedL : pinchedR;
                p = was ? d < 0.045f : d < 0.022f;
                if (p && !was && !dwellMode) Fire();
            }
            if (h == Handedness.Left) pinchedL = p; else pinchedR = p;
        }
    }

    void GameOver()
    {
        over = true;
        bool record = score > best;
        if (record) { best = score; PlayerPrefs.SetInt("stargaze_best", best); PlayerPrefs.Save(); }
        foreach (var r in new List<Rock>(rocks)) Explode(r, false);
        Sfx.Play(record ? Sfx.Kind.Win : Sfx.Kind.Check, Camera.main.transform.position, 0.8f, 0f);
        Flash($"<b>GAME OVER</b>  {score} points" + (record ? "  <color=#FFD633>NEW BEST!</color>" : $"  (best {best})") + "\nsay \"new game\"", 999f);
    }

    void UpdateCursor(Transform head, Rock looked)
    {
        float dist = looked != null && looked.t != null ? Vector3.Distance(eyes.Origin, looked.t.position) - looked.r : 2f;
        Vector3 p = eyes.Origin + eyes.Direction * Mathf.Max(0.5f, dist);
        cursor.position = Vector3.Lerp(cursor.position, p, 1 - Mathf.Exp(-25f * Time.deltaTime));
        cursor.rotation = Quaternion.LookRotation(cursor.position - head.position);
        float size = 0.012f * Mathf.Max(0.5f, dist) / 2f + 0.006f;
        cursor.localScale = Vector3.one * size;
        cursorMat.color = !eyes.UsingEyes ? new Color(0.6f, 0.6f, 0.6f)
                        : eyes.EyesOk ? new Color(0.3f, 0.95f, 1f) : new Color(1f, 0.85f, 0.2f);
    }

    void UpdateTexts(Transform head)
    {
        string hearts = new string('|', Mathf.Max(0, shields)) + new string('.', Mathf.Max(0, MaxShields - shields));
        string line1 = $"score <b>{score}</b>   shields [{hearts}]   best {best}" + (dwellMode ? "   (dwell)" : "") + (paused ? "   PAUSED" : "");
        string line2 = Time.time < flashUntil ? flash : (dwellMode ? "look at a rock for 1 s" : "look at a rock, blink twice (or pinch)");
        hud.text = line1 + "\n<size=36>" + line2 + "</size>";
        hud.transform.rotation = Quaternion.LookRotation(hud.transform.position - head.position);

        if (!meterOn) return;
        // timeline: 3 s of "fresh eye data?" (high) / "no data" (low)
        history.Enqueue(eyes.EyesOk);
        while (history.Count > 180) history.Dequeue();
        int n = history.Count;
        timeline.positionCount = n;
        int i = 0;
        foreach (bool ok in history)
        {
            timeline.SetPosition(i, new Vector3(i * (0.5f / 180f), ok ? -0.10f : -0.13f, 0));
            i++;
        }
        meter.text =
            "<b>EYE METER</b>\n" +
            $"source: {eyes.Describe()}\n" +
            $"eyes: {(eyes.EyesClosed ? "<color=#FFD633>CLOSED</color>" : eyes.EyesOk ? "<color=#66FF88>open</color>" : "-")}\n" +
            $"blinks: {eyes.Blinks}   last: {(eyes.Blinks > 0 ? $"{eyes.LastBlinkMs:0} ms" : "-")}\n" +
            $"permission: {EyeGaze.Permission}\n" +
            "<size=36>timeline 3 s (dip = no eye data / blink)</size>\n\n";
    }
}
