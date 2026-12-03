using System;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using Microsoft.MixedReality.Toolkit.Utilities.Solvers;
using UnityEngine;

/// <summary>
/// Menu items of this app, shown by WristMenu: palm facing you -> MENU button below the wrist;
/// touch it with the other hand or look at it ~1 s to open the buttons (stays put until Close).
/// </summary>
public class HandMenu : MonoBehaviour
{
    [Tooltip("MRTK PressableButtonHoloLens2 prefab.")]
    public GameObject buttonPrefab;
    [Tooltip("Button spacing in meters (MRTK buttons are 32 mm).")]
    public float spacing = 0.034f;
    public int columns = 4;

    ShapeManager manager;
    VoiceAssistant assistant;

    void Start()
    {
        manager = ShapeManager.Instance;
        assistant = FindObjectOfType<VoiceAssistant>();
        if (buttonPrefab == null) { Debug.LogWarning("[CubeVoice] Hand menu: no button prefab"); return; }


        var items = new (string label, Action onClick)[]
        {
            ("Help",      () => HelpPanel.ToggleOpen()),
            ("Cube",      () => Add(ShapeManager.Shape.Cube)),
            ("Sphere",    () => Add(ShapeManager.Shape.Sphere)),
            ("Cylinder",  () => Add(ShapeManager.Shape.Cylinder)),
            ("Capsule",   () => Add(ShapeManager.Shape.Capsule)),
            ("Pyramid",   () => Add(ShapeManager.Shape.Pyramid)),
            ("Cone",      () => Add(ShapeManager.Shape.Cone)),
            ("Duplicate", () => { manager.SaveUndo(); manager.Duplicate(manager.Selected); }),
            ("Color",     () => { manager.SaveUndo(); manager.Apply(manager.Selected, ShapeObject.Action.Color); }),
            ("Remove",    () => { manager.SaveUndo(); manager.Remove(manager.Selected); }),
            ("Undo",      () => manager.Undo()),
            ("Line up",   () => { manager.SaveUndo(); manager.LineUp(); }),
            ("Next",      () => manager.SelectNext()),
            ("Spin",      () => { var s = manager.Selected; if (s != null) manager.SetSpin(s, !s.Spinning); }),
            ("Names",     () => ToggleNames()),
            ("Assistant", () => { if (assistant != null) assistant.StartListening(); }),
        };

        // Wrist menu: palm up -> MENU button below the wrist; touch it or look at it to open the buttons.
        var wm = gameObject.AddComponent<WristMenu>();
        wm.buttonPrefab = buttonPrefab;
        wm.spacing = spacing;
        wm.columns = columns;
        wm.SetItems(new System.Collections.Generic.List<(string label, Action onClick)>(items));
            }

    bool namesVisible = true;
    void ToggleNames()
    {
        namesVisible = !namesVisible;
        manager.SetLabelsVisible(namesVisible);
    }

    void Add(ShapeManager.Shape shape)
    {
        manager.SaveUndo();
        manager.Create(shape);
    }
}
