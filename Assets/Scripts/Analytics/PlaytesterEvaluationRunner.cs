using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using PlaytesterAI.AI;
using PlaytesterAI.Core;

namespace PlaytesterAI.Analytics
{
    /// <summary>
    /// Sahnedeki tüm otonom ajanların epizotlarını sayar; hedef epizot sayısına ulaşılınca başarı oranı, ölüm türleri,
    /// simülasyon/gerçek zaman hızlanması ve (varsa) telemetri/ısı haritası verisini JSON olarak dışa aktarır.
    /// Editörde toplu (batchmode) deneylerde ve Playtester penceresinden kullanılır.
    /// </summary>
    public class PlaytesterEvaluationRunner : MonoBehaviour
    {
        public string label = "evaluation";
        public string policyName = "ppo";
        public int targetEpisodes = 100;
        public float timeScale = 20f;
        public string outputDirectory = "";
        public bool exitEditorWhenDone = false;
        [Tooltip("Gerçek zaman sınırı (sn). Aşılırsa toplanan epizotlarla sonuç yazılır.")]
        public float wallClockLimitSeconds = 1800f;

        [Serializable]
        public class EpisodeRow
        {
            public int episode;
            public string outcome;
            public float reward;
            public float simSeconds;
            public int furthestPlatform;
            public int platformCount;
            public int stage;
            public string mechanic;
            public int levelSeed;
        }

        [Serializable]
        public class Summary
        {
            public string label;
            public string policy;
            public string scene;
            public int episodes;
            public int successes;
            public float successRate;
            public float successRateCI95Low;
            public float successRateCI95High;
            public int spikeDeaths;
            public int abyssFalls;
            public int outOfCamera;
            public int stuck;
            public int timeouts;
            public float meanReward;
            public float meanProgress;
            public float simulatedAgentSeconds;
            public float wallClockSeconds;
            public float speedup;
            public float timeScale;
            public int parallelAgents;
            public string unityVersion;
            public string timestampUtc;
            public List<EpisodeRow> rows = new List<EpisodeRow>();
        }

        [Serializable]
        public class HybridReport
        {
            public string scene;
            public string policy;
            public bool isGoalReachableFromStart;
            public bool isIntendedSequenceFullyReachable;
            public float maxJumpHeight;
            public float maxFlatReach;
            public int reachableGraphEdges;
            public int platformCount;
            public PlatformTransitionResult[] transitions;
        }

        public Summary Result { get; private set; }
        public bool Finished { get; private set; }

        private readonly List<EpisodeRow> _rows = new List<EpisodeRow>();
        private PlaytesterAgent[] _agents = Array.Empty<PlaytesterAgent>();
        private float _wallStart;
        private bool _started;
        private float _lastProgressLog;

        private void Start()
        {
            _agents = PlaytesterSceneQuery.FindAll<PlaytesterAgent>();
            bool anyAutonomous = false;
            foreach (var a in _agents)
            {
                if (a != null && a.enabled && a.Controller != null && a.Controller.isAutonomousMode)
                {
                    anyAutonomous = true;
                    break;
                }
            }
            if (!anyAutonomous)
            {
                enabled = false;
                return;
            }

            Time.timeScale = timeScale;
            foreach (var a in _agents)
            {
                if (a == null) continue;
                PlaytesterAgent captured = a;
                a.EpisodeFinished += r => OnEpisode(captured, r);
            }
            _wallStart = Time.realtimeSinceStartup;
            _started = true;
            Debug.Log($"[EvaluationRunner] '{label}' başladı: {_agents.Length} ajan, hedef {targetEpisodes} epizot, timeScale {timeScale}.");
        }

        private void Update()
        {
            if (!_started || Finished) return;
            if (Time.timeScale != timeScale) Time.timeScale = timeScale;
            if (Time.realtimeSinceStartup - _lastProgressLog > 20f)
            {
                _lastProgressLog = Time.realtimeSinceStartup;
                PlaytesterAgent a0 = _agents.Length > 0 ? _agents[0] : null;
                Debug.Log($"[EvaluationRunner] ilerleme: {_rows.Count}/{targetEpisodes} epizot | t_sim={Time.time:F1}s frame={Time.frameCount} " +
                          $"academyStep={Unity.MLAgents.Academy.Instance.StepCount} " +
                          (a0 != null ? $"ajan0: enabled={a0.enabled} auto={a0.Controller.isAutonomousMode} step={a0.StepCount} pos={a0.transform.position}" : "ajan yok"));
            }
            if (Time.realtimeSinceStartup - _wallStart > wallClockLimitSeconds)
            {
                Debug.LogWarning($"[EvaluationRunner] Gerçek zaman sınırı aşıldı; {_rows.Count} epizotla sonuçlandırılıyor.");
                Complete();
            }
        }

        private void OnEpisode(PlaytesterAgent agent, EpisodeResult r)
        {
            if (Finished) return;
            _rows.Add(new EpisodeRow
            {
                episode = _rows.Count,
                outcome = r.outcome.ToString(),
                reward = r.reward,
                simSeconds = r.simulatedSeconds,
                furthestPlatform = r.furthestPlatformIndex,
                platformCount = r.platformCount,
                stage = r.stage,
                mechanic = agent.IsJumpOnly ? "JumpOnly" : "Platformer",
                levelSeed = r.levelSeed
            });
            if (_rows.Count >= targetEpisodes) Complete();
        }

        private void Complete()
        {
            if (Finished) return;
            Finished = true;
            float wall = Time.realtimeSinceStartup - _wallStart;

            Summary s = new Summary
            {
                label = label,
                policy = policyName,
                scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                episodes = _rows.Count,
                wallClockSeconds = wall,
                timeScale = timeScale,
                parallelAgents = _agents.Length,
                unityVersion = Application.unityVersion,
                timestampUtc = DateTime.UtcNow.ToString("o"),
                rows = new List<EpisodeRow>(_rows)
            };

            float rewardSum = 0f, progressSum = 0f;
            foreach (var row in _rows)
            {
                switch (row.outcome)
                {
                    case nameof(EpisodeOutcome.Goal): s.successes++; break;
                    case nameof(EpisodeOutcome.SpikeDeath): s.spikeDeaths++; break;
                    case nameof(EpisodeOutcome.AbyssFall): s.abyssFalls++; break;
                    case nameof(EpisodeOutcome.OutOfCamera): s.outOfCamera++; break;
                    case nameof(EpisodeOutcome.Stuck): s.stuck++; break;
                    case nameof(EpisodeOutcome.Timeout): s.timeouts++; break;
                }
                rewardSum += row.reward;
                s.simulatedAgentSeconds += row.simSeconds;
                progressSum += row.outcome == nameof(EpisodeOutcome.Goal) ? 1f : (row.platformCount > 1 ? row.furthestPlatform / (float)(row.platformCount - 1) : 0f);
            }
            int n = Mathf.Max(1, _rows.Count);
            s.successRate = s.successes / (float)n;
            WilsonInterval(s.successes, n, out s.successRateCI95Low, out s.successRateCI95High);
            s.meanReward = rewardSum / n;
            s.meanProgress = progressSum / n;
            s.speedup = wall > 0.001f ? s.simulatedAgentSeconds / wall : 0f;
            Result = s;

            string dir = string.IsNullOrEmpty(outputDirectory) ? Path.Combine(Application.dataPath, "..", "PlaytesterResults") : outputDirectory;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, label + "_summary.json"), JsonUtility.ToJson(s, true));

            TelemetryLogger telemetry = PlaytesterSceneQuery.FindOne<TelemetryLogger>();
            if (telemetry != null && telemetry.eventRecords.Count > 0)
            {
                telemetry.ExportTelemetryReportJson(Path.Combine(dir, label + "_telemetry.json"));
                telemetry.ExportHeatmapPng(Path.Combine(dir, label + "_heatmap.png"));

                KinematicAnalyzer analyzer = PlaytesterSceneQuery.FindOne<KinematicAnalyzer>();
                if (analyzer != null)
                {
                    analyzer.AnalyzeCurrentScene();
                    analyzer.MergeEmpiricalResults(telemetry);
                    File.WriteAllText(Path.Combine(dir, label + "_hybrid.json"), JsonUtility.ToJson(new HybridReport
                    {
                        scene = s.scene,
                        policy = policyName,
                        isGoalReachableFromStart = analyzer.isGoalReachableFromStart,
                        isIntendedSequenceFullyReachable = analyzer.isIntendedSequenceFullyReachable,
                        maxJumpHeight = analyzer.physicsConfig.MaxJumpHeight,
                        maxFlatReach = analyzer.physicsConfig.MaxFlatHorizontalReach,
                        reachableGraphEdges = analyzer.reachableGraphEdges,
                        platformCount = analyzer.analyzedPlatformCount,
                        transitions = analyzer.transitionResults.ToArray()
                    }, true));
                }
            }

            Debug.Log($"[EvaluationRunner] '{label}' tamamlandı: {s.successes}/{s.episodes} başarı (%{s.successRate * 100f:F1}), " +
                      $"sim={s.simulatedAgentSeconds:F1}s, gerçek={wall:F1}s, hızlanma={s.speedup:F1}x → {dir}");

            Time.timeScale = 1f;
            if (!exitEditorWhenDone)
            {
                foreach (var a in _agents)
                {
                    if (a == null) continue;
                    a.Controller.SetInput(PlaytesterHeuristicPolicy.MoveStop, false, false);
                    Rigidbody2D rb = a.GetComponent<Rigidbody2D>();
                    if (rb != null) rb.linearVelocity = Vector2.zero;
                    a.enabled = false;
                }
            }
#if UNITY_EDITOR
            if (exitEditorWhenDone) UnityEditor.EditorApplication.Exit(0);
#endif
        }

        /// <summary>Başarı oranı için %95 Wilson güven aralığı.</summary>
        public static void WilsonInterval(int k, int n, out float low, out float high)
        {
            if (n <= 0) { low = high = 0f; return; }
            const float z = 1.96f;
            float p = k / (float)n;
            float denom = 1f + z * z / n;
            float center = (p + z * z / (2f * n)) / denom;
            float half = z * Mathf.Sqrt(p * (1f - p) / n + z * z / (4f * n * n)) / denom;
            low = Mathf.Max(0f, center - half);
            high = Mathf.Min(1f, center + half);
        }
    }
}
