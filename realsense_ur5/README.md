# UR5 + Intel RealSense

This folder contains two related workflows:

* **Wrist-mounted inspection:** a RealSense D435i on the UR5 tool captures
  RGB photographs or video while the arm visits taught poses or a generated
  dome-shaped sequence. Start with the instructions below.
* **Fixed-camera experiments:** a RealSense on a tripod records the robot while
  scripts collect telemetry and run motion experiments. See
  [recording/README.md](recording/README.md). This material includes historical
  experiment notes; the original recordings are not included in this repository.

The robot-control code was developed for a **UR5 CB2 with PolyScope 1.8.25319**
using its legacy TCP interfaces, not RTDE. Other robot generations, firmware,
network configurations and camera models require separate validation. No robot
or camera is needed to browse the documentation.

## Contents

| Path | Purpose |
| --- | --- |
| [recording/inspecao_realsense.py](recording/inspecao_realsense.py) | Inspection app, live preview, photos/video, and dome plan |
| [recording/README_INSPECAO.md](recording/README_INSPECAO.md) | Inspection operating details and trajectory limitations |
| [pendant_real.py](pendant_real.py) | On-screen pendant that commands the real robot |
| [ur5_comum.py](ur5_comum.py) | Shared CB2 communication and robot helpers |
| [recording/](recording/) | Camera utilities, experiment scripts, analysis, and campaign configurations |
| [sysid/](sysid/) | Optional system-identification analysis for recorded robot telemetry |

## Hardware and setup

You need a UR5/controller and physical teach pendant, a Windows computer with
Ethernet and USB 3, an Intel RealSense D435i, a suitable camera mount and a
secured USB cable. The inspection app uses the color stream; it does not create
a 3D reconstruction or save depth. The fixed-camera workflow has separate
recording options documented in its README.

Use Python 3.13 (tested in the original environment) with Tkinter. From
PowerShell, in this folder:

```powershell
py -3.13 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements-inspection.txt
```

For the fixed-camera experiments and analysis, install the larger dependency
set as well: `.\.venv\Scripts\python.exe -m pip install -r recording\requirements.txt`.
Connect the camera to USB 3 and close other applications using it. Check it with:

```powershell
.\.venv\Scripts\python.exe -c "import pyrealsense2 as rs; print([(d.get_info(rs.camera_info.name), d.get_info(rs.camera_info.serial_number)) for d in rs.context().query_devices()])"
```

## Connect the robot

On an **isolated direct Ethernet connection**, one known configuration is robot
`10.26.10.20` and PC Ethernet `10.26.10.10`, both with mask `255.255.255.0`.
Do not use the same IP on two robots connected at the same time. For a shared
network, obtain appropriate addresses and routing from the network administrator.
The app's IP field can be changed; the other scripts normally accept `--ip`
or an IP argument, as described in their help. Before connecting, check the
controller's actual address on its teach pendant.

Release the robot brakes using the physical pendant, then check connectivity:

```powershell
ping 10.26.10.20
.\.venv\Scripts\python.exe -c "import ur5_comum as u; print(u.verificar_pronto('10.26.10.20')); print(u.ler_juntas('10.26.10.20'))"
```

`RUNNING` and six joint angles confirm a response; these checks do not command
motion. The CB2 real-time interface may accept only one reader: close the
on-screen pendant or other robot readers before starting the inspection app.

## Wrist-mounted capture

1. Configure the actual tool payload, center of mass and TCP on the controller.
   Mount and secure the camera and cable, check clearances and keep the physical
   emergency stop accessible. The software does not detect collisions.
2. From this folder, run:

   ```powershell
   .\.venv\Scripts\python.exe recording\inspecao_realsense.py
   ```

3. Confirm the IP and live image. The camera must be visible in the preview.
   Move the robot to the intended start pose with the physical pendant or with
   `pendant_real.py` (which commands the robot), and close the on-screen pendant
   before capture if it holds the real-time connection.
4. For a generated plan, select **Set current pose as home**, set the wrist 1
   minimum, maximum and step and base step in degrees, then select **Generate
   dome plan**. Defaults produce 48 photo positions. Review the whole plan,
   including the initial return to home, the 360° base rotation and unwind,
   final return, camera support and USB cable. Alternatively, teach and save
   poses individually. See the [inspection guide](recording/README_INSPECAO.md).
5. Choose Photos or Video, speed, settling time and countdown. Select **Start
   capture**, confirm the path is clear, and leave the scene during the
   countdown. The red **STOP ROBOT** is a network command, not an emergency
   stop; use the physical emergency stop in danger.

Every new run is stored under `recording/sessions/inspecoes/<timestamp>/` with
PNGs or `video.mp4` and `meta.json`. Sessions, video and raw recordings are
ignored by Git and are not included in a clone. Back up any data you need.

## Limitations and first run

The generated path is a joint-space candidate, not collision avoidance or proof
of coverage. It cannot account for the mount, floor, fixtures, actual configured
joint limits, camera field of view, blind spots or cable winding. Check every
segment on the actual installation and perform an initial supervised low-speed
test. The MP4 has nominal 30 fps rather than frame-accurate timing. The camera
can be obscured and the region under the base can remain unseen.

The inspection application and its 30° test scan were used with the original
setup; use with another computer or robot has not been independently validated.
See the fixed-camera workflow documentation for its own testing history and
requirements. Robot-controller messages from the shared helpers may be in
Portuguese.
