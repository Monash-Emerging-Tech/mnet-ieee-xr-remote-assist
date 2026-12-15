using System;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.CameraController;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using MRUKSpectator.UI;
using MRUKSpectator.Visualization;
using MRUKSpectator.Whiteboard;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.Markers
{
    public enum AnnotationToolMode
    {
        None = 0,
        Arrow = 1,
        DrawLine = 2
    }

    /// <summary>
    /// Synchronized assistive 3D arrows and 3D lines between PC Supervisor and Meta Quest.
    /// All geometry is stored and rendered in MRUK room-local space.
    /// </summary>
    public class SpectatorAnnotationManager : MonoBehaviour
    {
        public static SpectatorAnnotationManager Instance { get; private set; }

        [Header("Appearance")]
        [SerializeField] private Color _defaultColor = new Color(1.0f, 0.58f, 0.08f, 1.0f);
        [SerializeField] private float _arrowShaftRadius = 0.011f;
        [SerializeField] private float _arrowHeadRadius = 0.030f;
        [SerializeField] private float _arrowHeadLength = 0.085f;
        [SerializeField] private float _strokeWidth = 0.014f;
        [SerializeField] private float _strokeSampleSpacing = 0.025f;

        public AnnotationToolMode ActiveTool { get; private set; } = AnnotationToolMode.None;
        public bool IsToolActive => ActiveTool != AnnotationToolMode.None;
        public bool QuestDrawEnabled { get; set; }
        public Color ActiveColor { get; set; }
        public int AnnotationCount => _history.Count;

        public event Action OnAnnotationsChanged;

        private class AnnotationVisual
        {
            public string Id;
            public GameObject Root;
            public Material Material;
            public Mesh ProceduralMesh;
        }

        private readonly Dictionary<string, AnnotationVisual> _visuals = new();
        private readonly List<string> _history = new();
        private Transform _annotationsRoot;
        private Mesh _sharedConeMesh;
        private Mesh _sharedCylinderMesh;

        private bool _subscribedPc;
        private bool _subscribedQuest;

        // PC drag preview state
        private bool _isPcDragging;
        private Vector3 _pcArrowStartLocal;
        private GameObject _pcPreviewGo;
        private Material _pcPreviewMat;
        private LineRenderer _pcPreviewLine;
        private readonly List<Vector3> _pcStrokePointsLocal = new(128);

        // Quest freehand stroke state
        private bool _isQuestDrawing;
        private Transform _trackingSpace;
        private LineRenderer _questPreviewLine;
        private Material _questPreviewMat;
        private readonly List<Vector3> _questStrokePointsLocal = new(128);

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            ActiveColor = _defaultColor;

            GameObject root = new GameObject("AssistAnnotationsRoot");
            _annotationsRoot = root.transform;

            _sharedConeMesh = CreateConeMesh(14);
            _sharedCylinderMesh = CreateCylinderMesh(12);
        }

        private void Start()
        {
            TrySubscribe();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;

            if (_subscribedPc && SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnArrowSpawnReceived -= HandleArrowReceived;
                SpectatorServer.Instance.OnStrokeSpawnReceived -= HandleStrokeReceived;
                SpectatorServer.Instance.OnAnnotationsClearReceived -= HandleRemoteClear;
                SpectatorServer.Instance.OnAnnotationUndoReceived -= HandleRemoteUndo;
            }
            if (_subscribedQuest && QuestSender.Instance != null)
            {
                QuestSender.Instance.OnArrowSpawnReceived -= HandleArrowReceived;
                QuestSender.Instance.OnStrokeSpawnReceived -= HandleStrokeReceived;
                QuestSender.Instance.OnAnnotationsClearReceived -= HandleRemoteClear;
                QuestSender.Instance.OnAnnotationUndoReceived -= HandleRemoteUndo;
            }

            ClearAllAnnotations(broadcast: false);
            CancelPcPreview();
            CancelQuestPreview();

            if (_annotationsRoot != null) Destroy(_annotationsRoot.gameObject);
            if (_sharedConeMesh != null) Destroy(_sharedConeMesh);
            if (_sharedCylinderMesh != null) Destroy(_sharedCylinderMesh);
        }

        private void TrySubscribe()
        {
            if (!_subscribedPc && SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnArrowSpawnReceived += HandleArrowReceived;
                SpectatorServer.Instance.OnStrokeSpawnReceived += HandleStrokeReceived;
                SpectatorServer.Instance.OnAnnotationsClearReceived += HandleRemoteClear;
                SpectatorServer.Instance.OnAnnotationUndoReceived += HandleRemoteUndo;
                _subscribedPc = true;
            }
            if (!_subscribedQuest && QuestSender.Instance != null)
            {
                QuestSender.Instance.OnArrowSpawnReceived += HandleArrowReceived;
                QuestSender.Instance.OnStrokeSpawnReceived += HandleStrokeReceived;
                QuestSender.Instance.OnAnnotationsClearReceived += HandleRemoteClear;
                QuestSender.Instance.OnAnnotationUndoReceived += HandleRemoteUndo;
                _subscribedQuest = true;
            }
        }

        public void SetToolMode(AnnotationToolMode mode)
        {
            if (ActiveTool == mode) return;
            CancelPcPreview();
            ActiveTool = mode;

            if (mode != AnnotationToolMode.None && SpectatorMarkerManager.Instance != null)
            {
                SpectatorMarkerManager.Instance.IsPlacementModeActive = false;
            }
            OnAnnotationsChanged?.Invoke();
        }

        public void ToggleToolMode(AnnotationToolMode mode)
        {
            SetToolMode(ActiveTool == mode ? AnnotationToolMode.None : mode);
        }

        public void UndoLastAnnotation(bool broadcast = true)
        {
            if (_history.Count == 0) return;

            int lastIdx = _history.Count - 1;
            string id = _history[lastIdx];
            _history.RemoveAt(lastIdx);

            if (_visuals.TryGetValue(id, out var vis))
            {
                DestroyVisual(vis);
                _visuals.Remove(id);
            }

            if (broadcast)
            {
                if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
                {
                    SpectatorServer.Instance.SendAnnotationUndo();
                }
                else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
                {
                    QuestSender.Instance.SendAnnotationUndo();
                }
            }

            OnAnnotationsChanged?.Invoke();
        }

        public void ClearAllAnnotations(bool broadcast = true)
        {
            foreach (var vis in _visuals.Values)
            {
                DestroyVisual(vis);
            }
            _visuals.Clear();
            _history.Clear();

            if (broadcast)
            {
                if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
                {
                    SpectatorServer.Instance.SendAnnotationsClear();
                }
                else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
                {
                    QuestSender.Instance.SendAnnotationsClear();
                }
            }

            OnAnnotationsChanged?.Invoke();
        }

        private void Update()
        {
            TrySubscribe();
            SyncRootToRoom();

            if (SpectatorServer.Instance != null)
            {
                HandlePcInput();
            }

            if (QuestSender.Instance != null)
            {
                HandleQuestInput();
            }
        }

        private void SyncRootToRoom()
        {
            if (_annotationsRoot == null) return;
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            if (room != null)
            {
                _annotationsRoot.SetPositionAndRotation(room.transform.position, room.transform.rotation);
            }
        }

        private void HandlePcInput()
        {
            bool toggleArrow = false;
            bool toggleLine = false;
            bool undoPressed = false;
            bool leftDown = false;
            bool leftHeld = false;
            bool leftUp = false;
            bool rightUp = false;
            bool shiftHeld = false;
            bool altHeld = false;
            Vector2 mousePos = Vector2.zero;

#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            if (kb != null)
            {
                toggleArrow = kb.rKey.wasPressedThisFrame;
                toggleLine = kb.lKey.wasPressedThisFrame;
                bool ctrl = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
                undoPressed = ctrl && kb.zKey.wasPressedThisFrame;
                shiftHeld = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                altHeld = kb.leftAltKey.isPressed || kb.rightAltKey.isPressed;
            }
            if (mouse != null)
            {
                mousePos = mouse.position.ReadValue();
                leftDown = mouse.leftButton.wasPressedThisFrame;
                leftHeld = mouse.leftButton.isPressed;
                leftUp = mouse.leftButton.wasReleasedThisFrame;
                rightUp = mouse.rightButton.wasReleasedThisFrame;
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                toggleArrow = Input.GetKeyDown(KeyCode.R);
                toggleLine = Input.GetKeyDown(KeyCode.L);
                undoPressed = (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.Z);
                shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                mousePos = Input.mousePosition;
                leftDown = Input.GetMouseButtonDown(0);
                leftHeld = Input.GetMouseButton(0);
                leftUp = Input.GetMouseButtonUp(0);
                rightUp = Input.GetMouseButtonUp(1);
            }
            catch (InvalidOperationException) { }
#endif

            if (toggleArrow) ToggleToolMode(AnnotationToolMode.Arrow);
            if (toggleLine) ToggleToolMode(AnnotationToolMode.DrawLine);
            if (undoPressed) UndoLastAnnotation(true);

            if (ActiveTool == AnnotationToolMode.None)
            {
                if (_isPcDragging) CancelPcPreview();
                return;
            }

            if (rightUp && _isPcDragging)
            {
                CancelPcPreview();
                return;
            }

            bool isOverUi = false;
            try
            {
                if (EventSystem.current != null) isOverUi = EventSystem.current.IsPointerOverGameObject();
            }
            catch { }

            if (WhiteboardDraggable.AnyWhiteboardGrabbed || OrbitCameraController.IsCameraDragging || shiftHeld || altHeld)
            {
                if (_isPcDragging) CancelPcPreview();
                return;
            }

            Camera cam = Camera.main;
            if (cam == null) return;
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();

            if (leftDown && !isOverUi && !_isPcDragging)
            {
                if (TryRaycastWorldSurface(cam.ScreenPointToRay(mousePos), out RaycastHit hit))
                {
                    Vector3 localPt = SupervisorRoomSpace.WorldToLocalPoint(room, hit.point + hit.normal * 0.015f);
                    _isPcDragging = true;

                    if (ActiveTool == AnnotationToolMode.Arrow)
                    {
                        _pcArrowStartLocal = localPt;
                        BuildOrUpdatePcArrowPreview(localPt, localPt + Vector3.up * 0.02f);
                    }
                    else if (ActiveTool == AnnotationToolMode.DrawLine)
                    {
                        _pcStrokePointsLocal.Clear();
                        _pcStrokePointsLocal.Add(localPt);
                        BuildOrUpdatePcStrokePreview();
                    }
                }
            }
            else if (_isPcDragging && leftHeld)
            {
                if (TryRaycastWorldSurface(cam.ScreenPointToRay(mousePos), out RaycastHit hit))
                {
                    Vector3 localPt = SupervisorRoomSpace.WorldToLocalPoint(room, hit.point + hit.normal * 0.015f);
                    if (ActiveTool == AnnotationToolMode.Arrow)
                    {
                        BuildOrUpdatePcArrowPreview(_pcArrowStartLocal, localPt);
                    }
                    else if (ActiveTool == AnnotationToolMode.DrawLine)
                    {
                        int count = _pcStrokePointsLocal.Count;
                        if (count == 0 || (Vector3.Distance(_pcStrokePointsLocal[count - 1], localPt) >= _strokeSampleSpacing && count < 512))
                        {
                            _pcStrokePointsLocal.Add(localPt);
                            BuildOrUpdatePcStrokePreview();
                        }
                    }
                }
            }
            else if (_isPcDragging && (leftUp || !leftHeld))
            {
                if (ActiveTool == AnnotationToolMode.Arrow)
                {
                    if (TryRaycastWorldSurface(cam.ScreenPointToRay(mousePos), out RaycastHit hit))
                    {
                        Vector3 endLocal = SupervisorRoomSpace.WorldToLocalPoint(room, hit.point + hit.normal * 0.015f);
                        if (Vector3.Distance(_pcArrowStartLocal, endLocal) >= 0.06f)
                        {
                            SpawnAndBroadcastArrow(_pcArrowStartLocal, endLocal, ActiveColor);
                        }
                    }
                }
                else if (ActiveTool == AnnotationToolMode.DrawLine)
                {
                    if (_pcStrokePointsLocal.Count >= 2)
                    {
                        SpawnAndBroadcastStroke(_pcStrokePointsLocal.ToArray(), _strokeWidth, ActiveColor);
                    }
                }
                CancelPcPreview();
            }
        }

        private void HandleQuestInput()
        {
#if UNITY_ANDROID || UNITY_EDITOR
            if (!QuestDrawEnabled || WhiteboardDraggable.AnyWhiteboardGrabbed)
            {
                if (_isQuestDrawing) CancelQuestPreview();
                return;
            }
            if (QuestSettingsMenu.Instance != null && QuestSettingsMenu.Instance.IsOpen)
            {
                if (_isQuestDrawing) CancelQuestPreview();
                return;
            }
            if (SupervisorPresenceView.Instance != null && SupervisorPresenceView.Instance.IsRigGrabbed)
            {
                if (_isQuestDrawing) CancelQuestPreview();
                return;
            }

            try
            {
                bool triggerHeld = OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);
                bool triggerDown = OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);
                bool triggerUp = OVRInput.GetUp(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);

                if (!triggerDown && !_isQuestDrawing) return;

                if (_trackingSpace == null)
                {
                    var rig = FindAnyObjectByType<OVRCameraRig>();
                    if (rig != null && rig.trackingSpace != null) _trackingSpace = rig.trackingSpace;
                    else if (Camera.main != null && Camera.main.transform.parent != null) _trackingSpace = Camera.main.transform.parent;
                }

                Vector3 cPos = OVRInput.GetLocalControllerPosition(OVRInput.Controller.RTouch);
                Quaternion cRot = OVRInput.GetLocalControllerRotation(OVRInput.Controller.RTouch);
                Vector3 worldTip = _trackingSpace != null
                    ? _trackingSpace.TransformPoint(cPos + (cRot * Vector3.forward) * 0.08f)
                    : cPos + (cRot * Vector3.forward) * 0.08f;

                MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
                Vector3 localTip = SupervisorRoomSpace.WorldToLocalPoint(room, worldTip);

                if (triggerDown)
                {
                    _isQuestDrawing = true;
                    _questStrokePointsLocal.Clear();
                    _questStrokePointsLocal.Add(localTip);
                    BuildOrUpdateQuestStrokePreview();
                }
                else if (_isQuestDrawing && triggerHeld && !triggerUp)
                {
                    int c = _questStrokePointsLocal.Count;
                    if (c == 0 || (Vector3.Distance(_questStrokePointsLocal[c - 1], localTip) >= _strokeSampleSpacing && c < 512))
                    {
                        _questStrokePointsLocal.Add(localTip);
                        BuildOrUpdateQuestStrokePreview();
                    }
                }
                else if (_isQuestDrawing)
                {
                    if (_questStrokePointsLocal.Count >= 2)
                    {
                        SpawnAndBroadcastStroke(_questStrokePointsLocal.ToArray(), _strokeWidth, new Color(0.0f, 0.9f, 1.0f, 1.0f));
                    }
                    CancelQuestPreview();
                }
            }
            catch { }
#endif
        }

        private void SpawnAndBroadcastArrow(Vector3 startLocal, Vector3 endLocal, Color color)
        {
            var packet = new ArrowAnnotationPacket
            {
                id = "arr_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                startLocal = startLocal,
                endLocal = endLocal,
                color = (Color32)color
            };

            HandleArrowReceived(packet);

            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                SpectatorServer.Instance.SendArrowSpawn(packet);
            }
            else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
            {
                QuestSender.Instance.SendArrowSpawn(packet);
            }
        }

        private void SpawnAndBroadcastStroke(Vector3[] localPoints, float width, Color color)
        {
            var packet = new StrokeAnnotationPacket
            {
                id = "str_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                color = (Color32)color,
                width = width,
                localPoints = localPoints
            };

            HandleStrokeReceived(packet);

            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                SpectatorServer.Instance.SendStrokeSpawn(packet);
            }
            else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
            {
                QuestSender.Instance.SendStrokeSpawn(packet);
            }
        }

        private void HandleArrowReceived(ArrowAnnotationPacket packet)
        {
            if (string.IsNullOrEmpty(packet.id) || _visuals.ContainsKey(packet.id)) return;
            float dist = Vector3.Distance(packet.startLocal, packet.endLocal);
            if (dist < 0.03f) return;

            SyncRootToRoom();

            Material mat = CreateUnlitMaterial(packet.color);
            GameObject go = new GameObject($"Arrow_{packet.id}");
            go.transform.SetParent(_annotationsRoot, false);
            BuildArrowHierarchy(go.transform, packet.startLocal, packet.endLocal, mat);

            _visuals[packet.id] = new AnnotationVisual
            {
                Id = packet.id,
                Root = go,
                Material = mat
            };
            _history.Add(packet.id);
            OnAnnotationsChanged?.Invoke();
        }

        private void HandleStrokeReceived(StrokeAnnotationPacket packet)
        {
            if (string.IsNullOrEmpty(packet.id) || _visuals.ContainsKey(packet.id)) return;
            if (packet.localPoints == null || packet.localPoints.Length < 2) return;

            SyncRootToRoom();

            Material mat = CreateUnlitMaterial(packet.color);
            GameObject go = new GameObject($"Stroke_{packet.id}");
            go.transform.SetParent(_annotationsRoot, false);

            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.loop = false;
            lr.numCapVertices = 4;
            lr.numCornerVertices = 4;
            lr.startWidth = packet.width;
            lr.endWidth = packet.width;
            lr.sharedMaterial = mat;
            lr.startColor = packet.color;
            lr.endColor = packet.color;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.positionCount = packet.localPoints.Length;
            lr.SetPositions(packet.localPoints);

            _visuals[packet.id] = new AnnotationVisual
            {
                Id = packet.id,
                Root = go,
                Material = mat
            };
            _history.Add(packet.id);
            OnAnnotationsChanged?.Invoke();
        }

        private void HandleRemoteClear() => ClearAllAnnotations(broadcast: false);
        private void HandleRemoteUndo() => UndoLastAnnotation(broadcast: false);

        private void BuildOrUpdatePcArrowPreview(Vector3 startLocal, Vector3 endLocal)
        {
            SyncRootToRoom();
            if (_pcPreviewGo == null)
            {
                _pcPreviewGo = new GameObject("PcArrowPreview");
                _pcPreviewGo.transform.SetParent(_annotationsRoot, false);
                _pcPreviewMat = CreateUnlitMaterial(new Color(ActiveColor.r, ActiveColor.g, ActiveColor.b, 0.85f));
            }
            for (int i = _pcPreviewGo.transform.childCount - 1; i >= 0; i--)
            {
                Destroy(_pcPreviewGo.transform.GetChild(i).gameObject);
            }
            BuildArrowHierarchy(_pcPreviewGo.transform, startLocal, endLocal, _pcPreviewMat);
        }

        private void BuildOrUpdatePcStrokePreview()
        {
            SyncRootToRoom();
            if (_pcPreviewLine == null)
            {
                GameObject go = new GameObject("PcStrokePreview");
                go.transform.SetParent(_annotationsRoot, false);
                _pcPreviewMat = CreateUnlitMaterial(ActiveColor);
                _pcPreviewLine = go.AddComponent<LineRenderer>();
                _pcPreviewLine.useWorldSpace = false;
                _pcPreviewLine.numCapVertices = 4;
                _pcPreviewLine.numCornerVertices = 4;
                _pcPreviewLine.startWidth = _strokeWidth;
                _pcPreviewLine.endWidth = _strokeWidth;
                _pcPreviewLine.sharedMaterial = _pcPreviewMat;
                _pcPreviewLine.shadowCastingMode = ShadowCastingMode.Off;
            }
            _pcPreviewLine.positionCount = _pcStrokePointsLocal.Count;
            for (int i = 0; i < _pcStrokePointsLocal.Count; i++)
            {
                _pcPreviewLine.SetPosition(i, _pcStrokePointsLocal[i]);
            }
        }

        private void BuildOrUpdateQuestStrokePreview()
        {
            SyncRootToRoom();
            if (_questPreviewLine == null)
            {
                GameObject go = new GameObject("QuestStrokePreview");
                go.transform.SetParent(_annotationsRoot, false);
                _questPreviewMat = CreateUnlitMaterial(new Color(0f, 0.9f, 1f, 1f));
                _questPreviewLine = go.AddComponent<LineRenderer>();
                _questPreviewLine.useWorldSpace = false;
                _questPreviewLine.numCapVertices = 4;
                _questPreviewLine.numCornerVertices = 4;
                _questPreviewLine.startWidth = _strokeWidth;
                _questPreviewLine.endWidth = _strokeWidth;
                _questPreviewLine.sharedMaterial = _questPreviewMat;
                _questPreviewLine.shadowCastingMode = ShadowCastingMode.Off;
            }
            _questPreviewLine.positionCount = _questStrokePointsLocal.Count;
            for (int i = 0; i < _questStrokePointsLocal.Count; i++)
            {
                _questPreviewLine.SetPosition(i, _questStrokePointsLocal[i]);
            }
        }

        private void CancelPcPreview()
        {
            _isPcDragging = false;
            _pcStrokePointsLocal.Clear();
            if (_pcPreviewGo != null) Destroy(_pcPreviewGo);
            _pcPreviewGo = null;
            if (_pcPreviewLine != null) Destroy(_pcPreviewLine.gameObject);
            _pcPreviewLine = null;
            if (_pcPreviewMat != null) Destroy(_pcPreviewMat);
            _pcPreviewMat = null;
        }

        private void CancelQuestPreview()
        {
            _isQuestDrawing = false;
            _questStrokePointsLocal.Clear();
            if (_questPreviewLine != null) Destroy(_questPreviewLine.gameObject);
            _questPreviewLine = null;
            if (_questPreviewMat != null) Destroy(_questPreviewMat);
            _questPreviewMat = null;
        }

        private void BuildArrowHierarchy(Transform parent, Vector3 startLocal, Vector3 endLocal, Material mat)
        {
            Vector3 delta = endLocal - startLocal;
            float totalLen = delta.magnitude;
            if (totalLen < 0.02f) return;

            Vector3 dir = delta / totalLen;
            Quaternion rot = Quaternion.FromToRotation(Vector3.up, dir);

            float headLen = Mathf.Min(_arrowHeadLength, totalLen * 0.45f);
            float shaftLen = Mathf.Max(0.01f, totalLen - headLen);

            // Shaft (unit cylinder of height 1 centered at Y=[0..1])
            GameObject shaft = new GameObject("Shaft");
            shaft.transform.SetParent(parent, false);
            shaft.transform.localPosition = startLocal + dir * (shaftLen * 0.5f);
            shaft.transform.localRotation = rot;
            shaft.transform.localScale = new Vector3(_arrowShaftRadius * 2f, shaftLen, _arrowShaftRadius * 2f);
            shaft.AddComponent<MeshFilter>().sharedMesh = _sharedCylinderMesh;
            MeshRenderer shaftRend = shaft.AddComponent<MeshRenderer>();
            shaftRend.sharedMaterial = mat;
            shaftRend.shadowCastingMode = ShadowCastingMode.Off;

            // Arrowhead cone (base at local Y=0, tip at Y=1)
            GameObject head = new GameObject("Head");
            head.transform.SetParent(parent, false);
            head.transform.localPosition = startLocal + dir * shaftLen;
            head.transform.localRotation = rot;
            head.transform.localScale = new Vector3(_arrowHeadRadius * 2f, headLen, _arrowHeadRadius * 2f);
            head.AddComponent<MeshFilter>().sharedMesh = _sharedConeMesh;
            MeshRenderer headRend = head.AddComponent<MeshRenderer>();
            headRend.sharedMaterial = mat;
            headRend.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static bool TryRaycastWorldSurface(Ray ray, out RaycastHit bestHit)
        {
            bestHit = default;
            RaycastHit[] hits = Physics.RaycastAll(ray, 100f, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return false;

            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null) continue;
                if (col.GetComponentInParent<NetworkMarker>() != null ||
                    col.GetComponentInParent<SpectatorWhiteboard>() != null ||
                    col.GetComponentInParent<WhiteboardDraggable>() != null ||
                    col.GetComponentInParent<PlayerAvatarMarker>() != null)
                {
                    continue;
                }
                bestHit = hits[i];
                return true;
            }
            return false;
        }

        private static Material CreateUnlitMaterial(Color color)
        {
            Material resourceMat = Resources.Load<Material>("SpectatorBeamUnlit");
            Shader shader = resourceMat != null
                ? resourceMat.shader
                : (Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Standard"));
            Material mat = new Material(shader) { color = color };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            return mat;
        }

        private static void DestroyVisual(AnnotationVisual vis)
        {
            if (vis == null) return;
            if (vis.Root != null) Destroy(vis.Root);
            if (vis.Material != null) Destroy(vis.Material);
            if (vis.ProceduralMesh != null) Destroy(vis.ProceduralMesh);
        }

        private static Mesh CreateConeMesh(int segments)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();
            Vector3 tip = new Vector3(0f, 1f, 0f);
            Vector3 bottomCenter = Vector3.zero;
            const float r = 0.5f;

            for (int i = 0; i < segments; i++)
            {
                float a0 = (i / (float)segments) * Mathf.PI * 2f;
                float a1 = ((i + 1) / (float)segments) * Mathf.PI * 2f;
                Vector3 p0 = new Vector3(Mathf.Cos(a0) * r, 0f, Mathf.Sin(a0) * r);
                Vector3 p1 = new Vector3(Mathf.Cos(a1) * r, 0f, Mathf.Sin(a1) * r);

                int b = verts.Count;
                verts.Add(p0);
                verts.Add(p1);
                verts.Add(tip);
                tris.Add(b);
                tris.Add(b + 2);
                tris.Add(b + 1);

                int bc = verts.Count;
                verts.Add(bottomCenter);
                verts.Add(p0);
                verts.Add(p1);
                tris.Add(bc);
                tris.Add(bc + 1);
                tris.Add(bc + 2);
            }

            Mesh m = new Mesh { name = "ArrowHeadCone" };
            m.SetVertices(verts);
            m.SetTriangles(tris, 0);
            m.RecalculateNormals();
            return m;
        }

        private static Mesh CreateCylinderMesh(int segments)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();
            const float r = 0.5f;

            for (int i = 0; i < segments; i++)
            {
                float a0 = (i / (float)segments) * Mathf.PI * 2f;
                float a1 = ((i + 1) / (float)segments) * Mathf.PI * 2f;
                Vector3 b0 = new Vector3(Mathf.Cos(a0) * r, -0.5f, Mathf.Sin(a0) * r);
                Vector3 b1 = new Vector3(Mathf.Cos(a1) * r, -0.5f, Mathf.Sin(a1) * r);
                Vector3 t0 = new Vector3(b0.x, 0.5f, b0.z);
                Vector3 t1 = new Vector3(b1.x, 0.5f, b1.z);

                int idx = verts.Count;
                verts.Add(b0); verts.Add(t0); verts.Add(t1); verts.Add(b1);
                tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
                tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
            }

            Mesh m = new Mesh { name = "ArrowShaftCylinder" };
            m.SetVertices(verts);
            m.SetTriangles(tris, 0);
            m.RecalculateNormals();
            return m;
        }
    }
}
