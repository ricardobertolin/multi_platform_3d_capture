# UR5 inspection with a wrist-mounted RealSense

The application shows the RGB camera feed and moves through operator-taught
joint poses. **Photos** mode waits for each pose to settle and saves a PNG.
**Video** mode records a continuous MP4 during motion and stops. The robot
visits the poses once; the generated dome plan includes a return to home, while
manually taught plans return only if a home pose is included. Each run is saved under
`sessions/inspecoes/`, with `meta.json` and measured joints at each stop.

## Setup

1. Install dependencies with `pip install -r requirements.txt`. Python with
   Tkinter, OpenCV, Pillow, NumPy and pyrealsense2 is required.
2. Secure the camera and cable. Configure the actual payload, center of mass and
   TCP in the controller. Check cable clearance throughout the movement and
   keep the physical emergency stop accessible.
3. Connect the D435i over USB 3 and the robot over Ethernet. Close other
   programs using the camera or real-time port 30003. The robot must be RUNNING.
4. From `realsense_ur5/recording`, run `python inspecao_realsense.py`.

## Teach and run

1. Use the pendant to move the robot to a safe initial pose. Check the IP and
   preview, then select **Add current pose**. Repeat for each viewing direction
   in order, checking framing and clearance. Save and load the list as JSON.
2. Return the robot to a safe starting pose and check the path to the first
   pose. Each segment uses `movej` between joint configurations, so the path
   may differ from the manual movement. Review every segment and add intermediate
   poses as needed. The application does not check collisions or installation
   limits; validate the complete path at low speed before use.
3. Choose **Photos** or **Video**, speed and settling time. Select **Start
   capture** and confirm after checking the area. The default speed is 0.15
   rad/s; the interface limits it to 0.2 rad/s.
4. **Stop capture and motion** sends `stopj` and ends the sequence. This is a
   network stop, not an emergency stop: use the physical stop in an emergency.
   Closing the window during a run also requests a stop and waits for completion.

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
has 48 photo positions with the default settings. If the base interval does
not divide 360°, the final movement to 360° is shorter; 360° is not captured
because it repeats 0°.
Absolute J4 angles are used; J5 is offset from its recorded home angle.

**Countdown before motion** defaults to 15 seconds and can be stopped. Video
starts after reaching the first pose (home); photos start at the first marked
photo pose. For a loaded or manually taught plan, video starts after its first
pose, which is not necessarily home. The red **STOP ROBOT** button sends a
network stop even when a capture is not running. It cannot guarantee immediate
stopping and is not a substitute for the physical emergency stop.

The generated dome is only a candidate trajectory. Before running it, verify
every sweep and transition, actual joint limits, floor and support clearance,
the camera's orientation, and cable clearance during rotation and unwinding.
Software checks only the broad joint bounds; it does not detect collisions or
check the camera/support geometry. Run a supervised low-speed trial first.

The program does not minimize arm extension or
calculate actual 360° coverage, collisions, field of view or blind spots. Coverage
depends on the taught poses, camera orientation and field of view, robot reach,
lighting and obstacles. Review the images and add overlapping views. The region
under the base may not be visible. The RGB camera captures 2D images; no depth
data or 3D map is generated. MP4 uses a nominal 30 fps; dropped frames can
change apparent duration. Stop records in `meta.json` are annotations, not
frame-accurate synchronization. Controller error details may be in Portuguese
because they come from the existing `ur5_comum.py`.

Motion, field of view and recording cannot be validated without the robot and
camera connected. First run a supervised test with a few poses at low speed,
and check the resulting images and video.
