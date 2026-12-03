using UnityEngine;

/// <summary>
/// Guides you to the nearest part of the room that has NOT been photographed yet (RED in the coverage map):
///   - a red marker on that spot that bounces, with red rings rippling out of it (easy to spot),
///   - when it is outside your view, a red arrow at the edge of your view pointing to it ("missing >>").
/// If a spot stays red after 2 photos were taken looking at it (HoloLens mesh glitch, hole, too far),
/// it is skipped automatically; say "skip" to skip it yourself.
/// "show guide" / "hide guide" / "where is missing".
/// </summary>
public class MissingGuide : MonoBehaviour
{
    public Material material;
    [Tooltip("Only look for missing areas this close to you (m).")] public float searchRadius = 5f;
    [Tooltip("Skip a spot after this many photos looking at it without it turning yellow/green.")] public int photosBeforeSkip = 2;

    public bool Enabled { get; set; } = true;
    public bool Active { get; set; }      // set by ScanManager while scanning
    public bool HasTarget { get; private set; }
    public Vector3 Target { get; private set; }

    Transform marker;
    LineRenderer[] ripples;
    TextMesh arrow, hint;
    float nextSearch;
    Vector3 countedTarget;
    int photosAtTarget;

    const int RingSegments = 40;

    void Start()
    {
        var m = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(m.GetComponent<Collider>());
        m.name = "MissingMarker";
        var red = material != null ? new Material(material) { color = new Color(1f, 0.15f, 0.15f) } : null;
        var r = m.GetComponent<Renderer>();
        if (red != null) r.material = red;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        marker = m.transform;
        marker.SetParent(transform, false);

        ripples = new LineRenderer[3];
        for (int i = 0; i < ripples.Length; i++)
        {
            var go = new GameObject("Ripple" + i);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.loop = true;
            lr.useWorldSpace = false;
            lr.positionCount = RingSegments;
            for (int k = 0; k < RingSegments; k++)
            {
                float a = k * Mathf.PI * 2f / RingSegments;
                lr.SetPosition(k, new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f));
            }
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (red != null) lr.sharedMaterial = red;
            ripples[i] = lr;
        }

        arrow = MakeText("MissingArrow", 64, 0.004f, new Color(1f, 0.3f, 0.3f));
        hint = MakeText("MissingHint", 48, 0.0025f, new Color(1f, 0.5f, 0.5f));
        hint.text = "missing - look here";
        SetShown(false, false);
    }

    TextMesh MakeText(string name, int size, float charSize, Color color)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var t = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.font = font;
        // TextMesh MUST use the font's own material, otherwise each letter renders as a white box
        if (font == null || font.material == null) Debug.LogError("[CubeVoice] Text font material missing - text would show white boxes");
        var textRenderer = go.GetComponent<MeshRenderer>();
        textRenderer.sharedMaterial = font.material;
        textRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        t.fontSize = size;
        t.characterSize = charSize;
        t.anchor = TextAnchor.MiddleCenter;
        t.alignment = TextAlignment.Center;
        t.fontStyle = FontStyle.Bold;
        t.color = color;
        return t;
    }

    void SetShown(bool markerOn, bool arrowOn)
    {
        if (marker.gameObject.activeSelf != markerOn) marker.gameObject.SetActive(markerOn);
        if (hint.gameObject.activeSelf != markerOn) hint.gameObject.SetActive(markerOn);
        foreach (var r in ripples) if (r.gameObject.activeSelf != markerOn) r.gameObject.SetActive(markerOn);
        if (arrow.gameObject.activeSelf != arrowOn) arrow.gameObject.SetActive(arrowOn);
    }

    /// <summary>Skip the current missing spot ("skip").</summary>
    public void Skip()
    {
        if (!HasTarget || CoverageMap.Instance == null) return;
        CoverageMap.Instance.MarkSkipped(Target);
        Debug.Log("[CubeVoice] Missing spot skipped");
        nextSearch = 0f;
    }

    /// <summary>Called for every scan photo: if it looked at the current spot and the spot stays red, count it.</summary>
    public void OnPhotoTaken(ScanCamera.Shot shot)
    {
        if (!HasTarget) return;
        Vector3 camPos = shot.hasPose ? (Vector3)shot.cameraToWorld.GetColumn(3) : shot.headPosition;
        Vector3 fwd = shot.headRotation * Vector3.forward;
        Vector3 to = Target - camPos;
        bool lookedAtIt = to.magnitude < 4f && Vector3.Angle(fwd, to) < 22f;
        if (!lookedAtIt) return;
        if ((Target - countedTarget).sqrMagnitude > 0.3f * 0.3f) { countedTarget = Target; photosAtTarget = 0; }
        photosAtTarget++;
        if (photosAtTarget >= photosBeforeSkip)
        {
            // Give the coverage map one more search to clear it; if still the same spot, skip it.
            Debug.Log($"[CubeVoice] Spot still missing after {photosAtTarget} photos - skipping it");
            Skip();
            photosAtTarget = 0;
        }
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        var map = CoverageMap.Instance;
        if (!Enabled || !Active || cam == null || map == null) { HasTarget = false; SetShown(false, false); return; }

        var c = cam.transform;
        if (Time.time >= nextSearch)
        {
            nextSearch = Time.time + 0.5f;
            HasTarget = map.TryNearestMissing(c.position, searchRadius, out var p);
            Target = p;
        }
        if (!HasTarget) { SetShown(false, false); return; }

        // marker: bounces; rings ripple outwards and fade (shrinking width), constant size on screen
        float dist = Vector3.Distance(c.position, Target);
        float s = Mathf.Clamp(dist, 0.5f, 5f);
        float bounce = Mathf.Abs(Mathf.Sin(Time.time * 4f)) * 0.04f * s;
        Vector3 toCam = (c.position - Target).normalized;
        marker.position = Target + toCam * 0.02f + Vector3.up * bounce;
        marker.localScale = Vector3.one * s * 0.022f;
        for (int i = 0; i < ripples.Length; i++)
        {
            float t = Mathf.Repeat(Time.time * 0.8f + i / (float)ripples.Length, 1f); // 0..1
            var tr = ripples[i].transform;
            tr.position = Target + toCam * 0.015f;
            tr.rotation = Quaternion.LookRotation(-toCam, c.up);
            tr.localScale = Vector3.one * s * (0.015f + 0.09f * t);
            ripples[i].widthMultiplier = s * 0.006f * (1f - t);
        }
        hint.transform.position = Target + c.up * s * 0.07f;
        hint.transform.rotation = Quaternion.LookRotation(hint.transform.position - c.position, c.up);

        // in view?  (HoloLens 2 view: about +-21 deg horizontal, +-14 deg vertical)
        Vector3 dir = Target - c.position;
        float x = Vector3.Dot(dir, c.right), y = Vector3.Dot(dir, c.up), z = Vector3.Dot(dir, c.forward);
        bool inView = z > 0.1f && Mathf.Abs(Mathf.Atan2(x, z)) < 17f * Mathf.Deg2Rad && Mathf.Abs(Mathf.Atan2(y, z)) < 11f * Mathf.Deg2Rad;
        SetShown(true, !inView);
        if (inView) return;

        Vector2 d = new Vector2(x, y);
        if (z < 0f && d.sqrMagnitude < 1e-4f) d = Vector2.right; // straight behind
        d.Normalize();
        string label = z < 0f ? "missing (behind)" : "missing";
        arrow.text = Mathf.Abs(d.x) >= Mathf.Abs(d.y)
            ? (d.x > 0 ? label + "  >>" : "<<  " + label)
            : (d.y > 0 ? "^\n" + label : label + "\nv");
        Vector3 pos = c.position + c.forward * 0.9f + c.right * d.x * 0.22f + c.up * d.y * 0.13f;
        arrow.transform.position = pos;
        arrow.transform.rotation = Quaternion.LookRotation(pos - c.position, c.up);
    }
}
