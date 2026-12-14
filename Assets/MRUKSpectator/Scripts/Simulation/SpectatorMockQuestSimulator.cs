using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Markers;
using MRUKSpectator.Network;
using MRUKSpectator.RealityCapture;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Visualization;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.Simulation
{
    /// <summary>
    /// Runs a full Quest 3 loopback simulation over TCP (127.0.0.1:9050) so the entire
    /// cross-reality RGB-D dollhouse fusion workflow can be tested on PC without a physical headset.
    /// Press F2 (or use the HUD button) to start/stop. Auto-yields if a real Quest connects.
    /// </summary>
    public class SpectatorMockQuestSimulator : MonoBehaviour
    {
        public static SpectatorMockQuestSimulator Instance { get; private set; }

        [Header("Loopback Connection")]
        [SerializeField] private int _tcpPort = PacketFramer.DefaultTcpPort;
        [SerializeField] private float _poseHz = 30f;
        [SerializeField] private float _pipHz = 20f;
        [SerializeField] private float _depthHz = 8f;

        public bool IsSimulating { get; private set; }
        public bool TsdfScanningEnabled { get; set; } = true;

        private TcpClient _client;
        private NetworkStream _stream;
        private Thread _workerThread;
        private volatile bool _shouldStop;
        private readonly object _sendLock = new();
        private readonly ConcurrentQueue<TsdfControlPacket> _tsdfControls = new();

        private string _playerId = "Player_1";
        private string _roomJson = "";
        private bool _sentRoomJson;
        private float _simTime;
        private float _lastPoseSendTime;
        private float _lastPipSendTime;
        private float _lastDepthSendTime;
        private ushort[] _mockDepthMm;
        private volatile bool _depthCompressInFlight;

        private GameObject _clutterRoot;
        private Vector3 _workbenchCenter = new Vector3(0f, 0.78f, 0f);
        private Vector3 _currentHeadWorldPos;
        private Quaternion _currentHeadWorldRot = Quaternion.identity;
        private Vector3 _leftHandWorldPos;
        private Quaternion _leftHandWorldRot = Quaternion.identity;
        private Vector3 _rightHandWorldPos;
        private Quaternion _rightHandWorldRot = Quaternion.identity;

        private Camera _mockCamera;
        private RenderTexture _mockRt;
        private Texture2D _mockReadTex;
        private readonly List<Texture2D> _proceduralTextures = new();
        private readonly List<Material> _proceduralMaterials = new();

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            StopSimulation();
            CleanupMockAssets();
        }

        public void ToggleSimulation()
        {
            if (IsSimulating) StopSimulation();
            else StartSimulation();
        }

        public void StartSimulation()
        {
            if (IsSimulating) return;

            if (SpectatorServer.Instance != null && SpectatorServer.Instance.HasExternalClientConnected())
            {
                Debug.LogWarning("[SpectatorMockQuestSimulator] External Quest already connected; simulator not started.");
                return;
            }

            TextAsset roomAsset = Resources.Load<TextAsset>("SpectatorSampleRoom");
            if (roomAsset == null || string.IsNullOrEmpty(roomAsset.text))
            {
                Debug.LogError("[SpectatorMockQuestSimulator] Missing Resources/SpectatorSampleRoom.json!");
                return;
            }

            _roomJson = roomAsset.text;
            _sentRoomJson = false;
            _lastDepthSendTime = 0f;
            TsdfScanningEnabled = true;
            _shouldStop = false;
            IsSimulating = true;

            EnsureMockCamera();

            _workerThread = new Thread(RunLoopbackClient) { IsBackground = true };
            _workerThread.Start();
            Debug.Log("[SpectatorMockQuestSimulator] Started no-Quest loopback simulation (F2 to stop).");
        }

        public void StopSimulation()
        {
            if (!IsSimulating && _client == null) return;

            _shouldStop = true;
            IsSimulating = false;

            try { _stream?.Close(); } catch { }
            try { _client?.Close(); } catch { }
            _stream = null;
            _client = null;

            if (_clutterRoot != null)
            {
                _clutterRoot.SetActive(false);
            }

            Debug.Log("[SpectatorMockQuestSimulator] Stopped loopback simulation.");
        }

        private void Update()
        {
            if (WasF2Pressed())
            {
                ToggleSimulation();
            }

            if (!IsSimulating) return;

            if (SpectatorServer.Instance != null && SpectatorServer.Instance.HasExternalClientConnected())
            {
                Debug.Log("[SpectatorMockQuestSimulator] External Quest connected — yielding and stopping simulator.");
                StopSimulation();
                return;
            }

            while (_tsdfControls.TryDequeue(out var ctrl))
            {
                if (ctrl.command == TsdfControlPacket.CmdSetScanning)
                {
                    TsdfScanningEnabled = ctrl.param != 0;
                }
            }

            if (!_sentRoomJson && IsTcpConnected())
            {
                _sentRoomJson = true;
                SendPacket(PacketType.RoomData, Encoding.UTF8.GetBytes(_roomJson));
            }

            if (SpectatorRoomManager.Instance == null || !SpectatorRoomManager.Instance.HasRoomLoaded) return;

            if (_clutterRoot == null)
            {
                BuildMockWorkbenchProps();
            }

            _simTime += Time.deltaTime;
            UpdateSimulatedHeadAndHands();

            if (!IsTcpConnected()) return;

            if (Time.unscaledTime - _lastPoseSendTime >= 1f / Mathf.Max(1f, _poseHz))
            {
                _lastPoseSendTime = Time.unscaledTime;
                SendMockHeadAndHandPoses();
            }

            if (Time.unscaledTime - _lastPipSendTime >= 1f / Mathf.Max(1f, _pipHz))
            {
                _lastPipSendTime = Time.unscaledTime;
                CaptureAndSendMockPipFrame();
            }

            if (TsdfScanningEnabled && !_depthCompressInFlight && Time.unscaledTime - _lastDepthSendTime >= 1f / Mathf.Max(0.5f, _depthHz))
            {
                _lastDepthSendTime = Time.unscaledTime;
                CaptureAndSendMockDepthFrame();
            }
        }

        private bool IsTcpConnected() => _client != null && _client.Connected && _stream != null;

        private void RunLoopbackClient()
        {
            while (!_shouldStop)
            {
                try
                {
                    _client = new TcpClient();
                    _client.NoDelay = true;
                    _client.Connect("127.0.0.1", _tcpPort);
                    _stream = _client.GetStream();

                    while (!_shouldStop && _client.Connected)
                    {
                        if (!PacketFramer.TryReadPacket(_stream, out PacketType type, out byte[] payload))
                        {
                            break;
                        }

                        switch (type)
                        {
                            case PacketType.AssignPlayer:
                                var assign = AssignPlayerPacket.Deserialize(payload);
                                if (!string.IsNullOrEmpty(assign.playerId))
                                {
                                    _playerId = assign.playerId;
                                }
                                break;

                            case PacketType.TsdfControl:
                                _tsdfControls.Enqueue(TsdfControlPacket.Deserialize(payload));
                                break;
                        }
                    }
                }
                catch
                {
                    if (_shouldStop) break;
                    Thread.Sleep(500);
                }
            }
        }

        private void SendPacket(PacketType type, byte[] payload)
        {
            if (!IsTcpConnected()) return;
            try
            {
                byte[] framed = PacketFramer.WrapPacket(type, payload);
                lock (_sendLock)
                {
                    if (!IsTcpConnected()) return;
                    _stream.Write(framed, 0, framed.Length);
                }
            }
            catch { }
        }

        private void BuildMockWorkbenchProps()
        {
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            _workbenchCenter = FindWorkbenchSurfaceCenter(room);

            _clutterRoot = new GameObject("MockPhysicalClutterRoot");
            _clutterRoot.transform.position = _workbenchCenter;

            // Add a local worklight only active during mock camera renders
            GameObject lightGo = new GameObject("MockWorklight");
            lightGo.transform.SetParent(_clutterRoot.transform, false);
            lightGo.transform.localPosition = new Vector3(0.15f, 1.2f, -0.3f);
            Light light = lightGo.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 6f;
            light.intensity = 2.5f;

            // 1. Open Laptop on left side of workbench
            Material laptopBodyMat = CreateCheckerMaterial("MockLaptopBody", new Color(0.18f, 0.20f, 0.24f), new Color(0.26f, 0.29f, 0.34f), 8);
            Material laptopScreenMat = CreateScreenMaterial("MockLaptopScreen");
            CreateMockProp("MockLaptopBase", PrimitiveType.Cube, new Vector3(-0.24f, 0.012f, 0.02f), new Vector3(0.32f, 0.022f, 0.22f), Quaternion.Euler(0f, 18f, 0f), laptopBodyMat);
            CreateMockProp("MockLaptopScreen", PrimitiveType.Cube, new Vector3(-0.27f, 0.12f, 0.11f), new Vector3(0.31f, 0.20f, 0.012f), Quaternion.Euler(-16f, 18f, 0f), laptopScreenMat);

            // 2. Sensor Prototype / Oscilloscope Unit in center
            Material scopeMat = CreateCheckerMaterial("MockScopeBody", new Color(0.86f, 0.50f, 0.10f), new Color(0.95f, 0.72f, 0.22f), 6);
            Material portMat = CreateCheckerMaterial("MockScopeFront", new Color(0.08f, 0.55f, 0.85f), new Color(0.15f, 0.82f, 0.96f), 4);
            CreateMockProp("MockSensorUnit", PrimitiveType.Cube, new Vector3(0.09f, 0.075f, 0.05f), new Vector3(0.22f, 0.15f, 0.16f), Quaternion.Euler(0f, -12f, 0f), scopeMat);
            CreateMockProp("MockSensorPortFace", PrimitiveType.Cube, new Vector3(0.075f, 0.075f, -0.032f), new Vector3(0.16f, 0.09f, 0.02f), Quaternion.Euler(0f, -12f, 0f), portMat);

            // 3. Mug & Cable Conduit on right side
            Material mugMat = CreateCheckerMaterial("MockMug", new Color(0.82f, 0.22f, 0.30f), new Color(0.96f, 0.94f, 0.92f), 6);
            Material cableMat = CreateCheckerMaterial("MockCable", new Color(0.12f, 0.78f, 0.48f), new Color(0.08f, 0.50f, 0.32f), 10);
            CreateMockProp("MockCoffeeMug", PrimitiveType.Cylinder, new Vector3(0.32f, 0.055f, -0.04f), new Vector3(0.085f, 0.055f, 0.085f), Quaternion.identity, mugMat);
            CreateMockProp("MockCableConduit", PrimitiveType.Cube, new Vector3(0.20f, 0.012f, 0.16f), new Vector3(0.38f, 0.022f, 0.035f), Quaternion.Euler(0f, 24f, 0f), cableMat);

            // Keep hidden in normal frames so PC Spectator camera only sees coarse MRUK boxes until RGB-D patches are captured
            _clutterRoot.SetActive(false);
        }

        private void CreateMockProp(string name, PrimitiveType type, Vector3 localPos, Vector3 localScale, Quaternion localRot, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(_clutterRoot.transform, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            Renderer rend = go.GetComponent<Renderer>();
            if (rend != null)
            {
                rend.sharedMaterial = mat;
                rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private Vector3 FindWorkbenchSurfaceCenter(MRUKRoom room)
        {
            if (room == null) return new Vector3(0f, 0.78f, 0f);

            MRUKAnchor best = null;
            float bestArea = -1f;

            foreach (var anchor in room.Anchors)
            {
                if (!anchor.VolumeBounds.HasValue) continue;
                bool isTable = anchor.HasAnyLabel(MRUKAnchor.SceneLabels.TABLE);
                bool isFallbackSurface = anchor.HasAnyLabel(MRUKAnchor.SceneLabels.STORAGE | MRUKAnchor.SceneLabels.BED | MRUKAnchor.SceneLabels.OTHER);
                if (!isTable && !isFallbackSurface) continue;

                Bounds wb = ComputeWorldBounds(anchor);
                float area = wb.size.x * wb.size.z;
                if (isTable) area += 100f; // Strongly prioritize TABLE anchors
                if (area > bestArea)
                {
                    bestArea = area;
                    best = anchor;
                }
            }

            if (best != null)
            {
                Bounds wb = ComputeWorldBounds(best);
                return new Vector3(wb.center.x, wb.max.y, wb.center.z);
            }

            Vector3 roomCenter = SpectatorRoomManager.Instance != null
                ? SpectatorRoomManager.Instance.RoomBounds.center
                : room.transform.position;
            return new Vector3(roomCenter.x, 0.78f, roomCenter.z);
        }

        private static Bounds ComputeWorldBounds(MRUKAnchor anchor)
        {
            Bounds local = anchor.VolumeBounds.Value;
            Vector3 min = local.min;
            Vector3 max = local.max;
            Vector3 first = anchor.transform.TransformPoint(min);
            Bounds world = new Bounds(first, Vector3.zero);
            for (int ix = 0; ix < 2; ix++)
            for (int iy = 0; iy < 2; iy++)
            for (int iz = 0; iz < 2; iz++)
            {
                Vector3 corner = new Vector3(ix == 0 ? min.x : max.x, iy == 0 ? min.y : max.y, iz == 0 ? min.z : max.z);
                world.Encapsulate(anchor.transform.TransformPoint(corner));
            }
            return world;
        }

        private void UpdateSimulatedHeadAndHands()
        {
            float sweepAngle = Mathf.Sin(_simTime * 0.45f) * 0.85f;
            float radial = 1.02f + Mathf.Cos(_simTime * 0.35f) * 0.12f;
            Vector3 offset = new Vector3(Mathf.Sin(sweepAngle) * radial, 0.76f + Mathf.Sin(_simTime * 0.7f) * 0.08f, -Mathf.Cos(sweepAngle) * radial);
            _currentHeadWorldPos = _workbenchCenter + offset;

            Vector3 lookTarget = _workbenchCenter + new Vector3(Mathf.Sin(_simTime * 0.6f) * 0.16f, 0.05f, 0f);
            Vector3 lookDir = (lookTarget - _currentHeadWorldPos).normalized;
            _currentHeadWorldRot = Quaternion.LookRotation(lookDir, Vector3.up);

            Vector3 rightVec = _currentHeadWorldRot * Vector3.right;
            Vector3 forwardVec = _currentHeadWorldRot * Vector3.forward;
            _leftHandWorldPos = _currentHeadWorldPos + forwardVec * 0.36f - rightVec * 0.20f + Vector3.down * 0.24f;
            _rightHandWorldPos = _currentHeadWorldPos + forwardVec * 0.42f + rightVec * 0.18f + Vector3.down * (0.20f + Mathf.Sin(_simTime * 1.4f) * 0.03f);
            _leftHandWorldRot = Quaternion.LookRotation((_workbenchCenter - _leftHandWorldPos).normalized, Vector3.up);
            _rightHandWorldRot = Quaternion.LookRotation((lookTarget - _rightHandWorldPos).normalized, Vector3.up);
        }

        private void SendMockHeadAndHandPoses()
        {
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            SendPacket(PacketType.PoseData, PosePacket.Serialize(new PosePacket
            {
                playerId = _playerId,
                position = SupervisorRoomSpace.WorldToLocalPoint(room, _currentHeadWorldPos),
                rotation = SupervisorRoomSpace.WorldToLocalRotation(room, _currentHeadWorldRot),
                timestamp = Time.unscaledTime
            }));

            SendPacket(PacketType.HandPoseData, HandPosePacket.Serialize(new HandPosePacket
            {
                playerId = _playerId,
                flags = HandPosePacket.FlagLeftTracked | HandPosePacket.FlagRightTracked,
                leftLocalPos = SupervisorRoomSpace.WorldToLocalPoint(room, _leftHandWorldPos),
                leftLocalRot = SupervisorRoomSpace.WorldToLocalRotation(room, _leftHandWorldRot),
                rightLocalPos = SupervisorRoomSpace.WorldToLocalPoint(room, _rightHandWorldPos),
                rightLocalRot = SupervisorRoomSpace.WorldToLocalRotation(room, _rightHandWorldRot)
            }));
        }

        private void CaptureAndSendMockPipFrame()
        {
            byte[] jpeg = RenderMockCameraJpeg(640, 480, 72);
            if (jpeg == null || jpeg.Length == 0) return;

            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            Matrix4x4 roomToWorld = room != null ? room.transform.localToWorldMatrix : Matrix4x4.identity;
            const float aspect = 4f / 3f;
            float halfTanY = Mathf.Tan(_mockCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float halfTanX = halfTanY * aspect;
            Matrix4x4 uvProj = Matrix4x4.identity;
            uvProj.m00 = 0.5f / halfTanX;
            uvProj.m02 = 0.5f;
            uvProj.m11 = 0.5f / halfTanY;
            uvProj.m12 = 0.5f;
            Matrix4x4 rgbRoomToUv = uvProj * (Matrix4x4.TRS(_currentHeadWorldPos, _currentHeadWorldRot, Vector3.one).inverse * roomToWorld);

            SendPacket(PacketType.CameraFrame, CameraFramePacket.Serialize(new CameraFramePacket
            {
                playerId = _playerId,
                camLocalPos = SupervisorRoomSpace.WorldToLocalPoint(room, _currentHeadWorldPos),
                camLocalRot = SupervisorRoomSpace.WorldToLocalRotation(room, _currentHeadWorldRot),
                verticalFovDegrees = _mockCamera.fieldOfView,
                aspect = aspect,
                jpegBytes = jpeg,
                hasRgbRoomToUv = 1,
                rgbRoomToUv = rgbRoomToUv
            }));
        }

        private void CaptureAndSendMockDepthFrame()
        {
            const int depthW = 128;
            const int depthH = 128;
            const int pixelCount = depthW * depthH;

            EnsureMockCamera();
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            Matrix4x4 roomToWorld = room != null ? room.transform.localToWorldMatrix : Matrix4x4.identity;

            float vFov = _mockCamera.fieldOfView;
            const float aspect = 4f / 3f;
            float halfTanY = Mathf.Tan(vFov * 0.5f * Mathf.Deg2Rad);
            float halfTanX = halfTanY * aspect;

            if (_mockDepthMm == null || _mockDepthMm.Length != pixelCount)
            {
                _mockDepthMm = new ushort[pixelCount];
            }

            Vector3 headPos = _currentHeadWorldPos;
            Quaternion headRot = _currentHeadWorldRot;
            Vector3 camForward = headRot * Vector3.forward;

            var hiddenObjects = new List<GameObject>();
            bool tsdfWasHidden = false;
            try
            {
                if (_clutterRoot != null) _clutterRoot.SetActive(true);
                HideSceneOverlayVisuals(hiddenObjects);
                if (SpectatorTsdfManager.Instance != null)
                {
                    SpectatorTsdfManager.Instance.SetTemporarilyHidden(true);
                    tsdfWasHidden = true;
                }
                Physics.SyncTransforms();

                for (int py = 0; py < depthH; py++)
                {
                    float v = (py + 0.5f) / depthH;
                    float y = (v * 2f - 1f) * halfTanY;
                    int rowOffset = py * depthW;

                    for (int px = 0; px < depthW; px++)
                    {
                        float u = (px + 0.5f) / depthW;
                        float x = (u * 2f - 1f) * halfTanX;
                        Vector3 worldDir = (headRot * new Vector3(x, y, 1f)).normalized;

                        ushort mm = 0;
                        if (Physics.Raycast(new Ray(headPos, worldDir), out RaycastHit hit, 6.5f, ~0, QueryTriggerInteraction.Ignore))
                        {
                            if (hit.collider.GetComponentInParent<NetworkMarker>() == null &&
                                hit.collider.GetComponentInParent<MRUKSpectator.Whiteboard.SpectatorWhiteboard>() == null)
                            {
                                float eyeZ = Vector3.Dot(hit.point - headPos, camForward);
                                if (eyeZ >= 0.15f && eyeZ <= 2.4f)
                                {
                                    mm = (ushort)Mathf.Clamp(Mathf.RoundToInt(eyeZ * 1000f), 1, 65000);
                                }
                            }
                        }

                        _mockDepthMm[rowOffset + px] = mm;
                    }
                }
            }
            finally
            {
                if (_clutterRoot != null) _clutterRoot.SetActive(false);
                RestoreSceneOverlayVisuals(hiddenObjects);
                if (tsdfWasHidden && SpectatorTsdfManager.Instance != null)
                {
                    SpectatorTsdfManager.Instance.SetTemporarilyHidden(false);
                }
                Physics.SyncTransforms();
            }

            const float nearZ = 0.1f;
            const float farZ = 10.0f;
            Matrix4x4 proj = new Matrix4x4
            {
                m00 = 1f / halfTanX,
                m11 = 1f / halfTanY,
                m22 = -(farZ + nearZ) / (farZ - nearZ),
                m23 = -(2f * farZ * nearZ) / (farZ - nearZ),
                m32 = -1f
            };
            Matrix4x4 view = Matrix4x4.TRS(headPos, headRot, new Vector3(1f, 1f, -1f)).inverse;
            Matrix4x4 depthRoomToClip = proj * view * roomToWorld;
            Vector4 depthZParams = new Vector4(
                -(2f * farZ * nearZ) / (farZ - nearZ),
                -(farZ + nearZ) / (farZ - nearZ),
                0f, 0f);

            Matrix4x4 uvProj = Matrix4x4.identity;
            uvProj.m00 = 0.5f / halfTanX;
            uvProj.m02 = 0.5f;
            uvProj.m11 = 0.5f / halfTanY;
            uvProj.m12 = 0.5f;
            Matrix4x4 rgbRoomToUv = uvProj * (Matrix4x4.TRS(headPos, headRot, Vector3.one).inverse * roomToWorld);

            Vector3 sensorOriginLocal = SupervisorRoomSpace.WorldToLocalPoint(room, headPos);
            ushort[] depthCopy = (ushort[])_mockDepthMm.Clone();
            string playerId = _playerId;
            float ts = Time.unscaledTime;

            _depthCompressInFlight = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    byte[] compressed = DepthFramePacket.CompressDepthMm(depthCopy);
                    if (compressed != null && compressed.Length > 0 && IsTcpConnected())
                    {
                        SendPacket(PacketType.DepthFrame, DepthFramePacket.Serialize(new DepthFramePacket
                        {
                            playerId = playerId,
                            timestamp = ts,
                            width = depthW,
                            height = depthH,
                            depthRoomToClip = depthRoomToClip,
                            depthZParams = depthZParams,
                            sensorOriginLocal = sensorOriginLocal,
                            hasRgbCalibration = 1,
                            rgbRoomToUv = rgbRoomToUv,
                            compressedDepthMm = compressed
                        }));
                    }
                }
                catch { }
                finally
                {
                    _depthCompressInFlight = false;
                }
            });
        }

        private byte[] RenderMockCameraJpeg(int width, int height, int quality)
        {
            EnsureMockCamera();
            if (_mockRt == null || _mockRt.width != width || _mockRt.height != height)
            {
                if (_mockRt != null)
                {
                    _mockRt.Release();
                    Destroy(_mockRt);
                }
                _mockRt = new RenderTexture(width, height, 16, RenderTextureFormat.ARGB32);
                _mockRt.Create();
            }

            if (_mockReadTex == null || _mockReadTex.width != width || _mockReadTex.height != height)
            {
                if (_mockReadTex != null) Destroy(_mockReadTex);
                _mockReadTex = new Texture2D(width, height, TextureFormat.RGB24, false);
            }

            var hiddenObjects = new List<GameObject>();
            bool tsdfWasHidden = false;
            try
            {
                if (_clutterRoot != null) _clutterRoot.SetActive(true);
                HideSceneOverlayVisuals(hiddenObjects);
                if (SpectatorTsdfManager.Instance != null)
                {
                    SpectatorTsdfManager.Instance.SetTemporarilyHidden(true);
                    tsdfWasHidden = true;
                }

                _mockCamera.transform.SetPositionAndRotation(_currentHeadWorldPos, _currentHeadWorldRot);
                _mockCamera.aspect = width / (float)height;
                _mockCamera.targetTexture = _mockRt;
                _mockCamera.Render();

                RenderTexture prevActive = RenderTexture.active;
                RenderTexture.active = _mockRt;
                _mockReadTex.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                _mockReadTex.Apply(false);
                RenderTexture.active = prevActive;
                _mockCamera.targetTexture = null;

                return _mockReadTex.EncodeToJPG(quality);
            }
            finally
            {
                if (_clutterRoot != null) _clutterRoot.SetActive(false);
                RestoreSceneOverlayVisuals(hiddenObjects);
                if (tsdfWasHidden && SpectatorTsdfManager.Instance != null)
                {
                    SpectatorTsdfManager.Instance.SetTemporarilyHidden(false);
                }
            }
        }

        private void HideSceneOverlayVisuals(List<GameObject> hidden)
        {
            if (SpectatorRoomManager.Instance != null)
            {
                foreach (var player in SpectatorRoomManager.Instance.GetAllPlayers())
                {
                    if (player != null && player.gameObject.activeSelf)
                    {
                        player.gameObject.SetActive(false);
                        hidden.Add(player.gameObject);
                    }
                }
            }

            foreach (var drone in FindObjectsByType<SupervisorDroneVisual>())
            {
                if (drone != null && drone.gameObject.activeSelf)
                {
                    drone.gameObject.SetActive(false);
                    hidden.Add(drone.gameObject);
                }
            }
        }

        private static void RestoreSceneOverlayVisuals(List<GameObject> hidden)
        {
            for (int i = 0; i < hidden.Count; i++)
            {
                if (hidden[i] != null) hidden[i].SetActive(true);
            }
        }

        private void EnsureMockCamera()
        {
            if (_mockCamera != null) return;
            GameObject camGo = new GameObject("MockQuestRgbCamera");
            camGo.transform.SetParent(transform, false);
            _mockCamera = camGo.AddComponent<Camera>();
            _mockCamera.enabled = false;
            _mockCamera.fieldOfView = 64f;
            _mockCamera.aspect = 4f / 3f;
            _mockCamera.nearClipPlane = 0.05f;
            _mockCamera.farClipPlane = 30f;
            _mockCamera.clearFlags = CameraClearFlags.SolidColor;
            _mockCamera.backgroundColor = new Color(0.08f, 0.10f, 0.14f, 1f);
        }

        private Material CreateCheckerMaterial(string matName, Color a, Color b, int grid)
        {
            Texture2D tex = new Texture2D(64, 64, TextureFormat.RGBA32, false)
            {
                name = $"{matName}_Tex",
                filterMode = FilterMode.Point
            };
            Color[] pixels = new Color[64 * 64];
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    bool alt = ((x / grid) + (y / grid)) % 2 == 0;
                    pixels[y * 64 + x] = alt ? a : b;
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false);
            _proceduralTextures.Add(tex);

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material mat = new Material(shader) { name = matName, color = Color.white };
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            _proceduralMaterials.Add(mat);
            return mat;
        }

        private Material CreateScreenMaterial(string matName)
        {
            Texture2D tex = new Texture2D(64, 64, TextureFormat.RGBA32, false)
            {
                name = $"{matName}_Tex"
            };
            Color[] pixels = new Color[64 * 64];
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    bool bar = y > 48 || (x > 6 && x < 28 && y > 10 && y < 40);
                    pixels[y * 64 + x] = bar ? new Color(0.10f, 0.72f, 0.98f) : new Color(0.06f, 0.14f, 0.24f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false);
            _proceduralTextures.Add(tex);

            Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
            Material mat = new Material(shader) { name = matName, color = Color.white };
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            _proceduralMaterials.Add(mat);
            return mat;
        }

        private void CleanupMockAssets()
        {
            if (_clutterRoot != null) Destroy(_clutterRoot);
            if (_mockCamera != null) Destroy(_mockCamera.gameObject);
            if (_mockRt != null)
            {
                _mockRt.Release();
                Destroy(_mockRt);
            }
            if (_mockReadTex != null) Destroy(_mockReadTex);
            for (int i = 0; i < _proceduralTextures.Count; i++)
            {
                if (_proceduralTextures[i] != null) Destroy(_proceduralTextures[i]);
            }
            for (int i = 0; i < _proceduralMaterials.Count; i++)
            {
                if (_proceduralMaterials[i] != null) Destroy(_proceduralMaterials[i]);
            }
            _proceduralTextures.Clear();
            _proceduralMaterials.Clear();
        }

        private static bool WasF2Pressed()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.f2Key.wasPressedThisFrame)
            {
                return true;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                if (Input.GetKeyDown(KeyCode.F2)) return true;
            }
            catch (InvalidOperationException) { }
#endif
            return false;
        }
    }
}
