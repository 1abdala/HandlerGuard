# 3D digital twin

The twin is plain Three.js (through react-three-fiber). There are **no model files**: every part is built in code from
boxes, cylinders, T-slot extrusions and tubes, and every texture is drawn on a canvas. Nothing is downloaded, so there
is nothing to license and nothing that can fail to load.

The simulator stays the single source of truth. The scene never invents telemetry or mechanics: moving parts follow the
snapshot that arrives over SignalR, and everything else is static hardware.

Snapshots arrive about ten times a second, but at 8x the arm can finish a whole lift between two of them. Each snapshot
therefore carries the position of every moving part at every simulator tick since the previous one (`motion[]`), and
`store/motion.ts` plays that record back 0.2 s behind the live data. The arm is drawn on the simulator's own path at every
speed, never on a straight line between two snapshots.

## What follows the simulator, and what does not

| Element | Source of what is drawn |
| --- | --- |
| Gantry carriage X position, Z rod and nozzle height | `armX`, `armZ` of the motion record |
| Vacuum indicator on the nozzle (brightness and colour) | `arm.vacuumOn`, measured `vacuumKpa` against the baseline, `PickArm` status |
| Tray X and Y stages | `trayX`, `trayY` of the motion record |
| Positioning-stage plate wobble | measured `positioningErrorUm` (exaggerated so it is visible); still while the arm is down at the nest |
| Vision ring light and light cone | `inspecting` (aligning, with the arm out of the camera's view), `VisionCamera` status |
| Contactor (slides over the socket, presses the device down), its tint | `contactorSlide`, `contactorPress`, `testStatus` |
| Sort gate flap | `gateAngle` of the motion record |
| Devices (position, marking colour) | `devices[]`, and `motion[].device` for the one device that is moving |
| Station indicator lamps, fault outlines, alarm tags | component `status` and the active alarms |
| Signal tower (green, amber, red) | any `Fault` or `Faulted` state = red, any `Warning` or `Recovering` = amber, running = green |
| Conveyor stubs, trays on them, tray magazine, cable looms, cabinet, enclosure, guards | **static**. The simulator does not model material flow on belts or tray stacking, so they are not animated. |

The vision-camera aim, the exaggerated stage wobble and the 22 mm device pitch are visual choices or simulator
constants, not measurements.

## Coordinates

1 scene unit = 100 mm. Machine X runs along the gantry, machine Y is scene Z (towards the operator), machine Z is scene
Y (up). The deck plate is recessed at `DECK_Y = -0.55`; every station rises from it to a common work surface at
`WORK_Y = 0.0825`, which is where the simulator puts devices (35 mm thick, centred 10 mm above its tray plane). That is
why trays, nests and sockets share one height. `layout.ts` holds all of these constants and the camera maths.

## Construction

`scenes/build.ts` is a small geometry builder. Parts are described with `box`, `cyl`, `extrusion`, `tube` and `panel`
calls and merged **per material**, so the whole machine is about 125 draw calls and 30 000 triangles. Bevels are only
added to parts large enough for them to be seen, which keeps the triangle count low for software renderers.

* `parts/MachineFrame.tsx`: cabinet with doors and nameplate, deck plate, hazard-striped front edge, aluminium
  T-slot frame, rear enclosure, yellow-framed mesh guards at both ends, safety light curtain, gantry beam with rails,
  cable duct and servo drive, signal tower.
* `parts/InputTray.tsx`: X/Y stage with ball screw, motors and guide rails, ESD tray with pockets, tray magazine.
* `parts/StageAndVision.tsx`: positioning stage with rotary table and motors, camera column, tilted camera with ring light.
* `parts/TestSocket.tsx`: test head with interface board, stiffener, socket body with contacts, and the contactor on its tower.
  The contactor parks behind the socket because the arm needs the space above it.
* `parts/SortGateAndBins.tsx`: pivoting gate flap with pneumatic actuator, pass and fail collection drawers.
* `parts/GantryArm.tsx`: carriage on the rails, Z housing and motor, rod, pneumatic line and vacuum nozzle.
* `parts/Conveyors.tsx`: tray infeed and output belt conveyors.
* `Studio.tsx`: factory floor, key light with shadows, fill light, procedural light probe and soft contact shadows.

To add a part: describe it in a `build(b: Builder)` function and render it with `<Static build={build} />`. Parts that
should react to a click pass `pickable`; decorative parts never intercept clicks.

## Rendering tiers

`scenes/quality.ts` picks a tier from the renderer name that the one-time WebGL probe reports:

* **high** (any real GPU): image-based lighting from a procedural light probe, 2048 px soft shadow map, a second fill
  light, 4x MSAA, device-pixel-ratio up to 1.75.
* **lite** (software rasterisers such as SwiftShader or llvmpipe, which CI browsers and remote desktops use): no light
  probe (metals become satin paint so they do not render black), no shadow map (contact shadows remain), no MSAA,
  reduced resolution.

Both tiers draw the same machine from the same snapshot. `?quality=high` or `?quality=lite` forces a tier.
Measured on a 2 vCPU server with a software rasteriser at 1600 x 900: lite about 3 frames per second, high about 0.6.
Real-GPU frame rates were **not** measured.

## Camera

The default overview is an elevated three-quarter view from the operator side. `fitOverview(aspect)` pulls it back along
its viewing direction just far enough that the whole machine, conveyors included, is inside the viewport, and the rig
re-fits it when the window changes shape until the user orbits. Presets (Tray, Arm, Stage, Socket, Gate and bins) fly
smoothly to the selected assembly; the Arm preset follows the carriage. `?cam=px,py,pz,tx,ty,tz` starts from another pose.
