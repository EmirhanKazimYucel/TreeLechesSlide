using System;
using UnityEngine;

namespace PlaytesterAI.Core
{
    /// <summary>
    /// 2D Platformer karakterinin fiziksel ve kinematik parametrelerini tutan yapılandırma sınıfı.
    /// Tez Bölüm 2.3'teki parabolik atış denklemleri (Denklem 2.7 - 2.10) bu parametreleri kullanır.
    /// </summary>
    [Serializable]
    public class PlatformerPhysicsConfig
    {
        [Header("Temel Hareket Parametreleri")]
        [Tooltip("Karakterin maksimum yatay koşu hızı (v_max, m/s)")]
        public float maxMoveSpeed = 5.0f;

        [Tooltip("Karakterin zıplama anındaki dikey ilk hızı (v_0y, m/s)")]
        public float jumpVelocity = 15.0f;

        [Header("Yerçekimi Parametreleri")]
        [Tooltip("Temel yerçekimi ivmesi büyüklüğü (g, m/s^2)")]
        public float baseGravity = 9.81f;

        [Tooltip("Rigidbody2D yerçekimi çarpanı (s_g)")]
        public float gravityScale = 3.0f;

        [Header("Oynanış Toleransları")]
        [Tooltip("Platform kenarından ayrıldıktan sonra zıplamaya izin verilen süre (sn)")]
        public float coyoteTime = 0.15f;

        [Tooltip("Zıplama tuşu erken bırakıldığında dikey hızın kesilme çarpanı (Jump Cut)")]
        public float jumpCutMultiplier = 0.5f;

        [Tooltip("Karakterin çarpışma kutusu genişliği ve yüksekliği (m)")]
        public Vector2 characterSize = new Vector2(1.0f, 1.0f);

        /// <summary>
        /// Etkin yerçekimi ivmesi: g_eff = g * s_g (Denklem 2.8)
        /// </summary>
        public PlatformerPhysicsConfig Clone() => (PlatformerPhysicsConfig)MemberwiseClone();

        public float EffectiveGravity => Mathf.Max(0.1f, baseGravity * gravityScale);

        /// <summary>
        /// Tepe noktasına ulaşma süresi: t_tepe = v_0y / g_eff
        /// </summary>
        public float TimeToApex => jumpVelocity / EffectiveGravity;

        /// <summary>
        /// Maksimum dikey zıplama yüksekliği: h_max = (v_0y^2) / (2 * g_eff) (Denklem 2.9)
        /// </summary>
        public float MaxJumpHeight => (jumpVelocity * jumpVelocity) / (2f * EffectiveGravity);

        /// <summary>
        /// Aynı seviyedeki (Delta y = 0) bir platforma saf balistik yatay zıplama menzili (m)
        /// </summary>
        public float MaxFlatHorizontalReach => maxMoveSpeed * (2f * TimeToApex);

        /// <summary>
        /// Coyote Time ve Collider kenar taşması dahil aynı seviyedeki mutlak maksimum yatay menzil (m)
        /// </summary>
        public float MaxFlatEffectiveReach => EvaluateMaxEffectiveReachAtHeight(0f);

        /// <summary>
        /// Verilen yatay mesafe (deltaX >= 0) için maksimum yatay hızda ulaşılabilecek dikey yüksekliği hesaplar (Denklem 2.10).
        /// </summary>
        public float EvaluateEnvelopeHeightAtDistance(float deltaX)
        {
            if (maxMoveSpeed <= 0.001f) return float.NegativeInfinity;
            float t = Mathf.Abs(deltaX) / maxMoveSpeed;
            return (jumpVelocity * t) - (0.5f * EffectiveGravity * t * t);
        }

        /// <summary>
        /// Verilen dikey yükseklik farkı (deltaY) için karakterin inerken ulaşabileceği saf balistik yatay menzili hesaplar.
        /// 0.5 * g_eff * t^2 - v_0y * t + deltaY = 0 ikinci dereceden denkleminin büyük kökü kullanılır.
        /// </summary>
        public float EvaluateMaxHorizontalReachAtHeight(float deltaY)
        {
            if (deltaY > MaxJumpHeight)
                return -1f; // Dikey olarak ulaşılamaz

            float g = EffectiveGravity;
            float discriminant = (jumpVelocity * jumpVelocity) - (2f * g * deltaY);
            if (discriminant < 0f)
                return -1f;

            float tDescending = (jumpVelocity + Mathf.Sqrt(discriminant)) / g;
            return maxMoveSpeed * tDescending;
        }

        /// <summary>
        /// Verilen dikey yükseklik farkı (deltaY) için karakterin Collider genişliği ve Coyote Time toleransı dahil
        /// kenardan kenara ulaşabileceği mutlak fiziksel sınırı hesaplar.
        /// </summary>
        public float EvaluateMaxEffectiveReachAtHeight(float deltaY)
        {
            float ballistic = EvaluateMaxHorizontalReachAtHeight(deltaY);
            if (ballistic < 0f) return -1f;

            // Karakterin kalkış ve iniş sırasında BoxCollider2D kenar taşması + coyote time katkısı
            float edgeAndCoyoteAllowance = (characterSize.x * 0.65f) + (maxMoveSpeed * Mathf.Min(coyoteTime, 0.18f) * 0.40f);
            return ballistic + edgeAndCoyoteAllowance;
        }
    }
}
