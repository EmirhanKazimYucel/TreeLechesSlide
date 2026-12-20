using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Policies;
using Unity.InferenceEngine;
using PlaytesterAI.Core;
using PlaytesterAI.AI;

namespace PlaytesterAI.Environment
{
    /// <summary>
    /// Tek bir paralel eğitim/değerlendirme arenası: kendi seviye üreteci, kendi seviye bağlamı ve kendi ajanı vardır.
    /// Her epizot başında müfredat aşamasına (ML-Agents ortam parametresi) göre yeni bir seviye üretilir.
    /// </summary>
    public class TrainingArena : MonoBehaviour
    {
        public const string StageParamJumpOnly = "stage_jumponly";
        public const string StageParamPlatformer = "stage_platformer";
        /// <summary>Değerlendirme (görülmemiş seviye) tohumları bu değerden başlar; eğitim tohumları her zaman bunun altındadır.</summary>
        public const int HeldOutSeedBase = 1_500_000_000;

        public PlayerControlMechanic mechanic;
        public int arenaIndex;
        [Tooltip(">= 0 ise müfredat yok sayılır ve bu aşama kullanılır (değerlendirme).")]
        public int fixedStage = -1;
        [Tooltip("Son aşamalarda unutmayı önlemek için olasılıkla daha düşük bir aşama üretilir.")]
        public bool mixLowerStages = true;
        [Tooltip(">= 0 ise tohumlar deterministik dizi olarak üretilir: seedSequenceStart + epizot * seedStride + arenaIndex.")]
        public int seedSequenceStart = -1;
        public int seedStride = 64;

        public PlaytesterLevelContext Context { get; private set; }
        public CurriculumLevelGenerator Generator { get; private set; }
        public PlaytesterAgent Agent { get; private set; }
        public System.Random Random { get; private set; }
        public GeneratedLevelInfo LastLevel { get; private set; }

        private int _episodeCounter;

        public string StageParameterName => mechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly ? StageParamJumpOnly : StageParamPlatformer;

        public void PrepareEpisode(PlaytesterAgent agent, out Vector3 spawn, out float initialDirection, out int stage)
        {
            int target = fixedStage >= 0
                ? fixedStage
                : Mathf.RoundToInt(Academy.Instance.EnvironmentParameters.GetWithDefault(StageParameterName, 0f));
            target = Mathf.Clamp(target, 0, 3);
            stage = target;
            if (fixedStage < 0 && mixLowerStages && target > 0 && Random.NextDouble() < 0.25)
                stage = Random.Next(target);

            int seed = seedSequenceStart >= 0
                ? seedSequenceStart + _episodeCounter * seedStride + arenaIndex
                : Random.Next(0, HeldOutSeedBase - 1);
            _episodeCounter++;

            LastLevel = Generator.Generate(stage, seed, agent.Controller.physicsConfig);
            Context.spawnPosition = LastLevel.spawnPosition;
            Context.hasSpawnPosition = true;
            Context.Refresh();
            spawn = LastLevel.spawnPosition;
            initialDirection = LastLevel.initialDirection;
        }

        /// <summary>Arena oluşturma ayarları.</summary>
        public struct Settings
        {
            public PlayerControlMechanic mechanic;
            public int index;
            public int randomSeed;
            public bool visuals;
            public bool randomizePhysics;
            public bool randomPolicy;
            public int fixedStage;
            public int seedSequenceStart;
            public BehaviorType behaviorType;
            public ModelAsset model;
            public PlatformerPhysicsConfig physics;
            public Vector2 characterSize;
        }

        public static TrainingArena Create(Transform parent, Vector3 origin, Settings s)
        {
            string mechName = s.mechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly ? "JumpOnly" : "Platformer";
            GameObject root = new GameObject($"Arena_{mechName}_{s.index:D2}");
            root.transform.SetParent(parent, false);
            root.transform.position = origin;

            TrainingArena arena = root.AddComponent<TrainingArena>();
            arena.mechanic = s.mechanic;
            arena.arenaIndex = s.index;
            arena.fixedStage = s.fixedStage;
            arena.seedSequenceStart = s.seedSequenceStart;
            arena.Random = new System.Random(s.randomSeed);

            PlaytesterLevelContext ctx = root.AddComponent<PlaytesterLevelContext>();
            ctx.restrictToChildren = true;
            arena.Context = ctx;

            GameObject levelObj = new GameObject("Level");
            levelObj.transform.SetParent(root.transform, false);
            CurriculumLevelGenerator gen = levelObj.AddComponent<CurriculumLevelGenerator>();
            gen.mechanic = s.mechanic;
            gen.createVisuals = s.visuals;
            arena.Generator = gen;

            // Ajan gövdesi: bileşenler pasif nesneye eklenir, böylece ML-Agents başlatılmadan önce yapılandırılır.
            GameObject body = new GameObject("PlaytesterBody");
            body.SetActive(false);
            body.transform.SetParent(root.transform, false);

            Rigidbody2D rb = body.AddComponent<Rigidbody2D>();
            rb.constraints = RigidbodyConstraints2D.FreezeRotation;
            BoxCollider2D col = body.AddComponent<BoxCollider2D>();
            Vector2 size = s.characterSize.sqrMagnitude > 0.01f ? s.characterSize : new Vector2(0.8f, 0.75f);
            col.size = size;
            if (s.visuals)
            {
                GameObject vis = new GameObject("Visual");
                vis.transform.SetParent(body.transform, false);
                vis.transform.localScale = new Vector3(size.x, size.y, 1f);
                SpriteRenderer sr = vis.AddComponent<SpriteRenderer>();
                sr.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
                sr.color = s.mechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly ? new Color(1f, 0.8f, 0.2f) : new Color(0.3f, 0.75f, 1f);
                sr.sortingOrder = 10;
            }

            PlatformerController2D ctrl = body.AddComponent<PlatformerController2D>();
            ctrl.overrideMechanic = true;
            ctrl.mechanicOverride = s.mechanic;
            ctrl.physicsConfig = s.physics ?? DefaultPhysics();
            ctrl.physicsConfig.characterSize = size;

            BehaviorParameters bp = body.AddComponent<BehaviorParameters>();
            PlaytesterAgent.ConfigureBehaviorParameters(bp, s.mechanic);
            bp.BehaviorType = s.behaviorType;
            if (s.model != null)
            {
                bp.Model = s.model;
                bp.InferenceDevice = InferenceDevice.Burst;
            }

            // ÖNEMLİ: Ajan, DecisionRequester'dan ÖNCE eklenmelidir. DecisionRequester [RequireComponent(typeof(Agent))]
            // taşıdığından önce eklenirse Unity boş bir temel Agent bileşeni ekler ve kararlar ona gider.
            PlaytesterAgent agent = body.AddComponent<PlaytesterAgent>();
            agent.levelContext = ctx;
            agent.arena = arena;
            agent.activateOnAwake = true;
            agent.randomizePhysics = s.randomizePhysics;
            agent.randomPolicy = s.randomPolicy;
            arena.Agent = agent;

            DecisionRequester dr = body.AddComponent<DecisionRequester>();
            dr.DecisionPeriod = PlaytesterAgent.DefaultDecisionPeriod;
            dr.TakeActionsBetweenDecisions = true;

            body.SetActive(true);
            return arena;
        }

        /// <summary>TreeLechesSlide oyuncusunun fizik değerleri (PlayerData: hız 5, zıplama 15, yerçekimi çarpanı 3).</summary>
        public static PlatformerPhysicsConfig DefaultPhysics()
        {
            return new PlatformerPhysicsConfig
            {
                maxMoveSpeed = 5f,
                jumpVelocity = 15f,
                baseGravity = 9.81f,
                gravityScale = 3f,
                coyoteTime = 0.15f,
                jumpCutMultiplier = 0.5f,
                characterSize = new Vector2(0.8f, 0.75f)
            };
        }
    }
}
