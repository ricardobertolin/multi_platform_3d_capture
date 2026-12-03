using System;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

/// <summary>
/// Base of every game in HoloPlay. A game is a GameObject that PlayRoom shows/hides; it brings its own voice
/// commands, hand-menu buttons and help text. The game's transform is its "table": +Z points away from the user,
/// y = 0 is the surface it stands on. A grab bar (CreateMoveHandle) lets the user move/turn the whole game.
/// </summary>
public abstract class PlayGame : MonoBehaviour
{
    public Material material;      // lit MRTK Standard (tinted per part)
    public Material unlitMaterial; // flat colors (highlights, handle)

    public abstract string Title { get; }
    public abstract string Description { get; }
    /// <summary>Default placement: distance in front of the eyes and height below them (m).</summary>
    public virtual float PlaceDistance => 0.55f;
    public virtual float PlaceBelowEyes => 0.45f;

    public abstract IEnumerable<(string phrase, Action action)> Commands();
    public abstract IEnumerable<(string label, Action action)> MenuItems();
    public abstract string HelpEn { get; }
    public abstract string HelpPt { get; }

    public virtual void OnOpen() { }
    public virtual void OnClose() { }

    /// <summary>Line of status shown on the debug panel.</summary>
    protected static void Status(string s, DebugPanel.Status st = DebugPanel.Status.Idle) => DebugPanel.SetAssistant(s, st);

    // ---------------- placement ----------------

    public virtual void PlaceInFront()
    {
        var head = Camera.main.transform;
        Vector3 fwd = head.forward; fwd.y = 0;
        fwd = fwd.sqrMagnitude < 1e-4f ? Vector3.forward : fwd.normalized;
        transform.SetPositionAndRotation(head.position + fwd * PlaceDistance + Vector3.down * PlaceBelowEyes, Quaternion.LookRotation(fwd));
    }

    /// <summary>Put the game on a real horizontal surface (table, floor), facing the user.</summary>
    public virtual void PlaceOn(Vector3 point)
    {
        var head = Camera.main.transform;
        Vector3 fwd = point - head.position; fwd.y = 0;
        fwd = fwd.sqrMagnitude < 1e-4f ? Vector3.forward : fwd.normalized;
        transform.SetPositionAndRotation(point + Vector3.up * 0.003f, Quaternion.LookRotation(fwd));
    }

    // ---------------- helpers for building the game ----------------

    /// <summary>A bar the user can grab (near or with the hand ray) to move and turn the whole game; it stays level.</summary>
    protected GameObject CreateMoveHandle(Vector3 localPos, Vector3 size)
    {
        var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
        bar.name = "Move handle";
        bar.transform.SetParent(transform, false);
        bar.transform.localPosition = localPos;
        bar.transform.localScale = size;
        var r = bar.GetComponent<Renderer>();
        r.sharedMaterial = unlitMaterial;
        r.material.color = new Color(0.25f, 0.75f, 1f);
        bar.AddComponent<NearInteractionGrabbable>();
        var manip = bar.AddComponent<ObjectManipulator>();
        manip.HostTransform = transform;
        manip.TwoHandedManipulationType = TransformFlags.Move | TransformFlags.Rotate;
        var rot = bar.AddComponent<RotationAxisConstraint>();
        rot.ConstraintOnRotation = AxisFlags.XAxis | AxisFlags.ZAxis;
        manip.OnManipulationStarted.AddListener(_ => r.material.color = new Color(1f, 0.85f, 0.2f));
        manip.OnManipulationEnded.AddListener(_ =>
        {
            r.material.color = new Color(0.25f, 0.75f, 1f);
            transform.rotation = Quaternion.Euler(0, transform.eulerAngles.y, 0);
        });
        var label = Text(bar.transform.parent, "grab to move", localPos + new Vector3(0, size.y / 2 + 0.004f, 0), 0.0022f, new Color(0.6f, 0.9f, 1f));
        label.transform.localRotation = Quaternion.Euler(90, 0, 0);
        return bar;
    }

    protected GameObject Box(Transform parent, string name, Vector3 center, Vector3 size, Color color, bool collider = false, bool lit = true)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        if (!collider) Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = center;
        go.transform.localScale = size;
        var r = go.GetComponent<Renderer>();
        r.sharedMaterial = lit ? material : unlitMaterial;
        r.material.color = color;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return go;
    }

    protected static TextMesh Text(Transform parent, string text, Vector3 localPos, float size, Color color, TextAnchor anchor = TextAnchor.MiddleCenter)
    {
        var go = new GameObject("text");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        var tm = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        tm.font = font;
        go.GetComponent<MeshRenderer>().sharedMaterial = font.material; // font material: never white boxes
        tm.fontSize = 48;
        tm.characterSize = size;
        tm.anchor = anchor;
        tm.alignment = TextAlignment.Center;
        tm.richText = true;
        tm.color = color;
        tm.text = text;
        return tm;
    }
}
