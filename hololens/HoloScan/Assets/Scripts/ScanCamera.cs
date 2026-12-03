using System;
using System.Collections;
using System.Linq;
using UnityEngine;
#if UNITY_WSA || UNITY_EDITOR_WIN
using UnityEngine.Windows.WebCam;
#endif

/// <summary>
/// Photo camera for scanning: keeps ONE photo session open while scanning (much faster than opening the
/// camera for every photo), takes photos WITHOUT holograms (only the real room, for the 3D model's colors)
/// and returns each photo with the camera pose and projection, needed to map it onto the room mesh.
/// </summary>
public class ScanCamera : MonoBehaviour
{
    public int targetWidth = 1280;
    [Range(30, 95)] public int jpegQuality = 85;

    public bool IsOpen { get; private set; }
    public bool Busy { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    public class Shot
    {
        public byte[] jpg;
        public bool hasPose;
        public Matrix4x4 cameraToWorld, projection;
        public Vector3 headPosition;
        public Quaternion headRotation;
        public float time;
    }

#if UNITY_WSA || UNITY_EDITOR_WIN
    PhotoCapture capture;
    Texture2D tex;
#endif

    /// <summary>Open the camera (call at "start scan"). done(error or null).</summary>
    public IEnumerator Open(Action<string> done)
    {
#if UNITY_WSA || UNITY_EDITOR_WIN
        if (IsOpen) { done(null); yield break; }
        bool step = false, ok = false;
        PhotoCapture.CreateAsync(false, c => { capture = c; step = true; });
        yield return Wait(() => step, 5f);
        if (capture == null) { done("camera unavailable - allow camera access in Settings > Privacy > Camera"); yield break; }

        var res = PhotoCapture.SupportedResolutions
            .OrderBy(r => Mathf.Abs(r.width - targetWidth) + (r.width < targetWidth ? 10000 : 0)).First();
        Width = Mathf.Min(res.width, targetWidth); Height = Mathf.RoundToInt(res.height * (Width / (float)res.width));
        Debug.Log($"[CubeVoice] Camera resolution {res.width}x{res.height} (photos sent as {Width}x{Height})");
        var cp = new CameraParameters(WebCamMode.PhotoMode)
        {
            hologramOpacity = 0f,
            cameraResolutionWidth = res.width,
            cameraResolutionHeight = res.height,
            pixelFormat = CapturePixelFormat.BGRA32,
        };
        step = false;
        capture.StartPhotoModeAsync(cp, r => { ok = r.success; step = true; });
        yield return Wait(() => step, 5f);
        if (!ok) { capture.Dispose(); capture = null; done("could not start the camera"); yield break; }
        tex = new Texture2D(res.width, res.height, TextureFormat.RGBA32, false);
        IsOpen = true;
        Debug.Log($"[CubeVoice] Scan camera open {Width}x{Height}");
        done(null);
#else
        done("camera not supported on this platform");
        yield break;
#endif
    }

    /// <summary>Take one photo (camera must be open). done(shot or null).</summary>
    public IEnumerator Take(Action<Shot> done)
    {
#if UNITY_WSA || UNITY_EDITOR_WIN
        if (!IsOpen || Busy) { done(null); yield break; }
        Busy = true;
        var cam = Camera.main.transform;
        var shot = new Shot { headPosition = cam.position, headRotation = cam.rotation, time = Time.time };
        bool step = false, ok = false;
        capture.TakePhotoAsync((r, frame) =>
        {
            ok = r.success;
            if (ok)
            {
                frame.UploadImageDataToTexture(tex);
                shot.hasPose = frame.TryGetCameraToWorldMatrix(out shot.cameraToWorld) &&
                               frame.TryGetProjectionMatrix(out shot.projection);
            }
            frame?.Dispose();
            step = true;
        });
        yield return Wait(() => step, 6f);
        if (ok) shot.jpg = EncodeScaled(tex, targetWidth, jpegQuality); // 8 MP photos -> ~1280 px: fast to encode and send
        Busy = false;
        done(ok ? shot : null);
#else
        done(null);
        yield break;
#endif
    }

    /// <summary>Close the camera (call at "finish" / "cancel").</summary>
    public IEnumerator Close()
    {
#if UNITY_WSA || UNITY_EDITOR_WIN
        if (!IsOpen) yield break;
        while (Busy) yield return null;
        bool step = false;
        capture.StopPhotoModeAsync(r => step = true);
        yield return Wait(() => step, 3f);
        capture.Dispose();
        capture = null;
        IsOpen = false;
#else
        yield break;
#endif
    }

    void OnDestroy()
    {
#if UNITY_WSA || UNITY_EDITOR_WIN
        if (capture != null) { capture.Dispose(); capture = null; }
#endif
    }

    static IEnumerator Wait(Func<bool> condition, float timeout)
    {
        float t = 0f;
        while (!condition() && t < timeout) { t += Time.unscaledDeltaTime; yield return null; }
    }

    RenderTexture scaleRT;
    Texture2D scaled;

    /// <summary>Downscale on the GPU (fast) and encode as JPEG. Encoding the full 8 MP photo froze the view.</summary>
    byte[] EncodeScaled(Texture2D src, int width, int quality)
    {
        if (src.width <= width) return src.EncodeToJPG(quality);
        int height = Mathf.RoundToInt(src.height * (width / (float)src.width));
        if (scaleRT == null || scaleRT.width != width) scaleRT = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
        if (scaled == null || scaled.width != width) scaled = new Texture2D(width, height, TextureFormat.RGB24, false);
        Graphics.Blit(src, scaleRT);
        var prev = RenderTexture.active;
        RenderTexture.active = scaleRT;
        scaled.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        scaled.Apply();
        RenderTexture.active = prev;
        return scaled.EncodeToJPG(quality);
    }

    /// <summary>Row-major 16 floats (for JSON).</summary>
    public static float[] ToArray(Matrix4x4 m)
    {
        var a = new float[16];
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                a[r * 4 + c] = m[r, c];
        return a;
    }
}
