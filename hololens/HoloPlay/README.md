# HoloPlay (HoloLens 2)

A **playroom** to try HoloLens 2 mechanics (hand tracking, grabbing, air tap, voice, spatial mesh) **without the PC
server**: everything runs on the headset. A floating lobby lets you pick a game:

- **Chess** - 40 cm board you can put on a real table ("place here"). Grab a piece and drop it on a square, or tap
  the piece and then the square; legal squares light up. Full rules (castling, en passant, promotion, check, mate,
  stalemate). Computer opponent with 3 levels (alpha-beta search on a background thread) or two players; undo,
  hint, play white/black.
- **Piano** - 2 octaves at real key size played with your **fingertips** (all 10 fingers, chords; faster = louder),
  or air tap. Sounds synthesized in code: piano, organ, synth; sustain, octave up/down, note names, demo songs and
  "teach me" (the next key lights up).
- **Archery** - a bow appears in your left fist; pinch the string with the other hand, pull back, let go. Arrows fly
  with gravity and stick in the real walls/furniture (spatial mesh). Targets appear ON your real walls, standing on
  tables, floating, moving (x2) and balloons; the spatial mesh occludes holograms, spawn sounds are 3D and an orange
  arrow points to targets out of view. Practice or a 60 s round (best score saved). Green aim line (hide aim).
- **Stargaze** - real **eye tracking**: rocks drift toward you; look at one to lock it, blink twice to fire (or
  pinch / "fire"); look at gold stars to collect them; "dwell mode" = looking 1 s destroys. HoloLens 2 has no blink
  API: `Eyes/EyeGaze` infers blinks from gaps in the eye data (0.11-0.7 s). An eye meter shows tracking, blinks
  and a 3 s timeline. Needs eye calibration (Settings > System > Calibration) and the eye-tracking permission.

Voice (English keywords, offline): "menu", "open chess", "open piano", "open archery", "open stargaze", "place here", "bring it here", "help"; each game
adds its own ("new game", "undo move", "hint", "hard", "organ sound", "teach me"...). Wrist menu (palm toward you -> MENU button on the forearm; touch it or look at it 1 s) with the same
actions. Sounds are generated in code (no audio files).

Unity 2022.3.62f3 · MRTK 2.8.3 (spatial awareness on, mesh not drawn) · OpenXR · UWP ARM64.

Main code: `PlayRoom` (lobby, voice, hand menu, help), `PlayGame` (base of a game: placement, move handle, helpers),
`Chess/ChessRules` (rules + `ChessAI`, plain C#, checked with perft), `Chess/ChessGame`, `Chess/ChessPieceMesh`
(pieces modelled in code), `Piano/PianoGame`, `Piano/PianoSynth`, `Archery/ArcheryGame` (bow, arrows, spawning on the mesh, HUD),
`Archery/ArcheryTarget`, `Sfx`. To add a game: subclass `PlayGame` and add
it in `HoloLensProjectSetup.UpdateSceneComponents` (`pr.games`).

## Requirements, build and install

Same as the other apps of this workspace (see HoloRoom/README.md): Unity 2022.3.62f3 with UWP support, Visual Studio
with UWP + C++ (ARM64), Windows SDK 10.0.22621, HoloLens Developer Mode + Device Portal. No PC server needed.

```powershell
powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1                       # USB
powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1 -Device 192.168.1.50  # Wi-Fi (HoloLens IP)
```

Open the app yourself the first time and allow the microphone (voice keywords).

## Accessibility (all apps of the workspace)

- Welcome card at start (`Welcome.cs`, Portuguese / English): what the app does and the first commands; "got it" /
  OK closes it, "show welcome" brings it back.
- Debug panel hidden by default ("show debug"); while hidden only the status line pops up when something happens.
  MRTK visual profiler (CPU/FPS) off.
- Wrist menu: palm toward you -> MENU button on the forearm (below the Windows Start button); touch it or look at
  it 1 s; the menu stays where it opened until Close.
