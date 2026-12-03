using UnityEngine;

/// <summary>
/// Background plate behind the TextMesh texts of a panel (this object and its children).
/// Resizes itself to the text every frame and can be tinted (used for the assistant status color).
/// On HoloLens black is transparent, so a dark tint reads as tinted glass behind the text.
/// </summary>
public class PanelPlate : MonoBehaviour
{
    public Material plateMaterial;
    public float padding = 0.015f;

    Transform plate;
    Material mat;
    MeshRenderer[] texts;
    Color target = new Color(0.06f, 0.06f, 0.08f), current;

    void Start()
    {
        texts = GetComponentsInChildren<MeshRenderer>(true);
        var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
        go.name = "plate";
        Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(transform, false);
        plate = go.transform;
        var r = go.GetComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (plateMaterial != null) r.material = plateMaterial;
        mat = r.material;
        current = target;
        mat.color = current;
    }

    /// <summary>Re-collect the renderers to cover (call after adding content, e.g. an image).</summary>
    public void Refresh() => texts = GetComponentsInChildren<MeshRenderer>(true);

    /// <summary>Tint of the plate. Changes fade in over ~0.2 s.</summary>
    public void SetColor(Color c) => target = c;

    void LateUpdate()
    {
        if (plate == null) return;
        bool any = false;
        Bounds total = default;
        foreach (var t in texts)
        {
            if (t == null || !t.enabled || !t.gameObject.activeInHierarchy || t.transform == plate) continue;
            var lb = t.localBounds;
            var c = transform.InverseTransformPoint(t.transform.TransformPoint(lb.center));
            var b = new Bounds(c, lb.size);
            if (!any) { total = b; any = true; } else total.Encapsulate(b);
        }
        plate.gameObject.SetActive(any);
        if (!any) return;
        // Panels face away from the camera (+Z points away), so "behind the text" is +Z.
        plate.localPosition = new Vector3(total.center.x, total.center.y, 0.004f);
        plate.localScale = new Vector3(total.size.x + padding * 2f, total.size.y + padding * 2f, 1f);

        current = Color.Lerp(current, target, Time.deltaTime * 10f);
        mat.color = current;
    }
}
