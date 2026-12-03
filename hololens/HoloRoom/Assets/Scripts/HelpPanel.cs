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
        H + "<b>HOLOROOM - HELP</b>" + E + "   (say \"close help\")\n" +
        "Real-size furniture on your real floor.\n" +
        "Commands act on the piece you LOOK AT\n" +
        "(" + C + "cyan" + E + " outline), else the selected (" + H + "yellow" + E + ").\n" +
        "<color=#FF5555>Red</color> outline = overlaps a piece or a real wall.\n" +
        "\n" +
        H + "ADD" + E + "  add sofa / armchair / coffee table /\n" +
        "     dining table / chair / bed / wardrobe /\n" +
        "     bookshelf / tv stand / desk / lamp / rug / plant\n" +
        H + "MOVE" + E + "  move left / move right / closer / farther\n" +
        "     (25 cm) - or grab it and slide it\n" +
        H + "TURN" + E + "  rotate / rotate left / turn around / face me\n" +
        H + "WALL" + E + "  against the wall (back to the nearest wall);\n" +
        "     let a piece go near a wall: it snaps to it\n" +
        H + "ROOM" + E + "  show walls / hide walls - room size";

    const string RightEn =
        H + "EDIT" + E + "  duplicate - remove this - remove all - undo\n" +
        "     next object - show names / hide names\n" +
        H + "MENU" + E + "  palm toward you -> MENU on the forearm:\n" +
        "     touch it or look at it 1 s; \"show welcome\" = intro\n" +
        H + "LAYOUT" + E + "  saved by itself, back when you reopen;\n" +
        "     save layout / load layout (one, two, three)\n" +
        H + "ASSISTANT" + E + " (pt/en, PC server needed)\n" +
        "say \"assistant\", then for example:\n" +
        "\"put the sofa against the left wall and a\n" +
        " coffee table in front of it\"\n" +
        "\"coloca duas cadeiras de cada lado da mesa\"\n" +
        "\"vira o sofá para a TV\", \"deixa o tapete azul\"\n" +
        "\"cabe uma cama de casal aqui?\"\n" +
        "\n" +
        H + "HANDS" + E + "  grab near or with the hand ray;\n" +
        "     two hands turn it. It stays on the floor.";

    const string LeftPt =
        H + "<b>HOLOROOM - AJUDA</b>" + E + "   (diga \"close help\")\n" +
        "Móveis em tamanho real no seu chão de verdade.\n" +
        "Comandos fixos em INGLÊS; valem para o móvel\n" +
        "que você OLHA (" + C + "ciano" + E + "), senão o selecionado (" + H + "amarelo" + E + ").\n" +
        "Contorno <color=#FF5555>vermelho</color> = bate em outro móvel/parede.\n" +
        "\n" +
        H + "ADICIONAR" + E + "  add sofa / armchair / coffee table /\n" +
        "     dining table / chair / bed / wardrobe /\n" +
        "     bookshelf / tv stand / desk / lamp / rug / plant\n" +
        H + "MOVER" + E + "  move left / move right / closer / farther\n" +
        "     (25 cm) - ou pegue e arraste\n" +
        H + "GIRAR" + E + "  rotate / rotate left / turn around / face me\n" +
        H + "PAREDE" + E + "  against the wall (encosta na parede);\n" +
        "     solte um móvel perto da parede: ele encosta\n" +
        H + "CÔMODO" + E + "  show walls / hide walls - room size";

    const string RightPt =
        H + "EDITAR" + E + "  duplicate - remove this - remove all - undo\n" +
        "     next object - show names / hide names\n" +
        H + "MENU" + E + "  palma p/ você -> botão MENU no antebraço:\n" +
        "     toque nele ou olhe 1 s; \"show welcome\" = introdução\n" +
        H + "LAYOUT" + E + "  salvo sozinho, volta ao reabrir;\n" +
        "     save layout / load layout (one, two, three)\n" +
        H + "ASSISTENTE" + E + " (pt/en, precisa do servidor no PC)\n" +
        "diga \"assistant\" e fale, por exemplo:\n" +
        "\"coloca o sofá na parede da esquerda e uma\n" +
        " mesa de centro na frente dele\"\n" +
        "\"duas cadeiras de cada lado da mesa\"\n" +
        "\"vira o sofá para a TV\", \"deixa o tapete azul\"\n" +
        "\"cabe uma cama de casal aqui?\"\n" +
        "\n" +
        H + "MÃOS" + E + "  pegue perto ou com o raio da mão;\n" +
        "     duas mãos giram. Fica sempre no chão.";
}
