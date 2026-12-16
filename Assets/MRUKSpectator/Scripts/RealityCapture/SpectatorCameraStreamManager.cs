using System;
using System.Collections.Generic;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Visualization;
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
        private readonly Dictionary<string, CameraFramePacket> _framesByPlayer = new();
        private readonly Dictionary<string, float> _lastReceiveByPlayer = new();
        private readonly List<string> _playerOrder = new();

        public Texture2D LivePipTexture { get; private set; }
        public CameraFramePacket LatestCameraFrame { get; private set; }
        public string SelectedPlayerId { get; private set; }
        public float LastPipReceiveTime { get; private set; } = float.NegativeInfinity;
        public bool HasLivePipFrame => LivePipTexture != null && (Time.unscaledTime - LastPipReceiveTime) < 4.0f;
        public int ActiveCameraPlayerCount
        {
            get
            {
                int count = 0;
                float now = Time.unscaledTime;
                foreach (var kv in _lastReceiveByPlayer)
                {
                    if ((now - kv.Value) < 4.0f) count++;
                }
                return count;
            }
        }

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

        public void SelectPlayer(string playerId)
        {
            if (string.IsNullOrEmpty(playerId)) return;
            SelectedPlayerId = playerId;

            if (_framesByPlayer.TryGetValue(playerId, out CameraFramePacket frame) &&
                _lastReceiveByPlayer.TryGetValue(playerId, out float recvTime) &&
                (Time.unscaledTime - recvTime) < 4.0f)
            {
                LatestCameraFrame = frame;
                LastPipReceiveTime = recvTime;
                if (frame.jpegBytes != null && frame.jpegBytes.Length > 0 && LivePipTexture != null)
                {
                    LivePipTexture.LoadImage(frame.jpegBytes, false);
                }
                OnCameraFrameUpdated?.Invoke();
            }
            else
            {
                LatestCameraFrame = default;
                LastPipReceiveTime = float.NegativeInfinity;
                OnCameraFrameUpdated?.Invoke();
            }
        }

        public void SelectNextPlayer()
        {
            var candidates = new List<string>();
            float now = Time.unscaledTime;
            for (int i = 0; i < _playerOrder.Count; i++)
            {
                string id = _playerOrder[i];
                if (_lastReceiveByPlayer.TryGetValue(id, out float t) && (now - t) < 4.0f && !candidates.Contains(id))
                {
                    candidates.Add(id);
                }
            }
            if (SpectatorRoomManager.Instance != null)
            {
                List<string> roomIds = SpectatorRoomManager.Instance.GetPlayerIds();
                for (int i = 0; i < roomIds.Count; i++)
                {
                    if (!candidates.Contains(roomIds[i])) candidates.Add(roomIds[i]);
                }
            }
            if (candidates.Count == 0) return;

            int curIdx = candidates.IndexOf(SelectedPlayerId);
            int nextIdx = (curIdx + 1) % candidates.Count;
            SelectPlayer(candidates[nextIdx]);
        }

        private void HandleCameraFrameReceived(CameraFramePacket frame)
        {
            string pid = string.IsNullOrEmpty(frame.playerId) ? "Player_1" : frame.playerId;
            float now = Time.unscaledTime;
            _framesByPlayer[pid] = frame;
            _lastReceiveByPlayer[pid] = now;
            if (!_playerOrder.Contains(pid)) _playerOrder.Add(pid);

            if (string.IsNullOrEmpty(SelectedPlayerId) ||
                !_lastReceiveByPlayer.TryGetValue(SelectedPlayerId, out float selTime) ||
                (now - selTime) >= 4.0f)
            {
                SelectedPlayerId = pid;
            }

            if (!string.Equals(pid, SelectedPlayerId, StringComparison.Ordinal)) return;

            LatestCameraFrame = frame;
            LastPipReceiveTime = now;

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
