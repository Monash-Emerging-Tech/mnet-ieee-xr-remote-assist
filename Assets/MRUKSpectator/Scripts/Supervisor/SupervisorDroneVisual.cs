using UnityEngine;

namespace MRUKSpectator.Supervisor
{
    public enum BeamTier : byte
    {
        Nudge = 1,
        Point = 2,
        Spotlight = 3
    }

    /// <summary>
    /// Simple procedural 3D camera rig visual with a tiered pointing beam.
    /// Shared by the PC preview (beam only) and the Quest view (full grabbable camera rig).
    /// </summary>
    public class SupervisorDroneVisual : MonoBehaviour
    {
        [Header("Motion")]
        [SerializeField] private float _followSpeed = 14f;
        [SerializeField] private float _beamFollowSpeed = 20f;

        [Header("Appearance")]
        [SerializeField] private Color _color = new Color(1f, 0.78f, 0.2f, 1f);
        [SerializeField] private Color _ghostColor = new Color(0.45f, 0.47f, 0.5f, 1f);
        [SerializeField] private Color _grabbedColor = new Color(0.15f, 0.95f, 0.55f, 1f);
        [SerializeField] private int _ringSegments = 48;

        private const float SurfaceOffset = 0.004f;

        private Transform _rig;
        private Transform _lens;
        private Material _bodyMaterial;
        private Material _accentMaterial;
        private Material _lensMaterial;
        private Material _ledMaterial;
        private Material _beamMaterial;
        private LineRenderer _beamLine;
        private LineRenderer _ringLine;
        private Transform _spotDisc;
        private Material _spotMaterial;

        private Vector3 _targetPosition;
        private Quaternion _targetRotation = Quaternion.identity;
        private bool _hasPose;
        private bool _rigVisible = true;
        private bool _ghostWhenHidden;
        private bool _localRigBodyHidden;
        private bool _isGrabbed;
        private bool _beamActive;
        private Vector3 _beamTarget;
        private Vector3 _beamPoint;
        private Vector3 _beamNormal = Vector3.up;
        private BeamTier _beamTier = BeamTier.Point;

        public Color Color => _color;
        public Transform RigTransform => _rig;
        public BoxCollider GrabCollider { get; private set; }

        private void Awake()
        {
            BuildCameraRig();
            BuildBeam();
            ApplyRigColors();
            HideAll();
        }

        public void SetGrabbable(bool grabbable)
        {
            if (GrabCollider != null)
            {
                GrabCollider.enabled = grabbable;
            }
        }

        public void SetLocalRigBodyHidden(bool hidden)
        {
            _localRigBodyHidden = hidden;
        }

        public void SetGrabbedHighlight(bool grabbed)
        {
            if (_isGrabbed == grabbed) return;
            _isGrabbed = grabbed;
            ApplyRigColors();
        }

        public void SetDronePose(Vector3 worldPosition, Quaternion worldRotation)
        {
            _targetPosition = worldPosition;
            _targetRotation = worldRotation;
            if (!_hasPose)
            {
                _rig.SetPositionAndRotation(worldPosition, worldRotation);
                _hasPose = true;
            }
        }

        public void SnapPoseImmediate(Vector3 worldPosition, Quaternion worldRotation)
        {
            _targetPosition = worldPosition;
            _targetRotation = worldRotation;
            _hasPose = true;
            if (_rig != null)
            {
                _rig.SetPositionAndRotation(worldPosition, worldRotation);
            }
        }

        /// <param name="ghostWhenHidden">Keep a greyed-out rig visible while hidden.</param>
        public void SetDroneVisible(bool visible, bool ghostWhenHidden = false)
        {
            if (_rigVisible == visible && _ghostWhenHidden == ghostWhenHidden) return;
            _rigVisible = visible;
            _ghostWhenHidden = ghostWhenHidden;
            ApplyRigColors();
        }

        public void SetBeam(bool active, Vector3 worldPoint, Vector3 worldNormal, BeamTier tier)
        {
            if (active && !_beamActive)
            {
                _beamPoint = worldPoint;
            }
            _beamActive = active;
            _beamTarget = worldPoint;
            _beamNormal = worldNormal.sqrMagnitude > 0.0001f ? worldNormal.normalized : Vector3.up;
            _beamTier = tier;
        }

        public void SetColor(Color color)
        {
            if (_color == color) return;
            _color = color;
            ApplyRigColors();
        }

        public void HideAll()
        {
            _hasPose = false;
            _beamActive = false;
            if (_rig != null) _rig.gameObject.SetActive(false);
            if (_beamLine != null) _beamLine.enabled = false;
            if (_ringLine != null) _ringLine.enabled = false;
            if (_spotDisc != null) _spotDisc.gameObject.SetActive(false);
        }

        private void Update()
        {
            UpdateRig();
            UpdateBeam();
        }

        private void UpdateRig()
        {
            bool showBody = _hasPose && !_localRigBodyHidden && (_rigVisible || _ghostWhenHidden);
            _rig.gameObject.SetActive(showBody);

            if (!_hasPose) return;

            float t = Mathf.Clamp01(Time.deltaTime * _followSpeed);
            _rig.position = Vector3.Lerp(_rig.position, _targetPosition, t);
            _rig.rotation = Quaternion.Slerp(_rig.rotation, _targetRotation, t).normalized;
        }

        private void UpdateBeam()
        {
            if (!_beamActive)
            {
                _beamLine.enabled = false;
                _ringLine.enabled = false;
                _spotDisc.gameObject.SetActive(false);
                return;
            }

            _beamPoint = Vector3.Lerp(_beamPoint, _beamTarget, Time.deltaTime * _beamFollowSpeed);
            Vector3 surfacePoint = _beamPoint + _beamNormal * SurfaceOffset;
            float time = Time.time;

            float lineWidth;
            float lineAlpha;
            float spotRadius;
            float spotAlpha;
            float ringRadius;
            float ringAlpha;

            switch (_beamTier)
            {
                case BeamTier.Nudge:
                {
                    float flicker = Mathf.Lerp(0.35f, 1f, Mathf.PerlinNoise(time * 3f, 0.37f));
                    lineWidth = 0f;
                    lineAlpha = 0f;
                    spotRadius = 0.8f;
                    spotAlpha = 0.14f * flicker;
                    ringRadius = 0.8f;
                    ringAlpha = 0.3f * flicker;
                    break;
                }
                case BeamTier.Spotlight:
                {
                    float ping = Mathf.Repeat(time, 1f);
                    lineWidth = 0.014f;
                    lineAlpha = 0.9f;
                    spotRadius = 0.12f;
                    spotAlpha = 0.6f;
                    ringRadius = Mathf.Lerp(0.08f, 0.35f, ping);
                    ringAlpha = 1f - ping;
                    break;
                }
                default:
                {
                    float pulse = 0.85f + 0.15f * Mathf.Sin(time * 6f);
                    lineWidth = 0.006f;
                    lineAlpha = 0.55f;
                    spotRadius = 0.3f;
                    spotAlpha = 0.25f * pulse;
                    ringRadius = 0.18f;
                    ringAlpha = 0.85f * pulse;
                    break;
                }
            }

            bool showLine = lineWidth > 0f && (_rigVisible || _localRigBodyHidden);
            _beamLine.enabled = showLine;
            if (showLine)
            {
                Vector3 origin = _localRigBodyHidden
                    ? (_targetPosition + _targetRotation * new Vector3(0f, -0.06f, 0.25f))
                    : _lens.position;
                _beamLine.SetPosition(0, origin);
                _beamLine.SetPosition(1, surfacePoint);
                _beamLine.startWidth = lineWidth * 0.5f;
                _beamLine.endWidth = lineWidth;
                _beamLine.startColor = WithAlpha(_color, lineAlpha * 0.4f);
                _beamLine.endColor = WithAlpha(_color, lineAlpha);
            }

            _spotDisc.gameObject.SetActive(true);
            _spotDisc.position = surfacePoint;
            _spotDisc.rotation = Quaternion.FromToRotation(Vector3.up, _beamNormal);
            _spotDisc.localScale = new Vector3(spotRadius * 2f, 0.0005f, spotRadius * 2f);
            Color spotColor = WithAlpha(_color, spotAlpha);
            _spotMaterial.color = spotColor;
            if (_spotMaterial.HasProperty("_BaseColor")) _spotMaterial.SetColor("_BaseColor", spotColor);

            _ringLine.enabled = true;
            _ringLine.startColor = WithAlpha(_color, ringAlpha);
            _ringLine.endColor = WithAlpha(_color, ringAlpha);
            UpdateRingPositions(surfacePoint, _beamNormal, ringRadius);
        }

        private void UpdateRingPositions(Vector3 center, Vector3 normal, float radius)
        {
            Vector3 tangent = Vector3.Cross(normal, Mathf.Abs(Vector3.Dot(normal, Vector3.up)) > 0.9f ? Vector3.forward : Vector3.up).normalized;
            Vector3 bitangent = Vector3.Cross(normal, tangent);
            for (int i = 0; i < _ringSegments; i++)
            {
                float a = i / (float)_ringSegments * Mathf.PI * 2f;
                _ringLine.SetPosition(i, center + (tangent * Mathf.Cos(a) + bitangent * Mathf.Sin(a)) * radius);
            }
        }

        private void BuildCameraRig()
        {
            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            _bodyMaterial = new Material(litShader) { name = "CameraRig_Body" };
            _accentMaterial = new Material(litShader) { name = "CameraRig_Accent" };
            _lensMaterial = new Material(litShader) { name = "CameraRig_Lens" };
            _ledMaterial = new Material(litShader) { name = "CameraRig_Led" };

            GameObject rigGo = new GameObject("SupervisorCameraRig");
            _rig = rigGo.transform;
            _rig.SetParent(transform, false);

            // Root collider for direct MR grip / ray grab (disabled by default until SetGrabbable(true))
            GrabCollider = rigGo.AddComponent<BoxCollider>();
            GrabCollider.center = new Vector3(0f, 0.02f, 0.02f);
            GrabCollider.size = new Vector3(0.24f, 0.22f, 0.28f);
            GrabCollider.enabled = false;

            // Main camera body
            CreatePart(PrimitiveType.Cube, "CameraBody", _rig, Vector3.zero, new Vector3(0.15f, 0.10f, 0.16f), _bodyMaterial);

            // Lens barrel pointing along +Z
            Transform barrel = CreatePart(PrimitiveType.Cylinder, "LensBarrel", _rig, new Vector3(0f, 0f, 0.105f), new Vector3(0.082f, 0.035f, 0.082f), _accentMaterial);
            barrel.localRotation = Quaternion.Euler(90f, 0f, 0f);

            // Glowing front lens glass
            _lens = CreatePart(PrimitiveType.Cylinder, "LensGlass", _rig, new Vector3(0f, 0f, 0.142f), new Vector3(0.064f, 0.004f, 0.064f), _lensMaterial);
            _lens.localRotation = Quaternion.Euler(90f, 0f, 0f);

            // Simple top grab handle (rail + front/rear posts)
            CreatePart(PrimitiveType.Cube, "TopHandleBar", _rig, new Vector3(0f, 0.095f, 0f), new Vector3(0.026f, 0.018f, 0.14f), _accentMaterial);
            CreatePart(PrimitiveType.Cube, "HandlePostFront", _rig, new Vector3(0f, 0.072f, 0.055f), new Vector3(0.022f, 0.042f, 0.022f), _accentMaterial);
            CreatePart(PrimitiveType.Cube, "HandlePostBack", _rig, new Vector3(0f, 0.072f, -0.055f), new Vector3(0.022f, 0.042f, 0.022f), _accentMaterial);

            // Status LED dot on top-rear
            CreatePart(PrimitiveType.Sphere, "StatusLed", _rig, new Vector3(0.052f, 0.055f, -0.055f), Vector3.one * 0.022f, _ledMaterial);
        }

        private void BuildBeam()
        {
            Material resourceMat = Resources.Load<Material>("SpectatorBeamUnlit");
            if (resourceMat != null)
            {
                _beamMaterial = new Material(resourceMat) { name = "SupervisorBeam" };
            }
            else
            {
                Shader lineShader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Standard");
                _beamMaterial = new Material(lineShader) { name = "SupervisorBeam" };
            }

            _beamLine = CreateLine("BeamLine", 2, false);
            _ringLine = CreateLine("BeamRing", _ringSegments, true);
            _ringLine.startWidth = 0.008f;
            _ringLine.endWidth = 0.008f;

            _spotMaterial = CreateTransparentSpotMaterial("SupervisorBeam_Spot");
            _spotDisc = CreatePart(PrimitiveType.Cylinder, "BeamSpot", transform, Vector3.zero, Vector3.one, _spotMaterial);
        }

        private static Material CreateTransparentSpotMaterial(string matName)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ??
                            Shader.Find("Sprites/Default") ??
                            Shader.Find("Standard");
            Material mat = new Material(shader) { name = matName };
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = 3000;
            return mat;
        }

        private LineRenderer CreateLine(string name, int positionCount, bool loop)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(transform, false);
            LineRenderer line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.loop = loop;
            line.positionCount = positionCount;
            line.sharedMaterial = _beamMaterial;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.numCapVertices = 2;
            line.enabled = false;
            return line;
        }

        private static Transform CreatePart(PrimitiveType type, string name, Transform parent, Vector3 localPosition, Vector3 localScale, Material material)
        {
            GameObject part = GameObject.CreatePrimitive(type);
            part.name = name;
            Destroy(part.GetComponent<Collider>());
            part.transform.SetParent(parent, false);
            part.transform.localPosition = localPosition;
            part.transform.localScale = localScale;
            Renderer renderer = part.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return part.transform;
        }

        private void ApplyRigColors()
        {
            if (_bodyMaterial == null) return;

            bool ghost = !_rigVisible && _ghostWhenHidden;
            Color bodyColor = ghost ? _ghostColor : new Color(0.14f, 0.16f, 0.20f, 1f);
            Color accentColor = ghost ? _ghostColor : (_isGrabbed ? _grabbedColor : _color);
            Color lensColor = ghost ? _ghostColor : (_isGrabbed ? Color.Lerp(_grabbedColor, Color.white, 0.35f) : Color.Lerp(_color, Color.cyan, 0.45f));
            Color ledColor = ghost ? _ghostColor : (_isGrabbed ? _grabbedColor : _color);

            SetMaterialColor(_bodyMaterial, bodyColor, 0.05f);
            SetMaterialColor(_accentMaterial, accentColor, _isGrabbed ? 0.35f : 0.12f);
            SetMaterialColor(_lensMaterial, lensColor, ghost ? 0f : 1.1f);
            SetMaterialColor(_ledMaterial, ledColor, ghost ? 0f : 1.8f);
        }

        private static void SetMaterialColor(Material material, Color color, float emission)
        {
            material.color = color;
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", color);
            }
            if (material.HasProperty("_EmissionColor"))
            {
                material.EnableKeyword("_EMISSION");
                material.SetColor("_EmissionColor", color * emission);
            }
        }

        private static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);

        private void OnDestroy()
        {
            if (_bodyMaterial != null) Destroy(_bodyMaterial);
            if (_accentMaterial != null) Destroy(_accentMaterial);
            if (_lensMaterial != null) Destroy(_lensMaterial);
            if (_ledMaterial != null) Destroy(_ledMaterial);
            if (_beamMaterial != null) Destroy(_beamMaterial);
            if (_spotMaterial != null) Destroy(_spotMaterial);
        }
    }
}
