using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_EDITOR_WIN || UNITY_WSA
using UnityEngine.Windows.Speech;
#endif

/// <summary>
/// HoloScan: walk around a room looking at everything and get a colored 3D model of it on the PC.
///
///   "start scan"   opens the camera, starts a new scan on the PC, shows coverage + your path
///   (walk slowly)  a photo is taken automatically whenever you moved/turned enough and your head is steady
///                  room mesh: GREEN = already photographed, RED = still missing; panel shows coverage %
///   "pause scan" / "resume scan", "take photo" (manual), "cancel scan"
///   "finish scan"  sends the room mesh to the PC, which paints it with the photos and saves
///                  VoiceServer\scans\<name>\model.glb (+ model.ply, photos, poses)
/// Geometry comes from the HoloLens spatial mapping (finest level of detail while scanning).
/// </summary>
[RequireComponent(typeof(ScanCamera))]
public class ScanManager : MonoBehaviour
{
    public enum State { Idle, Starting, Scanning, Paused, Finishing }

    public static ScanManager Instance { get; private set; }

    [Tooltip("PC server (VoiceServer, port 8765). build_deploy.ps1 writes this PC's address here.")]
    public string serverUrl = "http://192.168.100.194:8765";

    [Header("Automatic photos")]
    [Tooltip("Take a photo after moving this far (m)...")] public float moveForPhoto = 0.35f;
    [Tooltip("...or turning this much (degrees).")] public float turnForPhoto = 20f;
    [Tooltip("Head must turn slower than this (deg/s) to avoid blurry photos.")] public float maxTurnSpeed = 35f;
    [Tooltip("Minimum seconds between photos.")] public float minInterval = 1.2f;
    [Tooltip("Safety limit of photos per scan.")] public int maxPhotos = 400;

    public State CurrentState { get; private set; } = State.Idle;

    ScanCamera cam;
    CoverageMap coverage;
    PathTrail trail;
    MissingGuide guide;
    HandSkeleton hands;
    string session = "";
    int photos, uploaded, uploadErrors;
    readonly Queue<ScanCamera.Shot> uploadQueue = new Queue<ScanCamera.Shot>();
    Vector3 lastPhotoPos;
    Quaternion lastPhotoRot;
    float lastPhotoTime, steadySince;
    Quaternion prevRot;
    bool showCoverage = true, showPath = true;
    AudioSource clickSource;
    float scanStart;
    Dictionary<string, Action> phrases;
    bool? serverWasOk;

#if UNITY_EDITOR_WIN || UNITY_WSA
    KeywordRecognizer recognizer;
#endif

    void Awake()
    {
        Instance = this;
        cam = GetComponent<ScanCamera>();
        coverage = GetComponent<CoverageMap>();
        trail = GetComponent<PathTrail>();
        guide = GetComponent<MissingGuide>();
    }

    // ======================= public commands (voice + hand menu) =======================

    public void StartScan() { if (CurrentState == State.Idle) StartCoroutine(StartRoutine()); else if (CurrentState == State.Paused) ResumeScan(); }
    public void PauseScan() { if (CurrentState == State.Scanning) { CurrentState = State.Paused; trail.Recording = false; Status("PAUSED - say \"resume scan\"", DebugPanel.Status.Thinking); } }
    public void ResumeScan() { if (CurrentState == State.Paused) { CurrentState = State.Scanning; trail.Recording = true; Status("SCANNING - walk slowly, look at everything", DebugPanel.Status.Listening); } }
    public void TogglePause() { if (CurrentState == State.Scanning) PauseScan(); else ResumeScan(); }
    public void FinishScan()
    {
        if (CurrentState == State.Scanning || CurrentState == State.Paused) StartCoroutine(FinishRoutine());
        else if (CurrentState == State.Finishing) ShowNotice("Already finishing - please wait", 3f);
    }
    public void CancelScan() { if (CurrentState == State.Scanning || CurrentState == State.Paused) StartCoroutine(CancelRoutine()); }
    public void TakePhotoNow() { if (CurrentState == State.Scanning || CurrentState == State.Paused) StartCoroutine(Capture(true)); }

    public void ToggleCoverage() { showCoverage = !showCoverage; coverage.SetVisible(showCoverage, CurrentState != State.Idle); DebugPanel.SetAction(showCoverage ? "coverage shown" : "coverage hidden"); }
    public void TogglePath() { showPath = !showPath; trail.SetVisible(showPath); DebugPanel.SetAction(showPath ? "path shown" : "path hidden"); }
    public void SkipMissing() { if (guide != null && guide.HasTarget) { guide.Skip(); DebugPanel.SetAction("missing spot skipped"); } }
    public void ToggleGuide() { if (guide != null) { guide.Enabled = !guide.Enabled; DebugPanel.SetAction(guide.Enabled ? "guide to missing areas ON" : "guide OFF"); } }
    public void ToggleHands() { if (hands != null) { hands.Visible = !hands.Visible; DebugPanel.SetAction(hands.Visible ? "hands shown" : "hands hidden"); } }

    // ======================= setup =======================

    void Start()
    {
        hands = FindObjectOfType<HandSkeleton>();
        clickSource = gameObject.AddComponent<AudioSource>();
        clickSource.clip = MakeClick();
        clickSource.spatialBlend = 0f;
        clickSource.volume = 0.6f;
        CreateNotices();
        ShowNotice(SeizureText, 7f);

        phrases = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase)
        {
            { "start scan", StartScan },
            { "start scanning", StartScan },
            { "pause scan", PauseScan },
            { "resume scan", ResumeScan },
            { "finish scan", FinishScan },
            { "stop scan", FinishScan },
            { "cancel scan", CancelScan },
            { "take photo", TakePhotoNow },
            { "skip", SkipMissing },
            { "skip this", SkipMissing },
            { "where is missing", () => { if (guide != null) { guide.Enabled = true; DebugPanel.SetAction(guide.HasTarget ? "follow the red arrow" : "nothing missing nearby"); } } },
            { "show guide", () => { if (guide != null) guide.Enabled = true; } },
            { "hide guide", () => { if (guide != null) guide.Enabled = false; } },
            { "show coverage", () => { if (!showCoverage) ToggleCoverage(); } },
            { "hide coverage", () => { if (showCoverage) ToggleCoverage(); } },
            { "show path", () => { if (!showPath) TogglePath(); } },
            { "hide path", () => { if (showPath) TogglePath(); } },
            { "show hands", () => { if (hands != null) hands.Visible = true; } },
            { "hide hands", () => { if (hands != null) hands.Visible = false; } },
            { "help", () => HelpPanel.Show() },
            { "show help", () => HelpPanel.Show() },
            { "close help", () => HelpPanel.Hide() },
            { "hide help", () => HelpPanel.Hide() },
            { "portuguese help", () => HelpPanel.Show(true) },
            { "english help", () => HelpPanel.Show(false) },
            { "hide debug", () => DebugPanel.Toggle(false) },
            { "show debug", () => DebugPanel.Toggle(true) },
        };
        StartKeywords();
        StartCoroutine(ServerHealthLoop());
        coverage.SetVisible(false, false);
        if (guide != null) guide.Active = false;
        Status("say \"start scan\" (or open your palm for the menu)", DebugPanel.Status.Idle);
    }

    void StartKeywords()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        try
        {
            PhraseRecognitionSystem.OnError += code => Debug.LogWarning("[CubeVoice] Speech system error: " + code);
            PhraseRecognitionSystem.OnStatusChanged += s =>
                DebugPanel.SetVoiceStatus(s == SpeechSystemStatus.Running ? "listening" : s.ToString());
            recognizer = new KeywordRecognizer(new List<string>(phrases.Keys).ToArray(), ConfidenceLevel.Low);
            recognizer.OnPhraseRecognized += args =>
            {
                Debug.Log($"[CubeVoice] Heard \"{args.text}\" ({args.confidence})");
                DebugPanel.SetHeard($"\"{args.text}\" ({args.confidence})");
                // Cancelling throws the scan away: ignore unsure matches.
                if ((args.text == "cancel scan" || args.text.StartsWith("skip")) && args.confidence == ConfidenceLevel.Low) return;
                if (phrases.TryGetValue(args.text, out var action)) action();
            };
            recognizer.Start();
        }
        catch (Exception e)
        {
            Debug.LogError("[CubeVoice] Speech recognition unavailable: " + e.Message);
            DebugPanel.SetVoiceStatus("UNAVAILABLE: " + e.Message);
        }
#endif
    }

    float nextSpeechCheck;

    void Update()
    {
        SpeechWatchdog();
        bool active = CurrentState == State.Scanning || CurrentState == State.Paused;
        TiltWarning(active);
        if (CurrentState != State.Scanning || Camera.main == null) { holdStill.gameObject.SetActive(false); pendingPhoto = false; return; }

        var head = Camera.main.transform;
        coverage.NoteUserPosition(head.position); // the "room" = where you walk

        // Automatic photos:
        //  1. you moved/turned enough since the last photo -> "ding" + "HOLD STILL" (the photo freezes the view a moment)
        //  2. the photo is taken once your head is really still for 0.4 s (sharper photos)
        float dt = Mathf.Max(Time.deltaTime, 1e-3f);
        float turnSpeed = Quaternion.Angle(prevRot, head.rotation) / dt;
        float moveSpeed = Vector3.Distance(prevPos, head.position) / dt;
        prevRot = head.rotation;
        prevPos = head.position;
        if (turnSpeed > stillTurnSpeed || moveSpeed > stillMoveSpeed) steadySince = Time.time;
        bool changed = photos == 0 ||
                       Vector3.Distance(head.position, lastPhotoPos) > moveForPhoto ||
                       Quaternion.Angle(head.rotation, lastPhotoRot) > turnForPhoto;

        if (!pendingPhoto && changed && Time.time - lastPhotoTime > minInterval && !cam.Busy && photos < maxPhotos)
        {
            pendingPhoto = true;
            pendingSince = Time.time;
            nextReadyBeep = Time.time + 4f;
            readyBeeps = 1;
            readySource.Play();
        }
        if (pendingPhoto)
        {
            PlaceInView(holdStill.transform, 0.85f, -0.10f);
            holdStill.gameObject.SetActive(true);
            if (Time.time - steadySince > 0.4f && Time.time - pendingSince > 0.3f && !cam.Busy)
            {
                pendingPhoto = false;
                holdStill.gameObject.SetActive(false);
                StartCoroutine(Capture(false));
            }
            else if (Time.time > nextReadyBeep && readyBeeps < 3) // remind at most twice, 4 s apart
            {
                readySource.Play();
                nextReadyBeep = Time.time + 4f;
                readyBeeps++;
            }
        }

        UpdateStatus();
    }

    // ======================= photo cue + safety notices =======================

    [Header("Steady photos")]
    [Tooltip("Head counts as still below this turning speed (deg/s).")] public float stillTurnSpeed = 12f;
    [Tooltip("...and below this walking speed (m/s).")] public float stillMoveSpeed = 0.15f;
    [Tooltip("Warn to hold the HoloLens when looking up/down more than this (degrees).")] public float tiltWarnAngle = 60f;

    Vector3 prevPos;
    bool pendingPhoto, tilted;
    float pendingSince, nextReadyBeep, noticeUntil, lastWarnBeep = -100f;
    string noticeText = "";
    int readyBeeps;
    AudioSource readySource, warnSource;
    TextMesh holdStill, notice;

    const string HoldText = "HOLD STILL - photo\n(pare - foto)";
    const string TiltText = "HOLD THE HOLOLENS WITH ONE HAND\nsegure o HoloLens com a mao";
    const string TipText = "Looking up or down? Hold the HoloLens.\nOlhando p/ cima ou baixo? Segure o HoloLens.";
    const string SeizureText = "Photosensitivity warning: flashing lights/colors.\nAviso: luzes e cores piscantes.";

    /// <summary>Short message in front of you for a few seconds (the tilt warning has priority).</summary>
    void ShowNotice(string text, float seconds)
    {
        noticeText = text;
        noticeUntil = Time.time + seconds;
    }

    void CreateNotices()
    {
        holdStill = MakeText("HoldStill", 0.0045f, new Color(1f, 0.85f, 0.2f));
        holdStill.text = HoldText;
        notice = MakeText("Notice", 0.004f, new Color(1f, 0.45f, 0.35f));
        readySource = gameObject.AddComponent<AudioSource>();
        readySource.clip = MakeTone(new[] { 660f, 990f }, 0.09f);
        readySource.spatialBlend = 0f;
        readySource.volume = 0.8f;
        warnSource = gameObject.AddComponent<AudioSource>();
        warnSource.clip = MakeTone(new[] { 520f, 390f, 520f, 390f }, 0.12f);
        warnSource.spatialBlend = 0f;
        warnSource.volume = 0.9f;
    }

    TextMesh MakeText(string name, float charSize, Color color)
    {
        var go = new GameObject(name);
        var t = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.font = font;
        // TextMesh MUST use the font's own material, otherwise each letter renders as a white box
        if (font == null || font.material == null) Debug.LogError("[CubeVoice] Text font material missing - text would show white boxes");
        var textRenderer = go.GetComponent<MeshRenderer>();
        textRenderer.sharedMaterial = font.material;
        textRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        t.fontSize = 56;
        t.characterSize = charSize;
        t.anchor = TextAnchor.MiddleCenter;
        t.alignment = TextAlignment.Center;
        t.fontStyle = FontStyle.Bold;
        t.color = color;
        go.SetActive(false);
        return t;
    }

    static void PlaceInView(Transform t, float distance, float down)
    {
        var c = Camera.main.transform;
        t.position = c.position + c.forward * distance + c.up * down;
        t.rotation = Quaternion.LookRotation(t.position - c.position, c.up);
    }

    /// <summary>Looking far up or down while walking can make the HoloLens slip: warn (text + sound).</summary>
    void TiltWarning(bool active)
    {
        if (Camera.main == null) return;
        float pitch = Mathf.Asin(Mathf.Clamp(Camera.main.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        // Hysteresis (on above tiltWarnAngle, off only below it minus 8 deg) + 6 s between beeps: never spams.
        bool now = active && (tilted ? Mathf.Abs(pitch) > tiltWarnAngle - 8f : Mathf.Abs(pitch) > tiltWarnAngle);
        if (now && !tilted && Time.time - lastWarnBeep > 6f) { warnSource.Play(); lastWarnBeep = Time.time; }
        tilted = now;
        if (tilted) { notice.text = TiltText; PlaceInView(notice.transform, 0.8f, 0f); notice.gameObject.SetActive(true); }
        else if (Time.time < noticeUntil) { notice.text = noticeText; PlaceInView(notice.transform, 1.0f, 0.12f); notice.gameObject.SetActive(true); }
        else if (notice.gameObject.activeSelf) notice.gameObject.SetActive(false);
    }

    /// <summary>Short beep sequence (notes in Hz, each 'note' seconds), generated in code.</summary>
    static AudioClip MakeTone(float[] notes, float note)
    {
        const int rate = 44100;
        int per = (int)(rate * note), n = per * notes.Length;
        var data = new float[n];
        for (int i = 0; i < n; i++)
        {
            int k = i / per;
            float t = (i % per) / (float)rate;
            float env = Mathf.Min(1f, t * 300f) * Mathf.Exp(-t * 18f);
            data[i] = 0.5f * env * Mathf.Sin(2f * Mathf.PI * notes[k] * t);
        }
        var clip = AudioClip.Create("tone", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    /// <summary>The Windows speech system sometimes stops by itself; restart it (as in HoloVision).</summary>
    void SpeechWatchdog()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer == null || Time.time < nextSpeechCheck) return;
        nextSpeechCheck = Time.time + 2f;
        if (PhraseRecognitionSystem.Status == SpeechSystemStatus.Running && recognizer.IsRunning) return;
        try
        {
            if (PhraseRecognitionSystem.Status != SpeechSystemStatus.Running) PhraseRecognitionSystem.Restart();
            if (!recognizer.IsRunning) recognizer.Start();
            nextSpeechCheck = Time.time + 5f;
            Debug.LogWarning("[CubeVoice] Speech recognition was off - restarted");
        }
        catch (Exception e) { Debug.LogWarning("[CubeVoice] Speech restart failed: " + e.Message); }
#endif
    }

    void OnDestroy()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer != null) { if (recognizer.IsRunning) recognizer.Stop(); recognizer.Dispose(); }
#endif
    }

    // ======================= scan flow =======================

    IEnumerator StartRoutine()
    {
        CurrentState = State.Starting;
        Status("STARTING - opening camera...", DebugPanel.Status.Thinking);

        string err = null;
        yield return cam.Open(e => err = e);
        if (err != null) { Fail("CAMERA: " + err); yield break; }

        ScanReply reply = null;
        yield return PostJson(JsonUtility.ToJson(new ScanRequest { mode = "start", name = DateTime.Now.ToString("yyyyMMdd_HHmmss") }),
                              r => reply = r, 15);
        if (reply == null || !string.IsNullOrEmpty(reply.error))
        {
            yield return cam.Close();
            Fail("PC: " + (reply?.error ?? "server unreachable - is VoiceServer running?"));
            yield break;
        }
        session = reply.session;
        photos = uploaded = uploadErrors = 0;
        uploadQueue.Clear();
        coverage.ResetCoverage();
        coverage.SetVisible(showCoverage, true);
        trail.Clear();
        trail.Recording = true;
        trail.SetVisible(showPath);
        if (guide != null) guide.Active = true;
        prevRot = Camera.main.transform.rotation;
        steadySince = Time.time;
        scanStart = Time.time;
        CurrentState = State.Scanning;
        StartCoroutine(UploadLoop());
        prevPos = Camera.main.transform.position;
        ShowNotice(TipText, 7f); // safety tip: hold the HoloLens when looking up/down
        Status("SCANNING - walk slowly, look at every wall, the floor and the ceiling", DebugPanel.Status.Listening);
        Debug.Log($"[CubeVoice] Scan started: {session}");
    }

    IEnumerator Capture(bool manual)
    {
        lastPhotoTime = Time.time; // even if it fails, don't retry every frame
        ScanCamera.Shot shot = null;
        yield return cam.Take(s => shot = s);
        if (shot == null) { Debug.LogWarning("[CubeVoice] Scan photo failed"); yield break; }
        photos++;
        lastPhotoPos = shot.headPosition;
        lastPhotoRot = shot.headRotation;
        coverage.MarkSeen(shot);
        trail.MarkPhoto(shot.headPosition);
        if (guide != null) guide.OnPhotoTaken(shot);
        uploadQueue.Enqueue(shot);
        clickSource.Play();
        if (manual) DebugPanel.SetAction($"photo {photos} taken");
        if (photos == 1 && !shot.hasPose) Debug.LogWarning("[CubeVoice] Photos have no camera pose - using head pose (less precise colors)");
    }

    IEnumerator UploadLoop()
    {
        while (CurrentState == State.Scanning || CurrentState == State.Paused || uploadQueue.Count > 0)
        {
            if (uploadQueue.Count == 0) { yield return null; continue; }
            var shot = uploadQueue.Peek();
            var req = new ScanRequest
            {
                mode = "photo",
                session = session,
                index = uploaded,
                image = Convert.ToBase64String(shot.jpg),
                has_pose = shot.hasPose,
                camera_to_world = ScanCamera.ToArray(shot.cameraToWorld),
                projection = ScanCamera.ToArray(shot.projection),
                head_position = new[] { shot.headPosition.x, shot.headPosition.y, shot.headPosition.z },
                head_rotation = new[] { shot.headRotation.x, shot.headRotation.y, shot.headRotation.z, shot.headRotation.w },
                width = cam.Width,
                height = cam.Height,
            };
            ScanReply reply = null;
            yield return PostJson(JsonUtility.ToJson(req), r => reply = r, 30);
            if (reply != null && string.IsNullOrEmpty(reply.error)) { uploadQueue.Dequeue(); uploaded++; }
            else { uploadErrors++; yield return new WaitForSeconds(2f); } // retry (PC busy / Wi-Fi hiccup)
            if (uploadErrors > 20) { Debug.LogError("[CubeVoice] Too many upload errors"); break; }
        }
    }

    IEnumerator FinishRoutine()
    {
        CurrentState = State.Finishing;
        trail.Recording = false;
        Status($"FINISHING - sending the last photos ({uploadQueue.Count})...", DebugPanel.Status.Thinking);
        ShowNotice("STOPPED - no more photos. Finishing...", 2f);
        holdStill.gameObject.SetActive(false);
        pendingPhoto = false;
        yield return cam.Close();
        float wait = Time.time;
        while (uploadQueue.Count > 0 && Time.time - wait < 120f)
        {
            Status($"FINISHING - sending photos... {uploadQueue.Count} left", DebugPanel.Status.Thinking);
            ShowNotice($"STOPPED - sending photos to the PC ({uploadQueue.Count} left)", 1f);
            yield return null;
        }

        // Room mesh: all spatial mesh pieces merged into one, in world coordinates.
        Status("FINISHING - sending the room mesh...", DebugPanel.Status.Thinking);
        var verts = new List<float>();
        var tris = new List<int>();
        var vtmp = new List<Vector3>();
        var ttmp = new List<int>();
        foreach (var mf in coverage.MeshFilters())
        {
            var mesh = mf.sharedMesh;
            int baseIndex = verts.Count / 3;
            vtmp.Clear(); mesh.GetVertices(vtmp);
            foreach (var v in vtmp) { var w = mf.transform.TransformPoint(v); verts.Add(w.x); verts.Add(w.y); verts.Add(w.z); }
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                ttmp.Clear(); mesh.GetTriangles(ttmp, s);
                foreach (var t in ttmp) tris.Add(baseIndex + t);
            }
        }
        Debug.Log($"[CubeVoice] Room mesh: {verts.Count / 3} vertices, {tris.Count / 3} triangles");

        ScanReply reply = null;
        var req = new ScanRequest { mode = "finish", session = session, vertices = verts.ToArray(), triangles = tris.ToArray() };
        Status($"BUILDING 3D MODEL on the PC ({verts.Count / 3} vertices, {uploaded} photos)...", DebugPanel.Status.Thinking);
        ShowNotice("Building the 3D model on the PC...", 300f);
        yield return PostJson(JsonUtility.ToJson(req), r => reply = r, 300);
        if (reply == null || !string.IsNullOrEmpty(reply.error))
        {
            Status("MODEL FAILED: " + (reply?.error ?? "no answer from the PC"), DebugPanel.Status.Error);
            ShowNotice("Model failed - see the panel", 6f);
        }
        else
        {
            Status($"DONE! Model saved on the PC: {reply.path}  ({reply.message})", DebugPanel.Status.Done);
            ShowNotice("DONE - 3D model saved on the PC\n(open \"HoloScan - modelos 3D\" on the PC)", 6f);
            clickSource.Play();
        }
        coverage.SetVisible(false, false);
        if (guide != null) guide.Active = false;
        CurrentState = State.Idle;
    }

    IEnumerator CancelRoutine()
    {
        CurrentState = State.Finishing;
        trail.Recording = false;
        uploadQueue.Clear();
        yield return cam.Close();
        yield return PostJson(JsonUtility.ToJson(new ScanRequest { mode = "cancel", session = session }), r => { }, 15);
        coverage.SetVisible(false, false);
        if (guide != null) guide.Active = false;
        trail.Clear();
        CurrentState = State.Idle;
        Status("CANCELLED - scan deleted. Say \"start scan\" to begin again", DebugPanel.Status.Error);
    }

    void Fail(string message)
    {
        CurrentState = State.Idle;
        Status(message, DebugPanel.Status.Error);
        Debug.LogError("[CubeVoice] " + message);
    }

    void UpdateStatus()
    {
        int t = Mathf.RoundToInt(Time.time - scanStart);
        string state = CurrentState == State.Paused ? "PAUSED" : "SCANNING";
        DebugPanel.SetAction($"{state} {t / 60}:{t % 60:00} | photos {photos} (sent {uploaded}) | " +
                             $"good {coverage.CoveragePercent:0}% (seen {coverage.SeenPercent:0}%) | walked {trail.DistanceWalked:0.0} m");
    }

    // ======================= server =======================

    IEnumerator PostJson(string json, Action<ScanReply> done, int timeout)
    {
        using (var req = new UnityWebRequest(serverUrl.TrimEnd('/') + "/scan", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json)) { contentType = "application/json" };
            req.downloadHandler = new DownloadHandlerBuffer();
            req.timeout = timeout;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success && string.IsNullOrEmpty(req.downloadHandler.text))
            {
                Debug.LogWarning($"[CubeVoice] /scan failed: {req.error}");
                done(null);
                yield break;
            }
            try { done(JsonUtility.FromJson<ScanReply>(req.downloadHandler.text)); }
            catch (Exception e) { Debug.LogWarning("[CubeVoice] bad /scan reply: " + e.Message); done(null); }
        }
    }

    IEnumerator ServerHealthLoop()
    {
        while (true)
        {
            if (CurrentState == State.Idle)
            {
                float t0 = Time.realtimeSinceStartup;
                using (var req = UnityWebRequest.Get(serverUrl.TrimEnd('/') + "/health"))
                {
                    req.timeout = 4;
                    yield return req.SendWebRequest();
                    int ms = Mathf.RoundToInt((Time.realtimeSinceStartup - t0) * 1000f);
                    bool ok = req.result == UnityWebRequest.Result.Success;
                    DebugPanel.SetServerStatus(ok ? $"ok {ms} ms" : $"UNREACHABLE ({req.error})");
                    if (serverWasOk != ok && !ok) Debug.LogWarning($"[CubeVoice] PC server check failed: {serverUrl} {req.error}");
                    serverWasOk = ok;
                }
            }
            yield return new WaitForSeconds(10f);
        }
    }

    static void Status(string s, DebugPanel.Status st) => DebugPanel.SetAssistant(s, st);

    /// <summary>Short soft "tick" played for every photo.</summary>
    static AudioClip MakeClick()
    {
        const int rate = 44100;
        int n = rate / 20;
        var data = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            data[i] = 0.5f * Mathf.Sin(2f * Mathf.PI * 2200f * t) * Mathf.Exp(-t * 90f);
        }
        var clip = AudioClip.Create("click", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    [Serializable] class ScanRequest
    {
        public string mode = "";
        public string session = "";
        public string name = "";
        public int index;
        public string image = "";
        public bool has_pose;
        public float[] camera_to_world;
        public float[] projection;
        public float[] head_position;
        public float[] head_rotation;
        public int width, height;
        public float[] vertices;
        public int[] triangles;
    }

    [Serializable] class ScanReply
    {
        public string session, path, message, error;
    }
}
