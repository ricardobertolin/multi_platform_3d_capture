using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.MixedReality.Toolkit;
using UnityEngine;

/// <summary>
/// Owns the virtual furniture in the REAL room:
///  - finds the real floor (Scene Understanding floor plane, else raycasts down onto the spatial mesh) and keeps every
///    piece standing on it; real walls come from Scene Understanding (RoomPlanes), else from the spatial mesh,
///  - creates / removes / duplicates furniture, undo, selection (look at a piece = target of commands),
///  - moves relative to your view, rotates around the vertical axis, pushes a piece against the nearest real wall,
///    places a piece next to / in front of another,
///  - measures the distance to the real walls around you and builds the scene JSON for the Claude assistant.
/// </summary>
public class RoomManager : MonoBehaviour
{
    public static RoomManager Instance { get; private set; }

    public Material furnitureMaterial;
    public Material lineMaterial;
    public int maxPieces = 40;

    public float FloorY { get; private set; }
    public IReadOnlyList<Furniture> Pieces => pieces;
    public Furniture Selected => selected;

    const int SpatialLayer = 31;
    const int SpatialMask = 1 << SpatialLayer;

    readonly List<Furniture> pieces = new List<Furniture>();
    readonly Dictionary<FurnitureCatalog.Kind, int> counters = new Dictionary<FurnitureCatalog.Kind, int>();
    readonly List<List<State>> undo = new List<List<State>>();
    Furniture selected, gazed;
    bool floorFound;
    bool labelsVisible = true;
    string floorSource = "";

    void Awake()
    {
        Instance = this;
        FloorY = -1.6f;
    }

    IEnumerator Start()
    {
        while (true)
        {
            UpdateFloor();
            yield return new WaitForSeconds(floorFound ? 3f : 0.5f);
        }
    }

    void Update()
    {
        var target = CoreServices.InputSystem?.GazeProvider?.GazeTarget;
        gazed = target != null ? target.GetComponentInParent<Furniture>() : null;
        foreach (var p in pieces)
            p.SetHighlight(p == gazed ? Furniture.Highlight.Gazed : p == selected ? Furniture.Highlight.Selected : Furniture.Highlight.None);
    }

    // ---------------- real room ----------------

    /// <summary>Floor = what is under your head on the spatial mesh (kept as the lowest stable value).</summary>
    void UpdateFloor()
    {
        var cam = Camera.main;
        if (cam == null) return;
        var planes = RoomPlanes.Instance;
        if (planes != null && planes.HasFloor)
        {
            float y = planes.FloorY;
            if (!floorFound || Mathf.Abs(y - FloorY) > 0.01f)
            {
                if (!floorFound || floorSource != "scene") Debug.Log($"[CubeVoice] Floor from Scene Understanding: {cam.transform.position.y - y:0.00} m below your eyes");
                FloorY = y;
                floorFound = true;
                floorSource = "scene";
                foreach (var p in pieces) SnapToFloor(p);
            }
            return;
        }
        if (Physics.Raycast(cam.transform.position, Vector3.down, out var hit, 3f, SpatialMask) && hit.distance > 0.8f)
        {
            float y = hit.point.y;
            FloorY = floorFound ? Mathf.Lerp(FloorY, y, 0.3f) : y;
            if (!floorFound) Debug.Log($"[CubeVoice] Floor found {hit.distance:0.00} m below your eyes");
            floorFound = true;
            floorSource = "mesh";
        }
        else if (!floorFound) FloorY = cam.transform.position.y - 1.6f;
    }

    public bool FloorFound => floorFound;

    static Vector3 Flat(Vector3 v) { v.y = 0; return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized; }
    static Transform Head => Camera.main.transform;

    /// <summary>Horizontal distance (m) to the real wall in a direction from a point at ~1 m height, or -1.</summary>
    public float WallDistance(Vector3 from, Vector3 dir, float max = 8f)
    {
        var planes = RoomPlanes.Instance;
        if (planes != null && planes.WallCount > 0)
        {
            float d = planes.RaycastWall(from, dir, out _, max);
            if (d > 0) return d;
        }
        Vector3 o = new Vector3(from.x, FloorY + 1.0f, from.z);
        return Physics.Raycast(o, Flat(dir), out var hit, max, SpatialMask) ? hit.distance : -1f;
    }

    // ---------------- create / remove ----------------

    public Furniture Create(FurnitureCatalog.Kind kind, Color? color = null)
    {
        if (pieces.Count >= maxPieces) { DebugPanel.SetAction("too many pieces"); return null; }
        var def = FurnitureCatalog.Defs[kind];
        counters.TryGetValue(kind, out int n);
        counters[kind] = ++n;
        var f = Spawn(new State
        {
            id = $"{def.name.Replace(' ', '_')}_{n}",
            kind = kind,
            position = SpotInFront(def),
            yaw = Quaternion.LookRotation(-Flat(Head.forward)).eulerAngles.y, // front faces you
            color = color ?? def.color,
        });
        Select(f);
        SpawnFeedback.Play(f.transform, f.MainColor, f.Id.Replace('_', ' '), true);
        DebugPanel.SetAction($"added {def.namePt} ({f.SizeText})");
        return f;
    }

    /// <summary>On the floor ~1.5 m in front of you (closer if a wall is in the way).</summary>
    Vector3 SpotInFront(FurnitureCatalog.Def def)
    {
        Vector3 fwd = Flat(Head.forward);
        float dist = 1.5f + def.size.z / 2f;
        float wall = WallDistance(Head.position, fwd);
        if (wall > 0) dist = Mathf.Min(dist, wall - def.size.z / 2f - 0.1f);
        dist = Mathf.Max(dist, 0.6f);
        var p = Head.position + fwd * dist;
        return new Vector3(p.x, FloorY, p.z);
    }

    Furniture Spawn(State s)
    {
        var go = new GameObject(s.id);
        go.transform.SetPositionAndRotation(new Vector3(s.position.x, FloorY, s.position.z), Quaternion.Euler(0, s.yaw, 0));
        var f = go.AddComponent<Furniture>();
        f.Init(s.id, FurnitureCatalog.Defs[s.kind], furnitureMaterial, lineMaterial);
        if (s.color != f.Def.color) f.SetColor(s.color);
        f.SetLabelVisible(labelsVisible);
        pieces.Add(f);
        return f;
    }

    public Furniture Duplicate(Furniture src)
    {
        if (src == null) return null;
        counters.TryGetValue(src.Def.kind, out int n);
        counters[src.Def.kind] = ++n;
        Vector3 right = src.transform.right;
        var f = Spawn(new State
        {
            id = $"{src.Def.name.Replace(' ', '_')}_{n}",
            kind = src.Def.kind,
            position = src.transform.position + right * (src.Def.size.x + 0.1f),
            yaw = src.transform.eulerAngles.y,
            color = src.MainColor,
        });
        Select(f);
        SpawnFeedback.Play(f.transform, f.MainColor, f.Id, true);
        return f;
    }

    public void Remove(Furniture f)
    {
        if (f == null) return;
        pieces.Remove(f);
        if (selected == f) selected = null;
        DebugPanel.SetAction($"removed {f.Def.namePt}");
        Destroy(f.gameObject);
    }

    public void RemoveAll()
    {
        foreach (var p in pieces) Destroy(p.gameObject);
        pieces.Clear();
        selected = null;
        DebugPanel.SetAction("all furniture removed");
    }

    // ---------------- selection ----------------

    public void Select(Furniture f) => selected = f;

    /// <summary>Target of a command: the piece you look at (becomes selected), else the selected one.</summary>
    public Furniture CurrentTarget()
    {
        if (gazed != null) selected = gazed;
        return selected;
    }

    public void SelectNext()
    {
        if (pieces.Count == 0) return;
        int i = selected != null ? pieces.IndexOf(selected) : -1;
        selected = pieces[(i + 1) % pieces.Count];
        DebugPanel.SetAction("selected " + selected.Def.namePt);
    }

    public Furniture Find(string id) => pieces.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public void SetLabelsVisible(bool v)
    {
        labelsVisible = v;
        foreach (var p in pieces) p.SetLabelVisible(v);
    }

    // ---------------- moves ----------------

    public void SnapToFloor(Furniture f)
    {
        if (f == null) return;
        var p = f.transform.position;
        f.transform.SetPositionAndRotation(new Vector3(p.x, FloorY, p.z), Quaternion.Euler(0, f.transform.eulerAngles.y, 0));
    }

    /// <summary>Move relative to your view: dir = left/right/closer/farther, meters.</summary>
    public void Move(Furniture f, string dir, float meters)
    {
        if (f == null) return;
        Vector3 fwd = Flat(Head.forward), right = Vector3.Cross(Vector3.up, fwd);
        Vector3 d = dir == "left" ? -right : dir == "right" ? right : dir == "closer" ? -fwd : fwd;
        f.transform.position += d * meters;
        SnapToFloor(f);
        DebugPanel.SetAction($"{f.Def.namePt}: {dir} {meters * 100:0} cm");
    }

    public void Rotate(Furniture f, float degrees)
    {
        if (f == null) return;
        f.transform.Rotate(Vector3.up, degrees, Space.World);
        SnapToFloor(f);
        DebugPanel.SetAction($"{f.Def.namePt}: rotated {degrees:0} deg");
    }

    /// <summary>Turn the piece so its front faces you.</summary>
    public void FaceUser(Furniture f)
    {
        if (f == null) return;
        Vector3 to = Flat(Head.position - f.transform.position);
        f.transform.rotation = Quaternion.LookRotation(to, Vector3.up);
        DebugPanel.SetAction($"{f.Def.namePt}: facing you");
    }

    /// <summary>
    /// Push the piece against the nearest real wall in a direction and turn its BACK to that wall.
    /// side: "back" = behind the piece (default), or "left"/"right"/"front"/"behind" relative to YOU.
    /// </summary>
    public bool AgainstWall(Furniture f, string side = "back")
    {
        if (f == null) return false;
        Vector3 fwd = Flat(Head.forward), right = Vector3.Cross(Vector3.up, fwd);
        Vector3 dir = side == "left" ? -right : side == "right" ? right : side == "front" ? fwd
                    : side == "behind" ? -fwd : -f.transform.forward;
        var planes = RoomPlanes.Instance;
        if (planes != null && planes.WallCount > 0 && planes.RaycastWall(f.transform.position, dir, out var wall) > 0)
        {
            // exact: back parallel to the real wall plane, 1 cm gap, same position along the wall
            f.transform.rotation = Quaternion.LookRotation(wall.normal, Vector3.up);
            float dist = RoomPlanes.DistanceToWall(wall, f.transform.position);
            f.transform.position -= wall.normal * (dist - (f.Def.size.z / 2f + 0.01f));
            SnapToFloor(f);
            DebugPanel.SetAction($"{f.Def.namePt}: against the wall");
            return true;
        }
        Vector3 origin = new Vector3(f.transform.position.x, FloorY + 1.0f, f.transform.position.z);
        // ignore the piece itself
        var hits = Physics.RaycastAll(origin, Flat(dir), 8f, SpatialMask).OrderBy(h => h.distance).ToArray();
        if (hits.Length == 0) { DebugPanel.SetAction("no wall found in that direction"); return false; }
        var hit = hits[0];
        Vector3 n = Flat(hit.normal);
        if (Vector3.Dot(n, Flat(dir)) > 0) n = -n; // normal must point back into the room
        Vector3 wallPoint = new Vector3(hit.point.x, FloorY, hit.point.z);
        f.transform.rotation = Quaternion.LookRotation(n, Vector3.up);             // back to the wall, front into the room
        f.transform.position = wallPoint + n * (f.Def.size.z / 2f + 0.02f);
        DebugPanel.SetAction($"{f.Def.namePt}: against the wall");
        return true;
    }

    /// <summary>Place a piece next to another: side = left/right/front/behind of the REFERENCE piece (its own frame).</summary>
    public void PlaceNear(Furniture f, Furniture reference, string side, float gap)
    {
        if (f == null || reference == null || f == reference) return;
        var rt = reference.transform;
        Vector3 dir; float extentRef, extentF;
        switch (side)
        {
            case "left": dir = -rt.right; extentRef = reference.Def.size.x / 2f; extentF = f.Def.size.x / 2f; break;
            case "right": dir = rt.right; extentRef = reference.Def.size.x / 2f; extentF = f.Def.size.x / 2f; break;
            case "behind": dir = -rt.forward; extentRef = reference.Def.size.z / 2f; extentF = f.Def.size.z / 2f; break;
            default: dir = rt.forward; extentRef = reference.Def.size.z / 2f; extentF = f.Def.size.z / 2f; break; // front
        }
        f.transform.position = rt.position + dir * (extentRef + extentF + gap);
        // tables/rugs in front keep the reference orientation; seats in front face the reference
        bool faceIt = side == "front" && (f.Def.kind == FurnitureCatalog.Kind.Chair || f.Def.kind == FurnitureCatalog.Kind.Armchair || f.Def.kind == FurnitureCatalog.Kind.Sofa);
        f.transform.rotation = faceIt ? Quaternion.LookRotation(-rt.forward, Vector3.up) : rt.rotation;
        SnapToFloor(f);
        DebugPanel.SetAction($"{f.Def.namePt} {side} of {reference.Def.namePt}");
    }

    /// <summary>
    /// After you let a piece go: back on the floor, and if its back or a side is close to (and almost parallel to) a
    /// real wall, it turns parallel to the wall and touches it.
    /// </summary>
    public void OnReleased(Furniture f)
    {
        SnapToFloor(f);
        var planes = RoomPlanes.Instance;
        if (f == null || planes == null || planes.WallCount == 0 || f.Def.kind == FurnitureCatalog.Kind.Rug) return;
        const float maxGap = 0.25f, minCos = 0.9f; // 25 cm, ~25 deg
        Vector3 pos = f.transform.position;
        RoomPlanes.Plane bestWall = null; Vector3 bestSide = Vector3.zero; float bestHalf = 0, bestGap = float.MaxValue;
        var sides = new[]
        {
            (dir: -f.transform.forward, half: f.Def.size.z / 2f), // back
            (dir: -f.transform.right, half: f.Def.size.x / 2f),   // left side
            (dir: f.transform.right, half: f.Def.size.x / 2f),    // right side
        };
        foreach (var w in planes.Walls)
        {
            Vector3 along = pos - w.center;
            if (Mathf.Abs(Vector3.Dot(along, w.axisU)) > w.size.x / 2f + 0.3f) continue; // not in front of this wall
            float d = RoomPlanes.DistanceToWall(w, pos);
            foreach (var sd in sides)
            {
                if (Vector3.Dot(Flat(sd.dir), -w.normal) < minCos) continue;
                float gap = d - sd.half;
                if (gap < -0.3f || gap > maxGap || gap >= bestGap) continue;
                bestGap = gap; bestWall = w; bestSide = Flat(sd.dir); bestHalf = sd.half;
            }
        }
        if (bestWall == null) return;
        float turn = Vector3.SignedAngle(bestSide, -bestWall.normal, Vector3.up);
        f.transform.Rotate(Vector3.up, turn, Space.World);
        float dist = RoomPlanes.DistanceToWall(bestWall, f.transform.position);
        f.transform.position -= bestWall.normal * (dist - (bestHalf + 0.01f));
        SnapToFloor(f);
        DebugPanel.SetAction($"{f.Def.namePt}: snapped to the wall");
    }

    // ---------------- undo ----------------

    [Serializable] public class State
    {
        public string id;
        public FurnitureCatalog.Kind kind;
        public Vector3 position;
        public float yaw;
        public Color color;
    }

    public void SaveUndo()
    {
        undo.Add(pieces.Select(p => new State
        {
            id = p.Id, kind = p.Def.kind, position = p.transform.position,
            yaw = p.transform.eulerAngles.y, color = p.MainColor,
        }).ToList());
        if (undo.Count > 25) undo.RemoveAt(0);
    }

    /// <summary>Replace all furniture (layout loaded from LayoutStore).</summary>
    public void Replace(List<State> states)
    {
        foreach (var p in pieces) Destroy(p.gameObject);
        pieces.Clear();
        selected = null;
        foreach (var s in states)
        {
            Spawn(s);
            // keep ids unique for new pieces: counter = highest number used
            int us = s.id.LastIndexOf('_');
            if (us >= 0 && int.TryParse(s.id.Substring(us + 1), out int n))
            {
                counters.TryGetValue(s.kind, out int cur);
                counters[s.kind] = Mathf.Max(cur, n);
            }
        }
    }

    public void Undo()
    {
        if (undo.Count == 0) { DebugPanel.SetAction("nothing to undo"); return; }
        var state = undo[undo.Count - 1];
        undo.RemoveAt(undo.Count - 1);
        string sel = selected != null ? selected.Id : null;
        foreach (var p in pieces) Destroy(p.gameObject);
        pieces.Clear();
        foreach (var s in state) Spawn(s);
        selected = Find(sel);
        DebugPanel.SetAction($"undo ({undo.Count} left)");
    }

    // ---------------- scene for Claude ----------------

    [Serializable] class PieceInfo
    {
        public string id, type, name_pt, color;
        public int width_cm, depth_cm, height_cm, right_cm, forward_cm, facing_deg;
        public string overlaps;
        public int nearest_wall_cm;      // gap between the piece and the closest real wall (-1 = unknown)
    }
    [Serializable] class Walls { public int front_cm, back_cm, left_cm, right_cm; }
    [Serializable] class RoomInfo
    {
        public string walls_source;       // "scene understanding" (exact planes) or "spatial mesh" (rough)
        public int walls_detected;
        public int size_a_cm, size_b_cm;  // between opposite walls (-1 = unknown)
        public int ceiling_height_cm;     // -1 = unknown
    }
    [Serializable] class Scene
    {
        public string selected, looking_at;
        public bool floor_found;
        public Walls walls_from_user;
        public RoomInfo room;
        public PieceInfo[] furniture;
        public string catalog;
    }

    /// <summary>
    /// Scene relative to the user: right_cm/forward_cm on the floor, facing_deg = where the FRONT of the piece points
    /// (0 = away from you, 180 = towards you, 90 = to your right), distances to the real walls around you.
    /// </summary>
    public string SceneJson()
    {
        Vector3 fwd = Flat(Head.forward), right = Vector3.Cross(Vector3.up, fwd);
        int Cm(float m) => m < 0 ? -1 : Mathf.RoundToInt(m * 100f);
        var scene = new Scene
        {
            selected = selected != null ? selected.Id : "",
            looking_at = gazed != null ? gazed.Id : "",
            floor_found = floorFound,
            room = BuildRoomInfo(),
            walls_from_user = new Walls
            {
                front_cm = Cm(WallDistance(Head.position, fwd)), back_cm = Cm(WallDistance(Head.position, -fwd)),
                left_cm = Cm(WallDistance(Head.position, -right)), right_cm = Cm(WallDistance(Head.position, right)),
            },
            furniture = pieces.Select(p =>
            {
                Vector3 d = p.transform.position - Head.position;
                Vector3 pf = Flat(p.transform.forward);
                float facing = Mathf.Atan2(Vector3.Dot(pf, right), Vector3.Dot(pf, fwd)) * Mathf.Rad2Deg;
                return new PieceInfo
                {
                    id = p.Id, type = p.Def.name, name_pt = p.Def.namePt, color = "#" + ColorUtility.ToHtmlStringRGB(p.MainColor),
                    width_cm = Cm(p.Def.size.x), depth_cm = Cm(p.Def.size.z), height_cm = Cm(p.Def.size.y),
                    right_cm = Mathf.RoundToInt(Vector3.Dot(d, right) * 100f), forward_cm = Mathf.RoundToInt(Vector3.Dot(d, fwd) * 100f),
                    facing_deg = Mathf.RoundToInt(facing), overlaps = p.Colliding ? p.CollidesWith : "",
                    nearest_wall_cm = Cm(NearestWallGap(p)),
                };
            }).ToArray(),
            catalog = string.Join(", ", FurnitureCatalog.Defs.Values.Select(d => $"{d.name} {d.size.x * 100:0}x{d.size.z * 100:0}x{d.size.y * 100:0}cm")),
        };
        return JsonUtility.ToJson(scene);
    }

    RoomInfo BuildRoomInfo()
    {
        var planes = RoomPlanes.Instance;
        int Cm(float m) => m < 0 ? -1 : Mathf.RoundToInt(m * 100f);
        if (planes == null || planes.WallCount == 0)
            return new RoomInfo { walls_source = "spatial mesh", walls_detected = 0, size_a_cm = -1, size_b_cm = -1, ceiling_height_cm = -1 };
        var size = planes.RoomSize(out _);
        return new RoomInfo
        {
            walls_source = "scene understanding", walls_detected = planes.WallCount,
            size_a_cm = Cm(size.x), size_b_cm = Cm(size.y),
            ceiling_height_cm = planes.HasCeiling ? Cm(planes.CeilingY - FloorY) : -1,
        };
    }

    /// <summary>Gap (m) between the piece's footprint and the closest real wall plane, or -1.</summary>
    public float NearestWallGap(Furniture f)
    {
        var planes = RoomPlanes.Instance;
        if (f == null || planes == null || planes.WallCount == 0) return -1f;
        float best = float.MaxValue;
        Vector3 pos = f.transform.position;
        foreach (var w in planes.Walls)
        {
            if (Mathf.Abs(Vector3.Dot(pos - w.center, w.axisU)) > w.size.x / 2f + 0.3f) continue;
            float extent = Mathf.Abs(Vector3.Dot(f.transform.right, w.normal)) * f.Def.size.x / 2f
                         + Mathf.Abs(Vector3.Dot(f.transform.forward, w.normal)) * f.Def.size.z / 2f;
            best = Mathf.Min(best, Mathf.Max(0f, RoomPlanes.DistanceToWall(w, pos) - extent));
        }
        return best == float.MaxValue ? -1f : best;
    }

    /// <summary>Text for the debug panel: room size + distances from you to the walls.</summary>
    public string RoomReport()
    {
        Vector3 fwd = Flat(Head.forward), right = Vector3.Cross(Vector3.up, fwd);
        string D(float m) => m < 0 ? "?" : $"{m:0.00}";
        string walls = $"walls from you: front {D(WallDistance(Head.position, fwd))}, back {D(WallDistance(Head.position, -fwd))}, " +
                       $"left {D(WallDistance(Head.position, -right))}, right {D(WallDistance(Head.position, right))} m";
        var planes = RoomPlanes.Instance;
        return (planes != null ? planes.Describe() : "no Scene Understanding") + "\n" + walls;
    }
}
