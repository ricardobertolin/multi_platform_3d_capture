# UR5 inspection with a wrist-mounted RealSense

The application shows the camera feed and moves through operator-taught joint
poses. At each stop it captures according to the selected mode:

| Mode | What it writes | Notes |
| --- | --- | --- |
| **Photos** | `foto_NNN.png` per capture pose, plus `depth_NNN.png` when the profile has depth | depth is 16-bit, aligned pixel by pixel to the color photo; multiply by `depth_scale` (in `meta.json`, 0.001 = millimetres) for metres; color intrinsics also in `meta.json` |
| **Clips (.db3 per stop)** | `pose_NNN/video.db3` per capture pose | raw streams of the camera profile, depth included |
| **Video (continuous MP4)** | a single `video.mp4` | starts at the first pose and records through the motion as well |

With **Recording by RealSense Viewer** checked, the application does not open
the camera at all: it only moves the robot and records the time of each stop,
so a continuous recording made in the Viewer can be cut afterwards.

The robot visits the poses once; the generated dome plan includes a return to
home, while manually taught plans return only if a home pose is included. Each
run is saved under `sessions/inspecoes/`, with `meta.json` and the measured
joints at each stop.

## Setup

1. Install dependencies with `pip install -r requirements.txt`. Python with
   Tkinter, OpenCV, Pillow, NumPy and pyrealsense2 is required.
2. Secure the camera and cable. Configure the actual payload, center of mass and
   TCP in the controller. Check cable clearance throughout the movement and
   keep the physical emergency stop accessible.
3. Connect the D435i over USB 3 and the robot over Ethernet. Close other
   programs using the camera or real-time port 30003. The robot must be RUNNING.
4. From `realsense_ur5/recording`, run `python inspecao_realsense.py`.

## Without robot

**Run without robot** is checked by default. All robot controls (IP, speed,
poses, dome, Start capture) are disabled and nothing is sent to the UR5. Position
the camera by hand and select **Capture now**:

* **Photos**: one PNG per press.
* **Clips**: one `pose_NNN/video.db3` per press (settle + length from the profile).
* **Video**: first press starts `video.mp4`, the same button (**Stop video**) ends it.

Captures go to `sessions/inspecoes/<timestamp>_manual/`, with a `meta.json`
that has `sem_robo: true` and records the profile used for every capture. **New
session** starts a new folder. Uncheck the box to use the robot again.

## Camera profile

A profile is a JSON file in `perfis_camera/` holding the whole camera
configuration: which streams to open, at which resolution and rate, and which
options to write to the sensors. It is the same set of settings one adjusts by
hand in the RealSense Viewer. Two come with the repository:

* `d435i_lab_medium_density.json`: depth 848x480 and color 1920x1080 at 30 fps,
  medium density preset, laser at its maximum 360, infrared off, 60 Hz power
  line frequency, auto exposure with a region of interest, color in `yuyv`.
* `d435i_cor_vga.json`: a single color stream at 640x480, which is what the
  application opened before profiles existed. Light, good for rehearsing a
  trajectory.

Pick one in the combobox and select **Edit profile...** to change any field.
**Use this profile** applies the change in memory, **Save to file...** writes a
new JSON that then appears in the combobox. Changing a profile reopens the
camera. The profile in use, plus the values read back from the sensor after
applying it, go into the `meta.json` of every run.

Two ordering details are handled by the code and matter if you port the
configuration elsewhere: `visual_preset` is written **before** the other depth
options, because it overwrites them (laser power included), and the
auto-exposure region of interest can only be written while the stream is
already running.

The region of interest is in pixels of the depth resolution and only means what
you intended while the framing does not change. It was tuned here with the
robot standing still. If brightness jumps from one stop to the next, turn
`roi_depth` off and let auto exposure use the whole image, or set a fixed
exposure for the lab lighting.

## Teach and run

1. Use the pendant to move the robot to a safe initial pose. Check the IP and
   preview, then select **Add current pose**. Repeat for each viewing direction
   in order, checking framing and clearance. Save and load the list as JSON.
2. Return the robot to a safe starting pose and check the path to the first
   pose. Each segment uses `movej` between joint configurations, so the path
   may differ from the manual movement. Review every segment and add intermediate
   poses as needed. The application does not check collisions or installation
   limits; validate the complete path at low speed before use.
3. Choose the mode, speed and settling time. Select **Start capture** and
   confirm after checking the area. The default speed is 0.15 rad/s; the
   interface limits it to 0.2 rad/s.
4. **STOP ROBOT** sends `stopj` and ends the sequence. This is a network stop,
   not an emergency stop: use the physical stop in an emergency. Closing the
   window during a run also requests a stop and waits for completion.

## Dome plan

Move the robot to the intended home pose using the pendant and select **Set
current pose as home**. Then select **Generate dome plan**. The generator
requires the base at approximately 0°. The sequence first returns to home,
sets wrist 2 (J5) to 90° relative to home, and visits wrist 1 (J4) angles
at -120°, -90°, -60° and -30° by default. Set **Wrist 1 min**, **Wrist 1 max**,
**Wrist 1 step** and **Base step** in whole degrees before generating a plan.
The wrist maximum is always included, even if the final interval is shorter.
At each level the base moves from 0° to 360° (30° increments by default),
capturing at 0° through 330° by default, then unwinds to
0° before the next level. It then returns wrist 1, wrist 2 and the whole robot
to home. Shoulder, elbow and wrist 3 retain their home joint positions. The plan
has 48 capture positions with the default settings. If the base interval does
not divide 360°, the final movement to 360° is shorter; 360° is not captured
because it repeats 0°.
Absolute J4 angles are used; J5 is offset from its recorded home angle.

**Countdown before motion** defaults to 15 seconds and can be stopped. Video
starts after reaching the first pose (home); photos and clips start at the first
marked capture pose. For a loaded or manually taught plan, video starts after its
first pose, which is not necessarily home. The red **STOP ROBOT** button sends a
network stop even when a capture is not running. It cannot guarantee immediate
stopping and is not a substitute for the physical emergency stop.

The generated dome is only a candidate trajectory. Before running it, verify
every sweep and transition, actual joint limits, floor and support clearance,
the camera's orientation, and cable clearance during rotation and unwinding.
Software checks only the broad joint bounds; it does not detect collisions or
check the camera/support geometry. Run a supervised low-speed trial first.

## Clips per stop

Each capture pose gets its own folder with `video.db3` and a `meta.json`. The
clip lasts **settle + length** seconds, both set in the profile. The settle
seconds at the beginning of the file are part of the recording and are meant to
be dropped offline: they cover the exposure converging and the last of the
mechanical settling after the arm stops. `meta.json` records the settle value
along with the arrival, capture start and capture end times of every stop, in
both `monotonic` and wall clock.

The recording is raw. librealsense writes the frames as the device delivers
them, with no compression, so the profile's data rate is also the disk rate.
The lab profile is about 149 MB/s, which is roughly 1.5 GB for a 10 second clip
and over 70 GB for the 48 poses of the default dome. The confirmation dialog
shows the estimate against the free space on the disk before anything moves.
A static scene at a stop does not need 300 frames: shorter clips, a lower color
resolution or a lower frame rate all cut this down a lot.

From version 2.57 the SDK records **rosbag2**, in `.db3`. It refuses `.bag`,
which older examples and documentation still use.

Post-processing is **not** in the file. The spatial, temporal and hole filling
filters, and the alignment between color and depth, are decisions made when
reading the recording, not when writing it, both here and in the Viewer. Do
them offline on the `.db3`. One consequence is welcome: there is no temporal
filter mixing the previous stop into the current one, which would otherwise
require discarding frames after every movement.

## Recording with the RealSense Viewer in parallel

The camera serves one process at a time. Checking **Recording by RealSense
Viewer** therefore does more than skip the writing: the application opens no
pipeline at all, so there is no preview and no check that the camera is still
alive during the run. The capture mode and the profile are disabled, and the
session's `meta.json` has `gravacao_externa: true` with no camera profile.

What the application still provides is the stop times, which is what you need
to cut a continuous recording into poses: `chegada` (the arm settled at the
pose), `captura` and `fim` for every capture pose, each with a wall clock
timestamp, next to the measured joints and TCP.

Those wall clock times come from the PC, while the frames in the Viewer
recording carry camera timestamps. To tie the two clocks together properly, use
the LED pulse method already in this folder: `achar_led.py` and
`verificar_sync.py`.

## Limitations and first run

Opening the camera pipeline blocks the whole window while it happens, including
the **STOP ROBOT** button, because `pipeline.start()` does not release the
Python interpreter. With a healthy camera this is short. With the camera
missing, or held by another program such as the Viewer, each attempt takes about
15 seconds, and the window stays frozen for that long. Clip mode reopens the
pipeline twice per capture pose, and the application waits for the preview to
come back before commanding the next movement, so both reopenings happen with
the robot standing still.

The program does not minimize arm extension or calculate actual 360° coverage,
collisions, field of view or blind spots. Coverage depends on the taught poses,
camera orientation and field of view, robot reach, lighting and obstacles.
Review the images and add overlapping views. The region under the base may not
be visible. Photos and MP4 are 2D images; no 3D map is generated. The clips do
contain depth, but turning them into a reconstruction is work for other tools.
MP4 uses the profile's nominal frame rate; dropped frames can change apparent
duration. Stop records in `meta.json` are annotations, not frame-accurate
synchronization. Controller error details may be in Portuguese because they
come from the existing `ur5_comum.py`.

Motion, field of view and recording cannot be validated without the robot and
camera connected. The profile, clip and external-recording logic in this folder
was exercised with a simulated camera and robot, not with hardware. First run a
supervised test with a few poses at low speed, with a short clip length, and
check the resulting files.
