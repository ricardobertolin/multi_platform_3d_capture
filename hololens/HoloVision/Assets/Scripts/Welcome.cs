using System;
using Microsoft.MixedReality.Toolkit.UI;
using UnityEngine;
#if UNITY_EDITOR_WIN || UNITY_WSA
using UnityEngine.Windows.Speech;
#endif

/// <summary>
/// Welcome card shown when the app opens, for someone who doesn't know the commands yet: what the app does and
/// the 4-5 things to try first (Portuguese by default, English with one press). It follows your view lazily until
/// you press OK or say "got it" / "okay"; "show welcome" brings it back. Same file in every app of the workspace,
/// only the texts change (set by HoloLensProjectSetup.UpdateSceneComponents).
/// </summary>
public class Welcome : MonoBehaviour
{
    public static Welcome Instance { get; private set; }

    public GameObject buttonPrefab;   // MRTK PressableButtonHoloLens2
    public Material plateMaterial;
    public string title = "WELCOME";
    [TextArea(5, 15)] public string textPt = "";
    [TextArea(5, 15)] public string textEn = "";
    public float distance = 0.9f;

    Transform card;
    TextMesh text;
    bool english;
    bool visible;
    ButtonConfigHelper langButton;

#if UNITY_EDITOR_WIN || UNITY_WSA
    KeywordRecognizer recognizer;
    float nextCheck;
#endif

    void Awake() => Instance = this;

    void Start()
    {
        Build();
        Show();
        StartVoice();
    }

    void Build()
    {
        card = new GameObject("Card").transform;
        card.SetParent(transform, false);

        var body = new GameObject("Text");
        body.transform.SetParent(card, false);
        text = body.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.font = font;
        body.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        text.fontSize = 48;
        text.characterSize = 0.0042f;
        text.anchor = TextAnchor.LowerCenter;
        text.alignment = TextAlignment.Left;
        text.richText = true;
        text.color = Color.white;
        body.transform.localPosition = new Vector3(0, 0.0f, 0);
        var plate = body.AddComponent<PanelPlate>();
        plate.plateMaterial = plateMaterial;
        plate.padding = 0.02f;

        if (buttonPrefab != null)
        {
            AddButton("OK", new Vector3(0.035f, -0.035f, 0), Hide);
            langButton = AddButton("English", new Vector3(-0.035f, -0.035f, 0), () => { english = !english; Refresh(); });
        }
        Refresh();
    }

    ButtonConfigHelper AddButton(string label, Vector3 pos, Action onClick)
    {
        var b = Instantiate(buttonPrefab, card);
        b.name = "Button " + label;
        b.transform.localPosition = pos;
        b.transform.localScale = Vector3.one * 1.4f;
        var cfg = b.GetComponent<ButtonConfigHelper>();
        if (cfg == null) return null;
        cfg.MainLabelText = label;
        cfg.SeeItSayItLabelEnabled = false;
        cfg.IconStyle = ButtonIconStyle.None;
        cfg.OnClick.AddListener(() => onClick());
        return cfg;
    }

    void Refresh()
    {
        if (text == null) return;
        string body = english ? textEn : textPt;
        string foot = english
            ? "\n<color=#99AABB>Say \"got it\" or press OK.  \"show welcome\" shows this again.</color>"
            : "\n<color=#99AABB>Diga \"got it\" ou aperte OK.  \"show welcome\" mostra de novo.\n" +
              "Os comandos de voz são em inglês (o HoloLens não reconhece português);\n" +
              "para falar português use \"assistant\" (quando o app tem assistente).</color>";
        string lang = english
            ? "<color=#88DDFF>Idioma: aperte \"Português\" ou diga \"portuguese\"</color>"
            : "<color=#88DDFF>Language: press \"English\" or say \"english\"</color>";
        text.text = $"<color=#FFD633><b>{title}</b></color>\n{lang}\n\n{body}\n{foot}";
        if (langButton != null) langButton.MainLabelText = english ? "Português" : "English";
    }

    public static void Show()
    {
        if (Instance == null || Instance.card == null) return;
        Instance.visible = true;
        Instance.card.gameObject.SetActive(true);
        Instance.Place(true);
    }

    public static void Hide()
    {
        if (Instance == null || Instance.card == null) return;
        Instance.visible = false;
        Instance.card.gameObject.SetActive(false);
    }

    public static bool IsOpen => Instance != null && Instance.visible;

    void Place(bool snap)
    {
        var cam = Camera.main;
        if (cam == null) return;
        var head = cam.transform;
        Vector3 fwd = head.forward; fwd.y = 0;
        fwd = fwd.sqrMagnitude < 1e-4f ? Vector3.forward : fwd.normalized;
        Vector3 want = head.position + fwd * distance + Vector3.down * 0.02f;
        // follow lazily: only when it drifts out of the comfortable view
        if (snap || Vector3.Angle(head.forward, card.position - head.position) > 22f || Vector3.Distance(card.position, want) > 0.6f)
            targetPos = want;
        card.position = snap ? targetPos : Vector3.Lerp(card.position, targetPos, Time.deltaTime * 3f);
        card.rotation = Quaternion.LookRotation(card.position - head.position, Vector3.up);
    }
    Vector3 targetPos;

    void Update()
    {
        if (visible) Place(false);
#if UNITY_EDITOR_WIN || UNITY_WSA
        // the app pauses speech while recording; start again when the system is back
        if (recognizer != null && Time.time > nextCheck)
        {
            nextCheck = Time.time + 3f;
            try
            {
                if (!recognizer.IsRunning && PhraseRecognitionSystem.Status == SpeechSystemStatus.Running) recognizer.Start();
            }
            catch (Exception e) { Debug.LogWarning("[CubeVoice] welcome voice: " + e.Message); }
        }
#endif
    }

    void StartVoice()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        try
        {
            recognizer = new KeywordRecognizer(new[] { "got it", "okay", "show welcome", "english", "portuguese" }, ConfidenceLevel.Medium);
            recognizer.OnPhraseRecognized += a =>
            {
                switch (a.text)
                {
                    case "got it": case "okay": Hide(); break;
                    case "show welcome": Show(); break;
                    case "english": if (visible) { english = true; Refresh(); } break;
                    case "portuguese": if (visible) { english = false; Refresh(); } break;
                }
            };
            recognizer.Start();
        }
        catch (Exception e) { Debug.LogWarning("[CubeVoice] welcome voice unavailable: " + e.Message); }
#endif
    }

    void OnDestroy()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer != null) { if (recognizer.IsRunning) recognizer.Stop(); recognizer.Dispose(); }
#endif
    }
}
