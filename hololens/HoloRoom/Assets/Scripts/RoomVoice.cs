using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_EDITOR_WIN || UNITY_WSA
using UnityEngine.Windows.Speech;
#endif

/// <summary>
/// Voice for HoloRoom:
///  - fixed English keywords on the HoloLens ("add sofa", "rotate", "against the wall", ...); they act on the piece you
///    look at, otherwise on the selected one,
///  - "assistant" + free speech in Portuguese or English: recorded, sent to the PC (VoiceServer, profile "room") with the
///    furniture + distances to the real walls; Claude answers with actions that are executed here.
/// </summary>
[RequireComponent(typeof(RoomManager))]
public class RoomVoice : MonoBehaviour
{
    public string serverUrl = "http://192.168.100.194:8765";
    public float speechThreshold = 0.01f;
    public int maxSeconds = 10;
    public float silenceToStop = 1.2f;
    public float waitForSpeech = 4f;

    RoomManager room;
    Dictionary<string, Action> phrases;
    bool busy;
    bool? serverWasOk;
    float nextSpeechCheck;
    bool pausedForRecording;

#if UNITY_EDITOR_WIN || UNITY_WSA
    KeywordRecognizer recognizer;
#endif

    void Awake() => room = GetComponent<RoomManager>();

    void Start()
    {
        phrases = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in FurnitureCatalog.Defs.Values)
        {
            var kind = def.kind;
            phrases["add " + def.name] = () => { room.SaveUndo(); room.Create(kind); };
        }
        void On(string p, Action a) => phrases[p] = a;
        On("remove this", () => { room.SaveUndo(); room.Remove(room.CurrentTarget()); });
        On("delete this", () => { room.SaveUndo(); room.Remove(room.CurrentTarget()); });
        On("remove all", () => { room.SaveUndo(); room.RemoveAll(); });
        On("duplicate", () => { room.SaveUndo(); room.Duplicate(room.CurrentTarget()); });
        On("undo", room.Undo);
        On("next object", room.SelectNext);
        On("move left", () => { room.SaveUndo(); room.Move(room.CurrentTarget(), "left", 0.25f); });
        On("move right", () => { room.SaveUndo(); room.Move(room.CurrentTarget(), "right", 0.25f); });
        On("closer", () => { room.SaveUndo(); room.Move(room.CurrentTarget(), "closer", 0.25f); });
        On("farther", () => { room.SaveUndo(); room.Move(room.CurrentTarget(), "farther", 0.25f); });
        On("rotate", () => { room.SaveUndo(); room.Rotate(room.CurrentTarget(), 90f); });
        On("rotate left", () => { room.SaveUndo(); room.Rotate(room.CurrentTarget(), -90f); });
        On("turn around", () => { room.SaveUndo(); room.Rotate(room.CurrentTarget(), 180f); });
        On("face me", () => { room.SaveUndo(); room.FaceUser(room.CurrentTarget()); });
        On("against the wall", () => { room.SaveUndo(); room.AgainstWall(room.CurrentTarget(), "back"); });
        // layouts (spatial anchors) - "auto" is saved by itself after every change
        On("save layout", () => LayoutStore.Instance?.Save("1"));
        On("save layout one", () => LayoutStore.Instance?.Save("1"));
        On("save layout two", () => LayoutStore.Instance?.Save("2"));
        On("save layout three", () => LayoutStore.Instance?.Save("3"));
        On("load layout", () => LayoutStore.Instance?.Load("1"));
        On("load layout one", () => LayoutStore.Instance?.Load("1"));
        On("load layout two", () => LayoutStore.Instance?.Load("2"));
        On("load layout three", () => LayoutStore.Instance?.Load("3"));
        // real room (Scene Understanding)
        On("show walls", () => { RoomPlanes.Instance?.SetOutlinesVisible(true); DebugPanel.SetAction(room.RoomReport()); });
        On("hide walls", () => RoomPlanes.Instance?.SetOutlinesVisible(false));
        On("room size", () => DebugPanel.SetAction(room.RoomReport()));
        On("measure room", () => DebugPanel.SetAction(room.RoomReport()));
        On("how big is the room", () => DebugPanel.SetAction(room.RoomReport()));
        On("show names", () => room.SetLabelsVisible(true));
        On("hide names", () => room.SetLabelsVisible(false));
        On("help", () => HelpPanel.Show());
        On("show help", () => HelpPanel.Show());
        On("close help", () => HelpPanel.Hide());
        On("portuguese help", () => HelpPanel.Show(true));
        On("english help", () => HelpPanel.Show(false));
        On("hide debug", () => DebugPanel.Toggle(false));
        On("show debug", () => DebugPanel.Toggle(true));
        On("assistant", StartAssistant);
        StartKeywords();
        StartCoroutine(ServerHealthLoop());
        Status("say \"add sofa\" or \"assistant\" (help: \"help\")", DebugPanel.Status.Idle);
    }

    // ======================= keywords =======================

    void StartKeywords()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        try
        {
            PhraseRecognitionSystem.OnError += code => Debug.LogWarning("[CubeVoice] Speech system error: " + code);
            PhraseRecognitionSystem.OnStatusChanged += s => DebugPanel.SetVoiceStatus(s == SpeechSystemStatus.Running ? "listening" : s.ToString());
            recognizer = new KeywordRecognizer(new List<string>(phrases.Keys).ToArray(), ConfidenceLevel.Low);
            recognizer.OnPhraseRecognized += args =>
            {
                Debug.Log($"[CubeVoice] Heard \"{args.text}\" ({args.confidence})");
                DebugPanel.SetHeard($"\"{args.text}\" ({args.confidence})");
                if (args.text == "remove all" && args.confidence == ConfidenceLevel.Low) return; // destructive: be sure
                if (phrases.TryGetValue(args.text, out var a)) a();
            };
            recognizer.Start();
        }
        catch (Exception e) { DebugPanel.SetVoiceStatus("UNAVAILABLE: " + e.Message); }
#endif
    }

    void Update()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        // The Windows speech system sometimes stops by itself: restart it.
        if (pausedForRecording || recognizer == null || Time.time < nextSpeechCheck) return;
        nextSpeechCheck = Time.time + 2f;
        if (PhraseRecognitionSystem.Status == SpeechSystemStatus.Running && recognizer.IsRunning) return;
        try
        {
            if (PhraseRecognitionSystem.Status != SpeechSystemStatus.Running) PhraseRecognitionSystem.Restart();
            if (!recognizer.IsRunning) recognizer.Start();
            nextSpeechCheck = Time.time + 5f;
        }
        catch (Exception e) { Debug.LogWarning("[CubeVoice] Speech restart failed: " + e.Message); }
#endif
    }

    void PauseKeywords()
    {
        pausedForRecording = true;
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer != null && recognizer.IsRunning) recognizer.Stop();
        if (PhraseRecognitionSystem.Status == SpeechSystemStatus.Running) PhraseRecognitionSystem.Shutdown();
#endif
    }

    void ResumeKeywords()
    {
        pausedForRecording = false;
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (PhraseRecognitionSystem.Status != SpeechSystemStatus.Running) PhraseRecognitionSystem.Restart();
        if (recognizer != null && !recognizer.IsRunning) recognizer.Start();
#endif
    }

    void OnDestroy()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer != null) { if (recognizer.IsRunning) recognizer.Stop(); recognizer.Dispose(); }
#endif
    }

    // ======================= assistant =======================

    public void StartAssistant()
    {
        if (busy) return;
        room.CurrentTarget(); // remember what you look at
        StartCoroutine(Assistant());
    }

    IEnumerator Assistant()
    {
        busy = true;
        string scene = room.SceneJson();
        PauseKeywords();
        var rec = new NativeMicRecorder();
        rec.Start(maxSeconds);
        float t0 = Time.time;
        while (!rec.Started && rec.Error == null && Time.time - t0 < 5f) { rec.Poll(); yield return null; }
        if (!rec.Started || rec.Error != null)
        {
            rec.Stop(); ResumeKeywords();
            Status("MIC FAILED: " + (rec.Error ?? "did not start"), DebugPanel.Status.Error);
            busy = false; yield break;
        }
        float start = Time.time, last = -1f;
        bool heard = false;
        while (Time.time - start < maxSeconds)
        {
            rec.Poll();
            if (rec.Level > speechThreshold) { heard = true; last = Time.time; }
            int bars = Mathf.Clamp(Mathf.RoundToInt(rec.Level / 0.01f), 0, 10);
            Status($"LISTENING (pt/en) [{new string('|', bars)}{new string('.', 10 - bars)}]", DebugPanel.Status.Listening);
            if (!heard && Time.time - start > waitForSpeech) break;
            if (heard && Time.time - last > silenceToStop) break;
            yield return null;
        }
        rec.Stop();
        ResumeKeywords();
        var samples = rec.GetSamples();
        if (!heard || samples.Length == 0) { Status("NOT HEARD - say \"assistant\" again", DebugPanel.Status.Error); busy = false; yield break; }

        Status("THINKING...", DebugPanel.Status.Thinking);
        float tSend = Time.realtimeSinceStartup;
        using (var req = new UnityWebRequest(serverUrl.TrimEnd('/') + "/audio", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(ToWav(samples, rec.SampleRate)) { contentType = "audio/wav" };
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("X-App", "room");
            req.SetRequestHeader("X-Scene", Convert.ToBase64String(Encoding.UTF8.GetBytes(scene)));
            req.timeout = 45;
            yield return req.SendWebRequest();
            float secs = Time.realtimeSinceStartup - tSend;
            if (req.result != UnityWebRequest.Result.Success && string.IsNullOrEmpty(req.downloadHandler.text))
            { Status($"SERVER UNREACHABLE ({req.error})", DebugPanel.Status.Error); busy = false; yield break; }
            Response resp;
            try { resp = JsonUtility.FromJson<Response>(req.downloadHandler.text); }
            catch (Exception e) { Status("BAD RESPONSE: " + e.Message, DebugPanel.Status.Error); busy = false; yield break; }
            if (!string.IsNullOrEmpty(resp.error)) { Status("SERVER ERROR: " + resp.error, DebugPanel.Status.Error); busy = false; yield break; }

            DebugPanel.SetHeard(string.IsNullOrEmpty(resp.transcript) ? "(nothing intelligible)" : $"[{resp.language}] \"{resp.transcript}\"");
            int n = resp.actions?.Length ?? 0;
            Status(n > 0 ? $"OK: {resp.reply} ({secs:0.0}s)" : $"NOT UNDERSTOOD: {resp.reply}", n > 0 ? DebugPanel.Status.Done : DebugPanel.Status.Error);
            if (n > 0)
            {
                room.SaveUndo();
                var created = new List<Furniture>();
                foreach (var a in resp.actions)
                {
                    try { Execute(a, created); }
                    catch (Exception e) { Debug.LogWarning($"[CubeVoice] action {a.action} failed: {e.Message}"); }
                    yield return new WaitForSeconds(0.15f);
                }
            }
        }
        busy = false;
    }

    /// <summary>Run one action from Claude. "new" = pieces created earlier in the same answer.</summary>
    void Execute(Action_ a, List<Furniture> created)
    {
        Color? color = null;
        if (!string.IsNullOrEmpty(a.color) && ColorUtility.TryParseHtmlString(a.color, out var c)) color = c;
        switch (a.action)
        {
            case "Add":
                if (FurnitureCatalog.TryParse(a.kind, out var kind))
                {
                    int count = Mathf.Clamp(Mathf.RoundToInt(a.amount <= 0 ? 1 : a.amount), 1, 8);
                    for (int i = 0; i < count; i++) { var f = room.Create(kind, color); if (f != null) created.Add(f); }
                }
                return;
            case "Undo": room.Undo(); return;
            case "RemoveAll": room.RemoveAll(); return;
            case "Help": HelpPanel.Show(true); return;
            case "SaveLayout": LayoutStore.Instance?.Save(Slot(a.target)); return;
            case "LoadLayout": LayoutStore.Instance?.Load(Slot(a.target)); return;
            case "ShowWalls": RoomPlanes.Instance?.SetOutlinesVisible(a.amount != 0); return;
        }
        var targets = Resolve(a.target, created);
        var reference = Resolve(a.reference, created);
        foreach (var t in targets)
        {
            switch (a.action)
            {
                case "Remove": room.Remove(t); break;
                case "Duplicate": var d = room.Duplicate(t); if (d != null) created.Add(d); break;
                case "Move": room.Move(t, a.side, a.amount <= 0 ? 0.25f : a.amount); break;
                case "Rotate": room.Rotate(t, a.amount == 0 ? 90f : a.amount); break;
                case "FaceUser": room.FaceUser(t); break;
                case "AgainstWall": room.AgainstWall(t, string.IsNullOrEmpty(a.side) ? "back" : a.side); break;
                case "PlaceNear": if (reference.Count > 0) room.PlaceNear(t, reference[0], a.side, Mathf.Max(0f, a.amount)); break;
                case "Color": if (color.HasValue) t.SetColor(color.Value); break;
                case "Select": room.Select(t); break;
            }
        }
    }

    static string Slot(string t)
    {
        t = (t ?? "").Trim().ToLowerInvariant();
        return t == "2" || t == "two" || t == "b" ? "2" : t == "3" || t == "three" || t == "c" ? "3" : "1";
    }

    List<Furniture> Resolve(string target, List<Furniture> created)
    {
        var list = new List<Furniture>();
        if (string.IsNullOrEmpty(target)) return list;
        if (target == "selected") { if (room.Selected != null) list.Add(room.Selected); }
        else if (target == "new") list.AddRange(created);
        else if (target == "all") list.AddRange(room.Pieces);
        else foreach (var id in target.Split(',')) { var f = room.Find(id.Trim()); if (f != null) list.Add(f); }
        return list;
    }

    // ======================= helpers =======================

    IEnumerator ServerHealthLoop()
    {
        while (true)
        {
            if (!busy)
            {
                using (var req = UnityWebRequest.Get(serverUrl.TrimEnd('/') + "/health"))
                {
                    req.timeout = 4;
                    yield return req.SendWebRequest();
                    bool ok = req.result == UnityWebRequest.Result.Success;
                    DebugPanel.SetServerStatus(ok ? "ok" : $"UNREACHABLE ({req.error})");
                    if (serverWasOk != ok && !ok) Debug.LogWarning($"[CubeVoice] PC server check failed: {req.error}");
                    serverWasOk = ok;
                }
            }
            yield return new WaitForSeconds(10f);
        }
    }

    static void Status(string s, DebugPanel.Status st) => DebugPanel.SetAssistant(s, st);

    static byte[] ToWav(float[] samples, int rate)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            int bytes = samples.Length * 2;
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + bytes); w.Write(new[] { 'W', 'A', 'V', 'E' });
            w.Write(new[] { 'f', 'm', 't', ' ' }); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(bytes);
            foreach (var s in samples) w.Write((short)(Mathf.Clamp(s, -1f, 1f) * short.MaxValue));
            return ms.ToArray();
        }
    }

    [Serializable] class Action_ { public string action, target, kind, reference, side, color; public float amount; }
    [Serializable] class Response { public string transcript, language, reply, error; public Action_[] actions; }
}
