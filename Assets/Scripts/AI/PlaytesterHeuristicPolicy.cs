using UnityEngine;
using PlaytesterAI.Core;

namespace PlaytesterAI.AI
{
    /// <summary>
    /// Kural tabanlı (el ile yazılmış) karşılaştırma politikası.
    ///
    /// ML-Agents'ın Heuristic() çağrısında ve deneylerde "kural tabanlı taban çizgisi (baseline)" olarak kullanılır.
    /// Kinematik zarf hesabını kullanarak platform kenarında zıplama / kısa zıplama / düşerek geçme kararı verir.
    /// Öğrenme içermez; PPO ile eğitilen politikanın başarımı bu taban çizgisiyle karşılaştırılır.
    /// </summary>
    public static class PlaytesterHeuristicPolicy
    {
        public const int JumpNone = 0;
        public const int JumpShort = 1;
        public const int JumpFull = 2;

        public const int MoveLeft = 0;
        public const int MoveStop = 1;
        public const int MoveRight = 2;

        public static void Decide(PlatformerController2D ctrl, PlaytesterLevelContext ctx, out int horizontal, out int jump)
        {
            horizontal = MoveStop;
            jump = JumpNone;
            if (ctrl == null || ctx == null) return;

            PlatformerPhysicsConfig cfg = ctrl.physicsConfig;
            Bounds cb = ctrl.CharacterBounds;
            Vector2 pos = cb.center;
            bool jumpOnly = ctrl.ActiveMechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly;

            PlatformNode cur = ctrl.CurrentPlatform;
            int idx = ctx.IndexOf(cur);
            PlatformNode next = idx >= 0 ? ctx.GetPlatform(idx + 1) : NearestPlatformAhead(ctx, pos, ctrl.CurrentMoveDirection);
            Vector2 goal = ctx.GoalPosition;

            float moveDir;
            if (jumpOnly)
            {
                moveDir = ctrl.CurrentMoveDirection;
            }
            else
            {
                float targetX = next != null ? SafeLandingX(ctx, next, Mathf.Sign(next.TopCenter.x - pos.x)) : goal.x;
                if (cur != null && next == null) targetX = goal.x;
                moveDir = Mathf.Abs(targetX - pos.x) > 0.25f ? Mathf.Sign(targetX - pos.x) : 0f;
                horizontal = moveDir > 0f ? MoveRight : (moveDir < 0f ? MoveLeft : MoveStop);
                if (moveDir == 0f) moveDir = ctrl.CurrentMoveDirection;
            }

            // Havadayken: standart modda hedef platformun güvenli iniş noktasına yönlen.
            if (!ctrl.IsGrounded || cur == null)
            {
                if (!jumpOnly && next != null)
                {
                    float arrive = Mathf.Sign(next.TopCenter.x - pos.x);
                    float landX = SafeLandingX(ctx, next, arrive);
                    // Balistik kontrol: tam hızla gitsek bile sıradaki platformun üst yüzeyine ulaşabilir miyiz?
                    // Ulaşamıyorsak (ör. dikenden atlarken), bulunduğumuz platforma geri inmeye çalış.
                    if (cur != null && !CanReachTop(cfg, cb, ctrl.Velocity.y, next, arrive))
                    {
                        Bounds pb = cur.WorldBounds;
                        landX = Mathf.Clamp(pos.x, pb.min.x + 0.6f, pb.max.x - 0.6f);
                        if (ctx.hazards != null)
                        {
                            foreach (var hz in ctx.hazards)
                            {
                                if (hz == null || hz.zoneType != HazardType.SpikeTrap) continue;
                                Bounds hb = hz.WorldBounds;
                                if (hb.size.x >= 5f || Mathf.Abs(hb.min.y - pb.max.y) > 0.8f) continue;
                                float clear = cb.extents.x + 0.45f; // gövde yarı genişliği + güvenlik payı
                                if (landX > hb.min.x - clear && landX < hb.max.x + clear)
                                    landX = arrive > 0f ? hb.max.x + clear : hb.min.x - clear; // dikenin ilerisine in
                            }
                        }
                    }
                    float dx = landX - pos.x;
                    horizontal = Mathf.Abs(dx) < 0.3f ? MoveStop : (dx > 0f ? MoveRight : MoveLeft);
                }
                // Kenardan yeni düştüyse ve coyote süresi varsa zıplamayı dene.
                if (ctrl.CanJump && next != null && cur != null && next.TopY > cur.TopY - 0.65f)
                    jump = JumpFull;
                return;
            }

            if (!ctrl.CanJump) return;

            // 1) Aynı seviyede önümüzde diken var mı?
            if (SpikeAhead(ctx, cb, moveDir, 1.25f))
            {
                jump = JumpFull;
                return;
            }

            // 2) Son platform: hedefe yürü (gerekirse zıpla).
            if (next == null)
            {
                float dyGoal = goal.y - cb.max.y;
                if (dyGoal > 0.3f && Mathf.Abs(goal.x - pos.x) < cfg.maxMoveSpeed * cfg.TimeToApex + 0.5f)
                    jump = JumpFull;
                return;
            }

            // 3) Önümüzde alçak blok varsa üstünden atla; yüksek duvarsa (sadece-zıplama) çarpıp dön.
            if (ObstacleAhead(ctrl, cb, moveDir, cfg.MaxJumpHeight, out bool tallWall))
            {
                if (!tallWall || !jumpOnly) jump = JumpFull;
                return;
            }

            // 4) Platform kenarı kararı.
            float edgeX = moveDir > 0f ? cur.TopRightCorner.x : cur.TopLeftCorner.x;
            float distToEdge = (edgeX - pos.x) * moveDir;
            if (distToEdge > 0.15f) return;

            float dxNext = (next.WorldBounds.center.x - cur.WorldBounds.center.x) * moveDir;
            float dyNext = next.TopY - cur.TopY;

            if (jumpOnly && dxNext < -0.2f)
            {
                // Sıradaki platform arkamızda: önce duvara çarpıp dönmeliyiz.
                jump = WallGapAhead(ctx, cur, moveDir, out float gap) && gap > 0.15f ? JumpShort : JumpNone;
                return;
            }

            if (dyNext < -0.65f)
            {
                jump = FreeFallLands(cfg, cur, next, moveDir) ? JumpNone : JumpShort;
                return;
            }

            jump = JumpFull;
        }

        /// <summary>Mevcut dikey hız ve tam yatay hızla hedef platformun üst yüzeyine (yan duvara çarpmadan) inilebilir mi?</summary>
        private static bool CanReachTop(PlatformerPhysicsConfig cfg, Bounds cb, float vy, PlatformNode target, float dir)
        {
            Bounds tb = target.WorldBounds;
            float dy = tb.max.y - cb.min.y;              // ayakların yükselmesi gereken miktar
            float g = cfg.EffectiveGravity;
            float disc = vy * vy - 2f * g * dy;
            if (disc < 0f) return false;                 // tepe noktası yeterince yüksek değil
            float tDown = (vy + Mathf.Sqrt(disc)) / g;   // ayakların hedef yüksekliğe inerken ulaştığı an
            if (tDown <= 0f) return false;
            float nearFace = dir > 0f ? tb.min.x : tb.max.x;
            float reachX = cb.center.x + dir * (cfg.maxMoveSpeed * tDown + cb.extents.x);
            return (reachX - nearFace) * dir >= 0.1f;
        }

        public static PlatformNode NearestPlatformAhead(PlaytesterLevelContext ctx, Vector2 pos, float dir)
        {
            PlatformNode best = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < ctx.PlatformCount; i++)
            {
                PlatformNode p = ctx.orderedPlatforms[i];
                if (p == null) continue;
                Bounds b = p.WorldBounds;
                float dx = Mathf.Max(0f, Mathf.Abs(pos.x - b.center.x) - b.extents.x);
                float dy = Mathf.Abs(pos.y - b.max.y);
                float score = dx + dy * 1.5f - i * 0.01f;
                if (score < bestScore) { bestScore = score; best = p; }
            }
            return best;
        }

        public static float SafeLandingX(PlaytesterLevelContext ctx, PlatformNode plat, float arriveDir)
        {
            Bounds pb = plat.WorldBounds;
            if (ctx.hazards != null)
            {
                foreach (var hz in ctx.hazards)
                {
                    if (hz == null || hz.zoneType != HazardType.SpikeTrap) continue;
                    Bounds hb = hz.WorldBounds;
                    if (hb.size.x < 5f && hb.center.x >= pb.min.x && hb.center.x <= pb.max.x && Mathf.Abs(hb.min.y - pb.max.y) < 0.8f)
                    {
                        return arriveDir >= 0f
                            ? Mathf.Lerp(pb.min.x + 0.5f, hb.min.x - 0.55f, 0.5f)
                            : Mathf.Lerp(pb.max.x - 0.5f, hb.max.x + 0.55f, 0.5f);
                    }
                }
            }
            return arriveDir >= 0f ? Mathf.Min(pb.center.x, pb.min.x + 1.2f) : Mathf.Max(pb.center.x, pb.max.x - 1.2f);
        }

        private static bool SpikeAhead(PlaytesterLevelContext ctx, Bounds cb, float dir, float lookAhead)
        {
            if (ctx.hazards == null) return false;
            foreach (var hz in ctx.hazards)
            {
                if (hz == null || hz.zoneType != HazardType.SpikeTrap) continue;
                Bounds hb = hz.WorldBounds;
                if (hb.size.x >= 5f) continue;
                float near = dir > 0f ? hb.min.x : hb.max.x;
                float dx = (near - cb.center.x) * dir;
                float dy = hb.center.y - cb.min.y;
                if (dx > -0.15f && dx <= lookAhead && dy >= -0.45f && dy <= 1.45f) return true;
            }
            return false;
        }

        private static bool ObstacleAhead(PlatformerController2D ctrl, Bounds cb, float dir, float hMax, out bool tall)
        {
            tall = false;
            float front = cb.center.x + dir * (cb.extents.x + 0.04f);
            Vector2 d = new Vector2(dir, 0f);
            bool lowHit = SolidHit(ctrl, new Vector2(front, cb.min.y + 0.2f), d, 0.55f) || SolidHit(ctrl, new Vector2(front, cb.center.y), d, 0.55f);
            if (!lowHit) return false;
            tall = SolidHit(ctrl, new Vector2(front, cb.min.y + hMax * 0.9f), d, 0.55f);
            return true;
        }

        private static readonly RaycastHit2D[] _hits = new RaycastHit2D[8];

        private static bool SolidHit(PlatformerController2D ctrl, Vector2 origin, Vector2 dir, float dist)
        {
            int n = Physics2D.Raycast(origin, dir, new ContactFilter2D { useTriggers = false }, _hits, dist);
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h.collider == null || h.collider.isTrigger) continue;
                if (h.collider.gameObject == ctrl.gameObject || h.collider.transform.IsChildOf(ctrl.transform)) continue;
                if (Mathf.Abs(h.normal.x) > 0.55f) return true;
            }
            return false;
        }

        private static bool WallGapAhead(PlaytesterLevelContext ctx, PlatformNode cur, float dir, out float gapToWall)
        {
            gapToWall = 0f;
            if (ctx.hazards == null) return false;
            float edgeX = dir > 0f ? cur.TopRightCorner.x : cur.TopLeftCorner.x;
            float best = float.MaxValue;
            foreach (var hz in ctx.hazards)
            {
                if (hz == null || hz.zoneType != HazardType.CeilingObstacle) continue;
                Bounds wb = hz.WorldBounds;
                if (wb.max.y < cur.TopY + 0.5f || wb.min.y > cur.TopY + 2.0f) continue;
                float face = dir > 0f ? wb.min.x : wb.max.x;
                float gap = (face - edgeX) * dir;
                if (gap >= -0.3f && gap <= 2.5f && gap < best) best = Mathf.Max(0f, gap);
            }
            if (best == float.MaxValue) return false;
            gapToWall = best;
            return true;
        }

        private static bool FreeFallLands(PlatformerPhysicsConfig cfg, PlatformNode cur, PlatformNode next, float dir)
        {
            float drop = cur.TopY - next.TopY;
            if (drop < 0.5f) return false;
            float t = Mathf.Sqrt(2f * drop / cfg.EffectiveGravity);
            float edgeX = dir > 0f ? cur.TopRightCorner.x : cur.TopLeftCorner.x;
            float landX = edgeX + dir * (cfg.maxMoveSpeed * t + cfg.characterSize.x * 0.35f);
            Bounds nb = next.WorldBounds;
            return landX >= nb.min.x - 0.35f && landX <= nb.max.x + 0.35f;
        }
    }
}
