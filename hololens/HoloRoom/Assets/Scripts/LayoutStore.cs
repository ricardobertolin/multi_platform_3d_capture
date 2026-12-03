using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.MixedReality.OpenXR;
using Microsoft.MixedReality.Toolkit;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;
using TrackingState = UnityEngine.XR.ARSubsystems.TrackingState;

/// <summary>
/// Saves the furniture layout so it is still in the same place of the real room when the app is opened again.
///  - A spatial anchor (HoloLens world-locked point, persisted by the OpenXR anchor store) is created on the floor;
///    the pieces are stored relative to it in a JSON file (LocalState/layouts/&lt;slot&gt;.json).
///  - Slot "auto": saved automatically a few seconds after every change and restored when the app starts.
///  - Slots "1", "2", "3": "save layout two" / "load layout two" to compare alternatives.
/// If the anchor is not found (another room, or the HoloLens lost its map) the layout is not loaded.
/// </summary>
public class LayoutStore : MonoBehaviour
{
    public static LayoutStore Instance { get; private set; }

    public float autoSaveEvery = 3f;
    public float locateTimeout = 12f;

    const string AnchorPrefix = "holoroom_";

    XRAnchorSubsystem anchors;
    XRAnchorStore store;
    readonly Dictionary<TrackableId, XRAnchor> tracked = new Dictionary<TrackableId, XRAnchor>();
    readonly Dictionary<string, TrackableId> slotAnchor = new Dictionary<string, TrackableId>();
    bool busy, autoLoaded;
    string lastAutoSig;

    [Serializable] class Item { public string id, kind, color; public float x, z, yaw; }
    [Serializable] class Layout { public string anchor, saved; public Item[] items; }

    /// <summary>True on the HoloLens (world anchors); false in the editor (layouts saved in world coordinates).</summary>
    public bool AnchorsAvailable => store != null;

    void Awake() => Instance = this;

    static string Dir => Path.Combine(Application.persistentDataPath, "layouts");
    static string PathFor(string slot) => Path.Combine(Dir, slot + ".json");

    IEnumerator Start()
    {
        // XR may need a moment before its subsystems exist
        for (int i = 0; i < 20 && anchors == null; i++)
        {
            var loader = XRGeneralSettings.Instance != null && XRGeneralSettings.Instance.Manager != null
                ? XRGeneralSettings.Instance.Manager.activeLoader : null;
            anchors = loader != null ? loader.GetLoadedSubsystem<XRAnchorSubsystem>() : null;
            if (anchors == null) yield return new WaitForSeconds(0.5f);
        }
        if (anchors != null)
        {
            if (!anchors.running) anchors.Start();
            var task = XRAnchorStore.LoadAnchorStoreAsync(anchors);
            while (!task.IsCompleted) yield return null;
            store = task.Exception == null ? task.Result : null;
            Debug.Log(store != null
                ? $"[CubeVoice] Anchor store loaded: {store.PersistedAnchorNames.Count} saved anchors ({string.Join(", ", store.PersistedAnchorNames)})"
                : "[CubeVoice] Anchor store NOT available " + task.Exception?.GetBaseException().Message);
        }
        else Debug.Log("[CubeVoice] No anchor subsystem (editor?): layouts saved in world coordinates");

        // restore the last layout (let the floor be found first)
        yield return new WaitForSeconds(2f);
        if (File.Exists(PathFor("auto"))) yield return LoadRoutine("auto", true);
        lastAutoSig = Signature();

        while (true)
        {
            yield return new WaitForSeconds(autoSaveEvery);
            if (busy) continue;
            string sig = Signature();
            if (sig == lastAutoSig) continue;
            // never erase a saved layout that could not be located yet with an empty room
            if (RoomManager.Instance.Pieces.Count == 0 && !autoLoaded && HasItems("auto")) { lastAutoSig = sig; continue; }
            yield return SaveRoutine("auto", true);
            lastAutoSig = sig;
        }
    }

    void Update()
    {
        if (anchors == null || !anchors.running) return;
        using (var ch = anchors.GetChanges(Allocator.Temp))
        {
            foreach (var a in ch.added) tracked[a.trackableId] = a;
            foreach (var a in ch.updated) tracked[a.trackableId] = a;
            foreach (var id in ch.removed) tracked.Remove(id);
        }
    }

    // ---------------- public ----------------

    public void Save(string slot) { if (!busy) StartCoroutine(SaveRoutine(slot, false)); }
    public void Load(string slot) { if (!busy) StartCoroutine(LoadRoutine(slot, false)); }

    public static bool Exists(string slot) => File.Exists(PathFor(slot));

    // ---------------- save ----------------

    IEnumerator SaveRoutine(string slot, bool silent)
    {
        busy = true;
        var room = RoomManager.Instance;
        string anchorName = "";
        Pose anchorPose = new Pose(Vector3.zero, Quaternion.identity);

        if (store != null)
        {
            anchorName = AnchorPrefix + slot;
            if (!(slotAnchor.TryGetValue(slot, out var id) && TryGetWorldPose(id, out anchorPose)))
            {
                // new anchor on the floor under you
                var head = Camera.main.transform;
                Vector3 fwd = head.forward; fwd.y = 0; if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                var world = new Pose(new Vector3(head.position.x, room.FloorY, head.position.z), Quaternion.LookRotation(fwd.normalized));
                if (!anchors.TryAddAnchor(ToSession(world), out var anchor))
                {
                    if (!silent) DebugPanel.SetAction("could not create the layout anchor");
                    busy = false; yield break;
                }
                id = anchor.trackableId;
                tracked[id] = anchor;
                float t0 = Time.time;
                while (Time.time - t0 < 3f && !(tracked.TryGetValue(id, out var ta) && ta.trackingState == TrackingState.Tracking)) yield return null;

                if (store.PersistedAnchorNames.Contains(anchorName)) store.UnpersistAnchor(anchorName);
                bool ok = false;
                for (int i = 0; i < 10 && !ok; i++)
                {
                    ok = store.TryPersistAnchor(id, anchorName);
                    if (!ok) yield return new WaitForSeconds(0.3f);
                }
                if (!ok)
                {
                    Debug.LogWarning("[CubeVoice] could not persist anchor " + anchorName);
                    if (!silent) DebugPanel.SetAction("could not save the layout anchor - try again");
                    busy = false; yield break;
                }
                if (slotAnchor.TryGetValue(slot, out var oldId) && oldId != id) anchors.TryRemoveAnchor(oldId);
                slotAnchor[slot] = id;
                if (!TryGetWorldPose(id, out anchorPose)) anchorPose = world;
                Debug.Log($"[CubeVoice] new anchor {anchorName} at {anchorPose.position}");
            }
        }

        Quaternion inv = Quaternion.Inverse(YawOnly(anchorPose.rotation));
        float anchorYaw = YawOnly(anchorPose.rotation).eulerAngles.y;
        var layout = new Layout
        {
            anchor = anchorName,
            saved = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            items = room.Pieces.Select(p =>
            {
                Vector3 local = inv * (p.transform.position - anchorPose.position);
                return new Item
                {
                    id = p.Id, kind = p.Def.kind.ToString(), color = "#" + ColorUtility.ToHtmlStringRGB(p.MainColor),
                    x = local.x, z = local.z, yaw = Mathf.DeltaAngle(anchorYaw, p.transform.eulerAngles.y),
                };
            }).ToArray(),
        };
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(PathFor(slot), JsonUtility.ToJson(layout, true), Encoding.UTF8);
            if (!silent) DebugPanel.SetAction($"layout {slot} saved ({layout.items.Length} pieces)");
            if (!silent) Debug.Log($"[CubeVoice] layout {slot} saved: {layout.items.Length} pieces");
        }
        catch (Exception e) { DebugPanel.SetAction("save failed: " + e.Message); }
        busy = false;
    }

    // ---------------- load ----------------

    IEnumerator LoadRoutine(string slot, bool auto)
    {
        busy = true;
        Layout layout = null;
        try { if (File.Exists(PathFor(slot))) layout = JsonUtility.FromJson<Layout>(File.ReadAllText(PathFor(slot))); }
        catch (Exception e) { Debug.LogWarning("[CubeVoice] bad layout file: " + e.Message); }
        if (layout == null || layout.items == null)
        {
            if (!auto) DebugPanel.SetAction($"no layout {slot} saved yet (say \"save layout{SlotWord(slot)}\")");
            busy = false; yield break;
        }

        Pose anchorPose = new Pose(Vector3.zero, Quaternion.identity);
        if (!string.IsNullOrEmpty(layout.anchor))
        {
            if (store == null) { DebugPanel.SetAction("spatial anchors not available"); busy = false; yield break; }
            if (!slotAnchor.TryGetValue(slot, out var id))
            {
                if (!store.PersistedAnchorNames.Contains(layout.anchor))
                {
                    DebugPanel.SetAction($"layout {slot}: its anchor was lost - save it again");
                    busy = false; yield break;
                }
                id = store.LoadAnchor(layout.anchor);
                if (id == TrackableId.invalidId) { DebugPanel.SetAction($"layout {slot}: anchor failed to load"); busy = false; yield break; }
                slotAnchor[slot] = id;
            }
            DebugPanel.SetAction($"locating layout {slot}... look around the room");
            float t0 = Time.time;
            while (Time.time - t0 < locateTimeout && !(tracked.TryGetValue(id, out var a) && a.trackingState == TrackingState.Tracking))
                yield return null;
            if (!TryGetWorldPose(id, out anchorPose))
            {
                DebugPanel.SetAction($"layout {slot} NOT FOUND here - same room? walk around and say \"load layout{SlotWord(slot)}\"");
                busy = false; yield break;
            }
        }

        var rot = YawOnly(anchorPose.rotation);
        float anchorYaw = rot.eulerAngles.y;
        var states = new List<RoomManager.State>();
        foreach (var it in layout.items)
        {
            if (!Enum.TryParse(it.kind, out FurnitureCatalog.Kind kind) || !FurnitureCatalog.Defs.ContainsKey(kind)) continue;
            var def = FurnitureCatalog.Defs[kind];
            states.Add(new RoomManager.State
            {
                id = it.id, kind = kind,
                position = anchorPose.position + rot * new Vector3(it.x, 0, it.z),
                yaw = anchorYaw + it.yaw,
                color = ColorUtility.TryParseHtmlString(it.color, out var c) ? c : def.color,
            });
        }
        var room = RoomManager.Instance;
        if (room.Pieces.Count > 0) room.SaveUndo();
        room.Replace(states);
        if (auto) autoLoaded = true;
        // the restored layout must not trigger an immediate autosave
        lastAutoSig = Signature();
        DebugPanel.SetAction(auto ? $"restored your last layout ({states.Count} pieces, saved {layout.saved})"
                                  : $"layout {slot} loaded ({states.Count} pieces, saved {layout.saved})");
        Debug.Log($"[CubeVoice] layout {slot} loaded: {states.Count} pieces");
        busy = false;
    }

    // ---------------- helpers ----------------

    bool HasItems(string slot)
    {
        try { return File.Exists(PathFor(slot)) && (JsonUtility.FromJson<Layout>(File.ReadAllText(PathFor(slot)))?.items?.Length ?? 0) > 0; }
        catch { return false; }
    }

    static string SlotWord(string slot) => slot == "2" ? " two" : slot == "3" ? " three" : "";

    bool TryGetWorldPose(TrackableId id, out Pose pose)
    {
        pose = default;
        if (!tracked.TryGetValue(id, out var a) || a.trackingState != TrackingState.Tracking) return false;
        var ps = MixedRealityPlayspace.Transform;
        pose = ps != null ? new Pose(ps.TransformPoint(a.pose.position), ps.rotation * a.pose.rotation) : a.pose;
        return true;
    }

    static Pose ToSession(Pose world)
    {
        var ps = MixedRealityPlayspace.Transform;
        if (ps == null) return world;
        return new Pose(ps.InverseTransformPoint(world.position), Quaternion.Inverse(ps.rotation) * world.rotation);
    }

    static Quaternion YawOnly(Quaternion q) => Quaternion.Euler(0, q.eulerAngles.y, 0);

    static string Signature()
    {
        var sb = new StringBuilder();
        foreach (var p in RoomManager.Instance.Pieces)
        {
            var pos = p.transform.position;
            sb.Append(p.Id).Append(Mathf.RoundToInt(pos.x * 100)).Append(',').Append(Mathf.RoundToInt(pos.z * 100))
              .Append(',').Append(Mathf.RoundToInt(p.transform.eulerAngles.y)).Append(ColorUtility.ToHtmlStringRGB(p.MainColor)).Append(';');
        }
        return sb.ToString();
    }
}
