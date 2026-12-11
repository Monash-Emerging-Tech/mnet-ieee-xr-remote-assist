using System;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using UnityEngine;

namespace MRUKSpectator.RealityCapture
{
    /// <summary>
    /// PC-side manager that receives live Quest camera PIP frames and provides
    /// PIP-to-3D raycasting into the reconstructed environment.
    /// </summary>
    public class SpectatorCameraStreamManager : MonoBehaviour
    {
        public static SpectatorCameraStreamManager Instance { get; private set; }

        private bool _subscribed;

        public Texture2D LivePipTexture { get; private set; }
        public CameraFramePacket LatestCameraFrame { get; private set; }
        public float LastPipReceiveTime { get; private set; } = float.NegativeInfinity;
        public bool HasLivePipFrame => LivePipTexture != null && (Time.unscaledTime - LastPipReceiveTime) < 4.0f;

        public event Action OnCameraFrameUpdated;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            LivePipTexture = new Texture2D(4, 4, TextureFormat.RGB24, false)
            {
                name = "QuestLivePipTexture",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
        }

        private void Start()
        {
            TrySubscribe();
        }

        private void Update()
        {
            TrySubscribe();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;

            if (_subscribed && SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnCameraFrameReceived -= HandleCameraFrameReceived;
            }

            if (LivePipTexture != null) Destroy(LivePipTexture);
        }

        private void TrySubscribe()
        {
            if (_subscribed || SpectatorServer.Instance == null) return;
            SpectatorServer.Instance.OnCameraFrameReceived += HandleCameraFrameReceived;
            _subscribed = true;
        }

        private void HandleCameraFrameReceived(CameraFramePacket frame)
        {
            LatestCameraFrame = frame;
            LastPipReceiveTime = Time.unscaledTime;

            if (frame.jpegBytes != null && frame.jpegBytes.Length > 0 && LivePipTexture != null)
            {
                LivePipTexture.LoadImage(frame.jpegBytes, false);
            }

            OnCameraFrameUpdated?.Invoke();
        }

        public bool TryRaycastFromPipUV(Vector2 uv01, out RaycastHit hit)
        {
            hit = default;
            if (!HasLivePipFrame) return false;

            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            Vector3 worldOrigin = SupervisorRoomSpace.LocalToWorldPoint(room, LatestCameraFrame.camLocalPos);
            Quaternion worldRot = SupervisorRoomSpace.LocalToWorldRotation(room, LatestCameraFrame.camLocalRot);

            float vFov = LatestCameraFrame.verticalFovDegrees > 1f ? LatestCameraFrame.verticalFovDegrees : 68f;
            float aspect = LatestCameraFrame.aspect > 0.1f ? LatestCameraFrame.aspect : (4f / 3f);

            float halfTanY = Mathf.Tan(vFov * 0.5f * Mathf.Deg2Rad);
            float halfTanX = halfTanY * aspect;
            float x = (Mathf.Clamp01(uv01.x) * 2f - 1f) * halfTanX;
            float y = (Mathf.Clamp01(uv01.y) * 2f - 1f) * halfTanY;

            Vector3 worldDir = worldRot * new Vector3(x, y, 1f).normalized;
            Ray ray = new Ray(worldOrigin, worldDir);

            return Physics.Raycast(ray, out hit, 25f, ~0, QueryTriggerInteraction.Ignore);
        }
    }
}
