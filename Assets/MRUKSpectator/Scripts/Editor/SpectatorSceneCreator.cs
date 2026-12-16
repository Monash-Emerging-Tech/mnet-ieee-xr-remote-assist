using System.Collections.Generic;
using System.IO;
using Meta.XR.MRUtilityKit;
using MRUKSpectator.CameraController;
using MRUKSpectator.Markers;
using MRUKSpectator.Models;
using MRUKSpectator.Network;
using MRUKSpectator.RealityCapture;
using MRUKSpectator.Simulation;
using MRUKSpectator.Supervisor;
using MRUKSpectator.UI;
using MRUKSpectator.Visualization;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace MRUKSpectator.Editor
{
    [InitializeOnLoad]
    public static class SpectatorSceneCreator
    {
        private const string PcScenePath = "Assets/MRUKSpectator/Scenes/SpectatorPC.unity";
        private const string QuestScenePath = "Assets/MRUKSpectator/Scenes/SpectatorQuest.unity";
        private const string MrukPrefabGuid = "c2e00db6d2dfa42ac8d821db8d493a44";

        static SpectatorSceneCreator()
        {
            EditorApplication.delayCall += EnsureScenesExist;
        }

        private static void EnsureScenesExist()
        {
            if (!File.Exists(PcScenePath))
            {
                CreateSpectatorPCScene();
            }
            if (!File.Exists(QuestScenePath))
            {
                CreateSpectatorQuestScene();
            }
        }

        [MenuItem("Tools/MRUK Spectator/1. Create Spectator PC Scene", priority = 1)]
        [MenuItem("MRUK Spectator/1. Create Spectator PC Scene", priority = 1)]
        public static void CreateSpectatorPCScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 1. Directional Light
            GameObject lightGo = new GameObject("Directional Light");
            Light light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            // 2. Camera with Orbit Controller
            GameObject camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            Camera cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.06f, 0.07f, 0.09f, 1f);
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            camGo.AddComponent<UniversalAdditionalCameraData>();
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<OrbitCameraController>();

            // 3. MRUK System
            string mrukPath = AssetDatabase.GUIDToAssetPath(MrukPrefabGuid);
            GameObject mrukPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(mrukPath);
            GameObject mrukGo;
            if (mrukPrefab != null)
            {
                mrukGo = (GameObject)PrefabUtility.InstantiatePrefab(mrukPrefab);
            }
            else
            {
                mrukGo = new GameObject("MRUK");
                mrukGo.AddComponent<MRUK>();
            }


            // 4. Spectator Managers
            GameObject mgrGo = new GameObject("SpectatorManager");
            mgrGo.AddComponent<SpectatorServer>();
            mgrGo.AddComponent<SpectatorRoomManager>();
            mgrGo.AddComponent<SpectatorMarkerManager>();
            mgrGo.AddComponent<SpectatorAnnotationManager>();
            mgrGo.AddComponent<SpectatorVoiceChat>();
            mgrGo.AddComponent<SpectatorModelManager>();
            mgrGo.AddComponent<SupervisorController>();
            mgrGo.AddComponent<SpectatorCameraStreamManager>();
            mgrGo.AddComponent<SpectatorMockQuestSimulator>();
            mgrGo.AddComponent<SpectatorCollaborationHUD>();

            // Save scene
            Directory.CreateDirectory(Path.GetDirectoryName(PcScenePath));
            EditorSceneManager.SaveScene(scene, PcScenePath);

            // 5. Build modern uGUI Canvas HUD
            SpectatorUIBuilder.BuildOrUpgradeCanvas();

            Debug.Log($"[SpectatorSceneCreator] Successfully created PC Spectator scene with uGUI: {PcScenePath}");
        }

        [MenuItem("Tools/MRUK Spectator/2. Create Spectator Quest Scene", priority = 2)]
        [MenuItem("MRUK Spectator/2. Create Spectator Quest Scene", priority = 2)]
        public static void CreateSpectatorQuestScene()
        {
            if (!File.Exists(QuestScenePath))
            {
                string baseScenePath = "Assets/MRUKSamples/Basic/MRUKBase.unity";
                if (!File.Exists(baseScenePath))
                {
                    Debug.LogError($"[SpectatorSceneCreator] Quest scene missing and template scene not found: {baseScenePath}");
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(QuestScenePath));
                AssetDatabase.CopyAsset(baseScenePath, QuestScenePath);
                AssetDatabase.Refresh();
            }

            var scene = EditorSceneManager.OpenScene(QuestScenePath, OpenSceneMode.Single);

            // Add QuestSender & SpectatorMarkerManager if not present
            QuestSender sender = Object.FindAnyObjectByType<QuestSender>();
            if (sender == null)
            {
                GameObject senderGo = new GameObject("QuestSender");
                senderGo.AddComponent<QuestSender>();
                senderGo.AddComponent<SpectatorMarkerManager>();
                senderGo.AddComponent<SpectatorAnnotationManager>();
                senderGo.AddComponent<SpectatorVoiceChat>();
                senderGo.AddComponent<SpectatorModelManager>();
                senderGo.AddComponent<QuestSettingsMenu>();
                senderGo.AddComponent<QuestFarRayVisualizer>();
                senderGo.AddComponent<SupervisorPresenceView>();
                senderGo.AddComponent<QuestRealityCapture>();
            }
            else
            {
                if (sender.GetComponent<SpectatorMarkerManager>() == null)
                {
                    sender.gameObject.AddComponent<SpectatorMarkerManager>();
                }
                if (sender.GetComponent<SpectatorAnnotationManager>() == null)
                {
                    sender.gameObject.AddComponent<SpectatorAnnotationManager>();
                }
                if (sender.GetComponent<SpectatorVoiceChat>() == null)
                {
                    sender.gameObject.AddComponent<SpectatorVoiceChat>();
                }
                if (sender.GetComponent<SpectatorModelManager>() == null)
                {
                    sender.gameObject.AddComponent<SpectatorModelManager>();
                }
                if (sender.GetComponent<QuestSettingsMenu>() == null)
                {
                    sender.gameObject.AddComponent<QuestSettingsMenu>();
                }
                if (sender.GetComponent<QuestFarRayVisualizer>() == null)
                {
                    sender.gameObject.AddComponent<QuestFarRayVisualizer>();
                }
                if (sender.GetComponent<SupervisorPresenceView>() == null)
                {
                    sender.gameObject.AddComponent<SupervisorPresenceView>();
                }
                if (sender.GetComponent<QuestRealityCapture>() == null)
                {
                    sender.gameObject.AddComponent<QuestRealityCapture>();
                }
            }

            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            AddSceneToBuildSettings(QuestScenePath);
            Debug.Log($"[SpectatorSceneCreator] Successfully created Quest Spectator scene: {QuestScenePath}");
        }

        [MenuItem("Tools/MRUK Spectator/Open Spectator PC Scene (Desktop)", priority = 10)]
        [MenuItem("MRUK Spectator/Open Spectator PC Scene (Desktop)", priority = 10)]
        public static void OpenPcScene()
        {
            if (File.Exists(PcScenePath))
            {
                EditorSceneManager.OpenScene(PcScenePath, OpenSceneMode.Single);
            }
            else
            {
                Debug.LogError($"[SpectatorSceneCreator] PC scene not found: {PcScenePath}");
            }
        }

        [MenuItem("Tools/MRUK Spectator/Open Spectator Quest Scene (Headset)", priority = 11)]
        [MenuItem("MRUK Spectator/Open Spectator Quest Scene (Headset)", priority = 11)]
        public static void OpenQuestScene()
        {
            if (File.Exists(QuestScenePath))
            {
                EditorSceneManager.OpenScene(QuestScenePath, OpenSceneMode.Single);
            }
            else
            {
                Debug.LogError($"[SpectatorSceneCreator] Quest scene not found: {QuestScenePath}");
            }
        }

        [MenuItem("Tools/MRUK Spectator/Build PC Spectator Standalone (.exe)", priority = 30)]
        [MenuItem("MRUK Spectator/Build PC Spectator Standalone (.exe)", priority = 30)]
        public static void BuildPcSpectatorStandalone()
        {
            EnsureBeamMaterialResource();
            if (!File.Exists(PcScenePath))
            {
                Debug.LogError($"[SpectatorSceneCreator] Cannot build: missing {PcScenePath}");
                return;
            }

            string outputDir = "Builds/PC";
            Directory.CreateDirectory(outputDir);
            string exePath = Path.Combine(outputDir, "MRUKSpectatorPC.exe");

            var options = new BuildPlayerOptions
            {
                scenes = new[] { PcScenePath },
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"[SpectatorSceneCreator] PC Spectator build succeeded: {exePath} ({report.summary.totalSize} bytes)");
            }
            else
            {
                Debug.LogError($"[SpectatorSceneCreator] PC Spectator build failed: {report.summary.result}");
            }
        }

        [MenuItem("Tools/MRUK Spectator/Verify Compile & Setup (Batchmode)", priority = 40)]
        [MenuItem("MRUK Spectator/Verify Compile & Setup (Batchmode)", priority = 40)]
        public static void VerifySetupBatchmode()
        {
            EnsureBeamMaterialResource();

            if (!File.Exists(PcScenePath))
            {
                Debug.LogError($"[SpectatorVerify] Missing PC scene: {PcScenePath}");
                return;
            }
            if (!File.Exists(QuestScenePath))
            {
                Debug.LogError($"[SpectatorVerify] Missing Quest scene: {QuestScenePath}");
                return;
            }

            TextAsset sampleRoom = Resources.Load<TextAsset>("SpectatorSampleRoom");
            if (sampleRoom == null || string.IsNullOrEmpty(sampleRoom.text))
            {
                Debug.LogError("[SpectatorVerify] Missing Resources/SpectatorSampleRoom.json!");
                return;
            }

            bool questEnabled = false;
            foreach (var s in EditorBuildSettings.scenes)
            {
                if (s.path == QuestScenePath && s.enabled)
                {
                    questEnabled = true;
                    break;
                }
            }
            if (!questEnabled)
            {
                Debug.LogWarning($"[SpectatorVerify] {QuestScenePath} is not enabled in EditorBuildSettings.");
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[SpectatorVerify] SUCCESS");
        }

        private static void EnsureBeamMaterialResource()
        {
            const string matPath = "Assets/MRUKSpectator/Resources/SpectatorBeamUnlit.mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(matPath) != null) return;

            Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) return;

            Directory.CreateDirectory(Path.GetDirectoryName(matPath));
            Material mat = new Material(shader) { name = "SpectatorBeamUnlit" };
            AssetDatabase.CreateAsset(mat, matPath);
            AssetDatabase.SaveAssets();
        }

        private static void AddSceneToBuildSettings(string scenePath)
        {
            List<EditorBuildSettingsScene> scenes = new(EditorBuildSettings.scenes);
            foreach (var s in scenes)
            {
                if (s.path == scenePath) return; // already added
            }
            scenes.Add(new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
