![MNET Banner](./Assets/SplashScreen/MNET_Cover_Youtube_Banner.png)

# MNET IEEE XR Remote Assist

An asymmetric Cross-Reality (XR) remote assistance and digital twin system built by **Team MNET** (Monash Emerging Tech) for the **IEEE VR 2027 3DUI Contest**.

---

## Description

**MNET IEEE XR Remote Assist** connects an onsite **Meta Quest 3 / 3S** mixed-reality user with a remote **desktop supervisor** over LAN. Using Meta's Mixed Reality Utility Kit (MRUK) room scans and live passthrough sensors, the desktop client visualizes a synchronized 3D dollhouse of the physical room alongside a live camera feed, enabling bidirectional spatial guidance, shared annotations, and embodied viewpoint control.

Target applications:
- Remote supervision & guided task assistance
- Live spatial digital twin inspection
- Interior layout & workspace planning

---

## Features

### Confirmed Working
- **Room Scan Digital Twin:** Serializes the Quest MRUK room scan (`Wall`, `Floor`, `Table`, `Furniture` anchors) into an interactive PC 3D dollhouse with ceiling toggle and room-local alignment.
- **Embodied Grabbable Camera Rig:** Renders the desktop camera 1:1 inside the MR room as a physical Camera Rig that the Quest user can grab and reposition using Touch Grip or bare-hand pinch.
- **Dual PC View Modes:** Switch seamlessly (`Tab`) between **Free Rig** (`WASD/QE` + Orbit/Zoom) and **1st-Person POV** (live Quest passthrough camera feed or aligned 3D view).
- **Live Passthrough Camera & PIP Raycasting:** Streams calibrated Quest passthrough video (`PassthroughCameraAccess`) to PC; clicking either the 2D feed or the 3D dollhouse pins synchronized 3D markers in the room.
- **Bidirectional Spatial Annotations:** Synced 3D markers (`Shift+Click` / Touch `B`), automatic pairwise 3D tape-measure distances (`[M]`), 3-tier supervisor pointing beam (`Space`, `1/2/3`), and live 60 Hz head + 30 Hz tracked hand awareness.
- **Shared 6DoF Whiteboard:** Synchronized drawing, grabbing/positioning in room-local space, and remote PC ↔ Quest show/hide toggle (`[B]`).
- **No-Quest Loopback Simulator (`F2`):** Built-in desktop Quest simulator over localhost TCP (`127.0.0.1:9050`) for rapid PC development without a headset.

### In Progress (Active Pipeline)
- **PC GPU Volumetric Reconstruction:** Sparse-chunk GPU TSDF fusion (`TsdfVolumeFusion.compute`), bilateral depth filtering, incremental Marching Cubes (`MarchingCubesChunk.compute`), and depth-aware projective keyframe texturing (`SpectatorTsdfLit.shader`) from Quest `EnvironmentDepth` frames.
- **Expanded Annotations & Scene Tools:** 3D directional arrows/freehand spatial strokes, semantic furniture rearrangement/model upload, and multi-headset colocation testing.

---

## Getting Started

### Prerequisites
- **Unity:** `6000.6.0f1`
- **Packages:** `com.meta.xr.mrutilitykit` (`207.0.0`), `com.meta.xr.sdk.core` (`207.0.0`), `com.unity.xr.openxr` (`1.18.0`), `com.unity.render-pipelines.universal` (`17.6.0`)
- **Hardware:** Windows PC + Meta Quest 3 / 3S on the same local Wi-Fi network (or PC-only using the built-in `F2` simulator)

### Run on PC & Quest
1. Clone this repository and open it in **Unity `6000.6.0f1`**.
2. **PC Supervisor:** Open [SpectatorPC.unity](./Assets/MRUKSpectator/Scenes/SpectatorPC.unity) and press **Play** (or build via menu `MRUK Spectator > Build PC Spectator Standalone (.exe)`).
3. **Quest Headset:** Ensure [SpectatorQuest.unity](./Assets/MRUKSpectator/Scenes/SpectatorQuest.unity) is enabled in **File > Build Settings**, build & deploy to Quest, and grant **Spatial Data** + **Headset Camera** permissions when prompted.
4. Keep both devices on the same Wi-Fi subnet; the headset auto-discovers the PC via UDP beacon (`9051`) and connects over TCP (`9050`).

### Test Without a Quest
1. Open [SpectatorPC.unity](./Assets/MRUKSpectator/Scenes/SpectatorPC.unity) and press **Play**.
2. Press **`F2`** (or click **Simulate Quest [F2]**) to start the mock Quest loopback stream.

---

## Project Structure

- [Assets/MRUKSpectator/Scenes/](./Assets/MRUKSpectator/Scenes/) — `SpectatorPC.unity` (desktop server/UI) and `SpectatorQuest.unity` (headset client)
- [Assets/MRUKSpectator/Scripts/Network/](./Assets/MRUKSpectator/Scripts/Network/) — `SpectatorServer`, `QuestSender`, `SpectatorProtocol` (TCP/UDP framing & packet serialization)
- [Assets/MRUKSpectator/Scripts/Supervisor/](./Assets/MRUKSpectator/Scripts/Supervisor/) — Grabbable MR Camera Rig, 3-tier pointing beam, and room-local transforms
- [Assets/MRUKSpectator/Scripts/RealityCapture/](./Assets/MRUKSpectator/Scripts/RealityCapture/) — Live camera feed capture/raycasting & GPU TSDF + Marching Cubes pipeline
- [Assets/MRUKSpectator/Resources/](./Assets/MRUKSpectator/Resources/) — HLSL compute shaders (`QuestDepthDownsample`, `TsdfVolumeFusion`, `MarchingCubesChunk`), vertex/keyframe shader, and sample room JSON
- [Assets/MRUKSpectator/Scripts/Whiteboard/](./Assets/MRUKSpectator/Scripts/Whiteboard/) & [Markers/](./Assets/MRUKSpectator/Scripts/Markers/) — Synced 6DoF whiteboard, 3D markers, and tape measure
- [Assets/MRUKSpectator/Scripts/Simulation/](./Assets/MRUKSpectator/Scripts/Simulation/) — `F2` No-Quest loopback simulator
- [Assets/SplashScreen/](./Assets/SplashScreen/) — Team MNET branding and splash assets

---

## Help

- **Quest cannot find PC on Wi-Fi:** Set your Windows Wi-Fi network profile from **Public** to **Private** (or allow TCP `9050` & UDP `9051` in Windows Defender Firewall) and ensure AP/client isolation is off on your router/hotspot.
- **No room appears or camera feed is blank:** Verify **Spatial Data (`USE_SCENE`)** and **Headset Camera (`HEADSET_CAMERA`)** permissions are granted to the app in Quest OS settings, and ensure a Space Scan exists for the current room.
- **Controls quick reference (PC):**
  - `Drag` Orbit | `WASD / Arrows` Pan | `Q / E` Vertical | `Scroll` Zoom | `F` Focus room
  - `Tab` Toggle Free Rig / 1st-Person POV | `Space` Pointing Beam (`1/2/3` tier) | `H` Toggle Rig visibility
  - `Shift + Left-Click` Drop Marker | `M` Tape Measure | `B` Hide/Show Whiteboard | `C` Pause/Resume 3D Scan | `V` Toggle Voxel Size

---

## Version History

- **v0.3 (`feature/3d-projection` WIP)** — Prototype GPU volumetric TSDF fusion, edge-preserving depth filter, incremental Marching Cubes, room-boundary clipping, and projective keyframe texturing.
- **v0.2** — Replaced drone with 1:1 grabbable Camera Rig, added PC Free Rig / 1st-Person POV switcher, synced whiteboard visibility toggle, conflict-free navigation, tracked hands + camera frustum, 3D tape measure, and `F2` loopback simulator.
- **v0.1** — Initial MRUK room scan serialization, TCP/UDP auto-discovery, 3D markers, and shared whiteboard over LAN.

---

## References & Used Code

- **Meta `Unity-MRUtilityKitSample`** ([github.com/oculus-samples/Unity-MRUtilityKitSample](https://github.com/oculus-samples/Unity-MRUtilityKitSample), MIT License) — Initial Unity/MRUK project template, `WorldLockTint.cs` (relocated to [Assets/MRUKSpectator/Scripts/Visualization/WorldLockTint.cs](./Assets/MRUKSpectator/Scripts/Visualization/WorldLockTint.cs)), and sample room data `SceneWithRoom1.json` (used as `Assets/MRUKSpectator/Resources/SpectatorSampleRoom.json` for the `F2` loopback simulator).
- **Meta XR Core SDK & MR Utility Kit (`207.0.0`)** — Scene API (`MRUK`, `MRUKRoom`, `MRUKAnchor`), `EnvironmentDepthManager`, and `PassthroughCameraAccess`.
- **Paul Bourke Marching Cubes Lookup Tables** — Standard 256-configuration edge and triangle tables used in `MarchingCubesTables.cs` on the `feature/3d-projection` branch.
