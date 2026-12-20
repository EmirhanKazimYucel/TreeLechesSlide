#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unity.MLAgents.Policies;
using Unity.InferenceEngine;
using PlaytesterAI.AI;
using PlaytesterAI.Analytics;
using PlaytesterAI.Core;
using PlaytesterAI.Environment;

namespace PlaytesterAI.EditorTools
{
    /// <summary>
    /// Eğitim oynatıcısı derleme ve toplu (batchmode) deney komutları. Komut satırından:
    ///   Unity.exe -batchmode -projectPath ... -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.BuildTrainingPlayer
    /// Deney parametreleri ortam değişkenleriyle verilir (PT_*). Ayrıntılar: Docs/PLAYTESTER_KULLANIM.md
    /// </summary>
    public static class PlaytesterBatch
    {
        public const string PlaytesterRoot = "Assets/Playtester";
        public const string ScenesDir = "Assets/Scenes";
        public const string TrainingScenePath = ScenesDir + "/PlaytesterTraining.unity";

        public static string Env(string key, string def)
        {
            string v = System.Environment.GetEnvironmentVariable(key);
            return string.IsNullOrEmpty(v) ? def : v;
        }

        private static int EnvInt(string key, int def) => int.TryParse(Env(key, ""), out int v) ? v : def;
        private static float EnvFloat(string key, float def) => float.TryParse(Env(key, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        // ----------------------------------------------------------------------------------------------------------
        // Ortak yardımcılar
        // ----------------------------------------------------------------------------------------------------------

        /// <summary>Ajanın politikasını ayarlar: ONNX modeli (InferenceOnly) veya kural tabanlı/rastgele (HeuristicOnly).</summary>
        public static void ConfigureAgentPolicy(PlaytesterAgent agent, ModelAsset model, bool random)
        {
            if (agent == null) return;
            BehaviorParameters bp = agent.GetComponent<BehaviorParameters>();
            if (bp == null) bp = agent.gameObject.AddComponent<BehaviorParameters>();
            PlatformerController2D ctrl = agent.GetComponent<PlatformerController2D>();
            PlaytesterAgent.ConfigureBehaviorParameters(bp, ctrl.ActiveMechanic);
            if (model != null)
            {
                bp.Model = model;
                bp.BehaviorType = BehaviorType.InferenceOnly;
                bp.InferenceDevice = InferenceDevice.Burst;
                agent.randomPolicy = false;
            }
            else
            {
                bp.Model = null;
                bp.BehaviorType = BehaviorType.HeuristicOnly;
                agent.randomPolicy = random;
            }
            EditorUtility.SetDirty(bp);
            EditorUtility.SetDirty(agent);
        }

        public static void ExportHybridReport(KinematicAnalyzer ka, TelemetryLogger telemetry, string path)
        {
            ka.AnalyzeCurrentScene();
            ka.MergeEmpiricalResults(telemetry);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonUtility.ToJson(new PlaytesterEvaluationRunner.HybridReport
            {
                scene = EditorSceneManager.GetActiveScene().name,
                policy = "editor",
                isGoalReachableFromStart = ka.isGoalReachableFromStart,
                isIntendedSequenceFullyReachable = ka.isIntendedSequenceFullyReachable,
                maxJumpHeight = ka.physicsConfig.MaxJumpHeight,
                maxFlatReach = ka.physicsConfig.MaxFlatHorizontalReach,
                reachableGraphEdges = ka.reachableGraphEdges,
                platformCount = ka.analyzedPlatformCount,
                transitions = ka.transitionResults.ToArray()
            }, true));
            Debug.Log($"[AI Playtester] Hibrit rapor: {Path.GetFullPath(path)}");
        }

        private static ModelAsset LoadModel(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            ModelAsset m = AssetDatabase.LoadAssetAtPath<ModelAsset>(assetPath);
            if (m == null) Debug.LogError($"[PlaytesterBatch] Model yüklenemedi: {assetPath}");
            return m;
        }

        private static void EnsureFolder(string path)
        {
            string[] parts = path.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        // ----------------------------------------------------------------------------------------------------------
        // Eğitim sahnesi ve oynatıcı
        // ----------------------------------------------------------------------------------------------------------

        [MenuItem("AI Playtester/Eğitim/Eğitim Sahnesini Oluştur")]
        public static string CreateTrainingScene()
        {
            EnsureFolder(ScenesDir);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject camObj = new GameObject("Main Camera");
            Camera cam = camObj.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 12f;
            cam.transform.position = new Vector3(15f, 3f, -10f);
            camObj.tag = "MainCamera";

            GameObject boot = new GameObject("TrainingBootstrap");
            boot.AddComponent<TrainingBootstrap>();
            EditorSceneManager.SaveScene(scene, TrainingScenePath);
            AssetDatabase.SaveAssets();
            return TrainingScenePath;
        }

        [MenuItem("AI Playtester/Eğitim/Eğitim Oynatıcısını Derle (Windows)")]
        public static void BuildTrainingPlayer()
        {
            string scenePath = CreateTrainingScene();
            string output = Env("PT_BUILD", "C:/PlaytesterML/builds/PlaytesterTraining/PlaytesterTraining.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(output));

            PlayerSettings.runInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 640;
            PlayerSettings.defaultScreenHeight = 360;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.visibleInBackground = true;
            PlayerSettings.usePlayerLog = true;

            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            });
            bool ok = report.summary.result == BuildResult.Succeeded;
            Debug.Log($"[PlaytesterBatch] Eğitim oynatıcısı derlemesi: {report.summary.result} ({report.summary.totalSize / (1024 * 1024)} MB) → {output}");
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        // ----------------------------------------------------------------------------------------------------------
        // Deney: görülmemiş prosedürel seviyeler üzerinde değerlendirme
        // ----------------------------------------------------------------------------------------------------------

        /// <summary>
        /// PT_MECH=jump|platformer, PT_STAGE=0..3, PT_POLICY=model|heuristic|random, PT_MODEL=Assets/.../x.onnx,
        /// PT_EPISODES, PT_ARENAS, PT_TIMESCALE, PT_OUT, PT_LABEL, PT_PHYSICS="v,j,g" (isteğe bağlı)
        /// </summary>
        public static void EvaluateGenerated()
        {
            string mech = Env("PT_MECH", "jump");
            int stage = EnvInt("PT_STAGE", 3);
            string policy = Env("PT_POLICY", "heuristic");
            int arenas = EnvInt("PT_ARENAS", 16);
            bool jump = mech.StartsWith("jump");

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject boot = new GameObject("EvaluationBootstrap");
            boot.SetActive(false);
            TrainingBootstrap tb = boot.AddComponent<TrainingBootstrap>();
            tb.evaluationMode = true;
            tb.fixedStage = stage;
            tb.jumpOnlyArenas = jump ? arenas : 0;
            tb.platformerArenas = jump ? 0 : arenas;
            tb.createVisuals = false;
            tb.randomizePhysics = false;
            tb.randomPolicy = policy == "random";
            tb.behaviorType = policy == "model" ? BehaviorType.InferenceOnly : BehaviorType.HeuristicOnly;
            if (policy == "model")
            {
                ModelAsset m = LoadModel(Env("PT_MODEL", ""));
                if (jump) tb.jumpOnlyModel = m; else tb.platformerModel = m;
            }
            string phys = Env("PT_PHYSICS", "");
            if (!string.IsNullOrEmpty(phys))
            {
                string[] p = phys.Split(',');
                tb.useCustomPhysics = true;
                tb.customPhysics = TrainingArena.DefaultPhysics();
                tb.customPhysics.maxMoveSpeed = float.Parse(p[0], CultureInfo.InvariantCulture);
                tb.customPhysics.jumpVelocity = float.Parse(p[1], CultureInfo.InvariantCulture);
                tb.customPhysics.gravityScale = float.Parse(p[2], CultureInfo.InvariantCulture);
            }
            boot.SetActive(true);

            AddRunner(Env("PT_LABEL", $"gen_{mech}_s{stage}_{policy}"), policy);
            EnterPlayMode();
        }

        // ----------------------------------------------------------------------------------------------------------
        // Deney: mevcut bir oyun sahnesinde değerlendirme (TreeLechesSlide Level1/SampleScene, WASD test bölümü)
        // ----------------------------------------------------------------------------------------------------------

        /// <summary>PT_SCENE=Assets/Scenes/Level1.unity, PT_POLICY, PT_MODEL, PT_EPISODES, PT_TIMESCALE, PT_OUT, PT_LABEL</summary>
        public static void EvaluateScene()
        {
            string scenePath = Env("PT_SCENE", "Assets/Scenes/Level1.unity");
            string policy = Env("PT_POLICY", "heuristic");
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);

            UniversalSceneScanner scanner = PlaytesterSceneBuilder.ScanAndAdaptExistingGame(null, null);
            if (scanner == null || scanner.discoveredPlayer == null)
            {
                Debug.LogError("[PlaytesterBatch] Player bulunamadı.");
                if (Application.isBatchMode) EditorApplication.Exit(2);
                return;
            }
            PlaytesterAgent agent = scanner.discoveredPlayer.GetComponent<PlaytesterAgent>();
            ConfigureAgentPolicy(agent, policy == "model" ? LoadModel(Env("PT_MODEL", "")) : null, policy == "random");
            agent.maxEpisodeSeconds = EnvFloat("PT_MAX_EPISODE_SEC", 60f);
            agent.stuckTimeoutSeconds = EnvFloat("PT_STUCK_SEC", 10f);

            TelemetryLogger tl = scanner.GetComponent<TelemetryLogger>();
            if (tl != null) tl.ClearAllTelemetry();

            PlaytesterEvaluationRunner runner = AddRunner(Env("PT_LABEL", Path.GetFileNameWithoutExtension(scenePath) + "_" + policy), policy);
            runner.transform.SetParent(scanner.transform, false);
            SessionState.SetBool(PlaytesterAgent.AutoRunSessionKey, true);
            EnterPlayMode();
        }

        /// <summary>
        /// PT_SCENE sahnesini tarar, Auto-Fix uygular ve sonucu PT_FIXED_SCENE yoluna YENİ bir sahne olarak kaydeder
        /// (orijinal sahne değiştirilmez). Ardından düzeltilmiş sahne EvaluateScene ile tekrar test edilebilir.
        /// </summary>
        public static void AutoFixScene()
        {
            string scenePath = Env("PT_SCENE", "Assets/Scenes/WASD_TestLevel.unity");
            string outPath = Env("PT_FIXED_SCENE", scenePath.Replace(".unity", "_AutoFixed.unity"));
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            UniversalSceneScanner scanner = PlaytesterSceneBuilder.ScanAndAdaptExistingGame(null, null);
            KinematicAnalyzer ka = scanner != null ? scanner.GetComponent<KinematicAnalyzer>() : null;
            if (ka == null) ka = KinematicAnalyzer.FindOneInScene<KinematicAnalyzer>();
            ka.AnalyzeCurrentScene();
            int before = ka.impossibleGaps.Count;
            string beforeList = string.Join("; ", ka.impossibleGaps.ConvertAll(g => $"{g.fromPlatformId}->{g.toPlatformId} [{g.diagnosisCode}] Δ={g.suggestedPositionDelta}"));
            PlaytesterSceneBuilder.AutoFix(ka, out int fixes);
            int after = ka.impossibleGaps.Count;
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), outPath, true);
            Debug.Log($"[PlaytesterBatch] Auto-Fix: önce {before} imkânsız geçiş ({beforeList}), {fixes} düzeltme, sonra {after}. → {outPath}");
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>Analizör doğruluk deneyi (kâhin): PT_PAIRS (mekanik başına çift sayısı), PT_SEED, PT_ORACLE_OUT.</summary>
        public static void RunTransitionOracle()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject go = new GameObject("TransitionOracle");
            TransitionOracleExperiment ex = go.AddComponent<TransitionOracleExperiment>();
            ex.pairsPerMechanic = EnvInt("PT_PAIRS", 300);
            ex.seed = EnvInt("PT_SEED", 20261213);
            ex.outputPath = Env("PT_ORACLE_OUT", "C:/PlaytesterML/results/oracle/transition_oracle.json");
            ex.exitEditorWhenDone = Application.isBatchMode;
            EnterPlayMode();
        }

        private static PlaytesterEvaluationRunner AddRunner(string label, string policy)
        {
            GameObject go = new GameObject("EvaluationRunner");
            PlaytesterEvaluationRunner r = go.AddComponent<PlaytesterEvaluationRunner>();
            r.label = label;
            r.policyName = policy;
            r.targetEpisodes = EnvInt("PT_EPISODES", 200);
            r.timeScale = EnvFloat("PT_TIMESCALE", 20f);
            r.outputDirectory = Env("PT_OUT", "C:/PlaytesterML/results");
            r.wallClockLimitSeconds = EnvFloat("PT_WALL_LIMIT", 1800f);
            r.exitEditorWhenDone = Application.isBatchMode;
            return r;
        }

        private static void EnterPlayMode()
        {
            // Play sırasında script değişikliği algılanırsa derlemeyi oyun bitene kadar ertele (domain reload deneyi bozmasın).
            EditorPrefs.SetInt("ScriptCompilationDuringPlay", 1);
            Debug.Log("[PlaytesterBatch] Play moduna giriliyor...");
            EditorApplication.isPlaying = true;
        }
    }
}
#endif
