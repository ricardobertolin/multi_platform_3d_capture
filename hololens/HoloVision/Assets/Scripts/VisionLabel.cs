using System;
using System.Text;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using UnityEngine;

/// <summary>
/// Label anchored to a real-world point:
///   - a dot on the object and a thin line up to a panel that always faces the user,
///   - while listening/thinking a square "scanner" pulses around the point,
///   - when the result arrives, the square shrinks onto the OBJECT'S BOUNDARY (box found by Claude,
///     projected back into 3D) and a scan line sweeps over it,
///   - the panel shows a cropped picture of the object, its name and description,
///   - grab the panel (near or with the hand ray) to MOVE the whole label; press its X to remove it.
/// Panel / frame colors: cyan = listening, yellow = thinking, white = result, red = wrong / error,
///   blue = corrected by you, green = confirmed by you.
/// Look at a label and say "wrong" / "correct" / "remove label" to act on it.
/// </summary>
public class VisionLabel : MonoBehaviour
{
    public enum State { Listening, Thinking, Result, Wrong, Corrected, Confirmed, Error }

    /// <summary>Id of this result on the PC server (needed to correct / confirm it).</summary>
    public string ServerId { get; set; }
    /// <summary>Photo + camera pose this label was made from (to place the box after a correction).</summary>
    public PhotoCapturer.CaptureInfo Capture { get; set; }
    public string Title { get; private set; } = "";
    public string Description { get; private set; } = "";
    public State CurrentState { get; private set; }
    /// <summary>Last text spoken for this label ("repeat" says it again).</summary>
    public string SpokenText { get; set; }
    public string SpokenLanguage { get; set; }
    /// <summary>World position of the point on the object (moves with the label when you drag it).</summary>
    public Vector3 Anchor => transform.position + anchorOffset;

    // Everything is stored relative to this object's position, so dragging the label moves it all.
    Vector3 anchorOffset;
    Vector3[] boxOffsets;      // TL, TR, BR, BL
    Vector3[] fromOffsets;
    float boxStart = -1f;

    Transform panel;
    TextMesh text;
    PanelPlate plate;
    LineRenderer line, frame, sweep;
    Transform dot;
    BoxCollider box;
    MeshRenderer textRenderer;
    GameObject thumb, closeButton;
    bool visible = true;
    bool highlighted;
    Color frameColor = new Color(1f, 0.85f, 0.2f);

    const int WrapChars = 34;

    public static VisionLabel Create(Vector3 point, Material lineMaterial, Material plateMaterial)
    {
        var root = new GameObject("VisionLabel");
        var label = root.AddComponent<VisionLabel>();
        label.Build(point, lineMaterial, plateMaterial);
        return label;
    }

    void Build(Vector3 point, Material lineMaterial, Material plateMaterial)
    {
        transform.position = point;
        anchorOffset = Vector3.zero;

        var d = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(d.GetComponent<Collider>());
        d.transform.SetParent(transform, false);
        if (lineMaterial != null) d.GetComponent<Renderer>().sharedMaterial = lineMaterial;
        dot = d.transform;

        var p = new GameObject("Panel");
        p.transform.SetParent(transform, false);
        panel = p.transform;
        text = p.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.font = font;
        textRenderer = p.GetComponent<MeshRenderer>();
        textRenderer.sharedMaterial = font.material;
        text.fontSize = 48;
        text.characterSize = 0.006f;
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Center;
        text.richText = true;
        text.color = Color.white;
        plate = p.AddComponent<PanelPlate>();
        plate.plateMaterial = plateMaterial;
        plate.padding = 0.012f;
        box = p.AddComponent<BoxCollider>();

        // Grab the panel to move the whole label (only position; rotation/scale are reset each frame).
        p.AddComponent<NearInteractionGrabbable>();
        var manip = p.AddComponent<ObjectManipulator>();
        manip.HostTransform = transform;
        manip.TwoHandedManipulationType = Microsoft.MixedReality.Toolkit.Utilities.TransformFlags.Move;
        manip.ReleaseBehavior = 0;

        line = MakeLine("Line", lineMaterial, 2, false);
        frame = MakeLine("Frame", lineMaterial, 4, true);
        sweep = MakeLine("Sweep", lineMaterial, 2, false);
        sweep.enabled = false;
    }

    LineRenderer MakeLine(string name, Material mat, int points, bool loop)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = true;
        lr.positionCount = points;
        lr.loop = loop;
        lr.widthMultiplier = 0.002f;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (mat != null) lr.sharedMaterial = mat;
        return lr;
    }

    /// <summary>Small "X" button on the panel that calls <paramref name="onClose"/>.</summary>
    public void AddCloseButton(GameObject buttonPrefab, Action onClose)
    {
        if (buttonPrefab == null) return;
        closeButton = Instantiate(buttonPrefab, panel);
        closeButton.name = "Close";
        closeButton.transform.localScale = Vector3.one * 0.7f;
        var cfg = closeButton.GetComponent<ButtonConfigHelper>();
        if (cfg != null)
        {
            cfg.MainLabelText = "X";
            cfg.SeeItSayItLabelEnabled = false;
            cfg.IconStyle = ButtonIconStyle.None;
            cfg.OnClick.AddListener(() => onClose());
        }
    }

    // ---------------- content ----------------

    public void SetState(State state, string title, string body = "")
    {
        CurrentState = state;
        if (state == State.Result || state == State.Corrected || state == State.Confirmed)
        {
            Title = title;
            Description = body;
        }
        string icon, color;
        switch (state)
        {
            case State.Listening: icon = "(listening) "; color = "#33E5FF"; break;
            case State.Thinking: icon = "... "; color = "#FFD633"; break;
            case State.Wrong: icon = "X "; color = "#FF6666"; break;
            case State.Corrected: icon = "* "; color = "#88AAFF"; break;
            case State.Confirmed: icon = "OK "; color = "#66FF88"; break;
            case State.Error: icon = "! "; color = "#FF6666"; break;
            default: icon = ""; color = "#FFFFFF"; break;
        }
        var sb = new StringBuilder();
        sb.Append($"<color={color}><b>{icon}{title}</b></color>");
        if (!string.IsNullOrEmpty(body)) Wrap(sb, body);
        text.text = sb.ToString();
        ApplyColors();
    }

    /// <summary>Selected label: brighter golden plate, yellow frame and slightly bigger panel.</summary>
    public void SetHighlighted(bool on)
    {
        if (highlighted == on) return;
        highlighted = on;
        ApplyColors();
    }

    public bool Highlighted => highlighted;

    void ApplyColors()
    {
        var plateColor = PlateColor(CurrentState);
        plate.SetColor(highlighted ? Color.Lerp(plateColor, new Color(0.38f, 0.30f, 0.04f), 0.65f) : plateColor);
        frameColor = highlighted ? new Color(1f, 0.85f, 0.15f) : FrameColor(CurrentState);
    }

    static Color PlateColor(State s)
    {
        switch (s)
        {
            case State.Listening: return new Color(0.00f, 0.22f, 0.28f);
            case State.Thinking: return new Color(0.28f, 0.22f, 0.00f);
            case State.Wrong: return new Color(0.32f, 0.03f, 0.03f);
            case State.Error: return new Color(0.32f, 0.03f, 0.03f);
            case State.Corrected: return new Color(0.06f, 0.10f, 0.32f);
            case State.Confirmed: return new Color(0.03f, 0.25f, 0.08f);
            default: return new Color(0.06f, 0.07f, 0.12f);
        }
    }

    static Color FrameColor(State s)
    {
        switch (s)
        {
            case State.Listening: return new Color(0.2f, 0.9f, 1f);
            case State.Thinking: return new Color(1f, 0.85f, 0.2f);
            case State.Wrong: case State.Error: return new Color(1f, 0.35f, 0.35f);
            case State.Corrected: return new Color(0.55f, 0.65f, 1f);
            case State.Confirmed: return new Color(0.4f, 1f, 0.5f);
            default: return new Color(0.3f, 0.95f, 1f);
        }
    }

    static void Wrap(StringBuilder sb, string body)
    {
        foreach (var paragraph in body.Split('\n'))
        {
            string l = paragraph.Trim();
            while (l.Length > WrapChars)
            {
                int cut = l.LastIndexOf(' ', WrapChars);
                if (cut <= 0) cut = WrapChars;
                sb.Append('\n').Append(l.Substring(0, cut));
                l = l.Substring(cut).TrimStart();
            }
            if (l.Length > 0) sb.Append('\n').Append(l);
        }
    }

    /// <summary>Outline the object: corners TL, TR, BR, BL in world space (animated).</summary>
    public void SetBox(Vector3[] corners)
    {
        fromOffsets = new Vector3[4];
        for (int i = 0; i < 4; i++) fromOffsets[i] = frame.GetPosition(i) - transform.position;
        boxOffsets = new Vector3[4];
        for (int i = 0; i < 4; i++) boxOffsets[i] = corners[i] - transform.position;
        boxStart = Time.time;
        // Move the anchor halfway to the box center so the label sits on the object.
        Vector3 c = (corners[0] + corners[1] + corners[2] + corners[3]) / 4f;
        anchorOffset = Vector3.Lerp(Anchor, c, 0.5f) - transform.position;
    }

    /// <summary>Show a picture of the object above the text.</summary>
    public void SetThumbnail(Texture2D tex, Material material)
    {
        if (tex == null || material == null) return;
        if (thumb != null) Destroy(thumb);
        thumb = GameObject.CreatePrimitive(PrimitiveType.Quad);
        thumb.name = "Thumbnail";
        Destroy(thumb.GetComponent<Collider>());
        thumb.transform.SetParent(panel, false);
        var r = thumb.GetComponent<MeshRenderer>();
        r.material = new Material(material) { mainTexture = tex };
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        float h = 0.13f, w = h * tex.width / Mathf.Max(1f, tex.height);
        thumb.transform.localScale = new Vector3(Mathf.Min(w, 0.3f), h, 1f);
        r.enabled = visible;
        plate.Refresh();
    }

    public void SetVisible(bool v)
    {
        visible = v;
        foreach (var r in GetComponentsInChildren<Renderer>(true)) r.enabled = v;
    }

    // ---------------- per frame ----------------

    void LateUpdate()
    {
        // Dragging may rotate/scale the root: keep it neutral (everything is position-relative).
        transform.rotation = Quaternion.identity;
        transform.localScale = Vector3.one;

        var cam = Camera.main;
        if (cam == null) return;
        Vector3 anchor = Anchor;
        Vector3 toCam = cam.transform.position - anchor;
        float dist = toCam.magnitude;
        float s = Mathf.Clamp(dist, 0.3f, 4f);
        dot.position = anchor;
        dot.localScale = Vector3.one * 0.008f * s;
        panel.localScale = Vector3.one * s * 0.6f * (highlighted ? 1.12f : 1f);

        // Panel above the object's box (or above the point).
        float top = boxOffsets != null ? transform.position.y + Mathf.Max(boxOffsets[0].y, boxOffsets[1].y) : anchor.y;
        Vector3 basePos = new Vector3(anchor.x, Mathf.Max(anchor.y, top), anchor.z);
        panel.position = basePos + Vector3.up * (0.04f * s) + toCam.normalized * 0.02f;
        panel.rotation = Quaternion.LookRotation(panel.position - cam.transform.position, Vector3.up);
        line.SetPosition(0, anchor);
        line.SetPosition(1, panel.position);
        line.widthMultiplier = 0.0015f * s;

        var tb = textRenderer.localBounds;
        if (thumb != null)
            thumb.transform.localPosition = new Vector3(0f, tb.max.y + 0.01f + thumb.transform.localScale.y / 2f, 0f);
        if (closeButton != null)
        {
            float topY = thumb != null ? tb.max.y + 0.01f + thumb.transform.localScale.y : tb.max.y;
            closeButton.transform.localPosition = new Vector3(Mathf.Max(tb.max.x, 0.08f) + 0.02f, topY - 0.01f, -0.005f);
            closeButton.transform.localRotation = Quaternion.identity;
        }

        UpdateFrame(cam.transform, dist, anchor);

        box.center = tb.center;
        box.size = new Vector3(tb.size.x + 0.03f, tb.size.y + 0.03f, 0.01f);
    }

    void UpdateFrame(Transform cam, float dist, Vector3 anchor)
    {
        frame.startColor = frame.endColor = frameColor;
        sweep.startColor = sweep.endColor = new Color(frameColor.r, frameColor.g, frameColor.b, 0.9f);
        frame.widthMultiplier = 0.0025f * Mathf.Clamp(dist, 0.3f, 4f);
        sweep.widthMultiplier = frame.widthMultiplier * 0.8f;
        frame.enabled = visible;

        if (boxOffsets == null)
        {
            // Scanner: pulsing square around the point while we wait for the result.
            Vector3 right = cam.right, up = cam.up;
            float half = dist * (0.045f + 0.02f * Mathf.Sin(Time.time * 6f));
            Vector3 c = anchor - (anchor - cam.position).normalized * 0.01f;
            frame.SetPosition(0, c - right * half + up * half);
            frame.SetPosition(1, c + right * half + up * half);
            frame.SetPosition(2, c + right * half - up * half);
            frame.SetPosition(3, c - right * half - up * half);
            sweep.enabled = false;
            return;
        }

        // Shrink from the scanner square onto the object's box, then sweep a line over it twice.
        Vector3 o = transform.position;
        float t = Time.time - boxStart;
        float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 0.5f));
        for (int i = 0; i < 4; i++)
            frame.SetPosition(i, o + Vector3.Lerp(fromOffsets != null ? fromOffsets[i] : boxOffsets[i], boxOffsets[i], k));

        float sweepT = (t - 0.5f) / 0.7f;
        bool sweeping = sweepT > 0f && sweepT < 2f && visible;
        sweep.enabled = sweeping;
        if (sweeping)
        {
            float f = Mathf.PingPong(sweepT, 1f);
            sweep.SetPosition(0, o + Vector3.Lerp(boxOffsets[0], boxOffsets[3], f));
            sweep.SetPosition(1, o + Vector3.Lerp(boxOffsets[1], boxOffsets[2], f));
        }
    }
}
