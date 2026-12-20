using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using PlaytesterAI.Core;

namespace PlaytesterAI.Analytics
{
    /// <summary>
    /// Kinematik analizörün doğruluğunu, analizörden BAĞIMSIZ bir "kâhin" (oracle) ile ölçen deney.
    ///
    /// Rastgele platform çiftleri (yatay boşluk, yükseklik farkı, hedef genişliği) zarf sınırının iki yanına
    /// düşecek şekilde üretilir. Her çift için:
    ///   (a) Analitik hüküm: <see cref="KinematicAnalyzer.EvaluateTransition"/> → isKinematicallyReachable
    ///   (b) Kâhin hükmü: gerçek Unity 2D fizik motoru (Physics2D.Simulate) ve PlatformerController2D ile kaba kuvvet
    ///       arama — kalkış noktası × zıplama tutma süresi (jump-cut) × havada yatay kontrol stratejisi. Herhangi bir
    ///       deneme hedef platformun üstüne inerse geçiş "mümkün" sayılır.
    /// Sonuç: karışıklık matrisi, "imkânsız" sınıfı için kesinlik/duyarlılık (precision/recall) ve tüm örnekler JSON olarak.
    ///
    /// Not: Kâhin, sonlu bir strateji kümesini taradığı için erişilebilirliğin bir ALT sınırıdır; kâhinin bulamadığı
    /// egzotik bir yol teorik olarak var olabilir (raporda kısıt olarak belirtilmiştir).
    /// </summary>
    public class TransitionOracleExperiment : MonoBehaviour
    {
        public int pairsPerMechanic = 300;
        public int seed = 20261213;
        public string outputPath = "C:/PlaytesterML/results/oracle/transition_oracle.json";
        public bool exitEditorWhenDone = true;
        public Vector2 characterSize = new Vector2(0.8f, 0.75f);

        [Serializable]
        public class Sample
        {
            public string mechanic;
            public string physicsName;
            public float gap;
            public float dy;
            public float targetWidth;
            public bool analyticReachable;
            [Tooltip("Ablasyon: ayrık-zaman düzeltmesi ve hava-kontrolü-yok denetimi KAPALI analizör (önceki sürüm).")]
            public bool analyticReachableBaseline;
            public string analyticCode;
            public float analyticDifficulty;
            public bool simReachable;
            public int simTrials;
            public string simWinningStrategy;
        }

        [Serializable]
        public class MechanicSummary
        {
            public string mechanic;
            public int n;
            public int bothReachable;          // TN (imkânsız sınıfı için)
            public int bothImpossible;         // TP
            public int analyticImpossibleButSimReachable; // FP: analizör yanlış alarm
            public int analyticReachableButSimImpossible; // FN: analizör kaçırdı
            public float accuracy;
            public int baselineFP, baselineFN;
            public float baselineAccuracy, baselinePrecision, baselineRecall;
            public float impossiblePrecision;
            public float impossibleRecall;
            public float f1;
        }

        [Serializable]
        public class Report
        {
            public string timestampUtc;
            public int seed;
            public float fixedDeltaTime;
            public string note;
            public List<MechanicSummary> summaries = new List<MechanicSummary>();
            public List<Sample> samples = new List<Sample>();
            public float wallClockSeconds;
            public long simulatedSteps;
        }

        private struct PhysicsPreset
        {
            public string name;
            public float speed, jump, gravityScale, coyote;
        }

        private static readonly PhysicsPreset[] Presets =
        {
            new PhysicsPreset { name = "TreeLechesSlide", speed = 5f, jump = 15f, gravityScale = 3f, coyote = 0.15f },
            new PhysicsPreset { name = "WASD_Test", speed = 6f, jump = 13f, gravityScale = 3f, coyote = 0.10f },
        };

        private static readonly float[] TakeoffOffsets = { -0.3f, -0.1f, 0f, 0.15f, 0.3f, 0.5f, 0.8f, 1.2f, 1.8f, 2.6f, 3.5f, 4.3f, 5.0f };
        private static readonly float[] HoldTimes = { -1f, 0.04f, 0.08f, 0.14f, 0.22f, 0.32f };   // -1 = tam zıplama (kesme yok)
        private static readonly int[] AirModes = { 0, 1, 2, 3 }; // 0: sürekli ileri, 1: hedefin ön kenarında dur, 2: hedef ortasında dur, 3: tepe noktasına kadar dur sonra ileri

        private GameObject _from, _to, _body;
        private PlatformerController2D _ctrl;
        private PlatformNode _fromNode, _toNode;
        private KinematicAnalyzer _ka;
        private long _steps;

        private void Start()
        {
            float t0 = Time.realtimeSinceStartup;
            SimulationMode2D prevMode = Physics2D.simulationMode;
            Physics2D.simulationMode = SimulationMode2D.Script;
            Report report = new Report
            {
                timestampUtc = DateTime.UtcNow.ToString("o"),
                seed = seed,
                fixedDeltaTime = Time.fixedDeltaTime,
                note = "Kâhin: Physics2D.Simulate + PlatformerController2D kaba kuvvet (kalkış×tutma×hava kontrolü). Pozitif sınıf = 'imkânsız'."
            };

            try
            {
                BuildRig();
                System.Random rng = new System.Random(seed);
                foreach (PlayerControlMechanic mech in new[] { PlayerControlMechanic.StandardHorizontalAndJump, PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly })
                {
                    var ms = new MechanicSummary { mechanic = mech.ToString() };
                    for (int i = 0; i < pairsPerMechanic; i++)
                    {
                        PhysicsPreset pp = Presets[i % Presets.Length];
                        Sample s = RunPair(rng, mech, pp);
                        report.samples.Add(s);
                        ms.n++;
                        if (s.analyticReachable && s.simReachable) ms.bothReachable++;
                        else if (!s.analyticReachable && !s.simReachable) ms.bothImpossible++;
                        else if (!s.analyticReachable && s.simReachable) ms.analyticImpossibleButSimReachable++;
                        else ms.analyticReachableButSimImpossible++;
                    }
                    int btp = 0, bfp = 0, bfn = 0, btn = 0;
                    foreach (var smp in report.samples)
                    {
                        if (smp.mechanic != (mech == PlayerControlMechanic.StandardHorizontalAndJump ? "Platformer" : "JumpOnly")) continue;
                        if (!smp.analyticReachableBaseline && !smp.simReachable) btp++;
                        else if (!smp.analyticReachableBaseline && smp.simReachable) bfp++;
                        else if (smp.analyticReachableBaseline && !smp.simReachable) bfn++;
                        else btn++;
                    }
                    ms.baselineFP = bfp; ms.baselineFN = bfn;
                    ms.baselineAccuracy = (btp + btn) / (float)Mathf.Max(1, btp + bfp + bfn + btn);
                    ms.baselinePrecision = btp + bfp > 0 ? btp / (float)(btp + bfp) : 0f;
                    ms.baselineRecall = btp + bfn > 0 ? btp / (float)(btp + bfn) : 0f;
                    int tp = ms.bothImpossible, fp = ms.analyticImpossibleButSimReachable, fn = ms.analyticReachableButSimImpossible;
                    ms.accuracy = ms.n > 0 ? (ms.bothReachable + ms.bothImpossible) / (float)ms.n : 0f;
                    ms.impossiblePrecision = tp + fp > 0 ? tp / (float)(tp + fp) : 0f;
                    ms.impossibleRecall = tp + fn > 0 ? tp / (float)(tp + fn) : 0f;
                    ms.f1 = ms.impossiblePrecision + ms.impossibleRecall > 0f
                        ? 2f * ms.impossiblePrecision * ms.impossibleRecall / (ms.impossiblePrecision + ms.impossibleRecall) : 0f;
                    report.summaries.Add(ms);
                    Debug.Log($"[Oracle] {ms.mechanic}: n={ms.n} acc={ms.accuracy:P1} P={ms.impossiblePrecision:P1} R={ms.impossibleRecall:P1} " +
                              $"(TP={tp} FP={fp} FN={fn} TN={ms.bothReachable}) | düzeltmesiz: acc={ms.baselineAccuracy:P1} P={ms.baselinePrecision:P1} R={ms.baselineRecall:P1} FP={bfp} FN={bfn}");
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                Physics2D.simulationMode = prevMode;
            }

            report.wallClockSeconds = Time.realtimeSinceStartup - t0;
            report.simulatedSteps = _steps;
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
            File.WriteAllText(outputPath, JsonUtility.ToJson(report, true));
            Debug.Log($"[Oracle] Tamamlandı: {report.samples.Count} örnek, {_steps} fizik adımı, {report.wallClockSeconds:F1}s → {outputPath}");
#if UNITY_EDITOR
            if (exitEditorWhenDone && Application.isBatchMode) UnityEditor.EditorApplication.Exit(0);
#endif
        }

        private void BuildRig()
        {
            _from = MakePlatform("Oracle_From", 0);
            _to = MakePlatform("Oracle_To", 1);
            _fromNode = _from.GetComponent<PlatformNode>();
            _toNode = _to.GetComponent<PlatformNode>();

            _body = new GameObject("Oracle_Body");
            _body.SetActive(false);
            Rigidbody2D rb = _body.AddComponent<Rigidbody2D>();
            rb.freezeRotation = true;
            BoxCollider2D bc = _body.AddComponent<BoxCollider2D>();
            bc.size = characterSize;
            _ctrl = _body.AddComponent<PlatformerController2D>();
            _ctrl.overrideMechanic = true;
            _body.SetActive(true);

            _ka = gameObject.AddComponent<KinematicAnalyzer>();
            _ka.drawImpossibleArcs = false;
            _ka.drawReachableArcs = false;
        }

        private static GameObject MakePlatform(string name, int idx)
        {
            GameObject go = new GameObject(name);
            go.AddComponent<BoxCollider2D>();
            PlatformNode n = go.AddComponent<PlatformNode>();
            n.platformId = name;
            n.sequenceIndex = idx;
            return go;
        }

        private static void SetPlatform(GameObject go, float left, float right, float top)
        {
            go.transform.position = new Vector3((left + right) * 0.5f, top - 0.3f, 0f);
            BoxCollider2D c = go.GetComponent<BoxCollider2D>();
            c.size = new Vector2(right - left, 0.6f);
            c.offset = Vector2.zero;
        }

        private Sample RunPair(System.Random rng, PlayerControlMechanic mech, PhysicsPreset pp)
        {
            PlatformerPhysicsConfig cfg = new PlatformerPhysicsConfig
            {
                maxMoveSpeed = pp.speed, jumpVelocity = pp.jump, gravityScale = pp.gravityScale, coyoteTime = pp.coyote,
                jumpCutMultiplier = 0.5f, characterSize = characterSize
            };
            float reach = cfg.MaxFlatEffectiveReach;
            float hMax = cfg.MaxJumpHeight;

            // Zarf sınırına yoğunlaşan örnekleme: dy ∈ [-5, 1.2·hMax], gap ∈ [0.2, 1.35·reach]
            float dy = Mathf.Lerp(-5f, 1.2f * hMax, (float)rng.NextDouble());
            float gap = Mathf.Lerp(0.2f, 1.35f * reach, (float)rng.NextDouble());
            float w = Mathf.Lerp(1.2f, 4f, (float)rng.NextDouble());

            SetPlatform(_from, -6f, 0f, 0f);
            SetPlatform(_to, gap, gap + w, dy);
            Physics2D.SyncTransforms();

            _ctrl.mechanicOverride = mech;
            _ctrl.physicsConfig = cfg;
            _ctrl.ApplyPhysicsParameters();

            _ka.physicsConfig = cfg;
            _ka.discreteTimeCorrection = false;
            _ka.noAirControl = false;
            bool baseline = _ka.EvaluateTransition(_fromNode, _toNode, Array.Empty<HazardZone>()).isKinematicallyReachable;
            _ka.discreteTimeCorrection = true;
            _ka.noAirControl = mech == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly;
            PlatformTransitionResult ar = _ka.EvaluateTransition(_fromNode, _toNode, Array.Empty<HazardZone>());

            Sample s = new Sample
            {
                mechanic = mech == PlayerControlMechanic.StandardHorizontalAndJump ? "Platformer" : "JumpOnly",
                physicsName = pp.name,
                gap = gap, dy = dy, targetWidth = w,
                analyticReachable = ar.isKinematicallyReachable,
                analyticReachableBaseline = baseline,
                analyticCode = ar.diagnosisCode,
                analyticDifficulty = ar.difficultyScore,
                simWinningStrategy = ""
            };

            bool jumpOnly = mech == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly;
            int[] airModes = jumpOnly ? new[] { 0 } : AirModes;
            foreach (float off in TakeoffOffsets)
            {
                foreach (float hold in HoldTimes)
                {
                    foreach (int air in airModes)
                    {
                        s.simTrials++;
                        if (Simulate(cfg, gap, w, dy, off, hold, air, jumpOnly))
                        {
                            s.simReachable = true;
                            s.simWinningStrategy = $"takeoff={off:F2} hold={(hold < 0 ? "full" : hold.ToString("F2"))} air={air}";
                            return s;
                        }
                    }
                }
            }
            return s;
        }

        /// <summary>Tek bir denemeyi gerçek fizik motoruyla adım adım simüle eder.</summary>
        private bool Simulate(PlatformerPhysicsConfig cfg, float gap, float w, float dy, float takeoffOffset, float hold, int airMode, bool jumpOnly)
        {
            float dt = Time.fixedDeltaTime;
            float halfH = characterSize.y * 0.5f;
            // Kalkış eşiği: kenara 'takeoffOffset' kala (negatifse kenardan sonra, coyote süresi içinde).
            float takeoffX = -takeoffOffset;
            float startX = Mathf.Max(-5.55f, Mathf.Min(-3.5f, takeoffX - 1.5f));
            _ctrl.ResetToSpawn(new Vector3(startX, halfH + 0.02f, 0f), 1f);

            bool jumped = false;
            float jumpTime = 0f, t = 0f;
            bool cut = false;
            int groundedOnTarget = 0;
            float maxT = 4f;
            float targetCenter = gap + w * 0.5f;

            while (t < maxT)
            {
                Vector2 p = _body.transform.position;
                Vector2 v = _ctrl.Velocity;

                int horizontal = 2;
                bool jumpReq = false, cutReq = false;

                if (!jumped)
                {
                    if (p.x >= takeoffX && _ctrl.HasLandedSinceReset) jumpReq = true;
                    // Kenardan düşüp coyote süresi de bittiyse deneme başarısız.
                    if (p.y < -1.5f) return false;
                }
                else
                {
                    if (!cut && hold >= 0f && t - jumpTime >= hold) { cutReq = true; cut = true; }
                    if (!jumpOnly)
                    {
                        switch (airMode)
                        {
                            case 1: if (p.x >= gap + characterSize.x * 0.5f + 0.05f) horizontal = 1; break;
                            case 2: if (p.x >= targetCenter) horizontal = 1; break;
                            case 3: if (v.y > 0f) horizontal = 1; else horizontal = p.x >= targetCenter ? 1 : 2; break;
                        }
                    }
                }

                _ctrl.SetInput(horizontal, jumpReq, cutReq);
                bool j = _ctrl.StepCharacterPhysics();
                if (j && !jumped) { jumped = true; jumpTime = t; }
                Physics2D.Simulate(dt);
                _steps++;
                t += dt;

                if (jumped && _ctrl.IsGrounded)
                {
                    if (_ctrl.CurrentPlatform == _toNode)
                    {
                        if (++groundedOnTarget >= 3) return true;
                    }
                    else if (t - jumpTime > 0.1f && _ctrl.CurrentPlatform == _fromNode && _body.transform.position.y > -0.2f)
                    {
                        return false; // başlangıç platformuna geri indi
                    }
                }
                if (_body.transform.position.y < Mathf.Min(0f, dy) - 6f) return false;
            }
            return false;
        }
    }
}
