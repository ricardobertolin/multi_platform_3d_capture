using System.Collections.Generic;
using System.Linq;
using Microsoft.MixedReality.Toolkit;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;

/// <summary>
/// Real walls / floor / ceiling of the room from HoloLens 2 Scene Understanding (OpenXR plane detection, Mixed Reality
/// OpenXR plugin): flat rectangles classified as Wall, Floor, Ceiling, Table. Much cleaner than the raw spatial mesh:
///  - FloorY / CeilingY,
///  - ray against the walls (distance from you to each wall),
///  - room size (extent between opposite walls),
///  - nearest wall to a piece (snap a piece to the wall when you let it go near it),
///  - optional outlines of the detected planes ("show walls").
/// Scene Understanding updates every few seconds; walk around and look at the walls so they are found.
/// </summary>
public class RoomPlanes : MonoBehaviour
{
    public static RoomPlanes Instance { get; private set; }

    public enum Kind { Other, Wall, Floor, Ceiling, Table }

    public class Plane
    {
        public TrackableId id;
        public Kind kind;
        public Vector3 center;   // world
        public Vector3 normal;   // world; walls: horizontal, pointing INTO the room
        public Vector3 axisU;    // in-plane axis of size.x (walls: horizontal)
        public Vector3 axisV;    // in-plane axis of size.y (walls: up)
        public Vector2 size;
        public float Area => size.x * size.y;
    }

    public Material lineMaterial;
    public float minWallArea = 0.6f;   // m2 (ignore small vertical patches)

    public bool Available { get; private set; }
    public IEnumerable<Plane> Walls => planes.Values.Where(p => p.kind == Kind.Wall && p.Area >= minWallArea);
    public int WallCount => Walls.Count();
    public bool HasFloor => floorY.HasValue;
    public float FloorY => floorY ?? 0f;
    public bool HasCeiling => ceilingY.HasValue;
    public float CeilingY => ceilingY ?? 0f;

    readonly Dictionary<TrackableId, Plane> planes = new Dictionary<TrackableId, Plane>();
    readonly Dictionary<TrackableId, LineRenderer> outlines = new Dictionary<TrackableId, LineRenderer>();
    XRPlaneSubsystem subsystem;
    float? floorY, ceilingY;
    float nextPoll, nextStartTry;
    bool showOutlines;
    int lastLoggedWalls = -1;

    void Awake() => Instance = this;

    void Update()
    {
        if (subsystem == null)
        {
            if (Time.time < nextStartTry) return;
            nextStartTry = Time.time + 2f;
            TryStart();
            return;
        }
        if (Time.time < nextPoll) return;
        nextPoll = Time.time + 0.5f;
        Poll();
    }

    void TryStart()
    {
        var loader = XRGeneralSettings.Instance != null && XRGeneralSettings.Instance.Manager != null
            ? XRGeneralSettings.Instance.Manager.activeLoader : null;
        if (loader == null) return;
        subsystem = loader.GetLoadedSubsystem<XRPlaneSubsystem>();
        if (subsystem == null) { Debug.LogWarning("[CubeVoice] Scene Understanding: no plane subsystem"); nextStartTry = float.MaxValue; return; }
        try
        {
            subsystem.requestedPlaneDetectionMode = PlaneDetectionMode.Horizontal | PlaneDetectionMode.Vertical;
            if (!subsystem.running) subsystem.Start();
            Available = true;
            Debug.Log("[CubeVoice] Scene Understanding plane detection started");
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[CubeVoice] Scene Understanding failed: " + e.Message);
            subsystem = null;
            nextStartTry = float.MaxValue;
        }
    }

    void Poll()
    {
        TrackableChanges<BoundedPlane> changes;
        try { changes = subsystem.GetChanges(Allocator.Temp); }
        catch (System.Exception e) { Debug.LogWarning("[CubeVoice] plane changes: " + e.Message); return; }
        using (changes)
        {
            foreach (var p in changes.added) Store(p);
            foreach (var p in changes.updated) Store(p);
            foreach (var id in changes.removed)
            {
                planes.Remove(id);
                if (outlines.TryGetValue(id, out var lr)) { if (lr != null) Destroy(lr.gameObject); outlines.Remove(id); }
            }
        }
        UpdateHeights();
        int walls = WallCount;
        if (walls != lastLoggedWalls)
        {
            lastLoggedWalls = walls;
            Debug.Log($"[CubeVoice] Scene Understanding: {walls} walls, floor {(HasFloor ? FloorY.ToString("0.00") : "-")}, ceiling {(HasCeiling ? CeilingY.ToString("0.00") : "-")}");
        }
        if (showOutlines) RefreshOutlines();
    }

    void Store(BoundedPlane bp)
    {
        Kind kind;
        switch (bp.classification)
        {
            case PlaneClassification.Wall: kind = Kind.Wall; break;
            case PlaneClassification.Floor: kind = Kind.Floor; break;
            case PlaneClassification.Ceiling: kind = Kind.Ceiling; break;
            case PlaneClassification.Table: kind = Kind.Table; break;
            default: kind = Kind.Other; break;
        }
        if (kind == Kind.Other) return;

        // session space -> world (MRTK playspace)
        var ps = MixedRealityPlayspace.Transform;
        Vector3 center = ps != null ? ps.TransformPoint(bp.center) : bp.center;
        Quaternion rot = ps != null ? ps.rotation * bp.pose.rotation : bp.pose.rotation;
        Vector3 up = rot * Vector3.up, fwd = rot * Vector3.forward, right = rot * Vector3.right;

        // Which local axis is the plane normal? Walls: the most horizontal of up/forward; floor/ceiling: the most vertical.
        bool vertical = kind == Kind.Wall;
        bool normalIsUp = vertical ? Mathf.Abs(up.y) < Mathf.Abs(fwd.y) : Mathf.Abs(up.y) > Mathf.Abs(fwd.y);
        Vector3 n = normalIsUp ? up : fwd;
        Vector3 other = normalIsUp ? fwd : up;

        var plane = new Plane { id = bp.trackableId, kind = kind, center = center, size = bp.size, axisU = right, axisV = other };
        if (vertical)
        {
            n.y = 0; n = n.sqrMagnitude < 1e-6f ? Vector3.forward : n.normalized;
            // point into the room: towards the user (the user is inside the room)
            var head = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
            Vector3 toHead = head - center; toHead.y = 0;
            if (Vector3.Dot(n, toHead) < 0) n = -n;
            // size.x must be the horizontal extent
            if (Mathf.Abs(right.y) > Mathf.Abs(other.y)) { plane.size = new Vector2(bp.size.y, bp.size.x); plane.axisU = other; plane.axisV = right; }
        }
        plane.normal = n;
        planes[bp.trackableId] = plane;
    }

    void UpdateHeights()
    {
        var cam = Camera.main;
        float headY = cam != null ? cam.transform.position.y : 0f;
        // floor: biggest floor plane 0.8-2.3 m below the eyes; ceiling: biggest above
        var floor = planes.Values.Where(p => p.kind == Kind.Floor && headY - p.center.y > 0.8f && headY - p.center.y < 2.3f)
                              .OrderByDescending(p => p.Area).FirstOrDefault();
        floorY = floor != null ? floor.center.y : (float?)null;
        var ceil = planes.Values.Where(p => p.kind == Kind.Ceiling && p.center.y > headY + 0.1f)
                             .OrderByDescending(p => p.Area).FirstOrDefault();
        ceilingY = ceil != null ? ceil.center.y : (float?)null;
    }

    // ---------------- queries ----------------

    /// <summary>Horizontal ray from a point against the wall rectangles. Returns the distance (m) or -1.</summary>
    public float RaycastWall(Vector3 origin, Vector3 dir, out Plane wall, float max = 10f)
    {
        wall = null;
        dir.y = 0;
        if (dir.sqrMagnitude < 1e-6f) return -1f;
        dir.Normalize();
        float best = max;
        foreach (var w in Walls)
        {
            float denom = Vector3.Dot(dir, w.normal);
            if (Mathf.Abs(denom) < 0.15f) continue;                       // parallel to the wall
            float t = Vector3.Dot(w.center - origin, w.normal) / denom;
            if (t <= 0.05f || t >= best) continue;
            Vector3 hit = origin + dir * t - w.center;
            // inside the rectangle horizontally (+30 cm tolerance: Scene Understanding walls are a bit short at corners)
            if (Mathf.Abs(Vector3.Dot(hit, w.axisU)) > w.size.x / 2f + 0.3f) continue;
            best = t; wall = w;
        }
        return wall != null ? best : -1f;
    }

    /// <summary>Signed distance from a point to the wall plane (+ = inside the room).</summary>
    public static float DistanceToWall(Plane w, Vector3 p) => Vector3.Dot(p - w.center, w.normal);

    /// <summary>
    /// Room size from the walls: extent between opposite walls along the two main horizontal axes (meters).
    /// Missing axis = -1. Also returns the main axis (normal of the biggest wall).
    /// </summary>
    public Vector2 RoomSize(out Vector3 axisA)
    {
        var walls = Walls.ToList();
        axisA = Vector3.forward;
        if (walls.Count == 0) return new Vector2(-1, -1);
        axisA = walls.OrderByDescending(w => w.Area).First().normal;
        Vector3 axisB = Vector3.Cross(Vector3.up, axisA);
        float Extent(Vector3 axis)
        {
            var along = walls.Where(w => Mathf.Abs(Vector3.Dot(w.normal, axis)) > 0.85f).ToList();
            var pos = along.Where(w => Vector3.Dot(w.normal, axis) > 0).Select(w => Vector3.Dot(w.center, axis)).ToList();
            var neg = along.Where(w => Vector3.Dot(w.normal, axis) < 0).Select(w => Vector3.Dot(w.center, axis)).ToList();
            if (pos.Count == 0 || neg.Count == 0) return -1f;
            // normals point to the user: walls with normal +axis are on the - side. Nearest wall on each side = this room.
            return neg.Min() - pos.Max();
        }
        return new Vector2(Extent(axisA), Extent(axisB));
    }

    /// <summary>Human text: "room 3.40 x 4.10 m, ceiling 2.60 m (4 walls)".</summary>
    public string Describe()
    {
        if (!Available) return "Scene Understanding not available";
        var s = RoomSize(out _);
        string W(float v) => v > 0 ? v.ToString("0.00") : "?";
        string txt = WallCount == 0 ? "no walls found yet - look around at the walls"
                   : $"room {W(s.x)} x {W(s.y)} m ({WallCount} walls)";
        if (HasFloor && HasCeiling) txt += $", ceiling {CeilingY - FloorY:0.00} m";
        return txt;
    }

    // ---------------- outlines ("show walls") ----------------

    public bool OutlinesVisible => showOutlines;

    public void SetOutlinesVisible(bool v)
    {
        showOutlines = v;
        foreach (var lr in outlines.Values) if (lr != null) lr.gameObject.SetActive(v);
        if (v) RefreshOutlines();
    }

    void RefreshOutlines()
    {
        foreach (var p in planes.Values)
        {
            if (!outlines.TryGetValue(p.id, out var lr) || lr == null)
            {
                var go = new GameObject("plane " + p.kind);
                go.transform.SetParent(transform, false);
                lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.loop = true;
                lr.positionCount = 4;
                lr.widthMultiplier = 0.012f;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                if (lineMaterial != null) lr.material = new Material(lineMaterial);
                outlines[p.id] = lr;
            }
            Color c = p.kind == Kind.Wall ? new Color(0.2f, 0.9f, 1f) : p.kind == Kind.Floor ? new Color(0.3f, 1f, 0.4f)
                    : p.kind == Kind.Ceiling ? new Color(0.8f, 0.5f, 1f) : new Color(1f, 0.7f, 0.2f);
            if (p.kind == Kind.Wall && p.Area < minWallArea) c *= 0.4f;
            lr.material.color = c;
            Vector3 u = p.axisU * (p.size.x / 2f), v = p.axisV * (p.size.y / 2f), o = p.center + p.normal * 0.01f;
            lr.SetPosition(0, o - u - v); lr.SetPosition(1, o + u - v); lr.SetPosition(2, o + u + v); lr.SetPosition(3, o - u + v);
            lr.gameObject.SetActive(true);
        }
    }

    void OnDestroy()
    {
        if (subsystem != null && subsystem.running) subsystem.Stop();
    }
}
