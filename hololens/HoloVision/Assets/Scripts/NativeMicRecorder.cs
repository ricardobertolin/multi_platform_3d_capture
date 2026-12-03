using System;
using System.Collections.Generic;
using UnityEngine;
#if ENABLE_WINMD_SUPPORT
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.Render;
#endif

/// <summary>
/// Mono microphone recorder.
/// On HoloLens (UWP) Unity's Microphone class reports "recording" but never delivers samples
/// (position stays 0), so the device build records with the native Windows AudioGraph API.
/// In the Unity editor it falls back to UnityEngine.Microphone.
///
/// Usage: Start(); call Poll() every frame; read Level / Seconds; Stop(); GetSamples().
/// </summary>
public class NativeMicRecorder
{
    public bool Started { get; private set; }
    public string Error { get; private set; }
    public int SampleRate { get; private set; }
    /// <summary>RMS level of the most recent audio (0..1).</summary>
    public float Level { get; private set; }
    public float Seconds => SampleRate > 0 ? SampleCount / (float)SampleRate : 0f;
    public int SampleCount { get { lock (samples) return samples.Count; } }
    public string Description { get; private set; } = "";

    readonly List<float> samples = new List<float>(16000 * 10);
    volatile float nativeLevel;

    public void Start(int maxSeconds)
    {
#if ENABLE_WINMD_SUPPORT
        startTask = StartNativeAsync();
#else
        StartUnity(maxSeconds);
#endif
    }

    /// <summary>Call once per frame from the main thread.</summary>
    public void Poll()
    {
#if ENABLE_WINMD_SUPPORT
        if (startTask != null && startTask.IsCompleted)
        {
            if (startTask.IsFaulted) Error = "AudioGraph: " + startTask.Exception?.GetBaseException().Message;
            else if (!startTask.Result && Error == null) Error = "AudioGraph failed to start";
            else Started = startTask.Result;
            startTask = null;
        }
        Level = nativeLevel;
#else
        PollUnity();
#endif
    }

    public void Stop()
    {
#if ENABLE_WINMD_SUPPORT
        StopNative();
#else
        StopUnity();
#endif
    }

    public float[] GetSamples()
    {
        lock (samples) return samples.ToArray();
    }

#if ENABLE_WINMD_SUPPORT
    // ---------------- HoloLens / UWP: Windows.Media.Audio.AudioGraph ----------------
    [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    unsafe interface IMemoryBufferByteAccess { void GetBuffer(out byte* buffer, out uint capacity); }

    Task<bool> startTask;
    AudioGraph graph;
    AudioDeviceInputNode inputNode;
    AudioFrameOutputNode outputNode;
    int channels = 1;

    async Task<bool> StartNativeAsync()
    {
        var settings = new AudioGraphSettings(AudioRenderCategory.Speech);
        var graphResult = await AudioGraph.CreateAsync(settings);
        if (graphResult.Status != AudioGraphCreationStatus.Success)
        {
            Error = "AudioGraph create: " + graphResult.Status;
            return false;
        }
        graph = graphResult.Graph;

        var inputResult = await graph.CreateDeviceInputNodeAsync(MediaCategory.Speech);
        if (inputResult.Status != AudioDeviceNodeCreationStatus.Success)
        {
            Error = "Mic input: " + inputResult.Status +
                    (inputResult.Status == AudioDeviceNodeCreationStatus.AccessDenied ? " (microphone permission off)" : "");
            graph.Dispose(); graph = null;
            return false;
        }
        inputNode = inputResult.DeviceInputNode;
        outputNode = graph.CreateFrameOutputNode();
        inputNode.AddOutgoingConnection(outputNode);

        var props = graph.EncodingProperties;
        SampleRate = (int)props.SampleRate;
        channels = Math.Max(1, (int)props.ChannelCount);
        Description = $"AudioGraph {SampleRate} Hz x{channels} {props.Subtype}, quantum {graph.SamplesPerQuantum}";

        graph.QuantumStarted += OnQuantumStarted;
        graph.Start();
        return true;
    }

    // Runs on the audio thread once per quantum (~10 ms).
    unsafe void OnQuantumStarted(AudioGraph sender, object args)
    {
        try
        {
            using (AudioFrame frame = outputNode.GetFrame())
            using (AudioBuffer buffer = frame.LockBuffer(AudioBufferAccessMode.Read))
            using (var reference = buffer.CreateReference())
            {
                ((IMemoryBufferByteAccess)reference).GetBuffer(out byte* data, out uint capacity);
                float* f = (float*)data;
                int frames = (int)(buffer.Length / sizeof(float)) / channels;
                if (frames <= 0) return;
                double sum = 0;
                lock (samples)
                {
                    for (int i = 0; i < frames; i++)
                    {
                        float s = f[i * channels]; // first channel = mono
                        samples.Add(s);
                        sum += s * s;
                    }
                }
                nativeLevel = (float)Math.Sqrt(sum / frames);
            }
        }
        catch (Exception e)
        {
            Error = "Audio frame: " + e.Message;
        }
    }

    void StopNative()
    {
        if (graph == null) return;
        try
        {
            graph.QuantumStarted -= OnQuantumStarted;
            graph.Stop();
            graph.Dispose();
        }
        catch (Exception e) { Debug.LogWarning("[CubeVoice] AudioGraph stop: " + e.Message); }
        graph = null; inputNode = null; outputNode = null;
    }
#else
    // ---------------- Editor / other platforms: UnityEngine.Microphone ----------------
    string device;
    AudioClip clip;
    int readPos;

    void StartUnity(int maxSeconds)
    {
        if (Microphone.devices.Length == 0) { Error = "no microphone found"; return; }
        device = Microphone.devices[0];
        Microphone.GetDeviceCaps(device, out int minF, out int maxF);
        SampleRate = (minF == 0 && maxF == 0) ? 16000 : Mathf.Clamp(16000, minF, maxF);
        clip = Microphone.Start(device, false, maxSeconds + 2, SampleRate);
        Description = $"Unity Microphone '{device}' {SampleRate} Hz";
        if (clip == null) Error = "Microphone.Start failed";
    }

    void PollUnity()
    {
        if (clip == null) return;
        int pos = Microphone.GetPosition(device);
        if (pos > 0) Started = true;
        int n = pos - readPos;
        if (n <= 0) return;
        var chunk = new float[n];
        clip.GetData(chunk, readPos);
        readPos = pos;
        double sum = 0;
        foreach (var s in chunk) sum += s * s;
        Level = (float)Math.Sqrt(sum / n);
        lock (samples) samples.AddRange(chunk);
    }

    void StopUnity()
    {
        if (device != null) { PollUnity(); Microphone.End(device); }
        clip = null;
    }
#endif
}
