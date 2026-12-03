# HoloShapes (HoloLens 2)

Mixed-reality playground: create, move, recolor and stack 3D shapes (cube, sphere, cylinder, capsule, pyramid,
cone) with **voice** (fixed English commands on the device), a **wrist menu** (palm toward you -> MENU button on the forearm), **hands** (grab, push –
shapes collide with particles and sound) and an **AI assistant**: say *"assistant"* and speak freely in
Portuguese or English ("adiciona duas esferas amarelas e deixa elas maiores"). Say **"help"** in the app for all
commands.

Unity 2022.3.62f3 · MRTK 2.8.3 · OpenXR · IL2CPP · UWP ARM64. Assistant needs the `VoiceServer` running on a PC.

Main code: `Assets/Scripts/` – `ShapeManager` (shapes, undo, gaze outline, scene JSON), `ShapeObject`,
`VoiceCommands` (keywords), `VoiceAssistant` (recording → server), `NativeMicRecorder` (AudioGraph; Unity's
Microphone does not work on HoloLens 2), `HandMenu`, `HelpPanel`, `DebugPanel`, `SpawnFeedback`.
Server-side prompt: `VoiceServer/profiles/shapes.py`.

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
