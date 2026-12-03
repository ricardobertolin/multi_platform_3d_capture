using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// Floating debug panel for HoloLens: lazily follows the head and shows the assistant status,
/// the last recognized phrase, the last action and recent log messages.
/// The assistant status is color coded on the "Assistant:" line and on the panel background:
///   gray = idle, cyan = listening, yellow = thinking, green = done, red = error/not understood.
/// Other scripts call DebugPanel.SetVoiceStatus / SetHeard / SetAction / SetAssistant.
/// </summary>
[RequireComponent(typeof(TextMesh))]
public class DebugPanel : MonoBehaviour
{
    public enum Status { Idle, Listening, Thinking, Done, Error }

    public static DebugPanel Instance { get; private set; }

    [Tooltip("Distance in front of the head (m).")] public float distance = 1.2f;
    [Tooltip("Height above eye level (m).")] public float height = 0.22f;
    [Tooltip("How fast the panel catches up with the head.")] public float followSpeed = 3f;
    [Tooltip("Number of recent log lines to show.")] public int maxLogLines = 6;
    [Tooltip("Seconds a Done/Error status stays colored before going back to idle.")] public float statusHold = 4f;
    [Tooltip("Show the full panel at start (off: hidden until \"show debug\"; while hidden only the assistant line pops up when it is busy).")]
    public bool startVisible = false;

    /// <summary>True while a photo is taken: nothing of the panel may show.</summary>
    public static bool Capturing;
    bool userVisible;
    MeshRenderer rend;

    TextMesh text;
    PanelPlate plate;
    string voiceStatus = "not started";
    string serverStatus = "checking...";
    string heard = "-";
    string action = "-";
    string assistant = "say \"assistant\", then speak (pt/en)";
    Status status = Status.Idle;
    float statusTime;
    readonly Queue<string> logLines = new Queue<string>();
    bool dirty = true;

    public static void SetVoiceStatus(string s) { if (Instance) { Instance.voiceStatus = s; Instance.dirty = true; } }
    public static void SetServerStatus(string s) { if (Instance && Instance.serverStatus != s) { Instance.serverStatus = s; Instance.dirty = true; } }
    public static void SetHeard(string s) { if (Instance) { Instance.heard = s; Instance.dirty = true; } }
    public static void SetAction(string s) { if (Instance) { Instance.action = s; Instance.dirty = true; } }
    public static void SetAssistant(string s) { if (Instance) { Instance.assistant = s; Instance.dirty = true; } }
    public static void SetAssistant(string s, Status st)
    {
        if (!Instance) return;
        Instance.assistant = s;
        Instance.status = st;
        Instance.statusTime = Time.time;
        Instance.dirty = true;
        if (Instance.plate != null) Instance.plate.SetColor(PlateColor(st));
    }
    public static void Toggle(bool visible) { if (Instance) { Instance.userVisible = visible; Instance.dirty = true; } }
    public static bool Visible => Instance && Instance.userVisible;
    /// <summary>Last PC server status ("checking...", "ok 120 ms", "UNREACHABLE (...)"), for ServerLight.</summary>
    public static string ServerStatus => Instance ? Instance.serverStatus : null;

    static string TextColor(Status s)
    {
        switch (s)
        {
            case Status.Listening: return "#33E5FF";
            case Status.Thinking: return "#FFD633";
            case Status.Done: return "#55FF77";
            case Status.Error: return "#FF5555";
            default: return "#CCCCCC";
        }
    }

    static Color PlateColor(Status s)
    {
        switch (s)
        {
            case Status.Listening: return new Color(0.00f, 0.22f, 0.28f);
            case Status.Thinking: return new Color(0.28f, 0.22f, 0.00f);
            case Status.Done: return new Color(0.02f, 0.22f, 0.06f);
            case Status.Error: return new Color(0.30f, 0.02f, 0.02f);
            default: return new Color(0.06f, 0.06f, 0.08f);
        }
    }

    void Awake()
    {
        Instance = this;
        text = GetComponent<TextMesh>();
        plate = GetComponent<PanelPlate>();
        rend = GetComponent<MeshRenderer>();
        userVisible = startVisible;
        rend.enabled = userVisible;
        Application.logMessageReceived += OnLog;
    }

    void OnDestroy()
    {
        Application.logMessageReceived -= OnLog;
        if (Instance == this) Instance = null;
    }

    void OnLog(string condition, string stackTrace, LogType type)
    {
        // Keep our own tagged messages plus anything that is a problem.
        bool ours = condition.StartsWith("[CubeVoice]") || condition.StartsWith("[Debug]");
        if (!ours && type == LogType.Log) return;
        string prefix = type == LogType.Log ? "" : type == LogType.Warning ? "WARN " : "ERR ";
        string line = prefix + condition.Split('\n')[0].Replace("[CubeVoice] ", "");
        if (line.Length > 80) line = line.Substring(0, 80) + "...";
        logLines.Enqueue(line);
        while (logLines.Count > maxLogLines) logLines.Dequeue();
        dirty = true;
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        if (cam != null)
        {
            var t = cam.transform;
            Vector3 target = t.position + t.forward * distance + Vector3.up * height;
            transform.position = Vector3.Lerp(transform.position, target, Time.deltaTime * followSpeed);
            transform.rotation = Quaternion.LookRotation(transform.position - t.position, Vector3.up);
        }

        // Done / Error fade back to idle after a few seconds (the text stays).
        if ((status == Status.Done || status == Status.Error) && Time.time - statusTime > statusHold)
        {
            status = Status.Idle;
            if (plate != null) plate.SetColor(PlateColor(status));
            dirty = true;
        }

        // hidden: only the status line pops up while something is going on (listening, thinking, result)
        bool peek = !userVisible && status != Status.Idle;
        bool show = (userVisible || peek) && !Capturing;
        if (rend.enabled != show) { rend.enabled = show; dirty = true; }
        if (peek != lastPeek) { lastPeek = peek; dirty = true; }

        if (dirty && peek)
        {
            dirty = false;
            var sb = new StringBuilder();
            AppendWrapped(sb, "<b>Assistant:</b> " + assistant, TextColor(status));
            text.text = sb.ToString().TrimEnd();
        }
        else if (dirty)
        {
            dirty = false;
            var sb = new StringBuilder();
            // Most important line first, so it stays inside the HoloLens field of view.
            AppendWrapped(sb, "<b>Assistant:</b> " + assistant, TextColor(status));
            AppendWrapped(sb, "Heard: " + heard, null);
            AppendWrapped(sb, "Action: " + action, null);
            AppendWrapped(sb, "Voice: " + voiceStatus + "  |  PC: " + serverStatus, null);
            foreach (var l in logLines) AppendWrapped(sb, l, "#88AA99");
            text.text = sb.ToString().TrimEnd();
        }
    }

    bool lastPeek;

    const int WrapChars = 42;

    // TextMesh has no word wrap: break long lines so the panel stays narrow.
    static void AppendWrapped(StringBuilder sb, string line, string color)
    {
        string open = color != null ? $"<color={color}>" : "", close = color != null ? "</color>" : "";
        while (VisibleLength(line) > WrapChars)
        {
            int cut = line.LastIndexOf(' ', WrapChars);
            if (cut <= 0) cut = WrapChars;
            sb.Append(open).Append(line.Substring(0, cut)).Append(close).AppendLine();
            line = "  " + line.Substring(cut).TrimStart();
        }
        sb.Append(open).Append(line).Append(close).AppendLine();
    }

    // "<b>" tags do not take space on screen.
    static int VisibleLength(string s) => s.Replace("<b>", "").Replace("</b>", "").Length;
}
