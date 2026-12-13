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
    /// Unity Editor Karar Destek, Evrensel Oyun Tarayıcı, Grafiksel Zorluk/RL Analizi ve 2D Isı Haritası Penceresi.
    /// Normal Play tuşu her zaman oyuncunun kendi manuel kontrolünü başlatır;
    /// yalnızca bu penceredeki "Hızlandırılmış Otonom RL Testini Başlat" butonu AI simülasyonunu devreye sokar.
    /// </summary>
    [InitializeOnLoad]
    public class PlaytesterEditorWindow : EditorWindow
    {
        private float _simulationTimeScale = 25.0f;
        private bool _showSceneHeatmapOverlay = true;
        private int _heatmapMode = 2;
        private Vector2 _scrollPos;
        private Texture2D _activeHeatmapTex;

        private GameObject _manualPlayerOverride;
        private GameObject _manualGoalOverride;

        private readonly string[] _heatmapModeLabels = new string[]
        {
            "Yalnızca Hareket Yörüngesi",
            "Yalnızca Ölüm / Düşme Darboğazları",
            "Birleşik 2D Isı Haritası (Önerilen)"
        };

        static PlaytesterEditorWindow()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode)
            {
                // Play modundan çıkıldığında her zaman bayrağı sıfırla ki bir sonraki normal Play tuşu oyuncuya ait olsun!
                SessionState.SetBool(PlaytesterAgent.AutoRunSessionKey, false);
                Time.timeScale = 1.0f;

                PlatformerController2D ctrl = KinematicAnalyzer.FindOneInScene<PlatformerController2D>();
                if (ctrl != null) ctrl.isAutonomousMode = false;

                UniversalPlayerAdapter adapter = KinematicAnalyzer.FindOneInScene<UniversalPlayerAdapter>();
                if (adapter != null) adapter.SetExternalPlayerScriptsActive(true);

                UniversalSceneScanner scanner = KinematicAnalyzer.FindOneInScene<UniversalSceneScanner>();
                if (scanner != null) scanner.SetExternalSceneReloadTriggersActive(true);
            }
        }

        [MenuItem("AI Playtester/3. Otonom Playtester ve 2D Heatmap Analiz Penceresi")]
        [MenuItem("Tools/AI Playtester/3. Otonom Playtester ve 2D Heatmap Analiz Penceresi")]
        [MenuItem("Window/AI Playtester Analiz Penceresi")]
        public static void ShowWindow()
        {
            PlaytesterEditorWindow window = GetWindow<PlaytesterEditorWindow>("AI Playtester & Heatmap");
            window.minSize = new Vector2(480f, 680f);
            window.Show();
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
        }

        private void OnInspectorUpdate()
        {
            if (Application.isPlaying)
            {
                TelemetryLogger logger = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
                if (logger != null && logger.eventRecords.Count > 5)
                {
                    _activeHeatmapTex = logger.GenerateHeatmapTexture(_heatmapMode);
                    SceneView.RepaintAll();
                }
                Repaint();
            }
            else
            {
                // Edit modunda sahnede bir platform veya hedef taşındığında kinematik grafiği ve parabolleri canlı güncelle!
                KinematicAnalyzer analyzer = KinematicAnalyzer.FindOneInScene<KinematicAnalyzer>();
                if (analyzer != null && Selection.activeTransform != null && Selection.activeTransform.hasChanged)
                {
                    Selection.activeTransform.hasChanged = false;
                    Physics2D.SyncTransforms();
                    analyzer.AnalyzeCurrentScene();
                    SceneView.RepaintAll();
                    Repaint();
                }
            }
        }

        private void OnGUI()
        {
            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

            GUILayout.Space(6);
            EditorGUILayout.LabelField("Evrensel 2D Platform Otonom Playtester & RL Analiz Aracı", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "• Üstteki normal Unity 'Play' tuşuna bastığınızda oyun 1x hızda TAMAMEN SİZİN KONTROLÜNÜZDE çalışır.\n" +
                "• Yalnızca aşağıdaki 'Hızlandırılmış Otonom RL Testini Başlat' butonuna bastığınızda AI Botu devreye girer.",
                MessageType.Info);

            // =========================================================================================
            // BÖLÜM 1: MEVCUT 2D OYUNA ENTEGRASYON (OTOMATİK SAHNE VE PLAYER TARAYICI)
            // =========================================================================================
            GUILayout.Space(6);
            EditorGUILayout.LabelField("1. Mevcut Oyunu Otomatik Keşfet ve Player'ı Bot'a Dönüştür", EditorStyles.boldLabel);
            EditorGUILayout.BeginVertical("box");

            _manualPlayerOverride = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Player Nesnesi (Opsiyonel)", "Boş bırakırsanız sahnedeki mevcut Player otomatik bulunur."),
                _manualPlayerOverride, typeof(GameObject), true);

            _manualGoalOverride = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Finish / Hedef (Opsiyonel)", "Boş bırakırsanız Finish/Flag/Goal nesnesi otomatik bulunur."),
                _manualGoalOverride, typeof(GameObject), true);

            GUI.backgroundColor = new Color(0.25f, 0.85f, 0.45f);
            if (GUILayout.Button("Mevcut Oyunu Tara, Kuralları Oku ve AI Botu Kur", GUILayout.Height(32)))
            {
                UniversalSceneScanner scanned = PlaytesterSceneBuilder.ScanAndAdaptExistingGame(_manualPlayerOverride, _manualGoalOverride);
                if (scanned != null)
                {
                    _manualPlayerOverride = scanned.discoveredPlayer;
                    _manualGoalOverride = scanned.discoveredFinishGoal;
                }
            }
            GUI.backgroundColor = Color.white;

            UniversalSceneScanner scanner = KinematicAnalyzer.FindOneInScene<UniversalSceneScanner>();
            PlatformerController2D activeController = KinematicAnalyzer.FindOneInScene<PlatformerController2D>();

            if (scanner != null && scanner.discoveredPlayer != null)
            {
                UniversalPlayerAdapter adapter = scanner.discoveredPlayer.GetComponent<UniversalPlayerAdapter>();
                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField($"Keşfedilen Player: {scanner.discoveredPlayer.name}", EditorStyles.miniBoldLabel);
                if (adapter != null)
                {
                    EditorGUILayout.LabelField($"• Okunan Scriptler: {adapter.detectedScriptName}", EditorStyles.miniLabel);
                    EditorGUILayout.LabelField($"• Hız: {adapter.detectedSpeedFieldName} | Zıplama: {adapter.detectedJumpFieldName}", EditorStyles.miniLabel);
                    EditorGUILayout.LabelField($"• Yerçekimi: {adapter.detectedGravityFieldName} | Coyote: {adapter.extractedCoyoteTime:F2}s | JumpCut: {adapter.extractedJumpCutMultiplier:F2}", EditorStyles.miniLabel);
                    adapter.detectedMechanic = (PlayerControlMechanic)EditorGUILayout.EnumPopup("Oyun Hareket Mekaniği", adapter.detectedMechanic);
                }
                EditorGUILayout.LabelField($"• Bitiş/Ölüm Kuralları: {scanner.endConditionAnalysisSummary}", EditorStyles.miniLabel);
                EditorGUILayout.LabelField(
                    $"• Çevre: {scanner.discoveredPlatformsCount} Platform | {scanner.discoveredSpikesAndTrapsCount} Diken/Tuzak | " +
                    $"{scanner.discoveredWallsCount} Duvar | Hedef: {(scanner.discoveredFinishGoal != null ? scanner.discoveredFinishGoal.name : "Yok")}",
                    EditorStyles.miniLabel);
            }

            if (activeController != null)
            {
                EditorGUI.BeginChangeCheck();
                float newSpeed = EditorGUILayout.FloatField("Bot Yatay Hızı (v_max)", activeController.physicsConfig.maxMoveSpeed);
                float newJump = EditorGUILayout.FloatField("Bot Zıplama Hızı (v_0y)", activeController.physicsConfig.jumpVelocity);
                float newGrav = EditorGUILayout.FloatField("Yerçekimi Çarpanı (s_g)", activeController.physicsConfig.gravityScale);
                if (EditorGUI.EndChangeCheck())
                {
                    activeController.physicsConfig.maxMoveSpeed = Mathf.Max(1.0f, newSpeed);
                    activeController.physicsConfig.jumpVelocity = Mathf.Max(2.0f, newJump);
                    activeController.physicsConfig.gravityScale = Mathf.Max(0.1f, newGrav);
                    activeController.ApplyPhysicsParameters();
                    KinematicAnalyzer ka = KinematicAnalyzer.FindOneInScene<KinematicAnalyzer>();
                    if (ka != null)
                    {
                        ka.physicsConfig = activeController.physicsConfig;
                        ka.AnalyzeCurrentScene();
                    }
                    SceneView.RepaintAll();
                }
            }

            EditorGUILayout.EndVertical();

            // =========================================================================================
            // BÖLÜM 2: KINEMATİK DOĞRULAMA VE GRAFİKSEL GEÇİLEBİLİRLİK ANALİZİ
            // =========================================================================================
            GUILayout.Space(6);
            EditorGUILayout.LabelField("2. Kinematik Doğrulama ve Geçilebilirlik Grafiği", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Kinematik Analiz & JSON Üret", GUILayout.Height(25)))
            {
                PlaytesterSceneBuilder.RunKinematicAnalysisAndExportJson();
            }
            if (GUILayout.Button("İmkânsız Platformları Otomatik Onar (Auto-Fix)", GUILayout.Height(25)))
            {
                PlaytesterSceneBuilder.AutoFixDetectedImpossiblePlatforms();
            }
            EditorGUILayout.EndHorizontal();

            KinematicAnalyzer analyzer = KinematicAnalyzer.FindOneInScene<KinematicAnalyzer>();
            if (analyzer != null)
            {
                EditorGUILayout.BeginVertical("box");
                EditorGUILayout.LabelField(
                    $"Maks. Zıplama Yüksekliği (h_max): {analyzer.physicsConfig.MaxJumpHeight:F2}m | " +
                    $"Saf Menzil: {analyzer.physicsConfig.MaxFlatHorizontalReach:F2}m | " +
                    $"Efektif (Coyote) Menzil: {analyzer.physicsConfig.MaxFlatEffectiveReach:F2}m",
                    EditorStyles.miniBoldLabel);

                if (analyzer.transitionResults != null && analyzer.transitionResults.Count > 0)
                {
                    DrawPlatformTransitionsGraph(analyzer);
                }

                foreach (var gap in analyzer.impossibleGaps)
                {
                    EditorGUILayout.HelpBox($"[İMKÂNSIZ GEÇİŞ - {gap.diagnosisCode}]\n{gap.suggestedFixMessage}", MessageType.Error);
                }

                foreach (var risk in analyzer.highRiskGaps)
                {
                    EditorGUILayout.HelpBox($"{risk.suggestedFixMessage}", MessageType.Warning);
                }

                if (analyzer.impossibleGaps.Count == 0 && analyzer.highRiskGaps.Count == 0 && analyzer.transitionResults.Count > 0)
                {
                    EditorGUILayout.HelpBox("Tüm platform geçişleri karakterin güvenli kinematik zıplama zarfı içerisindedir.", MessageType.Info);
                }

                EditorGUILayout.EndVertical();
            }

            // =========================================================================================
            // BÖLÜM 3: HIZLANDIRILMIŞ RL SİMÜLASYON KONTROLÜ
            // =========================================================================================
            GUILayout.Space(8);
            EditorGUILayout.LabelField("3. Hızlandırılmış RL (Q-Learning) Simülasyon Kontrolü", EditorStyles.boldLabel);
            _simulationTimeScale = EditorGUILayout.Slider("Simülasyon Hızı (TimeScale)", _simulationTimeScale, 1.0f, 50.0f);

            bool isAIActiveNow = Application.isPlaying && activeController != null && activeController.isAutonomousMode;
            if (isAIActiveNow)
            {
                Time.timeScale = _simulationTimeScale;
            }

            EditorGUILayout.BeginHorizontal();
            GUI.backgroundColor = isAIActiveNow ? new Color(0.95f, 0.35f, 0.35f) : new Color(0.25f, 0.7f, 1.0f);
            string mainBtnText = !Application.isPlaying
                ? "Hızlandırılmış Otonom RL Testini Başlat"
                : (isAIActiveNow ? "Simülasyonu Durdur" : "Otonom AI Botunu Devreye Sok");

            if (GUILayout.Button(mainBtnText, GUILayout.Height(30)))
            {
                if (!Application.isPlaying)
                {
                    // Sahnede yapılan son değişiklikleri (Player'ın yeni yeri, yeni/taşınan platformlar, değişen fizik değerleri)
                    // otomatik olarak yeniden tara ve eski RL/Telemetri hafızasını sıfırlayarak sıfırdan öğrenmeyi başlat!
                    PlaytesterSceneBuilder.ScanAndAdaptExistingGame(_manualPlayerOverride, _manualGoalOverride);
                    TelemetryLogger tl = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
                    if (tl != null) tl.ClearAllTelemetry();
                    PlaytesterAgent ag = KinematicAnalyzer.FindOneInScene<PlaytesterAgent>();
                    if (ag != null)
                    {
                        ag.CaptureInitialSpawnPosition(ag.transform.position);
                        ag.ResetRLMemory();
                    }
                    _activeHeatmapTex = null;

                    SessionState.SetBool(PlaytesterAgent.AutoRunSessionKey, true);
                    EditorApplication.isPlaying = true;
                }
                else if (isAIActiveNow)
                {
                    SessionState.SetBool(PlaytesterAgent.AutoRunSessionKey, false);
                    Time.timeScale = 1.0f;
                    EditorApplication.isPlaying = false;
                }
                else
                {
                    // Play modunda manuel oynarken AI'ya geçiş: O anki konumdan sıfırdan öğren!
                    SessionState.SetBool(PlaytesterAgent.AutoRunSessionKey, true);
                    TelemetryLogger tl = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
                    if (tl != null) tl.ClearAllTelemetry();
                    PlaytesterAgent ag = KinematicAnalyzer.FindOneInScene<PlaytesterAgent>();
                    if (ag != null)
                    {
                        ag.CaptureInitialSpawnPosition(ag.transform.position);
                        ag.ResetRLMemory();
                        ag.SetAutonomousSimulationMode(true);
                    }
                    _activeHeatmapTex = null;
                    Time.timeScale = _simulationTimeScale;
                }
            }
            GUI.backgroundColor = Color.white;

            if (GUILayout.Button("Telemetri & RL Sıfırla", GUILayout.Width(140), GUILayout.Height(30)))
            {
                TelemetryLogger tl = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
                if (tl != null) tl.ClearAllTelemetry();
                PlaytesterAgent ag = KinematicAnalyzer.FindOneInScene<PlaytesterAgent>();
                if (ag != null) ag.ResetRLMemory();
                _activeHeatmapTex = null;
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();

            // =========================================================================================
            // BÖLÜM 4: SCENE VIEW 2D ISI HARİTASI (HEATMAP) VE RL ÖĞRENME GRAFİĞİ
            // =========================================================================================
            GUILayout.Space(8);
            EditorGUILayout.LabelField("4. Sahne-İçi 2D Isı Haritası ve RL Öğrenme Eğrisi Grafiği", EditorStyles.boldLabel);
            _showSceneHeatmapOverlay = EditorGUILayout.Toggle("SceneView 2D Heatmap Göster", _showSceneHeatmapOverlay);
            _heatmapMode = EditorGUILayout.Popup("Isı Haritası Katmanı", _heatmapMode, _heatmapModeLabels);

            TelemetryLogger logger = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
            PlaytesterAgent agent = KinematicAnalyzer.FindOneInScene<PlaytesterAgent>();

            if (logger != null)
            {
                EditorGUILayout.BeginVertical("box");
                EditorGUILayout.LabelField(
                    $"Epizot: {logger.totalEpisodesRecorded} | Başarı Oranı: %{(logger.CompletionRate * 100f):F1} ({logger.successfulEpisodes} Zafer) | " +
                    $"Diken Ölümü: {logger.spikeDeathsCount} | Boşluk (Abyss): {logger.abyssFallsCount}",
                    EditorStyles.miniBoldLabel);

                if (agent != null)
                {
                    EditorGUILayout.LabelField(
                        $"RL Q-Tablosu Durum Sayısı: {agent.learnedQStatesCount} | Keşif Oranı (ε): {agent.currentEpsilon:F3} | Son Epizot Ödülü: {agent.lastEpisodeReward:F2}",
                        EditorStyles.miniLabel);
                }

                if (logger.episodeRewardsHistory != null && logger.episodeRewardsHistory.Count > 0)
                {
                    DrawRLEpisodeRewardGraph(logger);
                }

                if (GUILayout.Button("Isı Haritası Dokusunu Güncelle ve Telemetri JSON Kaydet", GUILayout.Height(24)))
                {
                    _activeHeatmapTex = logger.GenerateHeatmapTexture(_heatmapMode);
                    string outPath = Path.Combine(Application.dataPath, "../playtest_telemetry_report.json");
                    logger.ExportTelemetryReportJson(outPath);
                    SceneView.RepaintAll();
                }
                EditorGUILayout.EndVertical();
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawPlatformTransitionsGraph(KinematicAnalyzer analyzer)
        {
            GUILayout.Space(4);
            EditorGUILayout.LabelField("Grafik 1: Platform Geçişleri Mesafe / Menzil Zorluk Analizi", EditorStyles.miniBoldLabel);

            foreach (var tr in analyzer.transitionResults)
            {
                Rect rowRect = GUILayoutUtility.GetRect(100, 22, GUILayout.ExpandWidth(true));
                EditorGUI.DrawRect(rowRect, new Color(0.16f, 0.16f, 0.16f, 1f));

                float maxRef = Mathf.Max(0.1f, tr.maxAllowedHorizontalReach);
                float ratio = tr.diagnosisCode == "UNREACHABLE_VERTICAL_HEIGHT" || tr.diagnosisCode == "UNREACHABLE_GOAL_HEIGHT"
                    ? Mathf.Clamp01(tr.verticalDelta / Mathf.Max(0.1f, tr.maxJumpApexHeight))
                    : Mathf.Clamp01(tr.horizontalGap / (maxRef * 1.15f));

                Color barColor;
                if (!tr.isKinematicallyReachable || tr.isBlockedByObstacle)
                    barColor = new Color(0.9f, 0.2f, 0.2f, 0.85f);
                else if (tr.isPixelTightCoyoteJump)
                    barColor = new Color(0.95f, 0.6f, 0.1f, 0.85f);
                else
                    barColor = new Color(0.2f, 0.75f, 0.35f, 0.85f);

                Rect fillRect = new Rect(rowRect.x + 2, rowRect.y + 2, (rowRect.width - 4) * ratio, rowRect.height - 4);
                EditorGUI.DrawRect(fillRect, barColor);

                if (tr.maxBallisticHorizontalReach > 0.1f && maxRef > 0.1f)
                {
                    float balRatio = Mathf.Clamp01(tr.maxBallisticHorizontalReach / (maxRef * 1.15f));
                    float lineX = rowRect.x + 2 + (rowRect.width - 4) * balRatio;
                    EditorGUI.DrawRect(new Rect(lineX, rowRect.y + 1, 2f, rowRect.height - 2), Color.yellow);
                }

                string label = $"{tr.fromPlatformId} → {tr.toPlatformId} | Açıklık: {tr.horizontalGap:F2}m (Saf: {tr.maxBallisticHorizontalReach:F2}m / Maks: {tr.maxAllowedHorizontalReach:F2}m)";
                GUI.Label(new Rect(rowRect.x + 6, rowRect.y + 2, rowRect.width - 12, rowRect.height - 4), label, EditorStyles.whiteMiniLabel);
                GUILayout.Space(2);
            }
        }

        private void DrawRLEpisodeRewardGraph(TelemetryLogger logger)
        {
            GUILayout.Space(4);
            EditorGUILayout.LabelField("Grafik 2: RL Botu Epizot Ödül & Öğrenme Eğrisi (Yeşil = Hedefe Ulaştı, Kırmızı = Ölüm)", EditorStyles.miniBoldLabel);

            Rect graphRect = GUILayoutUtility.GetRect(100, 95, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(graphRect, new Color(0.12f, 0.13f, 0.15f, 1f));

            int count = logger.episodeRewardsHistory.Count;
            int maxBars = Mathf.Min(count, 40);
            int startIdx = Mathf.Max(0, count - maxBars);

            float minR = -2.0f;
            float maxR = 6.0f;
            for (int i = startIdx; i < count; i++)
            {
                float r = logger.episodeRewardsHistory[i];
                if (r < minR) minR = r;
                if (r > maxR) maxR = r;
            }

            float zeroNormalized = Mathf.InverseLerp(minR, maxR, 0f);
            float zeroY = graphRect.yMax - (zeroNormalized * (graphRect.height - 10f)) - 5f;
            EditorGUI.DrawRect(new Rect(graphRect.x, zeroY, graphRect.width, 1f), new Color(1f, 1f, 1f, 0.25f));

            float barWidth = (graphRect.width - 8f) / Mathf.Max(1, maxBars);
            for (int i = 0; i < maxBars; i++)
            {
                int idx = startIdx + i;
                float r = logger.episodeRewardsHistory[idx];
                bool won = idx < logger.episodeOutcomeHistory.Count && logger.episodeOutcomeHistory[idx] == 1;

                float norm = Mathf.InverseLerp(minR, maxR, r);
                float yPt = graphRect.yMax - (norm * (graphRect.height - 10f)) - 5f;

                float topY = Mathf.Min(zeroY, yPt);
                float height = Mathf.Max(3f, Mathf.Abs(zeroY - yPt));
                Rect bar = new Rect(graphRect.x + 4f + i * barWidth, topY, Mathf.Max(2f, barWidth - 2f), height);

                Color c = won ? new Color(0.2f, 0.9f, 0.35f, 0.9f) : new Color(0.95f, 0.25f, 0.25f, 0.85f);
                EditorGUI.DrawRect(bar, c);
            }
        }

        private void EnsureTelemetryAndAgentAttached()
        {
            PlatformerController2D controller = KinematicAnalyzer.FindOneInScene<PlatformerController2D>();
            if (controller == null)
            {
                PlaytesterSceneBuilder.ScanAndAdaptExistingGame(_manualPlayerOverride, _manualGoalOverride);
                controller = KinematicAnalyzer.FindOneInScene<PlatformerController2D>();
            }

            if (controller != null && controller.GetComponent<PlaytesterAgent>() == null)
            {
                controller.gameObject.AddComponent<PlaytesterAgent>();
            }

            TelemetryLogger logger = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
            if (logger == null)
            {
                GameObject manager = GameObject.Find("PlaytesterAI_Manager");
                if (manager == null) manager = new GameObject("PlaytesterAI_Manager");
                manager.AddComponent<TelemetryLogger>();
            }
        }

        private void OnSceneGUI(SceneView sceneView)
        {
            if (!_showSceneHeatmapOverlay) return;

            TelemetryLogger logger = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
            if (logger != null && _activeHeatmapTex != null)
            {
                Handles.BeginGUI();
                Vector3 topLeftWorld = new Vector3(logger.sceneMinBounds.x, logger.sceneMaxBounds.y, 0f);
                Vector3 bottomRightWorld = new Vector3(logger.sceneMaxBounds.x, logger.sceneMinBounds.y, 0f);

                Vector2 guiTopLeft = HandleUtility.WorldToGUIPoint(topLeftWorld);
                Vector2 guiBottomRight = HandleUtility.WorldToGUIPoint(bottomRightWorld);

                Rect drawRect = new Rect(
                    guiTopLeft.x,
                    guiTopLeft.y,
                    guiBottomRight.x - guiTopLeft.x,
                    guiBottomRight.y - guiTopLeft.y
                );

                GUI.DrawTexture(drawRect, _activeHeatmapTex, ScaleMode.StretchToFill, true);
                Handles.EndGUI();
            }

            KinematicAnalyzer analyzer = KinematicAnalyzer.FindOneInScene<KinematicAnalyzer>();
            if (analyzer != null)
            {
                if (analyzer.impossibleGaps != null)
                {
                    foreach (var gap in analyzer.impossibleGaps)
                    {
                        Handles.color = Color.red;
                        Handles.DrawDottedLine(gap.jumpTakeoffPoint, gap.targetLandingPoint, 4.0f);
                        Vector3 midPt = (gap.jumpTakeoffPoint + gap.targetLandingPoint) * 0.5f + Vector2.up * 0.9f;
                        Handles.Label(midPt, $"[İMKÂNSIZ GEÇİŞ: {gap.horizontalGap:F2}m > Maks {gap.maxAllowedHorizontalReach:F2}m]");
                    }
                }

                if (analyzer.highRiskGaps != null)
                {
                    foreach (var risk in analyzer.highRiskGaps)
                    {
                        Handles.color = new Color(1f, 0.65f, 0.1f);
                        Handles.DrawDottedLine(risk.jumpTakeoffPoint, risk.targetLandingPoint, 3.0f);
                        Vector3 midPt = (risk.jumpTakeoffPoint + risk.targetLandingPoint) * 0.5f + Vector2.up * 0.9f;
                        Handles.Label(midPt, $"[SINIRDA COYOTE GEÇİŞİ: {risk.horizontalGap:F2}m (Saf Menzil: {risk.maxBallisticHorizontalReach:F2}m)]");
                    }
                }
            }
        }
    }
}
#endif
