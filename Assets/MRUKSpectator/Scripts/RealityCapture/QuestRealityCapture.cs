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
    /// Quest-side RGB-D capture component. Streams throttled live passthrough camera frames (PIP)
    /// and GPU-downsampled EnvironmentDepth frames (with aligned room-local projection matrices)
    /// for PC GPU TSDF volumetric reconstruction.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class QuestRealityCapture : MonoBehaviour
    {
        public static QuestRealityCapture Instance { get; private set; }

        [Header("PIP Stream")]
        [SerializeField] private float _pipSendHz = 25f;
        [SerializeField] private int _pipWidth = 640;
        [SerializeField] private int _pipHeight = 480;
        [SerializeField] private int _pipJpegQuality = 68;

        [Header("GPU Depth Stream (TSDF)")]
        [SerializeField] private float _depthSendHz = 10f;
        [SerializeField] private int _depthWidth = 160;
        [SerializeField] private int _depthHeight = 160;
        [SerializeField] private float _maxDepthMeters = 2.4f;

        public bool IsCameraPlaying => _pca != null && _pca.IsPlaying;
        public bool TsdfScanningEnabled { get; set; } = true;

        private PassthroughCameraAccess _pca;
        private EnvironmentDepthManager _depthMgr;
        private float _lastPipTime;
        private float _lastDepthTime;

        private RenderTexture _pipRt;
        private volatile bool _pipInFlight;

        private ComputeShader _depthDownsampleShader;
        private int _depthKernel = -1;
        private ComputeBuffer _packedDepthBuffer;
        private volatile bool _depthInFlight;
        private readonly List<Matrix4x4> _reprojMatrices = new(2);
        private bool _subscribed;

        private static readonly int EnvDepthTexId = Shader.PropertyToID("_EnvironmentDepthTexture");
        private static readonly int EnvDepthZParamsId = Shader.PropertyToID("_EnvironmentDepthZBufferParams");
        private static readonly int EnvDepthReprojId = Shader.PropertyToID("_EnvironmentDepthReprojectionMatrices");

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            _depthWidth = Mathf.Max(16, (_depthWidth / 2) * 2);
            _depthHeight = Mathf.Max(16, _depthHeight);
            _depthDownsampleShader = Resources.Load<ComputeShader>("QuestDepthDownsample");
            if (_depthDownsampleShader != null && _depthDownsampleShader.HasKernel("DownsampleDepth"))
            {
                _depthKernel = _depthDownsampleShader.FindKernel("DownsampleDepth");
            }
        }

        private void Start()
        {
            TrySubscribe();
            StartCoroutine(InitializeSensorsRoutine());
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;

            if (_subscribed && QuestSender.Instance != null)
            {
                QuestSender.Instance.OnTsdfControlReceived -= HandleTsdfControl;
            }

            if (_pipRt != null)
            {
                _pipRt.Release();
                Destroy(_pipRt);
            }

            _packedDepthBuffer?.Release();
            _packedDepthBuffer = null;
        }

        private void TrySubscribe()
        {
            if (_subscribed || QuestSender.Instance == null) return;
            QuestSender.Instance.OnTsdfControlReceived += HandleTsdfControl;
            _subscribed = true;
        }

        private void HandleTsdfControl(TsdfControlPacket ctrl)
        {
            if (ctrl.command == TsdfControlPacket.CmdSetScanning)
            {
                TsdfScanningEnabled = ctrl.param != 0;
                Debug.Log($"[QuestRealityCapture] PC set TSDF scanning: {(TsdfScanningEnabled ? "ON" : "PAUSED")}");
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

            _depthMgr = FindAnyObjectByType<EnvironmentDepthManager>(FindObjectsInactive.Include);
            if (_depthMgr == null)
            {
                var depthGo = new GameObject(nameof(EnvironmentDepthManager));
                _depthMgr = depthGo.AddComponent<EnvironmentDepthManager>();
                _depthMgr.OcclusionShadersMode = OcclusionShadersMode.SoftOcclusion;
                _depthMgr.RemoveHands = false;
            }
            if (!_depthMgr.gameObject.activeSelf) _depthMgr.gameObject.SetActive(true);
            _depthMgr.enabled = true;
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
            TrySubscribe();
            if (QuestSender.Instance == null || !QuestSender.Instance.IsConnected) return;

#if UNITY_ANDROID || UNITY_EDITOR
            try
            {
                if (OVRInput.GetDown(OVRInput.Button.Three, OVRInput.Controller.LTouch))
                {
                    TsdfScanningEnabled = !TsdfScanningEnabled;
                    Debug.Log($"[QuestRealityCapture] Quest toggled TSDF scanning: {(TsdfScanningEnabled ? "ON" : "PAUSED")}");
                }
            }
            catch
            {
                // Ignore when OVR runtime is inactive in Editor
            }
#endif

            // 1. Stream live RGB camera PIP frame at configured rate
            if (_pca != null && _pca.IsPlaying && Time.unscaledTime - _lastPipTime >= 1f / Mathf.Max(1f, _pipSendHz))
            {
                _lastPipTime = Time.unscaledTime;
                SendLivePipFrame();
            }

            // 2. Stream GPU-downsampled EnvironmentDepth frame for PC TSDF fusion
            if (TsdfScanningEnabled && Time.unscaledTime - _lastDepthTime >= 1f / Mathf.Max(1f, _depthSendHz))
            {
                _lastDepthTime = Time.unscaledTime;
                TrySendGpuDepthFrame();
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
            Matrix4x4 roomToWorld = room != null ? room.transform.localToWorldMatrix : Matrix4x4.identity;
            byte hasRgbMat = TryComputeRgbRoomToUv(roomToWorld, out Matrix4x4 rgbRoomToUv) ? (byte)1 : (byte)0;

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
                                jpegBytes = jpeg,
                                hasRgbRoomToUv = hasRgbMat,
                                rgbRoomToUv = rgbRoomToUv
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

        private void TrySendGpuDepthFrame()
        {
            if (_depthInFlight || _depthDownsampleShader == null || _depthKernel < 0) return;

            if (_depthMgr == null)
            {
                _depthMgr = FindAnyObjectByType<EnvironmentDepthManager>(FindObjectsInactive.Include);
            }
            if (_depthMgr == null || !_depthMgr.IsDepthAvailable) return;

            Texture depthTex = Shader.GetGlobalTexture(EnvDepthTexId);
            if (depthTex == null || depthTex.dimension != TextureDimension.Tex2DArray || depthTex.width < 16 || depthTex.height < 16)
            {
                return;
            }

            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            if (room == null) return;

            _reprojMatrices.Clear();
            Shader.GetGlobalMatrixArray(EnvDepthReprojId, _reprojMatrices);
            if (_reprojMatrices.Count == 0) return;

            Vector4 zParams = Shader.GetGlobalVector(EnvDepthZParamsId);
            if (Mathf.Abs(zParams.x) < 1e-6f) return;

            int outW = _depthWidth;
            int outH = _depthHeight;
            int packedCount = (outW * outH) / 2;
            if (_packedDepthBuffer == null || _packedDepthBuffer.count != packedCount)
            {
                _packedDepthBuffer?.Release();
                _packedDepthBuffer = new ComputeBuffer(packedCount, sizeof(uint));
            }

            _depthDownsampleShader.SetTexture(_depthKernel, EnvDepthTexId, depthTex);
            _depthDownsampleShader.SetInt("_SrcWidth", depthTex.width);
            _depthDownsampleShader.SetInt("_SrcHeight", depthTex.height);
            _depthDownsampleShader.SetInt("_OutWidth", outW);
            _depthDownsampleShader.SetInt("_OutHeight", outH);
            _depthDownsampleShader.SetVector("_DepthZParams", zParams);
            _depthDownsampleShader.SetFloat("_MaxDepthMeters", _maxDepthMeters);
            _depthDownsampleShader.SetBuffer(_depthKernel, "_PackedDepthMm", _packedDepthBuffer);

            int groupsX = Mathf.CeilToInt((outW / 2) / 8f);
            int groupsY = Mathf.CeilToInt(outH / 8f);
            _depthDownsampleShader.Dispatch(_depthKernel, groupsX, groupsY, 1);

            Matrix4x4 roomToWorld = room.transform.localToWorldMatrix;
            Matrix4x4 depthRoomToClip = _reprojMatrices[0] * roomToWorld;

            Vector3 eyeWorldPos = _pca != null && _pca.IsPlaying
                ? _pca.GetCameraPose().position
                : (Camera.main != null ? Camera.main.transform.position : Vector3.zero);
            Vector3 sensorOriginLocal = SupervisorRoomSpace.WorldToLocalPoint(room, eyeWorldPos);

            byte hasRgb = 0;
            Matrix4x4 rgbRoomToUv = Matrix4x4.identity;
            if (_pca != null && _pca.IsPlaying && TryComputeRgbRoomToUv(roomToWorld, out Matrix4x4 computedRgbMat))
            {
                hasRgb = 1;
                rgbRoomToUv = computedRgbMat;
            }

            QuestSender sender = QuestSender.Instance;
            string playerId = sender.PlayerId;
            float timestamp = Time.unscaledTime;

            _depthInFlight = true;
            AsyncGPUReadback.Request(_packedDepthBuffer, request =>
            {
                if (request.hasError || sender == null || !sender.IsConnected)
                {
                    _depthInFlight = false;
                    return;
                }

                byte[] rawDepthBytes = request.GetData<byte>().ToArray();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        byte[] compressed = DepthFramePacket.CompressDepthBytes(rawDepthBytes, rawDepthBytes.Length);
                        if (compressed != null && compressed.Length > 0 && sender.IsConnected)
                        {
                            sender.SendDepthFrame(new DepthFramePacket
                            {
                                playerId = playerId,
                                timestamp = timestamp,
                                width = (ushort)outW,
                                height = (ushort)outH,
                                depthRoomToClip = depthRoomToClip,
                                depthZParams = zParams,
                                sensorOriginLocal = sensorOriginLocal,
                                hasRgbCalibration = hasRgb,
                                rgbRoomToUv = rgbRoomToUv,
                                compressedDepthMm = compressed
                            });
                        }
                    }
                    catch
                    {
                        // Ignore compression/network errors during disconnect
                    }
                    finally
                    {
                        _depthInFlight = false;
                    }
                });
            });
        }

        private bool TryComputeRgbRoomToUv(Matrix4x4 roomToWorld, out Matrix4x4 rgbRoomToUv)
        {
            rgbRoomToUv = Matrix4x4.identity;
            if (_pca == null || !_pca.IsPlaying) return false;

            Vector2Int curRes = _pca.CurrentResolution;
            var intrinsics = _pca.Intrinsics;
            if (curRes.x <= 0 || curRes.y <= 0 || intrinsics.SensorResolution.x <= 0 || intrinsics.SensorResolution.y <= 0)
            {
                return false;
            }
            if (intrinsics.FocalLength.x <= 1f || intrinsics.FocalLength.y <= 1f) return false;

            Pose rgbPose = _pca.GetCameraPose();
            Vector2 sensorRes = intrinsics.SensorResolution;
            Vector2 currentRes = curRes;
            Vector2 scaleFactor = new Vector2(currentRes.x / sensorRes.x, currentRes.y / sensorRes.y);
            float maxScale = Mathf.Max(scaleFactor.x, scaleFactor.y);
            if (maxScale <= 0.0001f) return false;
            scaleFactor /= maxScale;

            float cropW = sensorRes.x * scaleFactor.x;
            float cropH = sensorRes.y * scaleFactor.y;
            float cropX = sensorRes.x * (1f - scaleFactor.x) * 0.5f;
            float cropY = sensorRes.y * (1f - scaleFactor.y) * 0.5f;
            if (cropW <= 1f || cropH <= 1f) return false;

            float scaleX = intrinsics.FocalLength.x / cropW;
            float offsetX = (intrinsics.PrincipalPoint.x - cropX) / cropW;
            float scaleY = intrinsics.FocalLength.y / cropH;
            float offsetY = (intrinsics.PrincipalPoint.y - cropY) / cropH;

            Matrix4x4 uvProj = Matrix4x4.identity;
            uvProj.m00 = scaleX;
            uvProj.m02 = offsetX;
            uvProj.m11 = scaleY;
            uvProj.m12 = offsetY;

            Matrix4x4 roomToCam = Matrix4x4.TRS(rgbPose.position, rgbPose.rotation, Vector3.one).inverse * roomToWorld;
            rgbRoomToUv = uvProj * roomToCam;
            return true;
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
