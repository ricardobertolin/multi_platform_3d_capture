using UnityEngine;

/// <summary>
/// Help panel listing every command, in English or Portuguese, in two columns.
/// Open with the voice command "help" or the Help button of the hand menu; close with "close help".
/// While it is open the debug panel is hidden (they would overlap).
/// Expects two child TextMesh objects named "Left" and "Right" (created by the setup menu).
/// </summary>
public class HelpPanel : MonoBehaviour
{
    public static HelpPanel Instance { get; private set; }

    [Tooltip("Distance in front of the head (m).")] public float distance = 1.2f;
    [Tooltip("Height relative to eye level (m).")] public float height = 0.0f;
    [Tooltip("How fast the panel catches up with the head.")] public float followSpeed = 2f;

    public TextMesh left, right;
    public bool portuguese;

    bool debugWasVisible;

    public static bool IsOpen => Instance != null && Instance.gameObject.activeSelf;

    void Awake()
    {
        Instance = this;
        gameObject.SetActive(false);
    }

    public static void Show(bool? inPortuguese = null)
    {
        if (Instance == null) return;
        if (inPortuguese.HasValue) Instance.portuguese = inPortuguese.Value;
        if (!Instance.gameObject.activeSelf)
        {
            Instance.debugWasVisible = DebugPanel.Visible;
            DebugPanel.Toggle(false);
            Instance.PlaceNow();
            Instance.gameObject.SetActive(true);
        }
        Instance.Fill();
    }

    public static void Hide()
    {
        if (Instance == null || !Instance.gameObject.activeSelf) return;
        Instance.gameObject.SetActive(false);
        if (Instance.debugWasVisible) DebugPanel.Toggle(true);
    }

    public static void ToggleOpen()
    {
        if (IsOpen) Hide(); else Show();
    }

    void PlaceNow()
    {
        var cam = Camera.main;
        if (cam == null) return;
        var t = cam.transform;
        transform.position = t.position + t.forward * distance + Vector3.up * height;
        transform.rotation = Quaternion.LookRotation(transform.position - t.position, Vector3.up);
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        if (cam == null) return;
        var t = cam.transform;
        Vector3 target = t.position + t.forward * distance + Vector3.up * height;
        transform.position = Vector3.Lerp(transform.position, target, Time.deltaTime * followSpeed);
        transform.rotation = Quaternion.LookRotation(transform.position - t.position, Vector3.up);
    }

    void Fill()
    {
        if (left == null || right == null) return;
        left.text = portuguese ? LeftPt : LeftEn;
        right.text = portuguese ? RightPt : RightEn;
    }

    const string H = "<color=#FFD633>", E = "</color>", C = "<color=#33E5FF>";

    const string LeftEn =
        H + "<b>HOLOVISION - HELP</b>" + E + "   (say \"close help\")\n" +
        "Look at a real object: the " + C + "cyan ring" + E + " shows\n" +
        "where you are looking.\n" +
        "\n" +
        H + "IDENTIFY" + E + "  what is this  -  identify\n" +
        "     the object is outlined + a label shows\n" +
        "     its picture, name and description\n" +
        H + "ASK" + E + "  say \"assistant\", then ask (pt/en):\n" +
        "     \"what is it for?\", \"what brand is it?\",\n" +
        "     \"read the label\", \"o que é isso?\"\n" +
        "     LOOK AT A LABEL: it lights up = SELECTED.\n" +
        "     Then: ask about it / tell me more / describe /\n" +
        "     wrong / remove label act on that label\n" +
        H + "FEEDBACK" + E + "  look at a label, then say:\n" +
        "     wrong  -> then say what it really is\n" +
        "     correct / that's right -> confirmed\n" +
        "     (or \"assistant\": \"está errado, é um ...\")\n" +
        "The PC remembers corrections for next time.";

    const string RightEn =
        H + "LABELS" + E + "  grab a label to move it, press X\n" +
        "     to close, or: remove label / clear labels\n" +
        H + "PRIVACY" + E + "  forget photos  -  forget everything\n" +
        H + "LANGUAGE" + E + "  answer in portuguese / english\n" +
        H + "VOICE" + E + "  says the name; describe = description\n" +
        "     voice on  -  voice off \n" +
        "     repeat  -  stop talking\n" +
        H + "VIEW" + E + "  hide / show reticle, mesh, hands\n" +
        "     hide debug  -  show debug\n" +
        H + "HELP" + E + "  help  -  close help  -  portuguese help\n" +
        H + "MENU" + E + "  palm toward you -> MENU on the forearm:\n" +
        "     touch it or look at it 1 s; \"show welcome\" = intro\n" +
        "\n" +
        "Label colors:\n" +
        "  " + H + "yellow" + E + " thinking   " + C + "cyan" + E + " listening\n" +
        "  white result   <color=#FF6666>red</color> wrong / error\n" +
        "  <color=#88AAFF>blue</color> corrected   <color=#66FF88>green</color> confirmed\n" +
        "\n" +
        "Needs the PC server (VoiceServer) running.\n" +
        "Photos include the ring, so keep looking at\n" +
        "the object until the photo is taken.";

    const string LeftPt =
        H + "<b>HOLOVISION - AJUDA</b>" + E + "   (diga \"close help\")\n" +
        "Olhe para um objeto real: o " + C + "anel ciano" + E + "\n" +
        "mostra para onde você está olhando.\n" +
        "Comandos fixos em INGLÊS; perguntas livres\n" +
        "em português com \"assistant\".\n" +
        "\n" +
        H + "IDENTIFICAR" + E + "  what is this  -  identify\n" +
        H + "PERGUNTAR" + E + "  diga \"assistant\" e pergunte:\n" +
        "     \"para que serve isso?\", \"que marca é?\",\n" +
        "     \"lê o rótulo\", \"quanto custa mais ou menos?\"\n" +
        "     OLHE UM RÓTULO: ele acende = SELECIONADO.\n" +
        "     Aí: ask about it (perguntar) / tell me more /\n" +
        "     describe / wrong / remove label valem para ele\n" +
        H + "FEEDBACK" + E + "  olhe para um rótulo e diga:\n" +
        "     wrong -> depois diga o que é de verdade\n" +
        "     correct / that's right -> confirmado\n" +
        "     (ou \"assistant\": \"está errado, é um ...\")\n" +
        "O PC lembra das correções nas próximas vezes.";

    const string RightPt =
        H + "RÓTULOS" + E + "  pegue o rótulo para mover, X fecha,\n" +
        "     ou: remove label / clear labels\n" +
        H + "PRIVACIDADE" + E + "  forget photos / forget everything\n" +
        H + "IDIOMA" + E + "  answer in portuguese / english\n" +
        H + "VOZ" + E + "  fala o nome; describe = descrição\n" +
        "     voice on  -  voice off \n" +
        "     repeat (repetir)  -  stop talking (parar)\n" +
        H + "VER" + E + "  hide / show reticle, mesh, hands, debug\n" +
        H + "AJUDA" + E + "  help  -  close help  -  english help\n" +
        H + "MENU" + E + "  palma p/ você -> botão MENU no antebraço:\n" +
        "     toque nele ou olhe 1 s; \"show welcome\" = introdução\n" +
        "\n" +
        "Cores do rótulo:\n" +
        "  " + H + "amarelo" + E + " pensando   " + C + "ciano" + E + " ouvindo\n" +
        "  branco resultado   <color=#FF6666>vermelho</color> errado\n" +
        "  <color=#88AAFF>azul</color> corrigido   <color=#66FF88>verde</color> confirmado\n" +
        "\n" +
        "Precisa do servidor no PC (VoiceServer).\n" +
        "A foto inclui o anel: continue olhando para\n" +
        "o objeto até a foto ser tirada.";
}
