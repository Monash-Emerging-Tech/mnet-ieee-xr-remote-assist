using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Meta.XR;
using Meta.XR.EnvironmentDepth;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using UnityEngine;
using UnityEngine.Android;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace MRUKSpectator.RealityCapture
{
    /// <summary>
    /// Quest-side capture component. Streams throttled live passthrough camera frames (PIP)
    /// into MRUK room-local coordinates for the PC spectator.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class QuestRealityCapture : MonoBehaviour
    {
        public static QuestRealityCapture Instance { get; private set; }

        [Header("PIP Stream")]
        [SerializeField] private float _pipSendHz = 25f;
        [SerializeField] private int _pipWidth = 480;
        [SerializeField] private int _pipHeight = 360;
        [SerializeField] private int _pipJpegQuality = 55;

        public bool IsCameraPlaying => _pca != null && _pca.IsPlaying;

        private PassthroughCameraAccess _pca;
        private float _lastPipTime;

        private RenderTexture _pipRt;
        private volatile bool _pipInFlight;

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
            StartCoroutine(InitializeSensorsRoutine());
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;

            if (_pipRt != null)
            {
                _pipRt.Release();
                Destroy(_pipRt);
            }
        }

        private IEnumerator InitializeSensorsRoutine()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var missingPermissions = new List<string>();
            if (!Permission.HasUserAuthorizedPermission(OVRPermissionsRequester.ScenePermission))
            {
                missingPermissions.Add(OVRPermissionsRequester.ScenePermission);
            }
            if (!Permission.HasUserAuthorizedPermission(OVRPermissionsRequester.PassthroughCameraAccessPermission))
            {
                missingPermissions.Add(OVRPermissionsRequester.PassthroughCameraAccessPermission);
            }

            if (missingPermissions.Count > 0)
            {
                Permission.RequestUserPermissions(missingPermissions.ToArray());
                yield return new WaitForSeconds(0.5f);
            }
#endif
            yield return null;

            InitializeEnvironmentDepth();
            InitializePassthroughCamera();
        }

        private void InitializeEnvironmentDepth()
        {
            if (!EnvironmentDepthManager.IsSupported)
            {
                Debug.Log("[QuestRealityCapture] EnvironmentDepthManager not supported on this device/runtime.");
                return;
            }

            var depthMgr = FindAnyObjectByType<EnvironmentDepthManager>(FindObjectsInactive.Include);
            if (depthMgr == null)
            {
                var depthGo = new GameObject(nameof(EnvironmentDepthManager));
                depthMgr = depthGo.AddComponent<EnvironmentDepthManager>();
                depthMgr.OcclusionShadersMode = OcclusionShadersMode.SoftOcclusion;
                depthMgr.RemoveHands = false;
            }
            if (!depthMgr.gameObject.activeSelf) depthMgr.gameObject.SetActive(true);
            depthMgr.enabled = true;
        }

        private void InitializePassthroughCamera()
        {
            if (!PassthroughCameraAccess.IsSupported)
            {
                Debug.Log("[QuestRealityCapture] PassthroughCameraAccess not supported on this device/runtime.");
                return;
            }

            _pca = FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
            if (_pca == null)
            {
                GameObject camGo = new GameObject("PassthroughCamera_Left");
                camGo.transform.SetParent(transform, false);
                camGo.SetActive(false);

                _pca = camGo.AddComponent<PassthroughCameraAccess>();
                _pca.CameraPosition = PassthroughCameraAccess.CameraPositionType.Left;
                _pca.RequestedResolution = new Vector2Int(640, 480);
                _pca.MaxFramerate = 60;

                camGo.SetActive(true);
            }
        }

        private void Update()
        {
            if (QuestSender.Instance == null || !QuestSender.Instance.IsConnected) return;

            // Stream live RGB camera PIP frame at configured rate
            if (_pca != null && _pca.IsPlaying && Time.unscaledTime - _lastPipTime >= 1f / Mathf.Max(1f, _pipSendHz))
            {
                _lastPipTime = Time.unscaledTime;
                SendLivePipFrame();
            }
        }

        private void SendLivePipFrame()
        {
            if (_pipInFlight || _pca == null || !_pca.IsPlaying) return;
            Texture src = _pca.GetTexture();
            if (src == null) return;

            int w = _pipWidth;
            int h = _pipHeight;
            if (_pipRt == null || _pipRt.width != w || _pipRt.height != h)
            {
                if (_pipRt != null)
                {
                    _pipRt.Release();
                    Destroy(_pipRt);
                }
                _pipRt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
                _pipRt.Create();
            }

            Graphics.Blit(src, _pipRt);

            Pose camPose = _pca.GetCameraPose();
            ComputeCameraFovAndAspect(out float vFov, out float aspect);
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();

            string playerId = QuestSender.Instance.PlayerId;
            Vector3 localPos = SupervisorRoomSpace.WorldToLocalPoint(room, camPose.position);
            Quaternion localRot = SupervisorRoomSpace.WorldToLocalRotation(room, camPose.rotation);
            int quality = _pipJpegQuality;
            QuestSender sender = QuestSender.Instance;

            _pipInFlight = true;
            AsyncGPUReadback.Request(_pipRt, 0, TextureFormat.RGB24, request =>
            {
                if (request.hasError || sender == null || !sender.IsConnected)
                {
                    _pipInFlight = false;
                    return;
                }

                byte[] rawRgb = request.GetData<byte>().ToArray();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        byte[] jpeg = ImageConversion.EncodeArrayToJPG(rawRgb, GraphicsFormat.R8G8B8_UNorm, (uint)w, (uint)h, 0, quality);
                        if (jpeg != null && jpeg.Length > 0 && sender.IsConnected)
                        {
                            sender.SendCameraFrame(new CameraFramePacket
                            {
                                playerId = playerId,
                                camLocalPos = localPos,
                                camLocalRot = localRot,
                                verticalFovDegrees = vFov,
                                aspect = aspect,
                                jpegBytes = jpeg
                            });
                        }
                    }
                    catch
                    {
                        // Ignore encoding/network errors during disconnect
                    }
                    finally
                    {
                        _pipInFlight = false;
                    }
                });
            });
        }

        private void ComputeCameraFovAndAspect(out float vFovDegrees, out float aspect)
        {
            vFovDegrees = 68f;
            aspect = 4f / 3f;
            if (_pca == null || !_pca.IsPlaying) return;

            Vector2Int curRes = _pca.CurrentResolution;
            var intrinsics = _pca.Intrinsics;
            if (curRes.x <= 0 || curRes.y <= 0) return;

            aspect = curRes.x / (float)curRes.y;
            if (intrinsics.FocalLength.y > 1f && intrinsics.SensorResolution.x > 0 && intrinsics.SensorResolution.y > 0)
            {
                Vector2 sensorRes = intrinsics.SensorResolution;
                Vector2 currentRes = curRes;
                Vector2 scaleFactor = new Vector2(currentRes.x / sensorRes.x, currentRes.y / sensorRes.y);
                float maxScale = Mathf.Max(scaleFactor.x, scaleFactor.y);
                if (maxScale > 0.0001f) scaleFactor /= maxScale;
                float cropHeight = sensorRes.y * scaleFactor.y;
                vFovDegrees = 2f * Mathf.Atan((cropHeight * 0.5f) / intrinsics.FocalLength.y) * Mathf.Rad2Deg;
            }
        }
    }
}
