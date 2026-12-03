using UnityEngine;

/// <summary>
/// Help panel in two columns (global commands | commands of the open game), English or Portuguese.
/// Texts are set by PlayRoom (SetTexts). Open with "help" or the Help button; close with "close help".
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

    static string leftEn = "", rightEn = "", leftPt = "", rightPt = "";
    bool debugWasVisible;

    public static bool IsOpen => Instance != null && Instance.gameObject.activeSelf;

    void Awake()
    {
        Instance = this;
        gameObject.SetActive(false);
    }

    public static void SetTexts(string lEn, string rEn, string lPt, string rPt)
    {
        leftEn = lEn; rightEn = rEn; leftPt = lPt; rightPt = rPt;
        if (IsOpen) Instance.Fill();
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
        left.text = portuguese ? leftPt : leftEn;
        right.text = portuguese ? rightPt : rightEn;
    }
}
