using System;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using UnityEngine;

namespace MRUKSpectator.Models
{
    /// <summary>
    /// Grounded runtime 3D model synchronized across PC and Quest in MRUK room-local coordinates.
    /// Automatically centers the X/Z footprint and puts min.y at 0 so furniture rests flush on the floor,
    /// and supports Quest Touch grip or bare-hand middle pinch dragging + yaw rotation.
    /// </summary>
    public class UploadedModelObject : MonoBehaviour
    {
        public static UploadedModelObject ActiveGrabbedModel { get; private set; }
        public static bool AnyModelGrabbed => ActiveGrabbedModel != null;

        public string ModelId { get; private set; }
        public string ModelName { get; private set; }
        public byte Format { get; private set; }
        public Vector3 RoomLocalPosition { get; private set; }
        public Quaternion RoomLocalRotation { get; private set; } = Quaternion.identity;
        public float ModelScale { get; private set; } = 1.0f;
        public Vector3 RawBoundsSize { get; private set; } = Vector3.one * 0.5f;
        public Vector3 CurrentDimensions => RawBoundsSize * ModelScale;

        private Transform _visualRoot;
        private BoxCollider _boxCollider;
        private LineRenderer _selectionRing;
        private Material _ringMat;

        private enum GrabSource { None, Controller, Hand }
        private GrabSource _grabSource = GrabSource.None;
        private OVRInput.Controller _activeController;
        private OVRHand _activeHand;
        private OVRHand _leftHand;
        private OVRHand _rightHand;
        private Transform _trackingSpace;

        private float _grabPlaneLocalY;
        private Vector3 _grabOffsetLocal;
        private float _grabStartSourceYaw;
        private Quaternion _grabStartModelRot;
        private float _lastBroadcastTime;

        public void Initialize(ModelSpawnPacket packet, GameObject loadedVisual)
        {
            ModelId = packet.modelId;
            ModelName = string.IsNullOrEmpty(packet.modelName) ? "Model" : packet.modelName;
            Format = packet.format;
            RoomLocalPosition = packet.localPosition;
            RoomLocalRotation = packet.localRotation;
            ModelScale = packet.scale > 0.0001f ? packet.scale : 1.0f;

            if (_visualRoot != null)
            {
                Destroy(_visualRoot.gameObject);
            }

            GameObject visRootGo = new GameObject("VisualRoot");
            _visualRoot = visRootGo.transform;
            _visualRoot.SetParent(transform, false);

            if (loadedVisual != null)
            {
                // Keep loaded visual at world identity while measuring its unscaled bounds
                loadedVisual.transform.SetParent(null, false);
                loadedVisual.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                foreach (Collider c in loadedVisual.GetComponentsInChildren<Collider>(true))
                {
                    Destroy(c);
                }

                Bounds bounds = ComputeCombinedBounds(loadedVisual);
                RawBoundsSize = new Vector3(
                    Mathf.Max(0.05f, bounds.size.x),
                    Mathf.Max(0.05f, bounds.size.y),
                    Mathf.Max(0.05f, bounds.size.z));

                loadedVisual.transform.SetParent(_visualRoot, false);
                loadedVisual.transform.localPosition = new Vector3(-bounds.center.x, -bounds.min.y, -bounds.center.z);
            }

            _boxCollider = GetComponent<BoxCollider>();
            if (_boxCollider == null) _boxCollider = gameObject.AddComponent<BoxCollider>();
            _boxCollider.center = new Vector3(0f, RawBoundsSize.y * 0.5f, 0f);
            _boxCollider.size = RawBoundsSize;

            EnsureSelectionRing();
            transform.localScale = Vector3.one * ModelScale;
            SyncTransformToRoom();
        }

        public void SetSelected(bool selected)
        {
            if (_selectionRing != null)
            {
                _selectionRing.enabled = selected;
            }
        }

        public void ApplyRemotePose(ModelPosePacket pose)
        {
            if (_grabSource != GrabSource.None) return;
            RoomLocalPosition = pose.localPosition;
            RoomLocalRotation = pose.localRotation;
            ModelScale = Mathf.Clamp(pose.scale > 0.0001f ? pose.scale : 1.0f, 0.005f, 10f);
            transform.localScale = Vector3.one * ModelScale;
            SyncTransformToRoom();
        }

        public void SetRoomLocalPose(Vector3 localPos, Quaternion localRot, float scale, bool broadcast)
        {
            RoomLocalPosition = localPos;
            RoomLocalRotation = localRot.normalized;
            ModelScale = Mathf.Clamp(scale, 0.005f, 10f);
            transform.localScale = Vector3.one * ModelScale;
            SyncTransformToRoom();
            if (broadcast) BroadcastPose();
        }

        public void RotateYaw(float deltaDegrees, bool broadcast)
        {
            Quaternion delta = Quaternion.AngleAxis(deltaDegrees, Vector3.up);
            RoomLocalRotation = (delta * RoomLocalRotation).normalized;
            SyncTransformToRoom();
            if (broadcast) BroadcastPose();
        }

        public ModelPosePacket ToPosePacket()
        {
            return new ModelPosePacket
            {
                modelId = ModelId,
                localPosition = RoomLocalPosition,
                localRotation = RoomLocalRotation,
                scale = ModelScale
            };
        }

        private void Update()
        {
            HandleQuestGrab();
            SyncTransformToRoom();
        }

        private void OnDisable()
        {
            if (ActiveGrabbedModel == this) ActiveGrabbedModel = null;
            _grabSource = GrabSource.None;
        }

        private void OnDestroy()
        {
            if (ActiveGrabbedModel == this) ActiveGrabbedModel = null;
            if (_ringMat != null) Destroy(_ringMat);
        }

        private void SyncTransformToRoom()
        {
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            if (room != null)
            {
                transform.position = room.transform.TransformPoint(RoomLocalPosition);
                transform.rotation = (room.transform.rotation * RoomLocalRotation).normalized;
            }
            else
            {
                transform.localPosition = RoomLocalPosition;
                transform.localRotation = RoomLocalRotation.normalized;
            }
        }

        private void BroadcastPose()
        {
            ModelPosePacket packet = ToPosePacket();
            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                SpectatorServer.Instance.SendModelPose(packet);
            }
            else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
            {
                QuestSender.Instance.SendModelPose(packet);
            }
        }

        private void HandleQuestGrab()
        {
#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                CacheTrackingAndHands();

                if (_grabSource == GrabSource.None)
                {
                    if (AnyModelGrabbed) return;

                    if (TryStartControllerGrab(OVRInput.Controller.RTouch) ||
                        TryStartControllerGrab(OVRInput.Controller.LTouch))
                    {
                        return;
                    }

                    if (TryStartHandGrab(_rightHand) || TryStartHandGrab(_leftHand))
                    {
                        return;
                    }
                    return;
                }

                // Active grab update
                bool stillHeld = false;
                Vector3 srcPos = Vector3.zero;
                Quaternion srcRot = Quaternion.identity;

                if (_grabSource == GrabSource.Controller)
                {
                    stillHeld = OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, _activeController);
                    Vector3 lp = OVRInput.GetLocalControllerPosition(_activeController);
                    Quaternion lr = OVRInput.GetLocalControllerRotation(_activeController);
                    srcPos = _trackingSpace != null ? _trackingSpace.TransformPoint(lp) : lp;
                    srcRot = _trackingSpace != null ? _trackingSpace.rotation * lr : lr;
                }
                else if (_grabSource == GrabSource.Hand && _activeHand != null && _activeHand.IsTracked)
                {
                    stillHeld = _activeHand.GetFingerIsPinching(OVRHand.HandFinger.Middle);
                    Transform p = _activeHand.PointerPose != null ? _activeHand.PointerPose : _activeHand.transform;
                    srcPos = p.position;
                    srcRot = p.rotation;
                }

                if (!stillHeld)
                {
                    _grabSource = GrabSource.None;
                    if (ActiveGrabbedModel == this) ActiveGrabbedModel = null;
                    BroadcastPose();
                    return;
                }

                MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
                Vector3 localSrcPos = room != null ? room.transform.InverseTransformPoint(srcPos) : srcPos;
                Quaternion localSrcRot = room != null ? Quaternion.Inverse(room.transform.rotation) * srcRot : srcRot;
                Vector3 localDir = (localSrcRot * Vector3.forward).normalized;

                // Slide horizontally on the initial floor plane so furniture never floats or sinks
                Plane floorPlane = new Plane(Vector3.up, new Vector3(0f, _grabPlaneLocalY, 0f));
                if (floorPlane.Raycast(new Ray(localSrcPos, localDir), out float hitDist) && hitDist > 0.1f && hitDist < 8.0f)
                {
                    Vector3 target = localSrcPos + localDir * hitDist + _grabOffsetLocal;
                    RoomLocalPosition = new Vector3(target.x, _grabPlaneLocalY, target.z);
                }

                float curYaw = localSrcRot.eulerAngles.y;
                float deltaYaw = Mathf.DeltaAngle(_grabStartSourceYaw, curYaw);
                RoomLocalRotation = (Quaternion.AngleAxis(deltaYaw, Vector3.up) * _grabStartModelRot).normalized;

                if (Time.time - _lastBroadcastTime >= 0.05f)
                {
                    _lastBroadcastTime = Time.time;
                    BroadcastPose();
                }
            }
            catch { }
#endif
        }

        private bool TryStartControllerGrab(OVRInput.Controller controller)
        {
            if (!OVRInput.IsControllerConnected(controller) || !OVRInput.GetControllerPositionTracked(controller)) return false;
            if (!OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger, controller)) return false;

            Vector3 lp = OVRInput.GetLocalControllerPosition(controller);
            Quaternion lr = OVRInput.GetLocalControllerRotation(controller);
            Vector3 wPos = _trackingSpace != null ? _trackingSpace.TransformPoint(lp) : lp;
            Quaternion wRot = _trackingSpace != null ? _trackingSpace.rotation * lr : lr;
            Ray ray = new Ray(wPos, (wRot * Vector3.forward).normalized);

            if (_boxCollider != null && _boxCollider.Raycast(ray, out _, 4.0f))
            {
                BeginGrab(GrabSource.Controller, controller, null, wPos, wRot);
                return true;
            }
            return false;
        }

        private bool TryStartHandGrab(OVRHand hand)
        {
            if (hand == null || !hand.IsTracked) return false;
            if (!hand.GetFingerIsPinching(OVRHand.HandFinger.Middle)) return false;

            Transform p = hand.PointerPose != null ? hand.PointerPose : hand.transform;
            Ray ray = new Ray(p.position, p.forward);
            bool hitByRay = _boxCollider != null && _boxCollider.Raycast(ray, out _, 4.0f);
            bool nearTouch = _boxCollider != null && Vector3.Distance(_boxCollider.ClosestPoint(p.position), p.position) < 0.12f;

            if (hitByRay || nearTouch)
            {
                BeginGrab(GrabSource.Hand, OVRInput.Controller.None, hand, p.position, p.rotation);
                return true;
            }
            return false;
        }

        private void BeginGrab(GrabSource source, OVRInput.Controller controller, OVRHand hand, Vector3 wPos, Quaternion wRot)
        {
            _grabSource = source;
            _activeController = controller;
            _activeHand = hand;
            ActiveGrabbedModel = this;

            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            Vector3 localSrcPos = room != null ? room.transform.InverseTransformPoint(wPos) : wPos;
            Quaternion localSrcRot = room != null ? Quaternion.Inverse(room.transform.rotation) * wRot : wRot;
            Vector3 localDir = (localSrcRot * Vector3.forward).normalized;

            _grabPlaneLocalY = RoomLocalPosition.y;
            _grabStartSourceYaw = localSrcRot.eulerAngles.y;
            _grabStartModelRot = RoomLocalRotation;

            Plane floorPlane = new Plane(Vector3.up, new Vector3(0f, _grabPlaneLocalY, 0f));
            if (floorPlane.Raycast(new Ray(localSrcPos, localDir), out float hitDist) && hitDist > 0.05f && hitDist < 8.0f)
            {
                Vector3 hitPt = localSrcPos + localDir * hitDist;
                _grabOffsetLocal = new Vector3(RoomLocalPosition.x - hitPt.x, 0f, RoomLocalPosition.z - hitPt.z);
            }
            else
            {
                _grabOffsetLocal = Vector3.zero;
            }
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
                    if (h.GetHand() == OVRPlugin.Hand.HandLeft && _leftHand == null) _leftHand = h;
                    else if (h.GetHand() == OVRPlugin.Hand.HandRight && _rightHand == null) _rightHand = h;
                }
                catch { }
            }
        }

        private void EnsureSelectionRing()
        {
            if (_selectionRing != null) return;
            GameObject ringGo = new GameObject("SelectionRing");
            ringGo.transform.SetParent(transform, false);
            _selectionRing = ringGo.AddComponent<LineRenderer>();
            _selectionRing.useWorldSpace = false;
            _selectionRing.loop = true;
            _selectionRing.startWidth = 0.014f;
            _selectionRing.endWidth = 0.014f;
            _selectionRing.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            _ringMat = new Material(shader) { color = new Color(0.15f, 0.90f, 1f, 0.95f) };
            _selectionRing.sharedMaterial = _ringMat;

            float rx = Mathf.Max(0.20f, RawBoundsSize.x * 0.55f);
            float rz = Mathf.Max(0.20f, RawBoundsSize.z * 0.55f);
            const int segs = 32;
            _selectionRing.positionCount = segs;
            for (int i = 0; i < segs; i++)
            {
                float a = (i / (float)segs) * Mathf.PI * 2f;
                _selectionRing.SetPosition(i, new Vector3(Mathf.Cos(a) * rx, 0.01f, Mathf.Sin(a) * rz));
            }
            _selectionRing.enabled = false;
        }

        private static Bounds ComputeCombinedBounds(GameObject root)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                return new Bounds(Vector3.zero, Vector3.one * 0.5f);
            }

            Bounds combined = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                combined.Encapsulate(renderers[i].bounds);
            }
            return combined;
        }
    }
}
