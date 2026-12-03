using System.Collections;
using UnityEngine;

/// <summary>
/// One spawned shape. Created by <see cref="ShapeManager"/>.
/// - id + floating label ("sphere 2"),
/// - physics body so shapes collide instead of passing through each other,
/// - outline (cyan = you are looking at it, yellow = selected),
/// - executes the actions produced by voice keywords, the hand menu and the LLM assistant.
/// </summary>
public class ShapeObject : MonoBehaviour
{
    public enum Action { Up, Down, Left, Right, Closer, Farther, Bigger, Smaller, Rotate, Reset, Color }
    public enum Highlight { None, Selected, Gazed }

    public string Id { get; private set; }
    public ShapeManager.Shape Shape { get; private set; }
    public bool Spinning { get; set; }
    public Vector3 InitialScale { get; private set; }
    public Color BaseColor { get; private set; }

    Renderer rend;
    Rigidbody body;
    TextMesh label;
    GameObject outline;
    Renderer outlineRenderer;
    Material gazeMat, selectedMat;
    Highlight highlight = Highlight.None;
    bool selected;

    const float SpinDegreesPerSecond = 60f;
    const float ContactGap = 0.003f; // stop 3 mm before touching another shape

    public Color CurrentColor => rend != null ? rend.material.color : Color.white;
    public Rigidbody Body => body;

    public void Init(string id, ShapeManager.Shape shape, Color color, Vector3 initialScale, Color baseColor,
                     Material outlineGaze, Material outlineSelected)
    {
        Id = id;
        Shape = shape;
        name = id;
        rend = GetComponent<Renderer>();
        BaseColor = baseColor;
        InitialScale = initialScale;
        if (rend != null) rend.material.color = color;
        gazeMat = outlineGaze;
        selectedMat = outlineSelected;

        // Physics: no gravity, heavy damping -> shapes float, push each other and settle quickly.
        body = gameObject.AddComponent<Rigidbody>();
        body.useGravity = false;
        body.drag = 8f;
        body.angularDrag = 8f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        body.maxDepenetrationVelocity = 0.3f;

        CreateLabel();
        CreateOutline();
    }

    // ---------------- label ----------------

    void CreateLabel()
    {
        var go = new GameObject(Id + "_label");
        label = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.font = font;
        go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        label.fontSize = 48;
        label.characterSize = 0.0025f;
        label.anchor = TextAnchor.LowerCenter;
        label.alignment = TextAlignment.Center;
        RefreshLabel();
    }

    public void SetLabelVisible(bool visible)
    {
        if (label != null) label.gameObject.SetActive(visible);
    }

    public void SetSelected(bool value)
    {
        selected = value;
        RefreshLabel();
    }

    void RefreshLabel()
    {
        if (label == null) return;
        label.text = Id.Replace('_', ' ') + (Spinning ? " (spin)" : "");
        label.color = selected ? new Color(1f, 0.85f, 0.2f) : new Color(1f, 1f, 1f, 0.75f);
        label.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;
    }

    // ---------------- outline (inverted hull: slightly bigger copy showing only back faces) ----------------

    void CreateOutline()
    {
        var mf = GetComponent<MeshFilter>();
        if (mf == null || gazeMat == null) return;
        outline = new GameObject("outline");
        outline.transform.SetParent(transform, false);
        outline.transform.localScale = Vector3.one * 1.12f;
        outline.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
        outlineRenderer = outline.AddComponent<MeshRenderer>();
        outlineRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        outline.SetActive(false);
    }

    public void SetHighlight(Highlight h)
    {
        if (h == highlight || outline == null) return;
        highlight = h;
        outline.SetActive(h != Highlight.None);
        if (h != Highlight.None) outlineRenderer.sharedMaterial = h == Highlight.Gazed ? gazeMat : selectedMat;
    }

    // ---------------- per frame ----------------

    void Update()
    {
        if (Spinning) transform.Rotate(Vector3.up, SpinDegreesPerSecond * Time.deltaTime, Space.World);
    }

    void LateUpdate()
    {
        if (label == null || !label.gameObject.activeSelf) return;
        var cam = Camera.main;
        float top = rend != null ? rend.bounds.max.y : transform.position.y;
        label.transform.position = new Vector3(transform.position.x, top + 0.02f, transform.position.z);
        if (cam != null)
            label.transform.rotation = Quaternion.LookRotation(label.transform.position - cam.transform.position, Vector3.up);
    }

    void OnDestroy()
    {
        if (label != null) Destroy(label.gameObject);
    }

    /// <summary>Size of the bounding box in centimeters (largest side).</summary>
    public float SizeCm => rend != null ? Mathf.Max(rend.bounds.size.x, rend.bounds.size.y, rend.bounds.size.z) * 100f : 0f;

    // ---------------- actions ----------------

    /// <summary>
    /// Execute one action. amount = number of steps (move 10 cm, scale 25%, rotate 45 deg).
    /// color = specific color for Action.Color (null = random). Directions are relative to the user's view.
    /// Moves stop when they would hit another shape.
    /// </summary>
    public void Apply(Action action, float amount, Color? color, float moveStep, float scaleStep, float rotateStep)
    {
        var cam = Camera.main != null ? Camera.main.transform : null;
        Vector3 fwd = Vector3.forward, right = Vector3.right;
        if (cam != null)
        {
            fwd = Vector3.ProjectOnPlane(cam.forward, Vector3.up).normalized;
            right = Vector3.ProjectOnPlane(cam.right, Vector3.up).normalized;
        }

        switch (action)
        {
            case Action.Up:      Move(Vector3.up, moveStep * amount); break;
            case Action.Down:    Move(Vector3.down, moveStep * amount); break;
            case Action.Left:    Move(-right, moveStep * amount); break;
            case Action.Right:   Move(right, moveStep * amount); break;
            case Action.Closer:  Move(-fwd, moveStep * amount); break;
            case Action.Farther: Move(fwd, moveStep * amount); break;
            case Action.Bigger:  transform.localScale *= Mathf.Pow(scaleStep, amount); break;
            case Action.Smaller: transform.localScale /= Mathf.Pow(scaleStep, amount); break;
            case Action.Rotate:  transform.Rotate(Vector3.up, rotateStep * amount, Space.World); break;
            case Action.Color:
                if (rend != null) rend.material.color = color ?? Random.ColorHSV(0f, 1f, 0.6f, 1f, 0.8f, 1f);
                break;
            case Action.Reset:
                transform.localScale = InitialScale;
                if (rend != null) rend.material.color = BaseColor;
                Spinning = false;
                if (cam != null)
                {
                    transform.position = cam.position + fwd * 0.45f + Vector3.down * 0.10f;
                    transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
                }
                break;
        }
        if (body != null) { body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
        RefreshLabel();
        if (action != Action.Color) StartCoroutine(Flash());
    }

    /// <summary>Move along a direction, stopping just before another shape (physics sweep).</summary>
    void Move(Vector3 dir, float distance)
    {
        if (distance < 0) { dir = -dir; distance = -distance; }
        if (body != null && body.SweepTest(dir, out RaycastHit hit, distance, QueryTriggerInteraction.Ignore))
        {
            float allowed = Mathf.Max(0f, hit.distance - ContactGap);
            transform.position += dir * allowed;
            DebugPanel.SetAction($"{Id}: blocked by {hit.collider.name}");
            var other = hit.collider.GetComponentInParent<ShapeObject>();
            SpawnFeedback.Impact(hit.point, CurrentColor, other != null ? other.CurrentColor : Color.white, 0.5f);
            return;
        }
        transform.position += dir * distance;
    }

    // ---------------- impacts ----------------

    const float MinImpactSpeed = 0.06f;   // m/s: ignore gentle touches / resting contacts
    const float FullImpactSpeed = 0.8f;   // m/s: maximum particles and volume
    float lastImpact;

    void OnCollisionEnter(Collision c)
    {
        var other = c.collider.GetComponentInParent<ShapeObject>();
        if (other == null) return;
        // Both shapes get this callback: only the one with the lower instance id plays the effect.
        if (other.GetInstanceID() < GetInstanceID()) return;
        float speed = c.relativeVelocity.magnitude;
        if (speed < MinImpactSpeed || Time.time - lastImpact < 0.15f) return;
        lastImpact = Time.time;
        Vector3 point = c.contactCount > 0 ? c.GetContact(0).point : (transform.position + other.transform.position) / 2f;
        SpawnFeedback.Impact(point, CurrentColor, other.CurrentColor, Mathf.InverseLerp(MinImpactSpeed, FullImpactSpeed, speed));
    }

    public void SetSpinning(bool spin)
    {
        Spinning = spin;
        RefreshLabel();
    }

    // Brief white flash so the user sees which object reacted.
    public IEnumerator Flash()
    {
        if (rend == null) yield break;
        var c = rend.material.color;
        rend.material.color = Color.white;
        yield return new WaitForSeconds(0.12f);
        if (rend != null && rend.material.color == Color.white) rend.material.color = c;
    }
}
