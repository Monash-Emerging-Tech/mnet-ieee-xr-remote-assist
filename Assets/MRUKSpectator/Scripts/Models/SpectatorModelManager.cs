using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Markers;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Whiteboard;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace MRUKSpectator.Models
{
    /// <summary>
    /// Coordinates uploading .glb/.obj 3D models (or spawning a 1:1 life-size chair),
    /// grounding them on the MRUK floor, and syncing position/yaw/scale between PC and Quest.
    /// </summary>
    public class SpectatorModelManager : MonoBehaviour
    {
        public static SpectatorModelManager Instance { get; private set; }

        public const int MaxUploadBytes = 30 * 1024 * 1024;

        private readonly Dictionary<string, UploadedModelObject> _models = new();
        private bool _subscribedServer;
        private bool _subscribedQuest;

        private UploadedModelObject _draggingModel;
        private Plane _dragFloorPlane;
        private Vector3 _dragWorldOffset;
        private float _lastDragBroadcastTime;

        public UploadedModelObject SelectedModel { get; private set; }
        public bool IsDraggingModel => _draggingModel != null;
        public int ModelCount => _models.Count;
        public string LastStatusMessage { get; private set; } = "";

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
            TrySubscribe();
        }

        private void Update()
        {
            TrySubscribe();
            if (QuestSender.Instance == null)
            {
                HandlePCInput();
            }
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_subscribedServer && SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnModelSpawnReceived -= HandleSpawnPacket;
                SpectatorServer.Instance.OnModelPoseReceived -= HandlePosePacket;
                SpectatorServer.Instance.OnModelDeleteReceived -= HandleDeletePacket;
                SpectatorServer.Instance.OnModelsClearReceived -= HandleClearPacket;
            }
            if (_subscribedQuest && QuestSender.Instance != null)
            {
                QuestSender.Instance.OnModelSpawnReceived -= HandleSpawnPacket;
                QuestSender.Instance.OnModelPoseReceived -= HandlePosePacket;
                QuestSender.Instance.OnModelDeleteReceived -= HandleDeletePacket;
                QuestSender.Instance.OnModelsClearReceived -= HandleClearPacket;
            }
        }

        private void TrySubscribe()
        {
            if (!_subscribedServer && SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnModelSpawnReceived += HandleSpawnPacket;
                SpectatorServer.Instance.OnModelPoseReceived += HandlePosePacket;
                SpectatorServer.Instance.OnModelDeleteReceived += HandleDeletePacket;
                SpectatorServer.Instance.OnModelsClearReceived += HandleClearPacket;
                _subscribedServer = true;
            }
            if (!_subscribedQuest && QuestSender.Instance != null)
            {
                QuestSender.Instance.OnModelSpawnReceived += HandleSpawnPacket;
                QuestSender.Instance.OnModelPoseReceived += HandlePosePacket;
                QuestSender.Instance.OnModelDeleteReceived += HandleDeletePacket;
                QuestSender.Instance.OnModelsClearReceived += HandleClearPacket;
                _subscribedQuest = true;
            }
        }

        public void UploadModelFromDisk()
        {
            string path = OpenModelFileDialog();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            FileInfo fi = new FileInfo(path);
            if (fi.Length <= 0 || fi.Length > MaxUploadBytes)
            {
                LastStatusMessage = fi.Length > MaxUploadBytes
                    ? $"File too large ({fi.Length / (1024 * 1024)}MB > 30MB max)"
                    : "Selected file is empty.";
                Debug.LogWarning($"[SpectatorModelManager] {LastStatusMessage}");
                return;
            }

            string ext = Path.GetExtension(path).ToLowerInvariant();
            byte format = ext == ".obj" ? (byte)1 : (byte)0;
            byte[] bytes = File.ReadAllBytes(path);
            string modelName = Path.GetFileNameWithoutExtension(path);

            SpawnModelFromBytes(bytes, format, modelName);
        }

        public void SpawnSampleChair()
        {
            SpawnModelFromBytes(Array.Empty<byte>(), 2, "LifeSizeChair");
        }

        public UploadedModelObject SpawnModelFromBytes(byte[] bytes, byte format, string modelName)
        {
            ComputeFloorSpawnPose(out Vector3 localPos, out Quaternion localRot);

            ModelSpawnPacket packet = new ModelSpawnPacket
            {
                modelId = Guid.NewGuid().ToString("N").Substring(0, 8),
                modelName = string.IsNullOrEmpty(modelName) ? "Model" : modelName,
                format = format,
                localPosition = localPos,
                localRotation = localRot,
                scale = 1.0f,
                fileBytes = bytes ?? Array.Empty<byte>()
            };

            UploadedModelObject obj = SpawnModelFromPacket(packet);
            if (obj == null) return null;

            BroadcastSpawn(packet);
            return obj;
        }

        public void RotateSelected(float degrees = 45f)
        {
            if (SelectedModel != null)
            {
                SelectedModel.RotateYaw(degrees, broadcast: true);
            }
        }

        public void ToggleSelectedCmScale()
        {
            if (SelectedModel == null) return;
            float nextScale = SelectedModel.ModelScale > 0.1f ? 0.01f : 1.0f;
            SelectedModel.SetRoomLocalPose(SelectedModel.RoomLocalPosition, SelectedModel.RoomLocalRotation, nextScale, broadcast: true);
        }

        public void DeleteSelected()
        {
            if (SelectedModel != null)
            {
                DeleteModel(SelectedModel.ModelId, broadcast: true);
            }
        }

        public void DeleteModel(string modelId, bool broadcast = true)
        {
            if (string.IsNullOrEmpty(modelId)) return;
            if (_models.TryGetValue(modelId, out UploadedModelObject obj))
            {
                if (SelectedModel == obj) SelectedModel = null;
                if (_draggingModel == obj) _draggingModel = null;
                if (obj != null) Destroy(obj.gameObject);
                _models.Remove(modelId);
            }

            if (broadcast)
            {
                if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
                    SpectatorServer.Instance.SendModelDelete(modelId);
                else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
                    QuestSender.Instance.SendModelDelete(modelId);
            }
        }

        public void ClearAllModels(bool broadcast = true)
        {
            SelectedModel = null;
            _draggingModel = null;
            foreach (var kv in _models)
            {
                if (kv.Value != null) Destroy(kv.Value.gameObject);
            }
            _models.Clear();
            LastStatusMessage = "";

            if (broadcast)
            {
                if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
                    SpectatorServer.Instance.SendModelsClear();
                else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
                    QuestSender.Instance.SendModelsClear();
            }
        }

        private void HandleSpawnPacket(ModelSpawnPacket packet) => SpawnModelFromPacket(packet);

        private void HandlePosePacket(ModelPosePacket pose)
        {
            if (!string.IsNullOrEmpty(pose.modelId) && _models.TryGetValue(pose.modelId, out UploadedModelObject obj) && obj != null)
            {
                obj.ApplyRemotePose(pose);
            }
        }

        private void HandleDeletePacket(string id) => DeleteModel(id, broadcast: false);
        private void HandleClearPacket() => ClearAllModels(broadcast: false);

        private UploadedModelObject SpawnModelFromPacket(ModelSpawnPacket packet)
        {
            GameObject visual = RuntimeModelLoader.LoadFromBytes(packet.fileBytes, packet.format, packet.modelName, out string error);
            if (visual == null)
            {
                LastStatusMessage = error ?? "Failed to load 3D model.";
                Debug.LogWarning($"[SpectatorModelManager] {LastStatusMessage}");
                return null;
            }

            if (_models.TryGetValue(packet.modelId, out UploadedModelObject existing) && existing != null)
            {
                existing.Initialize(packet, visual);
                SelectModel(existing);
                return existing;
            }

            GameObject go = new GameObject($"UploadedModel_{packet.modelName}_{packet.modelId}");
            UploadedModelObject obj = go.AddComponent<UploadedModelObject>();
            obj.Initialize(packet, visual);
            _models[packet.modelId] = obj;
            SelectModel(obj);

            Vector3 d = obj.CurrentDimensions;
            LastStatusMessage = $"{obj.ModelName}: {d.x:F2}x{d.z:F2}x{d.y:F2}m";
            return obj;
        }

        private void SelectModel(UploadedModelObject model)
        {
            if (SelectedModel != null && SelectedModel != model)
            {
                SelectedModel.SetSelected(false);
            }
            SelectedModel = model;
            if (SelectedModel != null)
            {
                SelectedModel.SetSelected(true);
            }
        }

        private void BroadcastSpawn(ModelSpawnPacket packet)
        {
            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                SpectatorServer.Instance.SendModelSpawn(packet);
            }
            else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
            {
                QuestSender.Instance.SendModelSpawn(packet);
            }
        }

        private void BroadcastPose(UploadedModelObject obj)
        {
            if (obj == null) return;
            ModelPosePacket pose = obj.ToPosePacket();
            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                SpectatorServer.Instance.SendModelPose(pose);
            }
            else if (QuestSender.Instance != null && QuestSender.Instance.IsConnected)
            {
                QuestSender.Instance.SendModelPose(pose);
            }
        }

        private void ComputeFloorSpawnPose(out Vector3 localPos, out Quaternion localRot)
        {
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            float floorWorldY = 0f;
            Vector3 centerWorld = Vector3.zero;

            if (room != null)
            {
                if (room.FloorAnchor != null)
                {
                    floorWorldY = room.FloorAnchor.transform.position.y;
                    centerWorld = room.FloorAnchor.transform.position;
                }
                else
                {
                    floorWorldY = room.transform.position.y;
                    centerWorld = room.GetRoomBounds().center;
                }
            }

            Vector3 spawnWorld = new Vector3(centerWorld.x, floorWorldY, centerWorld.z);
            Camera cam = Camera.main;
            if (cam != null)
            {
                Plane floor = new Plane(Vector3.up, new Vector3(0f, floorWorldY, 0f));
                Ray centerRay = new Ray(cam.transform.position, cam.transform.forward);
                if (floor.Raycast(centerRay, out float hitDist) && hitDist > 0.3f && hitDist < 8.0f)
                {
                    spawnWorld = centerRay.GetPoint(hitDist);
                }
            }

            Vector3 lookForward = cam != null
                ? Vector3.ProjectOnPlane(cam.transform.position - spawnWorld, Vector3.up)
                : Vector3.forward;
            if (lookForward.sqrMagnitude < 0.001f) lookForward = Vector3.forward;
            Quaternion worldRot = Quaternion.LookRotation(lookForward.normalized, Vector3.up);

            localPos = SupervisorRoomSpace.WorldToLocalPoint(room, spawnWorld);
            localRot = SupervisorRoomSpace.WorldToLocalRotation(room, worldRot);
        }

        private void HandlePCInput()
        {
            if (WhiteboardDraggable.AnyWhiteboardGrabbed) return;
            if (SpectatorMarkerManager.Instance != null && SpectatorMarkerManager.Instance.IsPlacementModeActive) return;
            if (SpectatorAnnotationManager.Instance != null && SpectatorAnnotationManager.Instance.IsToolActive) return;

            Camera cam = Camera.main;
            if (cam == null) return;

            bool isOverUI = false;
            try
            {
                if (EventSystem.current != null) isOverUI = EventSystem.current.IsPointerOverGameObject();
            }
            catch { }

            Vector2 mousePos = Vector2.zero;
            bool leftDown = false;
            bool leftHeld = false;
            bool leftUp = false;
            bool altHeld = false;
            bool deletePressed = false;
            float scrollY = 0f;

#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            if (mouse != null)
            {
                mousePos = mouse.position.ReadValue();
                leftDown = mouse.leftButton.wasPressedThisFrame;
                leftHeld = mouse.leftButton.isPressed;
                leftUp = mouse.leftButton.wasReleasedThisFrame;
                scrollY = mouse.scroll.ReadValue().y;
            }
            if (kb != null)
            {
                altHeld = kb.leftAltKey.isPressed || kb.rightAltKey.isPressed;
                deletePressed = kb.deleteKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame;
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                if (mousePos == Vector2.zero) mousePos = Input.mousePosition;
                if (!leftDown) leftDown = Input.GetMouseButtonDown(0);
                if (!leftHeld) leftHeld = Input.GetMouseButton(0);
                if (!leftUp) leftUp = Input.GetMouseButtonUp(0);
                if (!altHeld) altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
                if (!deletePressed) deletePressed = Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace);
                if (Mathf.Abs(scrollY) <= 0.0001f) scrollY = Input.GetAxis("Mouse ScrollWheel");
            }
            catch (InvalidOperationException) { }
#endif

            if (!isOverUI && leftDown)
            {
                Ray ray = cam.ScreenPointToRay(mousePos);
                if (Physics.Raycast(ray, out RaycastHit hit, 50f))
                {
                    UploadedModelObject model = hit.collider.GetComponentInParent<UploadedModelObject>();
                    if (model != null)
                    {
                        SelectModel(model);
                        _draggingModel = model;
                        _dragFloorPlane = new Plane(Vector3.up, model.transform.position);
                        if (_dragFloorPlane.Raycast(ray, out float enter))
                        {
                            Vector3 pt = ray.GetPoint(enter);
                            _dragWorldOffset = model.transform.position - pt;
                            _dragWorldOffset.y = 0f;
                        }
                        else
                        {
                            _dragWorldOffset = Vector3.zero;
                        }
                    }
                }
            }

            if (_draggingModel != null && leftHeld)
            {
                Ray ray = cam.ScreenPointToRay(mousePos);
                if (_dragFloorPlane.Raycast(ray, out float enter) && enter > 0.1f && enter < 30f)
                {
                    Vector3 targetWorld = ray.GetPoint(enter) + _dragWorldOffset;
                    targetWorld.y = _draggingModel.transform.position.y;
                    MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
                    Vector3 newLocal = SupervisorRoomSpace.WorldToLocalPoint(room, targetWorld);
                    _draggingModel.SetRoomLocalPose(new Vector3(newLocal.x, _draggingModel.RoomLocalPosition.y, newLocal.z),
                        _draggingModel.RoomLocalRotation, _draggingModel.ModelScale, broadcast: false);

                    if (Time.time - _lastDragBroadcastTime >= 0.05f)
                    {
                        _lastDragBroadcastTime = Time.time;
                        BroadcastPose(_draggingModel);
                    }
                }
            }

            if (_draggingModel != null && (leftUp || !leftHeld))
            {
                BroadcastPose(_draggingModel);
                _draggingModel = null;
            }

            if (SelectedModel != null && !isOverUI)
            {
                if (altHeld && Mathf.Abs(scrollY) > 0.001f)
                {
                    SelectedModel.RotateYaw(Mathf.Sign(scrollY) * 15f, broadcast: true);
                }
                if (deletePressed)
                {
                    DeleteSelected();
                }
            }
        }

        private static string OpenModelFileDialog()
        {
#if UNITY_EDITOR
            return UnityEditor.EditorUtility.OpenFilePanel("Upload 3D Model (.glb / .obj)", "", "glb,obj");
#elif UNITY_STANDALONE_WIN
            return WindowsFileDialog.OpenFile("Upload 3D Model (.glb / .obj)", "3D Models (*.glb;*.obj)\0*.glb;*.obj\0All Files (*.*)\0*.*\0\0");
#else
            return string.Empty;
#endif
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private static class WindowsFileDialog
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct OpenFileName
            {
                public int lStructSize;
                public IntPtr hwndOwner;
                public IntPtr hInstance;
                public string lpstrFilter;
                public string lpstrCustomFilter;
                public int nMaxCustFilter;
                public int nFilterIndex;
                public IntPtr lpstrFile;
                public int nMaxFile;
                public string lpstrFileTitle;
                public int nMaxFileTitle;
                public string lpstrInitialDir;
                public string lpstrTitle;
                public int Flags;
                public short nFileOffset;
                public short nFileExtension;
                public string lpstrDefExt;
                public IntPtr lCustData;
                public IntPtr lpfnHook;
                public string lpTemplateName;
                public IntPtr pvReserved;
                public int dwReserved;
                public int FlagsEx;
            }

            [DllImport("comdlg32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

            public static string OpenFile(string title, string filter)
            {
                const int maxChars = 1024;
                IntPtr fileBuf = Marshal.AllocHGlobal(maxChars * 2);
                try
                {
                    Marshal.WriteInt16(fileBuf, 0);
                    OpenFileName ofn = new OpenFileName
                    {
                        lStructSize = Marshal.SizeOf<OpenFileName>(),
                        lpstrFilter = filter,
                        nFilterIndex = 1,
                        lpstrFile = fileBuf,
                        nMaxFile = maxChars,
                        lpstrTitle = title,
                        Flags = 0x00081800 // OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_NOCHANGEDIR
                    };
                    return GetOpenFileNameW(ref ofn) ? Marshal.PtrToStringUni(fileBuf) : string.Empty;
                }
                catch
                {
                    return string.Empty;
                }
                finally
                {
                    Marshal.FreeHGlobal(fileBuf);
                }
            }
        }
#endif
    }
}
