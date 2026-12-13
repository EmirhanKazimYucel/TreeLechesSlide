using UnityEngine;

namespace PlaytesterAI.Core
{
    public enum HazardType
    {
        SpikeTrap,
        AbyssKillZone,
        CeilingObstacle,
        GoalFlag
    }

    /// <summary>
    /// Sahnedeki diken tuzaklarını, düşmanları, boşluğa düşme bölgelerini, duvarları ve bölüm sonu (Finish)
    /// nesnesini temsil eden bileşen. Her türlü Collider2D (Box, Polygon, Circle, Capsule) ile uyumludur.
    /// </summary>
    public class HazardZone : MonoBehaviour
    {
        public HazardType zoneType = HazardType.SpikeTrap;
        public string hazardId = "Hazard_01";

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

        public Bounds WorldBounds => Collider != null ? Collider.bounds : new Bounds(transform.position, Vector3.one * 0.6f);

        private void OnDrawGizmos()
        {
            Collider2D col = Collider;
            if (col == null) return;

            switch (zoneType)
            {
                case HazardType.SpikeTrap:
                    Gizmos.color = new Color(0.9f, 0.15f, 0.15f, 0.55f);
                    break;
                case HazardType.AbyssKillZone:
                    Gizmos.color = new Color(0.5f, 0.0f, 0.5f, 0.25f);
                    break;
                case HazardType.CeilingObstacle:
                    Gizmos.color = new Color(0.85f, 0.55f, 0.1f, 0.5f);
                    break;
                case HazardType.GoalFlag:
                    Gizmos.color = new Color(0.1f, 0.9f, 0.25f, 0.6f);
                    break;
            }

            Gizmos.DrawCube(col.bounds.center, col.bounds.size);
            Gizmos.DrawWireCube(col.bounds.center, col.bounds.size);
        }
    }
}
