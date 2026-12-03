using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

/// <summary>
/// One piece of virtual furniture at REAL size, standing on the real floor.
///  - grab it (near or with the hand ray) to slide it on the floor and turn it (only around the vertical axis),
///  - a rectangle on the floor shows its footprint: white = normal, yellow = selected, cyan = you look at it,
///    RED = it overlaps another piece or a REAL wall/object (spatial mesh),
///  - a label shows its name and size in cm.
/// Created by RoomManager.
/// </summary>
public class Furniture : MonoBehaviour
{
    public enum Highlight { None, Selected, Gazed }

    public string Id { get; private set; }
    public FurnitureCatalog.Def Def { get; private set; }
    public bool Colliding { get; private set; }
    public string CollidesWith { get; private set; } = "";
    public Color MainColor { get; private set; }
    public bool HasModel { get; private set; }

    BoxCollider box;
    LineRenderer footprint;
    TextMesh label;
    Highlight highlight;
    bool labelsVisible = true;
    float nextCheck;
    readonly List<Renderer> parts = new List<Renderer>();

    const int SpatialLayer = 31;

    public void Init(string id, FurnitureCatalog.Def def, Material material, Material lineMaterial)
    {
        Id = id;
        Def = def;
        name = id;
        MainColor = def.color;

        var model = new GameObject("model").transform;
        model.SetParent(transform, false);
        HasModel = FurnitureCatalog.BuildFromModels(model, def);
        if (!HasModel) def.build(model, def, material);
        parts.AddRange(model.GetComponentsInChildren<Renderer>());
        if (HasModel) SetColor(def.color);

        // One collider for the whole piece (gaze, grabbing, overlap checks)
        box = gameObject.AddComponent<BoxCollider>();
        box.size = def.size;
        box.center = new Vector3(0, def.size.y / 2f, 0);

        // Hand interaction: slide on the floor + turn around the vertical axis only (real size: no scaling)
        gameObject.AddComponent<NearInteractionGrabbable>();
        var manip = gameObject.AddComponent<ObjectManipulator>();
        manip.TwoHandedManipulationType = TransformFlags.Move | TransformFlags.Rotate;
        manip.ReleaseBehavior = 0;
        gameObject.AddComponent<MoveAxisConstraint>().ConstraintOnMovement = AxisFlags.YAxis;
        gameObject.AddComponent<RotationAxisConstraint>().ConstraintOnRotation = AxisFlags.XAxis | AxisFlags.ZAxis;
        manip.OnManipulationStarted.AddListener(_ => { RoomManager.Instance.SaveUndo(); RoomManager.Instance.Select(this); });
        manip.OnManipulationEnded.AddListener(_ => RoomManager.Instance.OnReleased(this));

        // Footprint rectangle on the floor
        var fp = new GameObject("footprint");
        fp.transform.SetParent(transform, false);
        footprint = fp.AddComponent<LineRenderer>();
        footprint.useWorldSpace = false;
        footprint.loop = true;
        footprint.positionCount = 4;
        float hx = def.size.x / 2f + 0.02f, hz = def.size.z / 2f + 0.02f;
        footprint.SetPosition(0, new Vector3(-hx, 0.01f, -hz));
        footprint.SetPosition(1, new Vector3(hx, 0.01f, -hz));
        footprint.SetPosition(2, new Vector3(hx, 0.01f, hz));
        footprint.SetPosition(3, new Vector3(-hx, 0.01f, hz));
        footprint.widthMultiplier = 0.015f;
        footprint.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (lineMaterial != null) footprint.material = new Material(lineMaterial);

        // Label: name + size
        var lg = new GameObject("label");
        label = lg.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.font = font;
        var lr = lg.GetComponent<MeshRenderer>();
        lr.sharedMaterial = font.material; // font material: never white boxes
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        label.fontSize = 48;
        label.characterSize = 0.004f;
        label.anchor = TextAnchor.LowerCenter;
        label.alignment = TextAlignment.Center;
        label.richText = true;
        RefreshVisuals();
    }

    public string SizeText => $"{Def.size.x * 100:0}x{Def.size.z * 100:0}x{Def.size.y * 100:0} cm";

    public void SetHighlight(Highlight h)
    {
        if (h == highlight) return;
        highlight = h;
        RefreshVisuals();
    }

    public void SetLabelVisible(bool v)
    {
        labelsVisible = v;
        if (label != null) label.gameObject.SetActive(v);
    }

    public void SetColor(Color c)
    {
        MainColor = c;
        foreach (var r in parts)
        {
            if (HasModel)
            {
                // 3D model: only the main material (fabric / wood...) takes the color
                foreach (var m in r.materials)
                    if (FurnitureCatalog.MaterialName(m) == Def.tint) m.color = c;
                continue;
            }
            // box model: tint the main parts (keep dark details like feet/handles)
            var cur = r.material.color;
            if (cur.r + cur.g + cur.b > 0.45f) r.material.color = c;
        }
    }

    void RefreshVisuals()
    {
        if (footprint == null) return;
        Color c = Colliding ? new Color(1f, 0.2f, 0.2f)
                : highlight == Highlight.Gazed ? new Color(0.2f, 0.9f, 1f)
                : highlight == Highlight.Selected ? new Color(1f, 0.85f, 0.2f)
                : new Color(1f, 1f, 1f, 0.6f);
        footprint.material.color = c;
        footprint.widthMultiplier = highlight == Highlight.None && !Colliding ? 0.012f : 0.025f;
        string warn = Colliding ? $"\n<color=#FF5555>overlaps {CollidesWith}</color>" : "";
        string sel = highlight == Highlight.Selected ? "<color=#FFD633>" : "<color=#FFFFFF>";
        label.text = $"{sel}<b>{Def.namePt}</b></color>  <size=36>{Id.Replace('_', ' ')}</size>\n<size=40>{SizeText}</size>{warn}";
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        if (label != null && labelsVisible && cam != null)
        {
            label.transform.position = transform.position + Vector3.up * (Def.size.y + 0.08f);
            label.transform.rotation = Quaternion.LookRotation(label.transform.position - cam.transform.position, Vector3.up);
        }
        if (Time.time >= nextCheck) { nextCheck = Time.time + 0.25f; CheckOverlap(); }
    }

    /// <summary>Does it intersect another piece or the real room (walls, real furniture)? Floor contact is ignored.</summary>
    void CheckOverlap()
    {
        const float floorGap = 0.06f; // ignore the (noisy) real floor
        Vector3 half = new Vector3(Def.size.x / 2f - 0.04f, (Def.size.y - floorGap) / 2f, Def.size.z / 2f - 0.04f); // 4 cm tolerance: a piece touching a wall is ok
        if (half.y <= 0.005f) { SetColliding(false, ""); return; } // rugs never collide
        Vector3 center = transform.TransformPoint(new Vector3(0, floorGap + half.y, 0));
        string hit = "";
        foreach (var c in Physics.OverlapBox(center, half, transform.rotation, ~0, QueryTriggerInteraction.Ignore))
        {
            if (c.transform.IsChildOf(transform)) continue;
            var other = c.GetComponentInParent<Furniture>();
            if (other != null) { if (other.Def.kind == FurnitureCatalog.Kind.Rug) continue; hit = other.Def.namePt; break; }
            if (c.gameObject.layer == SpatialLayer) { hit = "parede/objeto real"; break; }
        }
        SetColliding(hit != "", hit);
    }

    void SetColliding(bool v, string with)
    {
        if (v == Colliding && with == CollidesWith) return;
        Colliding = v;
        CollidesWith = with;
        RefreshVisuals();
    }

    void OnDestroy()
    {
        if (label != null) Destroy(label.gameObject);
    }
}
