using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;
using MRUKSpectator.Supervisor;
using MRUKSpectator.Visualization;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace MRUKSpectator.RealityCapture
{
    /// <summary>
    /// PC-side GPU Volumetric TSDF Fusion + Bilateral Depth Filtering + Incremental GPU Marching Cubes.
    /// Accumulates real-time Quest 3 depth + RGB streams into smooth, vertex-colored, collider-backed 3D meshes
    /// aligned to MRUK room-local space.
    /// </summary>
    public class SpectatorTsdfManager : MonoBehaviour
    {
        public static SpectatorTsdfManager Instance { get; private set; }

        public const int ChunkSize = 32;
        public const int ChunkVoxelCount = ChunkSize * ChunkSize * ChunkSize; // 32,768
        public const int DirX = 64;
        public const int DirY = 32;
        public const int DirZ = 64;
        public const int DirTotal = DirX * DirY * DirZ;
        public const int MaxChunks = 512;
        public const int MaxBatchChunks = 8;
        public const int MaxTrisPerChunk = 12288;
        public const int MaxVertsPerChunk = MaxTrisPerChunk * 3;
        public const int MaxKeyframes = 12;
        public const int KeyframeRgbWidth = 640;
        public const int KeyframeRgbHeight = 480;
        public const int KeyframeDepthWidth = 160;
        public const int KeyframeDepthHeight = 160;

        private static readonly Vector3Int MinChunkCoord = new(-32, -6, -32);

        [StructLayout(LayoutKind.Sequential)]
        private struct McVertex
        {
            public Vector3 pos;
            public Vector3 normal;
            public uint colorRgba;
        }

        private static readonly VertexAttributeDescriptor[] McVertexLayout =
        {
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4)
        };

        private class ChunkRecord
        {
            public Vector3Int ChunkCoord;
            public int PoolSlot;
            public GameObject GameObject;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public MeshCollider Collider;
            public Mesh Mesh;
            public int TriangleCount;
        }

        [Header("TSDF Volume Settings")]
        [SerializeField] private float _voxelSizeMeters = 0.015f; // 1.5 cm default; toggleable to 1.0 cm
        [SerializeField] private float _truncationVoxels = 3.5f;
        [SerializeField] private float _maxWeight = 48f;
        [SerializeField] private float _depthEdgeSigma = 0.045f;
        [SerializeField] private float _maxIntegrationDistance = 2.2f;
        [SerializeField] private float _minSurfaceWeight = 2.5f;
        [SerializeField] private int _collidersPerFrame = 8;
        [SerializeField] private float _roomClipMargin = 0.08f;

        public bool IsScanningEnabled { get; private set; } = true;
        public bool IsMeshVisible { get; private set; } = true;
        public int AllocatedChunkCount => _chunkList.Count;
        public int MaxChunkCount => MaxChunks;
        public int TotalTriangleCount { get; private set; }
        public int ProcessedDepthFrames { get; private set; }
        public float VoxelSizeMeters => _voxelSizeMeters;

        public event Action OnTsdfChanged;

        private ComputeShader _fusionShader;
        private ComputeShader _mcShader;
        private int _kClearChunk = -1;
        private int _kFilterDepth = -1;
        private int _kIntegrateChunks = -1;
        private int _kCopyRgbKeyframe = -1;
        private int _kCopyDepthKeyframe = -1;
        private int _kResetBatchCounts = -1;
        private int _kMarchDirtyChunks = -1;

        private ComputeBuffer _voxelPoolBuffer;
        private ComputeBuffer _chunkDirBuffer;
        private ComputeBuffer _edgeTableBuffer;
        private ComputeBuffer _triTableBuffer;
        private ComputeBuffer _integrateChunkInfoBuffer;
        private ComputeBuffer _marchChunkInfoBuffer;
        private ComputeBuffer _batchTriCountsBuffer;
        private ComputeBuffer _batchVerticesBuffer;
        private ComputeBuffer _rawDepthBuffer;
        private ComputeBuffer _filteredDepthBuffer;

        private int _currentDepthPixelCapacity;
        private int[] _chunkDirectoryHost;
        private ushort[] _depthMmScratch = Array.Empty<ushort>();
        private uint[] _rawPackedDepthHost = Array.Empty<uint>();
        private int[] _sequentialIndices;

        private readonly Dictionary<Vector3Int, ChunkRecord> _chunks = new();
        private readonly List<ChunkRecord> _chunkList = new();
        private readonly List<Vector3Int> _touchedChunksScratch = new(128);
        private readonly HashSet<Vector3Int> _touchedChunksSet = new();
        private readonly List<Vector4IntDummy> _batchChunkInfosScratch = new(MaxChunks);
        private readonly Queue<Vector3Int> _dirtyMarchQueue = new();
        private readonly HashSet<Vector3Int> _dirtyMarchSet = new();
        private readonly Queue<Vector3Int> _dirtyColliderQueue = new();
        private readonly HashSet<Vector3Int> _dirtyColliderSet = new();

        private readonly ChunkRecord[] _inFlightRecords = new ChunkRecord[MaxBatchChunks];
        private uint[] _inFlightCounts = new uint[MaxBatchChunks];
        private int _inFlightBatchSize;
        private bool _mcReadbackInFlight;
        private int _volumeEpoch;
        private bool _subscribed;
        private bool _destroyed;
        private bool _gpuReady;

        private Transform _meshRoot;
        private Material _tsdfMaterial;
        private Texture2D _fallbackWhiteTex;

        // MRUK room-local boundary clip box
        private MRUKRoom _cachedClipRoom;
        private bool _hasRoomClipBounds;
        private Vector3 _roomClipMin;
        private Vector3 _roomClipMax;

        // Depth-aware projective keyframe ring buffer
        private RenderTexture _keyframeRgbArray;
        private RenderTexture _keyframeDepthArray;
        private readonly Matrix4x4[] _keyframeRgbMatrices = new Matrix4x4[MaxKeyframes];
        private readonly Matrix4x4[] _keyframeDepthMatrices = new Matrix4x4[MaxKeyframes];
        private readonly Vector4[] _keyframeDepthZParams = new Vector4[MaxKeyframes];
        private readonly Vector4[] _keyframeOrigins = new Vector4[MaxKeyframes];
        private int _keyframeCount;
        private int _nextKeyframeSlot;
        private bool _hasLastKeyframePose;
        private Vector3 _lastKeyframeOriginLocal;
        private Vector3 _lastKeyframeForwardLocal = Vector3.forward;
        private float _lastKeyframeTime = float.NegativeInfinity;

        private struct Vector4IntDummy
        {
            public int x, y, z, w;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            GameObject rootGo = new GameObject("TsdfReconstructionRoot");
            _meshRoot = rootGo.transform;

            _sequentialIndices = new int[MaxVertsPerChunk];
            for (int i = 0; i < MaxVertsPerChunk; i++)
            {
                _sequentialIndices[i] = i;
            }

            InitializeMaterialAndFallbackTex();
            InitializeKeyframeResources();
            InitializeGpuResources();
        }

        private void Start()
        {
            TrySubscribe();
        }

        private void Update()
        {
            TrySubscribe();
            SyncRootToRoom();

            if (!_gpuReady) return;

            DispatchNextMarchingCubesBatch();
            RefreshDirtyColliders();
        }

        private void OnDestroy()
        {
            _destroyed = true;
            _volumeEpoch++;
            if (Instance == this) Instance = null;

            if (_subscribed && SpectatorServer.Instance != null)
            {
                SpectatorServer.Instance.OnDepthFrameReceived -= HandleDepthFrameReceived;
                SpectatorServer.Instance.OnTsdfClearReceived -= HandleRemoteTsdfClear;
            }

            DestroyAllChunkObjects();
            if (_meshRoot != null) Destroy(_meshRoot.gameObject);
            if (_tsdfMaterial != null) Destroy(_tsdfMaterial);
            if (_fallbackWhiteTex != null) Destroy(_fallbackWhiteTex);
            ReleaseKeyframeResources();

            ReleaseComputeBuffers();
        }

        private void TrySubscribe()
        {
            if (_subscribed || SpectatorServer.Instance == null) return;
            SpectatorServer.Instance.OnDepthFrameReceived += HandleDepthFrameReceived;
            SpectatorServer.Instance.OnTsdfClearReceived += HandleRemoteTsdfClear;
            _subscribed = true;
        }

        private void InitializeMaterialAndFallbackTex()
        {
            Shader shader = Resources.Load<Shader>("SpectatorTsdfLit")
                         ?? Shader.Find("MRUKSpectator/TsdfVertexColorLit")
                         ?? Shader.Find("Universal Render Pipeline/Lit")
                         ?? Shader.Find("Standard");

            _tsdfMaterial = new Material(shader)
            {
                name = "SpectatorTsdfVertexColorMat"
            };
            if (_tsdfMaterial.HasProperty("_Color")) _tsdfMaterial.SetColor("_Color", Color.white);
            if (_tsdfMaterial.HasProperty("_BaseColor")) _tsdfMaterial.SetColor("_BaseColor", Color.white);

            _fallbackWhiteTex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            _fallbackWhiteTex.SetPixels(new[] { Color.white, Color.white, Color.white, Color.white });
            _fallbackWhiteTex.Apply(false);
        }

        private void InitializeGpuResources()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Debug.LogError("[SpectatorTsdfManager] Compute shaders are not supported on this GPU.");
                return;
            }

            _fusionShader = Resources.Load<ComputeShader>("TsdfVolumeFusion");
            _mcShader = Resources.Load<ComputeShader>("MarchingCubesChunk");
            if (_fusionShader == null || _mcShader == null)
            {
                Debug.LogError("[SpectatorTsdfManager] Missing TsdfVolumeFusion or MarchingCubesChunk compute shader in Resources.");
                return;
            }

            _kClearChunk = _fusionShader.FindKernel("ClearChunk");
            _kFilterDepth = _fusionShader.FindKernel("FilterDepth");
            _kIntegrateChunks = _fusionShader.FindKernel("IntegrateActiveChunks");
            _kCopyRgbKeyframe = _fusionShader.FindKernel("CopyRgbToKeyframeSlice");
            _kCopyDepthKeyframe = _fusionShader.FindKernel("CopyDepthToKeyframeSlice");
            _kResetBatchCounts = _mcShader.FindKernel("ResetBatchCounts");
            _kMarchDirtyChunks = _mcShader.FindKernel("MarchDirtyChunks");

            _chunkDirectoryHost = new int[DirTotal];
            Array.Fill(_chunkDirectoryHost, -1);

            _voxelPoolBuffer = new ComputeBuffer(MaxChunks * ChunkVoxelCount, sizeof(uint) * 2);
            _chunkDirBuffer = new ComputeBuffer(DirTotal, sizeof(int));
            _chunkDirBuffer.SetData(_chunkDirectoryHost);

            _edgeTableBuffer = new ComputeBuffer(MarchingCubesTables.EdgeTable.Length, sizeof(int));
            _edgeTableBuffer.SetData(MarchingCubesTables.EdgeTable);

            _triTableBuffer = new ComputeBuffer(MarchingCubesTables.TriTable.Length, sizeof(int));
            _triTableBuffer.SetData(MarchingCubesTables.TriTable);

            _integrateChunkInfoBuffer = new ComputeBuffer(MaxChunks, sizeof(int) * 4);
            _marchChunkInfoBuffer = new ComputeBuffer(MaxBatchChunks, sizeof(int) * 4);
            _batchTriCountsBuffer = new ComputeBuffer(16, sizeof(uint));
            _batchVerticesBuffer = new ComputeBuffer(MaxBatchChunks * MaxVertsPerChunk, Marshal.SizeOf<McVertex>());

            _gpuReady = true;
            Debug.Log($"[SpectatorTsdfManager] Initialized GPU TSDF pool ({MaxChunks} x 32^3 chunks, 128 MB VRAM, voxel={_voxelSizeMeters * 100f:F1}cm).");
        }

        private void EnsureDepthBuffers(int pixelCount)
        {
            if (pixelCount <= _currentDepthPixelCapacity && _rawDepthBuffer != null && _filteredDepthBuffer != null)
            {
                return;
            }

            _rawDepthBuffer?.Release();
            _filteredDepthBuffer?.Release();

            _currentDepthPixelCapacity = Mathf.Max(pixelCount, 128 * 128);
            int uintCount = (_currentDepthPixelCapacity + 1) / 2;
            _rawDepthBuffer = new ComputeBuffer(uintCount, sizeof(uint));
            _filteredDepthBuffer = new ComputeBuffer(_currentDepthPixelCapacity, sizeof(float));

            if (_depthMmScratch.Length < _currentDepthPixelCapacity)
            {
                _depthMmScratch = new ushort[_currentDepthPixelCapacity];
            }
            if (_rawPackedDepthHost.Length < uintCount)
            {
                _rawPackedDepthHost = new uint[uintCount];
            }
        }

        private void ReleaseComputeBuffers()
        {
            _voxelPoolBuffer?.Release(); _voxelPoolBuffer = null;
            _chunkDirBuffer?.Release(); _chunkDirBuffer = null;
            _edgeTableBuffer?.Release(); _edgeTableBuffer = null;
            _triTableBuffer?.Release(); _triTableBuffer = null;
            _integrateChunkInfoBuffer?.Release(); _integrateChunkInfoBuffer = null;
            _marchChunkInfoBuffer?.Release(); _marchChunkInfoBuffer = null;
            _batchTriCountsBuffer?.Release(); _batchTriCountsBuffer = null;
            _batchVerticesBuffer?.Release(); _batchVerticesBuffer = null;
            _rawDepthBuffer?.Release(); _rawDepthBuffer = null;
            _filteredDepthBuffer?.Release(); _filteredDepthBuffer = null;
            _gpuReady = false;
        }

        private void SyncRootToRoom()
        {
            if (_meshRoot == null) return;
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            if (room != null)
            {
                _meshRoot.SetPositionAndRotation(room.transform.position, room.transform.rotation);
            }
        }

        public void ToggleScanning()
        {
            IsScanningEnabled = !IsScanningEnabled;
            if (SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                SpectatorServer.Instance.SendTsdfControl(TsdfControlPacket.CmdSetScanning, IsScanningEnabled ? (byte)1 : (byte)0);
            }
            OnTsdfChanged?.Invoke();
        }

        public void SetMeshVisible(bool visible)
        {
            IsMeshVisible = visible;
            if (_meshRoot != null)
            {
                _meshRoot.gameObject.SetActive(visible);
            }
            OnTsdfChanged?.Invoke();
        }

        public void SetTemporarilyHidden(bool hidden)
        {
            if (_meshRoot != null)
            {
                _meshRoot.gameObject.SetActive(!hidden && IsMeshVisible);
            }
        }

        public void CycleVoxelResolution()
        {
            _voxelSizeMeters = _voxelSizeMeters > 0.0125f ? 0.010f : 0.015f;
            ClearVolume(broadcast: false);
        }

        public void ClearVolume(bool broadcast = true)
        {
            _volumeEpoch++;
            _mcReadbackInFlight = false;
            _inFlightBatchSize = 0;
            _dirtyMarchQueue.Clear();
            _dirtyMarchSet.Clear();
            _dirtyColliderQueue.Clear();
            _dirtyColliderSet.Clear();
            DestroyAllChunkObjects();

            TotalTriangleCount = 0;
            ProcessedDepthFrames = 0;
            _keyframeCount = 0;
            _nextKeyframeSlot = 0;
            _hasLastKeyframePose = false;
            PushKeyframeUniforms();

            if (_chunkDirectoryHost != null && _chunkDirBuffer != null)
            {
                Array.Fill(_chunkDirectoryHost, -1);
                _chunkDirBuffer.SetData(_chunkDirectoryHost);
            }

            if (broadcast && SpectatorServer.Instance != null && SpectatorServer.Instance.IsRunning)
            {
                SpectatorServer.Instance.SendTsdfControl(TsdfControlPacket.CmdClearVolume, 0);
            }

            OnTsdfChanged?.Invoke();
        }

        private void HandleRemoteTsdfClear()
        {
            ClearVolume(broadcast: false);
        }

        private void HandleDepthFrameReceived(DepthFramePacket packet)
        {
            if (!_gpuReady || !IsScanningEnabled) return;
            if (SpectatorRoomManager.Instance == null || !SpectatorRoomManager.Instance.HasRoomLoaded) return;
            if (packet.width < 16 || packet.height < 16 || packet.width > 512 || packet.height > 512) return;
            if (Mathf.Abs(packet.depthZParams.x) < 1e-6f) return;

            UpdateRoomClipBounds();
            if (!_hasRoomClipBounds) return;

            int pixelCount = packet.width * packet.height;
            EnsureDepthBuffers(pixelCount);

            if (!DepthFramePacket.TryDecompressDepthMm(packet.compressedDepthMm, pixelCount, _depthMmScratch))
            {
                return;
            }

            // Pack ushort depth array into uint words for RawDepthBuffer
            int uintCount = (pixelCount + 1) / 2;
            Buffer.BlockCopy(_depthMmScratch, 0, _rawPackedDepthHost, 0, pixelCount * sizeof(ushort));
            if ((pixelCount & 1) == 1)
            {
                _rawPackedDepthHost[uintCount - 1] &= 0xFFFFu;
            }
            _rawDepthBuffer.SetData(_rawPackedDepthHost, 0, 0, uintCount);

            float truncationDist = _voxelSizeMeters * _truncationVoxels;

            // Collect and allocate spatial chunks touched by the depth surface shell
            CollectAndAllocateTouchedChunks(packet, truncationDist);
            if (_touchedChunksScratch.Count == 0) return;

            // 1. Bilateral edge-preserving depth filter pass
            _fusionShader.SetInt("_DepthWidth", packet.width);
            _fusionShader.SetInt("_DepthHeight", packet.height);
            _fusionShader.SetFloat("_DepthEdgeSigma", _depthEdgeSigma);
            _fusionShader.SetBuffer(_kFilterDepth, "_RawPackedDepthMm", _rawDepthBuffer);
            _fusionShader.SetBuffer(_kFilterDepth, "_FilteredDepthMeters", _filteredDepthBuffer);

            int filterGroupsX = Mathf.CeilToInt(packet.width / 8f);
            int filterGroupsY = Mathf.CeilToInt(packet.height / 8f);
            _fusionShader.Dispatch(_kFilterDepth, filterGroupsX, filterGroupsY, 1);

            // 2. Integrate active chunks into GPU TSDF voxel pool
            _batchChunkInfosScratch.Clear();
            int integrateCount = Mathf.Min(_touchedChunksScratch.Count, MaxChunks);
            for (int i = 0; i < integrateCount; i++)
            {
                Vector3Int coord = _touchedChunksScratch[i];
                if (_chunks.TryGetValue(coord, out ChunkRecord rec))
                {
                    _batchChunkInfosScratch.Add(new Vector4IntDummy
                    {
                        x = coord.x,
                        y = coord.y,
                        z = coord.z,
                        w = rec.PoolSlot
                    });

                    EnqueueDirtyMarch(coord);
                }
            }

            if (_batchChunkInfosScratch.Count == 0) return;

            _integrateChunkInfoBuffer.SetData(_batchChunkInfosScratch, 0, 0, _batchChunkInfosScratch.Count);

            var camMgr = SpectatorCameraStreamManager.Instance;
            Matrix4x4 latestRgbRoomToUv = packet.rgbRoomToUv;
            Vector3 rgbOriginLocal = packet.sensorOriginLocal;
            bool useRgb = camMgr != null &&
                          (Time.unscaledTime - camMgr.LastPipReceiveTime) < 0.25f &&
                          camMgr.LivePipTexture != null &&
                          camMgr.TryGetLatestRgbProjection(out latestRgbRoomToUv, out rgbOriginLocal) &&
                          Vector3.Distance(packet.sensorOriginLocal, rgbOriginLocal) < 0.35f;

            Texture rgbTex = useRgb ? camMgr.LivePipTexture : _fallbackWhiteTex;

            if (useRgb)
            {
                TryCaptureKeyframe(camMgr, packet, latestRgbRoomToUv, rgbOriginLocal);
            }

            _fusionShader.SetBuffer(_kIntegrateChunks, "_VoxelPool", _voxelPoolBuffer);
            _fusionShader.SetBuffer(_kIntegrateChunks, "_FilteredDepthMeters", _filteredDepthBuffer);
            _fusionShader.SetBuffer(_kIntegrateChunks, "_BatchChunkInfos", _integrateChunkInfoBuffer);
            _fusionShader.SetTexture(_kIntegrateChunks, "_RgbTexture", rgbTex);
            _fusionShader.SetInt("_HasRgb", useRgb ? 1 : 0);
            _fusionShader.SetMatrix("_RgbRoomToUv", latestRgbRoomToUv);
            _fusionShader.SetMatrix("_DepthRoomToClip", packet.depthRoomToClip);
            _fusionShader.SetVector("_DepthZParams", packet.depthZParams);
            _fusionShader.SetVector("_SensorOriginLocal", packet.sensorOriginLocal);
            _fusionShader.SetFloat("_VoxelSize", _voxelSizeMeters);
            _fusionShader.SetFloat("_TruncationDist", truncationDist);
            _fusionShader.SetFloat("_MaxWeight", _maxWeight);
            _fusionShader.SetFloat("_MaxIntegrationDepth", _maxIntegrationDistance);
            _fusionShader.SetInt("_UseRoomClip", _hasRoomClipBounds ? 1 : 0);
            _fusionShader.SetVector("_RoomClipMin", _roomClipMin);
            _fusionShader.SetVector("_RoomClipMax", _roomClipMax);
            _fusionShader.SetInt("_BatchChunkCount", _batchChunkInfosScratch.Count);

            _fusionShader.Dispatch(_kIntegrateChunks, _batchChunkInfosScratch.Count * 4, 4, 4);

            ProcessedDepthFrames++;
            OnTsdfChanged?.Invoke();
        }

        private void CollectAndAllocateTouchedChunks(DepthFramePacket packet, float truncationDist)
        {
            _touchedChunksScratch.Clear();
            _touchedChunksSet.Clear();

            Matrix4x4 clipToRoom = packet.depthRoomToClip.inverse;
            float invChunkWorld = 1f / (_voxelSizeMeters * ChunkSize);
            int width = packet.width;
            int height = packet.height;
            float zFactor = packet.depthZParams.x;
            float zOffset = packet.depthZParams.y;
            Vector3 origin = packet.sensorOriginLocal;
            float pad = truncationDist + _voxelSizeMeters * 1.5f;

            bool dirDirty = false;
            const int stride = 4;

            ushort maxDepthMm = (ushort)Mathf.Clamp(Mathf.RoundToInt(_maxIntegrationDistance * 1000f), 300, 6000);
            for (int py = 2; py < height - 2; py += stride)
            {
                float ndcY = ((py + 0.5f) / height) * 2f - 1f;
                int rowOffset = py * width;
                for (int px = 2; px < width - 2; px += stride)
                {
                    ushort mm = _depthMmScratch[rowOffset + px];
                    if (mm < 150 || mm > maxDepthMm) continue;

                    float linearDepth = mm * 0.001f;
                    float ndcZ = (zFactor / linearDepth) - zOffset;
                    float ndcX = ((px + 0.5f) / width) * 2f - 1f;

                    Vector4 clipH = new Vector4(ndcX, ndcY, ndcZ, 1f);
                    Vector4 roomH = clipToRoom * clipH;
                    if (Mathf.Abs(roomH.w) < 1e-5f) continue;

                    Vector3 hitLocal = new Vector3(roomH.x / roomH.w, roomH.y / roomH.w, roomH.z / roomH.w);
                    if (_hasRoomClipBounds &&
                        (hitLocal.x < _roomClipMin.x || hitLocal.x > _roomClipMax.x ||
                         hitLocal.y < _roomClipMin.y || hitLocal.y > _roomClipMax.y ||
                         hitLocal.z < _roomClipMin.z || hitLocal.z > _roomClipMax.z))
                    {
                        continue;
                    }

                    Vector3 rayDir = (hitLocal - origin);
                    float distSq = rayDir.sqrMagnitude;
                    if (distSq < 0.01f || distSq > 49f) continue;
                    rayDir /= Mathf.Sqrt(distSq);

                    Vector3 pNear = hitLocal - rayDir * pad;
                    Vector3 pFar = hitLocal + rayDir * pad;

                    Vector3 minP = Vector3.Min(pNear, pFar) - new Vector3(_voxelSizeMeters, _voxelSizeMeters, _voxelSizeMeters);
                    Vector3 maxP = Vector3.Max(pNear, pFar) + new Vector3(_voxelSizeMeters, _voxelSizeMeters, _voxelSizeMeters);
                    if (_hasRoomClipBounds)
                    {
                        minP = Vector3.Max(minP, _roomClipMin);
                        maxP = Vector3.Min(maxP, _roomClipMax);
                        if (minP.x > maxP.x || minP.y > maxP.y || minP.z > maxP.z) continue;
                    }

                    int cxMin = Mathf.FloorToInt(minP.x * invChunkWorld);
                    int cyMin = Mathf.FloorToInt(minP.y * invChunkWorld);
                    int czMin = Mathf.FloorToInt(minP.z * invChunkWorld);
                    int cxMax = Mathf.FloorToInt(maxP.x * invChunkWorld);
                    int cyMax = Mathf.FloorToInt(maxP.y * invChunkWorld);
                    int czMax = Mathf.FloorToInt(maxP.z * invChunkWorld);

                    for (int cz = czMin; cz <= czMax; cz++)
                    for (int cy = cyMin; cy <= cyMax; cy++)
                    for (int cx = cxMin; cx <= cxMax; cx++)
                    {
                        Vector3Int coord = new Vector3Int(cx, cy, cz);
                        if (!IsInDirectoryBounds(coord, out int dirIdx)) continue;

                        if (_chunkDirectoryHost[dirIdx] < 0)
                        {
                            if (_chunkList.Count >= MaxChunks) continue;
                            AllocateNewChunk(coord, dirIdx);
                            dirDirty = true;
                        }

                        if (_touchedChunksSet.Add(coord))
                        {
                            _touchedChunksScratch.Add(coord);
                        }

                        // Ensure negative-face neighbors overlapping border cells also remesh cleanly
                        Vector3Int nx = new Vector3Int(cx - 1, cy, cz);
                        if (_chunks.ContainsKey(nx)) EnqueueDirtyMarch(nx);
                        Vector3Int ny = new Vector3Int(cx, cy - 1, cz);
                        if (_chunks.ContainsKey(ny)) EnqueueDirtyMarch(ny);
                        Vector3Int nz = new Vector3Int(cx, cy, cz - 1);
                        if (_chunks.ContainsKey(nz)) EnqueueDirtyMarch(nz);
                    }
                }
            }

            if (dirDirty)
            {
                _chunkDirBuffer.SetData(_chunkDirectoryHost);
            }
        }

        private static bool IsInDirectoryBounds(Vector3Int coord, out int dirIdx)
        {
            int dx = coord.x - MinChunkCoord.x;
            int dy = coord.y - MinChunkCoord.y;
            int dz = coord.z - MinChunkCoord.z;
            if (dx < 0 || dy < 0 || dz < 0 || dx >= DirX || dy >= DirY || dz >= DirZ)
            {
                dirIdx = -1;
                return false;
            }
            dirIdx = (dz * DirY + dy) * DirX + dx;
            return true;
        }

        private void AllocateNewChunk(Vector3Int coord, int dirIdx)
        {
            int slot = _chunkList.Count;
            _chunkDirectoryHost[dirIdx] = slot;

            // Zero/initialize this slot in GPU voxel pool
            _fusionShader.SetInt("_ClearChunkSlot", slot);
            _fusionShader.SetBuffer(_kClearChunk, "_VoxelPool", _voxelPoolBuffer);
            _fusionShader.Dispatch(_kClearChunk, ChunkVoxelCount / 64, 1, 1);

            GameObject chunkGo = new GameObject($"TsdfChunk_{coord.x}_{coord.y}_{coord.z}");
            chunkGo.transform.SetParent(_meshRoot, false);

            MeshFilter mf = chunkGo.AddComponent<MeshFilter>();
            MeshRenderer mr = chunkGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _tsdfMaterial;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            MeshCollider mc = chunkGo.AddComponent<MeshCollider>();

            Mesh mesh = new Mesh
            {
                name = $"TsdfMesh_{coord.x}_{coord.y}_{coord.z}",
                indexFormat = IndexFormat.UInt32
            };
            mf.sharedMesh = mesh;

            var record = new ChunkRecord
            {
                ChunkCoord = coord,
                PoolSlot = slot,
                GameObject = chunkGo,
                Filter = mf,
                Renderer = mr,
                Collider = mc,
                Mesh = mesh,
                TriangleCount = 0
            };

            _chunks[coord] = record;
            _chunkList.Add(record);
        }

        private void EnqueueDirtyMarch(Vector3Int coord)
        {
            if (_dirtyMarchSet.Add(coord))
            {
                _dirtyMarchQueue.Enqueue(coord);
            }
        }

        private void DispatchNextMarchingCubesBatch()
        {
            if (_mcReadbackInFlight || _dirtyMarchQueue.Count == 0) return;

            _batchChunkInfosScratch.Clear();
            int count = 0;
            while (_dirtyMarchQueue.Count > 0 && count < MaxBatchChunks)
            {
                Vector3Int coord = _dirtyMarchQueue.Dequeue();
                _dirtyMarchSet.Remove(coord);

                if (_chunks.TryGetValue(coord, out ChunkRecord rec))
                {
                    _inFlightRecords[count] = rec;
                    _batchChunkInfosScratch.Add(new Vector4IntDummy
                    {
                        x = coord.x,
                        y = coord.y,
                        z = coord.z,
                        w = rec.PoolSlot
                    });
                    count++;
                }
            }

            if (count == 0) return;

            UpdateRoomClipBounds();

            _inFlightBatchSize = count;
            _marchChunkInfoBuffer.SetData(_batchChunkInfosScratch, 0, 0, count);

            _mcShader.SetBuffer(_kResetBatchCounts, "_BatchTriCounts", _batchTriCountsBuffer);
            _mcShader.Dispatch(_kResetBatchCounts, 1, 1, 1);

            _mcShader.SetBuffer(_kMarchDirtyChunks, "_VoxelPool", _voxelPoolBuffer);
            _mcShader.SetBuffer(_kMarchDirtyChunks, "_ChunkDirectory", _chunkDirBuffer);
            _mcShader.SetBuffer(_kMarchDirtyChunks, "_EdgeTable", _edgeTableBuffer);
            _mcShader.SetBuffer(_kMarchDirtyChunks, "_TriTable", _triTableBuffer);
            _mcShader.SetBuffer(_kMarchDirtyChunks, "_BatchChunkInfos", _marchChunkInfoBuffer);
            _mcShader.SetBuffer(_kMarchDirtyChunks, "_BatchTriCounts", _batchTriCountsBuffer);
            _mcShader.SetBuffer(_kMarchDirtyChunks, "_BatchVertices", _batchVerticesBuffer);
            _mcShader.SetInt("_MinChunkX", MinChunkCoord.x);
            _mcShader.SetInt("_MinChunkY", MinChunkCoord.y);
            _mcShader.SetInt("_MinChunkZ", MinChunkCoord.z);
            _mcShader.SetFloat("_VoxelSize", _voxelSizeMeters);
            _mcShader.SetFloat("_MinSurfaceWeight", _minSurfaceWeight);
            _mcShader.SetInt("_BatchChunkCount", count);
            _mcShader.SetInt("_MaxTrisPerChunk", MaxTrisPerChunk);
            _mcShader.SetInt("_UseRoomClip", _hasRoomClipBounds ? 1 : 0);
            _mcShader.SetVector("_RoomClipMin", _roomClipMin);
            _mcShader.SetVector("_RoomClipMax", _roomClipMax);

            _mcShader.Dispatch(_kMarchDirtyChunks, count * 4, 4, 4);

            int expectedEpoch = _volumeEpoch;
            _mcReadbackInFlight = true;

            AsyncGPUReadback.Request(_batchTriCountsBuffer, count * sizeof(uint), 0, countsReq =>
            {
                if (_destroyed || expectedEpoch != _volumeEpoch || countsReq.hasError)
                {
                    return;
                }

                NativeArray<uint> rawCounts = countsReq.GetData<uint>();
                for (int i = 0; i < count; i++)
                {
                    _inFlightCounts[i] = rawCounts[i];
                }
            });

            int vertBytes = count * MaxVertsPerChunk * Marshal.SizeOf<McVertex>();
            AsyncGPUReadback.Request(_batchVerticesBuffer, vertBytes, 0, vertsReq =>
            {
                try
                {
                    if (_destroyed || expectedEpoch != _volumeEpoch || vertsReq.hasError)
                    {
                        return;
                    }

                    ApplyMarchedBatch(vertsReq.GetData<McVertex>());
                }
                finally
                {
                    if (expectedEpoch == _volumeEpoch)
                    {
                        _mcReadbackInFlight = false;
                    }
                }
            });
        }

        private void ApplyMarchedBatch(NativeArray<McVertex> allVertices)
        {
            float chunkWorldSize = ChunkSize * _voxelSizeMeters;
            Vector3 chunkBoundsSize = new Vector3(chunkWorldSize + _voxelSizeMeters * 2f, chunkWorldSize + _voxelSizeMeters * 2f, chunkWorldSize + _voxelSizeMeters * 2f);

            for (int i = 0; i < _inFlightBatchSize; i++)
            {
                ChunkRecord rec = _inFlightRecords[i];
                if (rec == null || rec.Mesh == null) continue;

                int triCount = (int)Mathf.Min(_inFlightCounts[i], MaxTrisPerChunk);
                int vertCount = triCount * 3;
                int prevTris = rec.TriangleCount;

                if (vertCount == 0)
                {
                    rec.Mesh.Clear();
                    rec.TriangleCount = 0;
                    TotalTriangleCount = Mathf.Max(0, TotalTriangleCount - prevTris);
                    if (prevTris > 0 && _dirtyColliderSet.Add(rec.ChunkCoord))
                    {
                        _dirtyColliderQueue.Enqueue(rec.ChunkCoord);
                    }
                    continue;
                }

                int srcOffset = i * MaxVertsPerChunk;
                if (srcOffset + vertCount > allVertices.Length) continue;

                rec.Mesh.SetVertexBufferParams(vertCount, McVertexLayout);
                rec.Mesh.SetVertexBufferData(allVertices, srcOffset, 0, vertCount, 0,
                    MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds);

                rec.Mesh.SetIndexBufferParams(vertCount, IndexFormat.UInt32);
                rec.Mesh.SetIndexBufferData(_sequentialIndices, 0, 0, vertCount,
                    MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds);
                rec.Mesh.subMeshCount = 1;
                rec.Mesh.SetSubMesh(0, new SubMeshDescriptor(0, vertCount),
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);

                Vector3 chunkOrigin = new Vector3(
                    rec.ChunkCoord.x * chunkWorldSize,
                    rec.ChunkCoord.y * chunkWorldSize,
                    rec.ChunkCoord.z * chunkWorldSize);
                rec.Mesh.bounds = new Bounds(chunkOrigin + new Vector3(chunkWorldSize, chunkWorldSize, chunkWorldSize) * 0.5f, chunkBoundsSize);

                rec.TriangleCount = triCount;
                TotalTriangleCount = Mathf.Max(0, TotalTriangleCount - prevTris + triCount);

                if (_dirtyColliderSet.Add(rec.ChunkCoord))
                {
                    _dirtyColliderQueue.Enqueue(rec.ChunkCoord);
                }
            }

            OnTsdfChanged?.Invoke();
        }

        private void RefreshDirtyColliders()
        {
            int budget = _collidersPerFrame;
            while (budget > 0 && _dirtyColliderQueue.Count > 0)
            {
                Vector3Int coord = _dirtyColliderQueue.Dequeue();
                _dirtyColliderSet.Remove(coord);

                if (_chunks.TryGetValue(coord, out ChunkRecord rec) && rec.Collider != null)
                {
                    rec.Collider.sharedMesh = null;
                    if (rec.TriangleCount > 0)
                    {
                        rec.Collider.sharedMesh = rec.Mesh;
                    }
                    budget--;
                }
            }
        }

        private void DestroyAllChunkObjects()
        {
            for (int i = 0; i < _chunkList.Count; i++)
            {
                var rec = _chunkList[i];
                if (rec == null) continue;
                if (rec.GameObject != null) Destroy(rec.GameObject);
                if (rec.Mesh != null) Destroy(rec.Mesh);
            }
            _chunks.Clear();
            _chunkList.Clear();
        }

        private void UpdateRoomClipBounds()
        {
            MRUKRoom room = SupervisorRoomSpace.GetActiveRoom();
            if (room == null)
            {
                _cachedClipRoom = null;
                _hasRoomClipBounds = false;
                return;
            }

            if (room == _cachedClipRoom && _hasRoomClipBounds) return;

            Bounds localBounds = default;
            bool hasBounds = false;

            foreach (var anchor in room.Anchors)
            {
                if (anchor == null || anchor.HasAnyLabel(MRUKAnchor.SceneLabels.GLOBAL_MESH)) continue;

                if (anchor.VolumeBounds.HasValue)
                {
                    Bounds vb = anchor.VolumeBounds.Value;
                    Vector3 min = vb.min;
                    Vector3 max = vb.max;
                    for (int ix = 0; ix < 2; ix++)
                    for (int iy = 0; iy < 2; iy++)
                    for (int iz = 0; iz < 2; iz++)
                    {
                        Vector3 corner = new Vector3(ix == 0 ? min.x : max.x, iy == 0 ? min.y : max.y, iz == 0 ? min.z : max.z);
                        EncapsulateRoomLocal(room, anchor.transform.TransformPoint(corner), ref localBounds, ref hasBounds);
                    }
                }
                else if (anchor.PlaneBoundary2D != null && anchor.PlaneBoundary2D.Count >= 3)
                {
                    for (int i = 0; i < anchor.PlaneBoundary2D.Count; i++)
                    {
                        Vector2 p = anchor.PlaneBoundary2D[i];
                        EncapsulateRoomLocal(room, anchor.transform.TransformPoint(new Vector3(p.x, p.y, 0f)), ref localBounds, ref hasBounds);
                    }
                }
                else if (anchor.PlaneRect.HasValue)
                {
                    Rect r = anchor.PlaneRect.Value;
                    EncapsulateRoomLocal(room, anchor.transform.TransformPoint(new Vector3(r.xMin, r.yMin, 0f)), ref localBounds, ref hasBounds);
                    EncapsulateRoomLocal(room, anchor.transform.TransformPoint(new Vector3(r.xMax, r.yMin, 0f)), ref localBounds, ref hasBounds);
                    EncapsulateRoomLocal(room, anchor.transform.TransformPoint(new Vector3(r.xMax, r.yMax, 0f)), ref localBounds, ref hasBounds);
                    EncapsulateRoomLocal(room, anchor.transform.TransformPoint(new Vector3(r.xMin, r.yMax, 0f)), ref localBounds, ref hasBounds);
                }
            }

            _cachedClipRoom = room;
            _hasRoomClipBounds = hasBounds;
            if (hasBounds)
            {
                Vector3 margin = new Vector3(_roomClipMargin, _roomClipMargin, _roomClipMargin);
                _roomClipMin = localBounds.min - margin;
                _roomClipMax = localBounds.max + margin;
            }
        }

        private static void EncapsulateRoomLocal(MRUKRoom room, Vector3 worldPt, ref Bounds localBounds, ref bool hasBounds)
        {
            Vector3 localPt = room.transform.InverseTransformPoint(worldPt);
            if (!hasBounds)
            {
                localBounds = new Bounds(localPt, Vector3.zero);
                hasBounds = true;
            }
            else
            {
                localBounds.Encapsulate(localPt);
            }
        }

        private void InitializeKeyframeResources()
        {
            _keyframeRgbArray = new RenderTexture(KeyframeRgbWidth, KeyframeRgbHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = "TsdfKeyframeRgbArray",
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = MaxKeyframes,
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _keyframeRgbArray.Create();

            _keyframeDepthArray = new RenderTexture(KeyframeDepthWidth, KeyframeDepthHeight, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
            {
                name = "TsdfKeyframeDepthArray",
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = MaxKeyframes,
                enableRandomWrite = true,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _keyframeDepthArray.Create();

            for (int i = 0; i < MaxKeyframes; i++)
            {
                _keyframeRgbMatrices[i] = Matrix4x4.identity;
                _keyframeDepthMatrices[i] = Matrix4x4.identity;
            }
            PushKeyframeUniforms();
        }

        private void ReleaseKeyframeResources()
        {
            if (_keyframeRgbArray != null)
            {
                _keyframeRgbArray.Release();
                Destroy(_keyframeRgbArray);
                _keyframeRgbArray = null;
            }
            if (_keyframeDepthArray != null)
            {
                _keyframeDepthArray.Release();
                Destroy(_keyframeDepthArray);
                _keyframeDepthArray = null;
            }
        }

        private void TryCaptureKeyframe(
            SpectatorCameraStreamManager camMgr,
            DepthFramePacket depthPacket,
            Matrix4x4 rgbRoomToUv,
            Vector3 rgbOriginLocal)
        {
            if (_keyframeRgbArray == null || _keyframeDepthArray == null || _kCopyRgbKeyframe < 0 || _kCopyDepthKeyframe < 0)
            {
                return;
            }

            Vector3 camForward = camMgr.LatestCameraFrame.camLocalRot * Vector3.forward;
            float now = Time.unscaledTime;
            float moved = Vector3.Distance(rgbOriginLocal, _lastKeyframeOriginLocal);
            float rotated = Vector3.Angle(camForward, _lastKeyframeForwardLocal);

            bool shouldCapture =
                _keyframeCount == 0 ||
                !_hasLastKeyframePose ||
                moved > 0.28f ||
                rotated > 16f ||
                (now - _lastKeyframeTime > 1.5f && moved > 0.08f);

            if (!shouldCapture) return;

            int slot = _nextKeyframeSlot;

            _fusionShader.SetInt("_KeyframeSlice", slot);
            _fusionShader.SetInt("_KeyframeRgbWidth", KeyframeRgbWidth);
            _fusionShader.SetInt("_KeyframeRgbHeight", KeyframeRgbHeight);
            _fusionShader.SetTexture(_kCopyRgbKeyframe, "_RgbTexture", camMgr.LivePipTexture);
            _fusionShader.SetTexture(_kCopyRgbKeyframe, "_KeyframeRgbArray", _keyframeRgbArray);
            _fusionShader.Dispatch(
                _kCopyRgbKeyframe,
                Mathf.CeilToInt(KeyframeRgbWidth / 8f),
                Mathf.CeilToInt(KeyframeRgbHeight / 8f),
                1);

            _fusionShader.SetInt("_KeyframeSlice", slot);
            _fusionShader.SetInt("_KeyframeDepthWidth", KeyframeDepthWidth);
            _fusionShader.SetInt("_KeyframeDepthHeight", KeyframeDepthHeight);
            _fusionShader.SetInt("_DepthWidth", depthPacket.width);
            _fusionShader.SetInt("_DepthHeight", depthPacket.height);
            _fusionShader.SetBuffer(_kCopyDepthKeyframe, "_FilteredDepthMeters", _filteredDepthBuffer);
            _fusionShader.SetTexture(_kCopyDepthKeyframe, "_KeyframeDepthArray", _keyframeDepthArray);
            _fusionShader.Dispatch(
                _kCopyDepthKeyframe,
                Mathf.CeilToInt(KeyframeDepthWidth / 8f),
                Mathf.CeilToInt(KeyframeDepthHeight / 8f),
                1);

            _keyframeRgbMatrices[slot] = rgbRoomToUv;
            _keyframeDepthMatrices[slot] = depthPacket.depthRoomToClip;
            _keyframeDepthZParams[slot] = depthPacket.depthZParams;
            _keyframeOrigins[slot] = new Vector4(rgbOriginLocal.x, rgbOriginLocal.y, rgbOriginLocal.z, 1f);

            _nextKeyframeSlot = (slot + 1) % MaxKeyframes;
            _keyframeCount = Mathf.Min(_keyframeCount + 1, MaxKeyframes);

            _hasLastKeyframePose = true;
            _lastKeyframeOriginLocal = rgbOriginLocal;
            _lastKeyframeForwardLocal = camForward;
            _lastKeyframeTime = now;

            PushKeyframeUniforms();
        }

        private void PushKeyframeUniforms()
        {
            if (_tsdfMaterial == null) return;
            if (_keyframeRgbArray != null) _tsdfMaterial.SetTexture("_KeyframeRgbArray", _keyframeRgbArray);
            if (_keyframeDepthArray != null) _tsdfMaterial.SetTexture("_KeyframeDepthArray", _keyframeDepthArray);
            _tsdfMaterial.SetInt("_KeyframeCount", _keyframeCount);
            _tsdfMaterial.SetMatrixArray("_KeyframeRgbRoomToUv", _keyframeRgbMatrices);
            _tsdfMaterial.SetMatrixArray("_KeyframeDepthRoomToClip", _keyframeDepthMatrices);
            _tsdfMaterial.SetVectorArray("_KeyframeDepthZParams", _keyframeDepthZParams);
            _tsdfMaterial.SetVectorArray("_KeyframeOrigins", _keyframeOrigins);
        }
    }
}
