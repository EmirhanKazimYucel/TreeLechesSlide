using System.Collections.Generic;
using UnityEngine;
using PlaytesterAI.Core;
using PlaytesterAI.Analytics;
using PlaytesterAI.Environment;

namespace PlaytesterAI.AI
{
    /// <summary>
    /// Ajanın platform kenarlarında seçebileceği 3 temel aksiyon uzayı:
    /// 0 = Düşerek Geç / Yürümeye Devam Et (Zıplama Yok - Free Fall Drop)
    /// 1 = Kısa Zıplama / Jump Cut (Duvardan Sekip Aynı Platformda Kalma veya Yakın/Alçak Platforma Atlama)
    /// 2 = Tam Zıplama (Yüksek veya Uzak Platforma Atlama)
    /// </summary>
    public enum AgentJumpAction
    {
        NoJump_WalkOrDrop = 0,
        ShortJump_JumpCut = 1,
        FullJump = 2
    }

    /// <summary>
    /// Evrensel Otonom RL Playtester Ajanı (PlaytesterAgent).
    /// 3 Aksiyonlu (0: Düşerek Geçiş / Zıplama Yok, 1: Kısa Zıplama / Jump-Cut, 2: Tam Zıplama)
    /// Tabular Q-Learning + Kinematik Öncül (Prior) mimarisi ile hem tırmanmalı/atlamalı hem de
    /// duvardan sekmeli ve aşağı düşerek (zıplamadan) geçilen bölümleri öğrenir.
    /// </summary>
    [RequireComponent(typeof(PlatformerController2D))]
    public class PlaytesterAgent : MonoBehaviour
    {
        public const string AutoRunSessionKey = "PlaytesterAI_AutonomousRunRequested";

        [Header("Ajan Sensör ve Gözlem Parametreleri")]
        public float raycastRange = 10.0f;
        public float[] rayAnglesDegrees = new float[] { -75f, -50f, -25f, -10f, 10f, 25f, 50f, 75f };

        [Header("Pekiştirmeli Öğrenme (RL - 3 Aksiyonlu Q-Learning)")]
        [Range(0.1f, 0.9f)]
        public float learningRateAlpha = 0.45f;
        [Range(0.5f, 0.99f)]
        public float discountFactorGamma = 0.92f;
        [Range(0f, 0.5f)]
        public float initialExplorationEpsilon = 0.10f;
        [Range(0.0f, 0.1f)]
        public float minExplorationEpsilon = 0.01f;
        public float epsilonDecayPerEpisode = 0.85f;

        [Header("Ödül Fonksiyonu Katsayıları")]
        public float progressRewardWeight = 0.02f;
        public float newPlatformBonus = 0.60f;
        public float goalReachedReward = 5.00f;
        public float hazardDeathPenalty = -1.00f;
        public float stuckTimeoutPenalty = -0.50f;
        public float stepTimePenalty = 0.001f;

        [Header("Epizot ve Takılma (Stuck) Denetimi")]
        public float maxEpisodeDurationSec = 35.0f;
        public float stuckTimeoutSec = 4.5f;

        [Header("Mevcut Oyun Başlangıç Noktası")]
        public Vector3 initialPlayerSpawnPosition;
        public bool hasCapturedInitialSpawn = false;

        [Header("RL Durum ve Öğrenme İzleme (Salt Okunur)")]
        public int currentEpisodeIndex = 0;
        public float cumulativeEpisodeReward = 0f;
        public float lastEpisodeReward = 0f;
        public float currentEpsilon = 0.10f;
        public int learnedQStatesCount = 0;
        public float[] currentObservations = new float[24];

        private PlatformerController2D _controller;
        private UniversalPlayerAdapter _adapter;
        private TelemetryLogger _telemetry;
        private UniversalSceneScanner _sceneScanner;
        private PlatformNode[] _orderedPlatforms;
        private HazardZone[] _cachedHazards;
        private HazardZone _goalHazardZone;

        private struct EdgeDecisionRecord
        {
            public int edgeStateKey;
            public int chosenAction; // 0: Drop, 1: ShortJump, 2: FullJump
            public string platformId;
            public float distToEdge;
        }

        // Her (PlatformIndex, HareketYönü) durumu için 3 aksiyonlu Q-Değerleri: [0: Drop, 1: ShortJump, 2: FullJump]
        private readonly Dictionary<int, float[]> _edgeQTable = new Dictionary<int, float[]>();
        private readonly Dictionary<string, float> _learnedTakeoffMarginByPlatform = new Dictionary<string, float>();
        private readonly List<EdgeDecisionRecord> _episodeDecisions = new List<EdgeDecisionRecord>();

        private int _lastEdgeStateKey = -1;
        private int _lastChosenAction = 2;
        private string _lastDecisionPlatformId = "";
        private float _lastJumpDistToEdge = 0.15f;

        private readonly HashSet<string> _visitedPlatformsInEpisode = new HashSet<string>();
        private float _previousDistanceToGoal;
        private float _episodeTimer;
        private float _stuckTimer;
        private float _bestDistanceToGoal;
        private float _telemetrySampleTimer;
        private float _episodeRandomOffset;
        private float _dynamicAbyssThresholdY = -6.0f;
        private Vector2 _lastFramePosition;
        private bool _justResetEpisode = false;

        public void CaptureInitialSpawnPosition(Vector3 pos)
        {
            initialPlayerSpawnPosition = pos;
            hasCapturedInitialSpawn = true;
        }

        public void ResetRLMemory()
        {
            _edgeQTable.Clear();
            _learnedTakeoffMarginByPlatform.Clear();
            _episodeDecisions.Clear();
            learnedQStatesCount = 0;
            currentEpsilon = initialExplorationEpsilon;
            currentEpisodeIndex = 0;
        }

        public void SetAutonomousSimulationMode(bool active)
        {
            if (_controller == null) _controller = GetComponent<PlatformerController2D>();
            if (_adapter == null) _adapter = GetComponent<UniversalPlayerAdapter>();
            if (_sceneScanner == null) _sceneScanner = KinematicAnalyzer.FindOneInScene<UniversalSceneScanner>();

            _controller.isAutonomousMode = active;

            if (_adapter != null)
            {
                _adapter.SetExternalPlayerScriptsActive(!active);
            }
            if (_sceneScanner != null)
            {
                _sceneScanner.SetExternalSceneReloadTriggersActive(!active);
            }

            if (active && Application.isPlaying)
            {
                _controller.ApplyPhysicsParameters();
                CacheOrderedPlatforms();
                BeginNewEpisode();
            }
            else if (!active)
            {
                Time.timeScale = 1.0f;
            }
        }

        private void Awake()
        {
            _controller = GetComponent<PlatformerController2D>();
            _adapter = GetComponent<UniversalPlayerAdapter>();

            CaptureInitialSpawnPosition(transform.position);
            ResetRLMemory();

            currentEpsilon = initialExplorationEpsilon;
            _telemetry = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();
            _sceneScanner = KinematicAnalyzer.FindOneInScene<UniversalSceneScanner>();

            bool autoRunRequested = false;
#if UNITY_EDITOR
            autoRunRequested = UnityEditor.SessionState.GetBool(AutoRunSessionKey, false);
#endif
            SetAutonomousSimulationMode(autoRunRequested);
        }

        private void OnEnable()
        {
            if (_controller == null) _controller = GetComponent<PlatformerController2D>();
            _controller.OnJumpExecuted += HandleJumpExecuted;
            _controller.OnNewPlatformLanded += HandleNewPlatformLanded;
            _controller.OnHazardTriggered += HandleHazardTriggered;
            _controller.OnGoalReached += HandleGoalReached;
        }

        private void OnDisable()
        {
            if (_sceneScanner != null)
            {
                _sceneScanner.SetExternalSceneReloadTriggersActive(true);
            }
            if (_adapter != null)
            {
                _adapter.SetExternalPlayerScriptsActive(true);
            }

            if (_controller == null) return;
            _controller.OnJumpExecuted -= HandleJumpExecuted;
            _controller.OnNewPlatformLanded -= HandleNewPlatformLanded;
            _controller.OnHazardTriggered -= HandleHazardTriggered;
            _controller.OnGoalReached -= HandleGoalReached;
        }

        private void Start()
        {
            if (_controller != null && _controller.isAutonomousMode)
            {
                BeginNewEpisode();
            }
        }

        public void CacheOrderedPlatforms()
        {
            _orderedPlatforms = KinematicAnalyzer.FindAllInScene<PlatformNode>();
            System.Array.Sort(_orderedPlatforms, (a, b) => a.sequenceIndex.CompareTo(b.sequenceIndex));
            _cachedHazards = KinematicAnalyzer.FindAllInScene<HazardZone>();
            if (_sceneScanner == null)
                _sceneScanner = KinematicAnalyzer.FindOneInScene<UniversalSceneScanner>();

            _goalHazardZone = null;
            float minPlatformY = hasCapturedInitialSpawn ? initialPlayerSpawnPosition.y : transform.position.y;

            if (_orderedPlatforms != null)
            {
                foreach (var p in _orderedPlatforms)
                {
                    if (p != null)
                        minPlatformY = Mathf.Min(minPlatformY, p.WorldBounds.min.y);
                }
            }

            if (_cachedHazards != null)
            {
                foreach (var hz in _cachedHazards)
                {
                    if (hz != null && hz.zoneType == HazardType.GoalFlag)
                    {
                        _goalHazardZone = hz;
                        break;
                    }
                }
            }

            _dynamicAbyssThresholdY = minPlatformY - 4.0f;
        }

        public void BeginNewEpisode()
        {
            if (!_controller.isAutonomousMode) return;

            if (currentEpisodeIndex > 0)
            {
                lastEpisodeReward = cumulativeEpisodeReward;
                currentEpsilon = Mathf.Max(minExplorationEpsilon, currentEpsilon * epsilonDecayPerEpisode);
            }

            currentEpisodeIndex++;
            cumulativeEpisodeReward = 0f;
            _episodeTimer = 0f;
            _stuckTimer = 0f;
            _telemetrySampleTimer = 0f;
            _visitedPlatformsInEpisode.Clear();
            _episodeDecisions.Clear();
            _lastEdgeStateKey = -1;
            _lastDecisionPlatformId = "";

            _episodeRandomOffset = Random.Range(-currentEpsilon, currentEpsilon);

            if (_telemetry == null)
                _telemetry = KinematicAnalyzer.FindOneInScene<TelemetryLogger>();

            CacheOrderedPlatforms();
            if (_sceneScanner != null && Application.isPlaying)
            {
                _sceneScanner.SetExternalSceneReloadTriggersActive(false);
            }

            Vector3 spawnPos = hasCapturedInitialSpawn ? initialPlayerSpawnPosition : transform.position;

            if (_orderedPlatforms != null && _orderedPlatforms.Length > 0 && _orderedPlatforms[0] != null)
            {
                _visitedPlatformsInEpisode.Add(_orderedPlatforms[0].platformId);
            }

            _controller.ResetToSpawn(spawnPos);
            _lastFramePosition = spawnPos;
            _justResetEpisode = true;

            _previousDistanceToGoal = ComputeDistanceToGoal();
            _bestDistanceToGoal = _previousDistanceToGoal;
        }

        public float[] CollectObservationsVector()
        {
            PlatformerPhysicsConfig cfg = _controller.physicsConfig;
            Vector2 vel = _controller.Velocity;

            currentObservations[0] = Mathf.Clamp(vel.x / Mathf.Max(0.1f, cfg.maxMoveSpeed), -1f, 1f);
            currentObservations[1] = Mathf.Clamp(vel.y / Mathf.Max(0.1f, cfg.jumpVelocity), -1f, 1f);
            currentObservations[2] = _controller.IsGrounded ? 1.0f : 0.0f;
            currentObservations[3] = _controller.CanJump ? 1.0f : 0.0f;

            PlatformNode nextPlat = GetNextTargetPlatform();
            Vector2 agentPos = transform.position;
            if (nextPlat != null)
            {
                Vector2 deltaNext = nextPlat.TopCenter - agentPos;
                currentObservations[4] = Mathf.Clamp(deltaNext.x / 12.0f, -1f, 1f);
                currentObservations[5] = Mathf.Clamp(deltaNext.y / 6.0f, -1f, 1f);
            }
            else
            {
                currentObservations[4] = 0f;
                currentObservations[5] = 0f;
            }

            Vector2 goalDir = (GetGoalPosition() - agentPos).normalized;
            currentObservations[6] = goalDir.x;
            currentObservations[7] = goalDir.y;

            float lookSign = _controller.CurrentMoveDirection >= 0f ? 1f : -1f;

            for (int i = 0; i < 8; i++)
            {
                float angleRad = rayAnglesDegrees[i] * Mathf.Deg2Rad;
                Vector2 rayDir = new Vector2(Mathf.Cos(angleRad) * lookSign, Mathf.Sin(angleRad));
                Vector2 rayOrigin = agentPos + rayDir * 0.65f;
                RaycastHit2D hit = Physics2D.Raycast(rayOrigin, rayDir, raycastRange);

                int baseIdx = 8 + (i * 2);
                if (hit.collider != null && hit.collider.gameObject != gameObject && !hit.collider.transform.IsChildOf(transform))
                {
                    currentObservations[baseIdx] = hit.distance / raycastRange;
                    HazardZone hz = hit.collider.GetComponent<HazardZone>();
                    if (hz != null && hz.zoneType == HazardType.SpikeTrap)
                        currentObservations[baseIdx + 1] = -1.0f;
                    else if (hz != null && hz.zoneType == HazardType.GoalFlag)
                        currentObservations[baseIdx + 1] = 1.0f;
                    else
                        currentObservations[baseIdx + 1] = 0.5f;
                }
                else
                {
                    currentObservations[baseIdx] = 1.0f;
                    currentObservations[baseIdx + 1] = 0.0f;
                }
            }

            return currentObservations;
        }

        private void FixedUpdate()
        {
            if (_controller == null || !_controller.isAutonomousMode)
            {
                return;
            }

            if (CheckExternalGameWinOrDeathSignals())
            {
                return;
            }

            _justResetEpisode = false;
            _lastFramePosition = transform.position;

            _episodeTimer += Time.fixedDeltaTime;
            _telemetrySampleTimer += Time.fixedDeltaTime;

            if (_telemetry != null)
            {
                _telemetry.simulatedTotalTimeSec += Time.fixedDeltaTime;
                _telemetry.realElapsedTimeSec += Time.unscaledDeltaTime;
            }

            // 1. 24 boyutlu gözlem vektörünü güncelle
            CollectObservationsVector();

            // 2. 3-Aksiyonlu RL Politikasından (0: Drop/NoJump, 1: ShortJump/JumpCut, 2: FullJump) karar al
            ComputeRLPolicyCommand(out float desiredVx, out bool shouldJump, out bool shouldJumpCut);
            _controller.SetAutonomousContinuousVelocity(desiredVx, shouldJump, shouldJumpCut);
            _controller.StepCharacterPhysics();

            // 3. Şekillendirilmiş ödülü güncelle
            float currentDist = ComputeDistanceToGoal();
            float progressDelta = _previousDistanceToGoal - currentDist;
            AddReward((progressRewardWeight * progressDelta) - stepTimePenalty);
            _previousDistanceToGoal = currentDist;

            // 4. Telemetri konum kaydı
            if (_telemetrySampleTimer >= 0.05f)
            {
                _telemetrySampleTimer = 0f;
                string platId = _controller.CurrentPlatform != null ? _controller.CurrentPlatform.platformId : "";
                _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.MoveSample, transform.position, platId);
            }

            // 5. Boşluğa düşme (Abyss) veya Kameradan Çıkma (Out-of-Camera) kontrolü
            bool fellOutOfCamera = false;
            Camera mainCam = Camera.main;
            if (mainCam != null && mainCam.orthographic)
            {
                float halfH = mainCam.orthographicSize;
                float halfW = halfH * mainCam.aspect;
                Vector3 cPos = mainCam.transform.position;
                if (transform.position.y < cPos.y - halfH - 0.8f ||
                    transform.position.x < cPos.x - halfW - 1.2f ||
                    transform.position.x > cPos.x + halfW + 1.2f)
                {
                    fellOutOfCamera = true;
                }
            }

            if (transform.position.y < _dynamicAbyssThresholdY || fellOutOfCamera)
            {
                AddReward(hazardDeathPenalty);
                UpdateRLPolicyOnTerminalEvent(hazardDeathPenalty, isSuccess: false);
                _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.FallAbyss, transform.position);
                _telemetry?.RecordEpisodeSummary(cumulativeEpisodeReward, false);
                BeginNewEpisode();
                return;
            }

            // 6. Finish / Goal mesafesi kontrolü
            if (Vector2.Distance(transform.position, GetGoalPosition()) <= 0.95f)
            {
                HandleGoalReached(transform.position);
                return;
            }

            // 7. Takılma (Stuck) ve zaman aşımı kontrolü
            if (currentDist < _bestDistanceToGoal - 0.25f)
            {
                _bestDistanceToGoal = currentDist;
                _stuckTimer = 0f;
            }
            else
            {
                _stuckTimer += Time.fixedDeltaTime;
            }

            if (_stuckTimer >= stuckTimeoutSec || _episodeTimer >= maxEpisodeDurationSec)
            {
                AddReward(stuckTimeoutPenalty);
                UpdateRLPolicyOnTerminalEvent(stuckTimeoutPenalty, isSuccess: false);
                _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.StuckTimeout, transform.position);
                _telemetry?.RecordEpisodeSummary(cumulativeEpisodeReward, false);
                BeginNewEpisode();
            }
        }

        private bool CheckExternalGameWinOrDeathSignals()
        {
            if (_sceneScanner != null)
            {
                foreach (var winPanel in _sceneScanner.discoveredWinUIPanels)
                {
                    if (winPanel != null && winPanel.activeInHierarchy)
                    {
                        winPanel.SetActive(false);
                        if (Time.timeScale == 0f) Time.timeScale = 1f;
                        HandleGoalReached(transform.position);
                        return true;
                    }
                }

                foreach (var losePanel in _sceneScanner.discoveredGameOverUIPanels)
                {
                    if (losePanel != null && losePanel.activeInHierarchy)
                    {
                        losePanel.SetActive(false);
                        if (Time.timeScale == 0f) Time.timeScale = 1f;
                        AddReward(hazardDeathPenalty);
                        UpdateRLPolicyOnTerminalEvent(hazardDeathPenalty, isSuccess: false);
                        _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.DeathSpike, _lastFramePosition);
                        _telemetry?.RecordEpisodeSummary(cumulativeEpisodeReward, false);
                        BeginNewEpisode();
                        return true;
                    }
                }
            }

            Vector2 currentPos = transform.position;
            if (!_justResetEpisode && _episodeTimer > 0.2f)
            {
                float jumpBackDist = Vector2.Distance(currentPos, _lastFramePosition);
                float distToSpawn = Vector2.Distance(currentPos, initialPlayerSpawnPosition);
                if (jumpBackDist > 3.5f && distToSpawn < 2.0f)
                {
                    AddReward(hazardDeathPenalty);
                    UpdateRLPolicyOnTerminalEvent(hazardDeathPenalty, isSuccess: false);
                    _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.DeathSpike, _lastFramePosition);
                    _telemetry?.RecordEpisodeSummary(cumulativeEpisodeReward, false);
                    BeginNewEpisode();
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 3-Aksiyonlu (0: Düşerek Geç/Zıplama, 1: Kısa Zıplama/Jump-Cut, 2: Tam Zıplama) RL Karar Motoru.
        /// </summary>
        private void ComputeRLPolicyCommand(out float targetVx, out bool jumpCommand, out bool jumpCutCommand)
        {
            PlatformerPhysicsConfig cfg = _controller.physicsConfig;
            Bounds charBounds = _controller.CharacterBounds;
            Vector2 pos = charBounds.center;
            PlatformNode currPlat = _controller.CurrentPlatform;
            PlatformNode nextPlat = GetNextTargetPlatform();

            bool isAutoRunnerWallBounce = (_controller.ActiveMechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly);

            float moveDir;
            if (isAutoRunnerWallBounce)
            {
                moveDir = _controller.CurrentMoveDirection;
            }
            else
            {
                moveDir = GetLevelProgressionSign(pos);
                if (nextPlat != null)
                {
                    float dxNext = nextPlat.TopCenter.x - pos.x;
                    if (Mathf.Abs(dxNext) > 0.4f)
                        moveDir = Mathf.Sign(dxNext);
                }
            }

            targetVx = moveDir * cfg.maxMoveSpeed;
            jumpCommand = false;
            jumpCutCommand = false;

            // A) KARAKTER HENÜZ YERE İNMEDİYSE VEYA HAVADAYSA
            if (!_controller.CanJump || currPlat == null)
            {
                if (isAutoRunnerWallBounce)
                    return;

                if (DetectHazardBelowInAir(charBounds, moveDir))
                {
                    targetVx = moveDir * cfg.maxMoveSpeed;
                    return;
                }

                if (nextPlat != null)
                {
                    float targetX = GetSafeLandingXOnPlatform(nextPlat, moveDir);
                    float dxToTarget = (targetX - pos.x) * moveDir;
                    targetVx = dxToTarget > 1.8f
                        ? moveDir * cfg.maxMoveSpeed
                        : Mathf.Clamp((targetX - pos.x) * 5.0f, -cfg.maxMoveSpeed, cfg.maxMoveSpeed);
                }
                return;
            }

            // B) KARAKTER PLATFORM ÜZERİNDEYSE
            string platId = currPlat.platformId;
            float edgeX = (moveDir > 0f) ? currPlat.TopRightCorner.x : currPlat.TopLeftCorner.x;
            float distToEdge = (edgeX - pos.x) * moveDir;

            // 1. Önümüzde aynı platform yüzeyinde diken/tuzak var mı?
            if (DetectSpikeOrTrapAheadOnSameLevel(charBounds, moveDir))
            {
                jumpCommand = true;
                return;
            }

            // 2. FinishGoal yüksekteyse (örn. SampleScene'de Ground (2) üzerinde y=3.99) hedefe parabolik zıpla
            if (ShouldJumpToReachGoalFlag(charBounds, moveDir, cfg))
            {
                jumpCommand = true;
                return;
            }

            // 3. Eğer son (Goal) platformdaysak ve FinishGoal aynı hizadaysa koşmaya devam et
            if (currPlat.isGoalPlatform)
            {
                Vector2 goalPos = GetGoalPosition();
                float dyGoal = goalPos.y - charBounds.max.y;
                if (dyGoal <= 0.35f && Mathf.Abs(goalPos.x - pos.x) < currPlat.WorldBounds.size.x + 1.5f)
                {
                    targetVx = Mathf.Clamp((goalPos.x - pos.x) * 5.0f, -cfg.maxMoveSpeed, cfg.maxMoveSpeed);
                    jumpCommand = false;
                    return;
                }
            }

            // 4. Önümüzde platformun hemen üstünde bir duvar/basamak varsa:
            if (DetectObstacleAheadClassified(charBounds, moveDir, cfg.MaxJumpHeight, out bool isTallReversalWall))
            {
                if (!isTallReversalWall)
                {
                    jumpCommand = true;
                }
                // Yüksek geri dönüş duvarıysa zıplama, çarpıp dönmesine izin ver
                return;
            }

            // 5. PLATFORM KENARINA GELİNDİĞİNDE 3-AKSİYONLU RL KARARI (0: Düşerek Geç, 1: Kısa Zıpla, 2: Tam Zıpla)
            float learnedMargin = GetLearnedTakeoffMargin(platId);
            float effectiveTakeoffThreshold = Mathf.Clamp(learnedMargin + (_episodeRandomOffset * 0.15f), -0.42f, 0.35f);

            if (distToEdge <= effectiveTakeoffThreshold)
            {
                int edgeStateKey = ComputeEdgeStateKey(currPlat, moveDir);
                float[] qVals = GetOrInitEdgeQValues(edgeStateKey, currPlat, nextPlat, moveDir, cfg);

                // Q-Tablosundan en yüksek değerli aksiyonu seç (0: Drop, 1: ShortJump, 2: FullJump)
                int bestAction = SelectActionFromQValues(qVals);
                RecordEdgeDecision(edgeStateKey, bestAction, platId, distToEdge);

                if (bestAction == (int)AgentJumpAction.NoJump_WalkOrDrop)
                {
                    // AKSİYON 0: Zıplama! Kenardan yürüyerek alt platforma serbest düşüş (Drop-Down) yap!
                    jumpCommand = false;
                    jumpCutCommand = false;
                }
                else if (bestAction == (int)AgentJumpAction.ShortJump_JumpCut)
                {
                    // AKSİYON 1: Kısa Zıplama (Jump-Cut: Duvardan sekip aynı platforma inmek veya yakın basamağa atlamak için)
                    jumpCommand = true;
                    jumpCutCommand = true;
                }
                else
                {
                    // AKSİYON 2: Tam Zıplama (Full Jump)
                    jumpCommand = true;
                    jumpCutCommand = false;
                }
            }
        }

        private int ComputeEdgeStateKey(PlatformNode currPlat, float moveDir)
        {
            int platIdx = currPlat != null ? (currPlat.sequenceIndex + 1) : 0;
            int dirBin = moveDir >= 0f ? 1 : 0;
            return (platIdx * 10) + dirBin;
        }

        /// <summary>
        /// Her (Platform, Yön) kenar durumu için 3 aksiyonlu Q-tablosunu [Q_drop, Q_shortJump, Q_fullJump] başlatır.
        /// Fiziksel kinematik öncül (Prior) ile başlar ve epizotlardaki ödül/cezalara göre güncellenir!
        /// </summary>
        private float[] GetOrInitEdgeQValues(int edgeStateKey, PlatformNode currPlat, PlatformNode nextPlat, float moveDir, PlatformerPhysicsConfig cfg)
        {
            if (_edgeQTable.TryGetValue(edgeStateKey, out float[] q))
                return q;

            q = new float[3] { 0.0f, 0.0f, 0.0f }; // [0: Drop, 1: ShortJump, 2: FullJump]

            if (currPlat != null && nextPlat != null)
            {
                float dxToNext = (nextPlat.WorldBounds.center.x - currPlat.WorldBounds.center.x) * moveDir;
                float dyToNext = nextPlat.TopY - currPlat.TopY;

                // DURUM 1: Sıradaki platform şu anki gidiş yönümüzün TERSİNDEYSE (dxToNext < 0)
                // Yani önce önümüzdeki Duvara (Wall) çarpıp yön değiştirmemiz ve tekrar bu platformun üzerine inmemiz gerekiyor!
                if (dxToNext < -0.2f && DetectReversalWallAcrossGap(currPlat, moveDir, out float gapToWall))
                {
                    if (gapToWall <= 0.15f)
                    {
                        // Duvar platforma bitişik: Zıplamadan yürüyüp çarp (Action 0)
                        q[0] = 1.2f;
                        q[1] = 0.2f;
                        q[2] = -0.5f;
                    }
                    else
                    {
                        // Duvar ile platform arasında küçük boşluk var (örn. Level1'de 0.55m - 1.15m):
                        // Tam zıplama (Action 2) platformu aşar, yürümek (Action 0) aşağı düşürür -> Kısa Zıplama (Action 1) en uygun!
                        q[1] = 1.5f; // ShortJump (JumpCut)
                        q[2] = -0.2f;
                        q[0] = -0.5f;
                    }
                }
                // DURUM 2: Sıradaki platform gidiş yönümüzde ve AŞAĞIDAYSA (Drop-Down: dy < -0.65m)
                else if (dxToNext > 0f && dyToNext < -0.65f)
                {
                    if (DoesFreeFallLandOnPlatform(currPlat, nextPlat, moveDir, cfg))
                    {
                        // Serbest düşüş (zıplamadan yürüme) doğrudan alt platformun üstüne iniyor!
                        q[0] = 1.6f; // Action 0: NoJump / Drop-Down
                        q[1] = 0.1f;
                        q[2] = -0.6f;
                    }
                    else
                    {
                        // Alt platform biraz daha uzakta: Kısa zıplama veya tam zıplama
                        q[1] = 1.0f;
                        q[2] = 0.8f;
                        q[0] = -0.2f;
                    }
                }
                // DURUM 3: Sıradaki platform aynı hizada veya YUKARIDAYSA (Climb / Gap Jump)
                else
                {
                    q[2] = 1.5f; // Action 2: Full Jump
                    q[1] = 0.2f;
                    q[0] = -0.8f;
                }
            }
            else
            {
                q[2] = 1.0f;
            }

            _edgeQTable[edgeStateKey] = q;
            learnedQStatesCount = _edgeQTable.Count;
            return q;
        }

        private int SelectActionFromQValues(float[] qVals)
        {
            // Epsilon-Greedy keşif: Küçük olasılıkla farklı bir aksiyon (Drop vs ShortJump vs FullJump) dene
            if (Random.value < currentEpsilon * 0.5f)
            {
                return Random.Range(0, 3);
            }

            int bestIdx = 0;
            float bestVal = qVals[0];
            for (int i = 1; i < qVals.Length; i++)
            {
                if (qVals[i] > bestVal)
                {
                    bestVal = qVals[i];
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        private void RecordEdgeDecision(int edgeStateKey, int chosenAction, string platId, float distToEdge)
        {
            if (_lastEdgeStateKey == edgeStateKey && _episodeDecisions.Count > 0)
                return;

            _lastEdgeStateKey = edgeStateKey;
            _lastChosenAction = chosenAction;
            _lastDecisionPlatformId = platId;
            _lastJumpDistToEdge = distToEdge;

            _episodeDecisions.Add(new EdgeDecisionRecord
            {
                edgeStateKey = edgeStateKey,
                chosenAction = chosenAction,
                platformId = platId,
                distToEdge = distToEdge
            });
        }

        private bool DetectReversalWallAcrossGap(PlatformNode currPlat, float moveDir, out float gapToWall)
        {
            gapToWall = 0f;
            if (_cachedHazards == null || currPlat == null) return false;

            float edgeX = (moveDir > 0f) ? currPlat.TopRightCorner.x : currPlat.TopLeftCorner.x;
            float bestGap = float.MaxValue;
            bool found = false;

            foreach (var hz in _cachedHazards)
            {
                if (hz == null || hz.zoneType != HazardType.CeilingObstacle) continue;
                Bounds wb = hz.WorldBounds;
                if (wb.max.y < currPlat.TopY + 0.5f || wb.min.y > currPlat.TopY + 2.0f) continue;

                float wallFaceX = (moveDir > 0f) ? wb.min.x : wb.max.x;
                float gap = (wallFaceX - edgeX) * moveDir;
                if (gap >= -0.3f && gap <= 2.5f && gap < bestGap)
                {
                    bestGap = Mathf.Max(0f, gap);
                    found = true;
                }
            }

            gapToWall = found ? bestGap : 0f;
            return found;
        }

        private bool DoesFreeFallLandOnPlatform(PlatformNode currPlat, PlatformNode nextPlat, float moveDir, PlatformerPhysicsConfig cfg)
        {
            if (currPlat == null || nextPlat == null) return false;

            float dropHeight = currPlat.TopY - nextPlat.TopY;
            if (dropHeight < 0.5f) return false;

            float tDrop = Mathf.Sqrt((2f * dropHeight) / cfg.EffectiveGravity);
            float horizTravel = cfg.maxMoveSpeed * tDrop;

            float edgeX = (moveDir > 0f) ? currPlat.TopRightCorner.x : currPlat.TopLeftCorner.x;
            float predictedLandingX = edgeX + moveDir * (horizTravel + (cfg.characterSize.x * 0.35f));

            Bounds nb = nextPlat.WorldBounds;
            return predictedLandingX >= (nb.min.x - 0.35f) && predictedLandingX <= (nb.max.x + 0.35f);
        }

        private float GetLearnedTakeoffMargin(string platId)
        {
            if (string.IsNullOrEmpty(platId)) return 0.12f;
            if (!_learnedTakeoffMarginByPlatform.TryGetValue(platId, out float margin))
            {
                margin = 0.14f;
                _learnedTakeoffMarginByPlatform[platId] = margin;
            }
            return margin;
        }

        /// <summary>
        /// Epizot sonunda (Ölüm veya Hedefe Ulaşma) 3-Aksiyonlu Q-Tablosunu ve Kalkış Ofsetini günceller.
        /// Eğer ajan bir platform kenarında yanlış aksiyon seçip (örn. düşmesi gerekirken zıplayıp veya tam tersi)
        /// öldüyse, seçtiği aksiyonun Q-değeri düşürülür ve bir sonraki epizotta otomatik olarak alternatif aksiyon seçilir!
        /// </summary>
        private void UpdateRLPolicyOnTerminalEvent(float terminalReward, bool isSuccess)
        {
            if (_episodeDecisions.Count > 0)
            {
                // Son kararı doğrudan ödüllendir veya cezalandır
                EdgeDecisionRecord lastRec = _episodeDecisions[_episodeDecisions.Count - 1];
                if (_edgeQTable.TryGetValue(lastRec.edgeStateKey, out float[] lastQ))
                {
                    lastQ[lastRec.chosenAction] += learningRateAlpha * (terminalReward - lastQ[lastRec.chosenAction]);
                }

                // Önceki kararlara iz (Eligibility Trace) yayılımı
                float runningReturn = terminalReward * discountFactorGamma;
                for (int i = _episodeDecisions.Count - 2; i >= Mathf.Max(0, _episodeDecisions.Count - 6); i--)
                {
                    EdgeDecisionRecord rec = _episodeDecisions[i];
                    if (_edgeQTable.TryGetValue(rec.edgeStateKey, out float[] q))
                    {
                        if (isSuccess)
                            q[rec.chosenAction] += (learningRateAlpha * 0.5f) * (runningReturn - q[rec.chosenAction]);
                    }
                    runningReturn *= discountFactorGamma;
                }
            }

            if (!isSuccess && !string.IsNullOrEmpty(_lastDecisionPlatformId) && _lastChosenAction == (int)AgentJumpAction.FullJump)
            {
                float currentMargin = GetLearnedTakeoffMargin(_lastDecisionPlatformId);
                float updatedMargin = Mathf.Clamp(currentMargin - 0.25f, -0.36f, 0.35f);
                _learnedTakeoffMarginByPlatform[_lastDecisionPlatformId] = updatedMargin;
            }
        }

        private bool ShouldJumpToReachGoalFlag(Bounds charBounds, float moveDir, PlatformerPhysicsConfig cfg)
        {
            if (_goalHazardZone == null) return false;
            Bounds goalBounds = _goalHazardZone.WorldBounds;

            float dy = goalBounds.min.y - charBounds.max.y;
            float dxInDir = (goalBounds.center.x - charBounds.center.x) * moveDir;

            if (dy > 0.15f && dy <= cfg.MaxJumpHeight + 0.5f)
            {
                float idealHorizDist = cfg.maxMoveSpeed * cfg.TimeToApex;
                if (dxInDir >= -0.2f && dxInDir <= idealHorizDist + 0.35f)
                {
                    return true;
                }
            }
            return false;
        }

        private bool DetectObstacleAheadClassified(Bounds charBounds, float moveDir, float maxJumpHeight, out bool isTallReversalWall)
        {
            isTallReversalWall = false;
            float checkDist = 0.55f;
            float frontX = charBounds.center.x + moveDir * (charBounds.extents.x + 0.04f);

            Vector2 lowOrigin = new Vector2(frontX, charBounds.min.y + 0.20f);
            Vector2 midOrigin = new Vector2(frontX, charBounds.center.y);
            Vector2 highOrigin = new Vector2(frontX, charBounds.min.y + maxJumpHeight * 0.90f);

            bool hitLowOrMid = false;
            RaycastHit2D[] lowHits = Physics2D.RaycastAll(lowOrigin, new Vector2(moveDir, 0f), checkDist);
            foreach (var h in lowHits)
            {
                if (IsSolidObstacleHit(h)) { hitLowOrMid = true; break; }
            }

            if (!hitLowOrMid)
            {
                RaycastHit2D[] midHits = Physics2D.RaycastAll(midOrigin, new Vector2(moveDir, 0f), checkDist);
                foreach (var h in midHits)
                {
                    if (IsSolidObstacleHit(h)) { hitLowOrMid = true; break; }
                }
            }

            if (!hitLowOrMid) return false;

            RaycastHit2D[] highHits = Physics2D.RaycastAll(highOrigin, new Vector2(moveDir, 0f), checkDist);
            foreach (var h in highHits)
            {
                if (IsSolidObstacleHit(h))
                {
                    isTallReversalWall = true;
                    break;
                }
            }

            return true;
        }

        private bool DetectSpikeOrTrapAheadOnSameLevel(Bounds charBounds, float moveDir)
        {
            float lookAheadDist = Mathf.Clamp(1.20f + (_episodeRandomOffset * 0.3f), 0.70f, 1.55f);
            Vector2 pos = charBounds.center;

            if (_cachedHazards != null)
            {
                foreach (var hz in _cachedHazards)
                {
                    if (hz == null || hz.zoneType != HazardType.SpikeTrap) continue;
                    Bounds hb = hz.WorldBounds;

                    if (hb.size.x < 5.0f)
                    {
                        float nearestEdgeX = (moveDir > 0f) ? hb.min.x : hb.max.x;
                        float dx = (nearestEdgeX - pos.x) * moveDir;
                        float dy = hb.center.y - charBounds.min.y;

                        if (dx > -0.15f && dx <= lookAheadDist && dy >= -0.45f && dy <= 1.45f)
                        {
                            return true;
                        }
                    }
                }
            }

            Vector2 footOrigin = new Vector2(pos.x + moveDir * (charBounds.extents.x + 0.05f), charBounds.min.y + 0.15f);
            RaycastHit2D[] hits = Physics2D.RaycastAll(footOrigin, new Vector2(moveDir, 0f), lookAheadDist);
            foreach (var hit in hits)
            {
                if (hit.collider == null || hit.collider.gameObject == gameObject || hit.collider.transform.IsChildOf(transform))
                    continue;
                HazardZone hz = hit.collider.GetComponent<HazardZone>();
                if (hz != null && hz.zoneType == HazardType.SpikeTrap)
                    return true;
            }

            return false;
        }

        private bool IsSolidObstacleHit(RaycastHit2D hit)
        {
            if (hit.collider == null || hit.collider.isTrigger) return false;
            if (hit.collider.gameObject == gameObject || hit.collider.transform.IsChildOf(transform)) return false;

            HazardZone hz = hit.collider.GetComponent<HazardZone>();
            if (hz != null && hz.zoneType == HazardType.GoalFlag) return false;

            return Mathf.Abs(hit.normal.x) > 0.55f;
        }

        private bool DetectHazardBelowInAir(Bounds charBounds, float moveDir)
        {
            Vector2 footProbe = new Vector2(charBounds.center.x + moveDir * 0.25f, charBounds.min.y);
            RaycastHit2D[] hits = Physics2D.RaycastAll(footProbe, Vector2.down, 2.2f);
            foreach (var hit in hits)
            {
                if (hit.collider == null) continue;
                HazardZone hz = hit.collider.GetComponent<HazardZone>();
                if (hz != null && hz.zoneType == HazardType.SpikeTrap)
                    return true;
            }
            return false;
        }

        private float GetSafeLandingXOnPlatform(PlatformNode plat, float moveDir)
        {
            Bounds pb = plat.WorldBounds;
            if (_cachedHazards != null)
            {
                foreach (var hz in _cachedHazards)
                {
                    if (hz == null || hz.zoneType != HazardType.SpikeTrap) continue;
                    Bounds hb = hz.WorldBounds;

                    if (hb.size.x < 5.0f && hb.center.x >= pb.min.x && hb.center.x <= pb.max.x && Mathf.Abs(hb.min.y - pb.max.y) < 0.8f)
                    {
                        if (moveDir >= 0f)
                            return Mathf.Lerp(plat.TopLeftCorner.x + 0.5f, hb.min.x - 0.55f, 0.5f);
                        else
                            return Mathf.Lerp(plat.TopRightCorner.x - 0.5f, hb.max.x + 0.55f, 0.5f);
                    }
                }
            }

            if (moveDir >= 0f)
                return Mathf.Min(plat.TopCenter.x, plat.TopLeftCorner.x + 1.2f);
            else
                return Mathf.Max(plat.TopCenter.x, plat.TopRightCorner.x - 1.2f);
        }

        public void AddReward(float r)
        {
            cumulativeEpisodeReward += r;
        }

        private void HandleJumpExecuted(Vector2 pos)
        {
            if (!_controller.isAutonomousMode) return;
            _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.JumpTakeoff, pos);
        }

        private void HandleNewPlatformLanded(PlatformNode plat)
        {
            if (!_controller.isAutonomousMode) return;
            _lastEdgeStateKey = -1;

            if (plat != null && !_visitedPlatformsInEpisode.Contains(plat.platformId))
            {
                _visitedPlatformsInEpisode.Add(plat.platformId);
                AddReward(newPlatformBonus);

                // Yeni platforma başarılı inişte son kenar kararını (Drop, ShortJump veya FullJump) ödüllendir!
                if (_episodeDecisions.Count > 0)
                {
                    EdgeDecisionRecord lastRec = _episodeDecisions[_episodeDecisions.Count - 1];
                    if (_edgeQTable.TryGetValue(lastRec.edgeStateKey, out float[] q))
                    {
                        q[lastRec.chosenAction] += learningRateAlpha * (1.5f - q[lastRec.chosenAction]);
                    }
                }

                if (!string.IsNullOrEmpty(_lastDecisionPlatformId) && _lastChosenAction == (int)AgentJumpAction.FullJump)
                {
                    _learnedTakeoffMarginByPlatform[_lastDecisionPlatformId] = _lastJumpDistToEdge;
                }

                _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.PlatformLanded, transform.position, plat.platformId);
            }
        }

        private void HandleHazardTriggered(HazardType type, Vector2 pos)
        {
            if (!_controller.isAutonomousMode) return;
            AddReward(hazardDeathPenalty);
            UpdateRLPolicyOnTerminalEvent(hazardDeathPenalty, isSuccess: false);
            TelemetryEventType tType = (type == HazardType.SpikeTrap) ? TelemetryEventType.DeathSpike : TelemetryEventType.FallAbyss;
            _telemetry?.RecordEvent(currentEpisodeIndex, tType, pos);
            _telemetry?.RecordEpisodeSummary(cumulativeEpisodeReward, false);
            BeginNewEpisode();
        }

        private void HandleGoalReached(Vector2 pos)
        {
            if (!_controller.isAutonomousMode) return;
            AddReward(goalReachedReward);
            UpdateRLPolicyOnTerminalEvent(goalReachedReward, isSuccess: true);
            _telemetry?.RecordEvent(currentEpisodeIndex, TelemetryEventType.GoalReached, pos);
            _telemetry?.RecordEpisodeSummary(cumulativeEpisodeReward, true);
            BeginNewEpisode();
        }

        private float GetLevelProgressionSign(Vector2 refPos)
        {
            Vector2 goalPos = GetGoalPosition();
            return (goalPos.x >= refPos.x - 1.0f) ? 1.0f : -1.0f;
        }

        private PlatformNode GetNextTargetPlatform()
        {
            if (_orderedPlatforms == null || _orderedPlatforms.Length == 0) return null;

            PlatformNode curr = _controller.CurrentPlatform;
            if (curr != null)
            {
                for (int i = 0; i < _orderedPlatforms.Length - 1; i++)
                {
                    if (_orderedPlatforms[i] == curr)
                        return _orderedPlatforms[i + 1];
                }
            }

            float agentX = transform.position.x;
            float dirSign = _controller.CurrentMoveDirection;
            foreach (var p in _orderedPlatforms)
            {
                if (p == null) continue;
                if (dirSign >= 0f && p.TopLeftCorner.x > agentX - 0.2f)
                    return p;
                if (dirSign < 0f && p.TopRightCorner.x < agentX + 0.2f)
                    return p;
            }
            return _orderedPlatforms[_orderedPlatforms.Length - 1];
        }

        private Vector2 GetGoalPosition()
        {
            if (_goalHazardZone != null)
            {
                return _goalHazardZone.WorldBounds.center;
            }

            if (_orderedPlatforms != null && _orderedPlatforms.Length > 0)
            {
                PlatformNode last = _orderedPlatforms[_orderedPlatforms.Length - 1];
                if (last != null) return last.TopCenter;
            }
            return new Vector2(transform.position.x + 25f, transform.position.y);
        }

        private float ComputeDistanceToGoal()
        {
            return Vector2.Distance(transform.position, GetGoalPosition());
        }
    }
}
