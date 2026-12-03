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
    public float spacing = 0.034f;
    public int columns = 4;


    void Start()
    {
        var vision = VisionManager.Instance;
        if (buttonPrefab == null || vision == null) { Debug.LogWarning("[CubeVoice] Hand menu: missing prefab or VisionManager"); return; }


        var items = new (string label, Action onClick)[]
        {
            ("Identify",  vision.IdentifyNow),
            ("Ask",       vision.AskNow),
            ("Help",      () => HelpPanel.ToggleOpen()),
            ("Ask label", vision.AskSelected),
            ("Describe",  vision.Describe),
            ("More",      vision.TellMeMore),
            ("Voice",     vision.ToggleVoice),
            ("Wrong",     vision.WrongNow),
            ("Correct",   vision.ConfirmNow),
            ("Remove",    vision.RemoveTargetLabel),
            ("Clear all", vision.ClearLabels),
            ("PT / EN",   vision.ToggleLanguage),
            ("Ring",      vision.ToggleReticle),
            ("Mesh",      vision.ToggleMesh),
            ("Hands",     vision.ToggleHands),
            ("Forget photos", vision.ForgetPhotos),
        };

        // Wrist menu: palm up -> MENU button below the wrist; touch it or look at it to open the buttons.
        var wm = gameObject.AddComponent<WristMenu>();
        wm.buttonPrefab = buttonPrefab;
        wm.spacing = spacing;
        wm.columns = columns;
        wm.SetItems(new System.Collections.Generic.List<(string label, Action onClick)>(items));
        wm.ButtonShown += vision.RememberGazeForMenu; // what you looked at before raising the hand
        wm.Closed += vision.ForgetMenuGaze;
    }
}
