![MNET Banner](./Assets/SplashScreen/MNET_Cover_Youtube_Banner.png)

# MNET IEEE XR Remote Assist

A Quest 3 + PC remote assistance prototype by **Team MNET** (Monash Emerging Tech) for the IEEE VR 2027 3DUI Contest.

## Description

This project connects a Meta Quest 3/3S user and a PC user over local Wi-Fi. The Quest sends its MRUK room scan and live passthrough camera feed to the PC, where a remote helper can view the room in 3D, drop markers, draw on a shared whiteboard, and point at things in real time.

Main use cases we're targeting:
- Remote supervision / guided assistance
- Live digital twin viewing
- Interior layout and rearranging

## Features

**Working now (`main`):**
- **Room scan viewer:** Sends the Quest MRUK room scan to the PC as a 3D dollhouse.
- **Grabbable PC camera rig:** The PC camera shows up in the Quest user's room as a 3D rig that the Quest user can grab and move with controllers or hand pinch.
- **PC view modes:** Toggle (`Tab`) between the free-flying camera rig and a first-person view of the Quest camera feed.
- **Live passthrough feed:** Streams the Quest camera to the PC; clicking the feed or the 3D room drops synced 3D markers.
- **Markers, pointing, and measurement:** Shared 3D markers (`Shift + Click` / Quest `B`), pairwise distance lines (`M`), a pointing beam (`Space`, `1/2/3`), and live head/hand tracking.
- **Shared whiteboard:** Draw, move, and hide/show (`B`) a synced 3D whiteboard from either PC or Quest.
- **No-Quest simulator (`F2`):** Localhost mock Quest sender for testing PC features without a headset.

**In progress (`feature/3d-projection`):**
- **3D projection / mesh reconstruction:** GPU TSDF + Marching Cubes + projective keyframe texturing from Quest depth frames.
- **Planned:** 3D arrows/lines, furniture model upload/rearranging, and multi-headset sessions.

## Getting Started

**Requirements:**
- Unity `6000.6.0f1`
- Meta XR Core SDK & MRUK `207.0.0`, OpenXR `1.18.0`, URP `17.6.0`
- Windows PC and Meta Quest 3/3S on the same Wi-Fi network

**Running it:**
1. Open the project in Unity `6000.6.0f1`.
2. **PC:** Open `Assets/MRUKSpectator/Scenes/SpectatorPC.unity` and press **Play** (or build via `MRUK Spectator > Build PC Spectator Standalone (.exe)`).
3. **Quest:** Build and deploy `Assets/MRUKSpectator/Scenes/SpectatorQuest.unity` to the headset and allow Spatial Data and Camera permissions.
4. Both devices connect automatically over LAN (UDP `9051` discovery, TCP `9050`).

**Testing without a Quest:**
- Open `SpectatorPC.unity`, press **Play**, and hit **`F2`** to start the mock Quest simulator.

## Project Structure

- `Assets/MRUKSpectator/Scenes/` — PC and Quest scenes (`SpectatorPC.unity`, `SpectatorQuest.unity`)
- `Assets/MRUKSpectator/Scripts/Network/` — TCP/UDP server, Quest client, and packet protocol
- `Assets/MRUKSpectator/Scripts/Supervisor/` — Embodied PC camera rig, pointing beam, room-space helpers
- `Assets/MRUKSpectator/Scripts/RealityCapture/` — Live passthrough camera streaming and PIP raycasting
- `Assets/MRUKSpectator/Scripts/Whiteboard/` & `Markers/` — Shared whiteboard, 3D markers, and tape measure
- `Assets/MRUKSpectator/Scripts/Simulation/` — `F2` mock Quest simulator
- `Assets/SplashScreen/` — MNET logo and README banner

## Help

- **Quest won't connect to PC:** Make sure Windows Wi-Fi is set to **Private** (not Public), or allow TCP `9050` and UDP `9051` in Windows Firewall.
- **Blank room or camera feed:** Check that **Spatial Data** and **Headset Camera** permissions are enabled for the app on Quest, and that you have scanned the room.
- **PC controls:**
  - `Drag` Orbit | `WASD / Arrows` Pan | `Q / E` Up/Down | `Scroll` Zoom | `F` Refocus room
  - `Tab` Free Rig / 1st-Person POV | `Space` Pointing Beam (`1/2/3`) | `H` Hide/Show Rig
  - `Shift + Left-Click` Place Marker | `M` Tape Measure | `B` Hide/Show Whiteboard

## Version History

- **v0.3 (`feature/3d-projection`):** Early GPU TSDF + Marching Cubes + keyframe texturing prototype.
- **v0.2 (`main`):** Grabbable PC camera rig, Free Rig / 1st-Person POV modes, live passthrough stream, synced whiteboard toggle, tape measure, hand tracking, and `F2` simulator.
- **v0.1:** Initial MRUK room scan streaming, LAN auto-discovery, markers, and whiteboard.

## References

- Based on [Meta's Unity MRUK Sample](https://github.com/oculus-samples/Unity-MRUtilityKitSample) (MIT License), including `WorldLockTint.cs` and the `SceneWithRoom1.json` sample room used by the `F2` simulator.
- Built with Meta XR Core SDK and MR Utility Kit (`207.0.0`).
- Marching Cubes lookup tables on `feature/3d-projection` use Paul Bourke's standard tables.
