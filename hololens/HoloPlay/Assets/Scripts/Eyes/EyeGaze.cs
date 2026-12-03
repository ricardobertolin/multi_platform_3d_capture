using System;
using Microsoft.MixedReality.Toolkit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.OpenXR.Features.Interactions;

/// <summary>
/// HoloLens 2 eye tracking through OpenXR (Eye Gaze Interaction profile + "gazeInput" capability), with a blink
/// detector. HoloLens 2 has no blink / eye-openness API, so blinks are inferred: while the eyes are closed the
/// tracker stops delivering fresh samples (not tracked, or the same value repeated). A gap of fresh samples of
/// 0.11 - 0.7 s is a blink; two blinks within 0.8 s a double blink; longer = eyes closed.
/// Falls back to head gaze (camera forward) when eye tracking is unavailable.
/// Call Poll() once per frame.
/// </summary>
public class EyeGaze
{
    public const float BlinkMin = 0.11f, BlinkMax = 0.7f, DoubleWindow = 0.8f;

    public bool DeviceFound { get; private set; }
    public bool EverTracked { get; private set; }
    /// <summary>Fresh eye data this frame or very recently (eyes open and tracked).</summary>
    public bool EyesOk => EverTracked && Time.time - lastFresh < 0.09f;
    public bool EyesClosed => EverTracked && DeviceFound && Time.time - lastFresh > BlinkMax;
    public bool UsingEyes => EverTracked && Time.time - lastFresh < 1.5f;

    public Vector3 Origin { get; private set; }
    public Vector3 Direction { get; private set; } = Vector3.forward;
    public int Blinks { get; private set; }
    public float LastBlinkMs { get; private set; }
    public float SampleRate { get; private set; }
    public static string Permission { get; private set; } = "not asked";

    public event Action Blink, DoubleBlink;

    float lastFresh = -10;
    float lastBlinkEnd = -10;
    Vector3 lastPos; Quaternion lastRot;
    int freshCount; float rateStart;
    static bool asked;

    public EyeGaze()
    {
        RequestAccess();
        rateStart = Time.time;
    }

    /// <summary>Windows asks the user once whether the app may use eye tracking.</summary>
    static void RequestAccess()
    {
        if (asked) return;
        asked = true;
#if ENABLE_WINMD_SUPPORT
        Permission = "asking...";
        UnityEngine.WSA.Application.InvokeOnUIThread(async () =>
        {
            try { Permission = (await Windows.Perception.People.EyesPose.RequestAccessAsync()).ToString(); }
            catch (Exception e) { Permission = "error: " + e.Message; }
        }, false);
#else
        Permission = "editor";
#endif
    }

    public void Poll()
    {
        var head = Camera.main.transform;
        bool tracked = false;
        Vector3 pos = default; Quaternion rot = Quaternion.identity;

        var dev = InputSystem.GetDevice<EyeGazeInteraction.EyeGazeDevice>();
        DeviceFound = dev != null;
        if (dev != null)
        {
            var pose = dev.pose;
            tracked = pose.isTracked.isPressed;
            pos = pose.position.ReadValue();
            rot = pose.rotation.ReadValue();
            if (rot.x == 0 && rot.y == 0 && rot.z == 0 && rot.w == 0) tracked = false;
        }

        bool fresh = tracked && (pos != lastPos || rot != lastRot);
        if (tracked) { lastPos = pos; lastRot = rot; }

        if (fresh)
        {
            float now = Time.time;
            float gap = now - lastFresh;
            if (EverTracked && gap > BlinkMin && gap < BlinkMax) OnBlink(gap, now);
            lastFresh = now;
            EverTracked = true;
            freshCount++;
            // eye pose is in tracking space: the MRTK playspace holds the camera rig
            var ps = MixedRealityPlayspace.Transform;
            Origin = ps != null ? ps.TransformPoint(pos) : pos;
            Direction = (ps != null ? ps.rotation * rot : rot) * Vector3.forward;
        }
        else if (!UsingEyes)
        {
            Origin = head.position;
            Direction = head.forward;
        }

        if (Time.time - rateStart >= 1f)
        {
            SampleRate = freshCount / (Time.time - rateStart);
            freshCount = 0;
            rateStart = Time.time;
        }
    }

    void OnBlink(float gap, float now)
    {
        Blinks++;
        LastBlinkMs = gap * 1000f;
        Blink?.Invoke();
        if (now - lastBlinkEnd < DoubleWindow) { DoubleBlink?.Invoke(); lastBlinkEnd = -10; }
        else lastBlinkEnd = now;
    }

    public string Describe()
    {
        if (!DeviceFound) return "<color=#FF6666>eye tracker not found</color> (using head direction)";
        if (!EverTracked)
            return Permission.StartsWith("Allowed") || Permission == "editor"
                ? "<color=#FFD633>no eye data yet</color> - calibrate: Settings > System > Calibration"
                : $"<color=#FFD633>no eye data</color> - permission: {Permission}";
        return UsingEyes ? $"<color=#66FF88>eyes</color> {SampleRate:0} Hz" : "<color=#FFD633>eyes lost</color> (head direction)";
    }
}
