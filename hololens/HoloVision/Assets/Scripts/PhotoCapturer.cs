using System;
using System.Collections;

using System.Linq;
using UnityEngine;
#if UNITY_WSA || UNITY_EDITOR_WIN
using UnityEngine.Windows.WebCam;
#endif

/// <summary>
/// Takes one photo with the HoloLens photo/video camera and returns it as JPEG (~1280 px wide),
/// with the looked-at object marked by a cyan ring.
///
/// 1st try: photo WITH holograms (the gaze ring hologram marks the object).
/// If that image is (almost) black - on some setups the hologram capture contains no camera
/// image - 2nd try: photo WITHOUT holograms, and the ring is drawn into the image by projecting
/// the gaze point with the camera's own pose/projection matrices.
/// If the camera image is still black, camera access is probably blocked
/// (Settings > Privacy > Camera).
///
/// Photos are kept in memory only - never written to the HoloLens storage.
/// </summary>
public class PhotoCapturer : MonoBehaviour
{
    public int targetWidth = 1280;
    [Range(30, 95)] public int jpegQuality = 80;
    [Tooltip("Start with the hologram capture (ring drawn by the HoloLens). Switched off automatically if it comes back black.")]
    public bool useHologramCapture = true;

    public bool Busy { get; private set; }

    /// <summary>Result of one capture: the JPEG plus where the camera was, to map image points back to 3D.</summary>
    public class CaptureInfo
    {
        public byte[] jpg;
        public string error;
        public bool hasPose;
        public Matrix4x4 cameraToWorld, projection;
        public Vector3 headPosition;      // fallback when the camera pose is unavailable
        public Quaternion headRotation;
        public float aspect = 16f / 9f;
    }

#if UNITY_WSA || UNITY_EDITOR_WIN
    class Shot
    {
        public Texture2D tex;
        public bool hasPose;
        public Matrix4x4 cameraToWorld, projection;
        public string error;
    }
#endif

    /// <summary>Coroutine: done(info). info.jpg is set on success, info.error otherwise.</summary>
    public IEnumerator Capture(Vector3 markWorldPoint, Action<CaptureInfo> done)
    {
#if UNITY_WSA || UNITY_EDITOR_WIN
        if (Busy) { done(new CaptureInfo { error = "camera busy" }); yield break; }
        Busy = true;

        Shot shot = null;
        if (useHologramCapture)
        {
            yield return TakeOne(true, s => shot = s);
            if (shot.error == null && IsMostlyBlack(shot.tex))
            {
                Debug.LogWarning("[CubeVoice] Hologram photo is black - switching to camera-only photos");
                useHologramCapture = false;
                Destroy(shot.tex);
                shot = null;
            }
        }
        if (shot == null)
        {
            yield return TakeOne(false, s => shot = s);
            if (shot.error == null && IsMostlyBlack(shot.tex))
                shot.error = "camera image is black - allow camera access: Settings > Privacy > Camera > HoloVision";
            if (shot.error == null)
                DrawMarker(shot, markWorldPoint);
        }
        if (shot.error != null)
        {
            if (shot.tex != null) Destroy(shot.tex);
            Finish(done, new CaptureInfo { error = shot.error });
            yield break;
        }

        var scaled = Scale(shot.tex, targetWidth);
        byte[] jpg = scaled.EncodeToJPG(jpegQuality);
        if (scaled != shot.tex) Destroy(scaled);
        Destroy(shot.tex);
        Debug.Log($"[CubeVoice] Photo ({(useHologramCapture ? "holograms" : "camera + drawn ring")}) {jpg.Length / 1024} KB");
        var cam = Camera.main.transform;
        Finish(done, new CaptureInfo
        {
            jpg = jpg, hasPose = shot.hasPose, cameraToWorld = shot.cameraToWorld, projection = shot.projection,
            headPosition = cam.position, headRotation = cam.rotation, aspect = shot.tex.width / (float)shot.tex.height,
        });
#else
        done(new CaptureInfo { error = "camera not supported on this platform" });
        yield break;
#endif
    }

#if UNITY_WSA || UNITY_EDITOR_WIN
    IEnumerator TakeOne(bool holograms, Action<Shot> result)
    {
        var shot = new Shot();
        PhotoCapture capture = null;
        bool step = false, ok = false;

        PhotoCapture.CreateAsync(holograms, c => { capture = c; step = true; });
        yield return Wait(() => step, 5f);
        if (capture == null) { shot.error = "camera unavailable (permission?)"; result(shot); yield break; }

        var res = PhotoCapture.SupportedResolutions
            .OrderBy(r => Mathf.Abs(r.width - targetWidth) + (r.width < targetWidth ? 10000 : 0)).First();
        var cp = new CameraParameters(WebCamMode.PhotoMode)
        {
            hologramOpacity = holograms ? 1f : 0f,
            cameraResolutionWidth = res.width,
            cameraResolutionHeight = res.height,
            pixelFormat = CapturePixelFormat.BGRA32,
        };

        step = false;
        capture.StartPhotoModeAsync(cp, r => { ok = r.success; step = true; });
        yield return Wait(() => step, 5f);
        if (!ok) shot.error = "could not start photo mode";

        if (shot.error == null)
        {
            shot.tex = new Texture2D(res.width, res.height, TextureFormat.RGBA32, false);
            step = false; ok = false;
            capture.TakePhotoAsync((r, frame) =>
            {
                ok = r.success;
                if (ok)
                {
                    frame.UploadImageDataToTexture(shot.tex);
                    shot.hasPose = frame.TryGetCameraToWorldMatrix(out shot.cameraToWorld) &&
                                   frame.TryGetProjectionMatrix(out shot.projection);
                }
                frame?.Dispose();
                step = true;
            });
            yield return Wait(() => step, 8f);
            if (!ok) shot.error = "photo failed";
        }

        step = false;
        capture.StopPhotoModeAsync(r => step = true);
        yield return Wait(() => step, 3f);
        capture.Dispose();
        result(shot);
    }

    /// <summary>True when fewer than 20% of sampled pixels have any brightness (holograms-on-black).</summary>
    static bool IsMostlyBlack(Texture2D tex)
    {
        int lit = 0, total = 0;
        for (int y = 0; y < 36; y++)
            for (int x = 0; x < 64; x++)
            {
                var c = tex.GetPixel(x * tex.width / 64, y * tex.height / 36);
                if (c.r + c.g + c.b > 0.12f) lit++;
                total++;
            }
        return lit < total * 0.2f;
    }

    /// <summary>Draw a cyan ring where the gaze point appears in the photo.</summary>
    static void DrawMarker(Shot shot, Vector3 world)
    {
        var tex = shot.tex;
        Vector2 px;
        if (shot.hasPose)
        {
            // Locatable camera: world -> camera space -> clip space (-1..1) -> pixels (origin bottom-left).
            Vector3 camSpace = shot.cameraToWorld.inverse.MultiplyPoint(world);
            Vector3 ndc = shot.projection.MultiplyPoint(camSpace);
            px = new Vector2((ndc.x * 0.5f + 0.5f) * tex.width, (ndc.y * 0.5f + 0.5f) * tex.height);
        }
        else
        {
            // No pose: approximate the photo camera with the user's head (PV camera ~64 deg wide).
            var cam = Camera.main.transform;
            Vector3 local = cam.InverseTransformPoint(world);
            float f = (tex.width / 2f) / Mathf.Tan(32f * Mathf.Deg2Rad);
            px = new Vector2(tex.width / 2f + f * local.x / Mathf.Max(0.05f, local.z),
                             tex.height / 2f + f * local.y / Mathf.Max(0.05f, local.z));
            Debug.LogWarning("[CubeVoice] Photo has no camera pose - ring position approximated");
        }
        float r = tex.width * 0.035f, thick = Mathf.Max(3f, tex.width * 0.005f);
        var cyan = new Color(0.2f, 1f, 1f, 1f);
        var dark = new Color(0f, 0f, 0f, 1f);
        int x0 = Mathf.FloorToInt(px.x - r - thick - 2), x1 = Mathf.CeilToInt(px.x + r + thick + 2);
        int y0 = Mathf.FloorToInt(px.y - r - thick - 2), y1 = Mathf.CeilToInt(px.y + r + thick + 2);
        for (int y = Mathf.Max(0, y0); y <= Mathf.Min(tex.height - 1, y1); y++)
            for (int x = Mathf.Max(0, x0); x <= Mathf.Min(tex.width - 1, x1); x++)
            {
                float d = Mathf.Abs(Vector2.Distance(new Vector2(x, y), px) - r);
                if (d < thick / 2f) tex.SetPixel(x, y, cyan);
                else if (d < thick / 2f + 1.5f) tex.SetPixel(x, y, dark); // thin outline for contrast
            }
        tex.Apply();
        Debug.Log($"[CubeVoice] Ring drawn at pixel ({px.x:0},{px.y:0}) of {tex.width}x{tex.height}, pose={shot.hasPose}");
    }
#endif

    /// <summary>
    /// World-space ray through an image point. u, v are fractions of the image with the origin at the
    /// TOP-LEFT (as Claude returns them).
    /// </summary>
    public static Ray ImageRay(CaptureInfo info, float u, float v)
    {
        float ndcX = u * 2f - 1f, ndcY = 1f - v * 2f;
        if (info.hasPose)
        {
            Vector3 p = info.projection.inverse.MultiplyPoint(new Vector3(ndcX, ndcY, 1f));
            Vector3 dirCam = p.normalized;
            if (dirCam.z > 0f) dirCam = -dirCam; // locatable camera looks down -Z
            Vector3 origin = info.cameraToWorld.GetColumn(3);
            return new Ray(origin, info.cameraToWorld.MultiplyVector(dirCam).normalized);
        }
        // Approximation: photo camera ~ head, 64 deg horizontal field of view.
        float tx = Mathf.Tan(32f * Mathf.Deg2Rad), ty = tx / info.aspect;
        Vector3 local = new Vector3(ndcX * tx, ndcY * ty, 1f).normalized;
        return new Ray(info.headPosition, info.headRotation * local);
    }

    /// <summary>
    /// 3D corners (TL, TR, BR, BL) of an image box, placed on the plane through <paramref name="anchor"/>
    /// facing the camera - i.e. a frame around the real object at its distance.
    /// </summary>
    public static Vector3[] ImageBoxToWorld(CaptureInfo info, float x0, float y0, float x1, float y1, Vector3 anchor)
    {
        var center = ImageRay(info, (x0 + x1) / 2f, (y0 + y1) / 2f);
        Vector3 n = (anchor - center.origin).normalized;
        var corners = new Vector3[4];
        var uv = new[] { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) };
        for (int i = 0; i < 4; i++)
        {
            var r = ImageRay(info, uv[i].x, uv[i].y);
            float denom = Vector3.Dot(r.direction, n);
            float t = Mathf.Abs(denom) < 1e-4f ? Vector3.Distance(anchor, r.origin) : Vector3.Dot(anchor - r.origin, n) / denom;
            corners[i] = r.origin + r.direction * Mathf.Clamp(t, 0.1f, 10f);
        }
        return corners;
    }

    void Finish(Action<CaptureInfo> done, CaptureInfo info)
    {
        Busy = false;
        if (info.error != null) Debug.LogError("[CubeVoice] Camera: " + info.error);
        done(info);
    }

    static IEnumerator Wait(Func<bool> condition, float timeout)
    {
        float t = 0f;
        while (!condition() && t < timeout) { t += Time.unscaledDeltaTime; yield return null; }
    }

    static Texture2D Scale(Texture2D src, int width)
    {
        if (src.width <= width) return src;
        int height = Mathf.RoundToInt(src.height * (width / (float)src.width));
        var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(src, rt);
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var dst = new Texture2D(width, height, TextureFormat.RGB24, false);
        dst.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        dst.Apply();
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);
        return dst;
    }
}
