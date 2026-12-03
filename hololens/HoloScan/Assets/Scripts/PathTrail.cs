using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Breadcrumb trail on the floor: while scanning, every ~25 cm you walk adds a point under your feet
/// (found by a raycast down onto the room mesh), drawn as a glowing line - where you have already been.
/// Small dots mark where photos were taken.
/// </summary>
public class PathTrail : MonoBehaviour
{
    public Material material;
    public Color lineColor = new Color(1f, 0.8f, 0.15f, 1f);
    public float step = 0.25f;

    public bool Recording { get; set; }
    public float DistanceWalked { get; private set; }

    LineRenderer line;
    readonly List<Vector3> points = new List<Vector3>();
    readonly List<GameObject> photoDots = new List<GameObject>();
    float floorOffset = 1.55f; // head height above the floor, refined by raycasts

    const int SpatialLayer = 31;

    void Start()
    {
        line = gameObject.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.widthMultiplier = 0.03f;
        line.positionCount = 0;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (material != null) line.sharedMaterial = material;
        line.startColor = line.endColor = lineColor;
    }

    public void Clear()
    {
        points.Clear();
        DistanceWalked = 0f;
        if (line != null) line.positionCount = 0;
        foreach (var d in photoDots) if (d != null) Destroy(d);
        photoDots.Clear();
    }

    Vector3 FloorBelow(Vector3 head)
    {
        if (Physics.Raycast(head, Vector3.down, out RaycastHit hit, 2.5f, 1 << SpatialLayer, QueryTriggerInteraction.Ignore)
            && hit.distance > 0.9f)
        {
            floorOffset = Mathf.Lerp(floorOffset, hit.distance, 0.2f);
            return hit.point + Vector3.up * 0.02f;
        }
        return head + Vector3.down * floorOffset;
    }

    /// <summary>Small glowing dot on the floor where a photo was taken.</summary>
    public void MarkPhoto(Vector3 headPosition)
    {
        var d = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(d.GetComponent<Collider>());
        d.transform.position = FloorBelow(headPosition);
        d.transform.localScale = Vector3.one * 0.06f;
        if (material != null) d.GetComponent<Renderer>().sharedMaterial = material;
        d.transform.SetParent(transform, true);
        photoDots.Add(d);
    }

    public void SetVisible(bool v)
    {
        if (line != null) line.enabled = v;
        foreach (var d in photoDots) if (d != null) d.SetActive(v);
    }

    void Update()
    {
        if (!Recording || Camera.main == null) return;
        Vector3 p = FloorBelow(Camera.main.transform.position);
        if (points.Count == 0 || Vector3.Distance(Flat(points[points.Count - 1]), Flat(p)) >= step)
        {
            if (points.Count > 0) DistanceWalked += Vector3.Distance(Flat(points[points.Count - 1]), Flat(p));
            points.Add(p);
            line.positionCount = points.Count;
            line.SetPosition(points.Count - 1, p);
        }
    }

    static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
}
