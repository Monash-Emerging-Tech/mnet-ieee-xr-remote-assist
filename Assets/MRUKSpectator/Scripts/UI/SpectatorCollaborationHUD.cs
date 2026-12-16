using System;
using System.Collections.Generic;
using MRUKSpectator.CameraController;
using MRUKSpectator.Markers;
using MRUKSpectator.Models;
using MRUKSpectator.Network;
using MRUKSpectator.RealityCapture;
using MRUKSpectator.Simulation;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Visualization;
using MRUKSpectator.Whiteboard;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.UI
{
    /// <summary>
    /// Runtime Cross-Reality Inspector Dock for the PC Spectator.
    /// Shows the live Quest RGB camera PIP (clickable to pin 3D markers),
    /// RGB-D patch controls, Supervisor Drone status, 3D Tape Measure toggle,
    /// and the F2 No-Quest Loopback Simulator toggle.
    /// </summary>
    public class SpectatorCollaborationHUD : MonoBehaviour
    {
        public static SpectatorCollaborationHUD Instance { get; private set; }

        private GameObject _dockPanel;
        private GameObject _linkedMainCard;
        private RawImage _pipImage;
        private Text _pipPlaceholderText;
        private Text _realityStatusText;
        private Text _supervisorStatusText;
        private Text _simBtnText;
        private Image _simBtnImage;
        private Text _measureBtnText;
        private Image _measureBtnImage;
        private Text _markerModeBtnText;
        private Image _markerModeBtnImage;
        private Text _whiteboardBtnText;
        private Image _whiteboardBtnImage;
        private Image _freeRigBtnImage;
        private Image _fpvBtnImage;
        private GameObject _fpvSourceRow;
        private Image _fpvFeedBtnImage;
        private Image _fpv3DBtnImage;
        private GameObject _playerSelectRow;
        private Text _playerSelectBtnText;
        private Text _arrowBtnText;
        private Image _arrowBtnImage;
        private Text _lineBtnText;
        private Image _lineBtnImage;
        private Text _micBtnText;
        private Image _micBtnImage;
        private Text _modelScaleBtnText;
        private GameObject _fpvArQuad;
        private MeshRenderer _fpvArQuadRenderer;
        private Material _fpvArQuadMat;
        private GameObject _fullScreenPovHintOverlay;
        private Text _fullScreenPovHint;

        private readonly List<PipMarkerDot> _pipDots = new();
        private bool _lastPlacementMode;
        private AnnotationToolMode _lastAnnotationTool = AnnotationToolMode.None;

        private class PipMarkerDot
        {
            public GameObject Root;
            public RectTransform Rt;
            public Image Dot;
            public Text Label;
        }

        private SpectatorTheme _theme;
        private Color _btnNormal = new Color(0.15f, 0.19f, 0.26f, 0.95f);
        private Color _btnActive = new Color(0.14f, 0.45f, 0.65f, 1f);
        private Font _uiFont;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
        }

        private void Start()
        {
            if (SupervisorController.Instance != null)
            {
                SupervisorController.Instance.HideLegacyOnGuiOverlay = true;
            }

            BuildDockUI();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_dockPanel != null) Destroy(_dockPanel);
            if (_fullScreenPovHintOverlay != null) Destroy(_fullScreenPovHintOverlay);
            if (_fpvArQuad != null) Destroy(_fpvArQuad);
            if (_fpvArQuadMat != null) Destroy(_fpvArQuadMat);
        }

        private void Update()
        {
            if (_linkedMainCard != null && _dockPanel != null)
            {
                if (_dockPanel.activeSelf != _linkedMainCard.activeSelf)
                {
                    _dockPanel.SetActive(_linkedMainCard.activeSelf);
                }
            }

            HandleHotkeys();
            RefreshUI();
        }

        private void HandleHotkeys()
        {
            bool whiteboardTogglePressed = false;
            bool viewTogglePressed = false;
            bool pttHeld = false;

#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                whiteboardTogglePressed = kb.bKey.wasPressedThisFrame;
                viewTogglePressed = kb.tabKey.wasPressedThisFrame;
                pttHeld = kb.tKey.isPressed;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                if (!whiteboardTogglePressed) whiteboardTogglePressed = Input.GetKeyDown(KeyCode.B);
                if (!viewTogglePressed) viewTogglePressed = Input.GetKeyDown(KeyCode.Tab);
                if (!pttHeld) pttHeld = Input.GetKey(KeyCode.T);
            }
            catch (InvalidOperationException) { }
#endif

            if (whiteboardTogglePressed)
            {
                SpectatorWhiteboard.Instance?.ToggleVisibility(true);
            }
            if (viewTogglePressed)
            {
                OrbitCameraController.Instance?.ToggleFreeRigAndFirstPerson();
            }
            if (SpectatorVoiceChat.Instance != null)
            {
                SpectatorVoiceChat.Instance.SetPushToTalk(pttHeld);
            }
        }

        private void BuildDockUI()
        {
            _uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_uiFont == null) _uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");

            GameObject canvasGo = GameObject.Find("SpectatorCanvas");
            if (canvasGo != null)
            {
                var canvasHud = canvasGo.GetComponent<SpectatorCanvasHUD>();
                if (canvasHud != null && canvasHud.Theme != null)
                {
                    _theme = canvasHud.Theme;
                }

                Transform mainCard = canvasGo.transform.Find("MainCard");
                if (mainCard != null) _linkedMainCard = mainCard.gameObject;

                Transform legendCard = canvasGo.transform.Find("LegendCard");
                if (legendCard != null) legendCard.gameObject.SetActive(false);
            }
            else
            {
                EnsureEventSystem();
                canvasGo = new GameObject("CollaborationHudCanvas");
                Canvas canvas = canvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 110;

                CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;

                canvasGo.AddComponent<GraphicRaycaster>();
            }

            Color cardBg = _theme != null ? _theme.cardBackground : new Color(0.08f, 0.10f, 0.14f, 0.90f);
            Color cardBorder = _theme != null ? _theme.cardBorder : new Color(0.25f, 0.55f, 0.85f, 0.45f);
            Color textPrimary = _theme != null ? _theme.textPrimary : new Color(0.92f, 0.96f, 1.0f, 1f);
            Color textSecondary = _theme != null ? _theme.textSecondary : new Color(0.74f, 0.80f, 0.88f, 1f);
            if (_theme != null)
            {
                _btnNormal = _theme.buttonNormal;
                _btnActive = _theme.buttonActiveState;
            }

            // Overlay hint shown in First-Person Camera Feed mode while waiting for Quest camera frames
            _fullScreenPovHintOverlay = new GameObject("FirstPersonWaitingOverlay");
            _fullScreenPovHintOverlay.transform.SetParent(canvasGo.transform, false);
            _fullScreenPovHintOverlay.transform.SetAsFirstSibling();
            RectTransform bgRt = _fullScreenPovHintOverlay.AddComponent<RectTransform>();
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.sizeDelta = Vector2.zero;
            Image bgImg = _fullScreenPovHintOverlay.AddComponent<Image>();
            bgImg.color = new Color(0.03f, 0.04f, 0.06f, 0.85f);
            bgImg.raycastTarget = false;

            _fullScreenPovHint = CreateText(_fullScreenPovHintOverlay.transform, "FpvWaitingText",
                "Waiting for Quest Camera Feed...\n(Press [F2] to Simulate or switch to POV: 3D Scene)", 16, FontStyle.Bold, textSecondary, 0);
            RectTransform fpvHintRt = _fullScreenPovHint.GetComponent<RectTransform>();
            fpvHintRt.anchorMin = Vector2.zero;
            fpvHintRt.anchorMax = Vector2.one;
            fpvHintRt.sizeDelta = Vector2.zero;
            _fullScreenPovHint.alignment = TextAnchor.MiddleCenter;
            _fullScreenPovHintOverlay.SetActive(false);

            EnsureFpvArQuad();

            _dockPanel = new GameObject("CrossRealityInspectorDock");
            _dockPanel.transform.SetParent(canvasGo.transform, false);

            RectTransform dockRt = _dockPanel.AddComponent<RectTransform>();
            dockRt.anchorMin = new Vector2(1f, 1f);
            dockRt.anchorMax = new Vector2(1f, 1f);
            dockRt.pivot = new Vector2(1f, 1f);
            dockRt.anchoredPosition = new Vector2(-24f, -72f);
            dockRt.sizeDelta = new Vector2(336f, 520f);

            Image dockBg = _dockPanel.AddComponent<Image>();
            dockBg.color = cardBg;

            Outline dockOutline = _dockPanel.AddComponent<Outline>();
            dockOutline.effectColor = cardBorder;
            dockOutline.effectDistance = new Vector2(1.5f, -1.5f);

            VerticalLayoutGroup vlg = _dockPanel.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(16, 16, 14, 14);
            vlg.spacing = 6;
            vlg.childControlWidth = true;
            vlg.childControlHeight = false;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            ContentSizeFitter csf = _dockPanel.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            CreateText(_dockPanel.transform, "DockHeader", "Cross-Reality Inspector", 15, FontStyle.Bold, textPrimary, 22);

            // PC View Mode Switcher: Free Rig vs First-Person POV
            GameObject viewRow = CreateRow(_dockPanel.transform, "ViewModeRow", 6, 30);
            Button freeRigBtn = CreateButton(viewRow.transform, "BtnFreeRig", "Free Rig [Tab]", out _, out _freeRigBtnImage);
            freeRigBtn.onClick.AddListener(() => OrbitCameraController.Instance?.SetViewMode(PcViewMode.FreeRig));
            Button fpvBtn = CreateButton(viewRow.transform, "BtnFirstPerson", "1st-Person POV", out _, out _fpvBtnImage);
            fpvBtn.onClick.AddListener(() =>
            {
                if (OrbitCameraController.Instance != null && !OrbitCameraController.Instance.IsFirstPerson)
                {
                    OrbitCameraController.Instance.ToggleFreeRigAndFirstPerson();
                }
            });

            _fpvSourceRow = CreateRow(_dockPanel.transform, "FpvSourceRow", 6, 28);
            Button fpvFeedBtn = CreateButton(_fpvSourceRow.transform, "BtnFpvFeed", "POV: Camera Feed", out _, out _fpvFeedBtnImage);
            fpvFeedBtn.onClick.AddListener(() => OrbitCameraController.Instance?.SetViewMode(PcViewMode.FirstPersonCameraFeed));
            Button fpv3DBtn = CreateButton(_fpvSourceRow.transform, "BtnFpv3D", "POV: 3D Scene", out _, out _fpv3DBtnImage);
            fpv3DBtn.onClick.AddListener(() => OrbitCameraController.Instance?.SetViewMode(PcViewMode.FirstPerson3D));
            _fpvSourceRow.SetActive(false);

            _playerSelectRow = CreateRow(_dockPanel.transform, "PlayerSelectRow", 6, 26);
            Button playerBtn = CreateButton(_playerSelectRow.transform, "BtnSwitchPlayer", "Headset: Player 1 — Switch", out _playerSelectBtnText, out _);
            playerBtn.onClick.AddListener(() => SpectatorCameraStreamManager.Instance?.SelectNextPlayer());
            _playerSelectRow.SetActive(false);

            // Live Quest RGB PIP container
            GameObject pipFrame = new GameObject("PipFrame");
            pipFrame.transform.SetParent(_dockPanel.transform, false);
            RectTransform pipRt = pipFrame.AddComponent<RectTransform>();
            pipRt.sizeDelta = new Vector2(304f, 228f);
            LayoutElement pipLe = pipFrame.AddComponent<LayoutElement>();
            pipLe.preferredWidth = 304f;
            pipLe.preferredHeight = 228f;

            _pipImage = pipFrame.AddComponent<RawImage>();
            _pipImage.color = new Color(0.05f, 0.07f, 0.10f, 1f);

            Outline pipOutline = pipFrame.AddComponent<Outline>();
            pipOutline.effectColor = cardBorder;
            pipOutline.effectDistance = new Vector2(1f, -1f);

            pipFrame.AddComponent<PipClickHandler>().Initialize(_pipImage);

            _pipPlaceholderText = CreateText(pipFrame.transform, "PipPlaceholder",
                "No Quest Feed\nPress [F2] to Simulate Quest 3", 12, FontStyle.Bold, textSecondary, 0);
            RectTransform phRt = _pipPlaceholderText.GetComponent<RectTransform>();
            phRt.anchorMin = Vector2.zero;
            phRt.anchorMax = Vector2.one;
            phRt.sizeDelta = Vector2.zero;
            _pipPlaceholderText.alignment = TextAnchor.MiddleCenter;

            CreateText(_dockPanel.transform, "PipHint", "Click Quest feed to drop 3D marker on real object", 10, FontStyle.Italic, textSecondary, 16);
            _realityStatusText = CreateText(_dockPanel.transform, "RealityStatus", "Stream: Offline | Tape: ON", 11, FontStyle.Normal, textSecondary, 18);
            _supervisorStatusText = CreateText(_dockPanel.transform, "SupervisorStatus", "Rig: Visible [H] | Beam: Point [1/2/3] | Hold [Space]", 11, FontStyle.Normal, textSecondary, 18);

            // Row 1: Simulator + Tape Measure
            GameObject row1 = CreateRow(_dockPanel.transform, "DockRow1", 6, 32);
            Button simBtn = CreateButton(row1.transform, "BtnSimulate", "Simulate Quest [F2]", out _simBtnText, out _simBtnImage);
            simBtn.onClick.AddListener(() => SpectatorMockQuestSimulator.Instance?.ToggleSimulation());
            Button measureBtn = CreateButton(row1.transform, "BtnMeasure", "Tape Measure [M]: ON", out _measureBtnText, out _measureBtnImage);
            measureBtn.onClick.AddListener(() =>
            {
                if (SpectatorMarkerManager.Instance != null)
                {
                    SpectatorMarkerManager.Instance.IsMeasureModeActive = !SpectatorMarkerManager.Instance.IsMeasureModeActive;
                }
            });

            // Row 2: Marker Mode + Clear Markers
            GameObject row2 = CreateRow(_dockPanel.transform, "DockRow2", 6, 30);
            Button markerBtn = CreateButton(row2.transform, "BtnMarkerMode", "Place Marker Mode", out _markerModeBtnText, out _markerModeBtnImage);
            markerBtn.onClick.AddListener(() =>
            {
                if (SpectatorMarkerManager.Instance != null)
                {
                    bool next = !SpectatorMarkerManager.Instance.IsPlacementModeActive;
                    SpectatorMarkerManager.Instance.IsPlacementModeActive = next;
                    if (next)
                    {
                        SpectatorAnnotationManager.Instance?.SetToolMode(AnnotationToolMode.None);
                    }
                }
            });
            Button clearMarkersBtn = CreateButton(row2.transform, "BtnClearMarkers", "Clear Markers", out _, out _);
            clearMarkersBtn.onClick.AddListener(() => SpectatorMarkerManager.Instance?.ClearAllMarkers(true));

            // Row 3: Whiteboard Visibility (synced to Quest) + Clear Whiteboard
            GameObject row3 = CreateRow(_dockPanel.transform, "DockRow3", 6, 30);
            Button wbVisBtn = CreateButton(row3.transform, "BtnToggleWhiteboard", "Hide Whiteboard [B]", out _whiteboardBtnText, out _whiteboardBtnImage);
            wbVisBtn.onClick.AddListener(() => SpectatorWhiteboard.Instance?.ToggleVisibility(true));
            Button wbClearBtn = CreateButton(row3.transform, "BtnClearWhiteboard", "Clear Whiteboard", out _, out _);
            wbClearBtn.onClick.AddListener(() => SpectatorWhiteboard.Instance?.Clear(true));

            // Row 4: 3D Arrows & Freehand Draw Tools
            GameObject row4 = CreateRow(_dockPanel.transform, "DockRow4", 6, 30);
            Button arrowBtn = CreateButton(row4.transform, "BtnArrowTool", "3D Arrow [R]", out _arrowBtnText, out _arrowBtnImage);
            arrowBtn.onClick.AddListener(() =>
            {
                if (SpectatorAnnotationManager.Instance != null)
                {
                    SpectatorAnnotationManager.Instance.ToggleToolMode(AnnotationToolMode.Arrow);
                    if (SpectatorAnnotationManager.Instance.IsToolActive && SpectatorMarkerManager.Instance != null)
                    {
                        SpectatorMarkerManager.Instance.IsPlacementModeActive = false;
                    }
                }
            });
            Button lineBtn = CreateButton(row4.transform, "BtnLineTool", "3D Line [L]", out _lineBtnText, out _lineBtnImage);
            lineBtn.onClick.AddListener(() =>
            {
                if (SpectatorAnnotationManager.Instance != null)
                {
                    SpectatorAnnotationManager.Instance.ToggleToolMode(AnnotationToolMode.DrawLine);
                    if (SpectatorAnnotationManager.Instance.IsToolActive && SpectatorMarkerManager.Instance != null)
                    {
                        SpectatorMarkerManager.Instance.IsPlacementModeActive = false;
                    }
                }
            });

            // Row 5: Undo + Clear Annotations
            GameObject row5 = CreateRow(_dockPanel.transform, "DockRow5", 6, 30);
            Button undoAnnotBtn = CreateButton(row5.transform, "BtnUndoAnnot", "Undo Draw [Ctrl+Z]", out _, out _);
            undoAnnotBtn.onClick.AddListener(() => SpectatorAnnotationManager.Instance?.UndoLastAnnotation(true));
            Button clearAnnotBtn = CreateButton(row5.transform, "BtnClearAnnot", "Clear Arrows/Lines", out _, out _);
            clearAnnotBtn.onClick.AddListener(() => SpectatorAnnotationManager.Instance?.ClearAllAnnotations(true));

            // Row 6: Voice Chat Mute & Push-to-Talk
            GameObject row6 = CreateRow(_dockPanel.transform, "DockRow6", 6, 30);
            Button micBtn = CreateButton(row6.transform, "BtnVoiceMic", "Mic: MUTED (Hold [T] PTT)", out _micBtnText, out _micBtnImage);
            micBtn.onClick.AddListener(() => SpectatorVoiceChat.Instance?.ToggleMute());

            // Row 7: 3D Model Upload
            GameObject row7 = CreateRow(_dockPanel.transform, "DockRow7", 6, 30);
            Button uploadModelBtn = CreateButton(row7.transform, "BtnUploadModel", "Upload .GLB/.OBJ", out _, out _);
            uploadModelBtn.onClick.AddListener(() => SpectatorModelManager.Instance?.UploadModelFromDisk());

            // Row 8: Selected Model Controls (Rotate, 1m/1cm Scale, Clear)
            GameObject row8 = CreateRow(_dockPanel.transform, "DockRow8", 6, 30);
            Button rotModelBtn = CreateButton(row8.transform, "BtnRotateModel", "Rotate 45°", out _, out _);
            rotModelBtn.onClick.AddListener(() => SpectatorModelManager.Instance?.RotateSelected(45f));
            Button scaleModelBtn = CreateButton(row8.transform, "BtnScaleModel", "Scale: 1m", out _modelScaleBtnText, out _);
            scaleModelBtn.onClick.AddListener(() => SpectatorModelManager.Instance?.ToggleSelectedCmScale());
            Button clearModelsBtn = CreateButton(row8.transform, "BtnClearModels", "Clear Models", out _, out _);
            clearModelsBtn.onClick.AddListener(() => SpectatorModelManager.Instance?.ClearAllModels(true));

            CreateText(_dockPanel.transform, "NavHint", "Drag Model: Move | Alt+Scroll: Rotate | R/L: Draw | T: PTT", 10, FontStyle.Normal, textSecondary, 16);
        }

        private void RefreshUI()
        {
            var camMgr = SpectatorCameraStreamManager.Instance;
            var sim = SpectatorMockQuestSimulator.Instance;
            var markerMgr = SpectatorMarkerManager.Instance;
            var annotMgr = SpectatorAnnotationManager.Instance;
            var modelMgr = SpectatorModelManager.Instance;
            var voice = SpectatorVoiceChat.Instance;
            var sup = SupervisorController.Instance;

            // Keep Marker Placement Mode and 3D Arrow/Line drawing mutually exclusive even via hotkeys
            bool markerModeNow = markerMgr != null && markerMgr.IsPlacementModeActive;
            AnnotationToolMode annotNow = annotMgr != null ? annotMgr.ActiveTool : AnnotationToolMode.None;
            if (annotNow != AnnotationToolMode.None && annotNow != _lastAnnotationTool && markerModeNow)
            {
                markerMgr.IsPlacementModeActive = false;
                markerModeNow = false;
            }
            else if (markerModeNow && !_lastPlacementMode && annotNow != AnnotationToolMode.None)
            {
                annotMgr.SetToolMode(AnnotationToolMode.None);
                annotNow = AnnotationToolMode.None;
            }
            _lastPlacementMode = markerModeNow;
            _lastAnnotationTool = annotNow;

            bool hasLivePip = camMgr != null && camMgr.HasLivePipFrame;
            if (_pipImage != null)
            {
                _pipImage.texture = hasLivePip ? camMgr.LivePipTexture : null;
                _pipImage.color = hasLivePip ? Color.white : new Color(0.05f, 0.07f, 0.10f, 1f);
            }
            if (_pipPlaceholderText != null)
            {
                _pipPlaceholderText.gameObject.SetActive(!hasLivePip);
            }
            RefreshPipOverlayMarkers(hasLivePip, camMgr, markerMgr);

            bool isSimulating = sim != null && sim.IsSimulating;
            if (_simBtnText != null) _simBtnText.text = isSimulating ? "Stop Simulator [F2]" : "Simulate Quest [F2]";
            if (_simBtnImage != null) _simBtnImage.color = isSimulating ? _btnActive : _btnNormal;

            bool measureOn = markerMgr != null && markerMgr.IsMeasureModeActive;
            if (_measureBtnText != null) _measureBtnText.text = measureOn ? "Tape Measure [M]: ON" : "Tape Measure [M]: OFF";
            if (_measureBtnImage != null) _measureBtnImage.color = measureOn ? _btnActive : _btnNormal;

            bool markerMode = markerMgr != null && markerMgr.IsPlacementModeActive;
            float markerScale = markerMgr != null ? markerMgr.MarkerScale : 1.0f;
            if (_markerModeBtnText != null)
            {
                _markerModeBtnText.text = markerMode
                    ? $"Marker Mode ({markerScale:0.0}x): ON"
                    : $"Place Marker ({markerScale:0.0}x)";
            }
            if (_markerModeBtnImage != null) _markerModeBtnImage.color = markerMode ? _btnActive : _btnNormal;

            bool wbVisible = SpectatorWhiteboard.Instance == null || SpectatorWhiteboard.Instance.IsBoardVisible;
            if (_whiteboardBtnText != null) _whiteboardBtnText.text = wbVisible ? "Hide Whiteboard [B]" : "Show Whiteboard [B]";
            if (_whiteboardBtnImage != null) _whiteboardBtnImage.color = wbVisible ? _btnNormal : _btnActive;

            bool arrowActive = annotNow == AnnotationToolMode.Arrow;
            bool lineActive = annotNow == AnnotationToolMode.DrawLine;
            if (_arrowBtnText != null) _arrowBtnText.text = arrowActive ? "3D Arrow [R]: ON" : "3D Arrow [R]";
            if (_arrowBtnImage != null) _arrowBtnImage.color = arrowActive ? _btnActive : _btnNormal;
            if (_lineBtnText != null) _lineBtnText.text = lineActive ? "3D Line [L]: ON" : "3D Line [L]";
            if (_lineBtnImage != null) _lineBtnImage.color = lineActive ? _btnActive : _btnNormal;

            if (voice != null && _micBtnText != null && _micBtnImage != null)
            {
                string rxTag = voice.IsReceivingVoice ? " | RX Audio" : "";
                if (voice.IsPushToTalkHeld)
                {
                    _micBtnText.text = "Mic: PTT [T] LIVE" + rxTag;
                    _micBtnImage.color = _btnActive;
                }
                else if (!voice.IsMuted)
                {
                    _micBtnText.text = "Mic: LIVE (Click Mute)" + rxTag;
                    _micBtnImage.color = _btnActive;
                }
                else
                {
                    _micBtnText.text = "Mic: MUTED (Hold [T] PTT)" + rxTag;
                    _micBtnImage.color = _btnNormal;
                }
            }

            if (_modelScaleBtnText != null)
            {
                bool cmScale = modelMgr != null && modelMgr.SelectedModel != null && modelMgr.SelectedModel.ModelScale < 0.1f;
                _modelScaleBtnText.text = cmScale ? "Scale: 1cm" : "Scale: 1m";
            }

            if (_realityStatusText != null)
            {
                int annotCount = annotMgr != null ? annotMgr.AnnotationCount : 0;
                int modelCount = modelMgr != null ? modelMgr.ModelCount : 0;
                if (modelMgr != null && modelMgr.SelectedModel != null)
                {
                    Vector3 d = modelMgr.SelectedModel.CurrentDimensions;
                    _realityStatusText.text = $"Model ({modelCount}): {d.x:F2}x{d.z:F2}x{d.y:F2}m | Draw: {annotCount}";
                }
                else
                {
                    _realityStatusText.text = $"Camera: {(hasLivePip ? "LIVE" : "Offline")} | Models: {modelCount} | Draw: {annotCount}";
                }
            }

            if (_supervisorStatusText != null && sup != null)
            {
                var orbit = OrbitCameraController.Instance;
                if (orbit != null && orbit.IsRepositionedByMR)
                {
                    _supervisorStatusText.text = "Rig: MR USER REPOSITIONING CAMERA";
                }
                else
                {
                    string vis = (sup.DroneVisible && (orbit == null || !orbit.IsFirstPerson)) ? "Visible" : "Hidden";
                    string beam = sup.BeamActive ? "POINTING" : sup.Tier.ToString();
                    _supervisorStatusText.text = $"Rig: {vis} [H] | Beam: {beam} [1/2/3] | [Space]";
                }
            }

            var camCtrl = OrbitCameraController.Instance;
            PcViewMode mode = camCtrl != null ? camCtrl.ViewMode : PcViewMode.FreeRig;
            bool isFpv = mode != PcViewMode.FreeRig;

            if (_freeRigBtnImage != null) _freeRigBtnImage.color = !isFpv ? _btnActive : _btnNormal;
            if (_fpvBtnImage != null) _fpvBtnImage.color = isFpv ? _btnActive : _btnNormal;
            if (_fpvSourceRow != null && _fpvSourceRow.activeSelf != isFpv) _fpvSourceRow.SetActive(isFpv);
            if (_fpvFeedBtnImage != null) _fpvFeedBtnImage.color = mode == PcViewMode.FirstPersonCameraFeed ? _btnActive : _btnNormal;
            if (_fpv3DBtnImage != null) _fpv3DBtnImage.color = mode == PcViewMode.FirstPerson3D ? _btnActive : _btnNormal;

            var roomMgr = SpectatorRoomManager.Instance;
            int totalPlayers = Mathf.Max(camMgr != null ? camMgr.ActiveCameraPlayerCount : 0, roomMgr != null ? roomMgr.GetPlayerIds().Count : 0);
            bool showPlayerRow = totalPlayers > 1;
            if (_playerSelectRow != null && _playerSelectRow.activeSelf != showPlayerRow)
            {
                _playerSelectRow.SetActive(showPlayerRow);
            }
            if (showPlayerRow && _playerSelectBtnText != null)
            {
                string activeId = camMgr != null && !string.IsNullOrEmpty(camMgr.SelectedPlayerId) ? camMgr.SelectedPlayerId : "Player_1";
                _playerSelectBtnText.text = $"Headset: {activeId.Replace("_", " ")} ({totalPlayers}) — Switch";
            }

            bool isFeedMode = mode == PcViewMode.FirstPersonCameraFeed;
            bool showWaitingOverlay = isFeedMode && !hasLivePip;
            if (_fullScreenPovHintOverlay != null && _fullScreenPovHintOverlay.activeSelf != showWaitingOverlay)
            {
                _fullScreenPovHintOverlay.SetActive(showWaitingOverlay);
            }
            UpdateFpvArQuad(isFeedMode && hasLivePip, camMgr);
        }

        private void EnsureFpvArQuad()
        {
            if (_fpvArQuad != null) return;
            _fpvArQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _fpvArQuad.name = "FpvArCameraFeedQuad";
            Collider col = _fpvArQuad.GetComponent<Collider>();
            if (col != null) Destroy(col);

            _fpvArQuadRenderer = _fpvArQuad.GetComponent<MeshRenderer>();
            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            _fpvArQuadMat = new Material(shader);
            _fpvArQuadMat.color = Color.white;
            _fpvArQuadMat.renderQueue = 1000;
            _fpvArQuadRenderer.sharedMaterial = _fpvArQuadMat;
            _fpvArQuadRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _fpvArQuadRenderer.receiveShadows = false;
            _fpvArQuad.SetActive(false);
        }

        private void UpdateFpvArQuad(bool visible, SpectatorCameraStreamManager camMgr)
        {
            if (_fpvArQuad == null) EnsureFpvArQuad();
            if (_fpvArQuad == null) return;

            Camera mainCam = Camera.main;
            if (!visible || mainCam == null || camMgr == null || camMgr.LivePipTexture == null)
            {
                if (_fpvArQuad.activeSelf) _fpvArQuad.SetActive(false);
                return;
            }

            if (_fpvArQuad.transform.parent != mainCam.transform)
            {
                _fpvArQuad.transform.SetParent(mainCam.transform, false);
            }

            if (_fpvArQuadMat != null)
            {
                _fpvArQuadMat.mainTexture = camMgr.LivePipTexture;
            }

            float dist = Mathf.Clamp(1.0f, mainCam.nearClipPlane + 0.2f, mainCam.farClipPlane * 0.5f);
            float quadH = 2f * dist * Mathf.Tan(mainCam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float aspect = camMgr.LatestCameraFrame.aspect > 0.1f
                ? camMgr.LatestCameraFrame.aspect
                : (camMgr.LivePipTexture.height > 0 ? camMgr.LivePipTexture.width / (float)camMgr.LivePipTexture.height : 4f / 3f);
            float quadW = quadH * aspect;

            _fpvArQuad.transform.localPosition = new Vector3(0f, 0f, dist);
            _fpvArQuad.transform.localRotation = Quaternion.identity;
            _fpvArQuad.transform.localScale = new Vector3(quadW, quadH, 1f);
            if (!_fpvArQuad.activeSelf) _fpvArQuad.SetActive(true);
        }

        private void RefreshPipOverlayMarkers(bool hasLivePip, SpectatorCameraStreamManager camMgr, SpectatorMarkerManager markerMgr)
        {
            int activeCount = 0;
            if (hasLivePip && _pipImage != null && camMgr != null && markerMgr != null && markerMgr.Markers.Count > 0)
            {
                CameraFramePacket frame = camMgr.LatestCameraFrame;
                float vFov = frame.verticalFovDegrees > 1f ? frame.verticalFovDegrees : 68f;
                float aspect = frame.aspect > 0.1f ? frame.aspect : (4f / 3f);
                float halfTanY = Mathf.Tan(vFov * 0.5f * Mathf.Deg2Rad);
                float halfTanX = halfTanY * aspect;
                Quaternion invCamRot = Quaternion.Inverse(frame.camLocalRot);

                foreach (NetworkMarker marker in markerMgr.Markers)
                {
                    if (marker == null) continue;
                    Vector3 camSpace = invCamRot * (marker.RoomLocalPosition - frame.camLocalPos);
                    if (camSpace.z <= 0.05f) continue;

                    float u = 0.5f * ((camSpace.x / camSpace.z) / halfTanX + 1f);
                    float v = 0.5f * ((camSpace.y / camSpace.z) / halfTanY + 1f);
                    if (u < 0f || u > 1f || v < 0f || v > 1f) continue;

                    PipMarkerDot dot = GetOrCreatePipDot(activeCount);
                    dot.Root.SetActive(true);
                    dot.Rt.anchorMin = new Vector2(u, v);
                    dot.Rt.anchorMax = new Vector2(u, v);
                    dot.Rt.anchoredPosition = Vector2.zero;
                    dot.Dot.color = marker.MarkerColor;
                    dot.Label.text = string.IsNullOrEmpty(marker.MarkerLabel) ? "*" : marker.MarkerLabel;
                    activeCount++;
                }
            }

            for (int i = activeCount; i < _pipDots.Count; i++)
            {
                if (_pipDots[i].Root.activeSelf) _pipDots[i].Root.SetActive(false);
            }
        }

        private PipMarkerDot GetOrCreatePipDot(int index)
        {
            while (_pipDots.Count <= index)
            {
                GameObject root = new GameObject("PipOverlayDot_" + _pipDots.Count);
                root.transform.SetParent(_pipImage.transform, false);
                RectTransform rt = root.AddComponent<RectTransform>();
                rt.sizeDelta = new Vector2(10f, 10f);
                rt.pivot = new Vector2(0.5f, 0.5f);

                Image dot = root.AddComponent<Image>();
                dot.raycastTarget = false;
                Outline dotOutline = root.AddComponent<Outline>();
                dotOutline.effectColor = Color.white;
                dotOutline.effectDistance = new Vector2(1f, -1f);

                GameObject lblGo = new GameObject("Label");
                lblGo.transform.SetParent(root.transform, false);
                RectTransform lblRt = lblGo.AddComponent<RectTransform>();
                lblRt.anchorMin = new Vector2(0.5f, 1f);
                lblRt.anchorMax = new Vector2(0.5f, 1f);
                lblRt.pivot = new Vector2(0.5f, 0f);
                lblRt.anchoredPosition = new Vector2(0f, 2f);
                lblRt.sizeDelta = new Vector2(80f, 16f);

                Text lbl = lblGo.AddComponent<Text>();
                lbl.font = _uiFont;
                lbl.fontSize = 9;
                lbl.fontStyle = FontStyle.Bold;
                lbl.color = Color.white;
                lbl.alignment = TextAnchor.LowerCenter;
                lbl.raycastTarget = false;
                Shadow lblShadow = lblGo.AddComponent<Shadow>();
                lblShadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
                lblShadow.effectDistance = new Vector2(1f, -1f);

                _pipDots.Add(new PipMarkerDot { Root = root, Rt = rt, Dot = dot, Label = lbl });
            }
            return _pipDots[index];
        }

        private GameObject CreateRow(Transform parent, string name, float spacing, float height)
        {
            GameObject row = new GameObject(name);
            row.transform.SetParent(parent, false);
            RectTransform rt = row.AddComponent<RectTransform>();
            rt.sizeDelta = new Vector2(0f, height);

            HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;

            LayoutElement le = row.AddComponent<LayoutElement>();
            le.preferredHeight = height;
            return row;
        }

        private Text CreateText(Transform parent, string name, string content, int fontSize, FontStyle style, Color color, float preferredHeight)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            Text txt = go.AddComponent<Text>();
            txt.font = _uiFont;
            txt.text = content;
            txt.fontSize = fontSize;
            txt.fontStyle = style;
            txt.color = color;
            txt.alignment = TextAnchor.MiddleLeft;
            txt.raycastTarget = false;

            if (preferredHeight > 0f)
            {
                LayoutElement le = go.AddComponent<LayoutElement>();
                le.preferredHeight = preferredHeight;
            }
            return txt;
        }

        private Button CreateButton(Transform parent, string name, string label, out Text btnText, out Image btnImage)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);

            btnImage = go.AddComponent<Image>();
            btnImage.color = _btnNormal;

            Outline outline = go.AddComponent<Outline>();
            outline.effectColor = _theme != null ? _theme.buttonBorder : new Color(0.25f, 0.45f, 0.70f, 0.35f);
            outline.effectDistance = new Vector2(1f, -1f);

            Button btn = go.AddComponent<Button>();
            var colors = btn.colors;
            colors.colorMultiplier = 1f;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
            colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            colors.selectedColor = colors.highlightedColor;
            btn.colors = colors;

            GameObject txtGo = new GameObject("Text");
            txtGo.transform.SetParent(go.transform, false);
            RectTransform rt = txtGo.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.sizeDelta = Vector2.zero;

            btnText = txtGo.AddComponent<Text>();
            btnText.font = _uiFont;
            btnText.text = label;
            btnText.fontSize = 11;
            btnText.fontStyle = FontStyle.Bold;
            btnText.color = _theme != null ? _theme.buttonText : Color.white;
            btnText.alignment = TextAnchor.MiddleCenter;
            btnText.raycastTarget = false;

            return btn;
        }

        private static void EnsureEventSystem()
        {
            if (FindAnyObjectByType<EventSystem>() != null) return;
            GameObject esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
#if ENABLE_INPUT_SYSTEM
            esGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
            esGo.AddComponent<StandaloneInputModule>();
#endif
        }

        private class PipClickHandler : MonoBehaviour, IPointerClickHandler
        {
            private RawImage _rawImage;

            public void Initialize(RawImage rawImage)
            {
                _rawImage = rawImage;
            }

            public void OnPointerClick(PointerEventData eventData)
            {
                if (eventData.button != PointerEventData.InputButton.Left || _rawImage == null) return;
                if (SpectatorCameraStreamManager.Instance == null || SpectatorMarkerManager.Instance == null) return;

                RectTransform rt = _rawImage.rectTransform;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, eventData.position, eventData.pressEventCamera, out Vector2 localPt))
                {
                    return;
                }

                Rect rect = rt.rect;
                if (rect.width <= 0.001f || rect.height <= 0.001f) return;

                float u = (localPt.x - rect.xMin) / rect.width;
                float v = (localPt.y - rect.yMin) / rect.height;
                if (u < 0f || u > 1f || v < 0f || v > 1f) return;

                if (SpectatorCameraStreamManager.Instance.TryRaycastFromPipUV(new Vector2(u, v), out RaycastHit hit))
                {
                    SpectatorMarkerManager.Instance.SpawnMarkerAtWorldPointAndNormal(hit.point, hit.normal);
                }
            }
        }
    }
}
