using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.MixedReality.Toolkit.UI;
using UnityEngine;
#if UNITY_EDITOR_WIN || UNITY_WSA
using UnityEngine.Windows.Speech;
#endif

/// <summary>
/// HoloPlay hub: a floating lobby with one big button per game, voice commands (English keywords on the
/// HoloLens, no PC needed), the palm-up hand menu and the help panel. Opening a game hides the lobby and the others.
///   global voice: "menu", "open chess" / "open piano", "place here" (on the table you look at), "bring it here",
///   "help", "close help", "hide debug" / "show debug"; each game adds its own commands.
/// </summary>
public class PlayRoom : MonoBehaviour
{
    public static PlayRoom Instance { get; private set; }

    public GameObject buttonPrefab;   // MRTK PressableButtonHoloLens2
    public Material plateMaterial;
    public PlayGame[] games;

    public PlayGame Active { get; private set; }

    GameObject lobby;
    readonly Dictionary<string, List<(PlayGame game, Action action)>> phrases =
        new Dictionary<string, List<(PlayGame, Action)>>(StringComparer.OrdinalIgnoreCase);
    float nextSpeechCheck;
    const int SpatialMask = 1 << 31;

#if UNITY_EDITOR_WIN || UNITY_WSA
    KeywordRecognizer recognizer;
#endif

    void Awake() => Instance = this;

    void Start()
    {
        foreach (var g in games) g.gameObject.SetActive(false);
        BuildLobby();

        void Global(string p, Action a) => AddPhrase(p, null, a);
        Global("menu", ShowLobby);
        Global("main menu", ShowLobby);
        Global("games", ShowLobby);
        foreach (var g in games)
        {
            var game = g;
            Global("open " + g.Title.ToLowerInvariant(), () => Open(game));
            Global("play " + g.Title.ToLowerInvariant(), () => Open(game));
            foreach (var (phrase, action) in g.Commands()) AddPhrase(phrase, g, action);
        }
        Global("place here", PlaceHere);
        Global("put it here", PlaceHere);
        Global("bring it here", BringHere);
        Global("options", () => HandMenu.Instance?.OpenInFront());
        Global("show options", () => HandMenu.Instance?.OpenInFront());
        Global("close options", () => HandMenu.Instance?.Close());
        Global("help", () => HelpPanel.Show());
        Global("show help", () => HelpPanel.Show());
        Global("close help", () => HelpPanel.Hide());
        Global("portuguese help", () => HelpPanel.Show(true));
        Global("english help", () => HelpPanel.Show(false));
        Global("hide debug", () => DebugPanel.Toggle(false));
        Global("show debug", () => DebugPanel.Toggle(true));
        StartKeywords();
        ShowLobby();
    }

    void AddPhrase(string p, PlayGame g, Action a)
    {
        if (!phrases.TryGetValue(p, out var list)) phrases[p] = list = new List<(PlayGame, Action)>();
        list.Add((g, a));
    }

    // ---------------- lobby / games ----------------

    void BuildLobby()
    {
        lobby = new GameObject("Lobby");
        lobby.transform.SetParent(transform, false);
        float width = 0.12f * games.Length + 0.06f;
        var plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(plate.GetComponent<Collider>());
        plate.transform.SetParent(lobby.transform, false);
        plate.transform.localPosition = new Vector3(0, -0.005f, 0.012f);
        plate.transform.localScale = new Vector3(width, 0.2f, 0.004f);
        if (plateMaterial != null) plate.GetComponent<Renderer>().sharedMaterial = plateMaterial;

        Label(lobby.transform, "<b>HOLOPLAY</b>", new Vector3(0, 0.07f, 0), 0.006f, new Color(1f, 0.84f, 0.2f));
        Label(lobby.transform, "pick a game - press it or say \"open chess\"", new Vector3(0, 0.045f, 0), 0.0025f, new Color(0.8f, 0.85f, 0.9f));
        for (int i = 0; i < games.Length; i++)
        {
            var game = games[i];
            float x = (i - (games.Length - 1) / 2f) * 0.12f;
            if (buttonPrefab != null)
            {
                var b = Instantiate(buttonPrefab, lobby.transform);
                b.name = "Open " + game.Title;
                b.transform.localPosition = new Vector3(x, 0f, 0f);
                b.transform.localScale = Vector3.one * 2.6f;
                var cfg = b.GetComponent<ButtonConfigHelper>();
                if (cfg != null)
                {
                    cfg.MainLabelText = game.Title;
                    cfg.SeeItSayItLabelEnabled = false;
                    cfg.IconStyle = ButtonIconStyle.None;
                    cfg.OnClick.AddListener(() => Open(game));
                }
            }
            Label(lobby.transform, game.Description, new Vector3(x, -0.06f, 0), 0.0022f, new Color(0.75f, 0.8f, 0.85f));
        }
        Label(lobby.transform, "\"help\" for commands  -  palm up: MENU on the wrist", new Vector3(0, -0.088f, 0), 0.0022f, new Color(0.55f, 0.65f, 0.7f));
    }

    static void Label(Transform parent, string text, Vector3 pos, float size, Color color)
    {
        var go = new GameObject("label");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        var tm = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        tm.font = font;
        go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        tm.fontSize = 48;
        tm.characterSize = size;
        tm.anchor = TextAnchor.MiddleCenter;
        tm.alignment = TextAlignment.Center;
        tm.richText = true;
        tm.color = color;
        tm.text = text;
    }

    public void ShowLobby()
    {
        if (Active != null) { Active.OnClose(); Active.gameObject.SetActive(false); Active = null; }
        var head = Camera.main.transform;
        Vector3 fwd = head.forward; fwd.y = 0; fwd = fwd.sqrMagnitude < 1e-4f ? Vector3.forward : fwd.normalized;
        lobby.transform.SetPositionAndRotation(head.position + fwd * 0.75f + Vector3.down * 0.05f, Quaternion.LookRotation(fwd));
        lobby.SetActive(true);
        UpdateMenuAndHelp();
        DebugPanel.SetAssistant("lobby - pick a game", DebugPanel.Status.Idle);
    }

    public void Open(PlayGame game)
    {
        if (game == null) return;
        if (Active != null && Active != game) { Active.OnClose(); Active.gameObject.SetActive(false); }
        lobby.SetActive(false);
        bool wasActive = Active == game;
        Active = game;
        if (!wasActive)
        {
            game.gameObject.SetActive(true);
            game.PlaceInFront();
            game.OnOpen();
            Sfx.Play(Sfx.Kind.Select, game.transform.position);
        }
        UpdateMenuAndHelp();
    }

    void UpdateMenuAndHelp()
    {
        var items = new List<(string, Action)> { ("Menu", ShowLobby) };
        foreach (var g in games) { var game = g; items.Add((g.Title, () => Open(game))); }
        items.Add(("Place here", PlaceHere));
        items.Add(("Bring here", BringHere));
        if (Active != null) items.AddRange(Active.MenuItems());
        items.Add(("Help", HelpPanel.ToggleOpen));
        HandMenu.Instance?.SetItems(items);

        string gameEn = Active != null ? Active.HelpEn : string.Join("\n", games.Select(g => $"<color=#FFD633>{g.Title.ToUpper()}</color>  {g.Description.Replace("\n", " ")}"));
        string gamePt = Active != null ? Active.HelpPt : gameEn;
        HelpPanel.SetTexts(GlobalHelpEn, gameEn, GlobalHelpPt, gamePt);
    }

    /// <summary>Put the open game on the real surface you look at (table, floor).</summary>
    void PlaceHere()
    {
        if (Active == null) { DebugPanel.SetAction("open a game first"); return; }
        var head = Camera.main.transform;
        if (Physics.Raycast(head.position, head.forward, out var hit, 4f, SpatialMask) && hit.normal.y > 0.7f)
        {
            Active.PlaceOn(hit.point);
            Sfx.Play(Sfx.Kind.Place, hit.point);
            DebugPanel.SetAction($"{Active.Title} placed on the surface ({hit.distance:0.0} m)");
        }
        else
        {
            Sfx.Play(Sfx.Kind.Error, head.position + head.forward);
            DebugPanel.SetAction("no flat surface there - look at a table or the floor");
        }
    }

    void BringHere()
    {
        if (Active == null) { ShowLobby(); return; }
        Active.PlaceInFront();
    }

    const string H = "<color=#FFD633>", E = "</color>";

    const string GlobalHelpEn =
        H + "<b>HOLOPLAY - HELP</b>" + E + "   (say \"close help\")\n" +
        "Voice works offline (English keywords).\n" +
        "\n" +
        H + "GAMES" + E + "  menu - open chess - open piano\n" +
        "     open archery - open stargaze\n" +
        H + "PLACE" + E + "  place here (on the table / floor you look at)\n" +
        "     bring it here - or grab the blue bar\n" +
        H + "MENU" + E + "  palm facing you -> MENU button on the forearm:\n" +
        "     touch it with the other hand or look at it 1 s\n" +
        "     or say \"options\" / \"close options\"\n" +
        H + "PANELS" + E + "  help / close help / portuguese help\n" +
        "     hide debug / show debug";

    const string GlobalHelpPt =
        H + "<b>HOLOPLAY - AJUDA</b>" + E + "   (diga \"close help\")\n" +
        "A voz funciona sem PC (comandos em inglês).\n" +
        "\n" +
        H + "JOGOS" + E + "  menu - open chess - open piano\n" +
        "     open archery - open stargaze\n" +
        H + "POSIÇÃO" + E + "  place here (na mesa / chão que você olha)\n" +
        "     bring it here - ou pegue a barra azul\n" +
        H + "MENU" + E + "  palma virada p/ você -> botão MENU no pulso:\n" +
        "     toque com a outra mão ou olhe para ele 1 s\n" +
        "     ou diga \"options\" / \"close options\"\n" +
        H + "PAINÉIS" + E + "  help / close help / english help\n" +
        "     hide debug / show debug";

    // ---------------- voice ----------------

    void StartKeywords()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        try
        {
            PhraseRecognitionSystem.OnError += code => Debug.LogWarning("[CubeVoice] Speech system error: " + code);
            PhraseRecognitionSystem.OnStatusChanged += s => DebugPanel.SetVoiceStatus(s == SpeechSystemStatus.Running ? "listening" : s.ToString());
            recognizer = new KeywordRecognizer(phrases.Keys.ToArray(), ConfidenceLevel.Low);
            recognizer.OnPhraseRecognized += args =>
            {
                DebugPanel.SetHeard($"\"{args.text}\" ({args.confidence})");
                if (!phrases.TryGetValue(args.text, out var list)) return;
                foreach (var (game, action) in list)
                {
                    if (game != null && game != Active) continue; // game commands only while that game is open
                    if (game != null && args.confidence == ConfidenceLevel.Low && args.text.StartsWith("new ")) return; // "new game" must be clear
                    try { action(); } catch (Exception e) { Debug.LogWarning($"[CubeVoice] {args.text}: {e.Message}"); }
                }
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
        if (recognizer == null || Time.time < nextSpeechCheck) return;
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

    void OnDestroy()
    {
#if UNITY_EDITOR_WIN || UNITY_WSA
        if (recognizer != null) { if (recognizer.IsRunning) recognizer.Stop(); recognizer.Dispose(); }
#endif
    }
}
