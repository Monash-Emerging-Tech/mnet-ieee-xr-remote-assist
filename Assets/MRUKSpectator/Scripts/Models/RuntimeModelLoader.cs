using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace MRUKSpectator.Models
{
    /// <summary>
    /// Tracks dynamically generated Meshes, Materials, and Textures so they are destroyed cleanly
    /// when an uploaded 3D model is removed.
    /// </summary>
    public class RuntimeModelAssetCleanup : MonoBehaviour
    {
        private readonly List<UnityEngine.Object> _assets = new();

        public void Track(UnityEngine.Object asset)
        {
            if (asset != null) _assets.Add(asset);
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _assets.Count; i++)
            {
                if (_assets[i] != null) Destroy(_assets[i]);
            }
            _assets.Clear();
        }
    }

    /// <summary>
    /// Zero-dependency runtime 3D model loader supporting uncompressed binary glTF 2.0 (.glb),
    /// Wavefront .obj, and a procedural 1:1 life-size reference chair.
    /// </summary>
    public static class RuntimeModelLoader
    {
        private const uint GlbMagic = 0x46546C67;    // "glTF"
        private const uint ChunkJson = 0x4E4F534A;   // "JSON"
        private const uint ChunkBin = 0x004E4942;    // "BIN\0"

        public static GameObject CreateSampleChair(string rootName = "LifeSizeChair")
        {
            GameObject root = new GameObject(string.IsNullOrEmpty(rootName) ? "LifeSizeChair" : rootName);
            RuntimeModelAssetCleanup cleanup = root.AddComponent<RuntimeModelAssetCleanup>();

            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material woodMat = new Material(litShader) { color = new Color(0.54f, 0.36f, 0.21f, 1f) };
            if (woodMat.HasProperty("_BaseColor")) woodMat.SetColor("_BaseColor", woodMat.color);
            if (woodMat.HasProperty("_Smoothness")) woodMat.SetFloat("_Smoothness", 0.35f);

            Material cushionMat = new Material(litShader) { color = new Color(0.18f, 0.25f, 0.34f, 1f) };
            if (cushionMat.HasProperty("_BaseColor")) cushionMat.SetColor("_BaseColor", cushionMat.color);
            if (cushionMat.HasProperty("_Smoothness")) cushionMat.SetFloat("_Smoothness", 0.15f);

            cleanup.Track(woodMat);
            cleanup.Track(cushionMat);

            // Real-world dining/task chair dimensions: 0.48m W x 0.50m D x 0.86m H, seat top 0.45m
            float legW = 0.042f;
            float legH = 0.41f;
            float dx = 0.195f;
            float dz = 0.205f;

            CreatePart(root.transform, "Leg_FL", PrimitiveType.Cube, new Vector3(-dx, legH * 0.5f, dz), new Vector3(legW, legH, legW), Vector3.zero, woodMat);
            CreatePart(root.transform, "Leg_FR", PrimitiveType.Cube, new Vector3(dx, legH * 0.5f, dz), new Vector3(legW, legH, legW), Vector3.zero, woodMat);
            CreatePart(root.transform, "Leg_BL", PrimitiveType.Cube, new Vector3(-dx, legH * 0.5f, -dz), new Vector3(legW, legH, legW), Vector3.zero, woodMat);
            CreatePart(root.transform, "Leg_BR", PrimitiveType.Cube, new Vector3(dx, legH * 0.5f, -dz), new Vector3(legW, legH, legW), Vector3.zero, woodMat);

            // Under-seat wood apron & seat cushion (top at 0.45m)
            CreatePart(root.transform, "SeatFrame", PrimitiveType.Cube, new Vector3(0f, 0.405f, 0f), new Vector3(0.45f, 0.025f, 0.47f), Vector3.zero, woodMat);
            CreatePart(root.transform, "SeatCushion", PrimitiveType.Cube, new Vector3(0f, 0.432f, 0.01f), new Vector3(0.48f, 0.036f, 0.48f), Vector3.zero, cushionMat);

            // Backrest stiles (to 0.86m) + upholstered backrest pad
            CreatePart(root.transform, "BackStile_L", PrimitiveType.Cube, new Vector3(-dx, 0.64f, -0.22f), new Vector3(legW, 0.44f, legW), new Vector3(-6f, 0f, 0f), woodMat);
            CreatePart(root.transform, "BackStile_R", PrimitiveType.Cube, new Vector3(dx, 0.64f, -0.22f), new Vector3(legW, 0.44f, legW), new Vector3(-6f, 0f, 0f), woodMat);
            CreatePart(root.transform, "BackrestPad", PrimitiveType.Cube, new Vector3(0f, 0.69f, -0.205f), new Vector3(0.46f, 0.30f, 0.045f), new Vector3(-6f, 0f, 0f), cushionMat);

            return root;
        }

        private static void CreatePart(Transform parent, string name, PrimitiveType type, Vector3 localPos, Vector3 localScale, Vector3 euler, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localEulerAngles = euler;
            go.transform.localScale = localScale;
            if (go.TryGetComponent(out Collider c)) UnityEngine.Object.Destroy(c);
            if (go.TryGetComponent(out MeshRenderer mr)) mr.sharedMaterial = mat;
        }

        public static GameObject LoadFromBytes(byte[] bytes, byte format, string rootName, out string error)
        {
            if (format == 2)
            {
                error = null;
                return CreateSampleChair(rootName);
            }
            if (format == 1)
            {
                return LoadObj(bytes, rootName, out error);
            }
            return LoadGlb(bytes, rootName, out error);
        }

        public static GameObject LoadGlb(byte[] glbBytes, string rootName, out string error)
        {
            error = null;
            if (glbBytes == null || glbBytes.Length < 20)
            {
                error = "GLB file is empty or truncated.";
                return null;
            }

            uint magic = BitConverter.ToUInt32(glbBytes, 0);
            uint version = BitConverter.ToUInt32(glbBytes, 4);
            if (magic != GlbMagic || version != 2)
            {
                error = "Invalid GLB v2 file header.";
                return null;
            }

            byte[] jsonBytes = null;
            byte[] binBytes = null;
            int offset = 12;
            while (offset + 8 <= glbBytes.Length)
            {
                uint chunkLen = BitConverter.ToUInt32(glbBytes, offset);
                uint chunkType = BitConverter.ToUInt32(glbBytes, offset + 4);
                offset += 8;
                if (offset + chunkLen > glbBytes.Length) break;

                if (chunkType == ChunkJson)
                {
                    jsonBytes = new byte[chunkLen];
                    Buffer.BlockCopy(glbBytes, offset, jsonBytes, 0, (int)chunkLen);
                }
                else if (chunkType == ChunkBin)
                {
                    binBytes = new byte[chunkLen];
                    Buffer.BlockCopy(glbBytes, offset, binBytes, 0, (int)chunkLen);
                }
                offset += (int)chunkLen;
            }

            if (jsonBytes == null)
            {
                error = "GLB missing JSON chunk.";
                return null;
            }

            string jsonText = Encoding.UTF8.GetString(jsonBytes).TrimEnd('\0', ' ');
            var doc = JsonMini.Parse(jsonText) as Dictionary<string, object>;
            if (doc == null)
            {
                error = "Failed to parse GLB JSON.";
                return null;
            }

            if (ContainsString(GetList(doc, "extensionsRequired"), "KHR_draco_mesh_compression"))
            {
                error = "GLB uses Draco compression. Export without Draco compression.";
                return null;
            }

            var bufferViews = GetList(doc, "bufferViews");
            var accessors = GetList(doc, "accessors");
            var images = GetList(doc, "images");
            var textures = GetList(doc, "textures");
            var materialsJson = GetList(doc, "materials");
            var meshesJson = GetList(doc, "meshes");
            var nodesJson = GetList(doc, "nodes");
            var scenesJson = GetList(doc, "scenes");

            if (meshesJson == null || meshesJson.Count == 0)
            {
                error = "GLB contains no meshes.";
                return null;
            }

            GameObject root = new GameObject(string.IsNullOrEmpty(rootName) ? "GlbModel" : rootName);
            RuntimeModelAssetCleanup cleanup = root.AddComponent<RuntimeModelAssetCleanup>();
            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

            Material defaultMat = new Material(litShader) { color = new Color(0.78f, 0.80f, 0.84f, 1f) };
            cleanup.Track(defaultMat);

            List<Material> materials = BuildGlbMaterials(materialsJson, textures, images, bufferViews, binBytes, litShader, defaultMat, cleanup);

            int sceneIdx = GetInt(doc, "scene", 0);
            List<object> rootNodeIndices = null;
            if (scenesJson != null && sceneIdx >= 0 && sceneIdx < scenesJson.Count && scenesJson[sceneIdx] is Dictionary<string, object> sceneDict)
            {
                rootNodeIndices = GetList(sceneDict, "nodes");
            }

            bool spawnedAnyMesh = false;
            if (nodesJson != null && rootNodeIndices != null && rootNodeIndices.Count > 0)
            {
                for (int i = 0; i < rootNodeIndices.Count; i++)
                {
                    int nodeIdx = ToInt(rootNodeIndices[i], -1);
                    if (nodeIdx >= 0)
                    {
                        if (BuildGlbNode(nodeIdx, root.transform, nodesJson, meshesJson, accessors, bufferViews, binBytes, materials, defaultMat, cleanup, ref error))
                        {
                            spawnedAnyMesh = true;
                        }
                        if (!string.IsNullOrEmpty(error))
                        {
                            UnityEngine.Object.Destroy(root);
                            return null;
                        }
                    }
                }
            }
            else
            {
                for (int m = 0; m < meshesJson.Count; m++)
                {
                    if (BuildGlbMesh(m, root.transform, meshesJson, accessors, bufferViews, binBytes, materials, defaultMat, cleanup, ref error))
                    {
                        spawnedAnyMesh = true;
                    }
                    if (!string.IsNullOrEmpty(error))
                    {
                        UnityEngine.Object.Destroy(root);
                        return null;
                    }
                }
            }

            if (!spawnedAnyMesh)
            {
                UnityEngine.Object.Destroy(root);
                error = "GLB contained no supported triangle geometry.";
                return null;
            }

            return root;
        }

        private static List<Material> BuildGlbMaterials(
            List<object> materialsJson,
            List<object> textures,
            List<object> images,
            List<object> bufferViews,
            byte[] binBytes,
            Shader litShader,
            Material defaultMat,
            RuntimeModelAssetCleanup cleanup)
        {
            var result = new List<Material>();
            if (materialsJson == null) return result;

            var texCache = new Dictionary<int, Texture2D>();

            for (int i = 0; i < materialsJson.Count; i++)
            {
                if (materialsJson[i] is not Dictionary<string, object> matDict)
                {
                    result.Add(defaultMat);
                    continue;
                }

                Material mat = new Material(litShader);
                Color baseColor = Color.white;
                float metallic = 0.0f;
                float roughness = 0.7f;
                Texture2D baseTex = null;

                if (GetDict(matDict, "pbrMetallicRoughness") is Dictionary<string, object> pbr)
                {
                    var factorList = GetList(pbr, "baseColorFactor");
                    if (factorList != null && factorList.Count >= 4)
                    {
                        baseColor = new Color(
                            ToFloat(factorList[0], 1f),
                            ToFloat(factorList[1], 1f),
                            ToFloat(factorList[2], 1f),
                            ToFloat(factorList[3], 1f));
                    }

                    metallic = Mathf.Clamp01(ToFloatObj(pbr.ContainsKey("metallicFactor") ? pbr["metallicFactor"] : null, 0f));
                    roughness = Mathf.Clamp01(ToFloatObj(pbr.ContainsKey("roughnessFactor") ? pbr["roughnessFactor"] : null, 0.7f));

                    if (GetDict(pbr, "baseColorTexture") is Dictionary<string, object> texRef)
                    {
                        int texIndex = GetInt(texRef, "index", -1);
                        if (texIndex >= 0 && textures != null && texIndex < textures.Count && textures[texIndex] is Dictionary<string, object> texDict)
                        {
                            int imgIndex = GetInt(texDict, "source", -1);
                            if (imgIndex >= 0)
                            {
                                baseTex = LoadGlbImage(imgIndex, images, bufferViews, binBytes, texCache, cleanup);
                            }
                        }
                    }
                }

                mat.color = baseColor;
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseColor);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 1f - roughness);
                if (baseTex != null)
                {
                    mat.mainTexture = baseTex;
                    if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", baseTex);
                }

                string alphaMode = GetString(matDict, "alphaMode", "OPAQUE");
                if (alphaMode == "BLEND")
                {
                    if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
                    mat.renderQueue = (int)RenderQueue.Transparent;
                }

                cleanup.Track(mat);
                result.Add(mat);
            }

            return result;
        }

        private static Texture2D LoadGlbImage(
            int imgIndex,
            List<object> images,
            List<object> bufferViews,
            byte[] binBytes,
            Dictionary<int, Texture2D> cache,
            RuntimeModelAssetCleanup cleanup)
        {
            if (cache.TryGetValue(imgIndex, out Texture2D existing)) return existing;
            if (images == null || imgIndex < 0 || imgIndex >= images.Count || binBytes == null) return null;
            if (images[imgIndex] is not Dictionary<string, object> imgDict) return null;

            int viewIdx = GetInt(imgDict, "bufferView", -1);
            if (viewIdx < 0 || bufferViews == null || viewIdx >= bufferViews.Count) return null;
            if (bufferViews[viewIdx] is not Dictionary<string, object> view) return null;

            int byteOffset = GetInt(view, "byteOffset", 0);
            int byteLength = GetInt(view, "byteLength", 0);
            if (byteLength <= 0 || byteOffset < 0 || byteOffset + byteLength > binBytes.Length) return null;

            byte[] imgBytes = new byte[byteLength];
            Buffer.BlockCopy(binBytes, byteOffset, imgBytes, 0, byteLength);

            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!tex.LoadImage(imgBytes, false))
            {
                UnityEngine.Object.Destroy(tex);
                return null;
            }
            tex.Apply(true, false);
            cleanup.Track(tex);
            cache[imgIndex] = tex;
            return tex;
        }

        private static bool BuildGlbNode(
            int nodeIdx,
            Transform parent,
            List<object> nodesJson,
            List<object> meshesJson,
            List<object> accessors,
            List<object> bufferViews,
            byte[] binBytes,
            List<Material> materials,
            Material defaultMat,
            RuntimeModelAssetCleanup cleanup,
            ref string error)
        {
            if (nodeIdx < 0 || nodeIdx >= nodesJson.Count) return false;
            if (nodesJson[nodeIdx] is not Dictionary<string, object> nodeDict) return false;

            string nodeName = GetString(nodeDict, "name", $"Node_{nodeIdx}");
            GameObject nodeGo = new GameObject(nodeName);
            nodeGo.transform.SetParent(parent, false);
            ApplyGlbNodeTransform(nodeGo.transform, nodeDict);

            bool any = false;
            int meshIdx = GetInt(nodeDict, "mesh", -1);
            if (meshIdx >= 0)
            {
                if (BuildGlbMesh(meshIdx, nodeGo.transform, meshesJson, accessors, bufferViews, binBytes, materials, defaultMat, cleanup, ref error))
                {
                    any = true;
                }
                if (!string.IsNullOrEmpty(error)) return false;
            }

            var children = GetList(nodeDict, "children");
            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    int childIdx = ToInt(children[i], -1);
                    if (childIdx >= 0)
                    {
                        if (BuildGlbNode(childIdx, nodeGo.transform, nodesJson, meshesJson, accessors, bufferViews, binBytes, materials, defaultMat, cleanup, ref error))
                        {
                            any = true;
                        }
                        if (!string.IsNullOrEmpty(error)) return false;
                    }
                }
            }

            return any;
        }

        private static void ApplyGlbNodeTransform(Transform t, Dictionary<string, object> nodeDict)
        {
            var matList = GetList(nodeDict, "matrix");
            if (matList != null && matList.Count >= 16)
            {
                Matrix4x4 m = new Matrix4x4();
                for (int c = 0; c < 4; c++)
                {
                    for (int r = 0; r < 4; r++)
                    {
                        m[r, c] = ToFloat(matList[c * 4 + r], 0f);
                    }
                }
                // Convert glTF RH matrix to Unity LH via X-axis reflection: S * M * S, S = diag(-1, 1, 1, 1)
                Matrix4x4 flipX = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
                Matrix4x4 u = flipX * m * flipX;
                t.localPosition = u.GetColumn(3);
                Vector3 fwd = u.GetColumn(2);
                Vector3 up = u.GetColumn(1);
                if (fwd.sqrMagnitude > 1e-8f && up.sqrMagnitude > 1e-8f)
                {
                    t.localRotation = Quaternion.LookRotation(fwd.normalized, up.normalized);
                }
                t.localScale = new Vector3(u.GetColumn(0).magnitude, u.GetColumn(1).magnitude, u.GetColumn(2).magnitude);
                return;
            }

            Vector3 pos = Vector3.zero;
            Quaternion rot = Quaternion.identity;
            Vector3 scl = Vector3.one;

            var tList = GetList(nodeDict, "translation");
            if (tList != null && tList.Count >= 3)
            {
                pos = new Vector3(-ToFloat(tList[0], 0f), ToFloat(tList[1], 0f), ToFloat(tList[2], 0f));
            }

            var rList = GetList(nodeDict, "rotation");
            if (rList != null && rList.Count >= 4)
            {
                rot = new Quaternion(ToFloat(rList[0], 0f), -ToFloat(rList[1], 0f), -ToFloat(rList[2], 0f), ToFloat(rList[3], 1f));
            }

            var sList = GetList(nodeDict, "scale");
            if (sList != null && sList.Count >= 3)
            {
                scl = new Vector3(ToFloat(sList[0], 1f), ToFloat(sList[1], 1f), ToFloat(sList[2], 1f));
            }

            t.localPosition = pos;
            t.localRotation = rot;
            t.localScale = scl;
        }

        private static bool BuildGlbMesh(
            int meshIdx,
            Transform parent,
            List<object> meshesJson,
            List<object> accessors,
            List<object> bufferViews,
            byte[] binBytes,
            List<Material> materials,
            Material defaultMat,
            RuntimeModelAssetCleanup cleanup,
            ref string error)
        {
            if (meshIdx < 0 || meshIdx >= meshesJson.Count || binBytes == null) return false;
            if (meshesJson[meshIdx] is not Dictionary<string, object> meshDict) return false;

            var primitives = GetList(meshDict, "primitives");
            if (primitives == null) return false;

            bool builtAny = false;
            for (int p = 0; p < primitives.Count; p++)
            {
                if (primitives[p] is not Dictionary<string, object> prim) continue;

                if (GetDict(prim, "extensions") is Dictionary<string, object> exts && exts.ContainsKey("KHR_draco_mesh_compression"))
                {
                    error = "GLB mesh uses Draco compression. Export without Draco compression.";
                    return false;
                }

                int mode = GetInt(prim, "mode", 4);
                if (mode != 4) continue; // Only TRIANGLES supported

                var attrs = GetDict(prim, "attributes");
                if (attrs == null) continue;

                int posAcc = GetInt(attrs, "POSITION", -1);
                if (posAcc < 0) continue;

                Vector3[] positions = ReadAccessorVec3(posAcc, accessors, bufferViews, binBytes, negateX: true);
                if (positions == null || positions.Length == 0) continue;

                int normAcc = GetInt(attrs, "NORMAL", -1);
                Vector3[] normals = normAcc >= 0 ? ReadAccessorVec3(normAcc, accessors, bufferViews, binBytes, negateX: true) : null;

                int uvAcc = GetInt(attrs, "TEXCOORD_0", -1);
                Vector2[] uvs = uvAcc >= 0 ? ReadAccessorVec2(uvAcc, accessors, bufferViews, binBytes, flipV: true) : null;

                int idxAcc = GetInt(prim, "indices", -1);
                int[] tris = idxAcc >= 0
                    ? ReadAccessorIndices(idxAcc, accessors, bufferViews, binBytes)
                    : BuildSequentialIndices(positions.Length);
                if (tris == null || tris.Length < 3) continue;

                // Flip winding (i0, i1, i2) -> (i0, i2, i1) after X-mirroring
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    int tmp = tris[i + 1];
                    tris[i + 1] = tris[i + 2];
                    tris[i + 2] = tmp;
                }

                Mesh mesh = new Mesh
                {
                    name = $"{GetString(meshDict, "name", "Mesh")}_{p}",
                    indexFormat = positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                    vertices = positions
                };

                if (normals != null && normals.Length == positions.Length) mesh.normals = normals;
                if (uvs != null && uvs.Length == positions.Length) mesh.uv = uvs;
                mesh.triangles = tris;
                if (normals == null || normals.Length != positions.Length) mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                cleanup.Track(mesh);

                GameObject part = new GameObject($"Prim_{p}");
                part.transform.SetParent(parent, false);
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer mr = part.AddComponent<MeshRenderer>();
                int matIdx = GetInt(prim, "material", -1);
                mr.sharedMaterial = (matIdx >= 0 && matIdx < materials.Count) ? materials[matIdx] : defaultMat;

                builtAny = true;
            }

            return builtAny;
        }

        private static bool TryGetAccessorSpan(
            int accessorIdx,
            List<object> accessors,
            List<object> bufferViews,
            byte[] binBytes,
            int expectedMinElementBytes,
            out int count,
            out int componentType,
            out bool normalized,
            out int offset,
            out int stride)
        {
            count = 0;
            componentType = 0;
            normalized = false;
            offset = 0;
            stride = 0;

            if (accessors == null || accessorIdx < 0 || accessorIdx >= accessors.Count) return false;
            if (accessors[accessorIdx] is not Dictionary<string, object> acc) return false;

            int viewIdx = GetInt(acc, "bufferView", -1);
            if (viewIdx < 0 || bufferViews == null || viewIdx >= bufferViews.Count) return false;
            if (bufferViews[viewIdx] is not Dictionary<string, object> view) return false;

            count = GetInt(acc, "count", 0);
            componentType = GetInt(acc, "componentType", 0);
            normalized = acc.ContainsKey("normalized") && acc["normalized"] is bool b && b;

            int viewOffset = GetInt(view, "byteOffset", 0);
            int accOffset = GetInt(acc, "byteOffset", 0);
            offset = viewOffset + accOffset;
            stride = GetInt(view, "byteStride", 0);
            if (stride <= 0) stride = expectedMinElementBytes;

            return count > 0 && offset >= 0 && binBytes != null && (offset + (count - 1) * stride + expectedMinElementBytes) <= binBytes.Length;
        }

        private static Vector3[] ReadAccessorVec3(int accessorIdx, List<object> accessors, List<object> bufferViews, byte[] binBytes, bool negateX)
        {
            if (!TryGetAccessorSpan(accessorIdx, accessors, bufferViews, binBytes, 12,
                out int count, out int compType, out _, out int baseOff, out int stride))
            {
                return null;
            }
            if (compType != 5126) return null; // FLOAT

            Vector3[] arr = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                int o = baseOff + i * stride;
                float x = BitConverter.ToSingle(binBytes, o);
                float y = BitConverter.ToSingle(binBytes, o + 4);
                float z = BitConverter.ToSingle(binBytes, o + 8);
                arr[i] = new Vector3(negateX ? -x : x, y, z);
            }
            return arr;
        }

        private static Vector2[] ReadAccessorVec2(int accessorIdx, List<object> accessors, List<object> bufferViews, byte[] binBytes, bool flipV)
        {
            if (accessors == null || accessorIdx < 0 || accessorIdx >= accessors.Count) return null;
            if (accessors[accessorIdx] is not Dictionary<string, object> acc) return null;
            int compType = GetInt(acc, "componentType", 5126);
            int minBytes = compType == 5126 ? 8 : (compType == 5123 ? 4 : 2);

            if (!TryGetAccessorSpan(accessorIdx, accessors, bufferViews, binBytes, minBytes,
                out int count, out _, out bool normalized, out int baseOff, out int stride))
            {
                return null;
            }

            Vector2[] arr = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                int o = baseOff + i * stride;
                float u, v;
                if (compType == 5126)
                {
                    u = BitConverter.ToSingle(binBytes, o);
                    v = BitConverter.ToSingle(binBytes, o + 4);
                }
                else if (compType == 5123)
                {
                    u = BitConverter.ToUInt16(binBytes, o) / (normalized ? 65535f : 1f);
                    v = BitConverter.ToUInt16(binBytes, o + 2) / (normalized ? 65535f : 1f);
                }
                else
                {
                    u = binBytes[o] / (normalized ? 255f : 1f);
                    v = binBytes[o + 1] / (normalized ? 255f : 1f);
                }
                arr[i] = new Vector2(u, flipV ? 1f - v : v);
            }
            return arr;
        }

        private static int[] ReadAccessorIndices(int accessorIdx, List<object> accessors, List<object> bufferViews, byte[] binBytes)
        {
            if (accessors == null || accessorIdx < 0 || accessorIdx >= accessors.Count) return null;
            if (accessors[accessorIdx] is not Dictionary<string, object> acc) return null;
            int compType = GetInt(acc, "componentType", 5123);
            int elemSize = compType == 5125 ? 4 : (compType == 5123 ? 2 : 1);

            if (!TryGetAccessorSpan(accessorIdx, accessors, bufferViews, binBytes, elemSize,
                out int count, out _, out _, out int baseOff, out int stride))
            {
                return null;
            }

            int[] indices = new int[count];
            for (int i = 0; i < count; i++)
            {
                int o = baseOff + i * stride;
                if (compType == 5125) indices[i] = (int)BitConverter.ToUInt32(binBytes, o);
                else if (compType == 5123) indices[i] = BitConverter.ToUInt16(binBytes, o);
                else indices[i] = binBytes[o];
            }
            return indices;
        }

        private static int[] BuildSequentialIndices(int vertCount)
        {
            int[] idx = new int[vertCount];
            for (int i = 0; i < vertCount; i++) idx[i] = i;
            return idx;
        }

        public static GameObject LoadObj(byte[] objBytes, string rootName, out string error)
        {
            error = null;
            if (objBytes == null || objBytes.Length == 0)
            {
                error = "OBJ file is empty.";
                return null;
            }

            string text = Encoding.UTF8.GetString(objBytes);
            var rawPos = new List<Vector3>();
            var rawNorm = new List<Vector3>();
            var rawUv = new List<Vector2>();

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            bool hasNorms = false;
            bool hasUvs = false;

            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int l = 0; l < lines.Length; l++)
            {
                string line = lines[l].Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                string[] parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;

                if (parts[0] == "v" && parts.Length >= 4)
                {
                    float x = ParseF(parts[1]);
                    float y = ParseF(parts[2]);
                    float z = ParseF(parts[3]);
                    rawPos.Add(new Vector3(-x, y, z));
                }
                else if (parts[0] == "vn" && parts.Length >= 4)
                {
                    float x = ParseF(parts[1]);
                    float y = ParseF(parts[2]);
                    float z = ParseF(parts[3]);
                    rawNorm.Add(new Vector3(-x, y, z).normalized);
                }
                else if (parts[0] == "vt" && parts.Length >= 3)
                {
                    rawUv.Add(new Vector2(ParseF(parts[1]), ParseF(parts[2])));
                }
                else if (parts[0] == "f" && parts.Length >= 4)
                {
                    int faceVerts = parts.Length - 1;
                    int[] faceIndices = new int[faceVerts];
                    for (int fv = 0; fv < faceVerts; fv++)
                    {
                        string[] comps = parts[1 + fv].Split('/');
                        int pi = ResolveObjIndex(comps[0], rawPos.Count);
                        int ti = comps.Length > 1 ? ResolveObjIndex(comps[1], rawUv.Count) : -1;
                        int ni = comps.Length > 2 ? ResolveObjIndex(comps[2], rawNorm.Count) : -1;

                        faceIndices[fv] = verts.Count;
                        verts.Add(pi >= 0 ? rawPos[pi] : Vector3.zero);
                        if (ti >= 0) { hasUvs = true; uvs.Add(rawUv[ti]); } else uvs.Add(Vector2.zero);
                        if (ni >= 0) { hasNorms = true; norms.Add(rawNorm[ni]); } else norms.Add(Vector3.up);
                    }

                    // Fan triangulation with flipped winding for X-flipped coords
                    for (int t = 1; t + 1 < faceVerts; t++)
                    {
                        tris.Add(faceIndices[0]);
                        tris.Add(faceIndices[t + 1]);
                        tris.Add(faceIndices[t]);
                    }
                }
            }

            if (verts.Count == 0 || tris.Count < 3)
            {
                error = "OBJ contained no triangle faces.";
                return null;
            }

            GameObject root = new GameObject(string.IsNullOrEmpty(rootName) ? "ObjModel" : rootName);
            RuntimeModelAssetCleanup cleanup = root.AddComponent<RuntimeModelAssetCleanup>();

            Mesh mesh = new Mesh
            {
                name = root.name + "_Mesh",
                indexFormat = verts.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                vertices = verts.ToArray(),
                triangles = tris.ToArray()
            };
            if (hasUvs) mesh.uv = uvs.ToArray();
            if (hasNorms) mesh.normals = norms.ToArray();
            else mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material mat = new Material(litShader) { color = new Color(0.76f, 0.79f, 0.84f, 1f) };
            cleanup.Track(mesh);
            cleanup.Track(mat);

            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            root.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return root;
        }

        private static int ResolveObjIndex(string token, int count)
        {
            if (string.IsNullOrEmpty(token)) return -1;
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return -1;
            if (idx > 0) idx -= 1;
            else if (idx < 0) idx = count + idx;
            else return -1;
            return (idx >= 0 && idx < count) ? idx : -1;
        }

        private static float ParseF(string s)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) ? val : 0f;
        }

        private static List<object> GetList(Dictionary<string, object> d, string k)
            => d != null && d.TryGetValue(k, out object v) ? v as List<object> : null;

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string k)
            => d != null && d.TryGetValue(k, out object v) ? v as Dictionary<string, object> : null;

        private static string GetString(Dictionary<string, object> d, string k, string fallback)
            => d != null && d.TryGetValue(k, out object v) && v is string s ? s : fallback;

        private static int GetInt(Dictionary<string, object> d, string k, int fallback)
            => d != null && d.TryGetValue(k, out object v) ? ToInt(v, fallback) : fallback;

        private static int ToInt(object v, int fallback)
            => v is double num ? (int)Math.Round(num) : (v is int i ? i : fallback);

        private static float ToFloat(object v, float fallback)
            => v is double num ? (float)num : (v is float f ? f : fallback);

        private static float ToFloatObj(object v, float fallback) => ToFloat(v, fallback);

        private static bool ContainsString(List<object> list, string target)
        {
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is string s && s == target) return true;
            }
            return false;
        }

        private static class JsonMini
        {
            public static object Parse(string json)
            {
                if (string.IsNullOrEmpty(json)) return null;
                int index = 0;
                return ParseValue(json, ref index);
            }

            private static void SkipWs(string s, ref int i)
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            }

            private static object ParseValue(string s, ref int i)
            {
                SkipWs(s, ref i);
                if (i >= s.Length) return null;

                char c = s[i];
                if (c == '{') return ParseObject(s, ref i);
                if (c == '[') return ParseArray(s, ref i);
                if (c == '"') return ParseString(s, ref i);
                if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
                if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
                if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
                return ParseNumber(s, ref i);
            }

            private static Dictionary<string, object> ParseObject(string s, ref int i)
            {
                var dict = new Dictionary<string, object>();
                i++; // '{'
                while (i < s.Length)
                {
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == '}') { i++; return dict; }
                    string key = ParseString(s, ref i);
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ':') i++;
                    object val = ParseValue(s, ref i);
                    if (key != null) dict[key] = val;
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return dict; }
                    break;
                }
                return dict;
            }

            private static List<object> ParseArray(string s, ref int i)
            {
                var list = new List<object>();
                i++; // '['
                while (i < s.Length)
                {
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ']') { i++; return list; }
                    list.Add(ParseValue(s, ref i));
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return list; }
                    break;
                }
                return list;
            }

            private static string ParseString(string s, ref int i)
            {
                if (i >= s.Length || s[i] != '"') return string.Empty;
                i++;
                var sb = new StringBuilder();
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\' && i < s.Length)
                    {
                        char esc = s[i++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                                {
                                    sb.Append((char)cp);
                                    i += 4;
                                }
                                break;
                            default: sb.Append(esc); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            private static double ParseNumber(string s, ref int i)
            {
                int start = i;
                while (i < s.Length && "0123456789+-.eE".IndexOf(s[i]) >= 0) i++;
                string token = s.Substring(start, i - start);
                return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0.0;
            }
        }
    }
}
