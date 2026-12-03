using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using UnityEngine;

/// <summary>
/// Owns every shape in the scene: create / duplicate / remove, selection, undo, arrange,
/// gaze outline, and the scene JSON sent to the LLM assistant.
///
/// Which object does a command act on?
///   1. the shape you are looking at (cyan outline) when the command is given, otherwise
///   2. the selected shape (yellow outline + yellow label): last created, grabbed or looked at.
///
/// Callers that change the scene call <see cref="SaveUndo"/> first so "undo" can restore it.
/// </summary>
public class ShapeManager : MonoBehaviour
{
    public enum Shape { Cube, Sphere, Cylinder, Capsule, Pyramid, Cone }

    public static ShapeManager Instance { get; private set; }

    [Tooltip("Material for new shapes (MRTK Standard is fastest on HoloLens). Empty = Unity default.")]
    public Material shapeMaterial;
    [Tooltip("Outline shown on the shape you are looking at.")] public Material outlineGazeMaterial;
    [Tooltip("Outline shown on the selected shape.")] public Material outlineSelectedMaterial;
    [Tooltip("Meters moved per step.")] public float moveStep = 0.10f;
    [Tooltip("Scale multiplier per bigger/smaller step.")] public float scaleStep = 1.25f;
    [Tooltip("Degrees per rotate step.")] public float rotateStep = 45f;
    [Tooltip("Maximum number of shapes.")] public int maxShapes = 30;
    [Tooltip("Undo levels kept.")] public int maxUndo = 20;

    readonly List<ShapeObject> shapes = new List<ShapeObject>();
    readonly Dictionary<Shape, int> counters = new Dictionary<Shape, int>();
    readonly List<List<ShapeState>> undoStack = new List<List<ShapeState>>();
    ShapeObject selected;
    ShapeObject gazed;
    bool labelsVisible = true;

    public IReadOnlyList<ShapeObject> Shapes => shapes;
    public ShapeObject Selected => selected;

    void Awake() => Instance = this;

    IEnumerator Start()
    {
        // Wait for head tracking before placing the first cube in front of the user.
        yield return new WaitForSeconds(1f);
        if (shapes.Count == 0) Create(Shape.Cube);
    }

    void Update()
    {
        // Outline: cyan on the shape under the gaze, yellow on the selected one.
        gazed = GazedShape();
        foreach (var s in shapes)
            s.SetHighlight(s == gazed ? ShapeObject.Highlight.Gazed
                         : s == selected ? ShapeObject.Highlight.Selected
                         : ShapeObject.Highlight.None);
    }

    // ---------------- create / duplicate / remove ----------------

    public ShapeObject Create(Shape shape, Color? color = null)
    {
        if (shapes.Count >= maxShapes)
        {
            Debug.LogWarning($"[CubeVoice] Limit of {maxShapes} shapes reached");
            DebugPanel.SetAction($"limit of {maxShapes} shapes reached");
            return null;
        }
        counters.TryGetValue(shape, out int n);
        counters[shape] = ++n;
        var c = color ?? UnityEngine.Random.ColorHSV(0f, 1f, 0.5f, 0.9f, 0.7f, 1f);
        var fwd = Flat(CamForward());
        var obj = Spawn(new ShapeState
        {
            id = $"{shape.ToString().ToLowerInvariant()}_{n}",
            shape = shape,
            position = FreeSpotInFront(),
            rotation = Quaternion.LookRotation(fwd, Vector3.up),
            scale = DefaultScale(shape),
            initialScale = DefaultScale(shape),
            color = c,
            baseColor = c,
        });
        Select(obj);
        Debug.Log($"[CubeVoice] Created {obj.Id}");
        SpawnFeedback.Play(obj, c);
        DebugPanel.SetAction("created " + obj.Id);
        return obj;
    }

    /// <summary>Copy of a shape (same shape, size, color, rotation) placed right next to it.</summary>
    public ShapeObject Duplicate(ShapeObject src)
    {
        if (src == null) { DebugPanel.SetAction("duplicate: no object"); return null; }
        if (shapes.Count >= maxShapes) { DebugPanel.SetAction($"limit of {maxShapes} shapes reached"); return null; }
        counters.TryGetValue(src.Shape, out int n);
        counters[src.Shape] = ++n;
        var right = Vector3.Cross(Vector3.up, Flat(CamForward()));
        float width = src.SizeCm / 100f;
        var obj = Spawn(new ShapeState
        {
            id = $"{src.Shape.ToString().ToLowerInvariant()}_{n}",
            shape = src.Shape,
            position = src.transform.position + right * (width + 0.03f),
            rotation = src.transform.rotation,
            scale = src.transform.localScale,
            initialScale = src.InitialScale,
            color = src.CurrentColor,
            baseColor = src.BaseColor,
        });
        Select(obj);
        DebugPanel.SetAction($"duplicated {src.Id} -> {obj.Id}");
        SpawnFeedback.Play(obj, obj.CurrentColor);
        return obj;
    }

    ShapeObject Spawn(ShapeState st)
    {
        GameObject go;
        switch (st.shape)
        {
            case Shape.Sphere:   go = GameObject.CreatePrimitive(PrimitiveType.Sphere); break;
            case Shape.Cylinder: go = GameObject.CreatePrimitive(PrimitiveType.Cylinder); break;
            case Shape.Capsule:  go = GameObject.CreatePrimitive(PrimitiveType.Capsule); break;
            case Shape.Pyramid:  go = MeshShape(ShapeMeshes.Pyramid); break;
            case Shape.Cone:     go = MeshShape(ShapeMeshes.Cone); break;
            default:             go = GameObject.CreatePrimitive(PrimitiveType.Cube); break;
        }
        go.transform.SetPositionAndRotation(st.position, st.rotation);
        go.transform.localScale = st.scale;
        if (shapeMaterial != null) go.GetComponent<Renderer>().material = shapeMaterial;

        // Hand interaction: grab near or far, move / rotate / scale with two hands.
        go.AddComponent<NearInteractionGrabbable>();
        var manip = go.AddComponent<ObjectManipulator>();
        manip.UseForcesForNearManipulation = true;                       // collide while held
        manip.ReleaseBehavior = 0;                                        // don't fly away on release

        var obj = go.AddComponent<ShapeObject>();
        obj.Init(st.id, st.shape, st.color, st.initialScale, st.baseColor, outlineGazeMaterial, outlineSelectedMaterial);
        obj.SetSpinning(st.spinning);
        obj.SetLabelVisible(labelsVisible);
        manip.OnManipulationStarted.AddListener(_ => { SaveUndo(); Select(obj); });

        shapes.Add(obj);
        return obj;
    }

    static GameObject MeshShape(Mesh mesh)
    {
        var go = new GameObject();
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>();
        go.AddComponent<MeshCollider>().convex = true;
        return go;
    }

    static Vector3 DefaultScale(Shape shape)
    {
        switch (shape)
        {
            case Shape.Cylinder: return new Vector3(0.08f, 0.05f, 0.08f); // 10 cm tall (primitive is 2 units)
            case Shape.Capsule:  return new Vector3(0.06f, 0.06f, 0.06f); // 12 cm tall
            default:             return Vector3.one * 0.10f;               // 10 cm
        }
    }

    public void Remove(ShapeObject obj)
    {
        if (obj == null) { DebugPanel.SetAction("remove: no object"); return; }
        shapes.Remove(obj);
        if (selected == obj) selected = null;
        Debug.Log($"[CubeVoice] Removed {obj.Id}");
        Destroy(obj.gameObject);
        if (selected == null && shapes.Count > 0) Select(shapes[shapes.Count - 1]);
        DebugPanel.SetAction($"removed {obj.Id}");
    }

    public void RemoveAll()
    {
        foreach (var s in shapes) Destroy(s.gameObject);
        shapes.Clear();
        selected = null;
        Debug.Log("[CubeVoice] Removed all shapes");
        DebugPanel.SetAction("removed all");
    }

    // ---------------- selection ----------------

    public void Select(ShapeObject obj)
    {
        if (selected == obj) return;
        if (selected != null) selected.SetSelected(false);
        selected = obj;
        if (obj != null) obj.SetSelected(true);
    }

    public void SelectNext(int step = 1)
    {
        if (shapes.Count == 0) return;
        int i = selected != null ? shapes.IndexOf(selected) : -1;
        Select(shapes[((i + step) % shapes.Count + shapes.Count) % shapes.Count]);
        StartCoroutine(selected.Flash());
        DebugPanel.SetAction("selected " + selected.Id);
    }

    public ShapeObject Find(string id) =>
        shapes.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The shape the user is looking at (MRTK gaze), or null.</summary>
    public ShapeObject GazedShape()
    {
        var target = CoreServices.InputSystem?.GazeProvider?.GazeTarget;
        return target != null ? target.GetComponentInParent<ShapeObject>() : null;
    }

    /// <summary>Target for a command right now: gazed shape (also becomes selected), else selected.</summary>
    public ShapeObject CurrentTarget()
    {
        var g = GazedShape();
        if (g != null) Select(g);
        return selected;
    }

    // ---------------- actions ----------------

    public void Apply(ShapeObject obj, ShapeObject.Action action, float amount = 1f, Color? color = null)
    {
        if (obj == null)
        {
            DebugPanel.SetAction($"{action}: no object (say \"add cube\")");
            return;
        }
        DebugPanel.SetAction($"{obj.Id}: {action}{(amount != 1f ? " x" + amount.ToString("0.#") : "")}");
        obj.Apply(action, amount, color, moveStep, scaleStep, rotateStep); // may report "blocked"
    }

    public void SetSpin(ShapeObject obj, bool spin)
    {
        if (obj == null) return;
        obj.SetSpinning(spin);
        DebugPanel.SetAction($"{obj.Id}: {(spin ? "spinning" : "stopped")}");
    }

    public void StopAllSpinning()
    {
        foreach (var s in shapes) s.SetSpinning(false);
        DebugPanel.SetAction("stopped spinning");
    }

    /// <summary>Arrange all shapes in a row in front of the user (left to right in creation order).</summary>
    public void LineUp()
    {
        if (shapes.Count == 0) return;
        var cam = Camera.main != null ? Camera.main.transform : transform;
        Vector3 fwd = Flat(cam.forward), right = Vector3.Cross(Vector3.up, fwd);
        float gap = 0.04f;
        float total = shapes.Sum(s => s.SizeCm / 100f) + gap * (shapes.Count - 1);
        float distance = Mathf.Clamp(0.45f + total * 0.4f, 0.45f, 1.2f); // farther when the row is long
        Vector3 start = cam.position + fwd * distance + Vector3.down * 0.10f - right * (total / 2f);
        float x = 0f;
        foreach (var s in shapes)
        {
            float w = s.SizeCm / 100f;
            s.transform.position = start + right * (x + w / 2f);
            s.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
            if (s.Body != null) { s.Body.velocity = Vector3.zero; s.Body.angularVelocity = Vector3.zero; }
            x += w + gap;
        }
        DebugPanel.SetAction($"lined up {shapes.Count} shapes");
    }

    public void SetLabelsVisible(bool visible)
    {
        labelsVisible = visible;
        foreach (var s in shapes) s.SetLabelVisible(visible);
        DebugPanel.SetAction(visible ? "names shown" : "names hidden");
    }

    // ---------------- undo ----------------

    [Serializable] class ShapeState
    {
        public string id;
        public Shape shape;
        public Vector3 position, scale, initialScale;
        public Quaternion rotation;
        public Color color, baseColor;
        public bool spinning;
    }

    /// <summary>Remember the whole scene so the next change can be undone.</summary>
    public void SaveUndo()
    {
        undoStack.Add(shapes.Select(s => new ShapeState
        {
            id = s.Id, shape = s.Shape,
            position = s.transform.position, rotation = s.transform.rotation,
            scale = s.transform.localScale, initialScale = s.InitialScale,
            color = s.CurrentColor, baseColor = s.BaseColor, spinning = s.Spinning,
        }).ToList());
        if (undoStack.Count > maxUndo) undoStack.RemoveAt(0);
    }

    public void Undo()
    {
        if (undoStack.Count == 0) { DebugPanel.SetAction("nothing to undo"); return; }
        var state = undoStack[undoStack.Count - 1];
        undoStack.RemoveAt(undoStack.Count - 1);
        string selectedId = selected != null ? selected.Id : null;

        foreach (var s in shapes) Destroy(s.gameObject);
        shapes.Clear();
        selected = null;
        foreach (var st in state) Spawn(st);
        Select(Find(selectedId) ?? shapes.LastOrDefault());
        DebugPanel.SetAction($"undo ({undoStack.Count} left)");
    }

    // ---------------- placement helpers ----------------

    static Vector3 CamForward() => Camera.main != null ? Camera.main.transform.forward : Vector3.forward;
    static Vector3 Flat(Vector3 v) { v.y = 0; return v.sqrMagnitude < 1e-4f ? Vector3.forward : v.normalized; }

    /// <summary>Spot ~45 cm in front of the user that does not overlap other shapes.</summary>
    Vector3 FreeSpotInFront()
    {
        var cam = Camera.main != null ? Camera.main.transform : transform;
        Vector3 fwd = Flat(cam.forward);
        Vector3 right = Vector3.Cross(Vector3.up, fwd);
        Vector3 center = cam.position + fwd * 0.45f + Vector3.down * 0.10f;
        float[] offsets = { 0f, 0.15f, -0.15f, 0.30f, -0.30f };
        float[] heights = { 0f, 0.15f, -0.15f };
        foreach (var h in heights)
            foreach (var o in offsets)
            {
                Vector3 p = center + right * o + Vector3.up * h;
                if (!Physics.CheckSphere(p, 0.07f, ~0, QueryTriggerInteraction.Ignore) &&
                    shapes.All(s => Vector3.Distance(s.transform.position, p) > 0.12f)) return p;
            }
        return center + fwd * 0.1f * shapes.Count;
    }

    // ---------------- scene state for the LLM ----------------

    [Serializable] class ShapeInfo
    {
        public string id, shape, color;
        public int size_cm, right_cm, up_cm, forward_cm, yaw_deg;
        public bool spinning;
    }
    [Serializable] class SceneState
    {
        public string selected;
        public string looking_at;
        public ShapeInfo[] objects;
    }

    /// <summary>
    /// JSON of all shapes with positions relative to the user's head
    /// (right/up/forward in cm), so the LLM can resolve "the red one", "the one on the left", etc.
    /// </summary>
    public string SceneJson()
    {
        var cam = Camera.main != null ? Camera.main.transform : transform;
        Vector3 fwd = Flat(cam.forward), right = Vector3.Cross(Vector3.up, fwd);
        var g = GazedShape();
        var state = new SceneState
        {
            selected = selected != null ? selected.Id : "",
            looking_at = g != null ? g.Id : "",
            objects = shapes.Select(s =>
            {
                Vector3 d = s.transform.position - cam.position;
                return new ShapeInfo
                {
                    id = s.Id,
                    shape = s.Shape.ToString(),
                    color = "#" + ColorUtility.ToHtmlStringRGB(s.CurrentColor),
                    size_cm = Mathf.RoundToInt(s.SizeCm),
                    right_cm = Mathf.RoundToInt(Vector3.Dot(d, right) * 100f),
                    up_cm = Mathf.RoundToInt(d.y * 100f),
                    forward_cm = Mathf.RoundToInt(Vector3.Dot(d, fwd) * 100f),
                    yaw_deg = Mathf.RoundToInt(s.transform.eulerAngles.y),
                    spinning = s.Spinning,
                };
            }).ToArray(),
        };
        return JsonUtility.ToJson(state);
    }
}
