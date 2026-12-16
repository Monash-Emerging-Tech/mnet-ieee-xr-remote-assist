using System;
using MRUKSpectator.Markers;
using MRUKSpectator.Models;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Whiteboard;
using UnityEngine;
using UnityEngine.Rendering;

namespace MRUKSpectator.UI
{
    /// <summary>
    /// Renders clean dual-hand / controller laser pointers and hit dots on Quest
    /// only when aiming at far-interactable objects (uploaded 3D models, PC camera rig,
    /// shared whiteboard, or 3D drawing surfaces when Quest draw is enabled).
    /// </summary>
    public class QuestFarRayVisualizer : MonoBehaviour
    {
        public static QuestFarRayVisualizer Instance { get; private set; }

        [SerializeField] private float _maxRayDistance = 6.0f;

        private Transform _trackingSpace;
        private OVRHand _leftHand;
        private OVRHand _rightHand;

        private RayVisual _leftVisual;
        private RayVisual _rightVisual;
        private Shader _unlitShader;

        private class RayVisual
        {
            public LineRenderer Line;
            public Material LineMat;
            public GameObject Dot;
            public Material DotMat;

            public void SetVisible(bool visible)
            {
                if (Line != null && Line.enabled != visible) Line.enabled = visible;
                if (Dot != null && Dot.activeSelf != visible) Dot.SetActive(visible);
            }

            public void DestroyResources()
            {
                if (Line != null) UnityEngine.Object.Destroy(Line.gameObject);
                if (Dot != null) UnityEngine.Object.Destroy(Dot);
                if (LineMat != null) UnityEngine.Object.Destroy(LineMat);
                if (DotMat != null) UnityEngine.Object.Destroy(DotMat);
            }
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            Material resMat = Resources.Load<Material>("SpectatorBeamUnlit");
            _unlitShader = resMat != null
                ? resMat.shader
                : (Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit"));

            _leftVisual = CreateRayVisual("Left");
            _rightVisual = CreateRayVisual("Right");
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            _leftVisual?.DestroyResources();
            _rightVisual?.DestroyResources();
        }

        private RayVisual CreateRayVisual(string side)
        {
            GameObject lineGo = new GameObject($"QuestFarRay_{side}");
            LineRenderer line = lineGo.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = 0.0035f;
            line.endWidth = 0.0018f;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            Material lineMat = new Material(_unlitShader) { color = new Color(0f, 0.9f, 1f, 0.9f) };
            line.sharedMaterial = lineMat;
            line.enabled = false;

            GameObject dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dot.name = $"QuestFarRayDot_{side}";
            dot.transform.localScale = Vector3.one * 0.012f;
            if (dot.TryGetComponent(out Collider c)) Destroy(c);
            Material dotMat = new Material(_unlitShader) { color = new Color(0f, 0.95f, 1f, 1f) };
            if (dot.TryGetComponent(out MeshRenderer mr))
            {
                mr.sharedMaterial = dotMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            dot.SetActive(false);

            return new RayVisual { Line = line, LineMat = lineMat, Dot = dot, DotMat = dotMat };
        }

        private void LateUpdate()
        {
            if (QuestSettingsMenu.Instance != null && QuestSettingsMenu.Instance.IsOpen)
            {
                _leftVisual.SetVisible(false);
                _rightVisual.SetVisible(false);
                return;
            }

            CacheTrackingAndHands();
            UpdateChannel(OVRInput.Controller.LTouch, _leftHand, isRight: false, _leftVisual);
            UpdateChannel(OVRInput.Controller.RTouch, _rightHand, isRight: true, _rightVisual);
        }

        private void UpdateChannel(OVRInput.Controller controller, OVRHand hand, bool isRight, RayVisual visual)
        {
            if (!TryGetRay(controller, hand, out Ray ray, out bool actionHeld))
            {
                visual.SetVisible(false);
                return;
            }

            RaycastHit[] hits = Physics.RaycastAll(ray, _maxRayDistance, ~0, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            Vector3 bestPoint = Vector3.zero;
            Color bestColor = Color.clear;
            bool foundInteractable = false;

            bool allowRigGrab = SupervisorPresenceView.Instance == null || SupervisorPresenceView.Instance.AllowRigGrab;

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null || h.distance >= bestDist) continue;

                if (h.collider.GetComponentInParent<UploadedModelObject>() != null)
                {
                    bestDist = h.distance;
                    bestPoint = h.point;
                    bestColor = (actionHeld || UploadedModelObject.AnyModelGrabbed)
                        ? new Color(0.2f, 1f, 0.45f, 0.95f)
                        : new Color(0f, 0.9f, 1f, 0.9f);
                    foundInteractable = true;
                }
                else if (allowRigGrab && h.collider.GetComponentInParent<SupervisorDroneVisual>() != null)
                {
                    bestDist = h.distance;
                    bestPoint = h.point;
                    bestColor = actionHeld
                        ? new Color(1f, 0.72f, 0.15f, 0.95f)
                        : new Color(0f, 0.9f, 1f, 0.9f);
                    foundInteractable = true;
                }
                else if (h.collider.GetComponentInParent<SpectatorWhiteboard>() != null ||
                         h.collider.GetComponentInParent<WhiteboardDraggable>() != null)
                {
                    bestDist = h.distance;
                    bestPoint = h.point;
                    bestColor = actionHeld
                        ? new Color(0.85f, 0.96f, 1f, 0.98f)
                        : new Color(0.25f, 0.78f, 1f, 0.9f);
                    foundInteractable = true;
                }
            }

            if (!foundInteractable && isRight &&
                SpectatorAnnotationManager.Instance != null &&
                SpectatorAnnotationManager.Instance.QuestDrawEnabled)
            {
                bestColor = new Color(1f, 0.72f, 0.15f, 0.9f);
                if (Physics.Raycast(ray, out RaycastHit envHit, _maxRayDistance, ~0, QueryTriggerInteraction.Ignore))
                {
                    bestPoint = envHit.point;
                }
                else
                {
                    bestPoint = ray.GetPoint(1.5f);
                }
                foundInteractable = true;
            }

            if (!foundInteractable)
            {
                visual.SetVisible(false);
                return;
            }

            visual.SetVisible(true);
            visual.Line.SetPosition(0, ray.origin);
            visual.Line.SetPosition(1, bestPoint);
            visual.LineMat.color = bestColor;
            visual.Dot.transform.position = bestPoint;
            visual.DotMat.color = bestColor;
        }

        private bool TryGetRay(OVRInput.Controller controller, OVRHand hand, out Ray ray, out bool actionHeld)
        {
            ray = default;
            actionHeld = false;
#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                if (OVRInput.IsControllerConnected(controller) &&
                    OVRInput.GetControllerPositionTracked(controller))
                {
                    Vector3 lPos = OVRInput.GetLocalControllerPosition(controller);
                    Quaternion lRot = OVRInput.GetLocalControllerRotation(controller);
                    Vector3 wPos = _trackingSpace != null ? _trackingSpace.TransformPoint(lPos) : lPos;
                    Vector3 wDir = _trackingSpace != null ? _trackingSpace.TransformDirection(lRot * Vector3.forward) : (lRot * Vector3.forward);
                    ray = new Ray(wPos, wDir.normalized);
                    actionHeld = OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, controller) ||
                                 OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, controller);
                    return true;
                }

                if (hand != null && hand.IsTracked)
                {
                    Transform p = hand.PointerPose != null ? hand.PointerPose : hand.transform;
                    ray = new Ray(p.position, p.forward);
                    actionHeld = hand.GetFingerIsPinching(OVRHand.HandFinger.Index) ||
                                 hand.GetFingerIsPinching(OVRHand.HandFinger.Middle);
                    return true;
                }
            }
            catch { }
#endif
            return false;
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
    }
}
