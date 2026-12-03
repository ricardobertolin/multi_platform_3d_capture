using System.Collections;
using UnityEngine;

/// <summary>
/// One target of the archery game. Local +Z faces the archer. Kinds:
///   Wall     - round target hanging on a real wall (found with the spatial mesh)
///   Standing - round target standing on a real table / shelf / floor
///   Floating - round target floating in the air (where the room was not scanned)
///   Moving   - floating target sliding left and right (double points)
///   Balloon  - floats up slowly, pops on hit (5 points)
/// </summary>
public class ArcheryTarget : MonoBehaviour
{
    public enum Kind { Wall, Standing, Floating, Moving, Balloon }

    public const int Layer = 9;            // only targets live here (arrows raycast targets + spatial mesh)
    public const float Radius = 0.2f;      // round targets: 40 cm
    const float BossDepth = 0.06f;         // straw boss behind the face

    public Kind kind;
    public bool dead;
    public float lifetime;                 // 0 = until hit
    float born;
    Vector3 origin, slideAxis;
    float phase, slideAmp = 0.6f;
    Renderer[] rends;

    public int Multiplier => kind == Kind.Moving ? 2 : 1;
    public float Age => Time.time - born;

    static readonly Color[] RingColors =
    {
        new Color(0.95f, 0.95f, 0.92f),  // 2
        new Color(0.22f, 0.22f, 0.26f),  // 4 (not black: black is invisible on HoloLens)
        new Color(0.20f, 0.55f, 0.95f),  // 6
        new Color(0.92f, 0.20f, 0.18f),  // 8
        new Color(1.00f, 0.82f, 0.15f),  // 10
    };

    /// <param name="face">direction the target faces (toward the archer)</param>
    public static ArcheryTarget Create(Transform parent, Kind kind, Vector3 pos, Vector3 face, Material lit, float lifetime)
    {
        var go = new GameObject("Target " + kind);
        go.layer = Layer;
        go.transform.SetParent(parent, true);
        if (kind != Kind.Wall) { face.y = 0; if (face.sqrMagnitude < 1e-4f) face = Vector3.forward; }
        go.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(face.normalized, Vector3.up));
        var t = go.AddComponent<ArcheryTarget>();
        t.kind = kind;
        t.lifetime = lifetime;
        t.born = Time.time;
        t.phase = Random.value * 6.28f;
        if (kind == Kind.Balloon) t.BuildBalloon(lit); else t.BuildRound(lit);
        t.origin = go.transform.position;
        t.slideAxis = Vector3.Cross(Vector3.up, go.transform.forward).normalized;
        t.rends = go.GetComponentsInChildren<Renderer>();
        go.transform.localScale = Vector3.one * 0.01f;
        return t;
    }

    void BuildRound(Material lit)
    {
        if (kind == Kind.Standing) transform.position += Vector3.up * (Radius + 0.1f); // the face stands on a post
        // straw boss
        Part(PrimitiveType.Cylinder, new Vector3(0, 0, -BossDepth / 2), Quaternion.Euler(90, 0, 0),
             new Vector3(Radius * 2.1f, BossDepth / 2, Radius * 2.1f), new Color(0.78f, 0.66f, 0.38f), lit);
        for (int i = 0; i < 5; i++)
        {
            float d = Radius * 2 * (1 - i * 0.2f);
            Part(PrimitiveType.Cylinder, new Vector3(0, 0, 0.001f + 0.0012f * i), Quaternion.Euler(90, 0, 0),
                 new Vector3(d, 0.001f, d), RingColors[i], lit);
        }
        if (kind == Kind.Standing)
        {
            float h = Radius + 0.1f;
            Part(PrimitiveType.Cube, new Vector3(0, -h / 2 - 0.02f, -BossDepth - 0.01f), Quaternion.identity,
                 new Vector3(0.03f, h, 0.03f), new Color(0.45f, 0.30f, 0.18f), lit);
            Part(PrimitiveType.Cube, new Vector3(0, -h + 0.005f, -BossDepth), Quaternion.identity,
                 new Vector3(0.22f, 0.01f, 0.16f), new Color(0.45f, 0.30f, 0.18f), lit);
        }
        if (kind == Kind.Moving) // arrows on the sides show it moves
            for (int s = -1; s <= 1; s += 2)
                Part(PrimitiveType.Cube, new Vector3(s * (Radius + 0.06f), 0, -0.03f), Quaternion.Euler(0, 0, 45),
                     new Vector3(0.04f, 0.04f, 0.01f), new Color(0.3f, 1f, 0.6f), lit);
        var box = gameObject.AddComponent<BoxCollider>();
        box.center = new Vector3(0, 0, -BossDepth / 2);
        box.size = new Vector3(Radius * 2.1f, Radius * 2.1f, BossDepth + 0.01f);
    }

    void BuildBalloon(Material lit)
    {
        Color c = Color.HSVToRGB(Random.value, 0.75f, 1f);
        var ball = Part(PrimitiveType.Sphere, Vector3.zero, Quaternion.identity, new Vector3(0.2f, 0.25f, 0.2f), c, lit);
        Part(PrimitiveType.Cube, new Vector3(0, -0.13f, 0), Quaternion.Euler(0, 45, 0), new Vector3(0.02f, 0.02f, 0.02f), c * 0.8f, lit);
        var line = new GameObject("string").AddComponent<LineRenderer>();
        line.transform.SetParent(transform, false);
        line.useWorldSpace = false;
        line.positionCount = 4;
        line.SetPositions(new[] { new Vector3(0, -0.135f, 0), new Vector3(0.02f, -0.25f, 0), new Vector3(-0.015f, -0.38f, 0), new Vector3(0.01f, -0.5f, 0) });
        line.widthMultiplier = 0.002f;
        line.sharedMaterial = lit;
        line.material.color = new Color(0.9f, 0.9f, 0.9f);
        var col = gameObject.AddComponent<SphereCollider>();
        col.radius = 0.13f;
    }

    GameObject Part(PrimitiveType type, Vector3 pos, Quaternion rot, Vector3 scale, Color color, Material lit)
    {
        var p = GameObject.CreatePrimitive(type);
        Destroy(p.GetComponent<Collider>());
        p.layer = Layer;
        p.transform.SetParent(transform, false);
        p.transform.localPosition = pos;
        p.transform.localRotation = rot;
        p.transform.localScale = scale;
        var r = p.GetComponent<Renderer>();
        r.sharedMaterial = lit;
        r.material.color = color;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return p;
    }

    void Update()
    {
        if (dead) return;
        float age = Age;
        // pop-in
        transform.localScale = Vector3.one * Mathf.Min(1f, 0.01f + age / 0.3f);
        if (kind == Kind.Moving)
            transform.position = origin + slideAxis * Mathf.Sin(phase + age * 1.6f) * slideAmp;
        else if (kind == Kind.Balloon)
            transform.position = origin + Vector3.up * Mathf.Min(0.9f, age * 0.05f)
                               + slideAxis * Mathf.Sin(phase + age * 1.1f) * 0.06f;
        // about to vanish: blink
        if (lifetime > 0)
        {
            float left = lifetime - age;
            bool on = left > 2f || Mathf.Repeat(left, 0.3f) > 0.12f;
            foreach (var r in rends) if (r != null) r.enabled = on;
        }
    }

    public bool Expired => lifetime > 0 && Age > lifetime;

    /// <summary>Points for an arrow tip at this world point, or -1 if it passes beside the round face.</summary>
    public int Score(Vector3 worldPoint)
    {
        if (kind == Kind.Balloon) return 5;
        Vector3 l = transform.InverseTransformPoint(worldPoint);
        float r = new Vector2(l.x, l.y).magnitude / Radius;
        if (r > 1.03f) return -1;
        int ring = r < 0.2f ? 10 : r < 0.4f ? 8 : r < 0.6f ? 6 : r < 0.8f ? 4 : 2;
        return ring * Multiplier;
    }

    /// <summary>Hit: balloons pop at once, round targets flash and shrink away (with the arrow in them).</summary>
    public void Kill(bool hit)
    {
        if (dead) return;
        dead = true;
        foreach (var c in GetComponents<Collider>()) c.enabled = false;
        if (kind == Kind.Balloon && hit) { Destroy(gameObject); return; }
        StartCoroutine(Vanish(hit ? 0.7f : 0f));
    }

    IEnumerator Vanish(float wait)
    {
        foreach (var r in rends) if (r != null) r.enabled = true;
        yield return new WaitForSeconds(wait);
        Vector3 s0 = transform.localScale;
        for (float t = 0; t < 0.25f; t += Time.deltaTime)
        {
            transform.localScale = s0 * (1 - t / 0.25f);
            yield return null;
        }
        Destroy(gameObject);
    }
}
