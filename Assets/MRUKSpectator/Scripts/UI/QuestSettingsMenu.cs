using System;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Markers;
using MRUKSpectator.Models;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Whiteboard;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.UI
{
    /// <summary>
    /// Quest-side floating world-space settings menu toggled with Left Menu/Y button (or F3 in Editor).
    /// Supports scrollable layout, simultaneous left/right Touch controllers and bare hands,
    /// far pointer rays with drag-to-scroll, and direct near-tap finger pokes.
    /// </summary>
    public class QuestSettingsMenu : MonoBehaviour
    {
        public static QuestSettingsMenu Instance { get; private set; }

        public bool IsOpen { get; private set; }
        public bool RoomOutlinesVisible { get; private set; } = true;
        public bool HandOverlaysVisible { get; private set; } = true;
        public bool ControllerOverlaysVisible { get; private set; } = false;

        private const float PanelWidth = 380f;
        private const float PanelHeight = 450f;
        private const float ViewportFallbackHeight = 310f;
        private const float ScrollStepPx = 110f;

        private GameObject _menuRoot;
        private RectTransform _menuRt;
        private RectTransform _viewportRt;
        private RectTransform _scrollContentRt;
        private RectTransform _scrollThumbRt;
        private float _scrollOffset;
        private Text _statusText;
        private Material _pointerMat;
        private Font _uiFont;

        private Transform _trackingSpace;
        private OVRHand _leftHand;
        private OVRHand _rightHand;
        private OVRSkeleton _leftSkeleton;
        private OVRSkeleton _rightSkeleton;

        private HandChannel _leftChannel;
        private HandChannel _rightChannel;

        private class MenuItem
        {
            public RectTransform RectTransform;
            public BoxCollider Collider;
            public Image Background;
            public Text Label;
            public Action OnClick;
            public Func<string> GetLabel;
            public Func<bool> GetActive;
            public bool IsScrollable;
        }

        private class HandChannel
        {
            public string Name;
            public OVRInput.Controller Controller;
            public LineRenderer PointerLine;
            public RectTransform PokeCursorRt;
            public Image PokeCursorImg;

            // Far-ray state
            public bool WasPressed;
            public bool IsDraggingScroll;
            public float PressStartLocalY;
            public float LastDragLocalY;
            public int PressItemIdx = -1;

            // Near-tap state
            public bool IsTouching;
            public bool TouchDraggingScroll;
            public float TouchStartLocalY;
            public float LastTouchLocalY;
            public int TouchItemIdx = -1;
            public float LastTapTime = float.NegativeInfinity;

            public void ResetState()
            {
                WasPressed = false;
                IsDraggingScroll = false;
                PressItemIdx = -1;
                IsTouching = false;
                TouchDraggingScroll = false;
                TouchItemIdx = -1;
                if (PointerLine != null) PointerLine.enabled = false;
                if (PokeCursorRt != null && PokeCursorRt.gameObject.activeSelf)
                {
                    PokeCursorRt.gameObject.SetActive(false);
                }
            }
        }

        private readonly List<MenuItem> _items = new();
        private readonly Color _btnNormal = new(0.14f, 0.18f, 0.25f, 0.96f);
        private readonly Color _btnActive = new(0.12f, 0.48f, 0.72f, 0.98f);
        private readonly Color _btnHover = new(0.24f, 0.34f, 0.46f, 0.98f);
        private readonly Color _btnPressed = new(0.28f, 0.58f, 0.80f, 1.0f);

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            BuildWorldMenu();
            _menuRoot.SetActive(false);
        }

        private void Start()
        {
            ApplyControllerOverlayVisibility();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_leftChannel?.PointerLine != null) Destroy(_leftChannel.PointerLine.gameObject);
            if (_rightChannel?.PointerLine != null) Destroy(_rightChannel.PointerLine.gameObject);
            if (_menuRoot != null) Destroy(_menuRoot);
            if (_pointerMat != null) Destroy(_pointerMat);
        }

        public void ToggleMenu()
        {
            SetMenuOpen(!IsOpen);
        }

        public void SetMenuOpen(bool open)
        {
            IsOpen = open;
            if (_menuRoot != null)
            {
                if (open) PositionInFrontOfHead();
                _menuRoot.SetActive(open);
                if (open)
                {
                    RebuildScrollLayout();
                    ApplyScroll(_scrollOffset);
                }
            }

            if (!open)
            {
                _leftChannel?.ResetState();
                _rightChannel?.ResetState();
            }
        }

        private void Update()
        {
            CheckToggleInput();
            if (!IsOpen) return;

            RefreshLabels();
            UpdatePointerInteraction();
        }

        private void CheckToggleInput()
        {
            bool toggle = false;
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.f3Key.wasPressedThisFrame)
            {
                toggle = true;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                if (!toggle && Input.GetKeyDown(KeyCode.F3)) toggle = true;
            }
            catch (InvalidOperationException) { }
#endif
#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                if (OVRInput.GetDown(OVRInput.Button.Start) ||
                    OVRInput.GetDown(OVRInput.Button.Four, OVRInput.Controller.LTouch))
                {
                    toggle = true;
                }
            }
            catch { }
#endif
            if (toggle) ToggleMenu();
        }

        private void PositionInFrontOfHead()
        {
            Camera cam = Camera.main;
            if (cam == null) return;

            Vector3 flatForward = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.01f) flatForward = cam.transform.forward;
            flatForward.Normalize();

            Vector3 pos = cam.transform.position + flatForward * 0.48f + Vector3.down * 0.05f;
            Quaternion rot = Quaternion.LookRotation(flatForward, Vector3.up);
            _menuRoot.transform.SetPositionAndRotation(pos, rot);
        }

        private void RefreshLabels()
        {
            if (_statusText != null)
            {
                var sender = QuestSender.Instance;
                if (sender != null && sender.IsConnected)
                {
                    string ip = string.IsNullOrEmpty(sender.TargetServerIp) ? "LAN" : sender.TargetServerIp;
                    _statusText.text = $"Connected ({ip}) | Markers: {SpectatorMarkerManager.Instance?.MarkerCount ?? 0}";
                }
                else
                {
                    _statusText.text = sender != null ? sender.StatusMessage : "Searching for PC...";
                }
            }

            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item.Label != null && item.GetLabel != null)
                {
                    item.Label.text = item.GetLabel();
                }
            }
        }

        private void UpdatePointerInteraction()
        {
            if (_menuRoot == null) return;
            CacheTrackingAndHands();

#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                UpdateThumbstickScroll(OVRInput.Controller.LTouch);
                UpdateThumbstickScroll(OVRInput.Controller.RTouch);
            }
            catch { }
#endif

            ProcessChannel(_leftChannel, _leftHand, _leftSkeleton, out int leftHover, out int leftPressed);
            ProcessChannel(_rightChannel, _rightHand, _rightSkeleton, out int rightHover, out int rightPressed);
            UpdateButtonColors(leftHover, rightHover, leftPressed, rightPressed);
        }

        private void UpdateThumbstickScroll(OVRInput.Controller controller)
        {
            if (!OVRInput.IsControllerConnected(controller)) return;
            float stickY = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, controller).y;
            if (Mathf.Abs(stickY) > 0.2f)
            {
                ApplyScroll(_scrollOffset - stickY * 340f * Time.deltaTime);
            }
        }

        private void ProcessChannel(HandChannel channel, OVRHand hand, OVRSkeleton skeleton, out int hoveredIdx, out int pressedIdx)
        {
            hoveredIdx = -1;
            pressedIdx = -1;
            if (channel == null) return;

            if (TryGetPokePoint(channel.Controller, hand, skeleton, out Vector3 pokeWorldPos))
            {
                Vector3 localPt = _menuRoot.transform.InverseTransformPoint(pokeWorldPos);
                bool inProximity = localPt.z >= -120f && localPt.z <= 40f &&
                                   Mathf.Abs(localPt.x) <= 215f && Mathf.Abs(localPt.y) <= 250f;

                if (inProximity)
                {
                    if (channel.PointerLine != null) channel.PointerLine.enabled = false;
                    channel.WasPressed = false;
                    channel.IsDraggingScroll = false;
                    channel.PressItemIdx = -1;

                    Vector2 local2D = new Vector2(localPt.x, localPt.y);
                    bool inViewport = IsMenuLocalPointInViewport(local2D);
                    hoveredIdx = FindItemAtMenuLocalPoint(local2D, inViewport);

                    UpdatePokeCursor(channel, localPt, hoveredIdx >= 0);

                    if (!channel.IsTouching && localPt.z >= -14f && localPt.z <= 40f &&
                        (Time.unscaledTime - channel.LastTapTime) > 0.20f)
                    {
                        channel.IsTouching = true;
                        channel.TouchDraggingScroll = false;
                        channel.TouchStartLocalY = localPt.y;
                        channel.LastTouchLocalY = localPt.y;
                        channel.TouchItemIdx = hoveredIdx;

                        if (hoveredIdx >= 0 && !_items[hoveredIdx].IsScrollable)
                        {
                            InvokeMenuItem(hoveredIdx);
                            channel.LastTapTime = Time.unscaledTime;
                            channel.TouchItemIdx = -1;
                        }
                    }

                    if (channel.IsTouching)
                    {
                        if (inViewport && Mathf.Abs(localPt.y - channel.TouchStartLocalY) > 16f)
                        {
                            channel.TouchDraggingScroll = true;
                        }
                        if (channel.TouchDraggingScroll)
                        {
                            ApplyScroll(_scrollOffset + (localPt.y - channel.LastTouchLocalY));
                            channel.LastTouchLocalY = localPt.y;
                        }
                        else if (channel.TouchItemIdx >= 0)
                        {
                            pressedIdx = channel.TouchItemIdx;
                        }

                        if (localPt.z < -26f)
                        {
                            if (!channel.TouchDraggingScroll && channel.TouchItemIdx >= 0 && channel.TouchItemIdx == hoveredIdx)
                            {
                                InvokeMenuItem(channel.TouchItemIdx);
                                channel.LastTapTime = Time.unscaledTime;
                            }
                            channel.IsTouching = false;
                            channel.TouchDraggingScroll = false;
                            channel.TouchItemIdx = -1;
                        }
                    }

                    return;
                }
            }

            if (channel.PokeCursorRt != null && channel.PokeCursorRt.gameObject.activeSelf)
            {
                channel.PokeCursorRt.gameObject.SetActive(false);
            }
            channel.IsTouching = false;
            channel.TouchDraggingScroll = false;
            channel.TouchItemIdx = -1;

            // Fallback to far-ray pointer when not near the menu surface
            if (!TryGetChannelRay(channel.Controller, hand, out Ray ray, out bool isPressed))
            {
                channel.ResetState();
                return;
            }

            Plane menuPlane = new Plane(-_menuRoot.transform.forward, _menuRoot.transform.position);
            if (!menuPlane.Raycast(ray, out float enter) || enter <= 0f || enter > 3.0f)
            {
                channel.ResetState();
                return;
            }

            Vector3 hitWorld = ray.GetPoint(enter);
            Vector3 hitLocal3D = _menuRoot.transform.InverseTransformPoint(hitWorld);
            if (Mathf.Abs(hitLocal3D.x) > 320f || Mathf.Abs(hitLocal3D.y) > 320f)
            {
                channel.ResetState();
                return;
            }

            Vector2 hitLocal = new Vector2(hitLocal3D.x, hitLocal3D.y);
            bool rayInViewport = IsMenuLocalPointInViewport(hitLocal);
            hoveredIdx = FindItemAtMenuLocalPoint(hitLocal, rayInViewport);

            if (channel.PointerLine != null)
            {
                channel.PointerLine.enabled = true;
                channel.PointerLine.SetPosition(0, ray.origin);
                channel.PointerLine.SetPosition(1, hitWorld);
            }

            bool pressDown = isPressed && !channel.WasPressed;
            bool pressUp = !isPressed && channel.WasPressed;

            if (pressDown)
            {
                channel.IsDraggingScroll = false;
                channel.PressStartLocalY = hitLocal.y;
                channel.LastDragLocalY = hitLocal.y;
                channel.PressItemIdx = hoveredIdx;

                if (hoveredIdx >= 0 && !_items[hoveredIdx].IsScrollable)
                {
                    InvokeMenuItem(hoveredIdx);
                    channel.PressItemIdx = -1;
                }
            }
            else if (isPressed && channel.WasPressed)
            {
                if (rayInViewport && Mathf.Abs(hitLocal.y - channel.PressStartLocalY) > 14f)
                {
                    channel.IsDraggingScroll = true;
                }
                if (channel.IsDraggingScroll)
                {
                    ApplyScroll(_scrollOffset + (hitLocal.y - channel.LastDragLocalY));
                    channel.LastDragLocalY = hitLocal.y;
                }
                else if (channel.PressItemIdx >= 0)
                {
                    pressedIdx = channel.PressItemIdx;
                }
            }
            else if (pressUp)
            {
                if (!channel.IsDraggingScroll && channel.PressItemIdx >= 0 && channel.PressItemIdx == hoveredIdx)
                {
                    InvokeMenuItem(channel.PressItemIdx);
                }
                channel.IsDraggingScroll = false;
                channel.PressItemIdx = -1;
            }

            channel.WasPressed = isPressed;
        }

        private void InvokeMenuItem(int index)
        {
            if (index < 0 || index >= _items.Count) return;
            _items[index].OnClick?.Invoke();
            RefreshLabels();
        }

        private void UpdatePokeCursor(HandChannel channel, Vector3 localPt, bool overItem)
        {
            if (channel.PokeCursorRt == null || channel.PokeCursorImg == null) return;
            if (!channel.PokeCursorRt.gameObject.activeSelf)
            {
                channel.PokeCursorRt.gameObject.SetActive(true);
            }

            channel.PokeCursorRt.anchoredPosition = new Vector2(localPt.x, localPt.y);
            float t = Mathf.InverseLerp(-120f, 0f, localPt.z);
            float scale = Mathf.Lerp(1.35f, 0.75f, t);
            channel.PokeCursorRt.localScale = new Vector3(scale, scale, 1f);
            channel.PokeCursorImg.color = channel.IsTouching
                ? Color.white
                : (overItem ? new Color(0.2f, 0.95f, 1f, 0.95f) : new Color(0.8f, 0.92f, 1f, 0.65f));
        }

        private void UpdateButtonColors(int leftHover, int rightHover, int leftPressed, int rightPressed)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Background == null) continue;
                bool active = _items[i].GetActive != null && _items[i].GetActive();
                bool isPressed = i == leftPressed || i == rightPressed;
                bool isHovered = i == leftHover || i == rightHover;
                _items[i].Background.color = isPressed
                    ? _btnPressed
                    : (isHovered ? _btnHover : (active ? _btnActive : _btnNormal));
            }
        }

        private bool IsMenuLocalPointInViewport(Vector2 menuLocalPt)
        {
            if (_viewportRt == null || _menuRoot == null) return false;
            Vector3 worldPt = _menuRoot.transform.TransformPoint(new Vector3(menuLocalPt.x, menuLocalPt.y, 0f));
            Vector3 vpLocal = _viewportRt.InverseTransformPoint(worldPt);
            return _viewportRt.rect.Contains(new Vector2(vpLocal.x, vpLocal.y));
        }

        private int FindItemAtMenuLocalPoint(Vector2 menuLocalPt, bool inViewport)
        {
            Vector3 worldPt = _menuRoot.transform.TransformPoint(new Vector3(menuLocalPt.x, menuLocalPt.y, 0f));
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item.RectTransform == null) continue;
                if (item.IsScrollable && !inViewport) continue;

                Vector3 itemLocal = item.RectTransform.InverseTransformPoint(worldPt);
                if (item.RectTransform.rect.Contains(new Vector2(itemLocal.x, itemLocal.y)))
                {
                    return i;
                }
            }
            return -1;
        }

        private bool TryGetPokePoint(OVRInput.Controller controller, OVRHand hand, OVRSkeleton skeleton, out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                if (hand != null && hand.IsTracked)
                {
                    if (skeleton != null && skeleton.IsDataValid && skeleton.Bones != null)
                    {
                        for (int i = 0; i < skeleton.Bones.Count; i++)
                        {
                            OVRBone bone = skeleton.Bones[i];
                            if (bone != null && bone.Transform != null &&
                                (bone.Id == OVRSkeleton.BoneId.Hand_IndexTip ||
                                 bone.Id == OVRSkeleton.BoneId.XRHand_IndexTip))
                            {
                                worldPos = bone.Transform.position;
                                return true;
                            }
                        }
                    }

                    Transform fallback = hand.PointerPose != null ? hand.PointerPose : hand.transform;
                    worldPos = fallback.position;
                    return true;
                }

                if (OVRInput.IsControllerConnected(controller) &&
                    OVRInput.GetControllerPositionTracked(controller))
                {
                    Vector3 lPos = OVRInput.GetLocalControllerPosition(controller);
                    Quaternion lRot = OVRInput.GetLocalControllerRotation(controller);
                    Vector3 wPos = _trackingSpace != null ? _trackingSpace.TransformPoint(lPos) : lPos;
                    Vector3 wDir = _trackingSpace != null ? _trackingSpace.TransformDirection(lRot * Vector3.forward) : (lRot * Vector3.forward);
                    worldPos = wPos + wDir.normalized * 0.04f;
                    return true;
                }
            }
            catch { }
#endif
            return false;
        }

        private bool TryGetChannelRay(OVRInput.Controller controller, OVRHand hand, out Ray ray, out bool isPressed)
        {
            ray = default;
            isPressed = false;
#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                if (OVRInput.IsControllerConnected(controller) &&
                    OVRInput.GetControllerPositionTracked(controller))
                {
                    ray = GetControllerRay(controller);
                    isPressed = OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, controller);
                    return true;
                }

                if (hand != null && hand.IsTracked)
                {
                    Transform p = hand.PointerPose != null ? hand.PointerPose : hand.transform;
                    ray = new Ray(p.position, p.forward);
                    isPressed = hand.GetFingerIsPinching(OVRHand.HandFinger.Index);
                    return true;
                }
            }
            catch { }
#endif
            return false;
        }

        private Ray GetControllerRay(OVRInput.Controller controller)
        {
            Vector3 lPos = OVRInput.GetLocalControllerPosition(controller);
            Quaternion lRot = OVRInput.GetLocalControllerRotation(controller);
            Vector3 wPos = _trackingSpace != null ? _trackingSpace.TransformPoint(lPos) : lPos;
            Vector3 wDir = _trackingSpace != null ? _trackingSpace.TransformDirection(lRot * Vector3.forward) : (lRot * Vector3.forward);
            return new Ray(wPos, wDir.normalized);
        }

        private void CacheTrackingAndHands()
        {
            if (_trackingSpace == null)
            {
                var rig = FindAnyObjectByType<OVRCameraRig>();
                if (rig != null && rig.trackingSpace != null) _trackingSpace = rig.trackingSpace;
                else if (Camera.main != null && Camera.main.transform.parent != null) _trackingSpace = Camera.main.transform.parent;
            }

            if (_leftHand != null && _rightHand != null && _leftSkeleton != null && _rightSkeleton != null) return;
            foreach (var h in FindObjectsByType<OVRHand>())
            {
                if (h == null) continue;
                try
                {
                    if (h.GetHand() == OVRPlugin.Hand.HandLeft)
                    {
                        if (_leftHand == null) _leftHand = h;
                        if (_leftSkeleton == null) _leftSkeleton = h.GetComponent<OVRSkeleton>() ?? h.GetComponentInChildren<OVRSkeleton>(true);
                    }
                    else if (h.GetHand() == OVRPlugin.Hand.HandRight)
                    {
                        if (_rightHand == null) _rightHand = h;
                        if (_rightSkeleton == null) _rightSkeleton = h.GetComponent<OVRSkeleton>() ?? h.GetComponentInChildren<OVRSkeleton>(true);
                    }
                }
                catch { }
            }
        }

        private void ToggleRoomOutlines()
        {
            RoomOutlinesVisible = !RoomOutlinesVisible;
            var effectMeshes = FindObjectsByType<EffectMesh>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var em in effectMeshes)
            {
                if (em == null || em.gameObject.name == "FurnitureOccluder") continue;

                // Ensure EffectMesh won't re-show walls or ceilings if anchors reload
                em.HideMesh = !RoomOutlinesVisible;

                // EffectMesh spawns room/wall/ceiling meshes under MRUKAnchor children, not under em.transform
                foreach (var kv in em.EffectMeshObjects)
                {
                    GameObject go = kv.Value.effectMeshGO;
                    if (go == null) continue;
                    var renderers = go.GetComponentsInChildren<Renderer>(true);
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        if (renderers[i] != null) renderers[i].enabled = RoomOutlinesVisible;
                    }
                }

                var childRenderers = em.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < childRenderers.Length; i++)
                {
                    if (childRenderers[i] != null) childRenderers[i].enabled = RoomOutlinesVisible;
                }
            }
        }

        private void ToggleHandOverlays()
        {
            HandOverlaysVisible = !HandOverlaysVisible;
            ApplyHandOverlayVisibility();
        }

        private void ToggleControllerOverlays()
        {
            ControllerOverlaysVisible = !ControllerOverlaysVisible;
            ApplyControllerOverlayVisibility();
        }

        private void ApplyControllerOverlayVisibility()
        {
            var helpers = FindObjectsByType<OVRControllerHelper>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < helpers.Length; i++)
            {
                OVRControllerHelper helper = helpers[i];
                if (helper == null) continue;
                helper.enabled = ControllerOverlaysVisible;
                SetChildRenderersEnabled(helper.gameObject, ControllerOverlaysVisible);
            }
        }

        private void ApplyHandOverlayVisibility()
        {
            // Disable OVRMeshRenderer/OVRSkeletonRenderer components so their Update() loops
            // do not re-enable SkinnedMeshRenderer every frame, while keeping OVRHand & OVRSkeleton active.
            var meshRenderers = FindObjectsByType<OVRMeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < meshRenderers.Length; i++)
            {
                OVRMeshRenderer mr = meshRenderers[i];
                if (mr == null) continue;
                mr.enabled = HandOverlaysVisible;
                SetChildRenderersEnabled(mr.gameObject, HandOverlaysVisible);
            }

            var skelRenderers = FindObjectsByType<OVRSkeletonRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < skelRenderers.Length; i++)
            {
                OVRSkeletonRenderer sr = skelRenderers[i];
                if (sr == null) continue;
                sr.enabled = HandOverlaysVisible;
                SetChildRenderersEnabled(sr.gameObject, HandOverlaysVisible);
            }

            var hands = FindObjectsByType<OVRHand>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < hands.Length; i++)
            {
                OVRHand hand = hands[i];
                if (hand == null || hand.gameObject.name == "[BuildingBlock] Real Hands") continue;
                SetChildRenderersEnabled(hand.gameObject, HandOverlaysVisible);
            }
        }

        private static void SetChildRenderersEnabled(GameObject root, bool visible)
        {
            if (root == null) return;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null) renderers[i].enabled = visible;
            }
        }

        private void RebuildScrollLayout()
        {
            if (_menuRt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(_menuRt);
            if (_scrollContentRt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(_scrollContentRt);
        }

        private void ApplyScroll(float newOffset)
        {
            if (_scrollContentRt == null || _viewportRt == null) return;

            float viewportHeight = _viewportRt.rect.height > 1f ? _viewportRt.rect.height : ViewportFallbackHeight;
            float contentHeight = Mathf.Max(_scrollContentRt.rect.height, LayoutUtility.GetPreferredHeight(_scrollContentRt));
            float maxScroll = Mathf.Max(0f, contentHeight - viewportHeight);

            _scrollOffset = Mathf.Clamp(newOffset, 0f, maxScroll);
            _scrollContentRt.anchoredPosition = new Vector2(0f, _scrollOffset);

            if (_scrollThumbRt == null) return;
            if (maxScroll <= 0.5f || contentHeight <= 1f)
            {
                _scrollThumbRt.sizeDelta = new Vector2(0f, viewportHeight);
                _scrollThumbRt.anchoredPosition = Vector2.zero;
            }
            else
            {
                float thumbHeight = Mathf.Clamp(viewportHeight * (viewportHeight / contentHeight), 28f, viewportHeight);
                float ratio = _scrollOffset / maxScroll;
                _scrollThumbRt.sizeDelta = new Vector2(0f, thumbHeight);
                _scrollThumbRt.anchoredPosition = new Vector2(0f, -ratio * (viewportHeight - thumbHeight));
            }
        }

        private void BuildWorldMenu()
        {
            _uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_uiFont == null) _uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");

            _menuRoot = new GameObject("QuestSettingsMenuCanvas");
            Canvas canvas = _menuRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 50;

            _menuRt = _menuRoot.GetComponent<RectTransform>();
            _menuRt.sizeDelta = new Vector2(PanelWidth, PanelHeight);
            _menuRt.localScale = new Vector3(0.001f, 0.001f, 0.001f);

            Image bg = _menuRoot.AddComponent<Image>();
            bg.color = new Color(0.06f, 0.08f, 0.12f, 0.94f);

            Outline outline = _menuRoot.AddComponent<Outline>();
            outline.effectColor = new Color(0.15f, 0.72f, 0.92f, 0.65f);
            outline.effectDistance = new Vector2(2f, -2f);

            VerticalLayoutGroup vlg = _menuRoot.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(16, 16, 14, 14);
            vlg.spacing = 8;
            vlg.childControlWidth = true;
            vlg.childControlHeight = false;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            CreateText(_menuRoot.transform, "MenuTitle", "MNET Assist — MR Menu", 18, FontStyle.Bold, Color.white, 24f);
            _statusText = CreateText(_menuRoot.transform, "MenuStatus", "Searching for PC...", 12, FontStyle.Normal, new Color(0.70f, 0.85f, 0.95f, 1f), 18f);

            // Clipped scrollable viewport
            GameObject viewportGo = new GameObject("Viewport");
            viewportGo.transform.SetParent(_menuRoot.transform, false);
            _viewportRt = viewportGo.AddComponent<RectTransform>();
            LayoutElement vpLe = viewportGo.AddComponent<LayoutElement>();
            vpLe.preferredHeight = ViewportFallbackHeight;
            vpLe.flexibleHeight = 1f;
            viewportGo.AddComponent<RectMask2D>();

            // Scroll content container (inset 12px on the right for scrollbar clearance)
            GameObject contentGo = new GameObject("ScrollContent");
            contentGo.transform.SetParent(viewportGo.transform, false);
            _scrollContentRt = contentGo.AddComponent<RectTransform>();
            _scrollContentRt.anchorMin = new Vector2(0f, 1f);
            _scrollContentRt.anchorMax = new Vector2(1f, 1f);
            _scrollContentRt.pivot = new Vector2(0.5f, 1f);
            _scrollContentRt.offsetMin = Vector2.zero;
            _scrollContentRt.offsetMax = new Vector2(-12f, 0f);

            VerticalLayoutGroup contentVlg = contentGo.AddComponent<VerticalLayoutGroup>();
            contentVlg.padding = new RectOffset(0, 0, 2, 2);
            contentVlg.spacing = 8;
            contentVlg.childControlWidth = true;
            contentVlg.childControlHeight = false;
            contentVlg.childForceExpandWidth = true;
            contentVlg.childForceExpandHeight = false;

            ContentSizeFitter csf = contentGo.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Visual scrollbar track & thumb
            GameObject trackGo = new GameObject("ScrollbarTrack");
            trackGo.transform.SetParent(viewportGo.transform, false);
            RectTransform trackRt = trackGo.AddComponent<RectTransform>();
            trackRt.anchorMin = new Vector2(1f, 0f);
            trackRt.anchorMax = new Vector2(1f, 1f);
            trackRt.pivot = new Vector2(1f, 0.5f);
            trackRt.anchoredPosition = Vector2.zero;
            trackRt.sizeDelta = new Vector2(6f, 0f);
            Image trackImg = trackGo.AddComponent<Image>();
            trackImg.color = new Color(1f, 1f, 1f, 0.12f);
            trackImg.raycastTarget = false;

            GameObject thumbGo = new GameObject("ScrollbarThumb");
            thumbGo.transform.SetParent(trackGo.transform, false);
            _scrollThumbRt = thumbGo.AddComponent<RectTransform>();
            _scrollThumbRt.anchorMin = new Vector2(0f, 1f);
            _scrollThumbRt.anchorMax = new Vector2(1f, 1f);
            _scrollThumbRt.pivot = new Vector2(0.5f, 1f);
            _scrollThumbRt.anchoredPosition = Vector2.zero;
            _scrollThumbRt.sizeDelta = new Vector2(0f, 100f);
            Image thumbImg = thumbGo.AddComponent<Image>();
            thumbImg.color = new Color(0.15f, 0.72f, 0.92f, 0.85f);
            thumbImg.raycastTarget = false;

            // Scrollable menu buttons
            AddMenuButton(contentGo.transform, "MicBtn", true, 42f, 334f,
                () => SpectatorVoiceChat.Instance == null || SpectatorVoiceChat.Instance.IsMuted ? "Mic: MUTED (Tap to Talk)" : "Mic: LIVE (Tap to Mute)",
                () => SpectatorVoiceChat.Instance != null && !SpectatorVoiceChat.Instance.IsMuted,
                () => SpectatorVoiceChat.Instance?.ToggleMute());

            AddMenuButton(contentGo.transform, "RigGrabBtn", true, 42f, 334f,
                () => (SupervisorPresenceView.Instance == null || SupervisorPresenceView.Instance.AllowRigGrab) ? "PC Rig Grab: ENABLED" : "PC Rig Grab: LOCKED",
                () => SupervisorPresenceView.Instance == null || SupervisorPresenceView.Instance.AllowRigGrab,
                () => { if (SupervisorPresenceView.Instance != null) SupervisorPresenceView.Instance.AllowRigGrab = !SupervisorPresenceView.Instance.AllowRigGrab; });

            AddMenuButton(contentGo.transform, "WhiteboardBtn", true, 42f, 334f,
                () => (SpectatorWhiteboard.Instance == null || SpectatorWhiteboard.Instance.IsBoardVisible) ? "Whiteboard: SHOWN" : "Whiteboard: HIDDEN",
                () => SpectatorWhiteboard.Instance == null || SpectatorWhiteboard.Instance.IsBoardVisible,
                () => SpectatorWhiteboard.Instance?.ToggleVisibility(true));

            AddMenuButton(contentGo.transform, "OutlinesBtn", true, 42f, 334f,
                () => RoomOutlinesVisible ? "Room Outlines: ON" : "Room Outlines: OFF",
                () => RoomOutlinesVisible,
                ToggleRoomOutlines);

            AddMenuButton(contentGo.transform, "HandOverlaysBtn", true, 42f, 334f,
                () => HandOverlaysVisible ? "Hand Overlays: ON" : "Hand Overlays: OFF",
                () => HandOverlaysVisible,
                ToggleHandOverlays);

            AddMenuButton(contentGo.transform, "ControllerOverlaysBtn", true, 42f, 334f,
                () => ControllerOverlaysVisible ? "Controller Overlay: ON" : "Controller Overlay: OFF",
                () => ControllerOverlaysVisible,
                ToggleControllerOverlays);

            AddMenuButton(contentGo.transform, "DrawBtn", true, 42f, 334f,
                () => (SpectatorAnnotationManager.Instance != null && SpectatorAnnotationManager.Instance.QuestDrawEnabled) ? "3D Draw (R-Trigger): ON" : "3D Draw (R-Trigger): OFF",
                () => SpectatorAnnotationManager.Instance != null && SpectatorAnnotationManager.Instance.QuestDrawEnabled,
                () => { if (SpectatorAnnotationManager.Instance != null) SpectatorAnnotationManager.Instance.QuestDrawEnabled = !SpectatorAnnotationManager.Instance.QuestDrawEnabled; });

            AddMenuButton(contentGo.transform, "ClearMarkersBtn", true, 42f, 334f,
                () => "Clear All Markers", () => false, () => SpectatorMarkerManager.Instance?.ClearAllMarkers(true));

            AddMenuButton(contentGo.transform, "ClearAnnotBtn", true, 42f, 334f,
                () => "Clear 3D Arrows & Lines", () => false, () => SpectatorAnnotationManager.Instance?.ClearAllAnnotations(true));

            AddMenuButton(contentGo.transform, "ClearModelsBtn", true, 42f, 334f,
                () => $"Clear 3D Models ({SpectatorModelManager.Instance?.ModelCount ?? 0})", () => false,
                () => SpectatorModelManager.Instance?.ClearAllModels(true));

            // Fixed footer controls (non-scrollable)
            GameObject footerGo = new GameObject("FooterRow");
            footerGo.transform.SetParent(_menuRoot.transform, false);
            LayoutElement footerLe = footerGo.AddComponent<LayoutElement>();
            footerLe.preferredHeight = 38f;
            HorizontalLayoutGroup footerHlg = footerGo.AddComponent<HorizontalLayoutGroup>();
            footerHlg.spacing = 8;
            footerHlg.childControlWidth = true;
            footerHlg.childControlHeight = true;
            footerHlg.childForceExpandWidth = true;
            footerHlg.childForceExpandHeight = true;

            AddMenuButton(footerGo.transform, "ScrollUpBtn", false, 38f, 110f,
                () => "▲ Up", () => false, () => ApplyScroll(_scrollOffset - ScrollStepPx));
            AddMenuButton(footerGo.transform, "ScrollDownBtn", false, 38f, 110f,
                () => "▼ Down", () => false, () => ApplyScroll(_scrollOffset + ScrollStepPx));
            AddMenuButton(footerGo.transform, "CloseBtn", false, 38f, 110f,
                () => "Close", () => false, () => SetMenuOpen(false));

            Material resMat = Resources.Load<Material>("SpectatorBeamUnlit");
            Shader s = resMat != null ? resMat.shader : (Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit"));
            _pointerMat = new Material(s) { color = new Color(0f, 0.9f, 1f, 0.95f) };

            _leftChannel = CreateHandChannel("Left", OVRInput.Controller.LTouch);
            _rightChannel = CreateHandChannel("Right", OVRInput.Controller.RTouch);

            RebuildScrollLayout();
            ApplyScroll(0f);
        }

        private HandChannel CreateHandChannel(string sideName, OVRInput.Controller controller)
        {
            GameObject rayGo = new GameObject($"QuestMenuPointerRay_{sideName}");
            LineRenderer line = rayGo.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = 0.004f;
            line.endWidth = 0.002f;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.sharedMaterial = _pointerMat;
            line.enabled = false;

            GameObject cursorGo = new GameObject($"PokeCursor_{sideName}");
            cursorGo.transform.SetParent(_menuRoot.transform, false);
            cursorGo.transform.SetAsLastSibling();
            RectTransform cursorRt = cursorGo.AddComponent<RectTransform>();
            cursorRt.anchorMin = new Vector2(0.5f, 0.5f);
            cursorRt.anchorMax = new Vector2(0.5f, 0.5f);
            cursorRt.pivot = new Vector2(0.5f, 0.5f);
            cursorRt.sizeDelta = new Vector2(12f, 12f);

            LayoutElement cursorLe = cursorGo.AddComponent<LayoutElement>();
            cursorLe.ignoreLayout = true;

            Image cursorImg = cursorGo.AddComponent<Image>();
            cursorImg.color = new Color(0.2f, 0.95f, 1f, 0.9f);
            cursorImg.raycastTarget = false;
            Outline cursorOutline = cursorGo.AddComponent<Outline>();
            cursorOutline.effectColor = new Color(0f, 0f, 0f, 0.85f);
            cursorOutline.effectDistance = new Vector2(1f, -1f);
            cursorGo.SetActive(false);

            return new HandChannel
            {
                Name = sideName,
                Controller = controller,
                PointerLine = line,
                PokeCursorRt = cursorRt,
                PokeCursorImg = cursorImg
            };
        }

        private Text CreateText(Transform parent, string name, string text, int size, FontStyle style, Color color, float height)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            Text t = go.AddComponent<Text>();
            t.font = _uiFont;
            t.text = text;
            t.fontSize = size;
            t.fontStyle = style;
            t.color = color;
            t.alignment = TextAnchor.MiddleLeft;
            t.raycastTarget = false;
            LayoutElement le = go.AddComponent<LayoutElement>();
            le.preferredHeight = height;
            return t;
        }

        private void AddMenuButton(Transform parent, string name, bool isScrollable, float height, float colliderWidth,
            Func<string> getLabel, Func<bool> getActive, Action onClick)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            Image img = go.AddComponent<Image>();
            img.color = _btnNormal;

            LayoutElement le = go.AddComponent<LayoutElement>();
            le.preferredHeight = height;

            BoxCollider col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(colliderWidth, height, 18f);

            GameObject txtGo = new GameObject("Text");
            txtGo.transform.SetParent(go.transform, false);
            RectTransform trt = txtGo.AddComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.sizeDelta = Vector2.zero;
            Text txt = txtGo.AddComponent<Text>();
            txt.font = _uiFont;
            txt.text = getLabel();
            txt.fontSize = 14;
            txt.fontStyle = FontStyle.Bold;
            txt.color = Color.white;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.raycastTarget = false;

            _items.Add(new MenuItem
            {
                RectTransform = rt,
                Collider = col,
                Background = img,
                Label = txt,
                OnClick = onClick,
                GetLabel = getLabel,
                GetActive = getActive,
                IsScrollable = isScrollable
            });
        }
    }
}
