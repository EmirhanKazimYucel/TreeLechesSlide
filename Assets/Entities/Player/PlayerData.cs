using UnityEngine;

namespace TresLecheRunner.Player
{
    [CreateAssetMenu(fileName = "NewPlayerData", menuName = "TresLecheRunner/Player Data")]
    public class PlayerData : ScriptableObject
    {
        [Header("Movement")]
        public float moveSpeed = 5f;

        [Header("Jumping")]
        public float jumpForce = 15f;
        public float gravityScale = 3f;
        [Tooltip("Zıplama tuşu erken bırakıldığında dikey hızın ne kadar kesileceği (Örn: 0.5 hızı yarıya düşürür)")]
        public float jumpCutMultiplier = 0.5f;
        
        [Tooltip("Platformdan düştükten sonra zıplayabilme süresi (Coyote Time)")]
        public float coyoteTime = 0.15f;
    }
}
