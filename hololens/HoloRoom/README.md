# HoloRoom (HoloLens 2)

Place **real-size virtual furniture in your real room** and arrange it by voice, by hand or by talking to an AI
assistant (Portuguese or English).

- 13 pieces with real sizes: sofa, armchair, coffee table, dining table, chair, bed, wardrobe, bookshelf, TV stand,
  desk, floor lamp, rug, plant (`Assets/Scripts/FurnitureCatalog.cs`), drawn with low-poly 3D models from the
  [Kenney Furniture Kit](https://kenney.nl/assets/furniture-kit) (CC0, `Assets/Models/Kenney`) stretched to the real
  size; "color" tints the fabric/wood.
- **Real room from Scene Understanding** (OpenXR plane detection): exact walls, floor and ceiling planes
  (`RoomPlanes`). Pieces stand on the real floor; "against the wall" puts the back exactly parallel to the wall;
  **let a piece go near a wall (< 25 cm, roughly parallel) and it snaps to it**; "room size" shows the size of the
  room and the distances to the walls; "show walls" draws the detected planes. Falls back to the spatial mesh.
- **Layouts are saved** with a persistent spatial anchor (`LayoutStore`): automatically after every change and
  restored when you reopen the app in the same room; "save layout two" / "load layout two" (one, two, three) to
  compare alternatives. Files: app LocalState `layouts/*.json`.
- A rectangle on the floor shows each footprint: yellow = selected, cyan = looked at, **red = it overlaps another
  piece or a real wall / real furniture**. Labels show the name and size in cm.
- Voice (English, on the device): "add sofa", "move left/right", "closer/farther", "rotate", "turn around", "face me",
  "against the wall", "duplicate", "remove this", "undo", "help"... Commands act on the piece you look at.
- Hands: grab near or with the hand ray and slide it on the floor; two hands rotate it.
- Wrist menu (palm toward you -> MENU button on the forearm; touch it or look at it 1 s) with all furniture and the main actions.
- **"assistant"** + free speech: the PC server (VoiceServer, profile `room`) gets the furniture and the distances to
  the real walls around you, and Claude answers with actions - e.g. "coloca o sofá encostado na parede da esquerda e
  uma mesa de centro na frente dele", "cabe uma cama de casal aqui?". Simple commands ("adicionar poltrona",
  "desfazer", "encosta na parede") are matched locally without Claude.

Unity 2022.3.62f3 · MRTK 2.8.3 (spatial awareness on) · OpenXR · UWP ARM64 · needs `VoiceServer` (`/audio`, X-App: room).

Main code: `RoomManager` (floor, walls, create/move/rotate/against wall/place near/snap, undo, scene JSON),
`RoomPlanes` (Scene Understanding), `LayoutStore` (anchors + layouts), `Furniture` (model, footprint, overlap check,
hand manipulation constraints), `FurnitureCatalog` (sizes + models), `RoomVoice` (keywords + assistant), `HandMenu`,
`HelpPanel`. Server prompt: `VoiceServer/profiles/room.py`. Menu *HoloLens2 > Build Furniture Prefabs* turns the FBX
models into `Assets/Resources/Furniture/*.prefab` (also run by *Update Scene Components*).

Ideas for next versions: measurements (distances, tape, resize by voice), walkway check, load a HoloScan room
model, more furniture types.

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
