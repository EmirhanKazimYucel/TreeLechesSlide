using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using PlaytesterAI.Analytics;
using PlaytesterAI.Core;
using PlaytesterAI.Environment;

namespace PlaytesterAI.Tests
{
    /// <summary>
    /// AI Playtester EditMode birim testleri. Çalıştırma:
    ///   Window ▸ General ▸ Test Runner ▸ EditMode ▸ Run All
    ///   veya: Unity.exe -batchmode -projectPath . -runTests -testPlatform EditMode -testResults results.xml
    /// </summary>
    public class PlaytesterEditModeTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var go in _created) if (go != null) Object.DestroyImmediate(go);
            _created.Clear();
        }

        private static PlatformerPhysicsConfig TreeLechesPhysics() => new PlatformerPhysicsConfig
        {
            maxMoveSpeed = 5f, jumpVelocity = 15f, gravityScale = 3f, coyoteTime = 0.15f, jumpCutMultiplier = 0.5f,
            characterSize = new Vector2(0.8f, 0.75f)
        };

        private PlatformNode MakePlatform(string id, float left, float right, float top, int idx)
        {
            GameObject go = new GameObject(id);
            _created.Add(go);
            go.transform.position = new Vector3((left + right) * 0.5f, top - 0.3f, 0f);
            BoxCollider2D c = go.AddComponent<BoxCollider2D>();
            c.size = new Vector2(right - left, 0.6f);
            PlatformNode n = go.AddComponent<PlatformNode>();
            n.platformId = id;
            n.sequenceIndex = idx;
            Physics2D.SyncTransforms();
            return n;
        }

        private KinematicAnalyzer MakeAnalyzer(PlatformerPhysicsConfig cfg)
        {
            GameObject go = new GameObject("Analyzer");
            _created.Add(go);
            KinematicAnalyzer ka = go.AddComponent<KinematicAnalyzer>();
            ka.physicsConfig = cfg;
            return ka;
        }

        // ---------------------------------------------------------------- Fizik denklemleri

        [Test]
        public void MaxJumpHeight_MatchesClosedForm()
        {
            var cfg = TreeLechesPhysics();
            float g = 9.81f * 3f;
            Assert.AreEqual(15f * 15f / (2f * g), cfg.MaxJumpHeight, 1e-4f);
            Assert.AreEqual(3.823f, cfg.MaxJumpHeight, 0.01f);
        }

        [Test]
        public void FlatReach_IsSpeedTimesAirTime()
        {
            var cfg = TreeLechesPhysics();
            Assert.AreEqual(5f * 2f * 15f / (9.81f * 3f), cfg.MaxFlatHorizontalReach, 1e-4f);
            Assert.AreEqual(5.10f, cfg.MaxFlatHorizontalReach, 0.01f);
        }

        [Test]
        public void ReachAtHeight_AboveApex_IsNegative_AndDecreasesWithHeight()
        {
            var cfg = TreeLechesPhysics();
            Assert.Less(cfg.EvaluateMaxHorizontalReachAtHeight(cfg.MaxJumpHeight + 0.1f), 0f);
            Assert.Greater(cfg.EvaluateMaxHorizontalReachAtHeight(0f), cfg.EvaluateMaxHorizontalReachAtHeight(2f));
            Assert.Greater(cfg.EvaluateMaxHorizontalReachAtHeight(-2f), cfg.EvaluateMaxHorizontalReachAtHeight(0f));
        }

        // ---------------------------------------------------------------- Kinematik analizör

        [Test]
        public void Analyzer_ShortGap_IsReachable()
        {
            var ka = MakeAnalyzer(TreeLechesPhysics());
            var a = MakePlatform("A", -4f, 0f, 0f, 0);
            var b = MakePlatform("B", 2.5f, 5f, 0.5f, 1);
            var r = ka.EvaluateTransition(a, b, new HazardZone[0]);
            Assert.IsTrue(r.isKinematicallyReachable, r.diagnosisCode);
        }

        [Test]
        public void Analyzer_TooWideGap_IsHorizontalError_WithNegativeFixDelta()
        {
            var ka = MakeAnalyzer(TreeLechesPhysics());
            var a = MakePlatform("A", -4f, 0f, 0f, 0);
            var b = MakePlatform("B", 8f, 11f, 0f, 1);
            var r = ka.EvaluateTransition(a, b, new HazardZone[0]);
            Assert.IsFalse(r.isKinematicallyReachable);
            Assert.AreEqual("UNREACHABLE_HORIZONTAL_GAP", r.diagnosisCode);
            Assert.Less(r.suggestedPositionDelta.x, 0f, "Hedef platform kaynağa yaklaştırılmalı");
        }

        [Test]
        public void Analyzer_TooHigh_IsVerticalError()
        {
            var ka = MakeAnalyzer(TreeLechesPhysics());
            var a = MakePlatform("A", -4f, 0f, 0f, 0);
            var b = MakePlatform("B", 1f, 4f, 4.5f, 1);
            var r = ka.EvaluateTransition(a, b, new HazardZone[0]);
            Assert.IsFalse(r.isKinematicallyReachable);
            Assert.AreEqual("UNREACHABLE_VERTICAL_HEIGHT", r.diagnosisCode);
        }

        [Test]
        public void Analyzer_DiscreteTimeCorrection_LowersApex()
        {
            var ka = MakeAnalyzer(TreeLechesPhysics());
            ka.discreteTimeCorrection = true;
            float corrected = ka.Cfg.MaxJumpHeight;
            ka.discreteTimeCorrection = false;
            float raw = ka.Cfg.MaxJumpHeight;
            // Yarı-örtük Euler: h_d ≈ v0²/2g − v0·Δt/2 (Δt = 0.02 → ≈ 0.15 m)
            Assert.AreEqual(raw - 15f * Time.fixedDeltaTime * 0.5f, corrected, 0.02f);
        }

        [Test]
        public void Analyzer_NoAirControl_FlagsOvershootOnNarrowLowTarget()
        {
            var cfg = new PlatformerPhysicsConfig { maxMoveSpeed = 6f, jumpVelocity = 13f, gravityScale = 3f, coyoteTime = 0.1f, characterSize = new Vector2(0.8f, 0.75f) };
            var ka = MakeAnalyzer(cfg);
            var a = MakePlatform("A", -1.2f, 0f, 0f, 0);      // kısa koşu payı
            var b = MakePlatform("B", 0.4f, 1.6f, -4.8f, 1);  // dar ve çok alçak
            ka.noAirControl = false;
            Assert.IsTrue(ka.EvaluateTransition(a, b, new HazardZone[0]).isKinematicallyReachable, "Hava kontrolüyle durulabilir");
            ka.noAirControl = true;
            var r = ka.EvaluateTransition(a, b, new HazardZone[0]);
            Assert.IsFalse(r.isKinematicallyReachable);
            Assert.AreEqual("OVERSHOOT_NO_AIR_CONTROL", r.diagnosisCode);
        }

        // ---------------------------------------------------------------- Sahne tarayıcı (isim eşleştirme)

        [Test]
        public void Tokenizer_SplitsCamelCaseAndSeparators()
        {
            List<string> t = UniversalSceneScanner.Tokenize("FinishFlag_02");
            CollectionAssert.Contains(t, "finish");
            CollectionAssert.Contains(t, "flag");
        }

        [Test]
        public void Tokenizer_DoesNotMatchSubstringsInsideWords()
        {
            // 'spike' anahtar kelimesi "Spikey" gibi değil, ama "pit" "Capital" içinde eşleşmemeli.
            Assert.IsFalse(UniversalSceneScanner.NameMatches("CapitalBuilding", new[] { "pit" }));
            Assert.IsTrue(UniversalSceneScanner.NameMatches("Spikes", new[] { "spike" }), "Çoğul eki tolere edilmeli");
            Assert.IsTrue(UniversalSceneScanner.NameMatches("dikenler", new[] { "diken" }), "Türkçe çoğul eki tolere edilmeli");
        }

        // ---------------------------------------------------------------- Prosedürel seviye üreteci

        [Test]
        public void Generator_PlatformerLevels_AreAnalyticallySolvable([Values(0, 1, 2, 3)] int stage)
        {
            GameObject root = new GameObject("TestArena");
            _created.Add(root);
            PlaytesterLevelContext ctx = root.AddComponent<PlaytesterLevelContext>();
            ctx.restrictToChildren = true;
            GameObject level = new GameObject("Level");
            level.transform.SetParent(root.transform, false);
            CurriculumLevelGenerator gen = level.AddComponent<CurriculumLevelGenerator>();
            gen.mechanic = PlayerControlMechanic.StandardHorizontalAndJump;
            gen.createVisuals = false;
            KinematicAnalyzer ka = root.AddComponent<KinematicAnalyzer>();
            ka.physicsConfig = TreeLechesPhysics();
            ka.context = ctx;

            int solvable = 0, n = 25;
            for (int seed = 0; seed < n; seed++)
            {
                gen.Generate(stage, 1000 + seed, ka.physicsConfig);
                Physics2D.SyncTransforms();
                ctx.Refresh();
                ka.AnalyzeCurrentScene();
                if (ka.isGoalReachableFromStart) solvable++;
            }
            Assert.AreEqual(n, solvable, $"Aşama {stage}: {n - solvable} seviye analitik olarak çözülemez üretildi");
        }
    }
}
