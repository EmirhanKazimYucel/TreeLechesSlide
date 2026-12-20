using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Policies;
using PlaytesterAI.Core;
using PlaytesterAI.Analytics;
using PlaytesterAI.AI;

namespace PlaytesterAI.Environment
{
    /// <summary>
    /// Herhangi bir 2D Platform oyun sahnesini (Tilemap, Sprite/Collider ve C# script kaynak kodları dahil) otomatik tarayan,
    /// mevcut Player nesnesini, hareket mekaniğini (Standart vs Sadece Zıplama / Duvardan Sekme),
    /// oyunun nasıl bittiğini (Finish nesneleri, Obstacle/GameOver scriptleri, CompareTag kuralları, Win/GameOver UI panelleri),
    /// Platformları, Duvarları ve Diken/Tuzakları keşfeden Evrensel Sahne Tarayıcı.
    /// </summary>
    public class UniversalSceneScanner : MonoBehaviour
    {
        [Header("Otomatik Keşfedilen (veya Elle Atanabilen) Temel Nesneler")]
        public GameObject discoveredPlayer;
        public GameObject discoveredFinishGoal;

        [Header("Kod Analiziyle Keşfedilen Bitiş / Ölüm Kuralları")]
        public List<string> discoveredWinTags = new List<string>();
        public List<string> discoveredHazardTags = new List<string>();
        public List<string> discoveredHazardScriptTypes = new List<string>();
        public List<string> discoveredWinScriptTypes = new List<string>();
        public List<GameObject> discoveredWinUIPanels = new List<GameObject>();
        public List<GameObject> discoveredGameOverUIPanels = new List<GameObject>();
        public List<MonoBehaviour> discoveredSceneReloadTriggers = new List<MonoBehaviour>();
        public string endConditionAnalysisSummary = "Henüz taranmadı";

        [Header("Tarama İstatistikleri (Salt Okunur)")]
        public int discoveredPlatformsCount = 0;
        public int discoveredSpikesAndTrapsCount = 0;
        public int discoveredWallsCount = 0;
        public Vector2 levelBoundsMin;
        public Vector2 levelBoundsMax;

        private readonly List<GameObject> _generatedVirtualNodes = new List<GameObject>();

        // Anahtar kelimeler artık alt-dizgi olarak değil, nesne adının KELİME PARÇALARI (token) ile eşleştirilir:
        // "SpikeTrap_02" → {spike, trap, 02}; "Start" artık "star" ile, "Bottom" artık "bot" ile eşleşmez.
        private static readonly string[] PlayerNames = { "player", "hero", "character", "karakter", "oyuncu", "runner", "bot", "avatar" };
        private static readonly string[] GoalNames = { "finish", "goal", "flag", "end", "win", "bitis", "bayrak", "exit", "portal", "hedef", "trophy", "cikis", "levelend" };
        private static readonly string[] HazardNames = { "spike", "trap", "thorn", "saw", "blade", "lava", "fire", "acid", "enemy", "monster", "hazard", "damage", "obstacle", "diken", "tuzak", "engel", "kill", "dead", "death", "abyss", "pit", "dusman", "ates", "lav" };
        private static readonly string[] WallNames = { "wall", "duvar", "ceiling", "tavan", "pillar", "column", "border" };
        private static readonly string[] PlatformNames = { "ground", "platform", "plat", "floor", "zemin", "tile", "block", "terrain" };

        private static readonly string[] WinUINames = { "win", "victory", "complete", "success", "kazan", "tebrik", "bitis", "nextlevel", "levelcleared" };
        private static readonly string[] LoseUINames = { "gameover", "lose", "dead", "death", "fail", "retry", "kaybet", "oyunbitti", "oldun", "tryagain" };

        /// <summary>
        /// Bir adı küçük harfli kelime parçalarına ayırır: CamelCase, '_', '-', boşluk, rakam ve parantez sınırları.
        /// Ardışık parçaların birleşimi de eklenir ("Game Over" → gameover, "Kill Zone" → killzone).
        /// </summary>
        public static List<string> Tokenize(string name)
        {
            List<string> tokens = new List<string>();
            if (string.IsNullOrEmpty(name)) return tokens;
            System.Text.StringBuilder cur = new System.Text.StringBuilder();
            char prev = '\0';
            foreach (char ch in name)
            {
                bool boundary = !char.IsLetter(ch) || (char.IsUpper(ch) && char.IsLetter(prev) && char.IsLower(prev));
                if (boundary && cur.Length > 0) { tokens.Add(cur.ToString().ToLowerInvariant()); cur.Clear(); }
                if (char.IsLetter(ch)) cur.Append(ch);
                prev = ch;
            }
            if (cur.Length > 0) tokens.Add(cur.ToString().ToLowerInvariant());
            int baseCount = tokens.Count;
            for (int i = 0; i + 1 < baseCount; i++) tokens.Add(tokens[i] + tokens[i + 1]);
            return tokens;
        }

        /// <summary>Kelime parçalarından biri anahtar kelimeye (veya çoğul hâline) eşitse true.</summary>
        public static bool TokensMatch(List<string> tokens, string[] keywords)
        {
            foreach (string t in tokens)
            {
                foreach (string kw in keywords)
                {
                    if (t == kw || t == kw + "s" || t == kw + "es" || t == kw + "ler" || t == kw + "lar") return true;
                }
            }
            return false;
        }

        public static bool NameMatches(string name, string[] keywords) => TokensMatch(Tokenize(name), keywords);

        public void ScanAndAdaptExistingGameScene(GameObject manualPlayerOverride = null, GameObject manualGoalOverride = null)
        {
            ClearPreviouslyGeneratedVirtualNodes();

            // 0. Sahnedeki tüm C# scriptlerini ve UI panellerini tarayarak oyunun nasıl bittiğini (Win / Death / LoadScene) analiz et
            AnalyzeGameEndConditionsFromScriptsAndUI();

            // 1. Mevcut Player nesnesini bul
            if (manualPlayerOverride != null)
                discoveredPlayer = manualPlayerOverride;
            else
                discoveredPlayer = FindExistingPlayerInScene();

            if (discoveredPlayer == null)
            {
                Debug.LogError("[UniversalSceneScanner] Sahnede bir Player nesnesi bulunamadı! Lütfen Player nesnesinde Rigidbody2D ve Collider2D olduğundan emin olun.");
                return;
            }

            // 2. Mevcut Player'ı UniversalPlayerAdapter + PlatformerController2D + PlaytesterAgent ile donat
            PlatformerPhysicsConfig adaptedPhysics = AdaptPlayerToPlaytesterBot(discoveredPlayer);

            // 3. Sahnedeki tüm Collider2D bileşenlerini tara (Finish, Tuzaklar, Duvarlar, Platformlar ve Tilemap'ler)
            if (manualGoalOverride != null)
                discoveredFinishGoal = manualGoalOverride;

            DiscoverAndClassifySceneGeometry(discoveredPlayer, ref discoveredFinishGoal);

            // 4. Kinematik Analizci ve Telemetri Kaydediciyi sahne sınırlarına ve Player fiziğine bağla
            KinematicAnalyzer analyzer = GetComponent<KinematicAnalyzer>();
            if (analyzer == null) analyzer = gameObject.AddComponent<KinematicAnalyzer>();
            analyzer.physicsConfig = adaptedPhysics;
            if (discoveredPlayer != null)
            {
                UniversalPlayerAdapter upa = discoveredPlayer.GetComponent<UniversalPlayerAdapter>();
                analyzer.noAirControl = upa != null && upa.detectedMechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly;
            }
            analyzer.AnalyzeCurrentScene();

            TelemetryLogger telemetry = GetComponent<TelemetryLogger>();
            if (telemetry == null) telemetry = gameObject.AddComponent<TelemetryLogger>();
            telemetry.sceneMinBounds = levelBoundsMin - new Vector2(3f, 3f);
            telemetry.sceneMaxBounds = levelBoundsMax + new Vector2(3f, 4f);
            telemetry.InitializeGrid();

            // Seviye bağlamı: sahnenin tamamı; doğma noktası Player'ın mevcut konumu.
            PlaytesterLevelContext ctx = GetComponent<PlaytesterLevelContext>();
            if (ctx == null) ctx = gameObject.AddComponent<PlaytesterLevelContext>();
            ctx.restrictToChildren = false;
            ctx.spawnPosition = discoveredPlayer.transform.position;
            ctx.hasSpawnPosition = true;
            ctx.cameraBoundsKillPlayer = DetectCameraDeathRule(discoveredPlayer);
            ctx.Refresh();
            analyzer.context = ctx;

            PlaytesterAgent agent = discoveredPlayer.GetComponent<PlaytesterAgent>();
            if (agent != null)
            {
                agent.levelContext = ctx;
            }

            UniversalPlayerAdapter adapter = discoveredPlayer.GetComponent<UniversalPlayerAdapter>();
            string mechInfo = adapter != null ? adapter.mechanicAnalysisSummary : "Standart";

            Debug.Log($"[UniversalSceneScanner] Sahne ve Kod Taraması Tamamlandı!\n" +
                      $"• Bulunan Player: '{discoveredPlayer.name}' | Mekanik: {mechInfo}\n" +
                      $"• Fizik: v_max={adaptedPhysics.maxMoveSpeed:F2} m/s, v_0y={adaptedPhysics.jumpVelocity:F2} m/s, s_g={adaptedPhysics.gravityScale:F2}, h_max={adaptedPhysics.MaxJumpHeight:F2} m, Menzil={adaptedPhysics.MaxFlatHorizontalReach:F2} m\n" +
                      $"• Oyun Bitiş/Ölüm Analizi: {endConditionAnalysisSummary}\n" +
                      $"• Keşfedilen: {discoveredPlatformsCount} Platform, {discoveredSpikesAndTrapsCount} Diken/Tuzak, {discoveredWallsCount} Duvar, Finish={(discoveredFinishGoal != null ? discoveredFinishGoal.name : "Son Platform")}");
        }

        /// <summary>
        /// Oyunun "kameradan çıkınca ölüm" kuralı var mı? Player script'lerinde adı kamera içeren ve true olan bir
        /// bool alan aranır (ör. TreeLechesSlide PlayerCollision.restartOnFallOutOfCamera).
        /// </summary>
        private static bool DetectCameraDeathRule(GameObject player)
        {
            foreach (MonoBehaviour mb in player.GetComponents<MonoBehaviour>())
            {
                if (mb == null) continue;
                Type t = mb.GetType();
                string ns = t.Namespace ?? "";
                if (ns.StartsWith("PlaytesterAI") || ns.StartsWith("Unity")) continue;
                foreach (var fi in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                {
                    if (fi.FieldType != typeof(bool)) continue;
                    List<string> tok = Tokenize(fi.Name);
                    if ((tok.Contains("camera") || tok.Contains("kamera")) && (bool)fi.GetValue(mb)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Otonom RL testi sırasında oyunun kendi Obstacle/FinishGoal scriptlerinin SceneManager.LoadScene()
        /// çağırarak sahneyi ve telemetri hafızasını sıfırlamasını engeller.
        /// </summary>
        public void SetExternalSceneReloadTriggersActive(bool active)
        {
            // Not: Unity, devre dışı (enabled=false) MonoBehaviour'lara da OnTriggerEnter2D/OnCollisionEnter2D mesajı
            // gönderir. Bu yüzden Play modunda kapatma isteği, bileşenin yok edilmesiyle uygulanır; Play modundan
            // çıkıldığında sahne orijinal hâline döndüğü için oyun dosyalarında kalıcı bir değişiklik olmaz.
            if (!active && Application.isPlaying)
            {
                foreach (var mb in discoveredSceneReloadTriggers)
                    if (mb != null) Destroy(mb);
                discoveredSceneReloadTriggers.Clear();
                return;
            }
            foreach (var mb in discoveredSceneReloadTriggers)
            {
                if (mb != null)
                {
                    mb.enabled = active;
                }
            }
        }

        /// <summary>
        /// Sahnedeki tüm scriptlerin C# kaynak kodlarını (CompareTag, GameOver, LevelComplete, LoadScene vb.) ve Canvas UI panellerini
        /// tarayarak oyunun hangi nesneye/script'e değince kazanıldığını (Win) ve hangisine değince ölündüğünü (Lose/Respawn) çıkarır.
        /// </summary>
        private void AnalyzeGameEndConditionsFromScriptsAndUI()
        {
            discoveredWinTags.Clear();
            discoveredHazardTags.Clear();
            discoveredHazardScriptTypes.Clear();
            discoveredWinScriptTypes.Clear();
            discoveredWinUIPanels.Clear();
            discoveredGameOverUIPanels.Clear();
            discoveredSceneReloadTriggers.Clear();

#if UNITY_EDITOR
            MonoBehaviour[] allScripts = KinematicAnalyzer.FindAllInScene<MonoBehaviour>();
            Regex tagRegex = new Regex(@"CompareTag\s*\(\s*""([^""]+)""\s*\)|\.tag\s*==\s*""([^""]+)""", RegexOptions.IgnoreCase);

            foreach (MonoBehaviour mb in allScripts)
            {
                if (mb == null) continue;
                // Player üzerindeki kendi scriptleri (örn. PlayerCollision) asla tuzak/engel scripti olarak sınıflandırma!
                if (mb.gameObject.CompareTag("Player") || mb.GetComponent<Rigidbody2D>() != null && mb.GetComponent<UniversalPlayerAdapter>() != null)
                    continue;

                Type mbType = mb.GetType();
                string ns = mbType.Namespace ?? "";
                if (ns.StartsWith("PlaytesterAI") || ns.StartsWith("Unity") || ns.Contains("Player")) continue;

                UnityEditor.MonoScript ms = UnityEditor.MonoScript.FromMonoBehaviour(mb);
                if (ms == null || string.IsNullOrEmpty(ms.text)) continue;

                string fullCodeLower = ms.text.ToLowerInvariant();
                bool hasTriggerOrCollision = fullCodeLower.Contains("ontriggerenter2d") || fullCodeLower.Contains("oncollisionenter2d");

                // Bu script çarpışmada GameOver / Die / Kill mi çağırıyor? (Örn: Obstacle.cs)
                if (hasTriggerOrCollision &&
                    (fullCodeLower.Contains("gameover") || fullCodeLower.Contains("die(") || fullCodeLower.Contains("kill") ||
                     fullCodeLower.Contains("respawn") || fullCodeLower.Contains(" restart")))
                {
                    if (!discoveredHazardScriptTypes.Contains(mbType.Name))
                        discoveredHazardScriptTypes.Add(mbType.Name);
                    if (!discoveredSceneReloadTriggers.Contains(mb))
                        discoveredSceneReloadTriggers.Add(mb);
                }

                // Bu script çarpışmada LevelComplete / Win / NextLevel mi çağırıyor? (Örn: FinishGoal.cs)
                if (hasTriggerOrCollision &&
                    (fullCodeLower.Contains("levelcomplete") || fullCodeLower.Contains("win(") || fullCodeLower.Contains("victory") ||
                     fullCodeLower.Contains("nextlevel") || fullCodeLower.Contains("finish")))
                {
                    if (!discoveredWinScriptTypes.Contains(mbType.Name))
                        discoveredWinScriptTypes.Add(mbType.Name);
                    if (!discoveredSceneReloadTriggers.Contains(mb))
                        discoveredSceneReloadTriggers.Add(mb);
                }

                // Çarpışmada doğrudan sahne yükleyen diğer scriptler de (kazanma/kaybetme ayrımı yapılamasa bile)
                // otonom test sırasında devre dışı bırakılmalıdır.
                if (hasTriggerOrCollision && fullCodeLower.Contains("loadscene") && !discoveredSceneReloadTriggers.Contains(mb))
                    discoveredSceneReloadTriggers.Add(mb);

                string[] lines = ms.text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    Match m = tagRegex.Match(lines[i]);
                    if (!m.Success) continue;

                    string extractedTag = !string.IsNullOrEmpty(m.Groups[1].Value) ? m.Groups[1].Value : m.Groups[2].Value;
                    if (string.IsNullOrEmpty(extractedTag) || extractedTag.Equals("Player", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string contextBlock = "";
                    for (int k = i; k < Mathf.Min(lines.Length, i + 9); k++)
                        contextBlock += lines[k].ToLowerInvariant() + " ";

                    if (contextBlock.Contains("win") || contextBlock.Contains("finish") || contextBlock.Contains("complete") ||
                        contextBlock.Contains("next") || contextBlock.Contains("kazan") || contextBlock.Contains("tebrik") ||
                        contextBlock.Contains("goal"))
                    {
                        if (!discoveredWinTags.Contains(extractedTag))
                            discoveredWinTags.Add(extractedTag);
                    }
                    else if (contextBlock.Contains("die") || contextBlock.Contains("dead") || contextBlock.Contains("kill") ||
                             contextBlock.Contains("gameover") || contextBlock.Contains("restart") || contextBlock.Contains("respawn") ||
                             contextBlock.Contains("damage") || contextBlock.Contains("health") || contextBlock.Contains("oldu") ||
                             contextBlock.Contains("loadscene"))
                    {
                        if (!discoveredHazardTags.Contains(extractedTag))
                            discoveredHazardTags.Add(extractedTag);
                    }
                }
            }
#endif

            // Sahnedeki tüm Canvas alt nesnelerini (aktif veya pasif Win / GameOver UI panellerini) bul
            Canvas[] allCanvases = KinematicAnalyzer.FindAllInScene<Canvas>();
            foreach (Canvas canvas in allCanvases)
            {
                if (canvas == null) continue;
                Transform[] children = canvas.GetComponentsInChildren<Transform>(true);
                foreach (Transform t in children)
                {
                    if (t == null || t == canvas.transform) continue;
                    if (t.gameObject.activeSelf) continue;

                    List<string> uiTokens = Tokenize(t.gameObject.name);
                    if (TokensMatch(uiTokens, WinUINames) && !discoveredWinUIPanels.Contains(t.gameObject))
                        discoveredWinUIPanels.Add(t.gameObject);
                    else if (TokensMatch(uiTokens, LoseUINames) && !discoveredGameOverUIPanels.Contains(t.gameObject))
                        discoveredGameOverUIPanels.Add(t.gameObject);
                }
            }

            string winScriptsStr = discoveredWinScriptTypes.Count > 0 ? string.Join(",", discoveredWinScriptTypes) : "Standart";
            string hazardScriptsStr = discoveredHazardScriptTypes.Count > 0 ? string.Join(",", discoveredHazardScriptTypes) : "Standart";

            endConditionAnalysisSummary =
                $"Win Script: {winScriptsStr} | Tuzak Script: {hazardScriptsStr} | " +
                $"Yakalanan Reset Tetikleyicisi: {discoveredSceneReloadTriggers.Count} adet";
        }

        public void ClearPreviouslyGeneratedVirtualNodes()
        {
            for (int i = _generatedVirtualNodes.Count - 1; i >= 0; i--)
            {
                if (_generatedVirtualNodes[i] != null)
                {
                    if (Application.isPlaying)
                        Destroy(_generatedVirtualNodes[i]);
                    else
                        DestroyImmediate(_generatedVirtualNodes[i]);
                }
            }
            _generatedVirtualNodes.Clear();

            PlatformNode[] existingNodes = KinematicAnalyzer.FindAllInScene<PlatformNode>();
            foreach (var n in existingNodes)
            {
                if (n != null && n.gameObject.name.StartsWith("AutoScanned_Plat_"))
                {
                    if (Application.isPlaying) Destroy(n.gameObject);
                    else DestroyImmediate(n.gameObject);
                }
            }
        }

        private GameObject FindExistingPlayerInScene()
        {
            try
            {
                GameObject taggedPlayer = GameObject.FindGameObjectWithTag("Player");
                if (taggedPlayer != null && taggedPlayer.activeInHierarchy)
                    return taggedPlayer;
            }
            catch { }

            Rigidbody2D[] allBodies = KinematicAnalyzer.FindAllInScene<Rigidbody2D>();
            foreach (Rigidbody2D rb in allBodies)
            {
                if (rb == null || !rb.gameObject.activeInHierarchy) continue;
                if (NameMatches(rb.gameObject.name, PlayerNames))
                    return rb.gameObject;
            }

            foreach (Rigidbody2D rb in allBodies)
            {
                if (rb != null && rb.bodyType == RigidbodyType2D.Dynamic && rb.GetComponent<Collider2D>() != null)
                {
                    return rb.gameObject;
                }
            }

            return null;
        }

        private PlatformerPhysicsConfig AdaptPlayerToPlaytesterBot(GameObject playerObj)
        {
            UniversalPlayerAdapter adapter = playerObj.GetComponent<UniversalPlayerAdapter>();
            if (adapter == null)
                adapter = playerObj.AddComponent<UniversalPlayerAdapter>();

            PlatformerController2D controller = playerObj.GetComponent<PlatformerController2D>();
            if (controller == null)
                controller = playerObj.AddComponent<PlatformerController2D>();

            adapter.InspectAndAdaptExistingPlayer(controller.physicsConfig);
            // Edit modunda varsayılan olarak manuel modda bırak (Normal Play tuşu oyuncuya ait olsun)
            controller.isAutonomousMode = false;
            controller.ApplyPhysicsParameters();
            adapter.SetExternalPlayerScriptsActive(true);
            SetExternalSceneReloadTriggersActive(true);

            // Önceki hatalı kurulumlardan kalmış düz (alt sınıfı olmayan) Agent bileşenlerini temizle.
            foreach (Agent stray in playerObj.GetComponents<Agent>())
            {
                if (stray != null && stray.GetType() == typeof(Agent))
                {
                    if (Application.isPlaying) Destroy(stray); else DestroyImmediate(stray);
                }
            }
            PlaytesterAgent agent = playerObj.GetComponent<PlaytesterAgent>();
            if (agent == null)
                agent = playerObj.AddComponent<PlaytesterAgent>();
            BehaviorParameters bp = playerObj.GetComponent<BehaviorParameters>();
            if (bp == null) bp = playerObj.AddComponent<BehaviorParameters>();
            PlaytesterAgent.ConfigureBehaviorParameters(bp, adapter.detectedMechanic);
            DecisionRequester dr = playerObj.GetComponent<DecisionRequester>();
            if (dr == null) dr = playerObj.AddComponent<DecisionRequester>();
            dr.DecisionPeriod = PlaytesterAgent.DefaultDecisionPeriod;
            dr.TakeActionsBetweenDecisions = true;

            return controller.physicsConfig;
        }

        private void DiscoverAndClassifySceneGeometry(GameObject playerObj, ref GameObject finishGoalObj)
        {
            discoveredPlatformsCount = 0;
            discoveredSpikesAndTrapsCount = 0;
            discoveredWallsCount = 0;

            Collider2D[] allColliders = KinematicAnalyzer.FindAllInScene<Collider2D>();
            Vector2 playerPos = playerObj.transform.position;

            levelBoundsMin = playerPos - new Vector2(5f, 3f);
            levelBoundsMax = playerPos + new Vector2(15f, 5f);

            List<Collider2D> compositeOrTilemapGrounds = new List<Collider2D>();
            List<PlatformNode> registeredPlatforms = new List<PlatformNode>();

            foreach (Collider2D col in allColliders)
            {
                if (col == null || !col.enabled || !col.gameObject.activeInHierarchy)
                    continue;

                if (col.gameObject == playerObj || col.transform.IsChildOf(playerObj.transform))
                    continue;

                if (col.gameObject.name.StartsWith("AutoScanned_Plat_"))
                    continue;

                Bounds b = col.bounds;
                if (b.size.sqrMagnitude < 0.01f)
                    continue;

                levelBoundsMin = Vector2.Min(levelBoundsMin, b.min);
                levelBoundsMax = Vector2.Max(levelBoundsMax, b.max);

                // A) Finish / Goal kontrolü (İsim, Tag veya Kod Analiziyle bulunan Win Script/Tag'leri)
                if (IsFinishOrGoalObject(col.gameObject))
                {
                    if (finishGoalObj == null)
                        finishGoalObj = col.gameObject;

                    HazardZone hz = col.GetComponent<HazardZone>();
                    if (hz == null) hz = col.gameObject.AddComponent<HazardZone>();
                    hz.zoneType = HazardType.GoalFlag;
                    hz.hazardId = col.gameObject.name;
                    continue;
                }

                // B) Dikey Duvar / Sekme Engeli kontrolü (Wall nesneleri yanlışlıkla Tuzak sayılmasın diye önce kontrol edilir!)
                if (!col.isTrigger && IsWallOrCeilingObject(col.gameObject, b))
                {
                    HazardZone hz = col.GetComponent<HazardZone>();
                    if (hz == null) hz = col.gameObject.AddComponent<HazardZone>();
                    hz.zoneType = HazardType.CeilingObstacle;
                    hz.hazardId = col.gameObject.name;
                    discoveredWallsCount++;
                    continue;
                }

                // C) Diken / Tuzak / Düşman / Ölüm Bölgesi kontrolü (İsim, Tag veya Kod Analiziyle bulunan Obstacle/Tuzak Scriptleri)
                if (IsHazardOrSpikeObject(col.gameObject, out HazardType detectedHazardType))
                {
                    HazardZone hz = col.GetComponent<HazardZone>();
                    if (hz == null) hz = col.gameObject.AddComponent<HazardZone>();
                    hz.zoneType = detectedHazardType;
                    hz.hazardId = col.gameObject.name;
                    discoveredSpikesAndTrapsCount++;
                    continue;
                }

                if (col.isTrigger)
                    continue;

                // D) TilemapCollider2D veya CompositeCollider2D
                string colTypeName = col.GetType().Name;
                if (colTypeName.Contains("Tilemap") || colTypeName.Contains("Composite") || col is EdgeCollider2D || (col is PolygonCollider2D && b.size.x > 14f))
                {
                    compositeOrTilemapGrounds.Add(col);
                    continue;
                }

                // E) Standart Yürünebilir Platform
                if (b.size.x >= 0.4f)
                {
                    PlatformNode node = EnsureBoxPlatformNode(col.gameObject, b);
                    if (node != null && !registeredPlatforms.Contains(node))
                    {
                        registeredPlatforms.Add(node);
                    }
                }
            }

            if (compositeOrTilemapGrounds.Count > 0)
            {
                List<PlatformNode> tilemapPlatforms = ExtractPlatformsFromTilemapOrComposite(playerObj);
                registeredPlatforms.AddRange(tilemapPlatforms);
            }

            SortAndIndexDiscoveredPlatforms(registeredPlatforms, playerPos, finishGoalObj);
            discoveredPlatformsCount = registeredPlatforms.Count;

            if (finishGoalObj == null && registeredPlatforms.Count > 0)
            {
                PlatformNode lastPlat = registeredPlatforms[registeredPlatforms.Count - 1];
                GameObject autoGoal = new GameObject("AutoDiscovered_FinishGoal");
                autoGoal.transform.SetParent(transform);
                autoGoal.transform.position = new Vector3(lastPlat.TopCenter.x, lastPlat.TopY + 0.9f, 0f);
                BoxCollider2D gCol = autoGoal.AddComponent<BoxCollider2D>();
                gCol.size = new Vector2(1.2f, 1.8f);
                gCol.isTrigger = true;
                HazardZone hz = autoGoal.AddComponent<HazardZone>();
                hz.zoneType = HazardType.GoalFlag;
                hz.hazardId = "AutoGoal";
                finishGoalObj = autoGoal;
                _generatedVirtualNodes.Add(autoGoal);
            }
        }

        private List<PlatformNode> ExtractPlatformsFromTilemapOrComposite(GameObject playerObj)
        {
            List<PlatformNode> extracted = new List<PlatformNode>();
            float stepX = 0.35f;
            float rayTopY = levelBoundsMax.y + 5.0f;
            float rayLength = (levelBoundsMax.y - levelBoundsMin.y) + 10.0f;

            bool inSegment = false;
            float segStartX = 0f;
            float segEndX = 0f;
            float segTopY = 0f;
            int segIndex = 0;

            for (float x = levelBoundsMin.x; x <= levelBoundsMax.x; x += stepX)
            {
                RaycastHit2D[] hits = Physics2D.RaycastAll(new Vector2(x, rayTopY), Vector2.down, rayLength);
                bool foundGroundAtX = false;
                float hitY = 0f;

                foreach (RaycastHit2D hit in hits)
                {
                    if (hit.collider == null || hit.collider.isTrigger) continue;
                    if (hit.collider.gameObject == playerObj || hit.collider.transform.IsChildOf(playerObj.transform)) continue;

                    HazardZone hz = hit.collider.GetComponent<HazardZone>();
                    if (hz != null && (hz.zoneType == HazardType.SpikeTrap || hz.zoneType == HazardType.AbyssKillZone))
                        continue;

                    if (hit.normal.y >= 0.65f)
                    {
                        foundGroundAtX = true;
                        hitY = hit.point.y;
                        break;
                    }
                }

                if (foundGroundAtX)
                {
                    if (!inSegment)
                    {
                        inSegment = true;
                        segStartX = x;
                        segEndX = x;
                        segTopY = hitY;
                    }
                    else if (Mathf.Abs(hitY - segTopY) <= 0.40f)
                    {
                        segEndX = x;
                        segTopY = Mathf.Lerp(segTopY, hitY, 0.25f);
                    }
                    else
                    {
                        CreateVirtualPlatformSegment(extracted, ref segIndex, segStartX, segEndX, segTopY);
                        segStartX = x;
                        segEndX = x;
                        segTopY = hitY;
                    }
                }
                else if (inSegment)
                {
                    CreateVirtualPlatformSegment(extracted, ref segIndex, segStartX, segEndX, segTopY);
                    inSegment = false;
                }
            }

            if (inSegment)
            {
                CreateVirtualPlatformSegment(extracted, ref segIndex, segStartX, segEndX, segTopY);
            }

            return extracted;
        }

        private void CreateVirtualPlatformSegment(List<PlatformNode> list, ref int idx, float x0, float x1, float topY)
        {
            float width = Mathf.Max(0.6f, (x1 - x0) + 0.35f);
            if (width < 0.65f) return;

            float height = 0.5f;
            float cx = (x0 + x1) * 0.5f;
            float cy = topY - (height * 0.5f);

            GameObject vPlat = new GameObject($"AutoScanned_Plat_{idx:D2}");
            vPlat.transform.SetParent(transform);
            vPlat.transform.position = new Vector3(cx, cy, 0f);

            BoxCollider2D col = vPlat.AddComponent<BoxCollider2D>();
            col.size = new Vector2(width, height);
            col.isTrigger = true;

            PlatformNode node = vPlat.AddComponent<PlatformNode>();
            node.platformId = vPlat.name;
            list.Add(node);
            _generatedVirtualNodes.Add(vPlat);
            idx++;
        }

        private PlatformNode EnsureBoxPlatformNode(GameObject obj, Bounds worldBounds)
        {
            PlatformNode node = obj.GetComponent<PlatformNode>();
            if (node != null) return node;

            if (obj.GetComponent<Collider2D>() != null)
            {
                node = obj.AddComponent<PlatformNode>();
                node.platformId = obj.name;
                return node;
            }

            GameObject vPlat = new GameObject($"AutoScanned_Plat_{obj.name}");
            vPlat.transform.SetParent(transform);
            vPlat.transform.position = worldBounds.center;
            BoxCollider2D col = vPlat.AddComponent<BoxCollider2D>();
            col.size = worldBounds.size;
            col.isTrigger = true;

            node = vPlat.AddComponent<PlatformNode>();
            node.platformId = obj.name;
            _generatedVirtualNodes.Add(vPlat);
            return node;
        }

        private void SortAndIndexDiscoveredPlatforms(List<PlatformNode> platforms, Vector2 playerPos, GameObject finishObj)
        {
            if (platforms.Count == 0) return;

            // 1. Player'ın altındaki/en yakınındaki Başlangıç Platformunu bul
            PlatformNode startPlat = platforms[0];
            float bestStartScore = float.MaxValue;
            foreach (var p in platforms)
            {
                if (p == null) continue;
                Bounds b = p.WorldBounds;
                float dx = Mathf.Max(0f, Mathf.Abs(playerPos.x - b.center.x) - b.extents.x);
                float dy = playerPos.y >= b.max.y - 0.5f ? (playerPos.y - b.max.y) : (Mathf.Abs(playerPos.y - b.max.y) + 5f);
                float score = dx * 2f + dy;
                if (score < bestStartScore)
                {
                    bestStartScore = score;
                    startPlat = p;
                }
            }

            // 2. FinishGoal'un altındaki/en yakınındaki Hedef Platformu bul
            PlatformNode goalPlat = null;
            if (finishObj != null)
            {
                Vector2 gPos = finishObj.transform.position;
                float bestGoalScore = float.MaxValue;
                foreach (var p in platforms)
                {
                    if (p == null) continue;
                    Bounds b = p.WorldBounds;
                    float dx = Mathf.Max(0f, Mathf.Abs(gPos.x - b.center.x) - b.extents.x);
                    float dy = gPos.y >= b.max.y - 0.5f ? (gPos.y - b.max.y) : (Mathf.Abs(gPos.y - b.max.y) + 5f);
                    float score = dx * 2f + dy;
                    if (score < bestGoalScore)
                    {
                        bestGoalScore = score;
                        goalPlat = p;
                    }
                }
            }

            // 3. Başlangıç platformundan başlayarak Duvar (Wall) engellerini ve zıplama yüksekliğini dikkate alan
            // En Yakın Ulaşılabilir Komşu (Nearest Reachable Neighbor) zinciri oluştur (Zig-Zag & Yatay her iki haritada da çalışır!)
            List<PlatformNode> ordered = new List<PlatformNode>(platforms.Count);
            HashSet<PlatformNode> remaining = new HashSet<PlatformNode>(platforms);

            PlatformNode current = startPlat;
            ordered.Add(current);
            remaining.Remove(current);

            HazardZone[] allHazards = KinematicAnalyzer.FindAllInScene<HazardZone>();

            while (remaining.Count > 0)
            {
                PlatformNode bestNext = null;
                float bestCost = float.MaxValue;

                foreach (var cand in remaining)
                {
                    if (cand == null) continue;
                    // Eğer başka platformlar varken sıra henüz Goal platformuna gelmediyse Goal platformunu sona sakla
                    if (cand == goalPlat && remaining.Count > 1)
                        continue;

                    Bounds curB = current.WorldBounds;
                    Bounds candB = cand.WorldBounds;
                    float edgeDx = Mathf.Max(0f, Mathf.Abs(candB.center.x - curB.center.x) - (curB.extents.x + candB.extents.x));
                    float dy = cand.TopY - current.TopY;

                    // Dikey olarak zıplama sınırını (3.85m) aşanlara ceza puanı ver
                    float heightPenalty = (dy > 3.85f) ? 50f + (dy * 10f) : 0f;

                    // İki platform arasında dikey bir Duvar (Wall / CeilingObstacle) varsa ve duvar her iki platformdan da yüksekse ceza ver
                    float wallBlockPenalty = IsTransitionBlockedByVerticalWall(current, cand, allHazards) ? 60f : 0f;

                    float cost = Mathf.Sqrt(edgeDx * edgeDx + (dy * 1.45f) * (dy * 1.45f)) + heightPenalty + wallBlockPenalty;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestNext = cand;
                    }
                }

                if (bestNext == null)
                {
                    foreach (var cand in remaining) { bestNext = cand; break; }
                }

                ordered.Add(bestNext);
                remaining.Remove(bestNext);
                current = bestNext;
            }

            platforms.Clear();
            platforms.AddRange(ordered);

            for (int i = 0; i < platforms.Count; i++)
            {
                platforms[i].sequenceIndex = i;
                platforms[i].isStartPlatform = (i == 0);
                platforms[i].isGoalPlatform = (i == platforms.Count - 1);
            }
        }

        private bool IsTransitionBlockedByVerticalWall(PlatformNode a, PlatformNode b, HazardZone[] hazards)
        {
            if (hazards == null) return false;
            float minX = Mathf.Min(a.WorldBounds.center.x, b.WorldBounds.center.x);
            float maxX = Mathf.Max(a.WorldBounds.center.x, b.WorldBounds.center.x);
            float maxPlatTopY = Mathf.Max(a.TopY, b.TopY);

            foreach (var hz in hazards)
            {
                if (hz == null || hz.zoneType != HazardType.CeilingObstacle) continue;
                Bounds wb = hz.WorldBounds;
                // Duvar iki platformun X koordinatları arasındaysa ve üst ucu platformların üst seviyesinden oldukça yüksekteyse geçişi böler
                if (wb.center.x > minX + 0.3f && wb.center.x < maxX - 0.3f &&
                    wb.max.y > maxPlatTopY + 0.5f && wb.min.y < maxPlatTopY)
                {
                    return true;
                }
            }
            return false;
        }

        private bool IsFinishOrGoalObject(GameObject obj)
        {
            string tagRaw = obj.tag ?? "";
            string tagLower = tagRaw.ToLowerInvariant();
            if (tagLower == "finish" || tagLower == "goal")
                return true;

            foreach (string wTag in discoveredWinTags)
            {
                if (string.Equals(tagRaw, wTag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            MonoBehaviour[] scripts = obj.GetComponents<MonoBehaviour>();
            foreach (var mb in scripts)
            {
                if (mb == null) continue;
                string tName = mb.GetType().Name;
                if (discoveredWinScriptTypes.Contains(tName)) return true;
                if (!(mb.GetType().Namespace ?? "").StartsWith("PlaytesterAI") && NameMatches(tName, GoalNames)) return true;
            }

            // İsim eşleşmesi: yalnızca tetikleyici (trigger) veya platform adı taşımayan nesneler için.
            Collider2D col = obj.GetComponent<Collider2D>();
            List<string> tokens = Tokenize(obj.name);
            bool looksLikePlatform = TokensMatch(tokens, PlatformNames) && col != null && !col.isTrigger;
            return !looksLikePlatform && TokensMatch(tokens, GoalNames);
        }

        private bool IsHazardOrSpikeObject(GameObject obj, out HazardType hazardType)
        {
            hazardType = HazardType.SpikeTrap;
            string tagRaw = obj.tag ?? "";
            List<string> nameTokens = Tokenize(obj.name);
            List<string> tagTokens = Tokenize(tagRaw);
            List<string> layerTokens = Tokenize(LayerMask.LayerToName(obj.layer) ?? "");
            Collider2D col = obj.GetComponent<Collider2D>();
            bool looksLikePlatform = TokensMatch(nameTokens, PlatformNames) && col != null && !col.isTrigger;

            if (nameTokens.Contains("abyss") || nameTokens.Contains("killzone") || nameTokens.Contains("deadzone") ||
                nameTokens.Contains("deathzone") || nameTokens.Contains("killfloor"))
            {
                hazardType = HazardType.AbyssKillZone;
                return true;
            }

            foreach (string hTag in discoveredHazardTags)
            {
                if (string.Equals(tagRaw, hTag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            MonoBehaviour[] scripts = obj.GetComponents<MonoBehaviour>();
            foreach (var mb in scripts)
            {
                if (mb == null) continue;
                Type mt = mb.GetType();
                if ((mt.Namespace ?? "").StartsWith("PlaytesterAI")) continue;
                if (discoveredHazardScriptTypes.Contains(mt.Name)) return true;
                if (NameMatches(mt.Name, HazardNames) && !NameMatches(mt.Name, PlatformNames)) return true;
            }

            if (TokensMatch(tagTokens, HazardNames) || TokensMatch(layerTokens, HazardNames)) return true;

            // İsim tabanlı tahmin, katı platform görünümlü nesnelerde yapılmaz ("Platform_Spike_03" bir platformdur).
            return !looksLikePlatform && TokensMatch(nameTokens, HazardNames);
        }

        private static bool IsWallOrCeilingObject(GameObject obj, Bounds b)
        {
            string tagRaw = obj.tag ?? "";
            if (tagRaw.Equals("Wall", StringComparison.OrdinalIgnoreCase))
                return true;

            if (NameMatches(obj.name, WallNames))
                return true;

            MonoBehaviour[] scripts = obj.GetComponents<MonoBehaviour>();
            foreach (var mb in scripts)
            {
                if (mb != null && mb.GetType().Name.Equals("Wall", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (b.size.y > b.size.x * 2.2f && b.size.x < 1.5f && b.size.y > 1.5f)
            {
                return true;
            }
            return false;
        }
    }
}
