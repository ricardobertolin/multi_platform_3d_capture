using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Furniture types with REAL sizes (meters). Each type uses one or more low-poly 3D models (Kenney Furniture Kit, CC0,
/// Assets/Models/Kenney -> prefabs in Resources/Furniture made by the setup menu), each stretched to fit a box of the
/// piece; if a prefab is missing, a simple model built from boxes/cylinders is used instead.
/// Local frame of every piece: origin at the center of its footprint ON THE FLOOR, +Z = front
/// (the side you face when using it: seat of a sofa, doors of a wardrobe), +Y = up.
/// </summary>
public static class FurnitureCatalog
{
    public enum Kind { Sofa, Armchair, CoffeeTable, DiningTable, Chair, Bed, Wardrobe, Bookshelf, TvStand, Desk, FloorLamp, Rug, Plant }

    public class Def
    {
        public Kind kind;
        public string name;           // English (voice commands, ids)
        public string namePt;         // Portuguese (labels, assistant)
        public Vector3 size;          // width (X), height (Y), depth (Z) in meters
        public Color color;
        public Action<Transform, Def, Material> build; // fallback (no 3D model)
        public Part[] parts;          // 3D models
        public string tint;           // material of the models that takes the piece's color (e.g. "carpet" = fabric)
    }

    /// <summary>A 3D model (Resources/Furniture/model) stretched into the box min..max of the piece's local frame.
    /// yaw turns the model first so that its front is +Z.</summary>
    public struct Part
    {
        public string model;
        public Vector3 min, max;
        public float yaw;
        public Part(string model, Vector3 min, Vector3 max, float yaw = 0f) { this.model = model; this.min = min; this.max = max; this.yaw = yaw; }
    }

    /// <summary>Turn applied to every Kenney model so that its front is +Z (checked with the setup log "[Models]").</summary>
    public const float ModelYaw = 180f;

    static readonly Color Fabric = new Color(0.42f, 0.47f, 0.55f);
    static readonly Color Wood = new Color(0.55f, 0.38f, 0.22f);
    static readonly Color LightWood = new Color(0.76f, 0.62f, 0.42f);
    static readonly Color White = new Color(0.9f, 0.9f, 0.88f);
    static readonly Color Dark = new Color(0.12f, 0.12f, 0.14f);

    public static readonly Dictionary<Kind, Def> Defs = new Dictionary<Kind, Def>
    {
        { Kind.Sofa,        D(Kind.Sofa, "sofa", "sofá", 2.0f, 0.85f, 0.9f, Fabric, BuildSofa, "carpet", "loungeSofa") },
        { Kind.Armchair,    D(Kind.Armchair, "armchair", "poltrona", 0.9f, 0.85f, 0.85f, Fabric, BuildSofa, "carpet", "loungeChair") },
        { Kind.CoffeeTable, D(Kind.CoffeeTable, "coffee table", "mesa de centro", 1.1f, 0.45f, 0.6f, LightWood, BuildTable, "wood", "tableCoffee") },
        { Kind.DiningTable, D(Kind.DiningTable, "dining table", "mesa de jantar", 1.6f, 0.75f, 0.9f, Wood, BuildTable, "wood", "table") },
        { Kind.Chair,       D(Kind.Chair, "chair", "cadeira", 0.45f, 0.9f, 0.5f, Wood, BuildChair, "wood", "chairCushion") },
        { Kind.Bed,         D(Kind.Bed, "bed", "cama", 1.6f, 0.9f, 2.05f, new Color(0.35f, 0.45f, 0.65f), BuildBed, "carpet", "bedDouble") },
        { Kind.Wardrobe,    D(Kind.Wardrobe, "wardrobe", "guarda-roupa", 1.2f, 2.0f, 0.6f, White, BuildCabinet, "wood", "bookcaseClosedDoors") },
        { Kind.Bookshelf,   D(Kind.Bookshelf, "bookshelf", "estante", 0.8f, 1.8f, 0.3f, Wood, BuildShelf, "wood", "bookcaseOpen") },
        { Kind.TvStand,     TvStand() },
        { Kind.Desk,        D(Kind.Desk, "desk", "escrivaninha", 1.2f, 0.75f, 0.6f, LightWood, BuildTable, "wood", "desk") },
        { Kind.FloorLamp,   D(Kind.FloorLamp, "lamp", "luminária", 0.35f, 1.6f, 0.35f, Dark, BuildLamp, "metal", "lampRoundFloor") },
        { Kind.Rug,         D(Kind.Rug, "rug", "tapete", 2.0f, 0.015f, 1.4f, new Color(0.62f, 0.32f, 0.28f), BuildRug, "carpet", "rugRectangle") },
        { Kind.Plant,       D(Kind.Plant, "plant", "planta", 0.45f, 1.1f, 0.45f, new Color(0.2f, 0.55f, 0.25f), BuildPlant, "plant", "pottedPlant") },
    };

    static Def TvStand()
    {
        var d = D(Kind.TvStand, "tv stand", "rack com TV", 1.6f, 1.2f, 0.4f, Dark, BuildTvStand, "wood", null);
        d.parts = new[]
        {
            new Part("cabinetTelevision", new Vector3(-0.8f, 0f, -0.2f), new Vector3(0.8f, 0.5f, 0.2f), ModelYaw),
            new Part("televisionModern", new Vector3(-0.62f, 0.5f, -0.07f), new Vector3(0.62f, 1.2f, 0.07f), ModelYaw), // 55"
        };
        return d;
    }

    static Def D(Kind k, string en, string pt, float w, float h, float d, Color c, Action<Transform, Def, Material> b,
                 string tint, string model)
    {
        var def = new Def { kind = k, name = en, namePt = pt, size = new Vector3(w, h, d), color = c, build = b, tint = tint };
        if (model != null) def.parts = new[] { new Part(model, new Vector3(-w / 2, 0, -d / 2), new Vector3(w / 2, h, d / 2), ModelYaw) };
        return def;
    }

    /// <summary>Builds the piece from its 3D models. False (nothing built) if a model prefab is missing.</summary>
    public static bool BuildFromModels(Transform model, Def def)
    {
        if (def.parts == null || def.parts.Length == 0) return false;
        var prefabs = new GameObject[def.parts.Length];
        for (int i = 0; i < prefabs.Length; i++)
        {
            prefabs[i] = Resources.Load<GameObject>("Furniture/" + def.parts[i].model);
            if (prefabs[i] == null) { Debug.LogWarning("[CubeVoice] missing model " + def.parts[i].model); return false; }
        }
        for (int i = 0; i < prefabs.Length; i++)
        {
            var part = def.parts[i];
            var fit = new GameObject(part.model).transform;          // stretched holder
            fit.SetParent(model, false);
            var inst = UnityEngine.Object.Instantiate(prefabs[i], fit, false);
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.Euler(0, part.yaw, 0);
            inst.transform.localScale = Vector3.one;

            // bounds of the model in the holder's frame
            Vector3 bmin = Vector3.positiveInfinity, bmax = Vector3.negativeInfinity;
            var toFit = fit.worldToLocalMatrix;
            foreach (var mf in inst.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                var m = toFit * mf.transform.localToWorldMatrix;
                var b = mf.sharedMesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    var corner = b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    var p = m.MultiplyPoint3x4(corner);
                    bmin = Vector3.Min(bmin, p); bmax = Vector3.Max(bmax, p);
                }
            }
            Vector3 size = bmax - bmin, target = part.max - part.min;
            if (size.x < 1e-4f || size.y < 1e-4f || size.z < 1e-4f) continue;
            var scale = new Vector3(target.x / size.x, target.y / size.y, target.z / size.z);
            Vector3 bc = (bmin + bmax) / 2f;
            fit.localScale = scale;
            fit.localPosition = new Vector3((part.min.x + part.max.x) / 2f - bc.x * scale.x,
                                            part.min.y - bmin.y * scale.y,
                                            (part.min.z + part.max.z) / 2f - bc.z * scale.z);
            foreach (var r in inst.GetComponentsInChildren<Renderer>())
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        return true;
    }

    /// <summary>Base material name without " (Instance)".</summary>
    public static string MaterialName(Material m) => m == null ? "" : m.name.Replace(" (Instance)", "").Trim();

    public static bool TryParse(string name, out Kind kind)
    {
        foreach (var d in Defs.Values)
            if (string.Equals(d.name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.kind.ToString(), name, StringComparison.OrdinalIgnoreCase)) { kind = d.kind; return true; }
        kind = default;
        return false;
    }

    // ---------------- building blocks ----------------

    /// <summary>Box with min corner..max corner in the piece's local frame (meters).</summary>
    static GameObject Box(Transform parent, Material mat, Color color, Vector3 min, Vector3 max)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        UnityEngine.Object.Destroy(go.GetComponent<Collider>()); // one box collider on the root instead
        go.transform.SetParent(parent, false);
        go.transform.localPosition = (min + max) / 2f;
        go.transform.localScale = max - min;
        Paint(go, mat, color);
        return go;
    }

    static GameObject Cyl(Transform parent, Material mat, Color color, Vector3 bottomCenter, float diameter, float height)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        UnityEngine.Object.Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = bottomCenter + Vector3.up * height / 2f;
        go.transform.localScale = new Vector3(diameter, height / 2f, diameter);
        Paint(go, mat, color);
        return go;
    }

    static void Paint(GameObject go, Material mat, Color color)
    {
        var r = go.GetComponent<Renderer>();
        if (mat != null) r.sharedMaterial = mat;
        r.material.color = color;
    }

    static Color Shade(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, 1f);

    // ---------------- models ----------------

    static void BuildSofa(Transform t, Def d, Material m)
    {
        float w = d.size.x, h = d.size.y, dp = d.size.z, arm = Mathf.Min(0.18f, w * 0.15f);
        Box(t, m, Shade(d.color, 0.8f), new Vector3(-w / 2, 0.05f, -dp / 2), new Vector3(w / 2, 0.42f, dp / 2));                 // base + seat
        Box(t, m, d.color, new Vector3(-w / 2 + arm, 0.42f, -dp / 2 + 0.2f), new Vector3(w / 2 - arm, 0.5f, dp / 2 - 0.02f));     // cushion
        Box(t, m, Shade(d.color, 0.9f), new Vector3(-w / 2, 0.42f, -dp / 2), new Vector3(w / 2, h, -dp / 2 + 0.2f));             // back
        Box(t, m, Shade(d.color, 0.85f), new Vector3(-w / 2, 0.42f, -dp / 2), new Vector3(-w / 2 + arm, 0.65f, dp / 2));         // arms
        Box(t, m, Shade(d.color, 0.85f), new Vector3(w / 2 - arm, 0.42f, -dp / 2), new Vector3(w / 2, 0.65f, dp / 2));
        Box(t, m, Dark, new Vector3(-w / 2 + 0.05f, 0, -dp / 2 + 0.05f), new Vector3(w / 2 - 0.05f, 0.05f, dp / 2 - 0.05f));      // feet
    }

    static void BuildTable(Transform t, Def d, Material m)
    {
        float w = d.size.x, h = d.size.y, dp = d.size.z, leg = 0.05f, top = 0.035f;
        Box(t, m, d.color, new Vector3(-w / 2, h - top, -dp / 2), new Vector3(w / 2, h, dp / 2));
        foreach (var sx in new[] { -1, 1 })
            foreach (var sz in new[] { -1, 1 })
            {
                var c = new Vector3(sx * (w / 2 - leg * 1.5f), 0, sz * (dp / 2 - leg * 1.5f));
                Box(t, m, Shade(d.color, 0.8f), c + new Vector3(-leg / 2, 0, -leg / 2), c + new Vector3(leg / 2, h - top, leg / 2));
            }
    }

    static void BuildChair(Transform t, Def d, Material m)
    {
        float w = d.size.x, h = d.size.y, dp = d.size.z, leg = 0.035f, seat = 0.46f;
        Box(t, m, d.color, new Vector3(-w / 2, seat - 0.04f, -dp / 2), new Vector3(w / 2, seat, dp / 2));
        Box(t, m, d.color, new Vector3(-w / 2, seat, -dp / 2), new Vector3(w / 2, h, -dp / 2 + 0.04f));
        foreach (var sx in new[] { -1, 1 })
            foreach (var sz in new[] { -1, 1 })
            {
                var c = new Vector3(sx * (w / 2 - leg), 0, sz * (dp / 2 - leg));
                Box(t, m, Shade(d.color, 0.8f), c + new Vector3(-leg / 2, 0, -leg / 2), c + new Vector3(leg / 2, seat - 0.04f, leg / 2));
            }
    }

    static void BuildBed(Transform t, Def d, Material m)
    {
        float w = d.size.x, dp = d.size.z;
        Box(t, m, Wood, new Vector3(-w / 2, 0, -dp / 2), new Vector3(w / 2, 0.3f, dp / 2));                       // frame
        Box(t, m, d.color, new Vector3(-w / 2 + 0.03f, 0.3f, -dp / 2 + 0.05f), new Vector3(w / 2 - 0.03f, 0.55f, dp / 2 - 0.03f)); // mattress
        Box(t, m, Wood, new Vector3(-w / 2, 0, -dp / 2), new Vector3(w / 2, 1.0f, -dp / 2 + 0.06f));               // headboard (back)
        Box(t, m, White, new Vector3(-w / 2 + 0.15f, 0.55f, -dp / 2 + 0.12f), new Vector3(-0.05f, 0.67f, -dp / 2 + 0.5f)); // pillows
        Box(t, m, White, new Vector3(0.05f, 0.55f, -dp / 2 + 0.12f), new Vector3(w / 2 - 0.15f, 0.67f, -dp / 2 + 0.5f));
        Box(t, m, new Color(0.35f, 0.45f, 0.65f), new Vector3(-w / 2 + 0.02f, 0.55f, -dp / 2 + 0.6f), new Vector3(w / 2 - 0.02f, 0.58f, dp / 2 - 0.02f)); // blanket
    }

    static void BuildCabinet(Transform t, Def d, Material m)
    {
        float w = d.size.x, h = d.size.y, dp = d.size.z;
        Box(t, m, d.color, new Vector3(-w / 2, 0, -dp / 2), new Vector3(w / 2, h, dp / 2));
        Box(t, m, Shade(d.color, 0.7f), new Vector3(-0.005f, 0.1f, dp / 2), new Vector3(0.005f, h - 0.05f, dp / 2 + 0.005f));   // door gap
        Box(t, m, Dark, new Vector3(-0.06f, h * 0.45f, dp / 2), new Vector3(-0.04f, h * 0.6f, dp / 2 + 0.03f));                 // handles
        Box(t, m, Dark, new Vector3(0.04f, h * 0.45f, dp / 2), new Vector3(0.06f, h * 0.6f, dp / 2 + 0.03f));
    }

    static void BuildShelf(Transform t, Def d, Material m)
    {
        float w = d.size.x, h = d.size.y, dp = d.size.z, th = 0.025f;
        Box(t, m, d.color, new Vector3(-w / 2, 0, -dp / 2), new Vector3(-w / 2 + th, h, dp / 2));
        Box(t, m, d.color, new Vector3(w / 2 - th, 0, -dp / 2), new Vector3(w / 2, h, dp / 2));
        Box(t, m, Shade(d.color, 0.8f), new Vector3(-w / 2, 0, -dp / 2), new Vector3(w / 2, h, -dp / 2 + 0.01f));
        for (int i = 0; i <= 4; i++)
        {
            float y = i * (h - th) / 4f;
            Box(t, m, d.color, new Vector3(-w / 2, y, -dp / 2), new Vector3(w / 2, y + th, dp / 2));
        }
        var colors = new[] { new Color(0.7f, 0.2f, 0.2f), new Color(0.2f, 0.35f, 0.7f), new Color(0.85f, 0.75f, 0.3f) };
        for (int i = 0; i < 4; i++) // a few books
            Box(t, m, colors[i % 3], new Vector3(-w / 2 + 0.05f + i * 0.06f, 0.47f, -dp / 2 + 0.03f), new Vector3(-w / 2 + 0.1f + i * 0.06f, 0.7f, dp / 2 - 0.04f));
    }

    static void BuildTvStand(Transform t, Def d, Material m)
    {
        float w = d.size.x, dp = d.size.z;
        Box(t, m, d.color, new Vector3(-w / 2, 0, -dp / 2), new Vector3(w / 2, 0.5f, dp / 2));
        Box(t, m, Dark, new Vector3(-0.6f, 0.53f, -0.03f), new Vector3(0.6f, 1.2f, 0.0f));               // TV panel (55")
        Box(t, m, new Color(0.05f, 0.08f, 0.15f), new Vector3(-0.58f, 0.55f, 0.0f), new Vector3(0.58f, 1.18f, 0.005f)); // screen
        Box(t, m, Dark, new Vector3(-0.15f, 0.5f, -0.1f), new Vector3(0.15f, 0.53f, 0.05f));             // TV foot
    }

    static void BuildLamp(Transform t, Def d, Material m)
    {
        Cyl(t, m, d.color, Vector3.zero, 0.28f, 0.03f);
        Cyl(t, m, d.color, Vector3.up * 0.03f, 0.03f, 1.3f);
        Cyl(t, m, new Color(1f, 0.92f, 0.7f), Vector3.up * 1.3f, d.size.x, 0.3f);
    }

    static void BuildRug(Transform t, Def d, Material m)
    {
        Box(t, m, d.color, new Vector3(-d.size.x / 2, 0, -d.size.z / 2), new Vector3(d.size.x / 2, d.size.y, d.size.z / 2));
        Box(t, m, Shade(d.color, 1.3f), new Vector3(-d.size.x / 2 + 0.15f, d.size.y, -d.size.z / 2 + 0.15f), new Vector3(d.size.x / 2 - 0.15f, d.size.y + 0.002f, d.size.z / 2 - 0.15f));
    }

    static void BuildPlant(Transform t, Def d, Material m)
    {
        Cyl(t, m, new Color(0.75f, 0.45f, 0.3f), Vector3.zero, 0.32f, 0.35f);   // pot
        Cyl(t, m, new Color(0.35f, 0.25f, 0.15f), Vector3.up * 0.35f, 0.04f, 0.3f);
        var leaves = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        UnityEngine.Object.Destroy(leaves.GetComponent<Collider>());
        leaves.transform.SetParent(t, false);
        leaves.transform.localPosition = Vector3.up * 0.8f;
        leaves.transform.localScale = new Vector3(d.size.x, 0.6f, d.size.z);
        Paint(leaves, m, d.color);
    }
}
