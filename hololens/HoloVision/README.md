# HoloVision (HoloLens 2)

Look at a real object and say **"what is this"**: the app takes a photo (the object is marked by the cyan gaze
ring), Claude identifies it, and a label appears **anchored on the object** with its outline, a picture, name and
description. Say **"assistant"** to ask about it in Portuguese or English ("para que serve?", "que marca é?").
Teach it: look at a label and say **"wrong"** (then say what it is) or **"correct"** – corrections are remembered.
Room mesh and hand skeleton can be shown ("show mesh", "show hands"). Labels can be grabbed/moved or closed (X).
Privacy: photos stay in memory only; "forget photos" / "forget everything". Say **"help"** for all commands.

Unity 2022.3.62f3 · MRTK 2.8.3 (spatial awareness on) · OpenXR · UWP ARM64 · needs `VoiceServer` (`/vision`).

Main code: `Assets/Scripts/` – `VisionManager` (commands, flows, server), `GazeReticle` (eye gaze + spatial mesh,
mesh/hand display), `PhotoCapturer` (photo with holograms, fallback camera-only + drawn ring, image↔3D mapping),
`VisionLabel` (anchored label, box animation, thumbnail, drag, close), `HandSkeleton`, `HandMenu`, `HelpPanel`.
Server side: `VoiceServer/vision.py`.

## Requirements (development PC, once)

1. **Unity Hub** + **Unity 2022.3.62f3** with *Universal Windows Platform Build Support* (add the module in Unity Hub).
   Sign in to Unity Hub once (free Personal license).
2. **Visual Studio 2022/2026 Community** with workloads *Universal Windows Platform development* and
   *Desktop development with C++*, plus the components *MSVC v143 ARM64 build tools* and
   *Windows 11 SDK (10.0.22621.0)*.
3. **HoloLens 2**: Settings > Update & Security > For developers → *Developer Mode* and *Device Portal* on.
   The first time you open the Device Portal you create its user/password; `build_deploy.ps1` asks for them once
   and stores them encrypted.
4. The **voice server** (repo/folder `VoiceServer`): run its `setup_server.ps1` once, then `start_server.ps1`.

Unity packages (MRTK 2.8.3, Mixed Reality OpenXR 1.11.2) are restored automatically from `Packages/manifest.json`
(scoped registry) the first time Unity opens the project.

## Build and install

Close Unity, connect the HoloLens by USB-C (or use its Wi-Fi IP), then:

```powershell
powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1                       # USB
powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1 -Device 192.168.1.50  # Wi-Fi (HoloLens IP)
```

The script writes this PC's address into the app (`http://<PC IP>:8765`), builds with Unity + MSBuild
and installs as an **update** (keeps microphone/camera permissions). Each build bumps the package version.
The first build of a fresh clone takes long (Unity imports everything, IL2CPP compiles C++).
Options: `-ServerUrl http://x.x.x.x:8765`, `-SkipBuild`, `-SkipDeploy`, `-ResetCredentials`.

After installing, **open the app yourself with the headset on** the first time and answer *Yes* to the
microphone (and camera) permission. If a permission was denied: Settings > Privacy > Microphone/Camera.

The USB cable is only for installing. At runtime the app talks to the PC server over **Wi-Fi**
(same network required).

## Troubleshooting

- `No valid Unity Editor license` in `Logs/build_unity.log`: open Unity Hub, sign in, open the project once in
  the Unity Editor, close it, retry. (With the Microsoft Store/MSIX version of Unity Hub, batch mode may not see the
  license: copy `%LOCALAPPDATA%\Packages\UnityTechnologies.UnityHub_*\LocalCache\Local\Unity\licenses\*` to
  `%LOCALAPPDATA%\Unity\licenses\`.)
- MSBuild error about `WindowsMobile` SDK 10.0.26100: the build uses SDK 10.0.22621 (`BuildUwpArm64` sets it);
  install that SDK in Visual Studio Installer.
- Debug panel `PC: UNREACHABLE` → see the VoiceServer README.
- Menu **HoloLens2** inside the Unity Editor: *Configure Project*, *Update Scene Components*, *Build UWP (ARM64)*,
  *Generate App Icons* (code in `Assets/Editor/HoloLensProjectSetup.cs`).
