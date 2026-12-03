using System.Collections;
using UnityEngine;

/// <summary>
/// Feedback when a shape is created or duplicated, so you notice it even when it appears
/// somewhere you are not looking:
///   - the shape "pops" in (grows from small with a slight overshoot),
///   - a burst of particles in the shape's color,
///   - a short chime played as SPATIAL sound from the shape's position (you hear where it is),
///   - if the shape is outside your view, an arrow at the edge of your view points to it for a few seconds.
/// </summary>
public class SpawnFeedback : MonoBehaviour
{
    public static SpawnFeedback Instance { get; private set; }

    [Tooltip("Particle material (Unity Default-ParticleSystem is assigned by the setup menu).")]
    public Material particleMaterial;
    [Range(0f, 1f)] public float volume = 0.7f;
    [Tooltip("Seconds the off-screen arrow stays visible.")] public float pointerSeconds = 4f;

    AudioClip chime;
    TextMesh pointer;
    Transform pointerTarget;
    string pointerLabel;
    float pointerUntil;

    void Awake()
    {
        Instance = this;
        chime = MakeChime();

        var go = new GameObject("OffscreenPointer");
        pointer = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        pointer.font = font;
        go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        pointer.fontSize = 64;
        pointer.characterSize = 0.004f;
        pointer.anchor = TextAnchor.MiddleCenter;
        pointer.color = new Color(1f, 0.85f, 0.2f);
        pointer.fontStyle = FontStyle.Bold;
        go.SetActive(false);
    }

    /// <summary>Play all creation effects for a new shape.</summary>
    public static void Play(ShapeObject obj, Color color)
    {
        if (Instance == null || obj == null) return;
        Instance.StartCoroutine(PopIn(obj.transform));
        Instance.Burst(obj.transform.position, color);
        Instance.Sound(obj.transform.position);
        Instance.PointTo(obj.transform, obj.Id.Replace('_', ' '));
    }

    // ---------------- pop-in animation ----------------

    // Multiplicative, so scale changes made meanwhile (e.g. "add a sphere and make it bigger") are kept.
    static IEnumerator PopIn(Transform t)
    {
        const float duration = 0.3f;
        float prev = 0.05f;
        t.localScale *= prev;
        for (float e = 0f; e < duration && t != null; e += Time.deltaTime)
        {
            float x = e / duration;
            // ease-out-back: overshoots ~10% then settles at 1
            float k = Mathf.Max(0.05f, 1f + 2.7f * Mathf.Pow(x - 1f, 3f) + 1.7f * Mathf.Pow(x - 1f, 2f));
            t.localScale *= k / prev;
            prev = k;
            yield return null;
        }
        if (t != null) t.localScale /= prev;
    }

    // ---------------- particles ----------------

    void Burst(Vector3 position, Color color)
    {
        var go = new GameObject("SpawnParticles");
        go.transform.position = position;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 0.5f;
        main.loop = false;
        main.playOnAwake = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.4f, 0.8f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.15f, 0.45f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.008f, 0.02f);
        main.startColor = new ParticleSystem.MinMaxGradient(color, Color.white);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 80;

        var emission = ps.emission;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 50) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.04f;

        var fade = ps.colorOverLifetime;
        fade.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        fade.color = g;

        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0f));

        var r = go.GetComponent<ParticleSystemRenderer>();
        if (particleMaterial != null) r.sharedMaterial = particleMaterial;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        ps.Play();
        Destroy(go, 1.5f);
    }

    // ---------------- spatial sound ----------------

    void Sound(Vector3 position)
    {
        if (chime == null) return;
        var go = new GameObject("SpawnSound");
        go.transform.position = position;
        var src = go.AddComponent<AudioSource>();
        src.clip = chime;
        src.volume = volume;
        src.spatialBlend = 1f;          // 3D: panned/attenuated from the shape's position
        src.spatialize = true;          // use the HoloLens spatializer if one is configured
        src.rolloffMode = AudioRolloffMode.Logarithmic;
        src.minDistance = 0.5f;
        src.maxDistance = 10f;
        src.dopplerLevel = 0f;
        src.Play();
        Destroy(go, chime.length + 0.2f);
    }

    /// <summary>Short two-note "bling" generated in code (no audio file needed).</summary>
    static AudioClip MakeChime()
    {
        const int rate = 44100;
        const float length = 0.35f;
        int n = (int)(rate * length);
        var data = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            float note = t < 0.08f ? 880f : 1318.5f;            // A5 then E6
            float start = t < 0.08f ? 0f : 0.08f;
            float env = Mathf.Exp(-(t - start) * 14f) * Mathf.Min(1f, (t - start) * 400f);
            data[i] = 0.45f * env * (Mathf.Sin(2f * Mathf.PI * note * t) + 0.3f * Mathf.Sin(4f * Mathf.PI * note * t));
        }
        var clip = AudioClip.Create("chime", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    // ---------------- impacts between shapes ----------------

    AudioClip knock;
    float lastImpactTime;

    /// <summary>
    /// Small spark burst + spatial "knock" at a contact point. strength 0..1 (from impact speed)
    /// scales the number of particles and the volume. Rate limited so resting contacts don't spam.
    /// </summary>
    public static void Impact(Vector3 point, Color a, Color b, float strength)
    {
        if (Instance == null) return;
        if (Time.time - Instance.lastImpactTime < 0.05f) return;
        Instance.lastImpactTime = Time.time;
        strength = Mathf.Clamp01(strength);
        Instance.ImpactParticles(point, a, b, strength);
        Instance.ImpactSound(point, strength);
    }

    void ImpactParticles(Vector3 point, Color a, Color b, float strength)
    {
        var go = new GameObject("ImpactParticles");
        go.transform.position = point;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.duration = 0.3f;
        main.loop = false;
        main.playOnAwake = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.2f, 0.45f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.08f, 0.15f + 0.35f * strength);
        main.startSize = new ParticleSystem.MinMaxCurve(0.004f, 0.011f);
        main.startColor = new ParticleSystem.MinMaxGradient(Color.Lerp(a, Color.white, 0.4f), Color.Lerp(b, Color.white, 0.4f));
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 40;

        var emission = ps.emission;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)Mathf.RoundToInt(8 + 24 * strength)) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.01f;

        var fade = ps.colorOverLifetime;
        fade.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        fade.color = g;

        var r = go.GetComponent<ParticleSystemRenderer>();
        if (particleMaterial != null) r.sharedMaterial = particleMaterial;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        ps.Play();
        Destroy(go, 1f);
    }

    void ImpactSound(Vector3 point, float strength)
    {
        if (knock == null) knock = MakeKnock();
        var go = new GameObject("ImpactSound");
        go.transform.position = point;
        var src = go.AddComponent<AudioSource>();
        src.clip = knock;
        src.volume = volume * Mathf.Lerp(0.25f, 1f, strength);
        src.pitch = Random.Range(0.85f, 1.2f);   // a bit of variety between hits
        src.spatialBlend = 1f;
        src.spatialize = true;
        src.rolloffMode = AudioRolloffMode.Logarithmic;
        src.minDistance = 0.5f;
        src.maxDistance = 10f;
        src.dopplerLevel = 0f;
        src.Play();
        Destroy(go, knock.length / src.pitch + 0.2f);
    }

    /// <summary>Short wooden "knock": low thump + filtered noise click, generated in code.</summary>
    static AudioClip MakeKnock()
    {
        const int rate = 44100;
        const float length = 0.18f;
        int n = (int)(rate * length);
        var data = new float[n];
        var rng = new System.Random(7);
        float noise = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            noise = noise * 0.6f + (float)(rng.NextDouble() * 2 - 1) * 0.4f;   // soft low-passed noise
            float thump = Mathf.Sin(2f * Mathf.PI * (180f - 300f * t) * t) * Mathf.Exp(-t * 30f);
            float click = noise * Mathf.Exp(-t * 90f);
            float tone = Mathf.Sin(2f * Mathf.PI * 620f * t) * Mathf.Exp(-t * 45f) * 0.35f;
            data[i] = 0.6f * (thump + click + tone) * Mathf.Min(1f, t * 2000f);
        }
        var clip = AudioClip.Create("knock", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    // ---------------- off-screen arrow ----------------

    void PointTo(Transform target, string label)
    {
        pointerTarget = target;
        pointerLabel = label;
        pointerUntil = Time.time + pointerSeconds;
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        bool show = cam != null && pointerTarget != null && Time.time < pointerUntil;
        if (show)
        {
            var c = cam.transform;
            Vector3 dir = pointerTarget.position - c.position;
            float x = Vector3.Dot(dir, c.right), y = Vector3.Dot(dir, c.up), z = Vector3.Dot(dir, c.forward);
            // HoloLens 2 view is roughly +-21 deg horizontally and +-14 deg vertically.
            bool inView = z > 0.1f && Mathf.Abs(Mathf.Atan2(x, z)) < 17f * Mathf.Deg2Rad
                                   && Mathf.Abs(Mathf.Atan2(y, z)) < 11f * Mathf.Deg2Rad;
            if (inView) { pointerUntil = 0f; show = false; }   // found it: stop pointing
            else
            {
                Vector2 d = new Vector2(x, y);
                if (z < 0f && d.sqrMagnitude < 1e-4f) d = Vector2.right; // straight behind
                d.Normalize();
                string arrow = Mathf.Abs(d.x) >= Mathf.Abs(d.y) ? (d.x > 0 ? "{0}  >>" : "<<  {0}") : (d.y > 0 ? "^\n{0}" : "{0}\nv");
                pointer.text = string.Format(arrow, pointerLabel + (z < 0f ? " (behind)" : ""));
                Vector3 pos = c.position + c.forward * 0.9f + (c.right * d.x * 0.22f + c.up * d.y * 0.13f);
                pointer.transform.position = pos;
                pointer.transform.rotation = Quaternion.LookRotation(pos - c.position, c.up);
            }
        }
        if (pointer.gameObject.activeSelf != show) pointer.gameObject.SetActive(show);
    }
}
