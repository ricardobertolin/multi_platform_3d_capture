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
    public int columns = 3;


    void Start()
    {
        var scan = ScanManager.Instance;
        if (buttonPrefab == null || scan == null) { Debug.LogWarning("[CubeVoice] Hand menu: missing prefab or ScanManager"); return; }


        var items = new (string label, Action onClick)[]
        {
            ("Start",     scan.StartScan),
            ("Pause",     scan.TogglePause),
            ("Finish",    scan.FinishScan),
            ("Photo",     scan.TakePhotoNow),
            ("Coverage",  scan.ToggleCoverage),
            ("Path",      scan.TogglePath),
            ("Guide",     scan.ToggleGuide),
            ("Skip",      scan.SkipMissing),
            ("Hands",     scan.ToggleHands),
            ("Help",      () => HelpPanel.ToggleOpen()),
            ("Cancel",    scan.CancelScan),
        };

        // Wrist menu: palm up -> MENU button below the wrist; touch it or look at it to open the buttons.
        var wm = gameObject.AddComponent<WristMenu>();
        wm.buttonPrefab = buttonPrefab;
        wm.spacing = spacing;
        wm.columns = columns;
        wm.SetItems(new System.Collections.Generic.List<(string label, Action onClick)>(items));
            }
}
