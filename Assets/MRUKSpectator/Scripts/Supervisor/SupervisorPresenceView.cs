using System;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;
using MRUKSpectator.Whiteboard;
using UnityEngine;

namespace MRUKSpectator.Supervisor
{
    /// <summary>
    /// Headset-side view of the PC Free Rig camera: renders the 3D camera rig and hint beam
    /// from the latest <see cref="SupervisorStatePacket"/> in the shared room space, AND allows
    /// the MR user to physically grip and reposition the PC camera rig with Touch controllers
    /// (Grip trigger) or bare hands (Middle pinch / close Index pinch).
    /// </summary>
    public class SupervisorPresenceView : MonoBehaviour
    {
        [Tooltip("Hide the rig and beam if no supervisor update arrives within this many seconds.")]
        [SerializeField] private float _staleTimeout = 2.5f;
        [SerializeField] private float _proximityGrabRadius = 0.28f;
        [SerializeField] private float _rayGrabDistance = 5.0f;
        [SerializeField] private float _sendHz = 30f;
        [SerializeField] private float _pinchHoldMinStrength = 0.28f;
        [SerializeField] private float _handReleaseGraceSeconds = 0.22f;

        private enum GrabSource { None, Controller, Hand }

        private SupervisorDroneVisual _visual;
        private SupervisorStatePacket _latestState;
        private float _lastReceiveTime = float.NegativeInfinity;
        private bool _subscribed;

        private GrabSource _grabSource = GrabSource.None;
        private bool _isRayGrab;
        private OVRInput.Controller _activeController;
        private OVRHand _activeHand;
        private OVRHand _leftHand;
        private OVRHand _rightHand;
        private Transform _trackingSpace;

        private float _grabDistanceAlongRay;
        private Vector3 _grabLocalOffset;
        private Quaternion _grabRigInitialRot;
        private Quaternion _grabSourceInitialRot;
        private float _lastSendTime;
        private float _lastValidHandHoldTime;

        public static SupervisorPresenceView Instance { get; private set; }

        public bool AllowRigGrab { get; set; } = true;
        public bool IsRigGrabbed => _grabSource != GrabSource.None;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            _visual = new GameObject("SupervisorCameraRigHost").AddComponent<SupervisorDroneVisual>();
            _visual.SetGrabbable(true);
        }

        private void Start()
        {
            TrySubscribe();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_subscribed && QuestSender.Instance != null)
            {
                QuestSender.Instance.OnSupervisorStateReceived -= HandleSupervisorState;
            }
            if (_visual != null) Destroy(_visual.gameObject);
        }

        private void TrySubscribe()
        {
            if (_subscribed || QuestSender.Instance == null) return;
            QuestSender.Instance.OnSupervisorStateReceived += HandleSupervisorState;
            _subscribed = true;
        }

        private void HandleSupervisorState(SupervisorStatePacket state)
        {
            _latestState = state;
            _lastReceiveTime = Time.unscaledTime;
        }

        private void Update()
        {
            TrySubscribe();

            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            bool connected = QuestSender.Instance != null && QuestSender.Instance.IsConnected;
            bool fresh = Time.unscaledTime - _lastReceiveTime <= _staleTimeout;
            if (room == null || !connected || !fresh)
            {
                if (IsRigGrabbed) EndGrab(room, sendRelease: false);
                _visual.HideAll();
                return;
            }

            SupervisorStatePacket state = _latestState;
            _visual.SetColor(state.color);
            _visual.SetDroneVisible(state.DroneVisible);

            if (!state.DroneVisible && IsRigGrabbed)
            {
                EndGrab(room, sendRelease: true);
            }

            if (!AllowRigGrab && IsRigGrabbed)
            {
                EndGrab(room, sendRelease: true);
            }

            if (state.DroneVisible)
            {
                if (!IsRigGrabbed)
                {
                    _visual.SetDronePose(
                        SupervisorRoomSpace.LocalToWorldPoint(room, state.dronePosition),
                        SupervisorRoomSpace.LocalToWorldRotation(room, state.droneRotation));
                    if (AllowRigGrab) CheckForGrabStart();
                }
                else
                {
                    UpdateActiveGrab(room);
                }
            }

            _visual.SetBeam(
                state.BeamActive,
                SupervisorRoomSpace.LocalToWorldPoint(room, state.beamPoint),
                SupervisorRoomSpace.LocalToWorldDirection(room, state.beamNormal),
                state.beamTier >= 1 && state.beamTier <= 3 ? (BeamTier)state.beamTier : BeamTier.Point);
        }

        private void CheckForGrabStart()
        {
            if (!AllowRigGrab || WhiteboardDraggable.AnyWhiteboardGrabbed || _visual.RigTransform == null || _visual.GrabCollider == null)
            {
                return;
            }

            CacheTrackingAndHands();

            if (TryStartControllerGrab(OVRInput.Controller.RTouch)) return;
            if (TryStartControllerGrab(OVRInput.Controller.LTouch)) return;
            if (_rightHand != null && TryStartHandGrab(_rightHand)) return;
            if (_leftHand != null && TryStartHandGrab(_leftHand)) return;
        }

        private bool TryStartControllerGrab(OVRInput.Controller controller)
        {
            try
            {
                if (!OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger, controller)) return false;
                if (!TryGetControllerPose(controller, out Vector3 worldPos, out Quaternion worldRot)) return false;

                Transform rig = _visual.RigTransform;
                if (Vector3.Distance(worldPos, rig.position) <= _proximityGrabRadius)
                {
                    BeginGrab(GrabSource.Controller, false, controller, null, worldPos, worldRot, 0f);
                    return true;
                }

                Ray ray = new Ray(worldPos, worldRot * Vector3.forward);
                if (_visual.GrabCollider.Raycast(ray, out RaycastHit hit, _rayGrabDistance))
                {
                    BeginGrab(GrabSource.Controller, true, controller, null, worldPos, worldRot, hit.distance);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private bool TryStartHandGrab(OVRHand hand)
        {
            if (hand == null || !hand.IsTracked) return false;
            try
            {
                Transform handRef = hand.PointerPose != null ? hand.PointerPose : hand.transform;
                Vector3 worldPos = handRef.position;
                Quaternion worldRot = handRef.rotation;
                Transform rig = _visual.RigTransform;

                bool middlePinch = hand.GetFingerIsPinching(OVRHand.HandFinger.Middle);
                bool closeIndexPinch = hand.GetFingerIsPinching(OVRHand.HandFinger.Index) &&
                                       Vector3.Distance(worldPos, rig.position) <= _proximityGrabRadius;

                if (!middlePinch && !closeIndexPinch) return false;

                if (Vector3.Distance(worldPos, rig.position) <= _proximityGrabRadius)
                {
                    BeginGrab(GrabSource.Hand, false, OVRInput.Controller.None, hand, worldPos, worldRot, 0f);
                    return true;
                }

                if (middlePinch)
                {
                    Ray ray = new Ray(worldPos, worldRot * Vector3.forward);
                    if (_visual.GrabCollider.Raycast(ray, out RaycastHit hit, _rayGrabDistance))
                    {
                        BeginGrab(GrabSource.Hand, true, OVRInput.Controller.None, hand, worldPos, worldRot, hit.distance);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void BeginGrab(GrabSource source, bool isRayGrab, OVRInput.Controller controller, OVRHand hand, Vector3 sourcePos, Quaternion sourceRot, float rayDist)
        {
            _grabSource = source;
            _isRayGrab = isRayGrab;
            _activeController = controller;
            _activeHand = hand;
            _grabDistanceAlongRay = rayDist;
            _grabRigInitialRot = _visual.RigTransform.rotation;
            _grabSourceInitialRot = sourceRot;
            _grabLocalOffset = Quaternion.Inverse(sourceRot) * (_visual.RigTransform.position - sourcePos);
            _lastValidHandHoldTime = Time.unscaledTime;
            _visual.SetGrabbedHighlight(true);
        }

        private void UpdateActiveGrab(MRUKRoom room)
        {
            Vector3 sourcePos;
            Quaternion sourceRot;

            if (_grabSource == GrabSource.Controller)
            {
                try
                {
                    if (!OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, _activeController) ||
                        !TryGetControllerPose(_activeController, out sourcePos, out sourceRot))
                    {
                        EndGrab(room, sendRelease: true);
                        return;
                    }

                    if (_isRayGrab)
                    {
                        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, _activeController);
                        _grabDistanceAlongRay = Mathf.Clamp(_grabDistanceAlongRay + stick.y * Time.deltaTime * 1.5f, 0.35f, 8.0f);
                    }
                }
                catch
                {
                    EndGrab(room, sendRelease: true);
                    return;
                }
            }
            else
            {
                try
                {
                    if (_activeHand == null)
                    {
                        EndGrab(room, sendRelease: true);
                        return;
                    }

                    bool handTracked = _activeHand.IsTracked;
                    bool stillPinching = false;
                    if (handTracked)
                    {
                        stillPinching =
                            _activeHand.GetFingerIsPinching(OVRHand.HandFinger.Middle) ||
                            _activeHand.GetFingerPinchStrength(OVRHand.HandFinger.Middle) >= _pinchHoldMinStrength ||
                            (!_isRayGrab && (_activeHand.GetFingerIsPinching(OVRHand.HandFinger.Index) ||
                                             _activeHand.GetFingerPinchStrength(OVRHand.HandFinger.Index) >= _pinchHoldMinStrength));
                    }

                    if (handTracked && stillPinching)
                    {
                        _lastValidHandHoldTime = Time.unscaledTime;
                    }
                    else
                    {
                        // Grace period prevents accidental drops from brief hand-tracking occlusion or fast waving
                        if (Time.unscaledTime - _lastValidHandHoldTime >= _handReleaseGraceSeconds)
                        {
                            EndGrab(room, sendRelease: true);
                        }
                        return;
                    }

                    Transform handRef = _activeHand.PointerPose != null ? _activeHand.PointerPose : _activeHand.transform;
                    sourcePos = handRef.position;
                    sourceRot = handRef.rotation;
                }
                catch
                {
                    EndGrab(room, sendRelease: true);
                    return;
                }
            }

            Quaternion rotDelta = sourceRot * Quaternion.Inverse(_grabSourceInitialRot);
            Quaternion newRigRot = (rotDelta * _grabRigInitialRot).normalized;
            Vector3 newRigPos = _isRayGrab
                ? sourcePos + (sourceRot * Vector3.forward) * _grabDistanceAlongRay
                : sourcePos + sourceRot * _grabLocalOffset;

            _visual.SnapPoseImmediate(newRigPos, newRigRot);

            if (Time.unscaledTime - _lastSendTime >= 1f / Mathf.Max(1f, _sendHz))
            {
                _lastSendTime = Time.unscaledTime;
                SendRigPose(room, isGrabbed: true, newRigPos, newRigRot);
            }
        }

        private void EndGrab(MRUKRoom room, bool sendRelease)
        {
            if (sendRelease && _visual != null && _visual.RigTransform != null)
            {
                SendRigPose(room, isGrabbed: false, _visual.RigTransform.position, _visual.RigTransform.rotation);
            }

            _grabSource = GrabSource.None;
            _activeHand = null;
            _activeController = OVRInput.Controller.None;
            _visual?.SetGrabbedHighlight(false);
        }

        private static void SendRigPose(MRUKRoom room, bool isGrabbed, Vector3 worldPos, Quaternion worldRot)
        {
            if (QuestSender.Instance == null || !QuestSender.Instance.IsConnected) return;

            QuestSender.Instance.SendCameraRigPose(new CameraRigPosePacket
            {
                isGrabbed = isGrabbed ? (byte)1 : (byte)0,
                localPosition = SupervisorRoomSpace.WorldToLocalPoint(room, worldPos),
                localRotation = SupervisorRoomSpace.WorldToLocalRotation(room, worldRot)
            });
        }

        private bool TryGetControllerPose(OVRInput.Controller controller, out Vector3 worldPos, out Quaternion worldRot)
        {
            Vector3 localPos = OVRInput.GetLocalControllerPosition(controller);
            Quaternion localRot = OVRInput.GetLocalControllerRotation(controller);
            if (_trackingSpace != null)
            {
                worldPos = _trackingSpace.TransformPoint(localPos);
                worldRot = (_trackingSpace.rotation * localRot).normalized;
            }
            else
            {
                worldPos = localPos;
                worldRot = localRot.normalized;
            }
            return true;
        }

        private void CacheTrackingAndHands()
        {
            if (_trackingSpace == null)
            {
                var rig = FindAnyObjectByType<OVRCameraRig>();
                if (rig != null && rig.trackingSpace != null) _trackingSpace = rig.trackingSpace;
                else if (Camera.main != null && Camera.main.transform.parent != null) _trackingSpace = Camera.main.transform.parent;
            }

            if (_leftHand != null && _rightHand != null) return;
            foreach (var h in FindObjectsByType<OVRHand>())
            {
                if (h == null) continue;
                try
                {
                    if (h.GetHand() == OVRPlugin.Hand.HandLeft || h.gameObject.name.IndexOf("Left", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (_leftHand == null) _leftHand = h;
                    }
                    else if (h.GetHand() == OVRPlugin.Hand.HandRight || h.gameObject.name.IndexOf("Right", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (_rightHand == null) _rightHand = h;
                    }
                }
                catch { }
            }
        }
    }
}
