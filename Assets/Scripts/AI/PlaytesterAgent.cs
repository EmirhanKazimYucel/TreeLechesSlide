using System;
using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;
using PlaytesterAI.Core;
using PlaytesterAI.Analytics;
using PlaytesterAI.Environment;

namespace PlaytesterAI.AI
{
    /// <summary>Bir epizodun nasıl bittiği.</summary>
    public enum EpisodeOutcome
    {
        Goal = 0,
        SpikeDeath = 1,
        AbyssFall = 2,
        OutOfCamera = 3,
        Stuck = 4,
        Timeout = 5
    }

    /// <summary>Bir epizodun özeti (değerlendirme koşucusu ve telemetri için).</summary>
    public struct EpisodeResult
    {
        public int episodeIndex;
        public EpisodeOutcome outcome;
        public float reward;
        public float simulatedSeconds;
        public int furthestPlatformIndex;
        public int platformCount;
        public int stage;
        public Vector2 endPosition;
        /// <summary>Prosedürel seviyelerde seviye tohumu (gerçek sahnelerde -1).</summary>
        public int levelSeed;
    }

    /// <summary>
    /// Evrensel otonom playtester ajanı — Unity ML-Agents <see cref="Agent"/> sınıfından türetilmiştir.
    ///
    /// İki davranış (behavior) tanımlıdır:
    ///  • <c>PlaytesterJumpOnly</c>  : otomatik koşan / duvardan seken oyunlar. 1 ayrık dal × 3 aksiyon
    ///    {0: zıplama yok (yürü/düş), 1: kısa zıplama (jump-cut), 2: tam zıplama}.
    ///  • <c>PlaytesterPlatformer</c>: A/D + W/Space kontrollü oyunlar. 2 ayrık dal:
    ///    yatay {0: sol, 1: dur, 2: sağ} × zıplama {0, 1, 2}.
    ///
    /// Gözlem: 57 boyutlu vektör (öz durum, fizik tanımlayıcıları, mevcut/sonraki iki platformun göreli geometrisi,
    /// analitik erişim payı, hedef yönü, en yakın diken, zemin sondaları ve 12 ışın). Uzunluklar karakterin
    /// zıplama menzili (R) ve yüksekliğiyle (h_max) normalize edildiğinden farklı fiziğe sahip oyunlara aktarılabilir.
    ///
    /// Ödül: hedef +1, ölüm −1, takılma −0.5, yeni platform ilerlemesi toplam +0.5, adım başına küçük zaman cezası
    /// ve potansiyel farkı biçiminde mesafe şekillendirmesi (gamma yok, hedef değişiminde fark atlanır; politika değişmezliği garanti değildir).
    /// </summary>
    [RequireComponent(typeof(PlatformerController2D))]
    public class PlaytesterAgent : Agent
    {
        public const string AutoRunSessionKey = "PlaytesterAI_AutonomousRunRequested";
        public const string BehaviorJumpOnly = "PlaytesterJumpOnly";
        public const string BehaviorPlatformer = "PlaytesterPlatformer";
        public const int ObservationSize = 57;
        public const int RayCount = 12;
        public const int DefaultDecisionPeriod = 2;

        [Header("Bağlam")]
        public PlaytesterLevelContext levelContext;
        public TrainingArena arena;
        [Tooltip("True ise Awake'te otonom mod açılır (eğitim arenaları ve değerlendirme koşucusu).")]
        public bool activateOnAwake = false;

        [Header("Algılayıcılar")]
        public float raycastRange = 10f;

        [Header("Ödül Katsayıları")]
        public float goalReward = 1.0f;
        public float deathPenalty = -1.0f;
        public float stuckPenalty = -0.5f;
        public float progressRewardTotal = 0.5f;
        public float timePenaltyPerStep = 0.0003f;
        [Tooltip("Sadece-zıplama modunda potansiyel tabanlı şekillendirme ağırlığı (geri dönüşlü bölümlerde mesafe yanıltıcı olabildiğinden küçük).")]
        public float shapingWeight = 0.02f;
        [Tooltip("Yatay kontrollü (platformer) modda potansiyel tabanlı şekillendirme ağırlığı. 9 aksiyonlu uzayda keşfi hızlandırır.")]
        public float shapingWeightPlatformer = 0.25f;

        [Header("Epizot")]
        public float maxEpisodeSeconds = 30f;
        public float stuckTimeoutSeconds = 8f;
        [Tooltip("Grafiksiz çalışmada kamera-dışı ölüm kuralı için kullanılan en-boy oranı.")]
        public float referenceAspect = 16f / 9f;
        public float shortJumpHoldSeconds = 0.10f;

        [Header("Eğitim (Alan Rastgeleleştirme)")]
        public bool randomizePhysics = false;

        [Header("Karşılaştırma")]
        [Tooltip("True ise Heuristic() kural tabanlı politika yerine düzgün dağılımlı rastgele aksiyon üretir (taban çizgisi).")]
        public bool randomPolicy = false;

        [Header("İzleme (Salt Okunur)")]
        public int episodeIndex;
        public float lastEpisodeReward;
        public EpisodeOutcome lastOutcome;
        public int furthestPlatformIndex;
        public float[] lastObservation = new float[ObservationSize];

        public event Action<EpisodeResult> EpisodeFinished;

        private PlatformerController2D _controller;
        private TelemetryLogger _telemetry;
        private bool _initialized;
        private float _episodeTimer;
        private float _stuckTimer;
        private float _bestGoalDistance;
        private float _shortJumpCutTimer = -1f;
        private float _prevPotential;
        private int _potentialTargetIndex = -2;
        private bool _hasPendingTerminal;
        private EpisodeOutcome _pendingOutcome;
        private Vector2 _pendingPosition;
        private int _stage;
        private float _telemetrySampleTimer;
        private int _transitionFromIndex = -1;
        private bool _wasGrounded;
        private int _lastHorizontal = PlaytesterHeuristicPolicy.MoveStop;

        /// <summary>
        /// Egosentrik çerçeve: +1 = ileri yön dünyada sağ, -1 = sol. Tüm yatay gözlemler bu çerçeveye göre aynalanır;
        /// standart mekanikte yatay eylem de (sol/dur/sağ yerine geri/dur/ileri) bu çerçevede yorumlanır.
        /// Böylece politika sağa ve sola ilerleyen bölümleri aynı şekilde görür.
        /// </summary>
        public float EgoFrame => _frame;
        private float _frame = 1f;
        private int _lastJump = PlaytesterHeuristicPolicy.JumpNone;

        private readonly RaycastHit2D[] _rayHits = new RaycastHit2D[12];

        public PlatformerController2D Controller => _controller != null ? _controller : (_controller = GetComponent<PlatformerController2D>());
        public bool IsJumpOnly => Controller.ActiveMechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly;
        public int CurrentStage => _stage;
        public TelemetryLogger Telemetry { get => _telemetry; set => _telemetry = value; }

        // ------------------------------------------------------------------------------------------------------
        // Kurulum
        // ------------------------------------------------------------------------------------------------------

        protected override void Awake()
        {
            base.Awake();
            _controller = GetComponent<PlatformerController2D>();

            bool autoRun = activateOnAwake;
#if UNITY_EDITOR
            autoRun |= UnityEditor.SessionState.GetBool(AutoRunSessionKey, false);
#endif
            // Normal Play'de (oyuncu kontrolü) ajan hiç başlatılmaz: oyunun kendi script'leri çalışır.
            if (!autoRun)
            {
                enabled = false;
                return;
            }
            PrepareForAutonomousRun();
        }

        /// <summary>Ajanın davranış parametrelerini mekaniğe göre ayarlar ve otonom modu açar.</summary>
        public void PrepareForAutonomousRun()
        {
            if (levelContext == null) levelContext = GetComponentInParent<PlaytesterLevelContext>();
            if (levelContext == null) levelContext = PlaytesterSceneQuery.FindOne<PlaytesterLevelContext>();
            if (_telemetry == null && arena == null) _telemetry = PlaytesterSceneQuery.FindOne<TelemetryLogger>();

            MaxStep = 0; // Zaman aşımı ajan tarafından yönetilir (EpisodeInterrupted).
            Controller.SetAutonomous(true);

            BehaviorParameters bp = GetComponent<BehaviorParameters>();
            if (bp != null) ConfigureBehaviorParameters(bp, Controller.ActiveMechanic);
            DecisionRequester dr = GetComponent<DecisionRequester>();
            if (dr == null) dr = gameObject.AddComponent<DecisionRequester>();
            dr.DecisionPeriod = DefaultDecisionPeriod;
            dr.TakeActionsBetweenDecisions = true;

            // Gerçek oyun sahnesinde: oyunun kendi ölüm/bitiş scriptleri (SceneManager.LoadScene vb.) sahneyi
            // yeniden yükleyerek epizot ve telemetri durumunu silmesin. Ölüm/bitişi ajan kendisi algılar.
            if (arena == null)
            {
                UniversalSceneScanner scanner = PlaytesterSceneQuery.FindOne<UniversalSceneScanner>();
                if (scanner != null) scanner.SetExternalSceneReloadTriggersActive(false);
            }
        }

        public static void ConfigureBehaviorParameters(BehaviorParameters bp, PlayerControlMechanic mechanic)
        {
            bool jumpOnly = mechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly;
            bp.BehaviorName = jumpOnly ? BehaviorJumpOnly : BehaviorPlatformer;
            bp.BrainParameters.VectorObservationSize = ObservationSize;
            bp.BrainParameters.NumStackedVectorObservations = 1;
            bp.BrainParameters.ActionSpec = jumpOnly ? ActionSpec.MakeDiscrete(3) : ActionSpec.MakeDiscrete(3, 3);
            bp.UseChildSensors = false;
        }

        public override void Initialize()
        {
            _controller = GetComponent<PlatformerController2D>();
            _controller.OnNewPlatformLanded += HandlePlatformLanded;
            _controller.OnHazardTriggered += HandleHazard;
            _controller.OnGoalReached += HandleGoal;
            _controller.OnJumpExecuted += HandleJump;
            _initialized = true;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            if (_controller != null && _initialized)
            {
                _controller.OnNewPlatformLanded -= HandlePlatformLanded;
                _controller.OnHazardTriggered -= HandleHazard;
                _controller.OnGoalReached -= HandleGoal;
                _controller.OnJumpExecuted -= HandleJump;
                _initialized = false;
            }
        }

        // ------------------------------------------------------------------------------------------------------
        // Epizot
        // ------------------------------------------------------------------------------------------------------

        public override void OnEpisodeBegin()
        {
            if (!Controller.isAutonomousMode) return;

            Vector3 spawn;
            float initialDir = 1f;
            if (arena != null)
            {
                if (randomizePhysics) RandomizePhysics(arena.Random);
                arena.PrepareEpisode(this, out spawn, out initialDir, out _stage);
            }
            else
            {
                if (levelContext != null) levelContext.Refresh();
                spawn = levelContext != null ? levelContext.SpawnPosition : transform.position;
                _stage = -1;
            }

            Controller.ResetToSpawn(spawn, initialDir);
            _frame = initialDir >= 0f ? 1f : -1f;
            episodeIndex++;
            _episodeTimer = 0f;
            _stuckTimer = 0f;
            _shortJumpCutTimer = -1f;
            _hasPendingTerminal = false;
            furthestPlatformIndex = 0;
            _potentialTargetIndex = -2;
            _telemetrySampleTimer = 0f;
            _transitionFromIndex = -1;
            _wasGrounded = false;
            _bestGoalDistance = levelContext != null ? Vector2.Distance(spawn, levelContext.GoalPosition) : 0f;
        }

        private void RandomizePhysics(System.Random rng)
        {
            PlatformerPhysicsConfig cfg = Controller.physicsConfig;
            cfg.maxMoveSpeed = Lerp(rng, 4.0f, 7.0f);
            cfg.jumpVelocity = Lerp(rng, 12.0f, 16.5f);
            cfg.gravityScale = Lerp(rng, 2.5f, 3.5f);
            cfg.coyoteTime = Lerp(rng, 0.08f, 0.18f);
            cfg.jumpCutMultiplier = 0.5f;
            Controller.ApplyPhysicsParameters();
        }

        private static float Lerp(System.Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);

        // ------------------------------------------------------------------------------------------------------
        // Gözlem
        // ------------------------------------------------------------------------------------------------------

        public override void CollectObservations(VectorSensor sensor)
        {
            BuildObservation(lastObservation);
            for (int i = 0; i < ObservationSize; i++) sensor.AddObservation(lastObservation[i]);
        }

        /// <summary>57 boyutlu gözlem vektörünü doldurur (ajan dışında da test/analiz için kullanılabilir).</summary>
        public void BuildObservation(float[] o)
        {
            Array.Clear(o, 0, o.Length);
            PlatformerController2D c = Controller;
            PlatformerPhysicsConfig cfg = c.physicsConfig;
            PlaytesterLevelContext ctx = levelContext;
            float reach = Mathf.Max(0.5f, cfg.MaxFlatHorizontalReach);
            float hMax = Mathf.Max(0.3f, cfg.MaxJumpHeight);
            Bounds cb = c.CharacterBounds;
            Vector2 pos = cb.center;
            float feetY = cb.min.y;
            float moveDir = c.CurrentMoveDirection >= 0f ? 1f : -1f;
            UpdateEgoFrame(ctx, pos, moveDir);
            float dir = _frame;   // tüm yatay büyüklükler bu çerçevede ifade edilir
            Vector2 vel = c.Velocity;

            // Öz durum (0-7)
            o[0] = Mathf.Clamp(dir * vel.x / Mathf.Max(0.1f, cfg.maxMoveSpeed), -1f, 1f);
            o[1] = Mathf.Clamp(vel.y / Mathf.Max(0.1f, cfg.jumpVelocity), -1.5f, 1.5f);
            o[2] = c.IsGrounded ? 1f : 0f;
            o[3] = c.CanJump ? 1f : 0f;
            o[4] = cfg.coyoteTime > 0f ? Mathf.Clamp01(c.CoyoteTimeRemaining / cfg.coyoteTime) : 0f;
            o[5] = moveDir * dir;   // +1: karakter ileri yöne bakıyor
            o[6] = IsJumpOnly ? 1f : 0f;
            o[7] = _shortJumpCutTimer > 0f ? 1f : 0f;

            // Fizik tanımlayıcıları (8-10)
            o[8] = cfg.maxMoveSpeed / 10f;
            o[9] = cfg.jumpVelocity / 20f;
            o[10] = cfg.EffectiveGravity / 40f;

            if (ctx == null) { RaysAndProbes(o, pos, feetY, dir, cb); return; }

            // Mevcut platform (11-13)
            PlatformNode cur = c.CurrentPlatform;
            int curIdx = ctx.IndexOf(cur);
            if (cur != null)
            {
                float front = dir > 0f ? cur.TopRightCorner.x : cur.TopLeftCorner.x;
                float back = dir > 0f ? cur.TopLeftCorner.x : cur.TopRightCorner.x;
                o[11] = Mathf.Clamp(dir * (front - pos.x) / reach, -1f, 1f);   // ön kenar
                o[12] = Mathf.Clamp(dir * (back - pos.x) / reach, -1f, 1f);    // arka kenar
                o[13] = c.IsGrounded ? 1f : 0f;
            }

            // Sonraki iki platform (14-21)
            PlatformNode n1 = curIdx >= 0 ? ctx.GetPlatform(curIdx + 1) : PlaytesterHeuristicPolicy.NearestPlatformAhead(ctx, pos, dir);
            int n1Idx = ctx.IndexOf(n1);
            PlatformNode n2 = n1Idx >= 0 ? ctx.GetPlatform(n1Idx + 1) : null;
            WritePlatform(o, 14, n1, pos, feetY, reach, hMax, dir);
            WritePlatform(o, 18, n2, pos, feetY, reach, hMax, dir);

            // Analitik erişim payı (22-23)
            if (cur != null && n1 != null)
            {
                bool rightward = n1.WorldBounds.center.x >= cur.WorldBounds.center.x;
                float gap = rightward ? n1.TopLeftCorner.x - cur.TopRightCorner.x : cur.TopLeftCorner.x - n1.TopRightCorner.x;
                gap = Mathf.Max(0f, gap);
                float R = cfg.EvaluateMaxEffectiveReachAtHeight(n1.TopY - cur.TopY);
                o[22] = R > 0f ? Mathf.Clamp((R - gap) / reach, -1f, 1f) : -1f;
                o[23] = (R > 0f && gap <= R) ? 1f : 0f;
            }

            // Hedef (24-25)
            Vector2 goal = ctx.GoalPosition;
            o[24] = Mathf.Clamp(dir * (goal.x - pos.x) / (3f * reach), -1f, 1f);
            o[25] = Mathf.Clamp((goal.y - pos.y) / (3f * hMax), -1f, 1f);

            // En yakın diken (gidiş yönünde, 26-28)
            float bestDx = float.MaxValue;
            Vector2 bestSpike = Vector2.zero;
            if (ctx.hazards != null)
            {
                foreach (var hz in ctx.hazards)
                {
                    if (hz == null || hz.zoneType != HazardType.SpikeTrap) continue;
                    Bounds hb = hz.WorldBounds;
                    float near = dir > 0f ? hb.min.x : hb.max.x;
                    float dx = (near - pos.x) * dir;
                    if (dx < -0.5f || dx > 2f * reach) continue;
                    if (Mathf.Abs(hb.center.y - feetY) > 2f * hMax) continue;
                    if (dx < bestDx) { bestDx = dx; bestSpike = new Vector2(dx, hb.max.y - feetY); }
                }
            }
            if (bestDx < float.MaxValue)
            {
                o[26] = Mathf.Clamp(bestSpike.x / reach, -1f, 1f);
                o[27] = Mathf.Clamp(bestSpike.y / hMax, -1f, 1f);
                o[28] = 1f;
            }

            RaysAndProbes(o, pos, feetY, dir, cb);
        }

        /// <summary>
        /// Çerçeve yalnızca karakter bilinen bir platformun üzerindeyken güncellenir (havada sabit kalır):
        /// sadece-zıplama mekaniğinde karakterin gerçek gidiş yönü; standart mekanikte sıradaki platformun yönü,
        /// o yoksa hedefin yönü.
        /// </summary>
        private void UpdateEgoFrame(PlaytesterLevelContext ctx, Vector2 pos, float moveDir)
        {
            if (IsJumpOnly) { _frame = moveDir; return; }
            if (ctx == null || !Controller.IsGrounded) return;
            PlatformNode cur = Controller.CurrentPlatform;
            int idx = ctx.IndexOf(cur);
            PlatformNode next = idx >= 0 ? ctx.GetPlatform(idx + 1) : null;
            if (cur != null && next != null)
            {
                float d = next.WorldBounds.center.x - cur.WorldBounds.center.x;
                if (Mathf.Abs(d) > 0.05f) { _frame = Mathf.Sign(d); return; }
            }
            float g = ctx.GoalPosition.x - pos.x;
            if (Mathf.Abs(g) > 0.5f) _frame = Mathf.Sign(g);
        }

        private static void WritePlatform(float[] o, int k, PlatformNode p, Vector2 pos, float feetY, float reach, float hMax, float dir)
        {
            if (p == null) return;
            float nearEdge = dir > 0f ? p.TopLeftCorner.x : p.TopRightCorner.x;
            float farEdge = dir > 0f ? p.TopRightCorner.x : p.TopLeftCorner.x;
            o[k] = Mathf.Clamp(dir * (nearEdge - pos.x) / reach, -2f, 2f);
            o[k + 1] = Mathf.Clamp(dir * (farEdge - pos.x) / reach, -2f, 2f);
            o[k + 2] = Mathf.Clamp((p.TopY - feetY) / hMax, -2f, 2f);
            o[k + 3] = 1f;
        }

        private static readonly float[] ProbeOffsets = { 0.6f, 1.2f, 2.4f, 3.6f };

        private void RaysAndProbes(float[] o, Vector2 pos, float feetY, float dir, Bounds cb)
        {
            ContactFilter2D filter = ContactFilter2D.noFilter;

            // Zemin sondaları (29-32): ileride zemine olan derinlik; diken = -1, boşluk = 1.
            for (int i = 0; i < ProbeOffsets.Length; i++)
            {
                Vector2 origin = new Vector2(pos.x + dir * ProbeOffsets[i], feetY + 0.3f);
                o[29 + i] = ProbeDepth(origin, filter, feetY);
            }

            // 12 ışın (33-56): mesafe ve tür (diken -1, hedef +1, katı 0.5, yok 0). Gidiş yönüne göre aynalanır.
            for (int r = 0; r < RayCount; r++)
            {
                float ang = r * (360f / RayCount) * Mathf.Deg2Rad;
                Vector2 rd = new Vector2(Mathf.Cos(ang) * dir, Mathf.Sin(ang));
                int baseIdx = 33 + r * 2;
                o[baseIdx] = 1f;
                o[baseIdx + 1] = 0f;
                int n = Physics2D.Raycast(pos, rd, filter, _rayHits, raycastRange);
                float best = float.MaxValue;
                float type = 0f;
                for (int h = 0; h < n; h++)
                {
                    RaycastHit2D hit = _rayHits[h];
                    if (!IsRelevantHit(hit.collider, out float t)) continue;
                    if (hit.distance < best) { best = hit.distance; type = t; }
                }
                if (best < float.MaxValue)
                {
                    o[baseIdx] = best / raycastRange;
                    o[baseIdx + 1] = type;
                }
            }
        }

        private float ProbeDepth(Vector2 origin, ContactFilter2D filter, float feetY)
        {
            int n = Physics2D.Raycast(origin, Vector2.down, filter, _rayHits, 8f);
            float best = float.MaxValue;
            float type = 0f;
            for (int h = 0; h < n; h++)
            {
                RaycastHit2D hit = _rayHits[h];
                if (!IsRelevantHit(hit.collider, out float t)) continue;
                if (t > 0.9f) continue; // hedef tetikleyicisi zemin değildir
                if (hit.distance < best) { best = hit.distance; type = t; }
            }
            if (best == float.MaxValue) return 1f;
            if (type < 0f) return -1f;
            return Mathf.Clamp01((best - 0.3f) / 6f);
        }

        private bool IsRelevantHit(Collider2D col, out float type)
        {
            type = 0.5f;
            if (col == null) return false;
            if (col.gameObject == gameObject || col.transform.IsChildOf(transform)) return false;
            HazardZone hz = col.GetComponent<HazardZone>();
            if (hz != null)
            {
                if (hz.zoneType == HazardType.AbyssKillZone) return false;
                if (hz.zoneType == HazardType.SpikeTrap) { type = -1f; return true; }
                if (hz.zoneType == HazardType.GoalFlag) { type = 1f; return true; }
            }
            if (col.isTrigger) return false; // sanal platform düğümleri vb.
            return true;
        }

        // ------------------------------------------------------------------------------------------------------
        // Aksiyon
        // ------------------------------------------------------------------------------------------------------

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (!Controller.isAutonomousMode) return;

            var d = actions.DiscreteActions;
            int horizontal, jump;
            if (IsJumpOnly)
            {
                horizontal = PlaytesterHeuristicPolicy.MoveStop;
                jump = d.Length > 0 ? d[0] : 0;
            }
            else
            {
                horizontal = MirrorHorizontal(d.Length > 0 ? d[0] : PlaytesterHeuristicPolicy.MoveStop);   // geri/dur/ileri → dünya
                jump = d.Length > 1 ? d[1] : 0;
            }
            _lastHorizontal = horizontal;
            _lastJump = jump;
            StepEnvironment(horizontal, jump);
        }

        /// <summary>Çerçeve sola bakıyorsa sol ve sağ eylemlerini değiştirir (kendi tersidir).</summary>
        private int MirrorHorizontal(int h)
        {
            if (_frame >= 0f || h == PlaytesterHeuristicPolicy.MoveStop) return h;
            return h == PlaytesterHeuristicPolicy.MoveLeft ? PlaytesterHeuristicPolicy.MoveRight : PlaytesterHeuristicPolicy.MoveLeft;
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            int h, j;
            if (randomPolicy)
            {
                h = UnityEngine.Random.Range(0, 3);
                j = UnityEngine.Random.Range(0, 3);
            }
            else
            {
                PlaytesterHeuristicPolicy.Decide(Controller, levelContext, out h, out j);
            }
            var d = actionsOut.DiscreteActions;
            if (IsJumpOnly)
            {
                if (d.Length > 0) d[0] = j;
            }
            else
            {
                if (d.Length > 0) d[0] = MirrorHorizontal(h);   // dünya → geri/dur/ileri
                if (d.Length > 1) d[1] = j;
            }
        }

        private void StepEnvironment(int horizontal, int jump)
        {
            float dt = Time.fixedDeltaTime;
            PlatformerController2D c = Controller;

            // Kısa zıplama: tuş kısa süre basılı tutulup bırakılır (jump-cut).
            bool cut = false;
            if (_shortJumpCutTimer > 0f)
            {
                _shortJumpCutTimer -= dt;
                if (_shortJumpCutTimer <= 0f) cut = true;
            }

            c.SetInput(horizontal, jump != PlaytesterHeuristicPolicy.JumpNone, cut);
            bool jumped = c.StepCharacterPhysics();
            if (jumped)
                _shortJumpCutTimer = jump == PlaytesterHeuristicPolicy.JumpShort ? shortJumpHoldSeconds : -1f;

            _episodeTimer += dt;
            AddReward(-timePenaltyPerStep);

            if (_telemetry != null)
            {
                _telemetry.simulatedTotalTimeSec += dt;
                _telemetrySampleTimer += dt;
                if (_telemetrySampleTimer >= 0.05f)
                {
                    _telemetrySampleTimer = 0f;
                    string pid = c.CurrentPlatform != null ? c.CurrentPlatform.platformId : "";
                    _telemetry.RecordEvent(episodeIndex, TelemetryEventType.MoveSample, transform.position, pid);
                }
            }

            TrackTransitions();
            ApplyPotentialShaping();

            if (_hasPendingTerminal)
            {
                Finish(_pendingOutcome, _pendingPosition);
                return;
            }

            Vector2 pos = transform.position;
            PlaytesterLevelContext ctx = levelContext;
            if (ctx != null)
            {
                if (pos.y < ctx.abyssY) { Finish(EpisodeOutcome.AbyssFall, pos); return; }
                if (ctx.cameraBoundsKillPlayer && IsOutsideCamera(pos)) { Finish(EpisodeOutcome.OutOfCamera, pos); return; }
                if (ctx.goal != null && ctx.goal.WorldBounds.Intersects(c.CharacterBounds)) { Finish(EpisodeOutcome.Goal, pos); return; }

                float gd = Vector2.Distance(pos, ctx.GoalPosition);
                if (gd < _bestGoalDistance - 0.25f) { _bestGoalDistance = gd; _stuckTimer = 0f; }
                else _stuckTimer += dt;
            }

            if (_stuckTimer >= stuckTimeoutSeconds) { Finish(EpisodeOutcome.Stuck, pos); return; }
            if (_episodeTimer >= maxEpisodeSeconds) { Finish(EpisodeOutcome.Timeout, pos); }
        }

        private void ApplyPotentialShaping()
        {
            PlaytesterLevelContext ctx = levelContext;
            float w = IsJumpOnly ? shapingWeight : shapingWeightPlatformer;
            if (ctx == null || w <= 0f) return;
            int curIdx = ctx.IndexOf(Controller.CurrentPlatform);
            int targetIdx = Mathf.Max(curIdx, furthestPlatformIndex) + 1;
            PlatformNode target = ctx.GetPlatform(targetIdx);
            Vector2 tp = target != null ? target.TopCenter : ctx.GoalPosition;
            float reach = Mathf.Max(0.5f, Controller.physicsConfig.MaxFlatHorizontalReach);
            float potential = -w * Vector2.Distance(transform.position, tp) / reach;
            if (targetIdx == _potentialTargetIndex)
                AddReward(potential - _prevPotential);
            _potentialTargetIndex = targetIdx;
            _prevPotential = potential;
        }

        private void TrackTransitions()
        {
            PlaytesterLevelContext ctx = levelContext;
            if (ctx == null) return;
            bool grounded = Controller.IsGrounded;
            int curIdx = ctx.IndexOf(Controller.CurrentPlatform);
            if (_wasGrounded && !grounded && curIdx >= 0)
                _transitionFromIndex = curIdx; // platformdan ayrıldı (zıplama veya düşme)
            _wasGrounded = grounded;
        }

        private bool IsOutsideCamera(Vector2 pos)
        {
            Camera cam = Camera.main;
            if (cam == null || !cam.orthographic) return false;
            float halfH = cam.orthographicSize;
            // Grafiksiz (batchmode / -nographics) çalışmada ekran boyutu tanımsız olduğundan Camera.aspect
            // oyunun tasarlandığı oranı yansıtmaz; bu durumda referans en-boy oranı (varsayılan 16:9) kullanılır.
            float aspect = (Application.isBatchMode || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                ? referenceAspect : cam.aspect;
            float halfW = halfH * aspect;
            Vector3 cp = cam.transform.position;
            return pos.y < cp.y - halfH - 0.8f || pos.x < cp.x - halfW - 1.2f || pos.x > cp.x + halfW + 1.2f;
        }

        // ------------------------------------------------------------------------------------------------------
        // Olaylar
        // ------------------------------------------------------------------------------------------------------

        private void HandlePlatformLanded(PlatformNode plat)
        {
            if (!Controller.isAutonomousMode || levelContext == null) return;
            int idx = levelContext.IndexOf(plat);
            if (idx < 0) return;

            if (_transitionFromIndex >= 0 && _transitionFromIndex != idx && _telemetry != null)
            {
                PlatformNode from = levelContext.GetPlatform(_transitionFromIndex);
                _telemetry.RecordTransition(from != null ? from.platformId : "?", plat.platformId, true);
            }
            _transitionFromIndex = -1;

            if (idx > furthestPlatformIndex)
            {
                int n = Mathf.Max(1, levelContext.PlatformCount - 1);
                AddReward(progressRewardTotal * (idx - furthestPlatformIndex) / n);
                furthestPlatformIndex = idx;
                _stuckTimer = 0f;
                _telemetry?.RecordEvent(episodeIndex, TelemetryEventType.PlatformLanded, transform.position, plat.platformId);
            }
        }

        private void HandleHazard(HazardType type, Vector2 pos)
        {
            if (!Controller.isAutonomousMode || _hasPendingTerminal) return;
            _hasPendingTerminal = true;
            _pendingOutcome = type == HazardType.SpikeTrap ? EpisodeOutcome.SpikeDeath : EpisodeOutcome.AbyssFall;
            _pendingPosition = pos;
        }

        private void HandleGoal(Vector2 pos)
        {
            if (!Controller.isAutonomousMode || _hasPendingTerminal) return;
            _hasPendingTerminal = true;
            _pendingOutcome = EpisodeOutcome.Goal;
            _pendingPosition = pos;
        }

        private void HandleJump(Vector2 pos)
        {
            _telemetry?.RecordEvent(episodeIndex, TelemetryEventType.JumpTakeoff, pos);
        }

        private void Finish(EpisodeOutcome outcome, Vector2 pos)
        {
            _hasPendingTerminal = false;
            switch (outcome)
            {
                case EpisodeOutcome.Goal: AddReward(goalReward); break;
                case EpisodeOutcome.SpikeDeath:
                case EpisodeOutcome.AbyssFall:
                case EpisodeOutcome.OutOfCamera: AddReward(deathPenalty); break;
                case EpisodeOutcome.Stuck: AddReward(stuckPenalty); break;
            }

            if (outcome != EpisodeOutcome.Goal && _transitionFromIndex >= 0 && _telemetry != null && levelContext != null)
            {
                PlatformNode from = levelContext.GetPlatform(_transitionFromIndex);
                PlatformNode to = levelContext.GetPlatform(_transitionFromIndex + 1);
                if (from != null)
                    _telemetry.RecordTransition(from.platformId, to != null ? to.platformId : "Goal", false);
            }
            else if (outcome == EpisodeOutcome.Goal && _telemetry != null && levelContext != null)
            {
                PlatformNode last = levelContext.GetPlatform(levelContext.PlatformCount - 1);
                int curIdx = levelContext.IndexOf(Controller.CurrentPlatform);
                if (last != null && curIdx >= 0 && curIdx < levelContext.PlatformCount - 1)
                {
                    PlatformNode from = levelContext.GetPlatform(curIdx);
                    _telemetry.RecordTransition(from.platformId, "Goal", true);
                }
            }

            lastOutcome = outcome;
            lastEpisodeReward = GetCumulativeReward();

            if (_telemetry != null)
            {
                TelemetryEventType t = outcome switch
                {
                    EpisodeOutcome.Goal => TelemetryEventType.GoalReached,
                    EpisodeOutcome.SpikeDeath => TelemetryEventType.DeathSpike,
                    EpisodeOutcome.Stuck => TelemetryEventType.StuckTimeout,
                    EpisodeOutcome.Timeout => TelemetryEventType.StuckTimeout,
                    _ => TelemetryEventType.FallAbyss
                };
                _telemetry.RecordEvent(episodeIndex, t, pos);
                _telemetry.RecordEpisodeSummary(lastEpisodeReward, outcome == EpisodeOutcome.Goal);
            }

            // StatsRecorder ortam başına çalışır (davranış ayrımı yapmaz); anahtarlar bu yüzden mekanik önekli.
            var stats = Academy.Instance.StatsRecorder;
            string pre = IsJumpOnly ? "Playtester/JumpOnly/" : "Playtester/Platformer/";
            stats.Add(pre + "SuccessRate", outcome == EpisodeOutcome.Goal ? 1f : 0f);
            stats.Add(pre + "DeathRate", outcome == EpisodeOutcome.SpikeDeath || outcome == EpisodeOutcome.AbyssFall || outcome == EpisodeOutcome.OutOfCamera ? 1f : 0f);
            stats.Add(pre + "StuckRate", outcome == EpisodeOutcome.Stuck || outcome == EpisodeOutcome.Timeout ? 1f : 0f);
            if (levelContext != null && levelContext.PlatformCount > 1)
                stats.Add(pre + "PlatformProgress", furthestPlatformIndex / (float)(levelContext.PlatformCount - 1));
            if (_stage >= 0) stats.Add(pre + "CurriculumStage", _stage);

            EpisodeFinished?.Invoke(new EpisodeResult
            {
                episodeIndex = episodeIndex,
                outcome = outcome,
                reward = lastEpisodeReward,
                simulatedSeconds = _episodeTimer,
                furthestPlatformIndex = furthestPlatformIndex,
                platformCount = levelContext != null ? levelContext.PlatformCount : 0,
                stage = _stage,
                endPosition = pos,
                levelSeed = arena != null && arena.LastLevel != null ? arena.LastLevel.seed : -1
            });

            if (outcome == EpisodeOutcome.Timeout) EpisodeInterrupted();
            else EndEpisode();
        }
    }
}
