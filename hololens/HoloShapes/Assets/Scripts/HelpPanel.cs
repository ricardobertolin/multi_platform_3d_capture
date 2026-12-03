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
        H + "<b>HOLOSHAPES - HELP</b>" + E + "   (say \"close help\")\n" +
        "Commands act on the shape you LOOK AT\n" +
        "(" + C + "cyan outline" + E + "), else on the SELECTED\n" +
        "one (" + H + "yellow outline" + E + ").\n" +
        "\n" +
        H + "ADD" + E + "  add cube / sphere / cylinder /\n" +
        "     capsule / pyramid / cone\n" +
        "     duplicate  (also \"copy this\")\n" +
        H + "REMOVE" + E + "  remove this  -  remove all\n" +
        H + "UNDO" + E + "  undo\n" +
        H + "SELECT" + E + "  next object  -  previous object\n" +
        "\n" +
        H + "MOVE" + E + "  move up / down / left / right\n" +
        "     closer  -  farther  -  come here\n" +
        H + "SIZE" + E + "  bigger  -  smaller\n" +
        "     much bigger  -  much smaller\n" +
        H + "TURN" + E + "  rotate  -  rotate left  -  spin  -  stop";

    const string RightEn =
        H + "COLOR" + E + "  change color  -  make it red /\n" +
        "     blue / green / yellow / orange /\n" +
        "     purple / pink / white\n" +
        H + "ARRANGE" + E + "  line up\n" +
        H + "VIEW" + E + "  show names  -  hide names\n" +
        "     show debug  -  hide debug\n" +
        H + "HELP" + E + "  help  -  close help\n" +
        "     portuguese help  -  english help\n" +
        H + "MENU" + E + "  palm toward you -> MENU on the forearm:\n" +
        "     touch it or look at it 1 s; \"show welcome\" = intro\n" +
        "\n" +
        H + "ASSISTANT" + E + " (pt/en, PC server needed)\n" +
        "say \"assistant\", then speak freely:\n" +
        "\"add two yellow spheres\", \"remove the red one\"\n" +
        "Panel color: " + C + "cyan" + E + " listening, " + H + "yellow" + E + " thinking,\n" +
        "<color=#55FF77>green</color> done, <color=#FF5555>red</color> error\n" +
        "\n" +
        H + "HANDS" + E + "  grab near or with the hand ray;\n" +
        "     two hands rotate / scale.\n" +
        "Shapes collide: they push each other.";

    const string LeftPt =
        H + "<b>HOLOSHAPES - AJUDA</b>" + E + "   (diga \"close help\")\n" +
        "Comandos fixos: fale em INGLÊS (o HoloLens\n" +
        "não reconhece voz em português).\n" +
        "Valem para a forma que você OLHA (" + C + "contorno" + E + "\n" +
        C + "ciano" + E + "), senão para a SELECIONADA (" + H + "amarelo" + E + ").\n" +
        "\n" +
        H + "CRIAR" + E + "  add cube / sphere / cylinder /\n" +
        "     capsule / pyramid / cone\n" +
        "     duplicate (duplicar)\n" +
        H + "REMOVER" + E + "  remove this  -  remove all\n" +
        H + "DESFAZER" + E + "  undo\n" +
        H + "SELECIONAR" + E + "  next object  -  previous object\n" +
        H + "MOVER" + E + "  move up / down / left / right\n" +
        "     closer (perto)  -  farther (longe)\n" +
        "     come here (trazer de volta)\n" +
        H + "TAMANHO" + E + "  bigger  -  smaller  -  much bigger\n" +
        H + "GIRAR" + E + "  rotate  -  rotate left  -  spin  -  stop";

    const string RightPt =
        H + "COR" + E + "  change color  -  make it red / blue /\n" +
        "     green / yellow / orange / purple / pink\n" +
        H + "ORGANIZAR" + E + "  line up (enfileirar)\n" +
        H + "VER" + E + "  show names / hide names / hide debug\n" +
        H + "AJUDA" + E + "  help  -  close help  -  english help\n" +
        H + "MENU" + E + "  palma p/ você -> botão MENU no antebraço:\n" +
        "     toque nele ou olhe 1 s; \"show welcome\" = introdução\n" +
        "\n" +
        H + "EM PORTUGUÊS" + E + " (precisa do servidor no PC):\n" +
        "diga \"assistant\" e depois fale normalmente.\n" +
        "Rápido (sem IA): \"adicionar cubo\", \"vermelho\",\n" +
        "\"maior\", \"para a esquerda\", \"desfazer\", \"apagar\"\n" +
        "Livre (com Claude): \"coloca duas esferas\n" +
        "amarelas do lado do cubo\"\n" +
        "Cor do painel: " + C + "ciano" + E + " ouvindo, " + H + "amarelo" + E + "\n" +
        "pensando, <color=#55FF77>verde</color> feito, <color=#FF5555>vermelho</color> erro\n" +
        "\n" +
        H + "MÃOS" + E + "  pegue perto ou com o raio da mão.\n" +
        "As formas colidem e empurram umas às outras.";
}
