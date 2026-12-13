using UnityEngine;

namespace PlaytesterAI.Core
{
    /// <summary>
    /// 2D sahnedeki her bir platformu temsil eden düğüm sınıfı.
    /// Herhangi bir Collider2D (BoxCollider2D, PolygonCollider2D, CapsuleCollider2D, Tilemap/Sanal Segment)
    /// ile çalışabilir. Kinematik analizci ve RL ajanı tarafından AABB sınırlarını okumak için kullanılır.
    /// </summary>
    public class PlatformNode : MonoBehaviour
    {
        [Header("Platform Kimlik ve Rol Bilgileri")]
        public string platformId = "Plat_01";
        public int sequenceIndex = 0;
        public bool isStartPlatform = false;
        public bool isGoalPlatform = false;

        private Collider2D _collider;

        public Collider2D Collider
        {
            get
            {
                if (_collider == null)
                    _collider = GetComponent<Collider2D>();
                return _collider;
            }
        }

        /// <summary>
        /// Platformun dünya koordinatlarındaki eksen hizalı sınırlayıcı kutusu (AABB).
        /// </summary>
        public Bounds WorldBounds => Collider != null ? Collider.bounds : new Bounds(transform.position, new Vector3(2f, 0.5f, 1f));

        /// <summary>
        /// Platformun üst yürüme yüzeyinin Y koordinatı.
        /// </summary>
        public float TopY => WorldBounds.max.y;

        /// <summary>
        /// Platformun sol üst köşe koordinatı (iniş/kalkış kenarı).
        /// </summary>
        public Vector2 TopLeftCorner => new Vector2(WorldBounds.min.x, WorldBounds.max.y);

        /// <summary>
        /// Platformun sağ üst köşe koordinatı (iniş/kalkış kenarı).
        /// </summary>
        public Vector2 TopRightCorner => new Vector2(WorldBounds.max.x, WorldBounds.max.y);

        /// <summary>
        /// Platformun üst yüzey orta noktası.
        /// </summary>
        public Vector2 TopCenter => new Vector2(WorldBounds.center.x, WorldBounds.max.y);

        private void OnValidate()
        {
            if (string.IsNullOrEmpty(platformId))
            {
                platformId = gameObject.name;
            }
        }

        private void OnDrawGizmos()
        {
            Bounds b = WorldBounds;
            Gizmos.color = isStartPlatform
                ? new Color(0.1f, 0.5f, 0.95f, 0.45f)
                : (isGoalPlatform ? new Color(0.1f, 0.85f, 0.3f, 0.45f) : new Color(0.35f, 0.4f, 0.45f, 0.35f));

            Gizmos.DrawCube(b.center, b.size);
            Gizmos.color = Color.white;
            Gizmos.DrawWireCube(b.center, b.size);
        }
    }
}
