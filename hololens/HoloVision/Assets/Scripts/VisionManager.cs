using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_EDITOR_WIN || UNITY_WSA
using UnityEngine.Windows.Speech;
#endif

/// <summary>
/// HoloVision: look at a real object and ask what it is.
///
///   "what is this" / "identify"  -> photo (object marked by the cyan ring) -> Claude -> label on the object
///   "assistant" + speak (pt/en)  -> photo + your question ("para que serve isso?", "que marca é?")
///   "wrong"                       -> the label you look at (or the last one) turns red; say what it really is
///   "correct" / "that's right"    -> label turns green; the PC remembers it
///   "remove label" / "clear labels", "answer in portuguese / english", "help"
///
/// Corrections and confirmations are stored on the PC (VoiceServer/vision_memory.json) and sent to
/// Claude with every photo, so it learns your objects.
/// </summary>
[RequireComponent(typeof(PhotoCapturer))]
public class VisionManager : MonoBehaviour
{
    public static VisionManager Instance { get; private set; }

    [Tooltip("Voice server on the PC (same Wi-Fi as the HoloLens). Port 8765.")]
    public string serverUrl = "http://192.168.100.194:8765";
    public Material lineMaterial;
    public Material plateMaterial;
    [Tooltip("Unlit textured material for the object picture on labels.")]
    public Material thumbnailMaterial;
    [Tooltip("MRTK PressableButtonHoloLens2 prefab, used for the X (close) button on each label.")]
    public GameObject closeButtonPrefab;
    [Tooltip("Language of answers when you did not speak (fixed commands).")]
    public bool answerInPortuguese = true;

    [Header("Recording")]
    public int maxSeconds = 8;
    public float silenceToStop = 1.2f;
    public float waitForSpeech = 4f;
    public float speechThreshold = 0.01f;

    readonly List<VisionLabel> labels = new List<VisionLabel>();
    VisionLabel lastLabel;
    PhotoCapturer photo;
    bool busy;
    bool voiceOn = true;
    AudioSource speaking;
    bool? serverWasOk;
    Vector3? pointBeforeMenu;
    Dictionary<string, Action> phrases;

#if UNITY_EDITOR_WIN || UNITY_WSA
    KeywordRecognizer recognizer;
#endif

    string Lang => answerInPortuguese ? "pt" : "en";

    void Awake()
    {
        Instance = this;
        photo = GetComponent<PhotoCapturer>();
    }

    // ======================= public actions (voice + hand menu) =======================

    public void IdentifyNow() { if (Ready()) StartCoroutine(Identify(TakeGazePoint())); }
    /// <summary>"assistant": looking at a label -> question about THAT object; otherwise photo of what you look at + question.</summary>
    public void AskNow()
    {
        if (!Ready()) return;
        var gazedLabel = GazeReticle.Instance != null ? GazeReticle.Instance.GazedLabel : null;
        if (gazedLabel != null && !string.IsNullOrEmpty(gazedLabel.ServerId)) StartCoroutine(AskAboutLabel(gazedLabel, true));
        else StartCoroutine(Ask(TakeGazePoint()));
    }

    /// <summary>"tell me more": more details about the label you look at (or the last one), no question needed.</summary>
    public void TellMeMore()
    {
        if (!Ready()) return;
        var target = TargetLabel();
        if (target == null || string.IsNullOrEmpty(target.ServerId)) { Status("no label - identify something first", DebugPanel.Status.Error); return; }
        StartCoroutine(AskAboutLabel(target, false));
    }
    public void WrongNow() { if (Ready()) StartCoroutine(Correct()); }

    public void ConfirmNow()
    {
        var target = TargetLabel();
        if (target == null) { Status("no label to confirm", DebugPanel.Status.Error); return; }
        target.SetState(VisionLabel.State.Confirmed, target.Title, target.Description);
        SpawnFeedback.Play(target.transform, new Color(0.4f, 1f, 0.5f), target.Title, false);
        Status($"CONFIRMED: {target.Title} (the PC will remember it)", DebugPanel.Status.Done);
        if (!string.IsNullOrEmpty(target.ServerId))
            StartCoroutine(Post(new VisionRequest { mode = "confirm", label_id = target.ServerId, language = Lang }, null, null));
    }

    public void RemoveTargetLabel()
    {
        var target = TargetLabel();
        if (target == null) return;
        labels.Remove(target);
        if (lastLabel == target) lastLabel = labels.Count > 0 ? labels[labels.Count - 1] : null;
        if (selected == target) selected = null;
        Destroy(target.gameObject);
        DebugPanel.SetAction("label removed");
    }

    public void ClearLabels()
    {
        foreach (var l in labels) if (l != null) Destroy(l.gameObject);
        labels.Clear();
        lastLabel = null;
        selected = null;
        DebugPanel.SetAction("all labels removed");
    }

    public void SetPortuguese(bool pt)
    {
        answerInPortuguese = pt;
        DebugPanel.SetAction(pt ? "answers in Portuguese" : "answers in English");
    }

    public void ToggleLanguage() => SetPortuguese(!answerInPortuguese);

    public void ToggleReticle()
    {
        if (GazeReticle.Instance != null) GazeReticle.Instance.SetVisible(!GazeReticle.Instance.Visible);
    }

    public void ToggleMesh()
    {
        var r = GazeReticle.Instance;
        if (r == null) return;
        r.SetMeshVisible(!r.MeshVisible);
        DebugPanel.SetAction(r.MeshVisible ? "room mesh shown" : "room mesh hidden");
    }

    public void ToggleHands()
    {
        var r = GazeReticle.Instance;
        if (r == null) return;
        r.SetHandsVisible(!r.HandsVisible);
        DebugPanel.SetAction(r.HandsVisible ? "hands shown" : "hands hidden");
    }

    /// <summary>Privacy: the PC drops every photo it still holds (labels stay, but can't be corrected anymore).</summary>
    public void ForgetPhotos()
    {
        StartCoroutine(Post(new VisionRequest { mode = "forget_photos", language = Lang }, null, null));
        foreach (var l in labels) if (l != null) l.Capture = null;
        Status("PHOTOS DELETED on the PC", DebugPanel.Status.Done);
    }

    /// <summary>Privacy: delete all photos AND everything the assistant learned from your corrections.</summary>
    public void ForgetEverything()
    {
        StartCoroutine(Post(new VisionRequest { mode = "forget_all", language = Lang }, null, null));
        foreach (var l in labels) if (l != null) l.Capture = null;
        Status("PHOTOS + LEARNED MEMORY DELETED on the PC", DebugPanel.Status.Done);
    }

    /// <summary>Hand menu opened: remember where the user was looking (they now look at the menu).</summary>
    public void RememberGazeForMenu()
    {
        if (GazeReticle.Instance != null) pointBeforeMenu = GazeReticle.Instance.Point;
    }

    public void ForgetMenuGaze() => pointBeforeMenu = null;

    // ======================= setup =======================

    void Start()
    {
        phrases = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase)
        {
            { "what is this", IdentifyNow },
            { "what's this", IdentifyNow },
            { "identify", IdentifyNow },
            { "identify this", IdentifyNow },
            { "assistant", AskNow },
            { "ask about it", AskSelected },
            { "question", AskSelected },
            { "tell me more", TellMeMore },
            { "more details", TellMeMore },
            { "voice on", () => SetVoice(true) },
            { "voice off", () => SetVoice(false) },
            { "stop talking", StopSpeaking },
            { "describe", Describe },
            { "describe it", Describe },
            { "repeat", Repeat },
            { "say again", Repeat },
            { "wrong", WrongNow },
            { "that's wrong", WrongNow },
            { "correct", ConfirmNow },
            { "that's right", ConfirmNow },
            { "remove label", RemoveTargetLabel },
            { "delete label", RemoveTargetLabel },
            { "clear labels", ClearLabels },
            { "remove all labels", ClearLabels },
            { "answer in portuguese", () => SetPortuguese(true) },
            { "answer in english", () => SetPortuguese(false) },
            { "hide reticle", () => GazeReticle.Instance?.SetVisible(false) },
            { "show reticle", () => GazeReticle.Instance?.SetVisible(true) },
            { "hide mesh", () => GazeReticle.Instance?.SetMeshVisible(false) },
            { "show mesh", () => GazeReticle.Instance?.SetMeshVisible(true) },
            { "hide hands", () => GazeReticle.Instance?.SetHandsVisible(false) },
            { "forget photos", ForgetPhotos },
            { "forget everything", ForgetEverything },
            { "show hands", () => GazeReticle.Instance?.SetHandsVisible(true) },
            { "help", () => HelpPanel.Show() },
            { "show help", () => HelpPanel.Show() },
            { "close help", () => HelpPanel.Hide() },
            { "hide help", () => HelpPanel.Hide() },
            { "portuguese help", () => HelpPanel.Show(true) },
            { "english help", () => HelpPanel.Show(false) },
            { "hide debug", () => DebugPanel.Toggle(false) },
            { "show debug", () => DebugPanel.Toggle(true) },
        };
        voiceOn = PlayerPrefs.GetInt("voice", 1) == 1;
        if (!voiceOn) DebugPanel.SetAction("voice is OFF - say \"voice on\" to hear answers");
        StartKeywords();
        StartCoroutine(ServerHealthLoop());
        Status("look at something and say \"what is this\"", DebugPanel.Status.Idle);
    }

    void StartKeywords()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        try
        {
            PhraseRecognitionSystem.OnError += code =>
            {
                Debug.LogError("[CubeVoice] Speech system error: " + code);
                DebugPanel.SetVoiceStatus("ERROR " + code);
            };
            PhraseRecognitionSystem.OnStatusChanged += s =>
                DebugPanel.SetVoiceStatus(s == SpeechSystemStatus.Running ? "listening" : s.ToString());
            recognizer = new KeywordRecognizer(new List<string>(phrases.Keys).ToArray(), ConfidenceLevel.Low);
            recognizer.OnPhraseRecognized += args =>
            {
                Debug.Log($"[CubeVoice] Heard \"{args.text}\" ({args.confidence})");
                DebugPanel.SetHeard($"\"{args.text}\" ({args.confidence})");
                // Switching the voice off is sticky (saved), so ignore low-confidence matches for it.
                if (args.text == "voice off" && args.confidence == ConfidenceLevel.Low) { Debug.Log("[CubeVoice] Ignored low-confidence \"voice off\""); return; }
                if (phrases.TryGetValue(args.text, out var action)) action();
            };
            recognizer.Start();
            DebugPanel.SetVoiceStatus(recognizer.IsRunning ? "listening" : "start requested");
        }
        catch (Exception e)
        {
            Debug.LogError("[CubeVoice] Speech recognition unavailable: " + e.Message);
            DebugPanel.SetVoiceStatus("UNAVAILABLE: " + e.Message);
        }
#endif
    }

    bool pausedForRecording;
    float nextSpeechCheck;
    int speechRestarts;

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

    /// <summary>
    /// Watchdog: the Windows speech system sometimes fails on its own ("UnknownError", e.g. while the
    /// camera, microphone and audio are busy) and then stays off - voice commands stop working.
    /// Every 2 s, if we did not pause it on purpose, restart it.
    /// </summary>
    void Update()
    {
        UpdateSelection();
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (pausedForRecording || recognizer == null || Time.time < nextSpeechCheck) return;
        nextSpeechCheck = Time.time + 2f;
        if (PhraseRecognitionSystem.Status == SpeechSystemStatus.Running && recognizer.IsRunning) return;
        try
        {
            if (PhraseRecognitionSystem.Status != SpeechSystemStatus.Running) PhraseRecognitionSystem.Restart();
            if (!recognizer.IsRunning) recognizer.Start();
            speechRestarts++;
            nextSpeechCheck = Time.time + 5f; // give the restart time to complete
            Debug.LogWarning($"[CubeVoice] Speech recognition was off - restarted ({speechRestarts}x)");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[CubeVoice] Speech restart failed: " + e.Message);
        }
#endif
    }

    bool KeywordsPaused
    {
        get
        {
#if UNITY_EDITOR_WIN || UNITY_WSA
            return PhraseRecognitionSystem.Status != SpeechSystemStatus.Running;
#else
            return true;
#endif
        }
    }

    void OnDestroy()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer != null) { if (recognizer.IsRunning) recognizer.Stop(); recognizer.Dispose(); }
#endif
    }

    // ======================= flows =======================

    bool Ready()
    {
        if (busy) { Status("busy - wait for the current request", DebugPanel.Status.Thinking); return false; }
        return true;
    }

    Vector3 TakeGazePoint()
    {
        if (pointBeforeMenu.HasValue) { var p = pointBeforeMenu.Value; pointBeforeMenu = null; return p; }
        return GazeReticle.Instance != null ? GazeReticle.Instance.Point
             : Camera.main.transform.position + Camera.main.transform.forward * 1.5f;
    }

    // ======================= label selection =======================

    VisionLabel selected;

    /// <summary>
    /// Looking at a label selects it (it lights up and stays selected after you look away), so
    /// "assistant" / "ask about it" / "tell me more" / "describe" / "wrong" / "remove label" act on it.
    /// </summary>
    void UpdateSelection()
    {
        var gazed = GazeReticle.Instance != null ? GazeReticle.Instance.GazedLabel : null;
        if (gazed != null && gazed != selected) Select(gazed);
    }

    void Select(VisionLabel l)
    {
        if (selected != null) selected.SetHighlighted(false);
        selected = l;
        if (l != null)
        {
            l.SetHighlighted(true);
            DebugPanel.SetAction("selected: " + l.Title);
        }
    }

    VisionLabel TargetLabel()
    {
        var gazed = GazeReticle.Instance != null ? GazeReticle.Instance.GazedLabel : null;
        if (gazed != null) return gazed;
        if (selected != null) return selected;
        return lastLabel;
    }

    /// <summary>"ask about it": question about the selected label (no need to keep looking at it).</summary>
    public void AskSelected()
    {
        if (!Ready()) return;
        var target = TargetLabel();
        if (target == null || string.IsNullOrEmpty(target.ServerId)) { Status("no label selected - look at a label first", DebugPanel.Status.Error); return; }
        StartCoroutine(AskAboutLabel(target, true));
    }

    VisionLabel NewLabel(Vector3 point)
    {
        var l = VisionLabel.Create(point, lineMaterial, plateMaterial);
        l.AddCloseButton(closeButtonPrefab, () => RemoveLabel(l));
        labels.Add(l);
        lastLabel = l;
        return l;
    }

    /// <summary>"what is this": photo -> identification.</summary>
    IEnumerator Identify(Vector3 point)
    {
        busy = true;
        var label = NewLabel(point);
        label.SetState(VisionLabel.State.Thinking, "taking photo...");
        Status("TAKING PHOTO - keep looking", DebugPanel.Status.Thinking);

        PhotoCapturer.CaptureInfo shot = null;
        yield return CaptureClean(point, c => shot = c);
        if (shot.error != null)
        {
            label.SetState(VisionLabel.State.Error, "camera error", shot.error);
            Status("CAMERA ERROR: " + shot.error, DebugPanel.Status.Error);
            busy = false;
            yield break;
        }
        label.Capture = shot;

        label.SetState(VisionLabel.State.Thinking, "identifying...");
        Status("THINKING...", DebugPanel.Status.Thinking);
        yield return Post(new VisionRequest { mode = "identify", image = Convert.ToBase64String(shot.jpg), language = Lang }, label, null, shot);
        busy = false;
    }

    /// <summary>"assistant": photo + spoken question (or a correction / confirmation of the target label).</summary>
    IEnumerator Ask(Vector3 point)
    {
        busy = true;
        var target = TargetLabel();
        var label = NewLabel(point);
        label.SetState(VisionLabel.State.Listening, "listening...", "ask about it (pt/en)");

        // Photo and recording at the same time (you keep looking while you speak).
        PhotoCapturer.CaptureInfo shot = null;
        StartCoroutine(CaptureClean(point, c => shot = c));
        byte[] wav = null; bool heard = false;
        yield return Record((w, h) => { wav = w; heard = h; });
        while (shot == null) yield return null;

        if (!heard)
        {
            RemoveLabel(label);
            Status("NOT HEARD - say \"assistant\" again", DebugPanel.Status.Error);
            busy = false;
            yield break;
        }
        if (shot.error != null) Debug.LogWarning("[CubeVoice] Asking without photo: " + shot.error);
        else label.Capture = shot;

        label.SetState(VisionLabel.State.Thinking, "thinking...");
        Status("THINKING...", DebugPanel.Status.Thinking);
        yield return Post(new VisionRequest
        {
            mode = "assistant",
            image = shot.jpg != null ? Convert.ToBase64String(shot.jpg) : "",
            audio = Convert.ToBase64String(wav),
            label_id = target != null ? target.ServerId : "",
            language = Lang,
        }, label, target, shot.jpg != null ? shot : null);
        busy = false;
    }

    /// <summary>"wrong": mark the target label wrong and listen for what it really is.</summary>
    IEnumerator Correct()
    {
        var target = TargetLabel();
        if (target == null || string.IsNullOrEmpty(target.ServerId))
        {
            Status("no label to correct - look at a label", DebugPanel.Status.Error);
            yield break;
        }
        busy = true;
        string oldTitle = target.Title, oldDesc = target.Description;
        target.SetState(VisionLabel.State.Wrong, "Wrong? " + oldTitle, "say what it is (pt/en)...");
        Status("WRONG - say what it really is", DebugPanel.Status.Listening);

        byte[] wav = null; bool heard = false;
        yield return Record((w, h) => { wav = w; heard = h; });
        if (!heard)
        {
            target.SetState(VisionLabel.State.Result, oldTitle, oldDesc);
            Status("NOT HEARD - say \"wrong\" again", DebugPanel.Status.Error);
            busy = false;
            yield break;
        }
        target.SetState(VisionLabel.State.Thinking, "correcting...");
        Status("THINKING...", DebugPanel.Status.Thinking);
        yield return Post(new VisionRequest
        {
            mode = "correct",
            audio = Convert.ToBase64String(wav),
            label_id = target.ServerId,
            language = Lang,
        }, target, target, target.Capture);
        busy = false;
    }

    /// <summary>Question about an object that already has a label (uses that object's photo on the PC).</summary>
    IEnumerator AskAboutLabel(VisionLabel target, bool listen)
    {
        busy = true;
        string oldTitle = target.Title, oldDesc = target.Description;
        byte[] wav = null;
        if (listen)
        {
            target.SetState(VisionLabel.State.Listening, oldTitle, "ask about it (pt/en)...");
            bool heard = false;
            yield return Record((w, h) => { wav = w; heard = h; });
            if (!heard)
            {
                target.SetState(VisionLabel.State.Result, oldTitle, oldDesc);
                Status("NOT HEARD - look at the label and say \"assistant\" again", DebugPanel.Status.Error);
                busy = false;
                yield break;
            }
        }
        target.SetState(VisionLabel.State.Thinking, oldTitle, "thinking...");
        Status("THINKING...", DebugPanel.Status.Thinking);
        yield return Post(new VisionRequest
        {
            mode = "ask",
            audio = wav != null ? Convert.ToBase64String(wav) : "",
            label_id = target.ServerId,
            language = Lang,
            question = Lang == "pt" ? "Conte mais sobre este objeto: para que serve e detalhes interessantes."
                                    : "Tell me more about this object: what it is used for and interesting details.",
        }, target, target);
        busy = false;
    }

    // ======================= spoken answers =======================

    public void SetVoice(bool on)
    {
        voiceOn = on;
        PlayerPrefs.SetInt("voice", on ? 1 : 0);
        if (!on) StopSpeaking();
        DebugPanel.SetAction(on ? "voice ON (answers are spoken)" : "voice OFF");
    }

    public void ToggleVoice() => SetVoice(!voiceOn);

    public void StopSpeaking()
    {
        if (speaking != null) speaking.Stop();
    }

    /// <summary>"describe": speak the description shown on the label you look at (or the last one). No PC request.</summary>
    public void Describe()
    {
        var target = TargetLabel();
        if (target == null || string.IsNullOrEmpty(target.Description)) { Status("no label to describe", DebugPanel.Status.Error); return; }
        Speak(target, target.Description.Replace("\n", " "), string.IsNullOrEmpty(target.SpokenLanguage) ? Lang : target.SpokenLanguage, true);
    }

    /// <summary>Say the text of the label you look at (or the last one) again.</summary>
    public void Repeat()
    {
        var target = TargetLabel();
        if (target != null && !string.IsNullOrEmpty(target.SpokenText)) Speak(target, target.SpokenText, target.SpokenLanguage, true);
    }

    /// <summary>
    /// Speak on the HoloLens: the PC generates the audio (Windows voices: Portuguese "Maria" /
    /// English "Zira" - the HoloLens has no Portuguese voice) and it plays as SPATIAL sound from the
    /// label, so the answer seems to come from the object.
    /// </summary>
    void Speak(VisionLabel label, string text, string lang, bool force = false)
    {
        if (label == null || string.IsNullOrEmpty(text)) return;
        label.SpokenText = text;
        label.SpokenLanguage = lang;
        if (!voiceOn && !force) return;
        StartCoroutine(SpeakRoutine(label, text, lang));
    }

    IEnumerator SpeakRoutine(VisionLabel label, string text, string lang)
    {
        string url = $"{serverUrl.TrimEnd('/')}/tts?lang={(lang == "en" ? "en" : "pt")}&text={Uri.EscapeDataString(text)}";
        using (var req = UnityWebRequestMultimedia.GetAudioClip(url, AudioType.WAV))
        {
            req.timeout = 15;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning("[CubeVoice] TTS failed: " + req.error);
                yield break;
            }
            var clip = DownloadHandlerAudioClip.GetContent(req);
            if (label == null || clip == null) yield break;
            StopSpeaking();
            speaking = label.GetComponent<AudioSource>();
            if (speaking == null) speaking = label.gameObject.AddComponent<AudioSource>();
            // 2D (not positional): full volume in both speakers - the loudest the HoloLens can play,
            // so people around can hear it too. Use the HoloLens volume buttons for more.
            speaking.volume = 1f;
            speaking.spatialBlend = 0f;
            speaking.spatialize = false;
            speaking.dopplerLevel = 0f;
            speaking.clip = clip;
            speaking.Play();
            Debug.Log($"[CubeVoice] Speaking {clip.length:0.0}s [{lang}]: {(text.Length > 40 ? text.Substring(0, 40) + "..." : text)}");

            // Right after a photo the audio output is sometimes not ready: if nothing is playing, retry once.
            yield return new WaitForSeconds(0.4f);
            if (speaking != null && speaking.clip == clip && !speaking.isPlaying && speaking.time == 0f)
            {
                Debug.LogWarning("[CubeVoice] Speech did not start - retrying");
                speaking.Play();
            }
        }
    }

    void RemoveLabel(VisionLabel l)
    {
        if (l == null) return;
        labels.Remove(l);
        if (lastLabel == l) lastLabel = labels.Count > 0 ? labels[labels.Count - 1] : null;
        if (selected == l) selected = null;
        Destroy(l.gameObject);
    }

    /// <summary>Take the photo with only the gaze ring visible (labels and panels hidden).</summary>
    IEnumerator CaptureClean(Vector3 point, Action<PhotoCapturer.CaptureInfo> done)
    {
        foreach (var l in labels) if (l != null) l.SetVisible(false);
        DebugPanel.Capturing = true;
        bool helpWas = HelpPanel.IsOpen;
        HelpPanel.Hide();
        GazeReticle.Instance?.Pin(point, true);
        GazeReticle.Instance?.SetCaptureClean(true); // hide room + hand meshes in the photo
        yield return null; // render one frame with the clean view
        yield return null;

        yield return photo.Capture(point, done);

        GazeReticle.Instance?.SetCaptureClean(false);
        GazeReticle.Instance?.Unpin();
        foreach (var l in labels) if (l != null) l.SetVisible(true);
        DebugPanel.Capturing = false;
        if (helpWas) HelpPanel.Show();
    }

    /// <summary>Record one phrase (stops after silence). done(wav, heardSpeech).</summary>
    IEnumerator Record(Action<byte[], bool> done)
    {
        PauseKeywords();
        float pauseStart = Time.time;
        while (!KeywordsPaused && Time.time - pauseStart < 2f) yield return null;

        var rec = new NativeMicRecorder();
        rec.Start(maxSeconds);
        float waitStart = Time.time;
        while (!rec.Started && rec.Error == null && Time.time - waitStart < 5f) { rec.Poll(); yield return null; }
        if (!rec.Started || rec.Error != null)
        {
            Status("MIC FAILED: " + (rec.Error ?? "did not start"), DebugPanel.Status.Error);
            rec.Stop();
            ResumeKeywords();
            done(null, false);
            yield break;
        }

        float start = Time.time, lastVoice = -1f;
        bool heard = false;
        while (Time.time - start < maxSeconds)
        {
            rec.Poll();
            if (rec.Error != null) break;
            float rms = rec.Level;
            if (rms > speechThreshold) { heard = true; lastVoice = Time.time; }
            Status($"LISTENING (pt/en) {LevelBar(rms)} {(heard ? "speech" : "waiting")}", DebugPanel.Status.Listening);
            if (!heard && Time.time - start > waitForSpeech) break;
            if (heard && Time.time - lastVoice > silenceToStop) break;
            yield return null;
        }
        rec.Stop();
        ResumeKeywords();
        float[] samples = rec.GetSamples();
        Debug.Log($"[CubeVoice] Recorded {samples.Length / (float)Mathf.Max(1, rec.SampleRate):0.0}s, speech={heard}");
        done(heard && samples.Length > 0 ? ToWav(samples, rec.SampleRate) : null, heard && samples.Length > 0);
    }

    /// <summary>Send a request to the PC and show the result on <paramref name="label"/>.</summary>
    IEnumerator Post(VisionRequest request, VisionLabel label, VisionLabel target, PhotoCapturer.CaptureInfo capture = null)
    {
        float t0 = Time.realtimeSinceStartup;
        byte[] body = System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(request));
        using (var req = new UnityWebRequest(serverUrl.TrimEnd('/') + "/vision", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(body) { contentType = "application/json" };
            req.downloadHandler = new DownloadHandlerBuffer();
            req.timeout = 50;
            yield return req.SendWebRequest();
            float secs = Time.realtimeSinceStartup - t0;
            if (label == null) yield break; // fire-and-forget (confirm)

            if (req.result != UnityWebRequest.Result.Success && string.IsNullOrEmpty(req.downloadHandler.text))
            {
                label.SetState(VisionLabel.State.Error, "PC unreachable", req.error);
                Status($"SERVER UNREACHABLE ({req.error})", DebugPanel.Status.Error);
                yield break;
            }
            VisionResponse resp;
            try { resp = JsonUtility.FromJson<VisionResponse>(req.downloadHandler.text); }
            catch (Exception e) { label.SetState(VisionLabel.State.Error, "bad response", e.Message); yield break; }
            if (!string.IsNullOrEmpty(resp.error))
            {
                label.SetState(VisionLabel.State.Error, "error", resp.error);
                Status("SERVER ERROR: " + resp.error, DebugPanel.Status.Error);
                yield break;
            }

            if (!string.IsNullOrEmpty(resp.transcript))
                DebugPanel.SetHeard($"[{resp.language}] \"{resp.transcript}\"");

            // A correction / confirmation spoken via "assistant" applies to the target label.
            bool updatesTarget = target != null && target != label && resp.label_id == target.ServerId &&
                                 (resp.intent == "correction" || resp.intent == "confirm");
            if (updatesTarget)
            {
                RemoveLabel(label);
                label = target;
            }

            label.ServerId = resp.label_id;
            string conf = resp.confidence == "low" ? "  (not sure)" : resp.confidence == "medium" ? "  (probably)" : "";
            string body2 = string.IsNullOrEmpty(resp.answer) ? resp.description : resp.answer + "\n" + resp.description;
            if (request.mode == "ask")
            {
                // Question about an existing label: show question + answer, keep the label's name.
                body2 = (string.IsNullOrEmpty(resp.transcript) ? "" : $"\"{resp.transcript}\"\n") + resp.answer;
                conf = "";
            }
            VisionLabel.State state;
            Color fx;
            switch (resp.intent)
            {
                case "correction": state = VisionLabel.State.Corrected; fx = new Color(0.5f, 0.6f, 1f); break;
                case "confirm": state = VisionLabel.State.Confirmed; fx = new Color(0.4f, 1f, 0.5f); break;
                default: state = VisionLabel.State.Result; fx = new Color(0.3f, 0.9f, 1f); break;
            }
            label.SetState(state, resp.title + conf, body2);
            ShowObject(label, resp, capture);

            // Spoken (if the voice is on): only the NAME when identifying ("describe" / "tell me more" for details),
            // the answer for questions and corrections.
            string spoken = resp.intent == "answer" || resp.intent == "correction"
                ? (string.IsNullOrEmpty(resp.answer) ? resp.title : resp.answer)
                : resp.title;
            Speak(label, spoken, string.IsNullOrEmpty(resp.language) || resp.language == "?" ? Lang : resp.language);
            SpawnFeedback.Play(label.transform, fx, resp.title, false);
            Status($"{resp.intent.ToUpperInvariant()}: {resp.title} ({secs:0.0}s)", DebugPanel.Status.Done);
            DebugPanel.SetAction($"{resp.intent}: {resp.title}");
            Debug.Log($"[CubeVoice] Vision {resp.intent}: {resp.title} ({resp.confidence}) in {secs:0.0}s");
        }
    }

    /// <summary>Outline the object in 3D (box from Claude) and put its picture on the label.</summary>
    void ShowObject(VisionLabel label, VisionResponse resp, PhotoCapturer.CaptureInfo capture)
    {
        if (capture == null || capture.jpg == null) return;
        float x0 = Mathf.Clamp01(Mathf.Min(resp.box_x0, resp.box_x1)), x1 = Mathf.Clamp01(Mathf.Max(resp.box_x0, resp.box_x1));
        float y0 = Mathf.Clamp01(Mathf.Min(resp.box_y0, resp.box_y1)), y1 = Mathf.Clamp01(Mathf.Max(resp.box_y0, resp.box_y1));
        if (x1 - x0 < 0.01f || y1 - y0 < 0.01f) return; // no usable box
        try
        {
            label.SetBox(PhotoCapturer.ImageBoxToWorld(capture, x0, y0, x1, y1, label.Anchor));

            // Crop the object out of the photo (8% margin) for the label picture.
            var photoTex = new Texture2D(2, 2);
            photoTex.LoadImage(capture.jpg);
            float mx = (x1 - x0) * 0.08f, my = (y1 - y0) * 0.08f;
            int px0 = Mathf.Clamp(Mathf.RoundToInt((x0 - mx) * photoTex.width), 0, photoTex.width - 2);
            int px1 = Mathf.Clamp(Mathf.RoundToInt((x1 + mx) * photoTex.width), px0 + 2, photoTex.width);
            // image y is top-down, texture y is bottom-up
            int py0 = Mathf.Clamp(Mathf.RoundToInt((1f - (y1 + my)) * photoTex.height), 0, photoTex.height - 2);
            int py1 = Mathf.Clamp(Mathf.RoundToInt((1f - (y0 - my)) * photoTex.height), py0 + 2, photoTex.height);
            var crop = new Texture2D(px1 - px0, py1 - py0, TextureFormat.RGB24, false);
            crop.SetPixels(photoTex.GetPixels(px0, py0, px1 - px0, py1 - py0));
            crop.Apply();
            Destroy(photoTex);
            label.SetThumbnail(crop, thumbnailMaterial);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[CubeVoice] Could not show object box/picture: " + e.Message);
        }
    }

    IEnumerator ServerHealthLoop()
    {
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
                    bool ok = req.result == UnityWebRequest.Result.Success;
                    DebugPanel.SetServerStatus(ok ? $"ok {ms} ms" : $"UNREACHABLE ({req.error})");
                    if (serverWasOk != ok)
                    {
                        if (ok) Debug.Log($"[CubeVoice] PC server reachable ({ms} ms)");
                        else Debug.LogWarning($"[CubeVoice] PC server check failed: {serverUrl} {req.error}");
                    }
                    serverWasOk = ok;
                }
            }
            yield return new WaitForSeconds(10f);
        }
    }

    // ======================= helpers =======================

    static void Status(string s, DebugPanel.Status st) => DebugPanel.SetAssistant(s, st);

    static string LevelBar(float rms)
    {
        int bars = Mathf.Clamp(Mathf.RoundToInt(rms / 0.01f), 0, 10);
        return "[" + new string('|', bars) + new string('.', 10 - bars) + "]";
    }

    static byte[] ToWav(float[] samples, int rate)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            int dataBytes = samples.Length * 2;
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + dataBytes);
            w.Write(new[] { 'W', 'A', 'V', 'E' });
            w.Write(new[] { 'f', 'm', 't', ' ' }); w.Write(16); w.Write((short)1);
            w.Write((short)1); w.Write(rate); w.Write(rate * 2);
            w.Write((short)2); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(dataBytes);
            foreach (var s in samples) w.Write((short)(Mathf.Clamp(s, -1f, 1f) * short.MaxValue));
            return ms.ToArray();
        }
    }

    [Serializable] class VisionRequest
    {
        public string mode = "identify";
        public string image = "";
        public string audio = "";
        public string label_id = "";
        public string language = "pt";
        public string question = "";
    }

    [Serializable] class VisionResponse
    {
        public string intent, label_id, title, description, answer, confidence, transcript, language, error;
        public float box_x0, box_y0, box_x1, box_y1;
    }
}
