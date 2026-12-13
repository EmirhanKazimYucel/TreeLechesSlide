#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;
using PlaytesterAI.Core;
using PlaytesterAI.Analytics;
using PlaytesterAI.Environment;
using PlaytesterAI.AI;

namespace PlaytesterAI.EditorTools
{
    /// <summary>
    /// Unity Editör üst menüsüne "AI Playtester", "Tools/AI Playtester" ve "Window/AI Playtester" menülerini ekleyen araç.
    /// Hem herhangi bir mevcut 2D platform oyununu otomatik tarayıp Player'ı bota dönüştürebilir,
    /// hem de sıfırdan örnek test sahnesi kurabilir.
    /// </summary>
    public static class PlaytesterSceneBuilder
    {
        private static Sprite _cachedUnitSquareSprite;

        private static Sprite GetOrCreateUnitSquareSprite()
        {
            if (_cachedUnitSquareSprite != null)
                return _cachedUnitSquareSprite;

            Texture2D tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            Color[] cols = new Color[16];
            for (int i = 0; i < 16; i++) cols[i] = Color.white;
            tex.SetPixels(cols);
            tex.Apply();

            _cachedUnitSquareSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
            return _cachedUnitSquareSprite;
        }

        private static void AttachColoredVisual(GameObject parent, Vector2 size, Color color, int sortingOrder = 0)
        {
            GameObject vis = new GameObject("VisualSprite");
            vis.transform.SetParent(parent.transform, false);
            vis.transform.localPosition = Vector3.zero;
            vis.transform.localScale = new Vector3(size.x, size.y, 1f);

            SpriteRenderer sr = vis.AddComponent<SpriteRenderer>();
            sr.sprite = GetOrCreateUnitSquareSprite();
            sr.color = color;
            sr.sortingOrder = sortingOrder;
        }

        /// <summary>
        /// Açık olan herhangi bir 2D oyun sahnesini tarar, mevcut Player'ı bulup hareket parametrelerini okur,
        /// sahnedeki platformları, duvarları, dikenleri ve Finish noktasını keşfederek otonom test sistemini kurar.
        /// </summary>
        [MenuItem("AI Playtester/0. Mevcut Oyunu Otomatik Tara ve Player'ı Bot'a Dönüştür (Auto-Scan)")]
        [MenuItem("Tools/AI Playtester/0. Mevcut Oyunu Otomatik Tara ve Player'ı Bot'a Dönüştür (Auto-Scan)")]
        public static void MenuScanAndAdaptExistingGame()
        {
            ScanAndAdaptExistingGame(null, null);
        }

        public static UniversalSceneScanner ScanAndAdaptExistingGame(GameObject manualPlayerOverride, GameObject manualGoalOverride)
        {
            Physics2D.SyncTransforms();

            UniversalSceneScanner scanner = KinematicAnalyzer.FindOneInScene<UniversalSceneScanner>();
            if (scanner == null)
            {
                GameObject managerObj = GameObject.Find("PlaytesterAI_Manager");
                if (managerObj == null)
                    managerObj = new GameObject("PlaytesterAI_Manager");

                scanner = managerObj.GetComponent<UniversalSceneScanner>();
                if (scanner == null)
                    scanner = managerObj.AddComponent<UniversalSceneScanner>();
            }

            scanner.ScanAndAdaptExistingGameScene(manualPlayerOverride, manualGoalOverride);

            if (scanner.discoveredPlayer != null)
            {
                Selection.activeGameObject = scanner.discoveredPlayer;
            }
            SceneView.RepaintAll();
            return scanner;
        }

        [MenuItem("AI Playtester/1. Örnek 2D Test Sahnesini Otomatik Kur (Aşama 3)")]
        [MenuItem("Tools/AI Playtester/1. Örnek 2D Test Sahnesini Otomatik Kur (Aşama 3)")]
        public static void BuildStage3DemoScene()
        {
            GameObject existingRoot = GameObject.Find("PlaytesterDemoLevel_Root");
            if (existingRoot != null)
            {
                Object.DestroyImmediate(existingRoot);
            }

            GameObject root = new GameObject("PlaytesterDemoLevel_Root");

            KinematicAnalyzer analyzer = root.AddComponent<KinematicAnalyzer>();
            TelemetryLogger telemetry = root.AddComponent<TelemetryLogger>();

            CreatePlatform(root.transform, "Plat_01_Start", 0, new Vector2(0f, 0f), new Vector2(4.0f, 0.6f), isStart: true);
            CreatePlatform(root.transform, "Plat_02", 1, new Vector2(6.2f, 0.8f), new Vector2(3.6f, 0.6f));
            CreatePlatform(root.transform, "Plat_03_Spike", 2, new Vector2(12.5f, 1.8f), new Vector2(4.2f, 0.6f), addSpike: true);
            CreatePlatform(root.transform, "Plat_04", 3, new Vector2(19.0f, 1.2f), new Vector2(3.5f, 0.6f));
            CreatePlatform(root.transform, "Plat_05", 4, new Vector2(25.2f, 2.5f), new Vector2(3.4f, 0.6f));

            // TASARIM HATASI #1: Yatay açıklık 6.85m (Kinematik zarf dışı)
            CreatePlatform(root.transform, "Plat_06_IMPOSSIBLE_GAP", 5, new Vector2(35.35f, 4.9f), new Vector2(3.2f, 0.6f), isImpossible: true);

            // Geçilebilir ara platform
            CreatePlatform(root.transform, "Plat_07", 6, new Vector2(41.5f, 4.2f), new Vector2(3.5f, 0.6f));

            // TASARIM HATASI #2: Dikey yükseklik farkı +4.10m > h_max (3.37m)
            CreatePlatform(root.transform, "Plat_08_IMPOSSIBLE_HEIGHT", 7, new Vector2(46.8f, 8.3f), new Vector2(4.0f, 0.6f), isGoal: true, isImpossible: true);

            GameObject abyssObj = new GameObject("Abyss_KillZone");
            abyssObj.transform.SetParent(root.transform);
            abyssObj.transform.position = new Vector3(24f, -5.5f, 0f);
            BoxCollider2D abyssCol = abyssObj.AddComponent<BoxCollider2D>();
            abyssCol.size = new Vector2(70f, 1.5f);
            abyssCol.isTrigger = true;
            HazardZone abyssHz = abyssObj.AddComponent<HazardZone>();
            abyssHz.zoneType = HazardType.AbyssKillZone;
            abyssHz.hazardId = "Abyss_Bottom";

            GameObject agentObj = new GameObject("Playtester_Character2D");
            agentObj.transform.SetParent(root.transform);
            agentObj.transform.position = new Vector3(-0.6f, 0.95f, 0f);

            Rigidbody2D rb = agentObj.AddComponent<Rigidbody2D>();
            BoxCollider2D charCol = agentObj.AddComponent<BoxCollider2D>();
            charCol.size = new Vector2(0.8f, 1.2f);
            AttachColoredVisual(agentObj, new Vector2(0.8f, 1.2f), new Color(1.0f, 0.75f, 0.1f, 1.0f), sortingOrder: 10);

            PlatformerController2D controller = agentObj.AddComponent<PlatformerController2D>();
            controller.isAutonomousMode = true;
            controller.ApplyPhysicsParameters();
            PlaytesterAgent agent = agentObj.AddComponent<PlaytesterAgent>();
            agent.CaptureInitialSpawnPosition(agentObj.transform.position);

            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                mainCam.orthographic = true;
                mainCam.orthographicSize = 14.5f;
                mainCam.transform.position = new Vector3(23.0f, 3.0f, -10.0f);
                mainCam.transform.rotation = Quaternion.identity;
                mainCam.backgroundColor = new Color(0.12f, 0.14f, 0.18f, 1.0f);
            }

            Physics2D.SyncTransforms();
            analyzer.AnalyzeCurrentScene();

            Selection.activeGameObject = root;
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.in2DMode = true;
                SceneView.lastActiveSceneView.LookAt(new Vector3(23.0f, 3.0f, 0f));
                SceneView.lastActiveSceneView.size = 18.0f;
            }
            SceneView.RepaintAll();

            Debug.Log("[PlaytesterSceneBuilder] Örnek 2D Test Sahnesi başarıyla kuruldu!");
        }

        /// <summary>
        /// Kinematik Analizcinin tespit ettiği imkânsız platformları önerilen delta kadar otomatik kaydırarak
        /// bölümü tamamen geçilebilir hale getirir.
        /// </summary>
        [MenuItem("AI Playtester/4. Tespit Edilen Tasarım Hatalarını Otomatik Onar (Auto-Fix)")]
        [MenuItem("Tools/AI Playtester/4. Tespit Edilen Tasarım Hatalarını Otomatik Onar (Auto-Fix)")]
        public static void AutoFixDetectedImpossiblePlatforms()
        {
            KinematicAnalyzer analyzer = KinematicAnalyzer.FindOneInScene<KinematicAnalyzer>();
            if (analyzer == null) return;

            PlatformNode[] allPlatforms = KinematicAnalyzer.FindAllInScene<PlatformNode>();
            System.Array.Sort(allPlatforms, (a, b) => a.sequenceIndex.CompareTo(b.sequenceIndex));

            for (int iter = 0; iter < 3; iter++)
            {
                Physics2D.SyncTransforms();
                analyzer.AnalyzeCurrentScene();
                if (analyzer.impossibleGaps.Count == 0) break;

                foreach (var gap in analyzer.impossibleGaps)
                {
                    int targetIdx = -1;
                    for (int i = 0; i < allPlatforms.Length; i++)
                    {
                        if (allPlatforms[i].platformId == gap.toPlatformId)
                        {
                            targetIdx = i;
                            break;
                        }
                    }

                    if (targetIdx >= 0)
                    {
                        Vector3 shift = new Vector3(gap.suggestedPositionDelta.x - 0.35f, gap.suggestedPositionDelta.y, 0f);
                        for (int k = targetIdx; k < allPlatforms.Length; k++)
                        {
                            allPlatforms[k].transform.position += shift;
                            SpriteRenderer sr = allPlatforms[k].GetComponentInChildren<SpriteRenderer>();
                            if (sr != null && !allPlatforms[k].isStartPlatform)
                            {
                                sr.color = new Color(0.2f, 0.65f, 0.35f);
                            }
                        }
                        break;
                    }
                }
            }

            Physics2D.SyncTransforms();
            analyzer.AnalyzeCurrentScene();

            PlaytesterAgent agent = KinematicAnalyzer.FindOneInScene<PlaytesterAgent>();
            if (agent != null)
            {
                agent.CacheOrderedPlatforms();
                if (Application.isPlaying)
                    agent.BeginNewEpisode();
            }

            SceneView.RepaintAll();
            Debug.Log("[AI Playtester] Tasarım hataları Kinematik Analizci önerilerine göre otomatik onarıldı!");
        }

        [MenuItem("AI Playtester/2. Kinematik Analizi Çalıştır ve JSON Rapor Üret")]
        [MenuItem("Tools/AI Playtester/2. Kinematik Analizi Çalıştır ve JSON Rapor Üret")]
        public static void RunKinematicAnalysisAndExportJson()
        {
            KinematicAnalyzer analyzer = KinematicAnalyzer.FindOneInScene<KinematicAnalyzer>();
            if (analyzer == null)
            {
                Debug.LogWarning("Sahnede KinematicAnalyzer bulunamadı! Önce mevcut oyunu tarayın veya örnek sahneyi kurun.");
                return;
            }

            Physics2D.SyncTransforms();
            analyzer.AnalyzeCurrentScene();
            string json = JsonUtility.ToJson(new SerializableAnalysisWrapper
            {
                sceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                maxJumpHeightMeters = analyzer.physicsConfig.MaxJumpHeight,
                maxFlatHorizontalReachMeters = analyzer.physicsConfig.MaxFlatHorizontalReach,
                isGoalReachableFromStart = analyzer.isGoalReachableFromStart,
                totalTransitionsChecked = analyzer.transitionResults.Count,
                impossibleGapsCount = analyzer.impossibleGaps.Count,
                transitions = analyzer.transitionResults.ToArray()
            }, true);

            string outPath = Path.Combine(Application.dataPath, "../stage3_kinematic_report.json");
            File.WriteAllText(outPath, json);
            Debug.Log($"[AI Playtester] Kinematik Analiz JSON raporu kaydedildi: {Path.GetFullPath(outPath)}");
            SceneView.RepaintAll();
        }

        [System.Serializable]
        private class SerializableAnalysisWrapper
        {
            public string sceneName;
            public float maxJumpHeightMeters;
            public float maxFlatHorizontalReachMeters;
            public bool isGoalReachableFromStart;
            public int totalTransitionsChecked;
            public int impossibleGapsCount;
            public PlatformTransitionResult[] transitions;
        }

        private static PlatformNode CreatePlatform(Transform parent, string name, int index, Vector2 pos, Vector2 size,
            bool isStart = false, bool isGoal = false, bool addSpike = false, bool isImpossible = false)
        {
            GameObject obj = new GameObject(name);
            obj.transform.SetParent(parent);
            obj.transform.position = new Vector3(pos.x, pos.y, 0f);

            BoxCollider2D col = obj.AddComponent<BoxCollider2D>();
            col.size = size;

            Color platColor = isStart
                ? new Color(0.15f, 0.55f, 0.95f)
                : (isImpossible ? new Color(0.85f, 0.22f, 0.22f) : new Color(0.32f, 0.38f, 0.44f));
            AttachColoredVisual(obj, size, platColor, sortingOrder: 1);

            PlatformNode node = obj.AddComponent<PlatformNode>();
            node.platformId = name;
            node.sequenceIndex = index;
            node.isStartPlatform = isStart;
            node.isGoalPlatform = isGoal;

            if (addSpike)
            {
                GameObject spike = new GameObject($"{name}_SpikeTrap");
                spike.transform.SetParent(obj.transform);
                spike.transform.localPosition = new Vector3(0f, (size.y * 0.5f) + 0.2f, 0f);
                BoxCollider2D sCol = spike.AddComponent<BoxCollider2D>();
                sCol.size = new Vector2(0.8f, 0.4f);
                sCol.isTrigger = true;
                AttachColoredVisual(spike, new Vector2(0.8f, 0.4f), new Color(1.0f, 0.1f, 0.1f), sortingOrder: 3);

                HazardZone hz = spike.AddComponent<HazardZone>();
                hz.zoneType = HazardType.SpikeTrap;
                hz.hazardId = spike.name;
            }

            if (isGoal)
            {
                GameObject goal = new GameObject("GoalFlag_Trigger");
                goal.transform.SetParent(obj.transform);
                goal.transform.localPosition = new Vector3(0f, (size.y * 0.5f) + 0.8f, 0f);
                BoxCollider2D gCol = goal.AddComponent<BoxCollider2D>();
                gCol.size = new Vector2(1.0f, 1.6f);
                gCol.isTrigger = true;
                AttachColoredVisual(goal, new Vector2(0.6f, 1.5f), new Color(0.15f, 0.9f, 0.35f), sortingOrder: 3);

                HazardZone hz = goal.AddComponent<HazardZone>();
                hz.zoneType = HazardType.GoalFlag;
                hz.hazardId = "GoalFlag";
            }

            return node;
        }
    }
}
#endif
