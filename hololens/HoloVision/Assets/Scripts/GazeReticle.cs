using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.SpatialAwareness;
using UnityEngine;

/// <summary>
/// Where the user is looking in the REAL world.
/// Uses eye tracking when available (head direction otherwise) and raycasts against the
/// HoloLens spatial mesh, so <see cref="Point"/> lies on the real surface/object being looked at.
/// Shows a thin cyan ring there. The ring is also what marks the object in the photo sent to
/// Claude: during capture it is pinned to the chosen point and drawn bigger and brighter.
/// </summary>
public class GazeReticle : MonoBehaviour
{
    public static GazeReticle Instance { get; private set; }

    public Material ringMaterial;
    [Tooltip("Distance used when the gaze does not hit the spatial mesh (m).")]
    public float fallbackDistance = 1.5f;
    [Tooltip("Ring radius as a fraction of the distance (0.02 = about 1.1 degrees).")]
    public float angularSize = 0.02f;

    public Vector3 Point { get; private set; }
    public float Distance { get; private set; }
    public bool OnSurface { get; private set; }
    public bool UsingEyes { get; private set; }
    /// <summary>The HoloVision label under the gaze, if any.</summary>
    public VisionLabel GazedLabel { get; private set; }

    const int SpatialLayer = 31; // MRTK "Spatial Awareness" layer
    const int Segments = 48;

    LineRenderer ring;
    bool visible = true;
    bool pinned;
    Vector3 pinnedPoint;
    bool captureStyle;

    void Awake() => Instance = this;

    void Start()
    {
        ring = gameObject.AddComponent<LineRenderer>();
        ring.loop = true;
        ring.useWorldSpace = false;
        ring.positionCount = Segments;
        for (int i = 0; i < Segments; i++)
        {
            float a = i * Mathf.PI * 2f / Segments;
            ring.SetPosition(i, new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f));
        }
        ring.widthMultiplier = 0.004f;
        ring.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (ringMaterial != null) ring.sharedMaterial = ringMaterial;
        ring.startColor = ring.endColor = new Color(0.2f, 0.9f, 1f, 0.8f);
    }

    // ---------------- room mesh + hand visualization ----------------

    bool meshVisible = true, handsVisible = true, captureClean;
    float nextDisplayCheck;

    /// <summary>Show / hide the room's spatial mesh wireframe ("show mesh" / "hide mesh").</summary>
    public void SetMeshVisible(bool v) { meshVisible = v; nextDisplayCheck = 0f; }

    /// <summary>Show / hide the tracked hand mesh and joints ("show hands" / "hide hands").</summary>
    public void SetHandsVisible(bool v) { handsVisible = v; nextDisplayCheck = 0f; }

    /// <summary>While taking a photo: hide room and hand meshes so only the real world + ring are captured.</summary>
    public void SetCaptureClean(bool clean) { captureClean = clean; nextDisplayCheck = 0f; ApplyDisplay(); }

    /// <summary>Apply the desired room-mesh / hand display (checked twice a second, immediately on change).</summary>
    void ApplyDisplay()
    {
        if (Time.time < nextDisplayCheck) return;
        nextDisplayCheck = Time.time + 0.5f;

        // The profile registers several mesh observers (only the OpenXR one is active on HoloLens 2
        // with OpenXR), so apply the setting to all of them.
        var wantMesh = meshVisible && !captureClean ? SpatialAwarenessMeshDisplayOptions.Visible : SpatialAwarenessMeshDisplayOptions.None;
        if (CoreServices.SpatialAwarenessSystem is IMixedRealityDataProviderAccess access)
            foreach (var observer in access.GetDataProviders<IMixedRealitySpatialAwarenessMeshObserver>())
                if (observer.DisplayOption != wantMesh) observer.DisplayOption = wantMesh;

        if (handSkeleton == null) handSkeleton = FindObjectOfType<HandSkeleton>();
        if (handSkeleton != null) handSkeleton.Visible = handsVisible && !captureClean;
    }

    HandSkeleton handSkeleton;
    public bool MeshVisible => meshVisible;
    public bool HandsVisible => handsVisible;

    void Update()
    {
        ApplyDisplay();
        var cam = Camera.main;
        if (cam == null) return;

        Vector3 origin, dir;
        var eyes = CoreServices.InputSystem?.EyeGazeProvider;
        UsingEyes = eyes != null && eyes.IsEyeTrackingEnabledAndValid;
        if (UsingEyes) { origin = eyes.GazeOrigin; dir = eyes.GazeDirection.normalized; }
        else { origin = cam.transform.position; dir = cam.transform.forward; }

        // First label hit (for "wrong" / "remove label") and first spatial-mesh hit (the real world).
        GazedLabel = null;
        OnSurface = false;
        float surfaceDist = fallbackDistance;
        var hits = Physics.RaycastAll(origin, dir, 10f, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var h in hits)
        {
            var label = h.collider.GetComponentInParent<VisionLabel>();
            if (label != null) { if (GazedLabel == null) GazedLabel = label; continue; }
            if (h.collider.gameObject.layer == SpatialLayer && !OnSurface)
            {
                OnSurface = true;
                surfaceDist = h.distance;
            }
        }
        Vector3 target = origin + dir * surfaceDist;
        // Smooth the eye jitter a little.
        Point = Distance <= 0f ? target : Vector3.Lerp(Point, target, Mathf.Clamp01(Time.deltaTime * 18f));
        Distance = Vector3.Distance(cam.transform.position, Point);

        if (ring == null) return;
        Vector3 p = pinned ? pinnedPoint : Point;
        float d = Vector3.Distance(cam.transform.position, p);
        ring.enabled = visible || captureStyle;
        // Slightly in front of the surface, facing the user.
        transform.position = p - (p - cam.transform.position).normalized * 0.01f;
        transform.rotation = Quaternion.LookRotation(p - cam.transform.position, cam.transform.up);
        float radius = d * angularSize * (captureStyle ? 1.6f : 1f);
        transform.localScale = Vector3.one * radius;
        var c = captureStyle ? new Color(0.3f, 1f, 1f, 1f) : new Color(0.2f, 0.9f, 1f, OnSurface ? 0.8f : 0.35f);
        ring.startColor = ring.endColor = c;
        // LineRenderer width is in world units (not scaled by the transform): keep it proportional to the ring.
        ring.widthMultiplier = radius * (captureStyle ? 0.22f : 0.12f);
    }

    /// <summary>Freeze the ring on a point and draw it bold (used while taking the photo).</summary>
    public void Pin(Vector3 point, bool capture)
    {
        pinned = true;
        pinnedPoint = point;
        captureStyle = capture;
    }

    public void Unpin()
    {
        pinned = false;
        captureStyle = false;
    }

    public void SetVisible(bool v) => visible = v;
    public bool Visible => visible;
}
