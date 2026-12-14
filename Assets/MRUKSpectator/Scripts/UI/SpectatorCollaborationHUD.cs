using System;
using MRUKSpectator.CameraController;
using MRUKSpectator.Markers;
using MRUKSpectator.RealityCapture;
using MRUKSpectator.Simulation;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Whiteboard;
using UnityEngine;
using UnityEngine.EventSystems;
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
        private Text _scanBtnText;
        private Image _scanBtnImage;
        private Text _voxelBtnText;
        private Text _toggleMeshBtnText;
        private Image _toggleMeshBtnImage;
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
        private GameObject _fullScreenPovBackdrop;
        private RawImage _fullScreenPovImage;
        private AspectRatioFitter _fullScreenPovFitter;
        private Text _fullScreenPovHint;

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
            if (_fullScreenPovBackdrop != null) Destroy(_fullScreenPovBackdrop);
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
            bool scanTogglePressed = false;
            bool voxelTogglePressed = false;
            bool whiteboardTogglePressed = false;
            bool viewTogglePressed = false;

#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                scanTogglePressed = kb.cKey.wasPressedThisFrame;
                voxelTogglePressed = kb.vKey.wasPressedThisFrame;
                whiteboardTogglePressed = kb.bKey.wasPressedThisFrame;
                viewTogglePressed = kb.tabKey.wasPressedThisFrame;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                if (!scanTogglePressed) scanTogglePressed = Input.GetKeyDown(KeyCode.C);
                if (!voxelTogglePressed) voxelTogglePressed = Input.GetKeyDown(KeyCode.V);
                if (!whiteboardTogglePressed) whiteboardTogglePressed = Input.GetKeyDown(KeyCode.B);
                if (!viewTogglePressed) viewTogglePressed = Input.GetKeyDown(KeyCode.Tab);
            }
            catch (InvalidOperationException) { }
#endif

            if (scanTogglePressed)
            {
                SpectatorTsdfManager.Instance?.ToggleScanning();
            }
            if (voxelTogglePressed)
            {
                SpectatorTsdfManager.Instance?.CycleVoxelResolution();
            }
            if (whiteboardTogglePressed)
            {
                SpectatorWhiteboard.Instance?.ToggleVisibility(true);
            }
            if (viewTogglePressed)
            {
                OrbitCameraController.Instance?.ToggleFreeRigAndFirstPerson();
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

            // Full-screen First-Person Camera Feed backdrop (behind HUD panels)
            _fullScreenPovBackdrop = new GameObject("FirstPersonCameraBackdrop");
            _fullScreenPovBackdrop.transform.SetParent(canvasGo.transform, false);
            _fullScreenPovBackdrop.transform.SetAsFirstSibling();
            RectTransform bgRt = _fullScreenPovBackdrop.AddComponent<RectTransform>();
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.sizeDelta = Vector2.zero;
            Image bgImg = _fullScreenPovBackdrop.AddComponent<Image>();
            bgImg.color = new Color(0.03f, 0.04f, 0.06f, 1f);

            GameObject povImgGo = new GameObject("FirstPersonFeedImage");
            povImgGo.transform.SetParent(_fullScreenPovBackdrop.transform, false);
            RectTransform povRt = povImgGo.AddComponent<RectTransform>();
            povRt.anchorMin = Vector2.zero;
            povRt.anchorMax = Vector2.one;
            povRt.sizeDelta = Vector2.zero;
            _fullScreenPovImage = povImgGo.AddComponent<RawImage>();
            _fullScreenPovImage.color = Color.white;
            _fullScreenPovFitter = povImgGo.AddComponent<AspectRatioFitter>();
            _fullScreenPovFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            _fullScreenPovFitter.aspectRatio = 4f / 3f;
            povImgGo.AddComponent<PipClickHandler>().Initialize(_fullScreenPovImage);

            _fullScreenPovHint = CreateText(_fullScreenPovBackdrop.transform, "FpvWaitingText",
                "Waiting for Quest Camera Feed...\n(Press [F2] to Simulate or switch to POV: 3D Mesh)", 16, FontStyle.Bold, textSecondary, 0);
            RectTransform fpvHintRt = _fullScreenPovHint.GetComponent<RectTransform>();
            fpvHintRt.anchorMin = Vector2.zero;
            fpvHintRt.anchorMax = Vector2.one;
            fpvHintRt.sizeDelta = Vector2.zero;
            _fullScreenPovHint.alignment = TextAnchor.MiddleCenter;
            _fullScreenPovBackdrop.SetActive(false);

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
            Button fpv3DBtn = CreateButton(_fpvSourceRow.transform, "BtnFpv3D", "POV: 3D Mesh", out _, out _fpv3DBtnImage);
            fpv3DBtn.onClick.AddListener(() => OrbitCameraController.Instance?.SetViewMode(PcViewMode.FirstPerson3D));
            _fpvSourceRow.SetActive(false);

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
            _realityStatusText = CreateText(_dockPanel.transform, "RealityStatus", "TSDF (1.5cm): 0/512 chunks | 0.0k tris", 11, FontStyle.Normal, textSecondary, 18);
            _supervisorStatusText = CreateText(_dockPanel.transform, "SupervisorStatus", "Rig: Visible [H] | Beam: Point [1/2/3] | Hold [Space]", 11, FontStyle.Normal, textSecondary, 18);

            // Row 1: Simulator + TSDF Scan Toggle
            GameObject row1 = CreateRow(_dockPanel.transform, "DockRow1", 6, 32);
            Button simBtn = CreateButton(row1.transform, "BtnSimulate", "Simulate Quest [F2]", out _simBtnText, out _simBtnImage);
            simBtn.onClick.AddListener(() => SpectatorMockQuestSimulator.Instance?.ToggleSimulation());
            Button scanBtn = CreateButton(row1.transform, "BtnScanTsdf", "3D Scan [C]: ON", out _scanBtnText, out _scanBtnImage);
            scanBtn.onClick.AddListener(() => SpectatorTsdfManager.Instance?.ToggleScanning());

            // Row 2: Voxel Resolution + Hide/Show 3D Mesh
            GameObject row2 = CreateRow(_dockPanel.transform, "DockRow2", 6, 32);
            Button voxelBtn = CreateButton(row2.transform, "BtnVoxelSize", "Voxel: 1.5cm [V]", out _voxelBtnText, out _);
            voxelBtn.onClick.AddListener(() => SpectatorTsdfManager.Instance?.CycleVoxelResolution());
            Button meshVisBtn = CreateButton(row2.transform, "BtnToggleMesh", "Hide 3D Mesh", out _toggleMeshBtnText, out _toggleMeshBtnImage);
            meshVisBtn.onClick.AddListener(() =>
            {
                if (SpectatorTsdfManager.Instance != null)
                {
                    SpectatorTsdfManager.Instance.SetMeshVisible(!SpectatorTsdfManager.Instance.IsMeshVisible);
                }
            });

            // Row 3: Clear 3D Mesh + Tape Measure
            GameObject row3 = CreateRow(_dockPanel.transform, "DockRow3", 6, 32);
            Button clearMeshBtn = CreateButton(row3.transform, "BtnClearMesh", "Clear 3D Mesh", out _, out _);
            clearMeshBtn.onClick.AddListener(() => SpectatorTsdfManager.Instance?.ClearVolume(true));
            Button measureBtn = CreateButton(row3.transform, "BtnMeasure", "Tape Measure [M]: ON", out _measureBtnText, out _measureBtnImage);
            measureBtn.onClick.AddListener(() =>
            {
                if (SpectatorMarkerManager.Instance != null)
                {
                    SpectatorMarkerManager.Instance.IsMeasureModeActive = !SpectatorMarkerManager.Instance.IsMeasureModeActive;
                }
            });

            // Row 4: Marker Mode + Clear Markers
            GameObject row4 = CreateRow(_dockPanel.transform, "DockRow4", 6, 32);
            Button markerBtn = CreateButton(row4.transform, "BtnMarkerMode", "Place Marker Mode", out _markerModeBtnText, out _markerModeBtnImage);
            markerBtn.onClick.AddListener(() =>
            {
                if (SpectatorMarkerManager.Instance != null)
                {
                    SpectatorMarkerManager.Instance.IsPlacementModeActive = !SpectatorMarkerManager.Instance.IsPlacementModeActive;
                }
            });
            Button clearMarkersBtn = CreateButton(row4.transform, "BtnClearMarkers", "Clear Markers", out _, out _);
            clearMarkersBtn.onClick.AddListener(() => SpectatorMarkerManager.Instance?.ClearAllMarkers(true));

            // Row 5: Whiteboard Visibility (synced to Quest) + Clear Whiteboard
            GameObject row5 = CreateRow(_dockPanel.transform, "DockRow5", 6, 32);
            Button wbVisBtn = CreateButton(row5.transform, "BtnToggleWhiteboard", "Hide Whiteboard [B]", out _whiteboardBtnText, out _whiteboardBtnImage);
            wbVisBtn.onClick.AddListener(() => SpectatorWhiteboard.Instance?.ToggleVisibility(true));
            Button wbClearBtn = CreateButton(row5.transform, "BtnClearWhiteboard", "Clear Whiteboard", out _, out _);
            wbClearBtn.onClick.AddListener(() => SpectatorWhiteboard.Instance?.Clear(true));

            CreateText(_dockPanel.transform, "NavHint", "Drag: Orbit | WASD/QE: Move | Scroll: Zoom | F: Focus", 10, FontStyle.Normal, textSecondary, 16);
        }

        private void RefreshUI()
        {
            var camMgr = SpectatorCameraStreamManager.Instance;
            var tsdf = SpectatorTsdfManager.Instance;
            var sim = SpectatorMockQuestSimulator.Instance;
            var markerMgr = SpectatorMarkerManager.Instance;
            var sup = SupervisorController.Instance;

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

            bool isSimulating = sim != null && sim.IsSimulating;
            if (_simBtnText != null) _simBtnText.text = isSimulating ? "Stop Simulator [F2]" : "Simulate Quest [F2]";
            if (_simBtnImage != null) _simBtnImage.color = isSimulating ? _btnActive : _btnNormal;

            bool scanOn = tsdf == null || tsdf.IsScanningEnabled;
            if (_scanBtnText != null) _scanBtnText.text = scanOn ? "3D Scan [C]: ON" : "3D Scan [C]: PAUSED";
            if (_scanBtnImage != null) _scanBtnImage.color = scanOn ? _btnActive : _btnNormal;

            float voxelCm = tsdf != null ? tsdf.VoxelSizeMeters * 100f : 1.5f;
            if (_voxelBtnText != null) _voxelBtnText.text = $"Voxel: {voxelCm:F1}cm [V]";

            bool meshVisible = tsdf == null || tsdf.IsMeshVisible;
            if (_toggleMeshBtnText != null) _toggleMeshBtnText.text = meshVisible ? "Hide 3D Mesh" : "Show 3D Mesh";
            if (_toggleMeshBtnImage != null) _toggleMeshBtnImage.color = meshVisible ? _btnNormal : _btnActive;

            bool measureOn = markerMgr != null && markerMgr.IsMeasureModeActive;
            if (_measureBtnText != null) _measureBtnText.text = measureOn ? "Tape Measure [M]: ON" : "Tape Measure [M]: OFF";
            if (_measureBtnImage != null) _measureBtnImage.color = measureOn ? _btnActive : _btnNormal;

            bool markerMode = markerMgr != null && markerMgr.IsPlacementModeActive;
            if (_markerModeBtnText != null) _markerModeBtnText.text = markerMode ? "Marker Mode: ON" : "Place Marker Mode";
            if (_markerModeBtnImage != null) _markerModeBtnImage.color = markerMode ? _btnActive : _btnNormal;

            bool wbVisible = SpectatorWhiteboard.Instance == null || SpectatorWhiteboard.Instance.IsBoardVisible;
            if (_whiteboardBtnText != null) _whiteboardBtnText.text = wbVisible ? "Hide Whiteboard [B]" : "Show Whiteboard [B]";
            if (_whiteboardBtnImage != null) _whiteboardBtnImage.color = wbVisible ? _btnNormal : _btnActive;

            if (_realityStatusText != null)
            {
                int chunks = tsdf != null ? tsdf.AllocatedChunkCount : 0;
                int maxChunks = tsdf != null ? tsdf.MaxChunkCount : SpectatorTsdfManager.MaxChunks;
                float trisK = tsdf != null ? tsdf.TotalTriangleCount * 0.001f : 0f;
                _realityStatusText.text = $"TSDF ({voxelCm:F1}cm): {chunks}/{maxChunks} chunks | {trisK:F1}k tris";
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

            bool showFullScreenFeed = mode == PcViewMode.FirstPersonCameraFeed;
            if (_fullScreenPovBackdrop != null && _fullScreenPovBackdrop.activeSelf != showFullScreenFeed)
            {
                _fullScreenPovBackdrop.SetActive(showFullScreenFeed);
            }
            if (showFullScreenFeed && _fullScreenPovImage != null)
            {
                _fullScreenPovImage.texture = hasLivePip ? camMgr.LivePipTexture : null;
                _fullScreenPovImage.enabled = hasLivePip;
                if (hasLivePip && _fullScreenPovFitter != null && camMgr.LivePipTexture != null && camMgr.LivePipTexture.height > 0)
                {
                    _fullScreenPovFitter.aspectRatio = camMgr.LivePipTexture.width / (float)camMgr.LivePipTexture.height;
                }
                if (_fullScreenPovHint != null) _fullScreenPovHint.gameObject.SetActive(!hasLivePip);
            }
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
