using System;
using System.Collections.Generic;
using UnityEngine;
using PlaytesterAI.Core;

namespace PlaytesterAI.Analytics
{
    /// <summary>
    /// İki platform (veya son platform ile FinishGoal) arasındaki geçiş analiz sonucunu tutan veri yapısı.
    /// </summary>
    [Serializable]
    public class PlatformTransitionResult
    {
        public string fromPlatformId;
        public string toPlatformId;
        public Vector2 jumpTakeoffPoint;
        public Vector2 targetLandingPoint;
        public float horizontalGap;
        public float verticalDelta;
        public float maxBallisticHorizontalReach;
        public float maxAllowedHorizontalReach;
        public float maxJumpApexHeight;
        public bool isKinematicallyReachable;
        public bool isPixelTightCoyoteJump;
        public bool isBlockedByObstacle;
        [Range(0f, 1f)]
        public float difficultyScore;
        public string diagnosisCode;
        public string suggestedFixMessage;
        public Vector2 suggestedPositionDelta;
    }

    /// <summary>
    /// Analitik Kinematik Doğrulama Motoru.
    /// Sahnedeki platformlar arasındaki yatay/dikey açıklıkları ve FinishGoal yüksekliğini
    /// Player'dan okunan gerçek fizik parametrelerine göre denetler;
    /// imkânsız veya aşırı zor (Coyote-Time gerektiren) atlayışları tespit edip grafik/gizmo üretir.
    /// </summary>
    public class KinematicAnalyzer : MonoBehaviour
    {
        [Header("Fizik Parametreleri Referansı")]
        public PlatformerPhysicsConfig physicsConfig = new PlatformerPhysicsConfig();

        [Header("Görselleştirme Ayarları (SceneView Gizmos)")]
        public bool drawReachableArcs = true;
        public bool drawImpossibleArcs = true;
        public bool drawSuggestedGhostPlatforms = true;
        [Range(10, 60)]
        public int arcSamplePoints = 28;

        [Header("Son Analiz Çıktıları (Salt Okunur)")]
        public List<PlatformTransitionResult> transitionResults = new List<PlatformTransitionResult>();
        public List<PlatformTransitionResult> impossibleGaps = new List<PlatformTransitionResult>();
        public List<PlatformTransitionResult> highRiskGaps = new List<PlatformTransitionResult>();
        public bool isGoalReachableFromStart = false;

        public static T[] FindAllInScene<T>() where T : UnityEngine.Object
        {
#if UNITY_2023_1_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType<T>();
#endif
        }

        public static T FindOneInScene<T>() where T : UnityEngine.Object
        {
#if UNITY_2023_1_OR_NEWER
            return UnityEngine.Object.FindFirstObjectByType<T>();
#else
            return UnityEngine.Object.FindObjectOfType<T>();
#endif
        }

        /// <summary>
        /// Sahnedeki tüm PlatformNode bileşenlerini ve FinishGoal noktasını tarayarak
        /// kinematik ulaşılabilirlik analizini çalıştırır.
        /// </summary>
        [ContextMenu("Kinematik Seviye Analizini Çalıştır")]
        public void AnalyzeCurrentScene()
        {
            PlatformNode[] allPlatforms = FindAllInScene<PlatformNode>();
            Array.Sort(allPlatforms, (a, b) => a.sequenceIndex.CompareTo(b.sequenceIndex));

            transitionResults.Clear();
            impossibleGaps.Clear();
            highRiskGaps.Clear();

            if (allPlatforms.Length == 0)
            {
                Debug.LogWarning("[KinematicAnalyzer] Sahnede analiz edilecek PlatformNode bulunamadı.");
                return;
            }

            Dictionary<string, List<string>> adjacencyList = new Dictionary<string, List<string>>();
            string startPlatId = allPlatforms[0].platformId;
            string goalPlatId = allPlatforms[allPlatforms.Length - 1].platformId;

            foreach (var p in allPlatforms)
            {
                if (!adjacencyList.ContainsKey(p.platformId))
                    adjacencyList[p.platformId] = new List<string>();
                if (p.isStartPlatform) startPlatId = p.platformId;
                if (p.isGoalPlatform) goalPlatId = p.platformId;
            }

            for (int i = 0; i < allPlatforms.Length - 1; i++)
            {
                PlatformNode pFrom = allPlatforms[i];
                PlatformNode pTo = allPlatforms[i + 1];

                PlatformTransitionResult res = EvaluateTransition(pFrom, pTo);
                transitionResults.Add(res);

                if (res.isKinematicallyReachable && !res.isBlockedByObstacle)
                {
                    adjacencyList[pFrom.platformId].Add(pTo.platformId);
                    if (res.isPixelTightCoyoteJump)
                    {
                        highRiskGaps.Add(res);
                    }
                }
                else
                {
                    impossibleGaps.Add(res);
                }
            }

            // FinishGoal yüksekliği ve son platformdan erişilebilirliği kontrol et
            CheckFinishGoalReachability(allPlatforms[allPlatforms.Length - 1]);

            isGoalReachableFromStart = (allPlatforms.Length == 1 || CheckGraphConnectivityBFS(adjacencyList, startPlatId, goalPlatId))
                                       && impossibleGaps.Count == 0;

            Debug.Log($"[KinematicAnalyzer] Analiz tamamlandı: Toplam Geçiş = {transitionResults.Count}, " +
                      $"İmkânsız Geçiş = {impossibleGaps.Count}, Sınırda (Coyote-Time) Geçiş = {highRiskGaps.Count}, " +
                      $"Bölüm Sonuna Ulaşılabilir mi? = {(isGoalReachableFromStart ? "EVET" : "HAYIR (Tasarım Hatası!)")}");
        }

        private void CheckFinishGoalReachability(PlatformNode lastPlat)
        {
            if (lastPlat == null) return;
            HazardZone[] hazards = FindAllInScene<HazardZone>();
            HazardZone goalHz = null;
            foreach (var hz in hazards)
            {
                if (hz != null && hz.zoneType == HazardType.GoalFlag)
                {
                    goalHz = hz;
                    break;
                }
            }
            if (goalHz == null) return;

            Bounds gb = goalHz.WorldBounds;
            float requiredFootY = gb.min.y - (physicsConfig.characterSize.y * 0.85f);
            float dyGoal = Mathf.Max(0f, requiredFootY - lastPlat.TopY);
            float hMax = physicsConfig.MaxJumpHeight;

            if (dyGoal > hMax)
            {
                float excessY = (dyGoal - hMax) + 0.25f;
                var goalRes = new PlatformTransitionResult
                {
                    fromPlatformId = lastPlat.platformId,
                    toPlatformId = goalHz.gameObject.name,
                    jumpTakeoffPoint = new Vector2(Mathf.Clamp(gb.center.x, lastPlat.TopLeftCorner.x, lastPlat.TopRightCorner.x), lastPlat.TopY),
                    targetLandingPoint = new Vector2(gb.center.x, gb.min.y),
                    horizontalGap = 0f,
                    verticalDelta = dyGoal,
                    maxBallisticHorizontalReach = physicsConfig.MaxFlatHorizontalReach,
                    maxAllowedHorizontalReach = physicsConfig.MaxFlatEffectiveReach,
                    maxJumpApexHeight = hMax,
                    isKinematicallyReachable = false,
                    difficultyScore = 1.0f,
                    diagnosisCode = "UNREACHABLE_GOAL_HEIGHT",
                    suggestedPositionDelta = new Vector2(0f, -excessY),
                    suggestedFixMessage = $"Hedef '{goalHz.gameObject.name}' ({dyGoal:F2}m yüksekte), karakterin maksimum zıplama yüksekliğini ({hMax:F2}m) aşıyor!"
                };
                transitionResults.Add(goalRes);
                impossibleGaps.Add(goalRes);
            }
        }

        public PlatformTransitionResult EvaluateTransition(PlatformNode pFrom, PlatformNode pTo)
        {
            PlatformTransitionResult result = new PlatformTransitionResult
            {
                fromPlatformId = pFrom.platformId,
                toPlatformId = pTo.platformId,
                maxJumpApexHeight = physicsConfig.MaxJumpHeight
            };

            bool movingRight = pTo.WorldBounds.center.x >= pFrom.WorldBounds.center.x;
            Vector2 takeoff = movingRight ? pFrom.TopRightCorner : pFrom.TopLeftCorner;
            Vector2 landing = movingRight ? pTo.TopLeftCorner : pTo.TopRightCorner;

            float dx = Mathf.Max(0f, movingRight ? (landing.x - takeoff.x) : (takeoff.x - landing.x));
            float dy = landing.y - takeoff.y;

            result.jumpTakeoffPoint = takeoff;
            result.targetLandingPoint = landing;
            result.horizontalGap = dx;
            result.verticalDelta = dy;

            float hMax = physicsConfig.MaxJumpHeight;
            float ballisticReachAtDy = physicsConfig.EvaluateMaxHorizontalReachAtHeight(dy);
            float effectiveReachAtDy = physicsConfig.EvaluateMaxEffectiveReachAtHeight(dy);

            result.maxBallisticHorizontalReach = Mathf.Max(0f, ballisticReachAtDy);
            result.maxAllowedHorizontalReach = Mathf.Max(0f, effectiveReachAtDy);

            if (dy > hMax)
            {
                result.isKinematicallyReachable = false;
                result.difficultyScore = 1.0f;
                float excessY = (dy - hMax) + 0.25f;
                result.diagnosisCode = "UNREACHABLE_VERTICAL_HEIGHT";
                result.suggestedPositionDelta = new Vector2(0f, -excessY);
                result.suggestedFixMessage = $"{pTo.platformId} platformu (Δy={dy:F2}m) maksimum zıplama yüksekliğini ({hMax:F2}m) aşıyor. " +
                                             $"En az {excessY:F2}m aşağı indirilmeli.";
                return result;
            }

            if (dx > effectiveReachAtDy)
            {
                result.isKinematicallyReachable = false;
                result.difficultyScore = 1.0f;
                float excessX = (dx - ballisticReachAtDy) + 0.35f;
                float moveDirX = movingRight ? -excessX : excessX;
                result.diagnosisCode = "UNREACHABLE_HORIZONTAL_GAP";
                result.suggestedPositionDelta = new Vector2(moveDirX, 0f);
                result.suggestedFixMessage = $"{pFrom.platformId} -> {pTo.platformId} yatay açıklığı ({dx:F2}m), karakterin maksimum " +
                                             $"efektif zıplama menzilini ({effectiveReachAtDy:F2}m) aşıyor! {pTo.platformId} en az {excessX:F2}m yaklaştırılmalı.";
                return result;
            }

            result.isKinematicallyReachable = true;
            result.difficultyScore = effectiveReachAtDy > 0.01f ? Mathf.Clamp01(dx / effectiveReachAtDy) : 0f;
            result.isBlockedByObstacle = CheckTrajectoryObstacleCollision(takeoff, landing, out string blockerName);

            if (result.isBlockedByObstacle)
            {
                result.difficultyScore = 1.0f;
                result.diagnosisCode = $"BLOCKED_BY_OBSTACLE ({blockerName})";
                result.suggestedPositionDelta = new Vector2(0f, -0.5f);
                result.suggestedFixMessage = $"{pFrom.platformId} -> {pTo.platformId} geçişi kinematik zarf içinde ancak " +
                                             $"zıplama yörüngesi '{blockerName}' engeli tarafından kesiliyor.";
            }
            else if (dx > ballisticReachAtDy)
            {
                result.isPixelTightCoyoteJump = true;
                float tightDelta = dx - ballisticReachAtDy;
                result.diagnosisCode = "PIXEL_TIGHT_COYOTE_JUMP";
                result.suggestedPositionDelta = new Vector2(movingRight ? -(tightDelta + 0.4f) : (tightDelta + 0.4f), 0f);
                result.suggestedFixMessage = $"[SINIRDA / RİSKLİ GEÇİŞ] {pFrom.platformId} -> {pTo.platformId} açıklığı ({dx:F2}m), saf balistik menzili ({ballisticReachAtDy:F2}m) aşıyor; " +
                                             $"sadece son anda Coyote-Time / Collider kenar taşması ile (Efektif sınır: {effectiveReachAtDy:F2}m) geçilebilir!";
            }
            else
            {
                // Alt platforma zıplamadan serbest düşüşle (Drop-Down) inilebiliyor mu kontrol et:
                bool canFreeFallDrop = false;
                if (dy < -0.65f)
                {
                    float tDrop = Mathf.Sqrt((2f * Mathf.Abs(dy)) / physicsConfig.EffectiveGravity);
                    float dropHoriz = physicsConfig.maxMoveSpeed * tDrop;
                    float dropLandX = takeoff.x + (movingRight ? 1f : -1f) * (dropHoriz + physicsConfig.characterSize.x * 0.35f);
                    Bounds toB = pTo.WorldBounds;
                    if (dropLandX >= toB.min.x - 0.35f && dropLandX <= toB.max.x + 0.35f)
                    {
                        canFreeFallDrop = true;
                    }
                }

                if (canFreeFallDrop)
                {
                    result.diagnosisCode = "VALID_DROP_DOWN";
                    result.suggestedPositionDelta = Vector2.zero;
                    result.suggestedFixMessage = $"Düşerek Geçiş Uygun (Zıplamadan Serbest Düşüş: Δx={dx:F2}m, Δy={dy:F2}m).";
                }
                else
                {
                    result.diagnosisCode = "VALID_REACHABLE";
                    result.suggestedPositionDelta = Vector2.zero;
                    result.suggestedFixMessage = $"Zıplayarak Geçiş Uygun ({dx:F2}m / Maks: {ballisticReachAtDy:F2}m, Zorluk: %{(result.difficultyScore * 100f):F0}).";
                }
            }

            return result;
        }

        private bool CheckTrajectoryObstacleCollision(Vector2 start, Vector2 end, out string obstacleName)
        {
            obstacleName = string.Empty;
            HazardZone[] hazards = FindAllInScene<HazardZone>();
            if (hazards.Length == 0) return false;

            float dx = Mathf.Abs(end.x - start.x);
            float dir = Mathf.Sign(end.x - start.x);
            float vx = Mathf.Max(0.5f, physicsConfig.maxMoveSpeed);
            float totalTime = Mathf.Max(0.15f, dx / vx);
            float g = physicsConfig.EffectiveGravity;
            float v0y = physicsConfig.jumpVelocity;

            for (int step = 2; step < arcSamplePoints - 2; step++)
            {
                float t = (step / (float)arcSamplePoints) * totalTime;
                float x = start.x + dir * vx * t;
                float y = start.y + v0y * t - 0.5f * g * t * t;
                Vector2 samplePos = new Vector2(x, y + physicsConfig.characterSize.y * 0.4f);

                foreach (var hz in hazards)
                {
                    if (hz != null && hz.zoneType == HazardType.CeilingObstacle)
                    {
                        Collider2D col = hz.Collider;
                        if (col != null && col.bounds.Contains(samplePos))
                        {
                            obstacleName = hz.gameObject.name;
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private bool CheckGraphConnectivityBFS(Dictionary<string, List<string>> adj, string startId, string goalId)
        {
            if (!adj.ContainsKey(startId)) return false;
            HashSet<string> visited = new HashSet<string>();
            Queue<string> queue = new Queue<string>();

            queue.Enqueue(startId);
            visited.Add(startId);

            while (queue.Count > 0)
            {
                string curr = queue.Dequeue();
                if (curr == goalId) return true;

                if (adj.TryGetValue(curr, out List<string> neighbors))
                {
                    foreach (string next in neighbors)
                    {
                        if (!visited.Contains(next))
                        {
                            visited.Add(next);
                            queue.Enqueue(next);
                        }
                    }
                }
            }
            return false;
        }

        private void OnDrawGizmos()
        {
            if (transitionResults == null || transitionResults.Count == 0)
                return;

            float g = physicsConfig.EffectiveGravity;
            float v0y = physicsConfig.jumpVelocity;
            float vx = Mathf.Max(0.5f, physicsConfig.maxMoveSpeed);

            foreach (var tr in transitionResults)
            {
                bool valid = tr.isKinematicallyReachable && !tr.isBlockedByObstacle;
                if (valid && !drawReachableArcs) continue;
                if (!valid && !drawImpossibleArcs) continue;

                if (!valid)
                    Gizmos.color = new Color(0.95f, 0.2f, 0.2f, 0.95f); // Kırmızı: İmkansız
                else if (tr.isPixelTightCoyoteJump)
                    Gizmos.color = new Color(1.0f, 0.65f, 0.1f, 0.95f); // Turuncu: Coyote-Time Sınırda
                else if (tr.diagnosisCode == "VALID_DROP_DOWN")
                    Gizmos.color = new Color(0.1f, 0.85f, 0.95f, 0.95f); // Turkuaz: Zıplamadan Düşerek Geçiş
                else
                    Gizmos.color = new Color(0.15f, 0.85f, 0.35f, 0.9f); // Yeşil: Zıplayarak Geçilebilir

                Vector2 start = tr.jumpTakeoffPoint;
                float dir = Mathf.Sign(tr.targetLandingPoint.x - start.x);
                if (Mathf.Approximately(dir, 0f)) dir = 1f;

                bool isDropDown = (tr.diagnosisCode == "VALID_DROP_DOWN");
                float effectiveV0y = isDropDown ? 0f : v0y;
                float maxTime = isDropDown
                    ? Mathf.Sqrt((2f * Mathf.Abs(tr.verticalDelta)) / g)
                    : (valid
                        ? Mathf.Clamp(tr.horizontalGap / vx, 0.2f, 2.15f * physicsConfig.TimeToApex)
                        : 1.95f * physicsConfig.TimeToApex);

                Vector3 prevPt = start;
                for (int i = 1; i <= arcSamplePoints; i++)
                {
                    float t = (i / (float)arcSamplePoints) * maxTime;
                    float x = start.x + dir * vx * t;
                    float y = start.y + effectiveV0y * t - 0.5f * g * t * t;
                    Vector3 nextPt = new Vector3(x, y, 0f);
                    Gizmos.DrawLine(prevPt, nextPt);
                    prevPt = nextPt;
                }

                if ((!valid || tr.isPixelTightCoyoteJump) && drawSuggestedGhostPlatforms && tr.suggestedPositionDelta.sqrMagnitude > 0.001f)
                {
                    Gizmos.color = new Color(1.0f, 0.85f, 0.1f, 0.65f);
                    Vector3 ghostLanding = (Vector3)(tr.targetLandingPoint + tr.suggestedPositionDelta);
                    Gizmos.DrawWireSphere(ghostLanding, 0.32f);
                    Gizmos.DrawLine(tr.targetLandingPoint, ghostLanding);
                }
            }
        }
    }
}
