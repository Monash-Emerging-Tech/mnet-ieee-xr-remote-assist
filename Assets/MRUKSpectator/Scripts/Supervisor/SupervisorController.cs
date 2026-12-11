using Meta.XR.MRUtilityKit;
using MRUKSpectator.CameraController;
using MRUKSpectator.Network;
using MRUKSpectator.Visualization;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.Supervisor
{
    /// <summary>
    /// PC-side supervisor presence. Embodies the orbit camera as a drone inside the room and
    /// lets the supervisor point a hint beam at real surfaces, streaming both to every headset.
    /// Controls: hold Space to point, 1/2/3 to pick the beam tier, H to hide/show the drone.
    /// </summary>
    public class SupervisorController : MonoBehaviour
    {
        public static SupervisorController Instance { get; private set; }

        [Header("Drone Placement")]
        [Tooltip("Distance from the orbit target to the drone, along the line toward the PC camera.")]
        [SerializeField] private float _droneLeashDistance = 1.4f;
        [SerializeField] private float _wallMargin = 0.35f;
        [SerializeField] private float _minHeightAboveFloor = 0.9f;
        [SerializeField] private float _ceilingMargin = 0.3f;

        [Header("Beam")]
        [SerializeField] private float _maxBeamDistance = 50f;
        [SerializeField] private LayerMask _beamLayers = ~0;

        [Header("Network")]
        [SerializeField] private float _sendRate = 30f;
        [SerializeField] private float _heartbeatInterval = 0.5f;

        [Header("Appearance")]
        [SerializeField] private Color _supervisorColor = new Color(1f, 0.78f, 0.2f, 1f);
        [SerializeField] private bool _showOverlay = true;

        public bool DroneVisible { get; set; } = true;
        public bool BeamActive { get; private set; }
        public BeamTier Tier { get; set; } = BeamTier.Point;
        public bool HideLegacyOnGuiOverlay { get; set; }

        private SupervisorDroneVisual _preview;
        private SupervisorStatePacket _lastSentState;
        private float _lastSendTime = float.NegativeInfinity;
        private GUIStyle _overlayStyle;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            _preview = new GameObject("SupervisorCameraRigPreview").AddComponent<SupervisorDroneVisual>();
            _preview.SetColor(_supervisorColor);
            _preview.SetLocalRigBodyHidden(true);
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_preview != null) Destroy(_preview.gameObject);
        }

        private void Update()
        {
            Camera cam = Camera.main;
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            if (cam == null || room == null)
            {
                _preview.HideAll();
                return;
            }

            ReadInput(out bool beamHeld, out Vector2 mousePosition);

            OrbitCameraController orbit = OrbitCameraController.Instance;
            bool isFirstPerson = orbit != null && orbit.IsFirstPerson;
            bool isMrRepositioning = orbit != null && orbit.IsRepositionedByMR;

            // Exact 1:1 PC Free Rig camera pose in the shared room
            Vector3 rigPosition = cam.transform.position;
            Quaternion rigRotation = cam.transform.rotation;

            BeamActive = false;
            RaycastHit hit = default;
            if (beamHeld && !IsPointerOverUI())
            {
                Ray ray = cam.ScreenPointToRay(mousePosition);
                BeamActive = Physics.Raycast(ray, out hit, _maxBeamDistance, _beamLayers, QueryTriggerInteraction.Ignore);
            }

            bool rigVisibleInMr = DroneVisible && !isFirstPerson;

            _preview.SetDronePose(rigPosition, rigRotation);
            _preview.SetDroneVisible(rigVisibleInMr, ghostWhenHidden: false);
            _preview.SetBeam(BeamActive, hit.point, hit.normal, Tier);

            // While MR user is gripping the rig, let Quest own the rig pose so we don't fight their hand
            if (isMrRepositioning) return;

            SupervisorStatePacket state = new SupervisorStatePacket
            {
                dronePosition = SupervisorRoomSpace.WorldToLocalPoint(room, rigPosition),
                droneRotation = SupervisorRoomSpace.WorldToLocalRotation(room, rigRotation),
                flags = (byte)((rigVisibleInMr ? SupervisorStatePacket.FlagDroneVisible : 0) |
                               (BeamActive ? SupervisorStatePacket.FlagBeamActive : 0)),
                beamTier = (byte)Tier,
                beamPoint = BeamActive ? SupervisorRoomSpace.WorldToLocalPoint(room, hit.point) : Vector3.zero,
                beamNormal = BeamActive ? SupervisorRoomSpace.WorldToLocalDirection(room, hit.normal) : Vector3.up,
                color = _supervisorColor
            };
            TrySendState(state);
        }

        private Vector3 ComputeDronePosition(Vector3 cameraPosition, Vector3 orbitTarget)
        {
            Vector3 toCamera = cameraPosition - orbitTarget;
            Vector3 direction = toCamera.sqrMagnitude > 0.0001f ? toCamera.normalized : Vector3.up;
            Vector3 position = orbitTarget + direction * _droneLeashDistance;

            SpectatorRoomManager roomManager = SpectatorRoomManager.Instance;
            if (roomManager == null || !roomManager.HasRoomLoaded) return position;

            // Keep the drone inside the physical room so headset users can actually see it
            Bounds bounds = roomManager.RoomBounds;
            Vector3 min = bounds.min + new Vector3(_wallMargin, _minHeightAboveFloor, _wallMargin);
            Vector3 max = bounds.max - new Vector3(_wallMargin, _ceilingMargin, _wallMargin);
            position.x = ClampOrCenter(position.x, min.x, max.x);
            position.y = ClampOrCenter(position.y, min.y, max.y);
            position.z = ClampOrCenter(position.z, min.z, max.z);
            return position;
        }

        private static float ClampOrCenter(float value, float min, float max) =>
            min <= max ? Mathf.Clamp(value, min, max) : (min + max) * 0.5f;

        private void TrySendState(SupervisorStatePacket state)
        {
            SpectatorServer server = SpectatorServer.Instance;
            if (server == null || !server.IsRunning || server.ConnectedClientCount == 0) return;

            float elapsed = Time.unscaledTime - _lastSendTime;
            bool due = elapsed >= 1f / Mathf.Max(1f, _sendRate) && HasMeaningfulChange(state);
            if (!due && elapsed < _heartbeatInterval) return;

            server.SendSupervisorState(state);
            _lastSentState = state;
            _lastSendTime = Time.unscaledTime;
        }

        private bool HasMeaningfulChange(SupervisorStatePacket state)
        {
            return state.flags != _lastSentState.flags ||
                   state.beamTier != _lastSentState.beamTier ||
                   (state.dronePosition - _lastSentState.dronePosition).sqrMagnitude > 0.0001f ||
                   Quaternion.Angle(state.droneRotation, _lastSentState.droneRotation) > 0.5f ||
                   (state.beamPoint - _lastSentState.beamPoint).sqrMagnitude > 0.00001f;
        }

        private void ReadInput(out bool beamHeld, out Vector2 mousePosition)
        {
            beamHeld = false;
            mousePosition = Vector2.zero;
            bool toggleDrone = false;
            int tierKey = 0;

#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            if (mouse != null)
            {
                mousePosition = mouse.position.ReadValue();
            }
            if (kb != null)
            {
                beamHeld = kb.spaceKey.isPressed;
                toggleDrone = kb.hKey.wasPressedThisFrame;
                if (kb.digit1Key.wasPressedThisFrame) tierKey = 1;
                else if (kb.digit2Key.wasPressedThisFrame) tierKey = 2;
                else if (kb.digit3Key.wasPressedThisFrame) tierKey = 3;
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                mousePosition = Input.mousePosition;
                beamHeld = Input.GetKey(KeyCode.Space);
                toggleDrone = Input.GetKeyDown(KeyCode.H);
                if (Input.GetKeyDown(KeyCode.Alpha1)) tierKey = 1;
                else if (Input.GetKeyDown(KeyCode.Alpha2)) tierKey = 2;
                else if (Input.GetKeyDown(KeyCode.Alpha3)) tierKey = 3;
            }
            catch (System.InvalidOperationException)
            {
                // In case legacy input is disabled in Player Settings
            }
#endif

            if (toggleDrone) DroneVisible = !DroneVisible;
            if (tierKey != 0) Tier = (BeamTier)tierKey;
        }

        private static bool IsPointerOverUI()
        {
            try
            {
                return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            }
            catch (System.Exception)
            {
                // StandaloneInputModule throws when legacy input is disabled
                return false;
            }
        }

        private void OnGUI()
        {
            if (!_showOverlay || HideLegacyOnGuiOverlay) return;

            _overlayStyle ??= new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 13,
                richText = true,
                padding = new RectOffset(12, 12, 10, 10)
            };

            string droneState = DroneVisible ? "<color=#7CFC9A>Visible</color>" : "<color=#AAAAAA>Hidden (ghost)</color>";
            string beamState = BeamActive ? "<color=#FFC833>POINTING</color>" : "idle";
            string text =
                "<b>Supervisor</b>\n" +
                $"Drone: {droneState}   [H] toggle\n" +
                $"Beam tier: <b>{Tier}</b>   [1] Nudge  [2] Point  [3] Spotlight\n" +
                $"Beam: {beamState}   Hold [Space] + aim mouse";

            GUI.Box(new Rect(20, Screen.height - 110, 420, 90), text, _overlayStyle);
        }
    }
}
