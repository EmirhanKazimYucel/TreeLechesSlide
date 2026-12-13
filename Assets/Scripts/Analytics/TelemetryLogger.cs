using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using PlaytesterAI.Core;

namespace PlaytesterAI.Analytics
{
    public enum TelemetryEventType
    {
        MoveSample,
        JumpTakeoff,
        PlatformLanded,
        DeathSpike,
        FallAbyss,
        StuckTimeout,
        GoalReached
    }

    [Serializable]
    public struct TelemetryEventRecord
    {
        public int episodeIndex;
        public float timestamp;
        public TelemetryEventType eventType;
        public Vector2 worldPosition;
        public string platformId;
    }

    [Serializable]
    public struct HotspotClusterInfo
    {
        public Vector2 worldCenter;
        public string failureType;
        public int failureCount;
        public string nearestPlatformId;
    }

    /// <summary>
    /// Telemetri Kayıt, RL Öğrenme Eğrisi (Learning Curve) ve 2D Isı Haritası (Heatmap) Motoru.
    /// Hızlandırılmış simülasyon sırasında ajanın hareket, zıplama, takılma ve ölüm koordinatlarını toplar,
    /// epizot bazlı RL ödül/başarı grafiği verilerini saklar ve Texture2D ısı haritası üretir.
    /// </summary>
    public class TelemetryLogger : MonoBehaviour
    {
        [Header("2D Izgara (Grid) ve Isı Haritası Ayarları")]
        public Vector2 sceneMinBounds = new Vector2(-3f, -4f);
        public Vector2 sceneMaxBounds = new Vector2(50f, 10f);
        [Tooltip("Izgara hücre boyutu (Delta c, metre)")]
        public float gridCellSize = 0.5f;

        [Header("Kayıt İstatistikleri (Salt Okunur)")]
        public int totalEpisodesRecorded = 0;
        public int successfulEpisodes = 0;
        public int spikeDeathsCount = 0;
        public int abyssFallsCount = 0;
        public int stuckTimeoutsCount = 0;
        public float simulatedTotalTimeSec = 0f;
        public float realElapsedTimeSec = 0f;

        [Header("RL Öğrenme Eğrisi (Epizot Geçmişi)")]
        public List<float> episodeRewardsHistory = new List<float>();
        public List<int> episodeOutcomeHistory = new List<int>(); // 1: Başarılı, 0: Ölüm/Timeout

        public List<TelemetryEventRecord> eventRecords = new List<TelemetryEventRecord>();
        public List<HotspotClusterInfo> detectedHotspots = new List<HotspotClusterInfo>();

        private int _gridWidth;
        private int _gridHeight;
        private int[,] _movementCounts;
        private int[,] _failureCounts;
        private float[,] _normalizedMovementDensity;
        private float[,] _normalizedFailureDensity;
        private Texture2D _cachedHeatmapTexture;

        public int GridWidth => _gridWidth;
        public int GridHeight => _gridHeight;
        public float CompletionRate => totalEpisodesRecorded > 0 ? (float)successfulEpisodes / totalEpisodesRecorded : 0f;

        private void Awake()
        {
            InitializeGrid();
        }

        public void InitializeGrid()
        {
            _gridWidth = Mathf.Max(4, Mathf.CeilToInt((sceneMaxBounds.x - sceneMinBounds.x) / gridCellSize));
            _gridHeight = Mathf.Max(4, Mathf.CeilToInt((sceneMaxBounds.y - sceneMinBounds.y) / gridCellSize));

            _movementCounts = new int[_gridWidth, _gridHeight];
            _failureCounts = new int[_gridWidth, _gridHeight];
            _normalizedMovementDensity = new float[_gridWidth, _gridHeight];
            _normalizedFailureDensity = new float[_gridWidth, _gridHeight];
        }

        public void ClearAllTelemetry()
        {
            InitializeGrid();
            eventRecords.Clear();
            detectedHotspots.Clear();
            episodeRewardsHistory.Clear();
            episodeOutcomeHistory.Clear();
            totalEpisodesRecorded = 0;
            successfulEpisodes = 0;
            spikeDeathsCount = 0;
            abyssFallsCount = 0;
            stuckTimeoutsCount = 0;
            simulatedTotalTimeSec = 0f;
            realElapsedTimeSec = 0f;
        }

        public void RecordEpisodeSummary(float totalEpisodeReward, bool succeeded)
        {
            episodeRewardsHistory.Add(totalEpisodeReward);
            episodeOutcomeHistory.Add(succeeded ? 1 : 0);
        }

        public bool WorldToGridIndex(Vector2 worldPos, out int gx, out int gy)
        {
            if (_movementCounts == null) InitializeGrid();
            gx = Mathf.FloorToInt((worldPos.x - sceneMinBounds.x) / gridCellSize);
            gy = Mathf.FloorToInt((worldPos.y - sceneMinBounds.y) / gridCellSize);
            return gx >= 0 && gx < _gridWidth && gy >= 0 && gy < _gridHeight;
        }

        public Vector2 GridIndexToWorldCenter(int gx, int gy)
        {
            return new Vector2(
                sceneMinBounds.x + (gx + 0.5f) * gridCellSize,
                sceneMinBounds.y + (gy + 0.5f) * gridCellSize
            );
        }

        public void RecordEvent(int episodeIdx, TelemetryEventType type, Vector2 pos, string platformId = "")
        {
            if (_movementCounts == null) InitializeGrid();

            eventRecords.Add(new TelemetryEventRecord
            {
                episodeIndex = episodeIdx,
                timestamp = Time.time,
                eventType = type,
                worldPosition = pos,
                platformId = platformId
            });

            if (WorldToGridIndex(pos, out int gx, out int gy))
            {
                if (type == TelemetryEventType.MoveSample || type == TelemetryEventType.JumpTakeoff)
                {
                    _movementCounts[gx, gy]++;
                }
                else if (type == TelemetryEventType.DeathSpike || type == TelemetryEventType.FallAbyss || type == TelemetryEventType.StuckTimeout)
                {
                    _failureCounts[gx, gy]++;
                }
            }

            switch (type)
            {
                case TelemetryEventType.DeathSpike:
                    spikeDeathsCount++;
                    totalEpisodesRecorded++;
                    break;
                case TelemetryEventType.FallAbyss:
                    abyssFallsCount++;
                    totalEpisodesRecorded++;
                    break;
                case TelemetryEventType.StuckTimeout:
                    stuckTimeoutsCount++;
                    totalEpisodesRecorded++;
                    break;
                case TelemetryEventType.GoalReached:
                    successfulEpisodes++;
                    totalEpisodesRecorded++;
                    break;
            }
        }

        public void ComputeNormalizedDensityMatrices()
        {
            if (_movementCounts == null) InitializeGrid();

            float maxLogMove = 0.0001f;
            float maxLogFail = 0.0001f;

            for (int x = 0; x < _gridWidth; x++)
            {
                for (int y = 0; y < _gridHeight; y++)
                {
                    float lm = Mathf.Log(1f + _movementCounts[x, y]);
                    float lf = Mathf.Log(1f + _failureCounts[x, y]);
                    if (lm > maxLogMove) maxLogMove = lm;
                    if (lf > maxLogFail) maxLogFail = lf;
                }
            }

            detectedHotspots.Clear();

            for (int x = 0; x < _gridWidth; x++)
            {
                for (int y = 0; y < _gridHeight; y++)
                {
                    _normalizedMovementDensity[x, y] = Mathf.Log(1f + _movementCounts[x, y]) / maxLogMove;
                    _normalizedFailureDensity[x, y] = Mathf.Log(1f + _failureCounts[x, y]) / maxLogFail;

                    if (_failureCounts[x, y] >= 2)
                    {
                        detectedHotspots.Add(new HotspotClusterInfo
                        {
                            worldCenter = GridIndexToWorldCenter(x, y),
                            failureType = "DEATH_OR_FALL_BOTTLENECK",
                            failureCount = _failureCounts[x, y],
                            nearestPlatformId = $"Grid({x},{y})"
                        });
                    }
                }
            }
        }

        public Texture2D GenerateHeatmapTexture(int mode = 2)
        {
            ComputeNormalizedDensityMatrices();

            if (_cachedHeatmapTexture == null || _cachedHeatmapTexture.width != _gridWidth || _cachedHeatmapTexture.height != _gridHeight)
            {
                _cachedHeatmapTexture = new Texture2D(_gridWidth, _gridHeight, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
            }

            for (int x = 0; x < _gridWidth; x++)
            {
                for (int y = 0; y < _gridHeight; y++)
                {
                    float moveVal = _normalizedMovementDensity[x, y];
                    float failVal = _normalizedFailureDensity[x, y];

                    Color pixelColor = Color.clear;
                    if (mode == 0 && moveVal > 0.02f)
                    {
                        pixelColor = EvaluateThermalGradient(moveVal * 0.7f, moveVal * 0.65f);
                    }
                    else if (mode == 1 && failVal > 0.02f)
                    {
                        pixelColor = new Color(1.0f, 0.15f, 0.1f, Mathf.Clamp(failVal * 0.85f, 0.25f, 0.88f));
                    }
                    else if (mode == 2)
                    {
                        if (failVal > 0.15f)
                        {
                            pixelColor = new Color(0.95f, 0.12f, 0.12f, Mathf.Clamp(failVal * 0.85f, 0.35f, 0.90f));
                        }
                        else if (moveVal > 0.02f)
                        {
                            pixelColor = EvaluateThermalGradient(moveVal * 0.65f, moveVal * 0.60f);
                        }
                    }

                    _cachedHeatmapTexture.SetPixel(x, y, pixelColor);
                }
            }

            _cachedHeatmapTexture.Apply();
            return _cachedHeatmapTexture;
        }

        private Color EvaluateThermalGradient(float t, float alpha)
        {
            t = Mathf.Clamp01(t);
            Color c;
            if (t < 0.33f)
                c = Color.Lerp(new Color(0.1f, 0.3f, 0.95f), new Color(0.0f, 0.85f, 0.85f), t / 0.33f);
            else if (t < 0.66f)
                c = Color.Lerp(new Color(0.0f, 0.85f, 0.85f), new Color(0.2f, 0.9f, 0.2f), (t - 0.33f) / 0.33f);
            else
                c = Color.Lerp(new Color(0.95f, 0.85f, 0.1f), new Color(0.95f, 0.15f, 0.1f), (t - 0.66f) / 0.34f);

            c.a = Mathf.Clamp01(alpha);
            return c;
        }

        public void ExportTelemetryReportJson(string filePath)
        {
            ComputeNormalizedDensityMatrices();
            string json = JsonUtility.ToJson(new TelemetryReportWrapper
            {
                totalEpisodes = totalEpisodesRecorded,
                successfulEpisodes = successfulEpisodes,
                completionRate = CompletionRate,
                spikeDeaths = spikeDeathsCount,
                abyssFalls = abyssFallsCount,
                stuckTimeouts = stuckTimeoutsCount,
                episodeRewards = episodeRewardsHistory.ToArray(),
                hotspots = detectedHotspots.ToArray()
            }, true);

            File.WriteAllText(filePath, json);
            Debug.Log($"[TelemetryLogger] Telemetri analiz raporu kaydedildi: {Path.GetFullPath(filePath)}");
        }

        [Serializable]
        private class TelemetryReportWrapper
        {
            public int totalEpisodes;
            public int successfulEpisodes;
            public float completionRate;
            public int spikeDeaths;
            public int abyssFalls;
            public int stuckTimeouts;
            public float[] episodeRewards;
            public HotspotClusterInfo[] hotspots;
        }
    }
}
