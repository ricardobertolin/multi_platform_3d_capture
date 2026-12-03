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
        H + "<b>HOLOSCAN - HELP</b>" + E + "   (say \"close help\")\n" +
        "Makes a colored 3D model of a room.\n" +
        "\n" +
        H + "START" + E + "  start scan\n" +
        "     then walk SLOWLY through the room and\n" +
        "     look at every wall, the floor, the ceiling,\n" +
        "     furniture from several sides.\n" +
        "     Photos are taken automatically when you\n" +
        "     move/turn and hold your head still (tick).\n" +
        H + "PAUSE" + E + "  pause scan  -  resume scan\n" +
        H + "PHOTO" + E + "  take photo (manual extra photo)\n" +
        H + "FINISH" + E + "  finish scan -> the PC builds the model\n" +
        H + "CANCEL" + E + "  cancel scan (deletes it)";

    const string RightEn =
        H + "WHERE YOU HAVE BEEN" + E + "\n" +
        "  <color=#33FF66>GREEN</color> = photographed well (close, facing)\n" +
        "  <color=#FFCC33>YELLOW</color> = seen far / at an angle - get closer\n" +
        "  <color=#FF4444>RED</color> = still missing\n" +
        "  red arrow + pulsing dot = nearest missing\n" +
        "     spot (where is missing / show / hide guide)\n" +
        "  yellow line on the floor = your path\n" +
        "  panel: photos, good % (seen %), distance\n" +
        H + "VIEW" + E + "  show / hide coverage, path, hands\n" +
        "     show debug / hide debug\n" +
        H + "MENU" + E + "  palm toward you -> MENU on the forearm:\n" +
        "     touch it or look at it 1 s; \"show welcome\" = intro\n" +
        "\n" +
        "Result on the PC: VoiceServer/scans/<date>/\n" +
        "  model.glb (open with 3D Viewer), model.ply,\n" +
        "  photos/ and poses.json\n" +
        "Needs the PC server (VoiceServer) running.";

    const string LeftPt =
        H + "<b>HOLOSCAN - AJUDA</b>" + E + "   (diga \"close help\")\n" +
        "Gera um modelo 3D colorido de um cômodo.\n" +
        "Comandos em INGLÊS.\n" +
        H + "COMEÇAR" + E + "  start scan\n" +
        "     ande DEVAGAR pelo cômodo olhando todas\n" +
        "     as paredes, o chão, o teto e os móveis\n" +
        "     de vários lados. As fotos são automáticas\n" +
        "     quando você se move e para a cabeça (tique).\n" +
        H + "PAUSAR" + E + "  pause scan  -  resume scan\n" +
        H + "FOTO" + E + "  take photo (foto extra manual)\n" +
        H + "TERMINAR" + E + "  finish scan -> o PC monta o modelo\n" +
        H + "CANCELAR" + E + "  cancel scan (apaga o scan)";

    const string RightPt =
        H + "ONDE VOCÊ JÁ PASSOU" + E + "\n" +
        "  <color=#33FF66>VERDE</color> = bem fotografado (perto, de frente)\n" +
        "  <color=#FFCC33>AMARELO</color> = visto de longe/de lado - chegue perto\n" +
        "  <color=#FF4444>VERMELHO</color> = falta fotografar\n" +
        "  seta + ponto vermelho = área faltando mais\n" +
        "     próxima (where is missing / hide guide)\n" +
        "  linha amarela no chão = seu caminho\n" +
        "  painel: fotos, bom % (visto %), distância\n" +
        H + "VER" + E + "  show / hide coverage, path, hands\n" +
        H + "MENU" + E + "  palma p/ você -> botão MENU no antebraço:\n" +
        "     toque nele ou olhe 1 s; \"show welcome\" = introdução\n" +
        "\n" +
        "Resultado no PC: VoiceServer/scans/<data>/\n" +
        "  model.glb (abre no Visualizador 3D),\n" +
        "  model.ply, photos/ e poses.json\n" +
        "Precisa do servidor no PC (VoiceServer).";
}
