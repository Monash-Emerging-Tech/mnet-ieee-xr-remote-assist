using Meta.XR.MRUtilityKit;
using MRUKSpectator.Markers;
using MRUKSpectator.Models;
using MRUKSpectator.Network;
using MRUKSpectator.RealityCapture;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Visualization;
using MRUKSpectator.Whiteboard;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.CameraController
{
    public enum PcViewMode
    {
        FreeRig = 0,
        FirstPersonCameraFeed = 1,
        FirstPerson3D = 2
    }

    public class OrbitCameraController : MonoBehaviour
    {
        public static OrbitCameraController Instance { get; private set; }
        public static bool IsCameraDragging { get; private set; }

        [Header("Target & Distances")]
        [SerializeField] private Vector3 _targetPoint = Vector3.zero;
        [SerializeField] private float _distance = 7.0f;
        [SerializeField] private float _minDistance = 0.4f;
        [SerializeField] private float _maxDistance = 25.0f;

        [Header("Orbit Angles (Degrees)")]
        [SerializeField] private float _yaw = 45.0f;
        [SerializeField] private float _pitch = 35.0f;
        [SerializeField] private float _minPitch = -75.0f;
        [SerializeField] private float _maxPitch = 88.0f;

        [Header("Speed & Sensitivity")]
        [SerializeField] private float _orbitSensitivity = 2.4f;
        [SerializeField] private float _zoomSensitivity = 3.5f;
        [SerializeField] private float _panSensitivity = 0.008f;
        [SerializeField] private float _keyboardMoveSpeed = 3.2f;
        [SerializeField] private float _smoothSpeed = 14.0f;

        [Header("Follow Player")]
        [SerializeField] private bool _followPlayer = false;
        [SerializeField] private Transform _playerToFollow;

        private float _currentYaw;
        private float _currentPitch;
        private float _currentDistance;
        private Vector3 _currentTargetPoint;
        private Camera _cam;
        private float _defaultFov = 60f;
        private bool _isOrbitingWithLeftClick;
        private bool _isOrbitingWithRightClick;
        private bool _isPanningWithMiddleClick;

        private PcViewMode _viewMode = PcViewMode.FreeRig;
        private PcViewMode _lastFirstPersonSubMode = PcViewMode.FirstPersonCameraFeed;
        private bool _subscribedToServer;
        private Vector3 _mrRigWorldPos;
        private Quaternion _mrRigWorldRot = Quaternion.identity;
        private float _lastMrRigPacketTime = float.NegativeInfinity;
        private PlayerAvatarMarker _hiddenFpvAvatar;

        public Vector3 TargetPoint => _targetPoint;
        public bool IsFollowingPlayer => _followPlayer;
        public PcViewMode ViewMode => _viewMode;
        public bool IsFirstPerson => _viewMode != PcViewMode.FreeRig;
        public bool IsRepositionedByMR { get; private set; }

        private void Awake()
        {
            Instance = this;
            _cam = GetComponent<Camera>();
            if (_cam == null) _cam = Camera.main;
            if (_cam != null) _defaultFov = _cam.fieldOfView;

            _minDistance = Mathf.Min(_minDistance, 0.4f);
            _minPitch = Mathf.Min(_minPitch, -75f);
            _currentYaw = _yaw;
            _currentPitch = _pitch;
            _currentDistance = _distance;
            _currentTargetPoint = _targetPoint;
            UpdateCameraTransform();
        }

        private void Start()
        {
            TrySubscribeToServer();
        }

        private void OnDestroy()
        {
            if (_subscribedToServer && SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnCameraRigPoseReceived -= HandleMrRigPoseReceived;
            }
            RestoreHiddenAvatar();
            SpectatorRoomManager.Instance?.SetRoomVisualsHiddenForAr(false);
        }

        private void OnDisable()
        {
            _isOrbitingWithLeftClick = false;
            _isOrbitingWithRightClick = false;
            _isPanningWithMiddleClick = false;
            IsCameraDragging = false;
            RestoreHiddenAvatar();
            SpectatorRoomManager.Instance?.SetRoomVisualsHiddenForAr(false);
        }

        public void SetViewMode(PcViewMode mode)
        {
            if (_viewMode == mode) return;
            _viewMode = mode;
            SpectatorRoomManager.Instance?.SetRoomVisualsHiddenForAr(mode == PcViewMode.FirstPersonCameraFeed);
            if (mode != PcViewMode.FreeRig)
            {
                _lastFirstPersonSubMode = mode;
                _isOrbitingWithLeftClick = false;
                _isOrbitingWithRightClick = false;
                _isPanningWithMiddleClick = false;
                IsCameraDragging = false;
            }
            else
            {
                RestoreHiddenAvatar();
                if (_cam != null) _cam.fieldOfView = _defaultFov;
            }
        }

        public void ToggleFreeRigAndFirstPerson()
        {
            SetViewMode(_viewMode == PcViewMode.FreeRig ? _lastFirstPersonSubMode : PcViewMode.FreeRig);
        }

        private void TrySubscribeToServer()
        {
            if (_subscribedToServer || SpectatorServer.Instance == null) return;
            SpectatorServer.Instance.OnCameraRigPoseReceived += HandleMrRigPoseReceived;
            _subscribedToServer = true;
        }

        private void HandleMrRigPoseReceived(CameraRigPosePacket packet)
        {
            if (_viewMode != PcViewMode.FreeRig) return;

            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            _mrRigWorldPos = SupervisorRoomSpace.LocalToWorldPoint(room, packet.localPosition);
            _mrRigWorldRot = SupervisorRoomSpace.LocalToWorldRotation(room, packet.localRotation);
            _lastMrRigPacketTime = Time.unscaledTime;
            IsRepositionedByMR = packet.IsGrabbed;

            // Keep orbit parameters synchronized so handoff back to PC is seamless
            Vector3 euler = _mrRigWorldRot.eulerAngles;
            float pitch = euler.x > 180f ? euler.x - 360f : euler.x;
            _pitch = Mathf.Clamp(pitch, _minPitch, _maxPitch);
            _yaw = euler.y;
            _distance = Mathf.Clamp(_distance, 0.8f, 2.5f);
            _targetPoint = _mrRigWorldPos + (_mrRigWorldRot * Vector3.forward) * _distance;
            _followPlayer = false;
        }

        private void LateUpdate()
        {
            TrySubscribeToServer();

            if (IsRepositionedByMR && Time.unscaledTime - _lastMrRigPacketTime > 1.5f)
            {
                IsRepositionedByMR = false;
            }

            if (_viewMode != PcViewMode.FreeRig)
            {
                UpdateFirstPersonCamera();
                return;
            }

            RestoreHiddenAvatar();

            if (IsRepositionedByMR)
            {
                IsCameraDragging = false;
                float t = Mathf.Clamp01(Time.deltaTime * 18f);
                transform.position = Vector3.Lerp(transform.position, _mrRigWorldPos, t);
                transform.rotation = Quaternion.Slerp(transform.rotation, _mrRigWorldRot, t).normalized;
                _currentYaw = _yaw;
                _currentPitch = _pitch;
                _currentDistance = _distance;
                _currentTargetPoint = _targetPoint;
                return;
            }

            HandleInput();
            UpdateCameraTransform();
        }

        private void UpdateFirstPersonCamera()
        {
            var camMgr = SpectatorCameraStreamManager.Instance;
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            string selId = camMgr != null ? camMgr.SelectedPlayerId : null;
            PlayerAvatarMarker primary = (SpectatorRoomManager.Instance != null && !string.IsNullOrEmpty(selId)
                ? SpectatorRoomManager.Instance.GetPlayer(selId)
                : null) ?? SpectatorRoomManager.Instance?.GetPrimaryPlayer();

            bool shouldHideAvatar = _viewMode != PcViewMode.FreeRig;
            SpectatorRoomManager.Instance?.SetRoomVisualsHiddenForAr(_viewMode == PcViewMode.FirstPersonCameraFeed);
            if (shouldHideAvatar && primary != null)
            {
                if (_hiddenFpvAvatar != primary)
                {
                    RestoreHiddenAvatar();
                    _hiddenFpvAvatar = primary;
                    _hiddenFpvAvatar.gameObject.SetActive(false);
                }
            }
            else
            {
                RestoreHiddenAvatar();
            }

            if (camMgr != null && camMgr.HasLivePipFrame)
            {
                CameraFramePacket frame = camMgr.LatestCameraFrame;
                Vector3 targetPos = SupervisorRoomSpace.LocalToWorldPoint(room, frame.camLocalPos);
                Quaternion targetRot = SupervisorRoomSpace.LocalToWorldRotation(room, frame.camLocalRot);
                float t = Mathf.Clamp01(Time.deltaTime * 20f);
                transform.position = Vector3.Lerp(transform.position, targetPos, t);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, t).normalized;
                if (_cam != null && frame.verticalFovDegrees > 20f)
                {
                    _cam.fieldOfView = Mathf.Clamp(frame.verticalFovDegrees, 45f, 105f);
                }
            }
            else if (primary != null)
            {
                float t = Mathf.Clamp01(Time.deltaTime * 18f);
                transform.position = Vector3.Lerp(transform.position, primary.CurrentPosition, t);
                transform.rotation = Quaternion.Slerp(transform.rotation, primary.CurrentRotation, t).normalized;
            }
        }

        private void RestoreHiddenAvatar()
        {
            if (_hiddenFpvAvatar != null)
            {
                _hiddenFpvAvatar.gameObject.SetActive(true);
                _hiddenFpvAvatar = null;
            }
        }

        private void HandleInput()
        {
            bool isOverUI = false;
            try
            {
                if (UnityEngine.EventSystems.EventSystem.current != null)
                {
                    isOverUI = UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject();
                }
            }
            catch (System.Exception)
            {
                // StandaloneInputModule throws InvalidOperationException when legacy input is disabled
            }

            bool isLeftPressed = false;
            bool isRightPressed = false;
            bool isMiddlePressed = false;
            bool isShiftPressed = false;
            bool isAltPressed = false;
            bool isFocusPressed = false;
            Vector2 mouseScreenPos = Vector2.zero;
            float dx = 0f;
            float dy = 0f;
            float scroll = 0f;
            float moveX = 0f;
            float moveZ = 0f;
            float moveY = 0f;

#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            if (mouse != null)
            {
                mouseScreenPos = mouse.position.ReadValue();
                isLeftPressed = mouse.leftButton.isPressed;
                isRightPressed = mouse.rightButton.isPressed;
                isMiddlePressed = mouse.middleButton.isPressed;
                Vector2 delta = mouse.delta.ReadValue();
                dx = delta.x * 0.15f * _orbitSensitivity;
                dy = delta.y * 0.15f * _orbitSensitivity;
                scroll = mouse.scroll.ReadValue().y * 0.005f;
            }
            if (kb != null)
            {
                isShiftPressed = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                isAltPressed = kb.leftAltKey.isPressed || kb.rightAltKey.isPressed;
                isFocusPressed = kb.fKey.wasPressedThisFrame;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) moveX += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) moveX -= 1f;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) moveZ += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) moveZ -= 1f;
                if (kb.eKey.isPressed) moveY += 1f;
                if (kb.qKey.isPressed) moveY -= 1f;
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                mouseScreenPos = Input.mousePosition;
                isLeftPressed = Input.GetMouseButton(0);
                isRightPressed = Input.GetMouseButton(1);
                isMiddlePressed = Input.GetMouseButton(2);
                isShiftPressed = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                isAltPressed = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                isFocusPressed = Input.GetKeyDown(KeyCode.F);
                dx = Input.GetAxis("Mouse X") * _orbitSensitivity;
                dy = Input.GetAxis("Mouse Y") * _orbitSensitivity;
                scroll = Input.GetAxis("Mouse ScrollWheel");
                if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) moveX += 1f;
                if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) moveX -= 1f;
                if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) moveZ += 1f;
                if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) moveZ -= 1f;
                if (Input.GetKey(KeyCode.E)) moveY += 1f;
                if (Input.GetKey(KeyCode.Q)) moveY -= 1f;
            }
            catch (System.InvalidOperationException)
            {
                // In case legacy input is disabled
            }
#endif

            bool whiteboardGrabbed = WhiteboardDraggable.AnyWhiteboardGrabbed;
            bool markerPlacementMode = SpectatorMarkerManager.Instance != null && SpectatorMarkerManager.Instance.IsPlacementModeActive;
            bool annotationToolActive = SpectatorAnnotationManager.Instance != null && SpectatorAnnotationManager.Instance.IsToolActive;
            bool modelInteracting = UploadedModelObject.AnyModelGrabbed ||
                                    (SpectatorModelManager.Instance != null && SpectatorModelManager.Instance.IsDraggingModel);

            if (isFocusPressed && !whiteboardGrabbed && SpectatorRoomManager.Instance != null && SpectatorRoomManager.Instance.HasRoomLoaded)
            {
                FocusOnBounds(SpectatorRoomManager.Instance.RoomBounds);
            }

            if (isLeftPressed)
            {
                if (!_isOrbitingWithLeftClick && !isOverUI && !whiteboardGrabbed && !isShiftPressed && !isAltPressed && !markerPlacementMode && !annotationToolActive && !modelInteracting && !IsPointerOverWhiteboard(mouseScreenPos))
                {
                    _isOrbitingWithLeftClick = true;
                }
            }
            else
            {
                _isOrbitingWithLeftClick = false;
            }

            if (isRightPressed)
            {
                if (!_isOrbitingWithRightClick && !isOverUI && !whiteboardGrabbed && !IsPointerOverWhiteboard(mouseScreenPos))
                {
                    _isOrbitingWithRightClick = true;
                }
            }
            else
            {
                _isOrbitingWithRightClick = false;
            }

            if (isMiddlePressed)
            {
                if (!_isPanningWithMiddleClick && !isOverUI && !whiteboardGrabbed && !IsPointerOverWhiteboard(mouseScreenPos))
                {
                    _isPanningWithMiddleClick = true;
                }
            }
            else
            {
                _isPanningWithMiddleClick = false;
            }

            if (whiteboardGrabbed)
            {
                _isOrbitingWithLeftClick = false;
                _isOrbitingWithRightClick = false;
                _isPanningWithMiddleClick = false;
            }

            IsCameraDragging = _isOrbitingWithLeftClick || _isOrbitingWithRightClick || _isPanningWithMiddleClick;

            if (_isOrbitingWithLeftClick || (_isOrbitingWithRightClick && !isShiftPressed))
            {
                _yaw += dx;
                _pitch -= dy;
                _pitch = Mathf.Clamp(_pitch, _minPitch, _maxPitch);

                if (Mathf.Abs(dx) > 0.05f || Mathf.Abs(dy) > 0.05f)
                {
                    _followPlayer = false;
                }
            }

            if (_isPanningWithMiddleClick || (_isOrbitingWithRightClick && isShiftPressed))
            {
                float panScale = _panSensitivity * Mathf.Max(1.0f, _distance);
                Vector3 right = transform.right;
                Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
                if (forward.sqrMagnitude < 0.001f) forward = transform.up;

                _targetPoint += right * (-dx * panScale) + forward * (-dy * panScale);
                _followPlayer = false;
            }

            if (!whiteboardGrabbed && (Mathf.Abs(moveX) > 0.01f || Mathf.Abs(moveZ) > 0.01f || Mathf.Abs(moveY) > 0.01f))
            {
                Vector3 right = Vector3.ProjectOnPlane(transform.right, Vector3.up).normalized;
                Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
                if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;

                float speedScale = Mathf.Clamp(_distance * 0.28f, 0.55f, 2.4f);
                Vector3 move = (right * moveX + forward * moveZ + Vector3.up * moveY);
                if (move.sqrMagnitude > 1f) move.Normalize();
                _targetPoint += move * (_keyboardMoveSpeed * speedScale * Time.deltaTime);
                _followPlayer = false;
            }

            bool markerScrollCaptured = SpectatorMarkerManager.Instance != null &&
                                        (SpectatorMarkerManager.Instance.IsPlacementModeActive ||
                                         isShiftPressed ||
                                         SpectatorMarkerManager.Instance.IsHoveringMarker);
            bool modelRotateCaptured = isAltPressed && SpectatorModelManager.Instance != null && SpectatorModelManager.Instance.SelectedModel != null;
            if (!isOverUI && !whiteboardGrabbed && !markerScrollCaptured && !modelRotateCaptured && Mathf.Abs(scroll) > 0.0001f)
            {
                float zoomStep = scroll * _zoomSensitivity * Mathf.Clamp(_distance * 0.35f, 0.4f, 2.5f);
                _distance = Mathf.Clamp(_distance - zoomStep, _minDistance, _maxDistance);
            }

            if (_followPlayer && _playerToFollow != null)
            {
                _targetPoint = Vector3.Lerp(_targetPoint, _playerToFollow.position, Time.deltaTime * 5f);
            }
        }

        private static Quaternion NormalizeSafe(Quaternion q)
        {
            float sqr = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            if (sqr < 0.00001f || float.IsNaN(sqr) || float.IsInfinity(sqr)) return Quaternion.identity;
            float inv = 1.0f / Mathf.Sqrt(sqr);
            return new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
        }

        private bool IsPointerOverWhiteboard(Vector2 mouseScreenPos)
        {
            if (_cam == null) return false;
            if (SpectatorWhiteboard.Instance != null && !SpectatorWhiteboard.Instance.IsBoardVisible) return false;

            Ray ray = _cam.ScreenPointToRay(mouseScreenPos);
            if (Physics.Raycast(ray, out RaycastHit hit, 50f))
            {
                if (hit.collider != null)
                {
                    if (hit.collider.GetComponentInParent<SpectatorWhiteboard>() != null ||
                        hit.collider.GetComponentInParent<WhiteboardDraggable>() != null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void UpdateCameraTransform()
        {
            float t = Time.deltaTime * _smoothSpeed;
            _currentYaw = Mathf.Lerp(_currentYaw, _yaw, t);
            _currentPitch = Mathf.Lerp(_currentPitch, _pitch, t);
            _currentDistance = Mathf.Lerp(_currentDistance, _distance, t);
            _currentTargetPoint = Vector3.Lerp(_currentTargetPoint, _targetPoint, t);

            Quaternion rotation = NormalizeSafe(Quaternion.Euler(_currentPitch, _currentYaw, 0f));
            Vector3 offset = rotation * new Vector3(0f, 0f, -_currentDistance);

            transform.position = _currentTargetPoint + offset;
            transform.rotation = rotation;
        }

        public void FocusOnBounds(Bounds bounds)
        {
            SetViewMode(PcViewMode.FreeRig);
            _targetPoint = bounds.center;
            float maxDim = Mathf.Max(bounds.size.x, bounds.size.z, bounds.size.y);
            _distance = Mathf.Clamp(maxDim * 1.45f, _minDistance, _maxDistance);
            _pitch = 40.0f;
            _yaw = 45.0f;
            _followPlayer = false;
        }

        public void SetTopDownView()
        {
            SetViewMode(PcViewMode.FreeRig);
            _pitch = 88.0f;
            _yaw = 0.0f;
        }

        public void SetIsometricView()
        {
            SetViewMode(PcViewMode.FreeRig);
            _pitch = 35.0f;
            _yaw = 45.0f;
        }

        public void ToggleFollowPlayer(Transform player)
        {
            SetViewMode(PcViewMode.FreeRig);
            _playerToFollow = player;
            _followPlayer = !_followPlayer;
        }

        public void SetFollowPlayer(Transform player, bool follow)
        {
            SetViewMode(PcViewMode.FreeRig);
            _playerToFollow = player;
            _followPlayer = follow;
        }
    }
}
