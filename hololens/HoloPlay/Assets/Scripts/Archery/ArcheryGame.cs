using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.SpatialAwareness;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// Archery in your real room. A bow appears in your bow hand (left by default: make a fist); pinch the string with
/// the other hand, pull back and let go. Arrows fly with gravity and stick in the real walls and furniture
/// (spatial mesh). Targets appear on the real walls, on tables and in the air; balloons float up; some targets move.
/// The spatial mesh occludes holograms (a target behind the sofa is hidden by it). Sounds come from where the
/// target is (spatial audio) and an arrow at the edge of view points to targets you can't see.
/// Modes: practice (3 targets, always) and a 60 s round with targets all around you (best score saved).
/// </summary>
public class ArcheryGame : PlayGame
{
    public override string Title => "Archery";
    public override string Description => "bow and arrows\ntargets in your room";

    const int SpatialLayer = 31;
    const int HitMask = (1 << ArcheryTarget.Layer) | (1 << SpatialLayer);
    const float BowHalf = 0.36f;         // half the bow length (m)
    const float RestNock = 0.06f;        // string distance from the grip at rest (brace height)
    const float ArrowLength = 0.55f;
    const float MinDraw = 0.12f, FullDraw = 0.45f, MinSpeed = 8f, MaxSpeed = 38f;
    const float PinchOn = 0.03f, PinchOff = 0.05f, GrabRadius = 0.15f;
    const float RoundTime = 60f;
    static readonly Vector3 Gravity = new Vector3(0, -9.81f, 0);

    // ---- bow ----
    Handedness bowHand = Handedness.Left;
    Handedness StringHand => bowHand == Handedness.Left ? Handedness.Right : Handedness.Left;
    Transform bow;
    LineRenderer limbs, bowString;
    Material stringMat;
    Transform nocked;
    float bowSeenAt = -10, stringSeenAt = -10;
    bool pinched, drawing, stringNear;
    Vector3 nockPoint;
    float power;
    LineRenderer aimLine;
    Transform aimDot;
    bool aimOn = true;

    // ---- arrows ----
    class Arrow { public Transform t; public Vector3 pos, vel; public float age; }
    readonly List<Arrow> flying = new List<Arrow>();
    readonly Queue<Transform> stuck = new Queue<Transform>();
    GameObject arrowTemplate;

    // ---- targets / game ----
    readonly List<ArcheryTarget> targets = new List<ArcheryTarget>();
    bool round;
    float roundStart, roundEnd, nextSpawn;
    int score, shots, hits, best;
    bool balloons = true, movers = true;
    SpatialAwarenessMeshDisplayOptions meshMode = SpatialAwarenessMeshDisplayOptions.Occlusion;

    // ---- HUD ----
    TextMesh hud;
    Transform pointer;
    string flash; float flashUntil;
    bool built;

    // ---------------- PlayGame ----------------

    public override IEnumerable<(string phrase, Action action)> Commands() => new (string, Action)[]
    {
        ("start round", StartRound), ("new round", StartRound), ("stop round", StartPractice), ("practice", StartPractice),
        ("show aim", () => SetAim(true)), ("hide aim", () => SetAim(false)),
        ("switch hands", SwitchHands),
        ("new targets", NewTargets), ("clear arrows", ClearArrows), ("reset score", ResetScore),
        ("balloons on", () => SetBalloons(true)), ("balloons off", () => SetBalloons(false)),
        ("moving targets on", () => SetMovers(true)), ("moving targets off", () => SetMovers(false)),
        ("occlusion on", () => SetMesh(SpatialAwarenessMeshDisplayOptions.Occlusion)),
        ("occlusion off", () => SetMesh(SpatialAwarenessMeshDisplayOptions.None)),
        ("show mesh", () => SetMesh(SpatialAwarenessMeshDisplayOptions.Visible)),
        ("hide mesh", () => SetMesh(SpatialAwarenessMeshDisplayOptions.Occlusion)),
    };

    public override IEnumerable<(string label, Action action)> MenuItems() => new (string, Action)[]
    {
        ("Round", StartRound), ("Practice", StartPractice), ("New targets", NewTargets),
        ("Aim line", () => SetAim(!aimOn)), ("Hands", SwitchHands), ("Clear arrows", ClearArrows),
        ("Mesh", () => SetMesh(meshMode == SpatialAwarenessMeshDisplayOptions.Visible
                                ? SpatialAwarenessMeshDisplayOptions.Occlusion : SpatialAwarenessMeshDisplayOptions.Visible)),
    };

    const string H = "<color=#FFD633>", E = "</color>";
    public override string HelpEn =>
        H + "ARCHERY" + E + "\n" +
        "Bow hand (left): make a fist in front of you.\n" +
        "Other hand: pinch the string, pull back, let go.\n" +
        "Further = stronger. Green line = where it goes.\n" +
        H + "GAME" + E + "  start round (60 s, targets all around)\n" +
        "     practice - new targets - reset score\n" +
        "     center 10, rings 8 6 4 2, moving x2, balloon 5\n" +
        H + "OPTIONS" + E + "  show aim / hide aim - switch hands\n" +
        "     balloons on/off - moving targets on/off\n" +
        "     clear arrows - show mesh / hide mesh\n" +
        "     occlusion on / off\n" +
        "     \"place here\" = a target on the table you look at";
    public override string HelpPt =>
        H + "ARCO E FLECHA" + E + "\n" +
        "Mão do arco (esquerda): feche o punho à frente.\n" +
        "Outra mão: pinça na corda, puxe e solte.\n" +
        "Mais puxado = mais forte. Linha verde = trajetória.\n" +
        H + "JOGO" + E + "  start round (60 s, alvos em volta)\n" +
        "     practice - new targets - reset score\n" +
        "     centro 10, anéis 8 6 4 2, móvel x2, balão 5\n" +
        H + "OPÇÕES" + E + "  show aim / hide aim - switch hands\n" +
        "     balloons on/off - moving targets on/off\n" +
        "     clear arrows - show mesh / hide mesh\n" +
        "     occlusion on / off (móveis reais escondem)\n" +
        "     \"place here\" = alvo na mesa que você olha";

    /// <summary>The game lives in world space (targets in the room): its root stays at the origin.</summary>
    public override void PlaceInFront() => transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

    /// <summary>"place here": a standing target on the table / floor you look at.</summary>
    public override void PlaceOn(Vector3 point)
    {
        var head = Camera.main.transform;
        Spawn(ArcheryTarget.Kind.Standing, point, head.position - point, round ? 8f : 0f);
    }

    public override void OnOpen()
    {
        EnsureBuilt();
        best = PlayerPrefs.GetInt("archery_best", 0);
        PointerUtils.SetHandRayPointerBehavior(PointerBehavior.AlwaysOff); // no hand rays in the way of the bow
        ApplyMesh();
        StartPractice();
    }

    public override void OnClose()
    {
        PointerUtils.SetHandRayPointerBehavior(PointerBehavior.Default);
        SetMeshDisplay(SpatialAwarenessMeshDisplayOptions.None);
        if (HandMenu.Instance != null) HandMenu.Instance.Suppressed = false;
        drawing = false;
        ClearTargets();
        ClearArrows();
    }

    // ---------------- building ----------------

    void EnsureBuilt()
    {
        if (built) return;
        built = true;

        // bow: riser (grip) + limbs + string, built along +Z (shooting direction) with +Y up
        bow = new GameObject("Bow").transform;
        bow.SetParent(transform, false);
        Box(bow, "riser", new Vector3(0, 0, 0.005f), new Vector3(0.022f, 0.2f, 0.03f), new Color(0.42f, 0.24f, 0.12f));
        Box(bow, "grip", new Vector3(0, 0, 0.005f), new Vector3(0.026f, 0.08f, 0.034f), new Color(0.2f, 0.18f, 0.2f));
        Box(bow, "arrow rest", new Vector3(0.013f, 0.045f, 0.012f), new Vector3(0.008f, 0.006f, 0.02f), new Color(0.6f, 0.6f, 0.65f));
        limbs = Line(bow, "limbs", 0.016f, new Color(0.55f, 0.32f, 0.16f));
        limbs.positionCount = 21;
        var curve = new AnimationCurve(new Keyframe(0, 0.45f), new Keyframe(0.5f, 1f), new Keyframe(1, 0.45f));
        limbs.widthCurve = curve;
        bowString = Line(bow, "string", 0.0025f, new Color(0.95f, 0.95f, 0.9f));
        stringMat = bowString.material;
        bowString.positionCount = 3;

        arrowTemplate = BuildArrow();
        arrowTemplate.SetActive(false);
        nocked = Instantiate(arrowTemplate, bow).transform;
        nocked.name = "Nocked arrow";

        aimLine = Line(transform, "aim", 0.004f, new Color(0.3f, 1f, 0.45f));
        aimLine.useWorldSpace = true;
        aimDot = Box(transform, "aim dot", Vector3.zero, Vector3.one * 0.03f, new Color(0.3f, 1f, 0.45f), lit: false).transform;
        aimDot.gameObject.SetActive(false);

        hud = Text(transform, "", Vector3.zero, 0.0032f, new Color(0.9f, 0.95f, 1f));
        var p = new GameObject("Pointer");
        p.transform.SetParent(transform, false);
        p.AddComponent<MeshFilter>().sharedMesh = Cone(8);
        var pr = p.AddComponent<MeshRenderer>();
        pr.sharedMaterial = unlitMaterial;
        pr.material.color = new Color(1f, 0.6f, 0.15f);
        pointer = p.transform;
        pointer.localScale = new Vector3(0.012f, 0.012f, 0.035f);
        pointer.gameObject.SetActive(false);
    }

    LineRenderer Line(Transform parent, string name, float width, Color c)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.widthMultiplier = width;
        lr.numCapVertices = 2;
        lr.sharedMaterial = unlitMaterial;
        lr.material.color = c;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return lr;
    }

    /// <summary>Arrow with its TIP at the local origin, pointing +Z (shaft back to -ArrowLength).</summary>
    GameObject BuildArrow()
    {
        var root = new GameObject("Arrow");
        root.transform.SetParent(transform, false);
        const float headLen = 0.035f;
        var shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Destroy(shaft.GetComponent<Collider>());
        shaft.transform.SetParent(root.transform, false);
        shaft.transform.localRotation = Quaternion.Euler(90, 0, 0);
        shaft.transform.localPosition = new Vector3(0, 0, -(ArrowLength + headLen) / 2);
        shaft.transform.localScale = new Vector3(0.007f, (ArrowLength - headLen) / 2, 0.007f);
        var sr = shaft.GetComponent<Renderer>();
        sr.sharedMaterial = material;
        sr.material.color = new Color(0.85f, 0.7f, 0.45f);

        var head = new GameObject("head");
        head.transform.SetParent(root.transform, false);
        head.transform.localScale = new Vector3(0.007f, 0.007f, headLen);
        head.AddComponent<MeshFilter>().sharedMesh = Cone(10);
        var hr = head.AddComponent<MeshRenderer>();
        hr.sharedMaterial = material;
        hr.material.color = new Color(0.7f, 0.72f, 0.78f);

        for (int i = 0; i < 3; i++)
        {
            var vane = Box(root.transform, "vane", Vector3.zero, new Vector3(0.0012f, 0.014f, 0.075f),
                           i == 0 ? new Color(1f, 0.85f, 0.2f) : new Color(0.95f, 0.25f, 0.2f));
            float a = i * 120f;
            vane.transform.localRotation = Quaternion.Euler(0, 0, a);
            vane.transform.localPosition = Quaternion.Euler(0, 0, a) * new Vector3(0, 0.009f, 0) + new Vector3(0, 0, -ArrowLength + 0.06f);
        }
        Box(root.transform, "nock", new Vector3(0, 0, -ArrowLength - 0.005f), new Vector3(0.008f, 0.008f, 0.012f), new Color(0.95f, 0.25f, 0.2f));
        return root;
    }

    /// <summary>Cone along +Z: tip at z = 0, base (radius 1) at z = -1.</summary>
    static Mesh Cone(int seg)
    {
        var v = new List<Vector3> { Vector3.zero, new Vector3(0, 0, -1) };
        var tri = new List<int>();
        for (int i = 0; i < seg; i++)
        {
            float a = i * Mathf.PI * 2 / seg;
            v.Add(new Vector3(Mathf.Cos(a), Mathf.Sin(a), -1));
        }
        for (int i = 0; i < seg; i++)
        {
            int a = 2 + i, b = 2 + (i + 1) % seg;
            tri.AddRange(new[] { 0, b, a });  // side
            tri.AddRange(new[] { 1, a, b });  // base
        }
        var m = new Mesh { name = "cone" };
        m.SetVertices(v);
        m.SetTriangles(tri, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }

    // ---------------- options ----------------

    void SetAim(bool on) { aimOn = on; Flash(on ? "aim line on" : "aim line off"); }
    void SetBalloons(bool on) { balloons = on; Flash(on ? "balloons on" : "balloons off"); }
    void SetMovers(bool on) { movers = on; Flash(on ? "moving targets on" : "moving targets off"); }

    void SwitchHands()
    {
        bowHand = StringHand;
        drawing = false;
        Flash($"bow in your {(bowHand == Handedness.Left ? "LEFT" : "RIGHT")} hand");
    }

    void SetMesh(SpatialAwarenessMeshDisplayOptions mode)
    {
        meshMode = mode;
        ApplyMesh();
        Flash(mode == SpatialAwarenessMeshDisplayOptions.Visible ? "room mesh visible"
            : mode == SpatialAwarenessMeshDisplayOptions.Occlusion ? "occlusion on: real objects hide holograms"
            : "occlusion off");
    }

    void ApplyMesh() => SetMeshDisplay(meshMode);

    static void SetMeshDisplay(SpatialAwarenessMeshDisplayOptions mode)
    {
        if (CoreServices.SpatialAwarenessSystem is IMixedRealityDataProviderAccess access)
            foreach (var o in access.GetDataProviders<IMixedRealitySpatialAwarenessMeshObserver>())
                o.DisplayOption = mode;
    }

    // ---------------- modes ----------------

    void StartPractice()
    {
        round = false;
        ClearTargets();
        score = shots = hits = 0;
        nextSpawn = Time.time + 0.5f;
        Flash("practice: shoot the targets", 3f);
        Status("archery: practice");
    }

    void StartRound()
    {
        round = true;
        ClearTargets();
        ClearArrows();
        score = shots = hits = 0;
        roundStart = Time.time + 3f;
        roundEnd = roundStart + RoundTime;
        nextSpawn = roundStart;
        Sfx.Play(Sfx.Kind.Select, Camera.main.transform.position, 0.6f, 0f);
        Status("archery: round");
    }

    void EndRound()
    {
        round = false;
        ClearTargets();
        bool record = score > best;
        if (record) { best = score; PlayerPrefs.SetInt("archery_best", best); PlayerPrefs.Save(); }
        Flash($"<b>ROUND OVER</b>  {score} points - hits {hits}/{shots}" + (record ? "  <color=#FFD633>NEW BEST!</color>" : $"  (best {best})"), 8f);
        Sfx.Play(record ? Sfx.Kind.Win : Sfx.Kind.Check, Camera.main.transform.position, 0.8f, 0f);
        score = shots = hits = 0;
        nextSpawn = Time.time + 8f; // back to practice targets after the summary
    }

    void NewTargets() { ClearTargets(); nextSpawn = Time.time; }
    void ResetScore() { score = shots = hits = 0; Flash("score reset"); }

    void ClearTargets()
    {
        foreach (var t in targets) if (t != null) Destroy(t.gameObject);
        targets.Clear();
    }

    void ClearArrows()
    {
        foreach (var a in flying) if (a.t != null) Destroy(a.t.gameObject);
        flying.Clear();
        while (stuck.Count > 0) { var t = stuck.Dequeue(); if (t != null) Destroy(t.gameObject); }
    }

    void Flash(string s, float time = 2.5f) { flash = s; flashUntil = Time.time + time; }

    // ---------------- frame ----------------

    void Update()
    {
        if (!built) return;
        var head = Camera.main.transform;
        UpdateBow(head);
        UpdateArrows(Time.deltaTime);
        UpdateTargets(head);
        UpdateHud(head);
    }

    // ---------------- bow + string ----------------

    void UpdateBow(Transform head)
    {
        float dt = Time.deltaTime;
        bool hasGrip = HandJointUtils.TryGetJointPose(TrackedHandJoint.Palm, bowHand, out MixedRealityPose palm);
        if (hasGrip) bowSeenAt = Time.time;
        bool show = Time.time - bowSeenAt < 0.4f;
        if (bow.gameObject.activeSelf != show) bow.gameObject.SetActive(show);
        if (!show)
        {
            if (drawing) EndDraw(false);
            aimLine.enabled = false; aimDot.gameObject.SetActive(false);
            return;
        }
        Vector3 grip = hasGrip ? palm.Position : bow.position;

        // string hand: pinch = thumb tip close to index tip
        bool sTracked = HandJointUtils.TryGetJointPose(TrackedHandJoint.IndexTip, StringHand, out MixedRealityPose idx);
        sTracked &= HandJointUtils.TryGetJointPose(TrackedHandJoint.ThumbTip, StringHand, out MixedRealityPose thumb);
        Vector3 pinchPoint = Vector3.zero;
        if (sTracked)
        {
            stringSeenAt = Time.time;
            pinchPoint = (idx.Position + thumb.Position) / 2;
            float d = Vector3.Distance(idx.Position, thumb.Position);
            pinched = pinched ? d < PinchOff : d < PinchOn;
        }

        Vector3 restNock = bow.TransformPoint(0, 0, -RestNock);
        stringNear = sTracked && Vector3.Distance(pinchPoint, restNock) < GrabRadius;
        if (!drawing && sTracked && pinched && stringNear) StartDraw();

        if (drawing)
        {
            if (sTracked)
            {
                nockPoint = pinchPoint;
                if (!pinched) { EndDraw(true); }
            }
            else if (Time.time - stringSeenAt > 0.35f) EndDraw(true); // hand left the sensors' view: it was released
        }

        // orientation: drawing -> the arrow points from the string hand through the grip
        Vector3 fwd = drawing ? grip - nockPoint : grip - (head.position + Vector3.down * 0.25f);
        if (fwd.sqrMagnitude < 0.0025f) fwd = bow.forward;
        fwd.Normalize();
        Vector3 up = Vector3.ProjectOnPlane(drawing ? head.up : Vector3.up, fwd);
        if (up.sqrMagnitude < 1e-4f) up = bow.up;
        var rot = Quaternion.LookRotation(fwd, up);
        bow.position = grip;
        bow.rotation = drawing ? rot : Quaternion.Slerp(bow.rotation, rot, 1 - Mathf.Exp(-12f * dt));

        float draw = drawing ? Mathf.Clamp(Vector3.Distance(grip, nockPoint), RestNock, FullDraw + 0.08f) : RestNock;
        power = drawing ? Mathf.Clamp01((draw - MinDraw) / (FullDraw - MinDraw)) : 0f;
        ShapeBow(draw, power);
        nocked.gameObject.SetActive(drawing);
        if (drawing) nocked.localPosition = new Vector3(0, 0, -draw + ArrowLength);

        stringMat.color = drawing ? Color.Lerp(new Color(1f, 1f, 0.6f), new Color(1f, 0.45f, 0.15f), power)
                        : stringNear ? new Color(1f, 0.9f, 0.3f) : new Color(0.95f, 0.95f, 0.9f);
        UpdateAim(draw);
    }

    void ShapeBow(float draw, float p)
    {
        float tipBack = RestNock + 0.07f * p;          // the limbs bend back as you draw
        float half = BowHalf * (1 - 0.06f * p);
        for (int i = 0; i < 21; i++)
        {
            float s = i / 10f - 1f;                     // -1..1
            float bend = Mathf.Max(0, (Mathf.Abs(s) - 0.18f) / 0.82f);
            limbs.SetPosition(i, new Vector3(0, s * half, -tipBack * bend * bend + 0.012f * (1 - Mathf.Abs(s))));
        }
        bowString.SetPosition(0, new Vector3(0, half, -tipBack));
        bowString.SetPosition(1, new Vector3(0, 0, -Mathf.Max(draw, tipBack)));
        bowString.SetPosition(2, new Vector3(0, -half, -tipBack));
    }

    void StartDraw()
    {
        drawing = true;
        nockPoint = bow.TransformPoint(0, 0, -RestNock);
        if (HandMenu.Instance != null) HandMenu.Instance.Suppressed = true;
        Sfx.Play(Sfx.Kind.Click, nockPoint, 0.4f);
    }

    void EndDraw(bool shoot)
    {
        drawing = false;
        if (HandMenu.Instance != null) HandMenu.Instance.Suppressed = false;
        nocked.gameObject.SetActive(false);
        if (!shoot || power < 0.05f) { power = 0; return; } // not pulled: just let the string go
        Vector3 dir = bow.forward;
        float draw = Mathf.Clamp(Vector3.Distance(bow.position, nockPoint), RestNock, FullDraw + 0.08f);
        var t = Instantiate(arrowTemplate, transform).transform;
        t.gameObject.SetActive(true);
        var a = new Arrow { t = t, pos = bow.position + dir * (ArrowLength - draw), vel = dir * Mathf.Lerp(MinSpeed, MaxSpeed, power) };
        t.SetPositionAndRotation(a.pos, Quaternion.LookRotation(dir, bow.up));
        flying.Add(a);
        shots++;
        Sfx.Play(Sfx.Kind.Twang, bow.position, 0.7f);
        power = 0;
    }

    /// <summary>Green trajectory preview while drawing (same physics as the arrow) + a dot where it lands.</summary>
    void UpdateAim(float draw)
    {
        bool on = aimOn && drawing && power > 0.02f;
        aimLine.enabled = on;
        if (!on) { aimDot.gameObject.SetActive(false); return; }
        Vector3 dir = bow.forward;
        Vector3 pos = bow.position + dir * (ArrowLength - draw);
        Vector3 vel = dir * Mathf.Lerp(MinSpeed, MaxSpeed, power);
        var pts = new List<Vector3> { pos };
        bool hit = false;
        const float step = 0.03f;
        for (int i = 0; i < 60 && !hit; i++)
        {
            Vector3 next = pos + vel * step + 0.5f * Gravity * step * step;
            vel += Gravity * step;
            Vector3 seg = next - pos;
            if (Physics.Raycast(pos, seg.normalized, out var h, seg.magnitude, HitMask, QueryTriggerInteraction.Ignore))
            {
                next = h.point;
                hit = true;
            }
            pts.Add(next);
            pos = next;
        }
        aimLine.positionCount = pts.Count;
        aimLine.SetPositions(pts.ToArray());
        aimDot.gameObject.SetActive(hit);
        if (hit) aimDot.position = pos;
    }

    // ---------------- arrows in flight ----------------

    void UpdateArrows(float dt)
    {
        for (int i = flying.Count - 1; i >= 0; i--)
        {
            var a = flying[i];
            if (a.t == null) { flying.RemoveAt(i); continue; }
            a.age += dt;
            Vector3 next = a.pos + a.vel * dt + 0.5f * Gravity * dt * dt;
            a.vel += Gravity * dt;
            Vector3 seg = next - a.pos;
            float len = seg.magnitude;
            Vector3 dir = len > 1e-6f ? seg / len : a.t.forward;
            Vector3 from = a.pos;
            bool done = false;
            for (int tries = 0; tries < 4 && len > 1e-5f; tries++)
            {
                if (!Physics.Raycast(from, dir, out var h, len, HitMask, QueryTriggerInteraction.Ignore)) break;
                var target = h.collider.GetComponentInParent<ArcheryTarget>();
                if (target != null)
                {
                    int pts = target.dead ? -1 : target.Score(h.point);
                    if (pts < 0) // went past the round face (box corner): keep flying
                    {
                        float used = h.distance + 0.002f;
                        from = h.point + dir * 0.002f;
                        len -= used;
                        continue;
                    }
                    OnHit(target, pts, h.point);
                    if (target.kind == ArcheryTarget.Kind.Balloon) // pops, the arrow flies on
                    {
                        from = h.point + dir * 0.002f;
                        len -= h.distance + 0.002f;
                        continue;
                    }
                    Stick(a, h.point, dir, target.transform);
                }
                else
                {
                    Stick(a, h.point, dir, null);
                    Sfx.Play(Sfx.Kind.Thunk, h.point, 0.8f, 1f);
                }
                done = true;
                break;
            }
            if (done) { flying.RemoveAt(i); continue; }
            a.pos = next;
            a.t.SetPositionAndRotation(next, Quaternion.LookRotation(a.vel, a.t.up));
            if (a.age > 5f) { Destroy(a.t.gameObject); flying.RemoveAt(i); }
        }
    }

    void Stick(Arrow a, Vector3 point, Vector3 dir, Transform parent)
    {
        a.t.SetPositionAndRotation(point + dir * 0.03f, Quaternion.LookRotation(dir, a.t.up));
        if (parent != null) a.t.SetParent(parent, true);
        stuck.Enqueue(a.t);
        while (stuck.Count > 24) { var old = stuck.Dequeue(); if (old != null) Destroy(old.gameObject); }
    }

    void OnHit(ArcheryTarget target, int pts, Vector3 point)
    {
        if (round && Time.time > roundEnd) return;
        score += pts;
        hits++;
        bool bull = target.kind != ArcheryTarget.Kind.Balloon && pts >= 10 * target.Multiplier;
        if (target.kind == ArcheryTarget.Kind.Balloon) Sfx.Play(Sfx.Kind.Pop, point, 0.9f, 1f);
        else Sfx.Play(bull ? Sfx.Kind.Win : Sfx.Kind.Hit, point, 0.9f, 1f);
        StartCoroutine(FloatText(point, bull ? $"<b>BULLSEYE +{pts}</b>" : $"+{pts}",
                                 bull ? new Color(1f, 0.85f, 0.2f) : new Color(0.6f, 1f, 0.7f)));
        target.Kill(true);
        targets.Remove(target);
        if (!round) nextSpawn = Mathf.Max(nextSpawn, Time.time + 0.8f);
    }

    IEnumerator FloatText(Vector3 at, string text, Color c)
    {
        var tm = Text(transform, text, at, 0.006f, c);
        var head = Camera.main.transform;
        float dist = Vector3.Distance(head.position, at);
        tm.characterSize = 0.0025f * Mathf.Clamp(dist, 1f, 6f); // readable from far
        for (float t = 0; t < 1.4f; t += Time.deltaTime)
        {
            tm.transform.position = at + Vector3.up * (0.25f + t * 0.25f);
            tm.transform.rotation = Quaternion.LookRotation(tm.transform.position - head.position);
            yield return null;
        }
        Destroy(tm.gameObject);
    }

    // ---------------- targets ----------------

    void UpdateTargets(Transform head)
    {
        for (int i = targets.Count - 1; i >= 0; i--)
        {
            var t = targets[i];
            if (t == null || t.dead) { targets.RemoveAt(i); continue; }
            if (t.Expired) { t.Kill(false); targets.RemoveAt(i); }
        }

        if (round)
        {
            if (Time.time > roundEnd) { EndRound(); return; }
            if (Time.time >= nextSpawn && Time.time >= roundStart && targets.Count < 4)
            {
                SpawnRandom(head, anywhere: true, lifetime: Random.Range(6f, 8f));
                nextSpawn = Time.time + Random.Range(1.4f, 2.6f);
            }
        }
        else if (Time.time >= nextSpawn && targets.Count < 3)
        {
            SpawnRandom(head, anywhere: false, lifetime: 0f);
            nextSpawn = Time.time + 0.4f;
        }
    }

    ArcheryTarget Spawn(ArcheryTarget.Kind kind, Vector3 pos, Vector3 face, float lifetime)
    {
        var t = ArcheryTarget.Create(transform, kind, pos, face, material, lifetime);
        targets.Add(t);
        Sfx.Play(Sfx.Kind.Spawn, t.transform.position, 0.7f, 1f); // you hear where it appeared
        return t;
    }

    /// <summary>
    /// Pick a random direction (in front, or all around in a round) and use the spatial mesh: a wall there gets a
    /// wall target, a table / shelf top a standing one, open space a floating / moving target or a balloon.
    /// </summary>
    bool SpawnRandom(Transform head, bool anywhere, float lifetime)
    {
        Vector3 hf = head.forward; hf.y = 0;
        hf = hf.sqrMagnitude < 1e-4f ? Vector3.forward : hf.normalized;
        for (int attempt = 0; attempt < 16; attempt++)
        {
            float yaw = anywhere ? Random.Range(-170f, 170f) : Random.Range(-55f, 55f);
            float pitch = Random.Range(-18f, 12f);
            Vector3 flat = Quaternion.AngleAxis(yaw, Vector3.up) * hf;
            Vector3 dir = Quaternion.AngleAxis(pitch, Vector3.Cross(flat, Vector3.up)) * flat;
            if (TooClose(head.position + dir * 3f, dir)) continue;

            bool surface = Physics.Raycast(head.position, dir, out var hit, 7f, 1 << SpatialLayer);
            float free = surface ? hit.distance - 0.45f : 5f;
            float r = Random.value;
            var kind = balloons && r < 0.22f ? ArcheryTarget.Kind.Balloon
                     : movers && r < 0.42f ? ArcheryTarget.Kind.Moving
                     : surface ? ArcheryTarget.Kind.Wall : ArcheryTarget.Kind.Floating;

            if (kind == ArcheryTarget.Kind.Balloon || kind == ArcheryTarget.Kind.Moving || kind == ArcheryTarget.Kind.Floating)
            {
                if (free < 1.6f) continue;
                Vector3 p = head.position + dir * Random.Range(1.6f, Mathf.Min(free, 4.5f));
                if (kind == ArcheryTarget.Kind.Balloon) p.y = Mathf.Min(p.y, head.position.y - 0.1f); // room to rise
                if (Physics.CheckSphere(p, 0.3f, 1 << SpatialLayer)) continue;
                if (kind == ArcheryTarget.Kind.Moving)
                {
                    Vector3 side = Vector3.Cross(Vector3.up, -flat).normalized;
                    if (Physics.Raycast(p, side, 0.85f, 1 << SpatialLayer) || Physics.Raycast(p, -side, 0.85f, 1 << SpatialLayer)) continue;
                }
                Spawn(kind, p, -dir, lifetime);
                return true;
            }

            // a real surface
            if (hit.distance < 1.4f) continue;
            if (Mathf.Abs(hit.normal.y) < 0.4f)
            {
                if (Vector3.Dot(hit.normal, -dir) < 0.45f || !FlatAround(head.position, hit)) continue; // too oblique / not flat
                Spawn(ArcheryTarget.Kind.Wall, hit.point + hit.normal * 0.07f, hit.normal, lifetime);
                return true;
            }
            if (hit.normal.y > 0.8f && hit.point.y < head.position.y - 0.35f)
            {
                Vector3 top = hit.point;
                if (Physics.CheckSphere(top + Vector3.up * 0.32f, 0.2f, 1 << SpatialLayer)) continue; // something above
                Spawn(ArcheryTarget.Kind.Standing, top, -dir, lifetime);
                return true;
            }
        }
        return false;
    }

    /// <summary>Don't put two targets almost in the same direction.</summary>
    bool TooClose(Vector3 p, Vector3 dir)
    {
        var head = Camera.main.transform.position;
        foreach (var t in targets)
            if (t != null && Vector3.Angle(t.transform.position - head, dir) < 12f) return true;
        return false;
    }

    /// <summary>The wall around the hit point is flat enough for a 40 cm target (4 more rays at its edges).</summary>
    static bool FlatAround(Vector3 eye, RaycastHit hit)
    {
        Vector3 right = Vector3.Cross(Vector3.up, hit.normal).normalized;
        Vector3 up = Vector3.Cross(hit.normal, right);
        float e = ArcheryTarget.Radius * 0.9f;
        foreach (var off in new[] { right * e, -right * e, up * e, -up * e })
        {
            Vector3 p = hit.point + off + hit.normal * 0.02f;
            Vector3 d = p - eye;
            if (!Physics.Raycast(eye, d.normalized, out var h, d.magnitude + 0.2f, 1 << SpatialLayer)) return false;
            if (Mathf.Abs(Vector3.Dot(h.point - hit.point, hit.normal)) > 0.06f) return false;
        }
        return true;
    }

    // ---------------- HUD ----------------

    void UpdateHud(Transform head)
    {
        // tag-along text near the bottom of the view
        Vector3 want = head.position + head.forward * 1.1f - head.up * 0.16f;
        var ht = hud.transform;
        ht.position = Vector3.Lerp(ht.position, want, 1 - Mathf.Exp(-6f * Time.deltaTime));
        ht.rotation = Quaternion.LookRotation(ht.position - head.position, head.up);

        string line1 = round
            ? (Time.time < roundStart ? $"<b>ROUND</b> starts in {Mathf.CeilToInt(roundStart - Time.time)}..."
               : $"<b>ROUND</b> {Mathf.CeilToInt(roundEnd - Time.time)} s   score <b>{score}</b>   hits {hits}/{shots}   best {best}")
            : $"practice   score <b>{score}</b>   hits {hits}/{shots}" + (best > 0 ? $"   best {best}" : "");
        string hand = bowHand == Handedness.Left ? "LEFT" : "RIGHT", other = bowHand == Handedness.Left ? "right" : "left";
        string line2;
        if (Time.time < flashUntil) line2 = flash;
        else if (!bow.gameObject.activeSelf) line2 = $"<color=#AACCFF>raise your {hand} hand (fist) to hold the bow</color>";
        else if (drawing) line2 = PowerBar(power);
        else line2 = stringNear ? "<color=#FFE066>pinch now and pull back</color>"
                                : $"<color=#AACCFF>bring your {other} hand to the string and pinch</color>";
        hud.text = line1 + "\n" + line2;

        // pointer to the nearest target when none is in view
        ArcheryTarget nearest = null; float bestAngle = 999;
        foreach (var t in targets)
        {
            if (t == null || t.dead) continue;
            float a = Vector3.Angle(head.forward, t.transform.position - head.position);
            if (a < bestAngle) { bestAngle = a; nearest = t; }
        }
        bool show = nearest != null && bestAngle > 22f;
        pointer.gameObject.SetActive(show);
        if (show)
        {
            Vector3 to = nearest.transform.position - head.position;
            Vector3 side = Vector3.ProjectOnPlane(to, head.forward);
            if (side.sqrMagnitude < 1e-4f) side = head.right; // right behind you
            side.Normalize();
            pointer.position = head.position + head.forward * 0.9f + side * 0.14f;
            pointer.rotation = Quaternion.LookRotation(side, head.forward);
            pointer.localScale = new Vector3(0.012f, 0.012f, 0.035f) * (1f + 0.15f * Mathf.Sin(Time.time * 8f));
        }
    }

    static string PowerBar(float p)
    {
        int n = Mathf.RoundToInt(p * 10);
        string color = p >= 0.95f ? "#FF8833" : "#FFE066";
        return $"<color={color}>power {new string('|', n * 2)}{new string('.', (10 - n) * 2)} {p * 100:0}%</color>";
    }
}
