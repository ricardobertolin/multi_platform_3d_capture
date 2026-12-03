using UnityEngine;

/// <summary>
/// Small status light in the upper-right corner of the view for the PC server (DebugPanel.ServerStatus):
///   orange blinking = checking / connecting, green = server ok, red slow blink = server unreachable.
/// Head-locked but smoothed, tiny and with a "PC" tag so it is noticed without getting in the way.
/// Same file in every app that uses the PC server.
/// </summary>
public class ServerLight : MonoBehaviour
{
    public Material material;           // unlit
    public float distance = 1.0f;
    public Vector2 offset = new Vector2(0.21f, 0.14f); // right, up (m at 1 m) - inside the HoloLens 2 view

    Renderer dot;
    Material mat;
    TextMesh tag;
    float okSince = -1;

    static readonly Color Green = new Color(0.2f, 1f, 0.35f), Orange = new Color(1f, 0.6f, 0.1f), Red = new Color(1f, 0.2f, 0.15f);

    void Start()
    {
        var d = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(d.GetComponent<Collider>());
        d.name = "dot";
        d.transform.SetParent(transform, false);
        d.transform.localScale = Vector3.one * 0.008f;
        dot = d.GetComponent<Renderer>();
        dot.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (material != null) dot.sharedMaterial = material;
        mat = dot.material;

        var t = new GameObject("tag");
        t.transform.SetParent(transform, false);
        t.transform.localPosition = new Vector3(-0.008f, 0, 0);
        tag = t.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        tag.font = font;
        t.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        tag.fontSize = 48;
        tag.characterSize = 0.0016f;
        tag.anchor = TextAnchor.MiddleRight;
        tag.color = new Color(0.75f, 0.8f, 0.85f);
        tag.text = "PC";
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        if (cam == null || mat == null) return;
        var head = cam.transform;
        Vector3 want = head.position + head.forward * distance + head.right * offset.x + head.up * offset.y;
        transform.position = Vector3.Lerp(transform.position, want, 1 - Mathf.Exp(-14f * Time.deltaTime));
        transform.rotation = Quaternion.LookRotation(transform.position - head.position, head.up);

        string s = DebugPanel.ServerStatus ?? "";
        Color c; float alpha = 1f;
        if (s.StartsWith("ok"))
        {
            if (okSince < 0) okSince = Time.time;
            c = Green;
            // just connected: a short bright pulse, then a calm dimmer green
            alpha = Time.time - okSince < 1.5f ? 0.6f + 0.4f * Mathf.Abs(Mathf.Sin(Time.time * 8f)) : 0.75f;
            tag.text = "PC";
        }
        else if (s.StartsWith("UNREACHABLE"))
        {
            okSince = -1;
            c = Red;
            alpha = Mathf.Repeat(Time.time, 1.6f) < 1.1f ? 1f : 0.15f;
            tag.text = "PC offline";
        }
        else
        {
            okSince = -1;
            c = Orange;
            alpha = Mathf.Repeat(Time.time, 0.5f) < 0.3f ? 1f : 0.2f;
            tag.text = "PC...";
        }
        mat.color = new Color(c.r * alpha, c.g * alpha, c.b * alpha, 1f); // dimmer = darker (black is transparent on HoloLens)
    }
}
