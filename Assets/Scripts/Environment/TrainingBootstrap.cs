using System;
using UnityEngine;
using Unity.MLAgents.Policies;
using Unity.InferenceEngine;
using PlaytesterAI.Core;

namespace PlaytesterAI.Environment
{
    /// <summary>
    /// Eğitim sahnesinin giriş noktası. Çalışma zamanında sadece-zıplama ve standart mekanik için birden fazla paralel
    /// arena oluşturur. mlagents-learn ile başlatılan bağımsız (standalone) oynatıcıda komut satırından ayarlanabilir:
    ///   -jumpArenas 12 -platformerArenas 12 -visuals -noRandomPhysics
    /// Aynı bileşen, değerlendirme modunda (görülmemiş seviyeler, sabit aşama, ONNX modeli) da kullanılır.
    /// </summary>
    public class TrainingBootstrap : MonoBehaviour
    {
        public int jumpOnlyArenas = 12;
        public int platformerArenas = 12;
        public int columns = 6;
        public float spacingX = 260f;
        public float spacingY = 140f;
        public bool createVisuals = false;
        public bool randomizePhysics = true;

        [Header("Değerlendirme Modu")]
        public bool evaluationMode = false;
        public int fixedStage = -1;
        public BehaviorType behaviorType = BehaviorType.Default;
        public bool randomPolicy = false;
        public ModelAsset jumpOnlyModel;
        public ModelAsset platformerModel;
        [Tooltip("Değerlendirmede kullanılacak sabit fizik (null/disabled ise TreeLechesSlide değerleri).")]
        public bool useCustomPhysics = false;
        public PlatformerPhysicsConfig customPhysics = new PlatformerPhysicsConfig();

        private void Awake()
        {
            ParseCommandLine();
            QualitySettings.vSyncCount = 0;

            int index = 0;
            for (int i = 0; i < jumpOnlyArenas; i++, index++)
                CreateArena(PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly, i, index, jumpOnlyModel);
            for (int i = 0; i < platformerArenas; i++, index++)
                CreateArena(PlayerControlMechanic.StandardHorizontalAndJump, i, index, platformerModel);
        }

        private void CreateArena(PlayerControlMechanic mech, int localIndex, int globalIndex, ModelAsset model)
        {
            int col = globalIndex % Mathf.Max(1, columns);
            int row = globalIndex / Mathf.Max(1, columns);
            Vector3 origin = new Vector3(col * spacingX, row * spacingY, 0f);

            var s = new TrainingArena.Settings
            {
                mechanic = mech,
                index = localIndex,
                randomSeed = evaluationMode ? 1000 + globalIndex : System.Environment.TickCount ^ (globalIndex * 7919),
                visuals = createVisuals,
                randomizePhysics = randomizePhysics && !evaluationMode,
                randomPolicy = randomPolicy,
                fixedStage = fixedStage,
                seedSequenceStart = evaluationMode ? TrainingArena.HeldOutSeedBase + (mech == PlayerControlMechanic.StandardHorizontalAndJump ? 10_000_000 : 0) + Mathf.Max(0, fixedStage) * 1_000_000 : -1,
                behaviorType = behaviorType,
                model = model,
                physics = useCustomPhysics ? Clone(customPhysics) : TrainingArena.DefaultPhysics(),
                characterSize = new Vector2(0.8f, 0.75f)
            };
            TrainingArena.Create(transform, origin, s);
        }

        private static PlatformerPhysicsConfig Clone(PlatformerPhysicsConfig c)
        {
            return new PlatformerPhysicsConfig
            {
                maxMoveSpeed = c.maxMoveSpeed, jumpVelocity = c.jumpVelocity, baseGravity = c.baseGravity,
                gravityScale = c.gravityScale, coyoteTime = c.coyoteTime, jumpCutMultiplier = c.jumpCutMultiplier,
                characterSize = c.characterSize
            };
        }

        private void ParseCommandLine()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "-jumpArenas" && i + 1 < args.Length && int.TryParse(args[i + 1], out int j)) jumpOnlyArenas = j;
                else if (a == "-platformerArenas" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p)) platformerArenas = p;
                else if (a == "-visuals") createVisuals = true;
                else if (a == "-noRandomPhysics") randomizePhysics = false;
            }
        }
    }
}
