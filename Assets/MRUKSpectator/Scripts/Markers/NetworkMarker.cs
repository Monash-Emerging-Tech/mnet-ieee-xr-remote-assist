using System;
using UnityEngine;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.Network;

namespace MRUKSpectator.Markers
{
    /// <summary>
    /// Simple mixed-reality spatial marker: a clean colored sphere
    /// synchronized in physical MRUK room-local coordinates.
    /// </summary>
    public class NetworkMarker : MonoBehaviour
    {
        [Header("Marker Metadata")]
        [SerializeField] private string _markerId;
        [SerializeField] private string _markerLabel = "1";
        [SerializeField] private Color _markerColor = new Color(0.143f, 0.690f, 0.868f, 1f); // MRUK Cyan
        [SerializeField] private float _markerRadius = 0.05f; // 10cm diameter

        public const float MinScale = 0.35f;
        public const float MaxScale = 3.0f;

        public string MarkerId => _markerId;
        public string MarkerLabel => _markerLabel;
        public Color MarkerColor => _markerColor;
        public float MarkerScale { get; private set; } = 1.0f;
        public Vector3 RoomLocalPosition { get; private set; }
        public Quaternion RoomLocalRotation { get; private set; } = Quaternion.identity;

        private MeshRenderer _renderer;
        private Material _material;
        private Transform _labelTransform;
        private TextMesh _textMesh;

        private void Awake()
        {
            if (string.IsNullOrEmpty(_markerId))
            {
                _markerId = Guid.NewGuid().ToString("N").Substring(0, 8);
            }
            BuildSimpleVisual();
        }

        public void Initialize(MarkerPacket packet)
        {
            _markerId = packet.markerId;
            RoomLocalPosition = packet.localPosition;
            RoomLocalRotation = packet.localRotation;
            _markerColor = packet.color;
            _markerLabel = packet.label;

            if (_textMesh != null) _textMesh.text = _markerLabel;
            SetScale(packet.scale > 0.01f ? packet.scale : 1.0f);
            ApplyColor();
            UpdateTransformToRoom();
        }

        public MarkerPacket ToPacket()
        {
            return new MarkerPacket
            {
                markerId = _markerId,
                localPosition = RoomLocalPosition,
                localRotation = RoomLocalRotation,
                color = _markerColor,
                label = _markerLabel,
                scale = MarkerScale
            };
        }

        public void SetScale(float scale)
        {
            MarkerScale = Mathf.Clamp(scale, MinScale, MaxScale);
            transform.localScale = Vector3.one * MarkerScale;
        }

        public void SetColor(Color color)
        {
            _markerColor = color;
            ApplyColor();
        }

        public void SetLabel(string label)
        {
            _markerLabel = label;
            if (_textMesh != null) _textMesh.text = label;
        }

        private void Update()
        {
            UpdateTransformToRoom();
        }

        private void LateUpdate()
        {
            // Billboard the text label towards the spectator camera
            if (_labelTransform != null)
            {
                Camera cam = Camera.main;
                if (cam != null)
                {
                    _labelTransform.rotation = cam.transform.rotation.normalized;
                }
            }
        }

        private void UpdateTransformToRoom()
        {
            MRUKRoom room = MRUK.Instance != null ? MRUK.Instance.GetCurrentRoom() : null;
            if (room == null && MRUK.Instance != null && MRUK.Instance.Rooms.Count > 0)
            {
                room = MRUK.Instance.Rooms[0];
            }

            if (room != null)
            {
                transform.position = room.transform.TransformPoint(RoomLocalPosition);
                transform.rotation = (room.transform.rotation * RoomLocalRotation).normalized;
            }
            else
            {
                transform.localPosition = RoomLocalPosition;
                transform.localRotation = RoomLocalRotation.normalized;
            }
        }

        private void BuildSimpleVisual()
        {
            // 1. Base Puck / Disc resting on the surface face (5.2cm diameter, 5mm height at 1.0x)
            GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            disc.name = "PuckBase";
            disc.transform.SetParent(transform, false);
            disc.transform.localScale = new Vector3(0.052f, 0.0025f, 0.052f);
            disc.transform.localPosition = new Vector3(0f, 0.0025f, 0f);

            // 2. Central Beacon Dome (2.6cm sphere at 1.0x)
            GameObject dome = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dome.name = "BeaconDome";
            dome.transform.SetParent(transform, false);
            dome.transform.localScale = new Vector3(0.026f, 0.026f, 0.026f);
            dome.transform.localPosition = new Vector3(0f, 0.012f, 0f);

            // Remove default primitive colliders from children and add single root collider
            if (disc.TryGetComponent(out Collider dc)) Destroy(dc);
            if (dome.TryGetComponent(out Collider sc)) Destroy(sc);

            SphereCollider rootCol = GetComponent<SphereCollider>();
            if (rootCol == null) rootCol = gameObject.AddComponent<SphereCollider>();
            rootCol.center = new Vector3(0f, 0.015f, 0f);
            rootCol.radius = 0.036f;

            // Shared illuminated material
            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _material = new Material(litShader);
            if (disc.TryGetComponent(out MeshRenderer dr)) dr.sharedMaterial = _material;
            if (dome.TryGetComponent(out MeshRenderer mr)) mr.sharedMaterial = _material;

            // 3. Floating 3D Text Label
            GameObject labelGo = new GameObject("Label");
            labelGo.transform.SetParent(transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 0.042f, 0f);
            _labelTransform = labelGo.transform;
            _textMesh = labelGo.AddComponent<TextMesh>();
            _textMesh.text = _markerLabel;
            _textMesh.fontSize = 28;
            _textMesh.fontStyle = FontStyle.Bold;
            _textMesh.characterSize = 0.0065f;
            _textMesh.alignment = TextAlignment.Center;
            _textMesh.anchor = TextAnchor.MiddleCenter;
            _textMesh.color = Color.white;

            transform.localScale = Vector3.one * MarkerScale;
            ApplyColor();
        }

        private void ApplyColor()
        {
            if (_material != null)
            {
                _material.color = _markerColor;
                if (_material.HasProperty("_BaseColor"))
                    _material.SetColor("_BaseColor", _markerColor);
                if (_material.HasProperty("_EmissionColor"))
                {
                    _material.EnableKeyword("_EMISSION");
                    _material.SetColor("_EmissionColor", _markerColor * 0.4f);
                }
            }
        }

        private void OnDestroy()
        {
            if (_material != null) Destroy(_material);
        }
    }
}
