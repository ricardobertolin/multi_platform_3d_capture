using System;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.Utilities;
using Microsoft.MixedReality.Toolkit.UI;
using UnityEngine;

/// <summary>
/// Wrist menu that does NOT pop up by accident:
///  1. turn one hand open, palm facing you -> only a small round MENU button appears on the forearm, a few cm
///     below the wrist (below the Windows Start button that HoloLens shows on the wrist, so they don't clash);
///  2. open it by touching it with the other index finger, OR by looking at it for ~1 s (a ring fills up).
/// The menu then stays where it opened (world-locked, beside the hand), so you can lower your hands and press
/// the buttons; it closes with its Close button, by opening the wrist button again, after 30 s unused or when you
/// walk away. Voice: "options" opens it in front of you. Buttons change with the open game (PlayRoom.SetItems).
/// </summary>
public class HandMenu : MonoBehaviour
{
    public static HandMenu Instance { get; private set; }

    [Tooltip("MRTK PressableButtonHoloLens2 prefab.")]
    public GameObject buttonPrefab;
    public Material material;            // flat (unlit) material for the wrist button
    public float spacing = 0.034f;
    public int columns = 4;
    public float gazeLoadTime = 1.0f;    // seconds looking at the wrist button to open the menu

    const float PalmFacingAngle = 45f;   // palm normal vs. view direction
    const float FlatAngle = 45f;
    const float GazeAngle = 8f;          // head direction vs. the wrist button (Windows' button is ~6 cm away)
    const float BelowWrist = 0.065f;     // distance from the wrist joint along the forearm
    const float TouchRadius = 0.028f;

    GameObject content;
    List<(string label, Action onClick)> pending;
    bool suppressed;
    bool open;
    float openedAt, lastUse;

    Transform wristButton;
    LineRenderer ring;
    Renderer disc;
    float progress;
    float buttonShownAt = -10, palmSeenAt = -10;
    Handedness buttonHand = Handedness.None;
    bool touchLatch;                     // the finger must leave the button before it can toggle again

    /// <summary>The MENU button just appeared (palm turned up) / the menu opened / closed.</summary>
    public event Action ButtonShown, Opened, Closed;

    static readonly Color DiscColor = new Color(0.35f, 0.25f, 0.75f), DiscHot = new Color(0.55f, 0.45f, 1f);

    /// <summary>Hide the wrist button and block opening (e.g. while drawing the bow).</summary>
    public bool Suppressed
    {
        get => suppressed;
        set { suppressed = value; if (suppressed) HideButton(); }
    }

    public bool IsOpen => open;

    void Awake()
    {
        Instance = this;
        content = new GameObject("MenuContent");
        content.transform.SetParent(transform, false);
        content.SetActive(false);
    }

    void Start()
    {
        BuildWristButton(); // here, not in Awake: fields set right after AddComponent are ready
        if (pending != null) Build(pending);
    }

    // ---------------- items ----------------

    public void SetItems(List<(string label, Action onClick)> items)
    {
        pending = new List<(string, Action)>(items) { ("Close", Close) };
        if (buttonPrefab == null) { Debug.LogWarning("[CubeVoice] Hand menu: missing button prefab"); return; }
        Build(pending);
    }

    void Build(List<(string label, Action onClick)> items)
    {
        foreach (Transform c in content.transform) Destroy(c.gameObject);
        int rows = (items.Count + columns - 1) / columns;
        for (int i = 0; i < items.Count; i++)
        {
            int row = i / columns, col = i % columns;
            var b = Instantiate(buttonPrefab, content.transform);
            b.name = "Button " + items[i].label;
            b.transform.localPosition = new Vector3((col - (columns - 1) / 2f) * spacing, ((rows - 1) / 2f - row) * spacing, 0f);
            b.transform.localRotation = Quaternion.identity;
            var cfg = b.GetComponent<ButtonConfigHelper>();
            if (cfg != null)
            {
                cfg.MainLabelText = items[i].label;
                cfg.SeeItSayItLabelEnabled = false;
                cfg.IconStyle = ButtonIconStyle.None;
                var action = items[i].onClick;
                cfg.OnClick.AddListener(() => { lastUse = Time.time; action(); });
            }
        }
    }

    float Width => Mathf.Min(columns, pending != null ? pending.Count : columns) * spacing;

    // ---------------- open / close ----------------

    /// <summary>Open the menu world-locked at a point, facing you.</summary>
    public void OpenAt(Vector3 position)
    {
        var head = Camera.main.transform;
        content.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - head.position, Vector3.up));
        content.SetActive(true);
        open = true;
        openedAt = lastUse = Time.time;
        Opened?.Invoke();
        progress = 0;
        Sfx.Play(Sfx.Kind.Select, position, 0.5f);
    }

    /// <summary>Voice "options": menu in front of you.</summary>
    public void OpenInFront()
    {
        var head = Camera.main.transform;
        OpenAt(head.position + head.forward * 0.45f - head.up * 0.05f);
    }

    public void Close()
    {
        if (!open) return;
        open = false;
        content.SetActive(false);
        Closed?.Invoke();
    }

    void OpenBesideHand(Handedness hand, Vector3 palm)
    {
        var head = Camera.main.transform;
        // left hand -> menu to its right (between your hands), right hand -> to its left
        float side = hand == Handedness.Left ? 1f : -1f;
        Vector3 p = palm + head.right * side * (Width / 2 + 0.05f) + head.up * 0.03f;
        // keep it at a comfortable distance from the eyes
        Vector3 d = p - head.position;
        float dist = Mathf.Clamp(d.magnitude, 0.32f, 0.55f);
        OpenAt(head.position + d.normalized * dist);
    }

    // ---------------- wrist button ----------------

    void BuildWristButton()
    {
        var root = new GameObject("WristButton");
        root.transform.SetParent(transform, false);
        wristButton = root.transform;

        var d = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Destroy(d.GetComponent<Collider>());
        d.transform.SetParent(wristButton, false);
        d.transform.localRotation = Quaternion.Euler(90, 0, 0);
        d.transform.localScale = new Vector3(0.032f, 0.002f, 0.032f);
        disc = d.GetComponent<Renderer>();
        if (material != null) disc.sharedMaterial = material;
        disc.material.color = DiscColor;

        var label = new GameObject("label");
        label.transform.SetParent(wristButton, false);
        label.transform.localPosition = new Vector3(0, 0, -0.003f);
        var tm = label.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        tm.font = font;
        label.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        tm.fontSize = 48;
        tm.characterSize = 0.0016f;
        tm.anchor = TextAnchor.MiddleCenter;
        tm.alignment = TextAlignment.Center;
        tm.color = Color.white;
        tm.text = "<b>MENU</b>";

        var r = new GameObject("ring");
        r.transform.SetParent(wristButton, false);
        ring = r.AddComponent<LineRenderer>();
        ring.useWorldSpace = false;
        ring.widthMultiplier = 0.003f;
        ring.sharedMaterial = material != null ? material : disc.sharedMaterial; // lines have no default material
        ring.material.color = new Color(1f, 0.85f, 0.2f);
        ring.positionCount = 0;
        wristButton.gameObject.SetActive(false);
    }

    void HideButton()
    {
        if (wristButton != null && wristButton.gameObject.activeSelf) wristButton.gameObject.SetActive(false);
        buttonHand = Handedness.None;
        progress = 0;
    }

    void SetRing(float p)
    {
        const int Max = 41;
        int n = Mathf.Clamp(Mathf.CeilToInt(p * (Max - 1)) + 1, 0, Max);
        if (p <= 0.001f) n = 0;
        ring.positionCount = n;
        for (int i = 0; i < n; i++)
        {
            float a = Mathf.PI / 2 - i / (float)(Max - 1) * Mathf.PI * 2; // clockwise from the top
            ring.SetPosition(i, new Vector3(Mathf.Cos(a) * 0.021f, Mathf.Sin(a) * 0.021f, -0.002f));
        }
    }

    /// <summary>Palm open and facing the eyes (same test as MRTK's flat-hand palm-up, stricter angles).</summary>
    static bool PalmUp(Handedness h, Transform head, out MixedRealityPose palm, out MixedRealityPose wrist)
    {
        wrist = default;
        if (!HandJointUtils.TryGetJointPose(TrackedHandJoint.Palm, h, out palm)) return false;
        if (!HandJointUtils.TryGetJointPose(TrackedHandJoint.Wrist, h, out wrist)) return false;
        if (Vector3.Angle(palm.Up, head.forward) > PalmFacingAngle) return false;
        if (!HandJointUtils.TryGetJointPose(TrackedHandJoint.IndexTip, h, out var index) ||
            !HandJointUtils.TryGetJointPose(TrackedHandJoint.RingTip, h, out var ringTip)) return false;
        var n = Vector3.Cross(index.Position - palm.Position, ringTip.Position - index.Position).normalized;
        n *= h == Handedness.Right ? 1f : -1f;
        if (Vector3.Angle(palm.Up, n) > FlatAngle) return false;
        // fingers open (not a fist holding something)
        return Vector3.Distance(index.Position, palm.Position) > 0.06f;
    }

    void Update()
    {
        var cam = Camera.main;
        if (cam == null) return;
        var head = cam.transform;

        if (open)
        {
            bool idle = Time.time - lastUse > 30f;
            bool away = Vector3.Distance(head.position, content.transform.position) > 1.3f;
            if (idle || away) Close();
        }

        if (suppressed || wristButton == null) return;

        // which hand shows its palm? keep the current one if it still does
        Handedness hand = Handedness.None;
        MixedRealityPose palm = default, wrist = default;
        foreach (var h in buttonHand == Handedness.Right ? new[] { Handedness.Right, Handedness.Left } : new[] { Handedness.Left, Handedness.Right })
            if (PalmUp(h, head, out palm, out wrist)) { hand = h; break; }

        if (hand == Handedness.None)
        {
            if (Time.time - palmSeenAt > 0.25f) HideButton(); // short grace: tracking flickers
            return;
        }
        palmSeenAt = Time.time;
        if (hand != buttonHand) { buttonHand = hand; buttonShownAt = Time.time; progress = 0; touchLatch = false; ButtonShown?.Invoke(); }
        if (!wristButton.gameObject.activeSelf) wristButton.gameObject.SetActive(true);

        // on the inner forearm, below the wrist (Windows puts its Start button on the wrist), lifted off the skin
        Vector3 towardArm = (wrist.Position - palm.Position).normalized;
        Vector3 pos = wrist.Position + towardArm * BelowWrist - palm.Up * 0.02f;
        wristButton.position = pos;
        wristButton.rotation = Quaternion.LookRotation(pos - head.position, head.up);

        // 1) touch with the other index finger
        var other = hand == Handedness.Left ? Handedness.Right : Handedness.Left;
        bool touching = HandJointUtils.TryGetJointPose(TrackedHandJoint.IndexTip, other, out var tip)
                        && Vector3.Distance(tip.Position, pos) < TouchRadius;
        if (!touching) touchLatch = false;
        bool trigger = false;
        if (touching && !touchLatch && Time.time - buttonShownAt > 0.25f) { trigger = true; touchLatch = true; }

        // 2) look at it: the ring fills
        bool looking = Vector3.Angle(head.forward, pos - head.position) < GazeAngle;
        if (looking && !open) progress += Time.deltaTime / gazeLoadTime;
        else progress = Mathf.Max(0, progress - Time.deltaTime * 2f);
        if (progress >= 1f) trigger = true;
        SetRing(open ? 0 : progress);
        disc.material.color = looking || touching ? DiscHot : DiscColor;

        if (trigger)
        {
            progress = 0;
            if (open) Close(); else OpenBesideHand(hand, palm.Position);
        }
    }
}
