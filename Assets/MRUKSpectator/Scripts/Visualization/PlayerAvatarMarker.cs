using System.Collections.Generic;
using UnityEngine;

namespace MRUKSpectator.Visualization
{
    public class PlayerAvatarMarker : MonoBehaviour
    {
        [Header("Interpolation")]
        [SerializeField] private float _lerpSpeed = 16.0f;

        [Header("Visuals")]
        [SerializeField] private Color _markerColor = new Color(0.12f, 0.75f, 1.0f, 1.0f);
        [SerializeField] private bool _enableTrail = true;
        [SerializeField] private float _trailTime = 12.0f;

        private Vector3 _targetPosition;
        private Quaternion _targetRotation = Quaternion.identity;
        private TrailRenderer _trailRenderer;
        private Transform _headVisual;
        private Transform _pointerVisual;
        private Transform _floorRing;
        private Renderer _headRenderer;
        private Renderer _floorRenderer;
        private TextMesh _nameTagMesh;
        private Transform _nameTagTransform;

        private Transform _leftHandRoot;
        private Renderer _leftHandRenderer;
        private Transform _rightHandRoot;
        private Renderer _rightHandRenderer;
        private Material _leftHandMat;
        private Material _rightHandMat;
        private LineRenderer _frustumLine;
        private Material _frustumMat;
        private Vector3 _leftHandTargetPos;
        private Quaternion _leftHandTargetRot = Quaternion.identity;
        private bool _leftHandTracked;
        private bool _leftHandPinch;
        private Vector3 _rightHandTargetPos;
        private Quaternion _rightHandTargetRot = Quaternion.identity;
        private bool _rightHandTracked;
        private bool _rightHandPinch;

        public string PlayerId { get; private set; } = "Player_1";
        public Color MarkerColor => _markerColor;
        public Vector3 CurrentPosition => transform.position;
        public Quaternion CurrentRotation => transform.rotation;

        private void Awake()
        {
            BuildProceduralMarker();
        }

        private void BuildProceduralMarker()
        {
            // Head visual (represents VR headset)
            GameObject head = GameObject.CreatePrimitive(PrimitiveType.Cube);
            head.name = "HeadsetVisual";
            head.transform.SetParent(transform, false);
            head.transform.localScale = new Vector3(0.24f, 0.14f, 0.18f);
            Destroy(head.GetComponent<Collider>());
            _headVisual = head.transform;

            // Direction pointer / visor
            GameObject visor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visor.name = "VisorPointer";
            visor.transform.SetParent(head.transform, false);
            visor.transform.localPosition = new Vector3(0f, 0f, 0.5f);
            visor.transform.localScale = new Vector3(0.8f, 0.5f, 0.4f);
            Destroy(visor.GetComponent<Collider>());
            _pointerVisual = visor.transform;

            // Floor projection ring
            GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ring.name = "FloorRing";
            ring.transform.SetParent(transform, false);
            ring.transform.localScale = new Vector3(0.5f, 0.01f, 0.5f);
            Destroy(ring.GetComponent<Collider>());
            _floorRing = ring.transform;

            // Materials
            Material headMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            headMat.color = _markerColor;
            _headRenderer = head.GetComponent<Renderer>();
            _headRenderer.material = headMat;

            Material visorMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            visorMat.color = Color.white;
            visor.GetComponent<Renderer>().material = visorMat;

            Material ringMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            ringMat.color = new Color(_markerColor.r, _markerColor.g, _markerColor.b, 0.4f);
            _floorRenderer = ring.GetComponent<Renderer>();
            _floorRenderer.material = ringMat;

            // Path trail
            if (_enableTrail)
            {
                _trailRenderer = gameObject.AddComponent<TrailRenderer>();
                _trailRenderer.time = _trailTime;
                _trailRenderer.startWidth = 0.08f;
                _trailRenderer.endWidth = 0.0f;
                _trailRenderer.material = ringMat;
                _trailRenderer.minVertexDistance = 0.05f;
            }

            // Floating Name Tag (Billboard above headset)
            GameObject tagGo = new GameObject("NameTag");
            tagGo.transform.SetParent(transform, false);
            tagGo.transform.localPosition = new Vector3(0f, 0.28f, 0f);
            _nameTagTransform = tagGo.transform;

            _nameTagMesh = tagGo.AddComponent<TextMesh>();
            _nameTagMesh.text = "Player 1";
            _nameTagMesh.fontSize = 32;
            _nameTagMesh.characterSize = 0.03f;
            _nameTagMesh.anchor = TextAnchor.MiddleCenter;
            _nameTagMesh.alignment = TextAlignment.Center;
            _nameTagMesh.color = Color.white;

            BuildHandVisual("LeftHandVisual", new Color(0f, 0.85f, 1f, 0.9f), out _leftHandRoot, out _leftHandRenderer, out _leftHandMat);
            BuildHandVisual("RightHandVisual", new Color(1f, 0.65f, 0.15f, 0.9f), out _rightHandRoot, out _rightHandRenderer, out _rightHandMat);
            BuildFrustumVisual();
        }

        private void BuildHandVisual(string handName, Color handColor, out Transform root, out Renderer palmRenderer, out Material mat)
        {
            GameObject go = new GameObject(handName);
            go.transform.SetParent(transform, false);
            root = go.transform;

            GameObject palm = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            palm.name = "Palm";
            palm.transform.SetParent(root, false);
            palm.transform.localScale = Vector3.one * 0.06f;
            Destroy(palm.GetComponent<Collider>());

            GameObject tip = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            tip.name = "PointerTip";
            tip.transform.SetParent(root, false);
            tip.transform.localPosition = new Vector3(0f, 0f, 0.055f);
            tip.transform.localScale = Vector3.one * 0.03f;
            Destroy(tip.GetComponent<Collider>());

            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(litShader) { color = handColor };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", handColor);

            palmRenderer = palm.GetComponent<Renderer>();
            palmRenderer.sharedMaterial = mat;
            tip.GetComponent<Renderer>().sharedMaterial = mat;

            go.SetActive(false);
        }

        private void BuildFrustumVisual()
        {
            GameObject go = new GameObject("CameraFrustum");
            go.transform.SetParent(transform, false);
            _frustumLine = go.AddComponent<LineRenderer>();
            _frustumLine.useWorldSpace = false;
            _frustumLine.positionCount = 11;
            _frustumLine.startWidth = 0.006f;
            _frustumLine.endWidth = 0.006f;
            _frustumLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _frustumLine.receiveShadows = false;

            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            _frustumMat = new Material(shader) { color = new Color(0f, 0.9f, 1f, 0.45f) };
            _frustumLine.sharedMaterial = _frustumMat;
            _frustumLine.startColor = new Color(0f, 0.9f, 1f, 0.5f);
            _frustumLine.endColor = new Color(0f, 0.9f, 1f, 0.2f);
            _frustumLine.enabled = false;
        }

        public void SetPlayerIdentity(string playerId, Color color, string displayName = null)
        {
            PlayerId = playerId;
            _markerColor = color;
            gameObject.name = $"PlayerMarker_{playerId}";

            if (_headRenderer != null)
            {
                _headRenderer.material.color = color;
            }

            if (_floorRenderer != null)
            {
                _floorRenderer.material.color = new Color(color.r, color.g, color.b, 0.45f);
            }

            if (_trailRenderer != null)
            {
                Material trailMat = new Material(_floorRenderer != null ? _floorRenderer.material : _headRenderer.material);
                trailMat.color = new Color(color.r, color.g, color.b, 0.6f);
                _trailRenderer.material = trailMat;
            }

            if (_nameTagMesh != null)
            {
                _nameTagMesh.text = displayName ?? playerId.Replace("_", " ");
                _nameTagMesh.color = Color.Lerp(color, Color.white, 0.35f);
            }

            if (_leftHandMat != null)
            {
                Color lc = Color.Lerp(color, Color.cyan, 0.35f);
                _leftHandMat.color = lc;
                if (_leftHandMat.HasProperty("_BaseColor")) _leftHandMat.SetColor("_BaseColor", lc);
            }
            if (_rightHandMat != null)
            {
                Color rc = Color.Lerp(color, Color.white, 0.25f);
                _rightHandMat.color = rc;
                if (_rightHandMat.HasProperty("_BaseColor")) _rightHandMat.SetColor("_BaseColor", rc);
            }
        }

        public void UpdateHandPoses(
            bool leftTracked, Vector3 leftWorldPos, Quaternion leftWorldRot, bool leftPinch,
            bool rightTracked, Vector3 rightWorldPos, Quaternion rightWorldRot, bool rightPinch)
        {
            _leftHandTracked = leftTracked;
            _leftHandTargetPos = leftWorldPos;
            _leftHandTargetRot = leftWorldRot;
            _leftHandPinch = leftPinch;

            _rightHandTracked = rightTracked;
            _rightHandTargetPos = rightWorldPos;
            _rightHandTargetRot = rightWorldRot;
            _rightHandPinch = rightPinch;
        }

        public void SetFrustum(float verticalFovDeg, float aspect, bool visible)
        {
            if (_frustumLine == null) return;
            _frustumLine.enabled = visible;
            if (!visible) return;

            float depth = 0.45f;
            float clampedFov = Mathf.Clamp(verticalFovDeg > 1f ? verticalFovDeg : 64f, 20f, 130f);
            float safeAspect = Mathf.Clamp(aspect > 0.1f ? aspect : (4f / 3f), 0.5f, 2.5f);
            float halfH = depth * Mathf.Tan(clampedFov * 0.5f * Mathf.Deg2Rad);
            float halfW = halfH * safeAspect;

            Vector3 apex = new Vector3(0f, 0f, 0.08f);
            Vector3 tl = new Vector3(-halfW, halfH, depth);
            Vector3 tr = new Vector3(halfW, halfH, depth);
            Vector3 br = new Vector3(halfW, -halfH, depth);
            Vector3 bl = new Vector3(-halfW, -halfH, depth);

            _frustumLine.SetPosition(0, apex);
            _frustumLine.SetPosition(1, tl);
            _frustumLine.SetPosition(2, tr);
            _frustumLine.SetPosition(3, apex);
            _frustumLine.SetPosition(4, br);
            _frustumLine.SetPosition(5, bl);
            _frustumLine.SetPosition(6, apex);
            _frustumLine.SetPosition(7, tl);
            _frustumLine.SetPosition(8, bl);
            _frustumLine.SetPosition(9, br);
            _frustumLine.SetPosition(10, tr);
        }

        public void UpdateTargetPose(Vector3 roomLocalPosition, Quaternion roomLocalRotation)
        {
            _targetPosition = roomLocalPosition;
            float sqrMag = roomLocalRotation.x * roomLocalRotation.x + roomLocalRotation.y * roomLocalRotation.y +
                           roomLocalRotation.z * roomLocalRotation.z + roomLocalRotation.w * roomLocalRotation.w;
            if (sqrMag > 0.0001f && !float.IsNaN(sqrMag))
            {
                _targetRotation = roomLocalRotation.normalized;
            }
        }

        private void Update()
        {
            // Smoothly interpolate position and rotation
            transform.position = Vector3.Lerp(transform.position, _targetPosition, Time.deltaTime * _lerpSpeed);
            if (Quaternion.Angle(transform.rotation, _targetRotation) > 0.01f)
            {
                transform.rotation = Quaternion.Slerp(transform.rotation, _targetRotation, Time.deltaTime * _lerpSpeed).normalized;
            }

            // Keep the floor ring pinned to y=0 (floor level)
            if (_floorRing != null)
            {
                _floorRing.position = new Vector3(transform.position.x, 0.01f, transform.position.z);
                _floorRing.rotation = Quaternion.identity;
            }

            UpdateHandVisual(_leftHandRoot, _leftHandMat, _leftHandTracked, _leftHandTargetPos, _leftHandTargetRot, _leftHandPinch, Color.Lerp(_markerColor, Color.cyan, 0.35f));
            UpdateHandVisual(_rightHandRoot, _rightHandMat, _rightHandTracked, _rightHandTargetPos, _rightHandTargetRot, _rightHandPinch, Color.Lerp(_markerColor, Color.white, 0.25f));
        }

        private void UpdateHandVisual(Transform root, Material mat, bool tracked, Vector3 worldPos, Quaternion worldRot, bool pinch, Color baseColor)
        {
            if (root == null) return;
            if (root.gameObject.activeSelf != tracked)
            {
                root.gameObject.SetActive(tracked);
            }
            if (!tracked) return;

            root.position = Vector3.Lerp(root.position, worldPos, Time.deltaTime * _lerpSpeed);
            root.rotation = Quaternion.Slerp(root.rotation, worldRot, Time.deltaTime * _lerpSpeed).normalized;
            root.localScale = Vector3.one * (pinch ? 1.25f : 1.0f);

            if (mat != null)
            {
                Color c = pinch ? Color.yellow : baseColor;
                mat.color = c;
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
            }
        }

        private void OnDestroy()
        {
            if (_leftHandMat != null) Destroy(_leftHandMat);
            if (_rightHandMat != null) Destroy(_rightHandMat);
            if (_frustumMat != null) Destroy(_frustumMat);
        }

        private void LateUpdate()
        {
            // Billboard the name tag towards the spectator camera
            if (_nameTagTransform != null)
            {
                Camera cam = Camera.main;
                if (cam != null)
                {
                    _nameTagTransform.rotation = cam.transform.rotation.normalized;
                }
            }
        }

        public void ClearTrail()
        {
            if (_trailRenderer != null)
            {
                _trailRenderer.Clear();
            }
        }
    }
}
