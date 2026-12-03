using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR_WIN || UNITY_WSA
using UnityEngine.Windows.Speech;
#endif

/// <summary>
/// Fixed English voice keywords (offline Windows speech on the HoloLens - it has no Portuguese
/// speech recognition; Portuguese goes through "assistant" + the PC server).
/// Shape commands act on the shape you are looking at, otherwise on the selected one
/// (see <see cref="ShapeManager.CurrentTarget"/>). The full list is in HelpPanel ("help").
/// </summary>
[RequireComponent(typeof(ShapeManager))]
public class VoiceCommands : MonoBehaviour
{
    // phrase -> (action, amount)
    static readonly Dictionary<string, (ShapeObject.Action action, float amount)> ActionPhrases =
        new Dictionary<string, (ShapeObject.Action, float)>(StringComparer.OrdinalIgnoreCase)
    {
        { "move up", (ShapeObject.Action.Up, 1) },
        { "move down", (ShapeObject.Action.Down, 1) },
        { "move left", (ShapeObject.Action.Left, 1) },
        { "move right", (ShapeObject.Action.Right, 1) },
        { "come closer", (ShapeObject.Action.Closer, 1) },
        { "closer", (ShapeObject.Action.Closer, 1) },
        { "go away", (ShapeObject.Action.Farther, 1) },
        { "farther", (ShapeObject.Action.Farther, 1) },
        { "bigger", (ShapeObject.Action.Bigger, 1) },
        { "smaller", (ShapeObject.Action.Smaller, 1) },
        { "much bigger", (ShapeObject.Action.Bigger, 3) },
        { "much smaller", (ShapeObject.Action.Smaller, 3) },
        { "rotate", (ShapeObject.Action.Rotate, 1) },
        { "rotate right", (ShapeObject.Action.Rotate, 1) },
        { "rotate left", (ShapeObject.Action.Rotate, -1) },
        { "come here", (ShapeObject.Action.Reset, 1) },
        { "reset", (ShapeObject.Action.Reset, 1) },
        { "change color", (ShapeObject.Action.Color, 1) },
    };

    static readonly Dictionary<string, ShapeManager.Shape> CreatePhrases = new Dictionary<string, ShapeManager.Shape>(StringComparer.OrdinalIgnoreCase)
    {
        { "add cube", ShapeManager.Shape.Cube },
        { "add sphere", ShapeManager.Shape.Sphere },
        { "add ball", ShapeManager.Shape.Sphere },
        { "add cylinder", ShapeManager.Shape.Cylinder },
        { "add capsule", ShapeManager.Shape.Capsule },
        { "add pyramid", ShapeManager.Shape.Pyramid },
        { "add cone", ShapeManager.Shape.Cone },
    };

    static readonly Dictionary<string, Color> ColorPhrases = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
    {
        { "make it red", new Color(1f, 0.1f, 0.1f) },
        { "make it blue", new Color(0.15f, 0.35f, 1f) },
        { "make it green", new Color(0.1f, 0.9f, 0.2f) },
        { "make it yellow", new Color(1f, 0.9f, 0.1f) },
        { "make it orange", new Color(1f, 0.5f, 0f) },
        { "make it purple", new Color(0.6f, 0.2f, 1f) },
        { "make it pink", new Color(1f, 0.4f, 0.75f) },
        { "make it white", Color.white },
    };

    // Other commands -> handler (wired in Start).
    Dictionary<string, Action> otherPhrases;

    ShapeManager manager;

#if UNITY_EDITOR_WIN || UNITY_WSA
    KeywordRecognizer recognizer;
#endif

    void Start()
    {
        manager = GetComponent<ShapeManager>();
        otherPhrases = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase)
        {
            { "remove this", () => { manager.SaveUndo(); manager.Remove(manager.CurrentTarget()); } },
            { "delete this", () => { manager.SaveUndo(); manager.Remove(manager.CurrentTarget()); } },
            { "remove all", () => { manager.SaveUndo(); manager.RemoveAll(); } },
            { "duplicate", () => { manager.SaveUndo(); manager.Duplicate(manager.CurrentTarget()); } },
            { "copy this", () => { manager.SaveUndo(); manager.Duplicate(manager.CurrentTarget()); } },
            { "undo", () => manager.Undo() },
            { "next object", () => manager.SelectNext(1) },
            { "previous object", () => manager.SelectNext(-1) },
            { "spin", () => { manager.SaveUndo(); manager.SetSpin(manager.CurrentTarget(), true); } },
            { "stop", () => manager.StopAllSpinning() },
            { "stop spinning", () => manager.StopAllSpinning() },
            { "line up", () => { manager.SaveUndo(); manager.LineUp(); } },
            { "show names", () => manager.SetLabelsVisible(true) },
            { "hide names", () => manager.SetLabelsVisible(false) },
            { "help", () => HelpPanel.Show() },
            { "show help", () => HelpPanel.Show() },
            { "close help", () => HelpPanel.Hide() },
            { "hide help", () => HelpPanel.Hide() },
            { "portuguese help", () => HelpPanel.Show(true) },
            { "help in portuguese", () => HelpPanel.Show(true) },
            { "english help", () => HelpPanel.Show(false) },
            { "hide debug", () => DebugPanel.Toggle(false) },
            { "show debug", () => DebugPanel.Toggle(true) },
            { "assistant", StartAssistant },
        };
        Debug.Log("[CubeVoice] Voice commands started");

#if UNITY_EDITOR_WIN || UNITY_WSA
        try
        {
            PhraseRecognitionSystem.OnError += code =>
            {
                Debug.LogError("[CubeVoice] Speech system error: " + code);
                DebugPanel.SetVoiceStatus("ERROR " + code);
            };
            PhraseRecognitionSystem.OnStatusChanged += status =>
            {
                Debug.Log("[CubeVoice] Speech system status: " + status);
                DebugPanel.SetVoiceStatus(status == SpeechSystemStatus.Running ? "listening" : status.ToString());
            };

            var keywords = new List<string>(ActionPhrases.Keys);
            keywords.AddRange(CreatePhrases.Keys);
            keywords.AddRange(ColorPhrases.Keys);
            keywords.AddRange(otherPhrases.Keys);
            recognizer = new KeywordRecognizer(keywords.ToArray(), ConfidenceLevel.Low);
            recognizer.OnPhraseRecognized += OnPhraseRecognized;
            recognizer.Start();
            DebugPanel.SetVoiceStatus(recognizer.IsRunning ? "listening" : "start requested");
            Debug.Log($"[CubeVoice] Recognizer running={recognizer.IsRunning}, {keywords.Count} phrases");
        }
        catch (Exception e)
        {
            Debug.LogError("[CubeVoice] Speech recognition unavailable: " + e.Message);
            DebugPanel.SetVoiceStatus("UNAVAILABLE: " + e.Message);
        }
#else
        DebugPanel.SetVoiceStatus("not supported on this platform");
#endif
    }

    void StartAssistant()
    {
        manager.CurrentTarget(); // remember what the user is looking at now
        var assistant = GetComponent<VoiceAssistant>();
        if (assistant != null) assistant.StartListening();
        else Debug.LogWarning("[CubeVoice] No VoiceAssistant component");
    }

#if UNITY_EDITOR_WIN || UNITY_WSA
    void OnPhraseRecognized(PhraseRecognizedEventArgs args)
    {
        string text = args.text;
        Debug.Log($"[CubeVoice] Heard \"{text}\" ({args.confidence})");
        DebugPanel.SetHeard($"\"{text}\" ({args.confidence})");
        Handle(text);
    }
#endif

    /// <summary>Run a fixed command by its phrase (also usable from other scripts / tests).</summary>
    public void Handle(string text)
    {
        if (CreatePhrases.TryGetValue(text, out var shape)) { manager.SaveUndo(); manager.Create(shape); return; }
        if (ColorPhrases.TryGetValue(text, out var color))
        {
            manager.SaveUndo();
            manager.Apply(manager.CurrentTarget(), ShapeObject.Action.Color, 1f, color);
            return;
        }
        if (ActionPhrases.TryGetValue(text, out var a))
        {
            manager.SaveUndo();
            manager.Apply(manager.CurrentTarget(), a.action, a.amount);
            return;
        }
        if (otherPhrases.TryGetValue(text, out var handler)) handler();
    }

    /// <summary>
    /// Stop keyword listening while the assistant records (the recognizer would hear the phrase too).
    /// MRTK's own speech commands also run on the shared phrase recognition system, so shut it down.
    /// </summary>
    public void PauseKeywords()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer != null && recognizer.IsRunning) recognizer.Stop();
        if (PhraseRecognitionSystem.Status == SpeechSystemStatus.Running)
            PhraseRecognitionSystem.Shutdown();
        Debug.Log("[CubeVoice] Speech system paused for recording: " + PhraseRecognitionSystem.Status);
#endif
    }

    /// <summary>Restart the speech system and keyword listening after PauseKeywords.</summary>
    public void ResumeKeywords()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (PhraseRecognitionSystem.Status != SpeechSystemStatus.Running)
            PhraseRecognitionSystem.Restart();
        if (recognizer != null && !recognizer.IsRunning) recognizer.Start();
        Debug.Log($"[CubeVoice] Speech system resumed: {PhraseRecognitionSystem.Status}, recognizer running={recognizer?.IsRunning}");
#endif
    }

    /// <summary>True when the speech system is no longer running.</summary>
    public bool KeywordsPaused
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
        if (recognizer != null)
        {
            if (recognizer.IsRunning) recognizer.Stop();
            recognizer.Dispose();
        }
#endif
    }
}
