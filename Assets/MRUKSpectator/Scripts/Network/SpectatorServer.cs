using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace MRUKSpectator.Network
{
    public class SpectatorServer : MonoBehaviour
    {
        public static SpectatorServer Instance { get; private set; }

        [Header("Network Settings")]
        [SerializeField] private int _tcpPort = PacketFramer.DefaultTcpPort;
        [SerializeField] private int _udpDiscoveryPort = PacketFramer.DefaultUdpDiscoveryPort;
        [SerializeField] private bool _autoBroadcastDiscovery = true;

        public event Action<string> OnRoomJsonReceived;
        public event Action<PosePacket> OnPoseReceived;
        public event Action<SpaceSharingDataPacket> OnSpaceSharingDataReceived;
        public event Action<string> OnClientConnectedEvent;
        public event Action<string> OnClientDisconnectedEvent;
        public event Action<MarkerPacket> OnMarkerSpawnRequested;
        public event Action<string> OnMarkerDeleteRequested;
        public event Action OnMarkersClearRequested;
        public event Action<WhiteboardLinePacket> OnWhiteboardLineReceived;
        public event Action OnWhiteboardClearReceived;
        public event Action<WhiteboardPosePacket> OnWhiteboardPoseReceived;
        public event Action<bool> OnWhiteboardVisibilityReceived;
        public event Action<HandPosePacket> OnHandPoseReceived;
        public event Action<CameraFramePacket> OnCameraFrameReceived;
        public event Action<CameraRigPosePacket> OnCameraRigPoseReceived;
        public event Action<ArrowAnnotationPacket> OnArrowSpawnReceived;
        public event Action<StrokeAnnotationPacket> OnStrokeSpawnReceived;
        public event Action OnAnnotationsClearReceived;
        public event Action OnAnnotationUndoReceived;
        public event Action<ModelSpawnPacket> OnModelSpawnReceived;
        public event Action<ModelPosePacket> OnModelPoseReceived;
        public event Action<string> OnModelDeleteReceived;
        public event Action OnModelsClearReceived;

        public bool IsRunning { get; private set; }
        public int ConnectedClientCount => _clientThreads.Count;
        public string ServerIpAddress { get; private set; } = "127.0.0.1";

        private TcpListener _tcpListener;
        private Thread _listenerThread;
        private Thread _beaconThread;
        private volatile bool _shouldStop;

        private string _hostEndpoint;
        private int _guestCounter = 1;
        private SpaceSharingDataPacket? _cachedSpaceSharingPacket;
        private string _cachedRoomJson;
        private bool _cachedWhiteboardVisible = true;

        private readonly object _writeLock = new();
        private readonly ConcurrentDictionary<string, TcpClient> _clients = new();
        private readonly ConcurrentDictionary<string, Thread> _clientThreads = new();
        private readonly ConcurrentDictionary<string, string> _clientPlayerIds = new();
        private readonly ConcurrentQueue<string> _roomJsonQueue = new();
        private readonly ConcurrentQueue<PosePacket> _poseQueue = new();
        private readonly ConcurrentQueue<SpaceSharingDataPacket> _spaceSharingQueue = new();
        private readonly ConcurrentQueue<string> _connectedEvents = new();
        private readonly ConcurrentQueue<string> _disconnectedEvents = new();
        private readonly ConcurrentQueue<MarkerPacket> _spawnMarkerQueue = new();
        private readonly ConcurrentQueue<string> _deleteMarkerQueue = new();
        private readonly ConcurrentQueue<bool> _clearMarkersQueue = new();
        private readonly ConcurrentQueue<WhiteboardLinePacket> _whiteboardLineQueue = new();
        private readonly ConcurrentQueue<bool> _whiteboardClearQueue = new();
        private readonly ConcurrentQueue<WhiteboardPosePacket> _whiteboardPoseQueue = new();
        private readonly ConcurrentQueue<bool> _whiteboardVisibilityQueue = new();
        private readonly ConcurrentQueue<HandPosePacket> _handPoseQueue = new();
        private readonly ConcurrentQueue<CameraFramePacket> _cameraFrameQueue = new();
        private readonly ConcurrentQueue<CameraRigPosePacket> _cameraRigPoseQueue = new();
        private readonly ConcurrentQueue<ArrowAnnotationPacket> _spawnArrowQueue = new();
        private readonly ConcurrentQueue<StrokeAnnotationPacket> _spawnStrokeQueue = new();
        private readonly ConcurrentQueue<bool> _clearAnnotationsQueue = new();
        private readonly ConcurrentQueue<bool> _undoAnnotationQueue = new();
        private readonly ConcurrentQueue<ModelSpawnPacket> _spawnModelQueue = new();
        private readonly ConcurrentQueue<ModelPosePacket> _moveModelQueue = new();
        private readonly ConcurrentQueue<string> _deleteModelQueue = new();
        private readonly ConcurrentQueue<bool> _clearModelsQueue = new();
        private readonly ConcurrentDictionary<string, byte[]> _cachedModels = new();
        private readonly List<(PacketType Type, byte[] Payload)> _cachedAnnotations = new();
        private readonly object _annotationCacheLock = new();
        private readonly Dictionary<string, CameraFramePacket> _latestCameraFrames = new();

        private static readonly Color32[] PlayerColorPalette = new Color32[]
        {
            new Color32(0, 229, 255, 255),   // Cyan (Player 1 - Host)
            new Color32(255, 145, 0, 255),   // Orange (Player 2 - Guest 1)
            new Color32(213, 0, 249, 255),   // Magenta (Player 3 - Guest 2)
            new Color32(0, 230, 118, 255),   // Spring Green (Player 4 - Guest 3)
            new Color32(255, 214, 0, 255),   // Amber (Player 5)
            new Color32(255, 64, 129, 255)   // Pink (Player 6)
        };

        private static Color32 GetPlayerColor(int playerNumber)
        {
            int index = Mathf.Max(0, playerNumber - 1) % PlayerColorPalette.Length;
            return PlayerColorPalette[index];
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            ServerIpAddress = GetLocalIPAddress();
        }

        private void Start()
        {
            StartServer();
        }

        public void StartServer()
        {
            if (IsRunning) return;

            _shouldStop = false;
            try
            {
                _tcpListener = new TcpListener(IPAddress.Any, _tcpPort);
                _tcpListener.Start();
                IsRunning = true;

                _listenerThread = new Thread(ListenForClients) { IsBackground = true };
                _listenerThread.Start();

                if (_autoBroadcastDiscovery)
                {
                    _beaconThread = new Thread(BroadcastBeacon) { IsBackground = true };
                    _beaconThread.Start();
                }

                Debug.Log($"[SpectatorServer] Server started on IP {ServerIpAddress}:{_tcpPort}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SpectatorServer] Failed to start server: {ex.Message}");
            }
        }

        public void StopServer()
        {
            _shouldStop = true;
            IsRunning = false;

            try { _tcpListener?.Stop(); } catch { }

            foreach (var client in _clients.Values)
            {
                try { client.Close(); } catch { }
            }
            _clients.Clear();
            _clientThreads.Clear();
            _clientPlayerIds.Clear();
            _hostEndpoint = null;

            Debug.Log("[SpectatorServer] Server stopped.");
        }

        private void Update()
        {
            while (_connectedEvents.TryDequeue(out var clientInfo))
            {
                OnClientConnectedEvent?.Invoke(clientInfo);
            }

            while (_disconnectedEvents.TryDequeue(out var clientInfo))
            {
                OnClientDisconnectedEvent?.Invoke(clientInfo);
            }

            while (_roomJsonQueue.TryDequeue(out var roomJson))
            {
                OnRoomJsonReceived?.Invoke(roomJson);
            }

            while (_poseQueue.TryDequeue(out var pose))
            {
                OnPoseReceived?.Invoke(pose);
            }

            while (_spaceSharingQueue.TryDequeue(out var shareData))
            {
                OnSpaceSharingDataReceived?.Invoke(shareData);
            }

            while (_spawnMarkerQueue.TryDequeue(out var marker))
            {
                OnMarkerSpawnRequested?.Invoke(marker);
            }

            while (_deleteMarkerQueue.TryDequeue(out var markerId))
            {
                OnMarkerDeleteRequested?.Invoke(markerId);
            }

            while (_clearMarkersQueue.TryDequeue(out _))
            {
                OnMarkersClearRequested?.Invoke();
            }

            while (_whiteboardLineQueue.TryDequeue(out var line))
            {
                OnWhiteboardLineReceived?.Invoke(line);
            }

            while (_whiteboardClearQueue.TryDequeue(out _))
            {
                OnWhiteboardClearReceived?.Invoke();
            }

            while (_whiteboardPoseQueue.TryDequeue(out var pose))
            {
                OnWhiteboardPoseReceived?.Invoke(pose);
            }

            while (_whiteboardVisibilityQueue.TryDequeue(out var wbVisible))
            {
                OnWhiteboardVisibilityReceived?.Invoke(wbVisible);
            }

            while (_handPoseQueue.TryDequeue(out var handPose))
            {
                OnHandPoseReceived?.Invoke(handPose);
            }

            while (_spawnArrowQueue.TryDequeue(out var arrow))
            {
                OnArrowSpawnReceived?.Invoke(arrow);
            }

            while (_spawnStrokeQueue.TryDequeue(out var stroke))
            {
                OnStrokeSpawnReceived?.Invoke(stroke);
            }

            while (_clearAnnotationsQueue.TryDequeue(out _))
            {
                OnAnnotationsClearReceived?.Invoke();
            }

            while (_undoAnnotationQueue.TryDequeue(out _))
            {
                OnAnnotationUndoReceived?.Invoke();
            }

            while (_spawnModelQueue.TryDequeue(out var modelSpawn))
            {
                OnModelSpawnReceived?.Invoke(modelSpawn);
            }

            while (_moveModelQueue.TryDequeue(out var modelPose))
            {
                OnModelPoseReceived?.Invoke(modelPose);
            }

            while (_deleteModelQueue.TryDequeue(out var delModelId))
            {
                OnModelDeleteReceived?.Invoke(delModelId);
            }

            while (_clearModelsQueue.TryDequeue(out _))
            {
                OnModelsClearReceived?.Invoke();
            }

            bool hasRigPose = false;
            CameraRigPosePacket latestRigPose = default;
            while (_cameraRigPoseQueue.TryDequeue(out var rigPose))
            {
                latestRigPose = rigPose;
                hasRigPose = true;
            }
            if (hasRigPose)
            {
                OnCameraRigPoseReceived?.Invoke(latestRigPose);
            }

            _latestCameraFrames.Clear();
            while (_cameraFrameQueue.TryDequeue(out var frame))
            {
                string key = string.IsNullOrEmpty(frame.playerId) ? "Player_1" : frame.playerId;
                _latestCameraFrames[key] = frame;
            }
            if (_latestCameraFrames.Count > 0)
            {
                foreach (var frame in _latestCameraFrames.Values)
                {
                    OnCameraFrameReceived?.Invoke(frame);
                }
            }
        }

        private void ListenForClients()
        {
            while (!_shouldStop)
            {
                try
                {
                    TcpClient client = _tcpListener.AcceptTcpClient();
                    string endpoint = client.Client.RemoteEndPoint?.ToString() ?? "Unknown";

                    _clients[endpoint] = client;
                    _connectedEvents.Enqueue(endpoint);

                    Thread clientThread = new Thread(() => HandleClient(endpoint, client)) { IsBackground = true };
                    _clientThreads[endpoint] = clientThread;
                    clientThread.Start();
                }
                catch (SocketException)
                {
                    if (_shouldStop) break;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[SpectatorServer] Client accept error: {ex.Message}");
                }
            }
        }

        private void HandleClient(string endpoint, TcpClient client)
        {
            Debug.Log($"[SpectatorServer] Client connected from {endpoint}");
            using (NetworkStream stream = client.GetStream())
            {
                // Send immediate ACK
                byte[] ack = PacketFramer.WrapPacket(PacketType.ConnectionAck, Encoding.UTF8.GetBytes("Welcome"));
                lock (_writeLock)
                {
                    stream.Write(ack, 0, ack.Length);
                }

                // Assign role and unique player ID
                string assignedPlayerId;
                byte assignedRole;
                Color32 assignedColor;

                if (string.IsNullOrEmpty(_hostEndpoint) || _hostEndpoint == endpoint)
                {
                    _hostEndpoint = endpoint;
                    assignedPlayerId = "Player_1";
                    assignedRole = 0; // Host
                    assignedColor = GetPlayerColor(1);
                    Debug.Log($"[SpectatorServer] Client {endpoint} assigned as HOST ({assignedPlayerId})");
                }
                else
                {
                    _guestCounter++;
                    assignedPlayerId = $"Player_{_guestCounter}";
                    assignedRole = 1; // Guest
                    assignedColor = GetPlayerColor(_guestCounter);
                    Debug.Log($"[SpectatorServer] Client {endpoint} assigned as GUEST ({assignedPlayerId})");
                }

                _clientPlayerIds[endpoint] = assignedPlayerId;

                // Send AssignPlayer packet
                AssignPlayerPacket assignPacket = new AssignPlayerPacket
                {
                    playerId = assignedPlayerId,
                    playerColor = assignedColor,
                    role = assignedRole
                };
                byte[] assignFramed = PacketFramer.WrapPacket(PacketType.AssignPlayer, AssignPlayerPacket.Serialize(assignPacket));
                lock (_writeLock)
                {
                    stream.Write(assignFramed, 0, assignFramed.Length);

                    // If this is a Guest and we already have cached SpaceSharingData, send it immediately
                    if (assignedRole == 1 && _cachedSpaceSharingPacket.HasValue)
                    {
                        byte[] shareFramed = PacketFramer.WrapPacket(PacketType.SpaceSharingData, SpaceSharingDataPacket.Serialize(_cachedSpaceSharingPacket.Value));
                        stream.Write(shareFramed, 0, shareFramed.Length);
                        Debug.Log($"[SpectatorServer] Forwarded cached SpaceSharingData to guest {endpoint}");
                    }

                    // If cached room JSON is available, send to guest as fallback
                    if (assignedRole == 1 && !string.IsNullOrEmpty(_cachedRoomJson))
                    {
                        byte[] roomFramed = PacketFramer.WrapPacket(PacketType.RoomData, Encoding.UTF8.GetBytes(_cachedRoomJson));
                        stream.Write(roomFramed, 0, roomFramed.Length);
                    }

                    // Sync current whiteboard visibility to newly connected headset
                    if (!_cachedWhiteboardVisible)
                    {
                        byte[] wbVisFramed = PacketFramer.WrapPacket(PacketType.WhiteboardVisibility, new byte[] { 0 });
                        stream.Write(wbVisFramed, 0, wbVisFramed.Length);
                    }

                    // Send any uploaded 3D models to newly connected headset
                    foreach (var kv in _cachedModels)
                    {
                        byte[] modelFramed = PacketFramer.WrapPacket(PacketType.SpawnModel, kv.Value);
                        stream.Write(modelFramed, 0, modelFramed.Length);
                    }

                    // Send any existing 3D arrows and strokes to newly connected headset
                    List<(PacketType Type, byte[] Payload)> annotSnapshot;
                    lock (_annotationCacheLock)
                    {
                        annotSnapshot = new List<(PacketType, byte[])>(_cachedAnnotations);
                    }
                    for (int i = 0; i < annotSnapshot.Count; i++)
                    {
                        byte[] annotFramed = PacketFramer.WrapPacket(annotSnapshot[i].Type, annotSnapshot[i].Payload);
                        stream.Write(annotFramed, 0, annotFramed.Length);
                    }
                }

                while (!_shouldStop && client.Connected)
                {
                    try
                    {
                        if (PacketFramer.TryReadPacket(stream, out PacketType type, out byte[] payload))
                        {
                            switch (type)
                            {
                                case PacketType.SpaceSharingData:
                                    SpaceSharingDataPacket shareData = SpaceSharingDataPacket.Deserialize(payload);
                                    _cachedSpaceSharingPacket = shareData;
                                    _spaceSharingQueue.Enqueue(shareData);
                                    Debug.Log($"[SpectatorServer] Received SpaceSharingData (Group UUID: {shareData.groupUuid}). Forwarding to guests...");
                                    BroadcastPacketExcept(endpoint, PacketType.SpaceSharingData, payload);
                                    break;

                                case PacketType.RoomData:
                                    string json = Encoding.UTF8.GetString(payload);
                                    if (_hostEndpoint == endpoint || string.IsNullOrEmpty(_cachedRoomJson))
                                    {
                                        _cachedRoomJson = json;
                                        _roomJsonQueue.Enqueue(json);
                                        BroadcastPacketExcept(endpoint, PacketType.RoomData, payload);
                                    }
                                    break;

                                case PacketType.PoseData:
                                    PosePacket pose = PosePacket.Deserialize(payload);
                                    // Ensure pose is tagged with the assigned player ID
                                    if (string.IsNullOrEmpty(pose.playerId) || pose.playerId == "Player_1")
                                    {
                                        if (_clientPlayerIds.TryGetValue(endpoint, out var actualId))
                                        {
                                            pose.playerId = actualId;
                                        }
                                    }
                                    _poseQueue.Enqueue(pose);
                                    break;

                                case PacketType.SpawnMarker:
                                    MarkerPacket marker = MarkerPacket.Deserialize(payload);
                                    _spawnMarkerQueue.Enqueue(marker);
                                    BroadcastPacketExcept(endpoint, PacketType.SpawnMarker, payload);
                                    break;

                                case PacketType.DeleteMarker:
                                    string delId = Encoding.UTF8.GetString(payload);
                                    _deleteMarkerQueue.Enqueue(delId);
                                    BroadcastPacketExcept(endpoint, PacketType.DeleteMarker, payload);
                                    break;

                                case PacketType.ClearMarkers:
                                    _clearMarkersQueue.Enqueue(true);
                                    BroadcastPacketExcept(endpoint, PacketType.ClearMarkers, payload);
                                    break;

                                case PacketType.HandPoseData:
                                    HandPosePacket handPose = HandPosePacket.Deserialize(payload);
                                    if (string.IsNullOrEmpty(handPose.playerId) || handPose.playerId == "Player_1")
                                    {
                                        if (_clientPlayerIds.TryGetValue(endpoint, out var actualId))
                                        {
                                            handPose.playerId = actualId;
                                        }
                                    }
                                    _handPoseQueue.Enqueue(handPose);
                                    break;

                                case PacketType.CameraFrame:
                                    CameraFramePacket camFrame = CameraFramePacket.Deserialize(payload);
                                    if (string.IsNullOrEmpty(camFrame.playerId) || camFrame.playerId == "Player_1")
                                    {
                                        if (_clientPlayerIds.TryGetValue(endpoint, out var actualId))
                                        {
                                            camFrame.playerId = actualId;
                                        }
                                    }
                                    _cameraFrameQueue.Enqueue(camFrame);
                                    break;

                                case PacketType.CameraRigPose:
                                    CameraRigPosePacket rigPose = CameraRigPosePacket.Deserialize(payload);
                                    _cameraRigPoseQueue.Enqueue(rigPose);
                                    break;

                                case PacketType.SpawnArrow:
                                    ArrowAnnotationPacket arrow = ArrowAnnotationPacket.Deserialize(payload);
                                    CacheAnnotation(PacketType.SpawnArrow, payload);
                                    _spawnArrowQueue.Enqueue(arrow);
                                    BroadcastPacketExcept(endpoint, PacketType.SpawnArrow, payload);
                                    break;

                                case PacketType.SpawnStroke:
                                    StrokeAnnotationPacket stroke = StrokeAnnotationPacket.Deserialize(payload);
                                    CacheAnnotation(PacketType.SpawnStroke, payload);
                                    _spawnStrokeQueue.Enqueue(stroke);
                                    BroadcastPacketExcept(endpoint, PacketType.SpawnStroke, payload);
                                    break;

                                case PacketType.ClearAnnotations:
                                    ClearAnnotationCache();
                                    _clearAnnotationsQueue.Enqueue(true);
                                    BroadcastPacketExcept(endpoint, PacketType.ClearAnnotations, payload);
                                    break;

                                case PacketType.UndoAnnotation:
                                    UndoAnnotationCache();
                                    _undoAnnotationQueue.Enqueue(true);
                                    BroadcastPacketExcept(endpoint, PacketType.UndoAnnotation, payload);
                                    break;

                                case PacketType.SpawnModel:
                                    ModelSpawnPacket spawnModel = ModelSpawnPacket.Deserialize(payload);
                                    _cachedModels[spawnModel.modelId] = payload;
                                    _spawnModelQueue.Enqueue(spawnModel);
                                    BroadcastPacketExcept(endpoint, PacketType.SpawnModel, payload);
                                    break;

                                case PacketType.MoveModel:
                                    ModelPosePacket moveModel = ModelPosePacket.Deserialize(payload);
                                    UpdateCachedModelPose(moveModel);
                                    _moveModelQueue.Enqueue(moveModel);
                                    BroadcastPacketExcept(endpoint, PacketType.MoveModel, payload);
                                    break;

                                case PacketType.DeleteModel:
                                    string delModelId = Encoding.UTF8.GetString(payload ?? Array.Empty<byte>());
                                    _cachedModels.TryRemove(delModelId, out _);
                                    _deleteModelQueue.Enqueue(delModelId);
                                    BroadcastPacketExcept(endpoint, PacketType.DeleteModel, payload);
                                    break;

                                case PacketType.ClearModels:
                                    _cachedModels.Clear();
                                    _clearModelsQueue.Enqueue(true);
                                    BroadcastPacketExcept(endpoint, PacketType.ClearModels, payload);
                                    break;

                                case PacketType.WhiteboardDrawLine:
                                    WhiteboardLinePacket wbLine = WhiteboardLinePacket.Deserialize(payload);
                                    _whiteboardLineQueue.Enqueue(wbLine);
                                    BroadcastPacketExcept(endpoint, PacketType.WhiteboardDrawLine, payload);
                                    break;

                                case PacketType.WhiteboardClear:
                                    _whiteboardClearQueue.Enqueue(true);
                                    BroadcastPacketExcept(endpoint, PacketType.WhiteboardClear, payload);
                                    break;

                                case PacketType.WhiteboardPose:
                                    WhiteboardPosePacket wbPose = WhiteboardPosePacket.Deserialize(payload);
                                    _whiteboardPoseQueue.Enqueue(wbPose);
                                    BroadcastPacketExcept(endpoint, PacketType.WhiteboardPose, payload);
                                    break;

                                case PacketType.WhiteboardVisibility:
                                    bool wbVis = payload != null && payload.Length > 0 && payload[0] != 0;
                                    _cachedWhiteboardVisible = wbVis;
                                    _whiteboardVisibilityQueue.Enqueue(wbVis);
                                    BroadcastPacketExcept(endpoint, PacketType.WhiteboardVisibility, payload);
                                    break;

                                case PacketType.Ping:
                                    // Keepalive
                                    break;
                            }
                        }
                        else
                        {
                            break;
                        }
                    }
                    catch (Exception)
                    {
                        break;
                    }
                }
            }

            _clients.TryRemove(endpoint, out _);
            _clientThreads.TryRemove(endpoint, out _);
            _clientPlayerIds.TryRemove(endpoint, out _);
            if (_hostEndpoint == endpoint)
            {
                _hostEndpoint = null;
            }
            _disconnectedEvents.Enqueue(endpoint);
            Debug.Log($"[SpectatorServer] Client disconnected: {endpoint}");
        }

        public void SendPacketToClient(TcpClient client, PacketType type, byte[] payload)
        {
            if (client == null || !client.Connected) return;
            try
            {
                byte[] framed = PacketFramer.WrapPacket(type, payload);
                var stream = client.GetStream();
                lock (_writeLock)
                {
                    stream.Write(framed, 0, framed.Length);
                }
            }
            catch { }
        }

        public void BroadcastPacket(PacketType type, byte[] payload)
        {
            byte[] framed = PacketFramer.WrapPacket(type, payload);
            lock (_writeLock)
            {
                foreach (var client in _clients.Values)
                {
                    try
                    {
                        if (client != null && client.Connected)
                        {
                            var stream = client.GetStream();
                            stream.Write(framed, 0, framed.Length);
                        }
                    }
                    catch { }
                }
            }
        }

        public void BroadcastPacketExcept(string exceptEndpoint, PacketType type, byte[] payload)
        {
            byte[] framed = PacketFramer.WrapPacket(type, payload);
            lock (_writeLock)
            {
                foreach (var kvp in _clients)
                {
                    if (kvp.Key == exceptEndpoint) continue;
                    try
                    {
                        if (kvp.Value != null && kvp.Value.Connected)
                        {
                            var stream = kvp.Value.GetStream();
                            stream.Write(framed, 0, framed.Length);
                        }
                    }
                    catch { }
                }
            }
        }

        public void SendWhiteboardLine(WhiteboardLinePacket line)
        {
            BroadcastPacket(PacketType.WhiteboardDrawLine, WhiteboardLinePacket.Serialize(line));
        }

        public void SendWhiteboardClear()
        {
            BroadcastPacket(PacketType.WhiteboardClear, Array.Empty<byte>());
        }

        public void SendWhiteboardPose(WhiteboardPosePacket pose)
        {
            BroadcastPacket(PacketType.WhiteboardPose, WhiteboardPosePacket.Serialize(pose));
        }

        public void SendWhiteboardVisibility(bool visible)
        {
            _cachedWhiteboardVisible = visible;
            BroadcastPacket(PacketType.WhiteboardVisibility, new byte[] { visible ? (byte)1 : (byte)0 });
        }

        public void SendSupervisorState(SupervisorStatePacket state)
        {
            BroadcastPacket(PacketType.SupervisorState, SupervisorStatePacket.Serialize(state));
        }

        public void SendArrowSpawn(ArrowAnnotationPacket packet)
        {
            byte[] payload = ArrowAnnotationPacket.Serialize(packet);
            CacheAnnotation(PacketType.SpawnArrow, payload);
            BroadcastPacket(PacketType.SpawnArrow, payload);
        }

        public void SendStrokeSpawn(StrokeAnnotationPacket packet)
        {
            byte[] payload = StrokeAnnotationPacket.Serialize(packet);
            CacheAnnotation(PacketType.SpawnStroke, payload);
            BroadcastPacket(PacketType.SpawnStroke, payload);
        }

        public void SendAnnotationsClear()
        {
            ClearAnnotationCache();
            BroadcastPacket(PacketType.ClearAnnotations, Array.Empty<byte>());
        }

        public void SendAnnotationUndo()
        {
            UndoAnnotationCache();
            BroadcastPacket(PacketType.UndoAnnotation, Array.Empty<byte>());
        }

        private void CacheAnnotation(PacketType type, byte[] payload)
        {
            if (payload == null) return;
            lock (_annotationCacheLock)
            {
                _cachedAnnotations.Add((type, payload));
            }
        }

        private void ClearAnnotationCache()
        {
            lock (_annotationCacheLock)
            {
                _cachedAnnotations.Clear();
            }
        }

        private void UndoAnnotationCache()
        {
            lock (_annotationCacheLock)
            {
                if (_cachedAnnotations.Count > 0)
                {
                    _cachedAnnotations.RemoveAt(_cachedAnnotations.Count - 1);
                }
            }
        }

        public void SendModelSpawn(ModelSpawnPacket packet)
        {
            byte[] payload = ModelSpawnPacket.Serialize(packet);
            if (!string.IsNullOrEmpty(packet.modelId))
            {
                _cachedModels[packet.modelId] = payload;
            }
            BroadcastPacket(PacketType.SpawnModel, payload);
        }

        public void SendModelPose(ModelPosePacket packet)
        {
            UpdateCachedModelPose(packet);
            BroadcastPacket(PacketType.MoveModel, ModelPosePacket.Serialize(packet));
        }

        public void SendModelDelete(string modelId)
        {
            if (!string.IsNullOrEmpty(modelId))
            {
                _cachedModels.TryRemove(modelId, out _);
            }
            BroadcastPacket(PacketType.DeleteModel, Encoding.UTF8.GetBytes(modelId ?? string.Empty));
        }

        public void SendModelsClear()
        {
            _cachedModels.Clear();
            BroadcastPacket(PacketType.ClearModels, Array.Empty<byte>());
        }

        private void UpdateCachedModelPose(ModelPosePacket pose)
        {
            if (string.IsNullOrEmpty(pose.modelId)) return;
            if (_cachedModels.TryGetValue(pose.modelId, out byte[] existing))
            {
                try
                {
                    ModelSpawnPacket pkt = ModelSpawnPacket.Deserialize(existing);
                    pkt.localPosition = pose.localPosition;
                    pkt.localRotation = pose.localRotation;
                    pkt.scale = pose.scale;
                    _cachedModels[pose.modelId] = ModelSpawnPacket.Serialize(pkt);
                }
                catch { }
            }
        }

        public List<string> GetConnectedClientIps()
        {
            var ips = new List<string>();
            foreach (var endpoint in _clients.Keys)
            {
                if (endpoint.StartsWith("127.0.0.1:", StringComparison.Ordinal) ||
                    endpoint.StartsWith("[::1]:", StringComparison.Ordinal))
                {
                    continue;
                }
                string ip = endpoint;
                if (ip.StartsWith("[", StringComparison.Ordinal))
                {
                    int close = ip.IndexOf(']');
                    if (close > 1) ip = ip.Substring(1, close - 1);
                }
                else
                {
                    int colon = ip.LastIndexOf(':');
                    if (colon > 0) ip = ip.Substring(0, colon);
                }
                if (!string.IsNullOrEmpty(ip) && !ips.Contains(ip))
                {
                    ips.Add(ip);
                }
            }
            return ips;
        }

        public bool HasExternalClientConnected()
        {
            foreach (var endpoint in _clients.Keys)
            {
                if (!endpoint.StartsWith("127.0.0.1:", StringComparison.Ordinal) &&
                    !endpoint.StartsWith("[::1]:", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private void BroadcastBeacon()
        {
            using (UdpClient udp = new UdpClient())
            {
                udp.EnableBroadcast = true;
                IPEndPoint broadcastEndpoint = new IPEndPoint(IPAddress.Broadcast, _udpDiscoveryPort);
                byte[] messageBytes = Encoding.UTF8.GetBytes($"{PacketFramer.DiscoveryBeaconMessage}|{_tcpPort}");

                while (!_shouldStop)
                {
                    try
                    {
                        // 1. General broadcast (255.255.255.255)
                        udp.Send(messageBytes, messageBytes.Length, broadcastEndpoint);

                        // 2. Subnet-directed broadcast on every active adapter (e.g. Wi-Fi)
                        foreach (var iface in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                        {
                            if (iface.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                            if (iface.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;

                            foreach (var uni in iface.GetIPProperties().UnicastAddresses)
                            {
                                if (uni.Address.AddressFamily == AddressFamily.InterNetwork && uni.IPv4Mask != null)
                                {
                                    byte[] ipBytes = uni.Address.GetAddressBytes();
                                    byte[] maskBytes = uni.IPv4Mask.GetAddressBytes();
                                    if (ipBytes.Length == 4 && maskBytes.Length == 4)
                                    {
                                        byte[] bcastBytes = new byte[4];
                                        for (int i = 0; i < 4; i++)
                                        {
                                            bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                                        }
                                        IPEndPoint ifaceBcast = new IPEndPoint(new IPAddress(bcastBytes), _udpDiscoveryPort);
                                        udp.Send(messageBytes, messageBytes.Length, ifaceBcast);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception) { }

                    Thread.Sleep(1500);
                }
            }
        }

        private void OnDestroy()
        {
            StopServer();
        }

        public static string GetLocalIPAddress()
        {
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                    {
                        string str = ip.ToString();
                        if (!str.StartsWith("169.254.")) // Ignore APIPA / unconfigured interfaces
                        {
                            return str;
                        }
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }
    }
}
