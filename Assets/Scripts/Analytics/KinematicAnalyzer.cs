using System;
using System.Collections.Generic;
using UnityEngine;
using PlaytesterAI.Core;

namespace PlaytesterAI.Analytics
{
    /// <summary>
    /// İki platform (veya son platform ile hedef) arasındaki geçişin analitik + ampirik (hibrit) analiz sonucu.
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
        [Tooltip("Bu ardışık geçiş imkânsız olsa bile tam erişilebilirlik grafında başlangıçtan hedefe başka bir yol var mı?")]
        public bool hasAlternativeRoute;
        [Range(0f, 1f)]
        public float difficultyScore;
        public string diagnosisCode;
        public string suggestedFixMessage;
        public Vector2 suggestedPositionDelta;

        [Header("Ampirik (Ajan Denemeleri)")]
        public int empiricalAttempts;
        public int empiricalSuccesses;
        public float empiricalRate = -1f;
        public string hybridVerdict = "NOT_EVALUATED";
    }

    /// <summary>
    /// Analitik Kinematik Doğrulama Motoru.
    ///
    /// Karakterin fizik parametrelerinden (v_max, v_0y, g·s_g, coyote time, çarpışma kutusu) kinematik zarfı hesaplar ve
    ///  (1) tasarımcının amaçladığı ardışık platform dizisindeki her geçişi,
    ///  (2) tüm platform çiftleri arasındaki tam erişilebilirlik grafını (BFS ile başlangıç → hedef bağlantısı)
    /// denetler. Ajanın ampirik geçiş istatistikleri <see cref="MergeEmpiricalResults"/> ile birleştirilerek her geçiş için
    /// hibrit bir hüküm (OK / HARD / CONFIRMED_IMPOSSIBLE / ANALYTIC_FALSE_POSITIVE / SUSPECT_BLOCKED) üretilir.
    /// </summary>
    public class KinematicAnalyzer : MonoBehaviour
    {
        [Header("Fizik Parametreleri Referansı")]
        public PlatformerPhysicsConfig physicsConfig = new PlatformerPhysicsConfig();

        [Tooltip("Boşsa tüm sahne analiz edilir.")]
        public PlaytesterLevelContext context;

        [Header("Model Düzeltmeleri")]
        [Tooltip("Box2D yarı-örtük Euler integrasyonu kullandığından ayrık tepe yüksekliği analitik değerden ≈ v0·Δt/2 düşüktür. " +
                 "Açıkken zarf, etkin kalkış hızı v0' = v0 − g·Δt/2 ile hesaplanır (kâhin deneyiyle doğrulanmıştır).")]
        public bool discreteTimeCorrection = true;
        [Tooltip("Sadece-zıplama (otomatik koşu) mekaniği: havada yatay kontrol yoktur; alçak ve dar hedeflerde 'aşma' (overshoot) denetlenir.")]
        public bool noAirControl = false;

        private PlatformerPhysicsConfig _cfgCache;
        private float _cfgKey = float.NaN;

        /// <summary>Analizde kullanılan (gerekirse ayrık-zaman düzeltmeli) fizik konfigürasyonu.</summary>
        public PlatformerPhysicsConfig Cfg
        {
            get
            {
                float dt = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : 0.02f;
                float key = physicsConfig.jumpVelocity * 31f + physicsConfig.EffectiveGravity * 17f + physicsConfig.maxMoveSpeed * 7f +
                            physicsConfig.coyoteTime * 3f + physicsConfig.characterSize.x * 5f + physicsConfig.characterSize.y * 11f +
                            dt * 13f + (discreteTimeCorrection ? 1f : 0f);
                if (_cfgCache == null || key != _cfgKey)
                {
                    _cfgCache = physicsConfig.Clone();
                    if (discreteTimeCorrection)
                        _cfgCache.jumpVelocity = Mathf.Max(0.1f, physicsConfig.jumpVelocity - 0.5f * physicsConfig.EffectiveGravity * dt);
                    _cfgKey = key;
                }
                return _cfgCache;
            }
        }

        [Header("Görselleştirme Ayarları (SceneView Gizmos)")]
        public bool drawReachableArcs = true;
        public bool drawImpossibleArcs = true;
        public bool drawSuggestedGhostPlatforms = true;
        [Range(10, 60)]
        public int arcSamplePoints = 28;

        [Header("Hibrit Hüküm Eşikleri")]
        [Tooltip("Ampirik başarı oranı bunun altındaysa analitik olarak mümkün geçiş 'HARD' (zor) sayılır.")]
        public float hardRateThreshold = 0.5f;
        [Tooltip("Analitik olarak mümkün ama hiç başarılamayan geçişin 'SUSPECT_BLOCKED' sayılması için gereken en az deneme.")]
        public int minAttemptsForSuspect = 10;

        [Header("Son Analiz Çıktıları (Salt Okunur)")]
        public List<PlatformTransitionResult> transitionResults = new List<PlatformTransitionResult>();
        public List<PlatformTransitionResult> impossibleGaps = new List<PlatformTransitionResult>();
        public List<PlatformTransitionResult> highRiskGaps = new List<PlatformTransitionResult>();
        public bool isGoalReachableFromStart = false;
        public bool isIntendedSequenceFullyReachable = false;
        public int analyzedPlatformCount;
        public int reachableGraphEdges;

        // ---- Sahne sorgu yardımcıları (eski API çağrıları kaldırıldı) ----
        public static T[] FindAllInScene<T>() where T : UnityEngine.Object => PlaytesterSceneQuery.FindAll<T>();
        public static T FindOneInScene<T>() where T : UnityEngine.Object => PlaytesterSceneQuery.FindOne<T>();

        private PlatformNode[] GetPlatforms()
        {
            PlatformNode[] plats;
            if (context != null)
            {
                context.Refresh();
                plats = (PlatformNode[])context.orderedPlatforms.Clone();
            }
            else
            {
                plats = FindAllInScene<PlatformNode>();
                Array.Sort(plats, (a, b) => a.sequenceIndex.CompareTo(b.sequenceIndex));
            }
            return plats;
        }

        private HazardZone[] GetHazards() => context != null ? context.hazards : FindAllInScene<HazardZone>();

        [ContextMenu("Kinematik Seviye Analizini Çalıştır")]
        public void AnalyzeCurrentScene()
        {
            PlatformNode[] plats = GetPlatforms();
            HazardZone[] hazards = GetHazards();

            transitionResults.Clear();
            impossibleGaps.Clear();
            highRiskGaps.Clear();
            analyzedPlatformCount = plats.Length;
            reachableGraphEdges = 0;

            if (plats.Length == 0)
            {
                isGoalReachableFromStart = false;
                isIntendedSequenceFullyReachable = false;
                Debug.LogWarning("[KinematicAnalyzer] Sahnede analiz edilecek PlatformNode bulunamadı.");
                return;
            }

            int startIdx = 0, goalIdx = plats.Length - 1;
            for (int i = 0; i < plats.Length; i++)
            {
                if (plats[i].isStartPlatform) startIdx = i;
                if (plats[i].isGoalPlatform) goalIdx = i;
            }

            // (1) Tam erişilebilirlik grafı: tüm sıralı (i, j) çiftleri.
            List<int>[] adj = new List<int>[plats.Length];
            for (int i = 0; i < plats.Length; i++)
            {
                adj[i] = new List<int>();
                for (int j = 0; j < plats.Length; j++)
                {
                    if (i == j) continue;
                    PlatformTransitionResult r = EvaluateTransition(plats[i], plats[j], hazards);
                    if (r.isKinematicallyReachable && !r.isBlockedByObstacle)
                    {
                        adj[i].Add(j);
                        reachableGraphEdges++;
                    }
                }
            }

            // (2) Tasarımcının amaçladığı ardışık dizi.
            for (int i = 0; i < plats.Length - 1; i++)
            {
                PlatformTransitionResult res = EvaluateTransition(plats[i], plats[i + 1], hazards);
                transitionResults.Add(res);
                if (res.isKinematicallyReachable && !res.isBlockedByObstacle)
                {
                    if (res.isPixelTightCoyoteJump) highRiskGaps.Add(res);
                }
                else
                {
                    impossibleGaps.Add(res);
                }
            }

            bool goalHeightOk = CheckFinishGoalReachability(plats[goalIdx], hazards);
            bool graphConnected = plats.Length == 1 || Bfs(adj, startIdx, goalIdx);
            isGoalReachableFromStart = graphConnected && goalHeightOk;
            isIntendedSequenceFullyReachable = impossibleGaps.Count == 0;

            // Ardışık geçiş imkânsız ama grafın geri kalanı üzerinden hedefe varılabiliyorsa bunu not et.
            foreach (var gap in impossibleGaps)
                gap.hasAlternativeRoute = isGoalReachableFromStart && gap.diagnosisCode != "UNREACHABLE_GOAL_HEIGHT";

            Debug.Log($"[KinematicAnalyzer] {plats.Length} platform, {reachableGraphEdges} erişilebilir yönlü kenar; ardışık geçiş = {transitionResults.Count}, " +
                      $"imkânsız = {impossibleGaps.Count}, sınırda = {highRiskGaps.Count}; hedefe ulaşılabilir mi? {(isGoalReachableFromStart ? "EVET" : "HAYIR")}");
        }

        private bool CheckFinishGoalReachability(PlatformNode lastPlat, HazardZone[] hazards)
        {
            if (lastPlat == null) return false;
            HazardZone goalHz = null;
            foreach (var hz in hazards)
            {
                if (hz != null && hz.zoneType == HazardType.GoalFlag) { goalHz = hz; break; }
            }
            if (goalHz == null) return true;

            Bounds gb = goalHz.WorldBounds;
            // Karakterin üst kenarı hedef kutusunun alt kenarına değebiliyorsa hedefe ulaşılmış sayılır.
            float requiredFeetRise = gb.min.y - Cfg.characterSize.y - lastPlat.TopY;
            float hMax = Cfg.MaxJumpHeight;
            if (requiredFeetRise <= hMax) return true;

            float excessY = (requiredFeetRise - hMax) + 0.25f;
            var goalRes = new PlatformTransitionResult
            {
                fromPlatformId = lastPlat.platformId,
                toPlatformId = goalHz.gameObject.name,
                jumpTakeoffPoint = new Vector2(Mathf.Clamp(gb.center.x, lastPlat.TopLeftCorner.x, lastPlat.TopRightCorner.x), lastPlat.TopY),
                targetLandingPoint = new Vector2(gb.center.x, gb.min.y),
                horizontalGap = 0f,
                verticalDelta = requiredFeetRise,
                maxBallisticHorizontalReach = Cfg.MaxFlatHorizontalReach,
                maxAllowedHorizontalReach = Cfg.MaxFlatEffectiveReach,
                maxJumpApexHeight = hMax,
                isKinematicallyReachable = false,
                difficultyScore = 1.0f,
                diagnosisCode = "UNREACHABLE_GOAL_HEIGHT",
                suggestedPositionDelta = new Vector2(0f, -excessY),
                suggestedFixMessage = $"Hedef '{goalHz.gameObject.name}' karakterin ulaşabileceği yüksekliği {requiredFeetRise - hMax:F2} m aşıyor; en az {excessY:F2} m alçaltılmalı."
            };
            transitionResults.Add(goalRes);
            impossibleGaps.Add(goalRes);
            return false;
        }

        public PlatformTransitionResult EvaluateTransition(PlatformNode pFrom, PlatformNode pTo) => EvaluateTransition(pFrom, pTo, GetHazards());

        /// <summary>
        /// Tek bir geçişi değerlendirir. Kalkış: kaynak platformun hedefe bakan üst köşesi; iniş: hedef platformun
        /// kaynağa bakan üst köşesi. Δy ≤ h_max ve yatay boşluk ≤ R_eff(Δy) ise geçiş zarf içindedir.
        /// R(Δy), parabolün inen kolunun büyük kökünden hesaplanır (yükselen kol küçük Δx'lerde yanlış "imkânsız"
        /// sonucu verdiğinden kullanılmaz).
        /// </summary>
        public PlatformTransitionResult EvaluateTransition(PlatformNode pFrom, PlatformNode pTo, HazardZone[] hazards)
        {
            PlatformTransitionResult result = new PlatformTransitionResult
            {
                fromPlatformId = pFrom.platformId,
                toPlatformId = pTo.platformId,
                maxJumpApexHeight = Cfg.MaxJumpHeight
            };

            Bounds a = pFrom.WorldBounds, b = pTo.WorldBounds;
            bool movingRight = b.center.x >= a.center.x;
            Vector2 takeoff = movingRight ? pFrom.TopRightCorner : pFrom.TopLeftCorner;
            Vector2 landing = movingRight ? pTo.TopLeftCorner : pTo.TopRightCorner;

            float dx = Mathf.Max(0f, movingRight ? (landing.x - takeoff.x) : (takeoff.x - landing.x));
            float dy = pTo.TopY - pFrom.TopY;
            float overlap = Mathf.Min(a.max.x, b.max.x) - Mathf.Max(a.min.x, b.min.x);

            result.jumpTakeoffPoint = takeoff;
            result.targetLandingPoint = landing;
            result.horizontalGap = dx;
            result.verticalDelta = dy;

            float hMax = Cfg.MaxJumpHeight;
            float ballisticReachAtDy = Cfg.EvaluateMaxHorizontalReachAtHeight(dy);
            float effectiveReachAtDy = Cfg.EvaluateMaxEffectiveReachAtHeight(dy);
            result.maxBallisticHorizontalReach = Mathf.Max(0f, ballisticReachAtDy);
            result.maxAllowedHorizontalReach = Mathf.Max(0f, effectiveReachAtDy);

            if (dy > hMax)
            {
                result.isKinematicallyReachable = false;
                result.difficultyScore = 1.0f;
                float excessY = (dy - hMax) + 0.25f;
                result.diagnosisCode = "UNREACHABLE_VERTICAL_HEIGHT";
                result.suggestedPositionDelta = new Vector2(0f, -excessY);
                result.suggestedFixMessage = $"{pTo.platformId} platformu (Δy={dy:F2} m) maksimum zıplama yüksekliğini ({hMax:F2} m) aşıyor; en az {excessY:F2} m aşağı indirilmeli.";
                return result;
            }

            // Üst üste binen platformlar: hedef yukarıdaysa, kaynak platform hedefin en az bir yanından karakter genişliği
            // kadar taşmalıdır; aksi hâlde karakter hedefin altına çarpar (tavan).
            if (overlap > 0f && dy > Cfg.characterSize.y + 0.1f)
            {
                float charW = Cfg.characterSize.x;
                bool sticksOut = (a.min.x <= b.min.x - charW) || (a.max.x >= b.max.x + charW);
                if (!sticksOut)
                {
                    result.isKinematicallyReachable = false;
                    result.difficultyScore = 1.0f;
                    result.diagnosisCode = "BLOCKED_BY_OVERHANG";
                    result.suggestedPositionDelta = new Vector2(movingRight ? charW + 0.3f : -(charW + 0.3f), 0f);
                    result.suggestedFixMessage = $"{pTo.platformId}, {pFrom.platformId}'in tam üstünde; karakter zıplarken alt yüzeye çarpar.";
                    return result;
                }
                dx = 0f;
                result.horizontalGap = 0f;
            }

            if (dx > effectiveReachAtDy)
            {
                result.isKinematicallyReachable = false;
                result.difficultyScore = 1.0f;
                float excessX = (dx - ballisticReachAtDy) + 0.35f;
                result.diagnosisCode = "UNREACHABLE_HORIZONTAL_GAP";
                result.suggestedPositionDelta = new Vector2(movingRight ? -excessX : excessX, 0f);
                result.suggestedFixMessage = $"{pFrom.platformId} → {pTo.platformId} yatay boşluğu ({dx:F2} m) efektif menzili ({effectiveReachAtDy:F2} m) aşıyor; {pTo.platformId} en az {excessX:F2} m yaklaştırılmalı.";
                return result;
            }

            if (noAirControl && dy < -0.1f && overlap <= 0f)
            {
                float minLand = MinLandingDisplacementNoAirControl(a, movingRight, dy);
                float farEdge = movingRight ? b.max.x - takeoff.x : takeoff.x - b.min.x;
                if (minLand - Cfg.characterSize.x * 0.5f > farEdge - 0.05f)
                {
                    result.isKinematicallyReachable = false;
                    result.difficultyScore = 1.0f;
                    float excess = minLand - Cfg.characterSize.x * 0.5f - farEdge + 0.4f;
                    result.diagnosisCode = "OVERSHOOT_NO_AIR_CONTROL";
                    result.suggestedPositionDelta = new Vector2(movingRight ? excess : -excess, 0f);
                    result.suggestedFixMessage = $"{pTo.platformId} çok dar/çok alçak: hava kontrolü olmayan karakter en erken {minLand:F2} m ileride iner, platform {farEdge:F2} m'de bitiyor. Hedef {excess:F2} m uzatılmalı/kaydırılmalı.";
                    return result;
                }
            }

            result.isKinematicallyReachable = true;
            result.difficultyScore = effectiveReachAtDy > 0.01f ? Mathf.Clamp01(dx / effectiveReachAtDy) : 0f;
            result.isBlockedByObstacle = CheckTrajectoryObstacleCollision(takeoff, landing, hazards, out string blockerName);

            if (result.isBlockedByObstacle)
            {
                result.difficultyScore = 1.0f;
                result.diagnosisCode = $"BLOCKED_BY_OBSTACLE ({blockerName})";
                result.suggestedPositionDelta = new Vector2(0f, -0.5f);
                result.suggestedFixMessage = $"{pFrom.platformId} → {pTo.platformId} geçişi zarf içinde ancak zıplama yayı '{blockerName}' tarafından kesiliyor.";
            }
            else if (dx > ballisticReachAtDy)
            {
                result.isPixelTightCoyoteJump = true;
                float tight = dx - ballisticReachAtDy;
                result.diagnosisCode = "PIXEL_TIGHT_COYOTE_JUMP";
                result.suggestedPositionDelta = new Vector2(movingRight ? -(tight + 0.4f) : (tight + 0.4f), 0f);
                result.suggestedFixMessage = $"[SINIRDA] {pFrom.platformId} → {pTo.platformId} boşluğu ({dx:F2} m) saf balistik menzili ({ballisticReachAtDy:F2} m) aşıyor; yalnızca coyote time / kutu taşmasıyla (≤ {effectiveReachAtDy:F2} m) geçilebilir.";
            }
            else if (dy < -0.65f && CanFreeFallDrop(takeoff, movingRight, dy, b))
            {
                result.diagnosisCode = "VALID_DROP_DOWN";
                result.suggestedFixMessage = $"Zıplamadan düşerek geçilebilir (Δx={dx:F2} m, Δy={dy:F2} m).";
            }
            else
            {
                result.diagnosisCode = "VALID_REACHABLE";
                result.suggestedFixMessage = $"Zıplayarak geçilebilir ({dx:F2} m / maks {ballisticReachAtDy:F2} m, zorluk %{result.difficultyScore * 100f:F0}).";
            }
            return result;
        }

        /// <summary>
        /// Hava kontrolü olmayan karakter için, kaynak kenarından itibaren (gövde merkezinin) en erken iniş yatay mesafesi.
        /// Adaylar: kenardan serbest düşüş ve farklı kesme sürelerine sahip zıplamalar (y=0 seviyesini kenarı geçtikten sonra
        /// aşağı doğru hızla kesen yörüngeler daha erken iner). Kalkış için kaynak platformun uzunluğu kadar koşu payı vardır.
        /// </summary>
        private float MinLandingDisplacementNoAirControl(Bounds src, bool movingRight, float dy)
        {
            PlatformerPhysicsConfig c = Cfg;
            float g = c.EffectiveGravity, v = Mathf.Max(0.1f, c.maxMoveSpeed), halfW = c.characterSize.x * 0.5f;
            float drop = -dy;
            float runUp = Mathf.Max(0f, src.size.x - c.characterSize.x);   // kenardan geriye kalkış yapılabilecek en uzak mesafe
            float best = halfW + v * Mathf.Sqrt(2f * drop / g);                 // serbest düşüş
            for (int k = 0; k <= 12; k++)
            {
                float hold = k == 12 ? float.PositiveInfinity : 0.02f + k * 0.03f;
                float vy0 = c.jumpVelocity;
                float tApexFull = vy0 / g;
                float vyAfterCut, tUp;
                float yAtCut;
                if (hold >= tApexFull) { vyAfterCut = 0f; tUp = tApexFull; yAtCut = vy0 * vy0 / (2f * g); }
                else
                {
                    yAtCut = vy0 * hold - 0.5f * g * hold * hold;
                    vyAfterCut = (vy0 - g * hold) * c.jumpCutMultiplier;
                    tUp = hold + vyAfterCut / g;
                }
                float apex = yAtCut + vyAfterCut * vyAfterCut / (2f * g);
                float tDownToZero = Mathf.Sqrt(2f * apex / g);
                float flightToZero = tUp + tDownToZero;
                float vyAtZero = g * tDownToZero;
                float crossFromEdge = Mathf.Max(halfW, v * flightToZero - runUp);  // y=0 seviyesini kenarı geçtikten sonra kes
                float t2 = (-vyAtZero + Mathf.Sqrt(vyAtZero * vyAtZero + 2f * g * drop)) / g;
                best = Mathf.Min(best, crossFromEdge + v * t2);
            }
            return best;
        }

        private bool CanFreeFallDrop(Vector2 takeoff, bool movingRight, float dy, Bounds target)
        {
            float t = Mathf.Sqrt(2f * Mathf.Abs(dy) / Cfg.EffectiveGravity);
            float landX = takeoff.x + (movingRight ? 1f : -1f) * (Cfg.maxMoveSpeed * t + Cfg.characterSize.x * 0.35f);
            return landX >= target.min.x - 0.35f && landX <= target.max.x + 0.35f;
        }

        private bool CheckTrajectoryObstacleCollision(Vector2 start, Vector2 end, HazardZone[] hazards, out string obstacleName)
        {
            obstacleName = string.Empty;
            if (hazards == null || hazards.Length == 0) return false;

            float dx = Mathf.Abs(end.x - start.x);
            float dir = Mathf.Sign(end.x - start.x);
            float vx = Mathf.Max(0.5f, Cfg.maxMoveSpeed);
            float totalTime = Mathf.Max(0.15f, dx / vx);
            float g = Cfg.EffectiveGravity;
            float v0y = Cfg.jumpVelocity;

            for (int step = 2; step < arcSamplePoints - 2; step++)
            {
                float t = (step / (float)arcSamplePoints) * totalTime;
                float x = start.x + dir * vx * t;
                float y = start.y + v0y * t - 0.5f * g * t * t;
                Vector2 sample = new Vector2(x, y + Cfg.characterSize.y * 0.4f);
                foreach (var hz in hazards)
                {
                    if (hz == null || hz.zoneType != HazardType.CeilingObstacle) continue;
                    Collider2D col = hz.Collider;
                    if (col != null && col.bounds.Contains(sample))
                    {
                        obstacleName = hz.gameObject.name;
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool Bfs(List<int>[] adj, int start, int goal)
        {
            bool[] visited = new bool[adj.Length];
            Queue<int> q = new Queue<int>();
            q.Enqueue(start);
            visited[start] = true;
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                if (cur == goal) return true;
                foreach (int n in adj[cur])
                {
                    if (visited[n]) continue;
                    visited[n] = true;
                    q.Enqueue(n);
                }
            }
            return false;
        }

        /// <summary>
        /// Ajanın telemetrideki ampirik geçiş istatistiklerini analitik sonuçlarla birleştirir (hibrit doğrulama).
        /// </summary>
        public void MergeEmpiricalResults(TelemetryLogger telemetry)
        {
            if (telemetry == null) return;
            foreach (var tr in transitionResults)
            {
                TransitionEmpiricalStat st = telemetry.FindTransition(tr.fromPlatformId, tr.toPlatformId);
                if (st == null && tr.diagnosisCode == "UNREACHABLE_GOAL_HEIGHT")
                    st = telemetry.FindTransition(tr.fromPlatformId, "Goal");
                tr.empiricalAttempts = st != null ? st.attempts : 0;
                tr.empiricalSuccesses = st != null ? st.successes : 0;
                tr.empiricalRate = tr.empiricalAttempts > 0 ? tr.empiricalSuccesses / (float)tr.empiricalAttempts : -1f;
                tr.hybridVerdict = ComputeHybridVerdict(tr);
            }
        }

        public string ComputeHybridVerdict(PlatformTransitionResult tr)
        {
            bool analyticOk = tr.isKinematicallyReachable && !tr.isBlockedByObstacle;
            if (tr.empiricalAttempts <= 0) return analyticOk ? "NOT_VISITED" : "IMPOSSIBLE_NOT_VISITED";
            float rate = tr.empiricalRate;
            if (!analyticOk) return tr.empiricalSuccesses > 0 ? "ANALYTIC_FALSE_POSITIVE" : "CONFIRMED_IMPOSSIBLE";
            if (tr.empiricalSuccesses == 0 && tr.empiricalAttempts >= minAttemptsForSuspect) return "SUSPECT_BLOCKED";
            if (rate < hardRateThreshold) return "HARD";
            return "OK";
        }

        private void OnDrawGizmos()
        {
            if (transitionResults == null || transitionResults.Count == 0) return;

            float g = Cfg.EffectiveGravity;
            float v0y = Cfg.jumpVelocity;
            float vx = Mathf.Max(0.5f, Cfg.maxMoveSpeed);

            foreach (var tr in transitionResults)
            {
                bool valid = tr.isKinematicallyReachable && !tr.isBlockedByObstacle;
                if (valid && !drawReachableArcs) continue;
                if (!valid && !drawImpossibleArcs) continue;

                if (!valid) Gizmos.color = new Color(0.95f, 0.2f, 0.2f, 0.95f);
                else if (tr.isPixelTightCoyoteJump) Gizmos.color = new Color(1.0f, 0.65f, 0.1f, 0.95f);
                else if (tr.diagnosisCode == "VALID_DROP_DOWN") Gizmos.color = new Color(0.1f, 0.85f, 0.95f, 0.95f);
                else Gizmos.color = new Color(0.15f, 0.85f, 0.35f, 0.9f);

                Vector2 start = tr.jumpTakeoffPoint;
                float dir = Mathf.Sign(tr.targetLandingPoint.x - start.x);
                if (Mathf.Approximately(dir, 0f)) dir = 1f;

                bool isDrop = tr.diagnosisCode == "VALID_DROP_DOWN";
                float effV0y = isDrop ? 0f : v0y;
                float maxTime = isDrop
                    ? Mathf.Sqrt(2f * Mathf.Abs(tr.verticalDelta) / g)
                    : (valid ? Mathf.Clamp(tr.horizontalGap / vx, 0.2f, 2.15f * Cfg.TimeToApex) : 1.95f * Cfg.TimeToApex);

                Vector3 prev = start;
                for (int i = 1; i <= arcSamplePoints; i++)
                {
                    float t = (i / (float)arcSamplePoints) * maxTime;
                    Vector3 next = new Vector3(start.x + dir * vx * t, start.y + effV0y * t - 0.5f * g * t * t, 0f);
                    Gizmos.DrawLine(prev, next);
                    prev = next;
                }

                if ((!valid || tr.isPixelTightCoyoteJump) && drawSuggestedGhostPlatforms && tr.suggestedPositionDelta.sqrMagnitude > 0.001f)
                {
                    Gizmos.color = new Color(1.0f, 0.85f, 0.1f, 0.65f);
                    Vector3 ghost = (Vector3)(tr.targetLandingPoint + tr.suggestedPositionDelta);
                    Gizmos.DrawWireSphere(ghost, 0.32f);
                    Gizmos.DrawLine(tr.targetLandingPoint, ghost);
                }
            }
        }
    }
}
