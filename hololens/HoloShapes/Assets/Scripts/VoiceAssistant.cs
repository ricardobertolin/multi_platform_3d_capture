using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Free-speech assistant (Portuguese or English).
/// Flow: VoiceCommands hears "assistant" -> StartListening() records one phrase
/// (NativeMicRecorder: AudioGraph on HoloLens, stops after ~1 s of silence) -> WAV + the current
/// scene (X-Scene header, base64 JSON of all shapes) are POSTed to the PC voice server
/// (VoiceServer/server.py: Whisper + Claude, profile chosen by the X-App header) -> returned
/// actions are applied through ShapeManager. Every stage is shown on the debug panel.
/// </summary>
[RequireComponent(typeof(ShapeManager), typeof(VoiceCommands))]
public class VoiceAssistant : MonoBehaviour
{
    [Tooltip("Voice server on the PC (same Wi-Fi as the HoloLens). Port 8765.")]
    public string serverUrl = "http://192.168.100.194:8765";
    [Tooltip("Server profile (prompt + action schema) to use: VoiceServer/profiles/<name>.py")]
    public string appProfile = "shapes";

    [Tooltip("Maximum recording length in seconds.")]
    public int maxSeconds = 8;
    [Tooltip("Seconds of silence that end the phrase.")]
    public float silenceToStop = 1.0f;
    [Tooltip("Give up if no speech starts within this many seconds.")]
    public float waitForSpeech = 4f;
    [Tooltip("Microphone level (RMS) that counts as speech.")]
    public float speechThreshold = 0.01f;

    ShapeManager manager;
    VoiceCommands commands;
    bool busy;
    bool? serverWasOk;

    void Awake()
    {
        manager = GetComponent<ShapeManager>();
        commands = GetComponent<VoiceCommands>();
    }

    IEnumerator Start()
    {
        // Check the PC voice server every 10 s and show the result on the debug panel
        // ("PC: ok 35 ms" / "PC: UNREACHABLE ..."), so network problems show up before you speak.
        while (true)
        {
            if (!busy)
            {
                float t0 = Time.realtimeSinceStartup;
                using (var req = UnityWebRequest.Get(serverUrl.TrimEnd('/') + "/health"))
                {
                    req.timeout = 4;
                    yield return req.SendWebRequest();
                    int ms = Mathf.RoundToInt((Time.realtimeSinceStartup - t0) * 1000f);
                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        DebugPanel.SetServerStatus($"ok {ms} ms");
                        if (serverWasOk != true) Debug.Log($"[CubeVoice] PC server reachable ({ms} ms)");
                        serverWasOk = true;
                    }
                    else
                    {
                        DebugPanel.SetServerStatus($"UNREACHABLE ({req.error})");
                        if (serverWasOk != false) Debug.LogWarning($"[CubeVoice] PC server check failed: {serverUrl} {req.error} after {ms} ms");
                        serverWasOk = false;
                    }
                }
            }
            yield return new WaitForSeconds(10f);
        }
    }

    public void StartListening()
    {
        if (busy) { Debug.Log("[CubeVoice] Assistant busy, ignoring"); return; }
        StartCoroutine(ListenAndSend());
    }

    IEnumerator ListenAndSend()
    {
        busy = true;

        // Snapshot the scene now: positions are relative to where the user looks while asking.
        string sceneJson = manager.SceneJson();

        // Leave the keyword callback before touching the recognizer/mic.
        yield return null;
        commands.PauseKeywords();
        float pauseStart = Time.time;
        while (!commands.KeywordsPaused && Time.time - pauseStart < 2f) yield return null;

        // ---- 1. Record ----
        Status("starting microphone...", DebugPanel.Status.Listening);
        var rec = new NativeMicRecorder();
        rec.Start(maxSeconds);
        float waitStart = Time.time;
        while (!rec.Started && rec.Error == null && Time.time - waitStart < 5f)
        {
            rec.Poll();
            yield return null;
        }
        if (!rec.Started || rec.Error != null)
        {
            string why = rec.Error ?? "microphone did not start in 5 s";
            Debug.LogError("[CubeVoice] Mic failed: " + why);
            rec.Stop();
            commands.ResumeKeywords();
            Status("MIC FAILED: " + why, DebugPanel.Status.Error);
            busy = false;
            yield break;
        }
        Debug.Log($"[CubeVoice] Recording with {rec.Description}");

        float start = Time.time, lastVoice = -1f, peakRms = 0f;
        bool heardSpeech = false;
        while (Time.time - start < maxSeconds)
        {
            rec.Poll();
            if (rec.Error != null) break;
            float rms = rec.Level;
            peakRms = Mathf.Max(peakRms, rms);
            if (rms > speechThreshold) { heardSpeech = true; lastVoice = Time.time; }
            Status($"LISTENING (pt/en) {LevelBar(rms)} {(heardSpeech ? "speech" : "waiting")}", DebugPanel.Status.Listening);
            if (!heardSpeech && Time.time - start > waitForSpeech) break;
            if (heardSpeech && Time.time - lastVoice > silenceToStop) break;
            yield return null;
        }
        rec.Stop();
        commands.ResumeKeywords();
        int rate = rec.SampleRate;
        float[] samples = rec.GetSamples();
        float seconds = samples.Length / (float)Mathf.Max(1, rate);
        Debug.Log($"[CubeVoice] Recorded {seconds:0.0}s, speech={heardSpeech}, peak={peakRms:0.000}" +
                  (rec.Error != null ? ", error " + rec.Error : ""));

        if (!heardSpeech || samples.Length == 0)
        {
            Status($"NOT HEARD: no speech (peak level {peakRms:0.000}). Say \"assistant\" again", DebugPanel.Status.Error);
            busy = false;
            yield break;
        }

        // ---- 2. Send to the PC (Whisper + Claude) ----
        byte[] wav = ToWav(samples, 1, rate);
        Status($"THINKING... sent {seconds:0.0}s of audio", DebugPanel.Status.Thinking);
        Debug.Log($"[CubeVoice] Sending {wav.Length / 1024} KB to {serverUrl}");
        float t0 = Time.realtimeSinceStartup;
        using (var req = new UnityWebRequest(serverUrl.TrimEnd('/') + "/audio", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(wav) { contentType = "audio/wav" };
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("X-App", appProfile);
            req.SetRequestHeader("X-Scene", Convert.ToBase64String(Encoding.UTF8.GetBytes(sceneJson)));
            req.timeout = 45;
            yield return req.SendWebRequest();

            float secs = Time.realtimeSinceStartup - t0;
            if (req.result != UnityWebRequest.Result.Success && string.IsNullOrEmpty(req.downloadHandler.text))
            {
                Debug.LogError($"[CubeVoice] Server unreachable ({serverUrl}): {req.error}");
                Status($"SERVER UNREACHABLE ({req.error}) - is server.py running on the PC?", DebugPanel.Status.Error);
                busy = false;
                yield break;
            }

            AssistantResponse resp;
            try { resp = JsonUtility.FromJson<AssistantResponse>(req.downloadHandler.text); }
            catch (Exception e)
            {
                Debug.LogError("[CubeVoice] Bad server response: " + e.Message);
                Status("BAD RESPONSE from server", DebugPanel.Status.Error);
                busy = false;
                yield break;
            }
            if (!string.IsNullOrEmpty(resp.error))
            {
                Debug.LogError("[CubeVoice] Server error: " + resp.error);
                Status("SERVER ERROR: " + resp.error, DebugPanel.Status.Error);
                busy = false;
                yield break;
            }

            // ---- 3. Show what was understood and apply it ----
            int n = resp.actions?.Length ?? 0;
            Debug.Log($"[CubeVoice] Assistant [{resp.language}] \"{resp.transcript}\" -> {n} actions in {secs:0.0}s");
            DebugPanel.SetHeard(string.IsNullOrEmpty(resp.transcript)
                ? "(nothing intelligible)"
                : $"[{resp.language}] \"{resp.transcript}\"");
            if (n > 0)
            {
                var names = new List<string>();
                foreach (var a in resp.actions) names.Add(Describe(a));
                Status($"UNDERSTOOD: {string.Join(", ", names)} - {resp.reply} ({secs:0.0}s)", DebugPanel.Status.Done);
            }
            else
            {
                Status($"NOT UNDERSTOOD as a command: {resp.reply} ({secs:0.0}s)", DebugPanel.Status.Error);
            }

            if (resp.actions != null && resp.actions.Length > 0)
            {
                // One undo step for the whole request ("undo" itself must not save a new step).
                if (Array.Exists(resp.actions, x => x.action != "Undo" && x.action != "Help")) manager.SaveUndo();
                var lastCreated = new List<ShapeObject>();
                foreach (var a in resp.actions)
                {
                    Execute(a, lastCreated, resp.language);
                    yield return new WaitForSeconds(0.2f);
                }
            }
        }
        busy = false;
    }

    /// <summary>Run one action from the server. "new" targets = shapes made by the latest Create.</summary>
    void Execute(AssistantAction a, List<ShapeObject> lastCreated, string language)
    {
        Color? color = null;
        if (!string.IsNullOrEmpty(a.color) && ColorUtility.TryParseHtmlString(a.color, out var parsed)) color = parsed;

        // Actions without a target.
        switch (a.action)
        {
            case "Undo":
                int times = Mathf.Clamp(Mathf.RoundToInt(a.amount <= 0 ? 1 : a.amount), 1, 10);
                for (int i = 0; i < times; i++) manager.Undo();
                return;
            case "LineUp": manager.LineUp(); return;
            case "Help": HelpPanel.Show(language == "pt"); return;
        }

        if (a.action == "Create")
        {
            if (!Enum.TryParse(a.shape, true, out ShapeManager.Shape shape)) shape = ShapeManager.Shape.Cube;
            int count = Mathf.Clamp(Mathf.RoundToInt(a.amount <= 0 ? 1 : a.amount), 1, 10);
            lastCreated.Clear();
            for (int i = 0; i < count; i++)
            {
                var obj = manager.Create(shape, color);
                if (obj != null) lastCreated.Add(obj);
            }
            return;
        }

        var targets = ResolveTargets(a.target, lastCreated);
        if (targets.Count == 0)
        {
            Debug.LogWarning($"[CubeVoice] {a.action}: target '{a.target}' not found");
            return;
        }

        switch (a.action)
        {
            case "Remove":
                if (a.target == "all") manager.RemoveAll();
                else foreach (var t in targets) manager.Remove(t);
                break;
            case "Select":
                manager.Select(targets[targets.Count - 1]);
                StartCoroutine(targets[targets.Count - 1].Flash());
                break;
            case "Duplicate":
                var copies = new List<ShapeObject>();
                foreach (var t in targets)
                {
                    var c = manager.Duplicate(t);
                    if (c != null) copies.Add(c);
                }
                lastCreated.Clear();
                lastCreated.AddRange(copies); // "new" now refers to the copies
                break;
            case "Spin":
                foreach (var t in targets) manager.SetSpin(t, true);
                break;
            case "Stop":
                foreach (var t in targets) manager.SetSpin(t, false);
                break;
            default:
                if (Enum.TryParse(a.action, out ShapeObject.Action act))
                    foreach (var t in targets) manager.Apply(t, act, a.amount <= 0 ? 1f : a.amount, color);
                else Debug.LogWarning("[CubeVoice] Unknown action from server: " + a.action);
                break;
        }
    }

    List<ShapeObject> ResolveTargets(string target, List<ShapeObject> lastCreated)
    {
        var list = new List<ShapeObject>();
        if (string.IsNullOrEmpty(target) || target == "selected")
        {
            if (manager.Selected != null) list.Add(manager.Selected);
        }
        else if (target == "all") list.AddRange(manager.Shapes);
        else if (target == "new") list.AddRange(lastCreated.FindAll(s => s != null));
        else
        {
            foreach (var id in target.Split(','))
            {
                var s = manager.Find(id.Trim());
                if (s != null) list.Add(s);
            }
        }
        return list;
    }

    static string Describe(AssistantAction a)
    {
        var sb = new StringBuilder(a.action);
        if (a.action == "Create") sb.Append(' ').Append(a.shape);
        else if (!string.IsNullOrEmpty(a.target) && a.target != "selected") sb.Append(' ').Append(a.target);
        if (!string.IsNullOrEmpty(a.color)) sb.Append(' ').Append(a.color);
        else if (a.amount > 0 && a.amount != 1f) sb.Append(" x").Append(a.amount.ToString("0.#"));
        return sb.ToString();
    }

    static string LevelBar(float rms)
    {
        int bars = Mathf.Clamp(Mathf.RoundToInt(rms / 0.01f), 0, 10);
        return "[" + new string('|', bars) + new string('.', 10 - bars) + "]";
    }

    static void Status(string s, DebugPanel.Status st) => DebugPanel.SetAssistant(s, st);

    static byte[] ToWav(float[] samples, int channels, int rate)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            int dataBytes = samples.Length * 2;
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + dataBytes);
            w.Write(new[] { 'W', 'A', 'V', 'E' });
            w.Write(new[] { 'f', 'm', 't', ' ' }); w.Write(16); w.Write((short)1);
            w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2);
            w.Write((short)(channels * 2)); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(dataBytes);
            foreach (var s in samples) w.Write((short)(Mathf.Clamp(s, -1f, 1f) * short.MaxValue));
            return ms.ToArray();
        }
    }

    [Serializable] class AssistantAction
    {
        public string action;
        public string target;
        public string shape;
        public float amount;
        public string color;
    }
    [Serializable] class AssistantResponse
    {
        public string transcript;
        public string language;
        public AssistantAction[] actions;
        public string reply;
        public string error;
    }
}
