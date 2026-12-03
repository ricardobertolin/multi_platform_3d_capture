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
    public int columns = 5;


    void Start()
    {
        var room = RoomManager.Instance;
        var voice = FindObjectOfType<RoomVoice>();
        if (buttonPrefab == null || room == null) { Debug.LogWarning("[CubeVoice] Hand menu: missing prefab or RoomManager"); return; }


        Action Add(FurnitureCatalog.Kind k) => () => { room.SaveUndo(); room.Create(k); };
        Action OnSel(Action<Furniture> a) => () => { room.SaveUndo(); a(room.Selected); };
        var items = new (string label, Action onClick)[]
        {
            ("Sofa",      Add(FurnitureCatalog.Kind.Sofa)),
            ("Armchair",  Add(FurnitureCatalog.Kind.Armchair)),
            ("Coffee tbl", Add(FurnitureCatalog.Kind.CoffeeTable)),
            ("Table",     Add(FurnitureCatalog.Kind.DiningTable)),
            ("Chair",     Add(FurnitureCatalog.Kind.Chair)),
            ("Bed",       Add(FurnitureCatalog.Kind.Bed)),
            ("Wardrobe",  Add(FurnitureCatalog.Kind.Wardrobe)),
            ("Shelf",     Add(FurnitureCatalog.Kind.Bookshelf)),
            ("TV",        Add(FurnitureCatalog.Kind.TvStand)),
            ("Desk",      Add(FurnitureCatalog.Kind.Desk)),
            ("Lamp",      Add(FurnitureCatalog.Kind.FloorLamp)),
            ("Rug",       Add(FurnitureCatalog.Kind.Rug)),
            ("Plant",     Add(FurnitureCatalog.Kind.Plant)),
            ("Rotate",    OnSel(f => room.Rotate(f, 90f))),
            ("To wall",   OnSel(f => room.AgainstWall(f, "back"))),
            ("Duplicate", OnSel(f => room.Duplicate(f))),
            ("Remove",    OnSel(f => room.Remove(f))),
            ("Undo",      room.Undo),
            ("Save",      () => LayoutStore.Instance?.Save("1")),
            ("Load",      () => LayoutStore.Instance?.Load("1")),
            ("Walls",     () => { var p = RoomPlanes.Instance; if (p == null) return; p.SetOutlinesVisible(!p.OutlinesVisible); DebugPanel.SetAction(room.RoomReport()); }),
            ("Assistant", () => { if (voice != null) voice.StartAssistant(); }),
            ("Help",      () => HelpPanel.ToggleOpen()),
        };

        // Wrist menu: palm up -> MENU button below the wrist; touch it or look at it to open the buttons.
        var wm = gameObject.AddComponent<WristMenu>();
        wm.buttonPrefab = buttonPrefab;
        wm.spacing = spacing;
        wm.columns = columns;
        wm.SetItems(new System.Collections.Generic.List<(string label, Action onClick)>(items));
            }
}
