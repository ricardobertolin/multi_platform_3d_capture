using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.SpatialAwareness;
using UnityEngine;

/// <summary>
/// Shows how well each part of the room has been photographed, drawing the HoloLens spatial mesh with
/// per-vertex colors in three levels:
///   RED    = not photographed yet
///   YELLOW = seen, but from far away or at a grazing angle (colors will be poor)
///   GREEN  = seen close (&lt; goodDistance) and facing the camera - good colors
/// Coverage is kept in a world grid of small cells, so it survives the HoloLens regenerating its meshes.
/// Also finds the nearest RED area for the "missing" guide arrow.
/// </summary>
public class CoverageMap : MonoBehaviour
{
    public static CoverageMap Instance { get; private set; }

    [Tooltip("Additive vertex-color material (MRTK Standard, vertex colors on) for the coverage overlay.")]
    public Material coverageMaterial;
    [Tooltip("Size of a coverage cell in meters.")] public float cellSize = 0.15f;
    [Tooltip("Surfaces farther than this from the camera don't count as seen at all (m).")] public float maxDistance = 4f;
    [Tooltip("Seen closer than this AND facing the camera = good (green) (m).")] public float goodDistance = 2.2f;
    [Tooltip("Minimum cos(angle) between the surface normal and the camera direction for 'good'.")] public float goodFacing = 0.45f;
    [Tooltip("Vertices processed per frame when recoloring (keeps the frame rate smooth).")] public int verticesPerFrame = 15000;

    public Color goodColor = new Color(0.0f, 0.45f, 0.12f);
    public Color partialColor = new Color(0.42f, 0.32f, 0.0f);
    public Color missingColor = new Color(0.45f, 0.02f, 0.02f);

    /// <summary>% of the room surface photographed well (green).</summary>
    public float CoveragePercent { get; private set; }
    /// <summary>% of the room surface seen at all (green + yellow).</summary>
    public float SeenPercent { get; private set; }
    public bool Visible { get; private set; }
    public int MeshCount { get; private set; }

    // cell -> 1 = seen (partial), 2 = good. Missing cells are not in the dictionary.
    readonly Dictionary<Vector3Int, byte> level = new Dictionary<Vector3Int, byte>();
    readonly HashSet<Vector3Int> surface = new HashSet<Vector3Int>();
    readonly List<Vector3> vbuf = new List<Vector3>();
    readonly List<Vector3> nbuf = new List<Vector3>();
    readonly List<Color32> cbuf = new List<Color32>();

    // round-robin recoloring
    readonly List<MeshFilter> queue = new List<MeshFilter>();
    int queueIndex, vertexCursor;
    float nextQueueRefresh;

    void Awake() => Instance = this;

    IEnumerable<IMixedRealitySpatialAwarenessMeshObserver> Observers()
    {
        if (CoreServices.SpatialAwarenessSystem is IMixedRealityDataProviderAccess access)
            return access.GetDataProviders<IMixedRealitySpatialAwarenessMeshObserver>();
        return new IMixedRealitySpatialAwarenessMeshObserver[0];
    }

    /// <summary>Show/hide the colored room mesh. While scanning, also asks the HoloLens for its finest mesh.</summary>
    public void SetVisible(bool visible, bool fineDetail)
    {
        Visible = visible;
        foreach (var o in Observers())
        {
            if (fineDetail && o.LevelOfDetail != SpatialAwarenessMeshLevelOfDetail.Fine)
                o.LevelOfDetail = SpatialAwarenessMeshLevelOfDetail.Fine;
            if (coverageMaterial != null && o.VisibleMaterial != coverageMaterial) o.VisibleMaterial = coverageMaterial;
            var want = visible ? SpatialAwarenessMeshDisplayOptions.Visible : SpatialAwarenessMeshDisplayOptions.None;
            if (o.DisplayOption != want) o.DisplayOption = want;
        }
    }

    public void ResetCoverage()
    {
        level.Clear();
        surface.Clear();
        roomColumns.Clear();
        minHeadY = float.PositiveInfinity; maxHeadY = float.NegativeInfinity;
        CoveragePercent = SeenPercent = 0f;
    }

    Vector3Int Cell(Vector3 p) => new Vector3Int(Mathf.FloorToInt(p.x / cellSize), Mathf.FloorToInt(p.y / cellSize), Mathf.FloorToInt(p.z / cellSize));
    Vector3 CellCenter(Vector3Int c) => new Vector3((c.x + 0.5f) * cellSize, (c.y + 0.5f) * cellSize, (c.z + 0.5f) * cellSize);

    /// <summary>All current room mesh pieces (MeshFilters with a mesh).</summary>
    public List<MeshFilter> MeshFilters()
    {
        var list = new List<MeshFilter>();
        foreach (var o in Observers())
            foreach (var m in o.Meshes.Values)
                if (m != null && m.Filter != null && m.Filter.sharedMesh != null) list.Add(m.Filter);
        return list;
    }

    /// <summary>Mark every room surface visible in this photo as seen (yellow) or well seen (green).</summary>
    public void MarkSeen(ScanCamera.Shot shot)
    {
        Matrix4x4 worldToCam = shot.hasPose ? shot.cameraToWorld.inverse : Matrix4x4.identity;
        Vector3 camPos = shot.hasPose ? (Vector3)shot.cameraToWorld.GetColumn(3) : shot.headPosition;
        Quaternion inv = Quaternion.Inverse(shot.headRotation);
        float tanX = Mathf.Tan(30f * Mathf.Deg2Rad), tanY = Mathf.Tan(17f * Mathf.Deg2Rad);
        float maxSq = maxDistance * maxDistance, goodSq = goodDistance * goodDistance;

        foreach (var mf in MeshFilters())
        {
            var mesh = mf.sharedMesh;
            vbuf.Clear(); mesh.GetVertices(vbuf);
            nbuf.Clear(); mesh.GetNormals(nbuf);
            bool hasNormals = nbuf.Count == vbuf.Count;
            var tr = mf.transform;
            for (int i = 0; i < vbuf.Count; i += 2) // every 2nd vertex is plenty for 15 cm cells
            {
                Vector3 w = tr.TransformPoint(vbuf[i]);
                Vector3 toCam = camPos - w;
                float dSq = toCam.sqrMagnitude;
                if (dSq > maxSq) continue;
                bool inView;
                if (shot.hasPose)
                {
                    Vector3 c = worldToCam.MultiplyPoint(w);
                    if (c.z >= -0.05f) continue; // locatable camera looks down -Z
                    Vector3 ndc = shot.projection.MultiplyPoint(c);
                    inView = Mathf.Abs(ndc.x) <= 0.95f && Mathf.Abs(ndc.y) <= 0.95f;
                }
                else
                {
                    Vector3 l = inv * (w - shot.headPosition);
                    inView = l.z > 0.05f && Mathf.Abs(l.x) < l.z * tanX && Mathf.Abs(l.y) < l.z * tanY;
                }
                if (!inView) continue;

                float facing = 1f;
                if (hasNormals)
                    facing = Mathf.Abs(Vector3.Dot(tr.TransformDirection(nbuf[i]).normalized, toCam / Mathf.Sqrt(dSq)));
                byte q = (dSq <= goodSq && facing >= goodFacing) ? (byte)2 : (byte)1;
                var cell = Cell(w);
                if (!level.TryGetValue(cell, out var old) || q > old) level[cell] = q;
            }
        }
        nextQueueRefresh = 0f; // recolor soon
    }

    // ---------------- room zone: only the part of the world you actually walked through ----------------

    [Tooltip("Surfaces farther than this (horizontally) from where you walked are not part of the room (m).")]
    public float roomRadius = 1.6f;
    const float ColumnSize = 0.5f;
    readonly HashSet<Vector2Int> roomColumns = new HashSet<Vector2Int>();
    float minHeadY = float.PositiveInfinity, maxHeadY = float.NegativeInfinity;
    Vector3 lastNoted = new Vector3(1e6f, 1e6f, 1e6f);

    /// <summary>Call while scanning with the head position: grows the "room" around your path.</summary>
    public void NoteUserPosition(Vector3 head)
    {
        if ((head - lastNoted).sqrMagnitude < 0.04f) return; // every 20 cm
        lastNoted = head;
        minHeadY = Mathf.Min(minHeadY, head.y);
        maxHeadY = Mathf.Max(maxHeadY, head.y);
        int r = Mathf.CeilToInt(roomRadius / ColumnSize);
        int cx = Mathf.FloorToInt(head.x / ColumnSize), cz = Mathf.FloorToInt(head.z / ColumnSize);
        float maxSq = (roomRadius + ColumnSize * 0.7f) * (roomRadius + ColumnSize * 0.7f);
        for (int dx = -r; dx <= r; dx++)
            for (int dz = -r; dz <= r; dz++)
            {
                float x = (cx + dx + 0.5f) * ColumnSize - head.x, z = (cz + dz + 0.5f) * ColumnSize - head.z;
                if (x * x + z * z <= maxSq) roomColumns.Add(new Vector2Int(cx + dx, cz + dz));
            }
    }

    /// <summary>Is this point inside the scanned room (near your path, between floor and ceiling)?</summary>
    public bool InRoom(Vector3 p)
    {
        if (roomColumns.Count == 0) return true;
        if (p.y < minHeadY - 2.3f || p.y > maxHeadY + 1.4f) return false;
        return roomColumns.Contains(new Vector2Int(Mathf.FloorToInt(p.x / ColumnSize), Mathf.FloorToInt(p.z / ColumnSize)));
    }

    /// <summary>Give up on a spot (e.g. it stays red after several photos): counts as seen (yellow).</summary>
    public void MarkSkipped(Vector3 p)
    {
        // the stuck spot is usually a small cluster of cells: skip everything missing within 35 cm
        var near = new List<Vector3Int>();
        foreach (var c in surface)
            if (!level.ContainsKey(c) && (CellCenter(c) - p).sqrMagnitude < 0.35f * 0.35f) near.Add(c);
        near.Add(Cell(p));
        foreach (var c in near) if (!level.ContainsKey(c)) level[c] = 1;
        nextQueueRefresh = 0f;
    }

    /// <summary>Nearest room surface not photographed yet (RED), within maxDist of 'from'.</summary>
    public bool TryNearestMissing(Vector3 from, float maxDist, out Vector3 position)
    {
        position = default;
        float best = maxDist * maxDist;
        bool found = false;
        foreach (var c in surface)
        {
            if (level.ContainsKey(c)) continue;
            var p = CellCenter(c);
            float d = (p - from).sqrMagnitude;
            if (d < best) { best = d; position = p; found = true; }
        }
        return found;
    }

    void Update()
    {
        if (!Visible) return;

        // Rebuild the work list every 2 s (meshes appear/change while you walk).
        if (Time.time >= nextQueueRefresh)
        {
            nextQueueRefresh = Time.time + 2f;
            queue.Clear();
            queue.AddRange(MeshFilters());
            MeshCount = queue.Count;
            if (queueIndex >= queue.Count) { queueIndex = 0; vertexCursor = 0; }
            UpdatePercent();
        }
        if (queue.Count == 0) return;

        // Recolor a slice of vertices per frame.
        int budget = verticesPerFrame;
        int guard = queue.Count;
        Color32 good = goodColor, partial = partialColor, missing = missingColor, outside = new Color32(0, 0, 0, 255);
        while (budget > 0 && guard-- > 0)
        {
            var mf = queue[queueIndex];
            if (mf == null || mf.sharedMesh == null) { NextMesh(); continue; }
            var mesh = mf.sharedMesh;
            int n = mesh.vertexCount;
            vbuf.Clear();
            mesh.GetVertices(vbuf);
            cbuf.Clear();
            if (mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) mesh.GetColors(cbuf);
            while (cbuf.Count < n) cbuf.Add(missing);
            var tr = mf.transform;
            int end = Mathf.Min(n, vertexCursor + budget);
            for (int i = vertexCursor; i < end; i++)
            {
                Vector3 wp = tr.TransformPoint(vbuf[i]);
                if (!InRoom(wp)) { cbuf[i] = outside; continue; } // other rooms / behind walls: invisible, not counted
                var cell = Cell(wp);
                surface.Add(cell);
                cbuf[i] = level.TryGetValue(cell, out var q) ? (q == 2 ? good : partial) : missing;
            }
            budget -= end - vertexCursor;
            vertexCursor = end;
            mesh.SetColors(cbuf);
            if (vertexCursor >= n) NextMesh();
        }
    }

    void NextMesh()
    {
        vertexCursor = 0;
        queueIndex = (queueIndex + 1) % Mathf.Max(1, queue.Count);
    }

    void UpdatePercent()
    {
        if (surface.Count == 0) { CoveragePercent = SeenPercent = 0f; return; }
        int good = 0, seen = 0;
        foreach (var c in surface)
            if (level.TryGetValue(c, out var q)) { seen++; if (q == 2) good++; }
        CoveragePercent = 100f * good / surface.Count;
        SeenPercent = 100f * seen / surface.Count;
    }
}
