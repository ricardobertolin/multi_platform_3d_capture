# HoloPlay - HoloLens 2 app (Unity 2022.3.62f3, MRTK 2.8.3, OpenXR, UWP ARM64)

Owner speaks Portuguese (pt-BR). See README.md. Playroom of games that run on the headset only (no PC server).

- Build + install (Unity must be closed): `powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1` (USB) or
  `-Device <HoloLens IP>`. Runs Unity `HoloLensProjectSetup.BuildUwpArm64` (bumps version), MSBuild, Device Portal install.
- Scene objects are created by `HoloLensProjectSetup.UpdateSceneComponents` (run it in batch after adding a game or
  changing serialized fields): GameObject `PlayRoom` with one child per game (`Chess`, `Piano`, `Archery`), DebugPanel,
  HelpPanel, HandMenu.
- New game: subclass `PlayGame` (Title, Description, Commands, MenuItems, HelpEn/Pt, build lazily in OnOpen -
  games start inactive so Start runs after OnOpen), register it in `pr.games`.
- Chess rules are plain C# (`Chess/ChessRules.cs`); verify changes with a perft test (dotnet console project that
  compiles that file: start d4 = 197281, kiwipete d3 = 97862).
- Archery: targets on layer 9, arrows raycast layer 9 + spatial mesh 31; mesh observer extents 5x3x5 and display
  option switched at runtime (occlusion while archery is open, None otherwise); hand rays off while open.
- Gotchas: black renders transparent on HoloLens (use dark colors, not black); speech keywords are English only;
  don't launch the app remotely right after install (mic permission prompt gets denied);
  app log: Device Portal LocalAppData\<package>\TempState\UnityPlayer.log.
