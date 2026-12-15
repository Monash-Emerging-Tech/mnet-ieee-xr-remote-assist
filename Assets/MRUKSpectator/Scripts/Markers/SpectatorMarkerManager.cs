using System;
using System.Collections.Generic;
using System.Text;
using Meta.XR;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.Markers
{
    /// <summary>
    /// Coordinates spatial marker placement on PC and synchronizes them across the LAN
    /// to all connected Meta Quest headsets.
    /// </summary>
    public class SpectatorMarkerManager : MonoBehaviour
    {
        public static SpectatorMarkerManager Instance { get; private set; }

        [Header("Marker Settings")]
        [SerializeField] private GameObject _customMarkerPrefab;
        [SerializeField] private Color _defaultMarkerColor = new Color(0.143f, 0.690f, 0.868f, 1f); // MRUK Cyan
        [SerializeField] private string _labelPrefix = "Marker";
        [SerializeField] private LayerMask _raycastLayers = ~0;

        [Header("Interaction State")]
        [SerializeField] private bool _placementModeActive = false;
        [SerializeField] private bool _measureModeActive = true;
        [SerializeField] private float _defaultMarkerScale = 1.0f;

        private readonly Dictionary<string, NetworkMarker> _markers = new();
        private readonly List<string> _markerOrder = new();
        private readonly List<MeasureLineVisual> _measureLines = new();
        private int _markerIndexCounter = 1;
        private Material _measureLineMaterial;
        private EnvironmentRaycastManager _envRaycast;
        private Transform _trackingSpace;
        private Vector2 _rightClickDownPos;
        private bool _rightClickTracked;

        private class MeasureLineVisual
        {
            public GameObject Root;
            public LineRenderer Line;
            public TextMesh Label;
            public Transform LabelTransform;
        }

        public bool IsPlacementModeActive
        {
            get => _placementModeActive;
            set
            {
                _placementModeActive = value;
                OnPlacementModeChanged?.Invoke(value);
            }
        }

        public bool IsMeasureModeActive
        {
            get => _measureModeActive;
            set
            {
                if (_measureModeActive == value) return;
                _measureModeActive = value;
                OnMeasureModeChanged?.Invoke(value);
                RefreshMeasureLinesVisibility();
            }
        }

        public Color ActiveColor { get; set; }
        public float MarkerScale
        {
            get => _defaultMarkerScale;
            set => _defaultMarkerScale = Mathf.Clamp(value, NetworkMarker.MinScale, NetworkMarker.MaxScale);
        }
        public bool IsHoveringMarker { get; private set; }
        public int MarkerCount => _markers.Count;
        public IReadOnlyCollection<NetworkMarker> Markers => _markers.Values;

        public event Action<NetworkMarker> OnMarkerSpawned;
        public event Action<string> OnMarkerDeleted;
        public event Action OnMarkersCleared;
        public event Action<bool> OnPlacementModeChanged;
        public event Action<bool> OnMeasureModeChanged;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            ActiveColor = _defaultMarkerColor;
        }

        private void Start()
        {
            // Subscribe to PC Spectator Server events (if running on PC)
            if (SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnClientConnectedEvent += HandleClientConnected;
                SpectatorServer.Instance.OnMarkerSpawnRequested += HandleRemoteSpawn;
                SpectatorServer.Instance.OnMarkerDeleteRequested += HandleRemoteDelete;
                SpectatorServer.Instance.OnMarkersClearRequested += HandleRemoteClear;
            }

            // Subscribe to Quest Sender events (if running on Quest)
            if (QuestSender.Instance != null)
            {
                QuestSender.Instance.OnMarkerSpawnReceived += HandleRemoteSpawn;
                QuestSender.Instance.OnMarkerDeleteReceived += HandleRemoteDelete;
                QuestSender.Instance.OnMarkersClearReceived += HandleRemoteClear;
            }
        }

        private void OnDestroy()
        {
            if (SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnClientConnectedEvent -= HandleClientConnected;
                SpectatorServer.Instance.OnMarkerSpawnRequested -= HandleRemoteSpawn;
                SpectatorServer.Instance.OnMarkerDeleteRequested -= HandleRemoteDelete;
                SpectatorServer.Instance.OnMarkersClearRequested -= HandleRemoteClear;
            }

            if (QuestSender.Instance != null)
            {
                QuestSender.Instance.OnMarkerSpawnReceived -= HandleRemoteSpawn;
                QuestSender.Instance.OnMarkerDeleteReceived -= HandleRemoteDelete;
                QuestSender.Instance.OnMarkersClearReceived -= HandleRemoteClear;
            }

            ClearMeasureVisuals();
            if (_measureLineMaterial != null)
            {
                Destroy(_measureLineMaterial);
            }
        }

        private void Update()
        {
            if (SpectatorServer.Instance != null)
            {
                HandlePCInput();
            }

            if (QuestSender.Instance != null)
            {
                HandleQuestInput();
            }
        }

        private void LateUpdate()
        {
            UpdateMeasureLines();
        }

        private void HandlePCInput()
        {
            IsHoveringMarker = false;
            Camera cam = Camera.main;
            if (cam == null) return;

            // Don't interact through UI elements
            bool isOverUI = false;
            try
            {
                if (EventSystem.current != null)
                {
                    isOverUI = EventSystem.current.IsPointerOverGameObject();
                }
            }
            catch (Exception)
            {
                // In case input modules are transitioning
            }
            if (isOverUI) return;

            bool placeModifier = false;
            bool leftClickDown = false;
            bool rightClickDown = false;
            bool rightClickUp = false;
            bool toggleMeasure = false;
            float scrollY = 0f;
            Vector2 mouseScreenPos = Vector2.zero;
            bool hasPointerPos = false;

#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            if (mouse != null)
            {
                leftClickDown = mouse.leftButton.wasPressedThisFrame;
                rightClickDown = mouse.rightButton.wasPressedThisFrame;
                rightClickUp = mouse.rightButton.wasReleasedThisFrame;
                scrollY = mouse.scroll.ReadValue().y;
                mouseScreenPos = mouse.position.ReadValue();
                hasPointerPos = true;
            }
            if (kb != null)
            {
                placeModifier = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                toggleMeasure = kb.mKey.wasPressedThisFrame;
            }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                if (!hasPointerPos)
                {
                    mouseScreenPos = Input.mousePosition;
                    hasPointerPos = true;
                }
                if (!placeModifier)
                {
                    placeModifier = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                }
                if (!leftClickDown)
                {
                    leftClickDown = Input.GetMouseButtonDown(0);
                }
                if (!rightClickDown)
                {
                    rightClickDown = Input.GetMouseButtonDown(1);
                }
                if (!rightClickUp)
                {
                    rightClickUp = Input.GetMouseButtonUp(1);
                }
                if (!toggleMeasure)
                {
                    toggleMeasure = Input.GetKeyDown(KeyCode.M);
                }
                if (Mathf.Abs(scrollY) <= 0.0001f)
                {
                    scrollY = Input.GetAxis("Mouse ScrollWheel");
                }
            }
            catch (InvalidOperationException)
            {
                // In case legacy input is disabled in Player Settings
            }
#endif

            if (toggleMeasure)
            {
                IsMeasureModeActive = !IsMeasureModeActive;
            }

            if (!hasPointerPos) return;

            // Do not interact with markers if whiteboard is being grabbed
            if (MRUKSpectator.Whiteboard.WhiteboardDraggable.AnyWhiteboardGrabbed) return;

            Ray ray = cam.ScreenPointToRay(mouseScreenPos);
            bool hasHit = Physics.Raycast(ray, out RaycastHit hit, 100f, _raycastLayers);
            NetworkMarker hoveredMarker = hasHit ? hit.collider.GetComponentInParent<NetworkMarker>() : null;
            IsHoveringMarker = hoveredMarker != null;

            // Scroll wheel resizes hovered marker or adjusts placement size when marker mode / Shift is active
            if (Mathf.Abs(scrollY) > 0.001f && (hoveredMarker != null || _placementModeActive || placeModifier))
            {
                float delta = Mathf.Sign(scrollY) * 0.15f;
                if (hoveredMarker != null)
                {
                    hoveredMarker.SetScale(hoveredMarker.MarkerScale + delta);
                    MarkerScale = hoveredMarker.MarkerScale;
                    BroadcastMarkerPacket(hoveredMarker.ToPacket());
                }
                else
                {
                    MarkerScale = _defaultMarkerScale + delta;
                }
            }

            // Left Click: Place Marker (if Placement Mode is on, or Shift is held)
            if ((_placementModeActive || placeModifier) && leftClickDown && hasHit)
            {
                // Check if clicked an existing marker or whiteboard to avoid accidental placement
                if (hoveredMarker == null &&
                    hit.collider.GetComponentInParent<MRUKSpectator.Whiteboard.SpectatorWhiteboard>() == null &&
                    hit.collider.GetComponentInParent<MRUKSpectator.Whiteboard.WhiteboardDraggable>() == null)
                {
                    SpawnMarkerAtWorldHit(hit);
                }
            }

            // Right Click (quick click, <6px drag): Delete marker if clicked directly on an existing marker
            if (rightClickDown)
            {
                _rightClickDownPos = mouseScreenPos;
                _rightClickTracked = true;
            }
            if (rightClickUp && _rightClickTracked)
            {
                _rightClickTracked = false;
                if ((mouseScreenPos - _rightClickDownPos).sqrMagnitude < 36f && hoveredMarker != null)
                {
                    DeleteMarker(hoveredMarker.MarkerId, broadcast: true);
                }
            }
        }

        private void HandleQuestInput()
        {
#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                if (!OVRInput.GetDown(OVRInput.Button.Two, OVRInput.Controller.RTouch)) return;

                if (_trackingSpace == null)
                {
                    var rig = FindAnyObjectByType<OVRCameraRig>();
                    if (rig != null && rig.trackingSpace != null)
                    {
                        _trackingSpace = rig.trackingSpace;
                    }
                    else if (Camera.main != null && Camera.main.transform.parent != null)
                    {
                        _trackingSpace = Camera.main.transform.parent;
                    }
                }

                Vector3 localPos = OVRInput.GetLocalControllerPosition(OVRInput.Controller.RTouch);
                Quaternion localRot = OVRInput.GetLocalControllerRotation(OVRInput.Controller.RTouch);
                Vector3 origin = _trackingSpace != null ? _trackingSpace.TransformPoint(localPos) : localPos;
                Vector3 dir = _trackingSpace != null
                    ? _trackingSpace.TransformDirection(localRot * Vector3.forward)
                    : (localRot * Vector3.forward);
                Ray ray = new Ray(origin, dir);

                if (Physics.Raycast(ray, out RaycastHit hit, 25f, _raycastLayers))
                {
                    NetworkMarker existing = hit.collider.GetComponentInParent<NetworkMarker>();
                    if (existing != null)
                    {
                        DeleteMarker(existing.MarkerId, broadcast: true);
                        return;
                    }
                }

                if (_envRaycast == null)
                {
                    _envRaycast = FindAnyObjectByType<EnvironmentRaycastManager>();
                }

                if (_envRaycast != null && EnvironmentRaycastManager.IsSupported &&
                    _envRaycast.Raycast(ray, out EnvironmentRaycastHit envHit, 12f) &&
                    envHit.status == EnvironmentRaycastHitStatus.Hit)
                {
                    SpawnMarkerAtWorldPointAndNormal(envHit.point, envHit.normal);
                    return;
                }

                if (Physics.Raycast(ray, out RaycastHit physHit, 25f, _raycastLayers))
                {
                    if (physHit.collider.GetComponentInParent<MRUKSpectator.Whiteboard.SpectatorWhiteboard>() == null &&
                        physHit.collider.GetComponentInParent<MRUKSpectator.Whiteboard.WhiteboardDraggable>() == null)
                    {
                        SpawnMarkerAtWorldPointAndNormal(physHit.point, physHit.normal);
                    }
                }
            }
            catch
            {
                // Ignore when OVR runtime is unavailable (e.g., Editor without headset)
            }
#endif
        }

        public void SpawnMarkerAtWorldHit(RaycastHit hit)
        {
            SpawnMarkerAtWorldPointAndNormal(hit.point, hit.normal);
        }

        public NetworkMarker SpawnMarkerAtWorldPointAndNormal(Vector3 worldPoint, Vector3 worldNormal, string customLabel = null)
        {
            MRUKRoom room = MRUK.Instance != null ? MRUK.Instance.GetCurrentRoom() : null;
            if (room == null && MRUK.Instance != null && MRUK.Instance.Rooms.Count > 0)
            {
                room = MRUK.Instance.Rooms[0];
            }

            Vector3 safeNormal = worldNormal.sqrMagnitude > 0.0001f ? worldNormal.normalized : Vector3.up;

            // Offset 2mm along the surface normal so the puck rests flush against the face
            Vector3 spawnWorldPos = worldPoint + safeNormal * 0.002f;
            Vector3 localPos = room != null ? room.transform.InverseTransformPoint(spawnWorldPos) : spawnWorldPos;

            // Orient marker's local +Y (up) along the surface normal
            Quaternion worldRot = Quaternion.FromToRotation(Vector3.up, safeNormal);
            Quaternion localRot = room != null ? Quaternion.Inverse(room.transform.rotation) * worldRot : worldRot;

            // Strictly normalize rotation quaternion
            float sqr = localRot.x * localRot.x + localRot.y * localRot.y + localRot.z * localRot.z + localRot.w * localRot.w;
            if (sqr > 0.0001f && !float.IsNaN(sqr))
            {
                float inv = 1.0f / Mathf.Sqrt(sqr);
                localRot = new Quaternion(localRot.x * inv, localRot.y * inv, localRot.z * inv, localRot.w * inv);
            }
            else
            {
                localRot = Quaternion.identity;
            }

            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            string label = string.IsNullOrEmpty(customLabel) ? $"{_markerIndexCounter++}" : customLabel;

            MarkerPacket packet = new MarkerPacket
            {
                markerId = id,
                localPosition = localPos,
                localRotation = localRot,
                color = ActiveColor,
                label = label,
                scale = MarkerScale
            };

            // Spawn locally
            NetworkMarker spawned = SpawnMarkerFromPacket(packet);

            BroadcastMarkerPacket(packet);

            return spawned;
        }

        private void BroadcastMarkerPacket(MarkerPacket packet)
        {
            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                byte[] payload = MarkerPacket.Serialize(packet);
                SpectatorServer.Instance.BroadcastPacket(PacketType.SpawnMarker, payload);
            }
            else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
            {
                QuestSender.Instance.SendMarkerSpawn(packet);
            }
        }

        public NetworkMarker SpawnMarkerFromPacket(MarkerPacket packet)
        {
            if (_markers.TryGetValue(packet.markerId, out var existing))
            {
                existing.Initialize(packet);
                return existing;
            }

            GameObject go;
            if (_customMarkerPrefab != null)
            {
                go = Instantiate(_customMarkerPrefab);
            }
            else
            {
                go = new GameObject($"Marker_{packet.label}_{packet.markerId}");
            }

            NetworkMarker marker = go.GetComponent<NetworkMarker>();
            if (marker == null)
            {
                marker = go.AddComponent<NetworkMarker>();
            }

            marker.Initialize(packet);
            _markers[packet.markerId] = marker;
            _markerOrder.Add(packet.markerId);
            RebuildMeasureLines();

            Debug.Log($"[SpectatorMarkerManager] Spawned marker '{packet.label}' (ID: {packet.markerId}) at room-local {packet.localPosition}");
            OnMarkerSpawned?.Invoke(marker);
            return marker;
        }

        public void DeleteMarker(string markerId, bool broadcast = true)
        {
            if (_markers.TryGetValue(markerId, out var marker))
            {
                _markers.Remove(markerId);
                _markerOrder.Remove(markerId);
                if (marker != null)
                {
                    Destroy(marker.gameObject);
                }
                RebuildMeasureLines();

                Debug.Log($"[SpectatorMarkerManager] Deleted marker ID: {markerId}");
                OnMarkerDeleted?.Invoke(markerId);

                if (broadcast)
                {
                    if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
                    {
                        byte[] payload = Encoding.UTF8.GetBytes(markerId);
                        SpectatorServer.Instance.BroadcastPacket(PacketType.DeleteMarker, payload);
                    }
                    else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
                    {
                        QuestSender.Instance.SendMarkerDelete(markerId);
                    }
                }
            }
        }

        public void ClearAllMarkers(bool broadcast = true)
        {
            foreach (var marker in _markers.Values)
            {
                if (marker != null)
                {
                    Destroy(marker.gameObject);
                }
            }
            _markers.Clear();
            _markerOrder.Clear();
            _markerIndexCounter = 1;
            RebuildMeasureLines();

            Debug.Log("[SpectatorMarkerManager] Cleared all markers.");
            OnMarkersCleared?.Invoke();

            if (broadcast)
            {
                if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
                {
                    SpectatorServer.Instance.BroadcastPacket(PacketType.ClearMarkers, new byte[0]);
                }
                else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
                {
                    QuestSender.Instance.SendMarkersClear();
                }
            }
        }

        private void RebuildMeasureLines()
        {
            int pairCount = _markerOrder.Count / 2;

            while (_measureLines.Count < pairCount)
            {
                _measureLines.Add(CreateMeasureLineVisual(_measureLines.Count));
            }
            while (_measureLines.Count > pairCount)
            {
                int last = _measureLines.Count - 1;
                if (_measureLines[last].Root != null)
                {
                    Destroy(_measureLines[last].Root);
                }
                _measureLines.RemoveAt(last);
            }

            RefreshMeasureLinesVisibility();
        }

        private void RefreshMeasureLinesVisibility()
        {
            for (int i = 0; i < _measureLines.Count; i++)
            {
                if (_measureLines[i].Root != null)
                {
                    _measureLines[i].Root.SetActive(_measureModeActive);
                }
            }
        }

        private void ClearMeasureVisuals()
        {
            for (int i = 0; i < _measureLines.Count; i++)
            {
                if (_measureLines[i].Root != null)
                {
                    Destroy(_measureLines[i].Root);
                }
            }
            _measureLines.Clear();
        }

        private MeasureLineVisual CreateMeasureLineVisual(int index)
        {
            if (_measureLineMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default") ??
                                Shader.Find("Universal Render Pipeline/Unlit") ??
                                Shader.Find("Standard");
                _measureLineMaterial = new Material(shader)
                {
                    name = "MarkerMeasureLineMat",
                    color = new Color(1f, 0.78f, 0.2f, 0.95f)
                };
            }

            GameObject root = new GameObject($"MeasureLine_{index}");
            root.transform.SetParent(transform, false);

            LineRenderer line = root.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = 0.008f;
            line.endWidth = 0.008f;
            line.sharedMaterial = _measureLineMaterial;
            line.startColor = new Color(1f, 0.82f, 0.2f, 0.95f);
            line.endColor = new Color(0f, 0.9f, 1f, 0.95f);
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.numCapVertices = 2;

            GameObject labelGo = new GameObject("DistanceLabel");
            labelGo.transform.SetParent(root.transform, false);
            TextMesh tm = labelGo.AddComponent<TextMesh>();
            tm.fontSize = 28;
            tm.characterSize = 0.014f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = new Color(1f, 0.92f, 0.55f, 1f);
            tm.text = "0.00 m";

            return new MeasureLineVisual
            {
                Root = root,
                Line = line,
                Label = tm,
                LabelTransform = labelGo.transform
            };
        }

        private void UpdateMeasureLines()
        {
            if (!_measureModeActive || _measureLines.Count == 0) return;

            Camera cam = Camera.main;
            int pairCount = Mathf.Min(_measureLines.Count, _markerOrder.Count / 2);
            for (int i = 0; i < pairCount; i++)
            {
                MeasureLineVisual vis = _measureLines[i];
                if (vis.Root == null) continue;

                string idA = _markerOrder[i * 2];
                string idB = _markerOrder[i * 2 + 1];
                if (!_markers.TryGetValue(idA, out var markerA) || markerA == null ||
                    !_markers.TryGetValue(idB, out var markerB) || markerB == null)
                {
                    vis.Root.SetActive(false);
                    continue;
                }

                if (!vis.Root.activeSelf) vis.Root.SetActive(true);

                Vector3 posA = markerA.transform.position + markerA.transform.up * 0.025f;
                Vector3 posB = markerB.transform.position + markerB.transform.up * 0.025f;
                vis.Line.SetPosition(0, posA);
                vis.Line.SetPosition(1, posB);

                float dist = Vector3.Distance(posA, posB);
                Vector3 midpoint = (posA + posB) * 0.5f + Vector3.up * 0.045f;
                vis.LabelTransform.position = midpoint;
                if (cam != null)
                {
                    vis.LabelTransform.rotation = cam.transform.rotation.normalized;
                }
                vis.Label.text = $"{dist:F2} m";
            }
        }

        private void HandleRemoteSpawn(MarkerPacket packet)
        {
            SpawnMarkerFromPacket(packet);
        }

        private void HandleRemoteDelete(string markerId)
        {
            DeleteMarker(markerId, broadcast: false);
        }

        private void HandleRemoteClear()
        {
            ClearAllMarkers(broadcast: false);
        }

        private void HandleClientConnected(string clientEndpoint)
        {
            // Sync all existing markers to the newly connected headset
            if (SpectatorServer.Instance == null || !SpectatorServer.Instance.IsRunning) return;

            Debug.Log($"[SpectatorMarkerManager] Late-join sync: Sending {_markers.Count} markers to {clientEndpoint}...");
            foreach (var marker in _markers.Values)
            {
                if (marker != null)
                {
                    byte[] payload = MarkerPacket.Serialize(marker.ToPacket());
                    SpectatorServer.Instance.BroadcastPacket(PacketType.SpawnMarker, payload);
                }
            }
        }
    }
}
