# HoloVision - HoloLens 2 app (Unity 2022.3.62f3, MRTK 2.8.3, OpenXR, UWP ARM64)

Owner speaks Portuguese (pt-BR). See README.md for what the app does and setup from zero.

- Build + install (Unity must be closed): `powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1` (USB) or
  `-Device <HoloLens IP>`. It writes this PC's IP into `Assets/Scenes/HoloLens2Scene.unity` (`serverUrl`), runs Unity
  `HoloLensProjectSetup.BuildUwpArm64` (bumps version, regenerates Build/HoloVision), MSBuild Release ARM64, installs via Device Portal.
- Scene objects are created/updated by `HoloLensProjectSetup.UpdateSceneComponents` (Unity menu HoloLens2) - prefer
  changing that method over hand-editing the scene.
- Needs the PC server from the VoiceServer repo (port 8765). Never set a global ANTHROPIC_API_KEY (Claude Code would
  bill API credits); the server keeps its key encrypted (setup_server.ps1).
- Gotchas: Unity Microphone doesn't work on HoloLens 2 (use NativeMicRecorder/AudioGraph); HoloLens speech is
  English only; don't launch the app remotely right after install (permission prompt gets denied); debug panel
  shows `PC: ok/UNREACHABLE`; app log: Device Portal LocalAppData\<package>\TempState\UnityPlayer.log.
