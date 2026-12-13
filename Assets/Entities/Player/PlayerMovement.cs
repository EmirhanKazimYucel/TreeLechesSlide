using UnityEngine;

namespace TresLecheRunner.Player
{
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(PlayerCollision))]
    public class PlayerMovement : MonoBehaviour
    {
        public PlayerData playerData;

        private Rigidbody2D rb;
        private PlayerCollision playerCollision;
        private int currentDirection = 1; // 1 for right, -1 for left

        private void Awake()
        {
            rb = GetComponent<Rigidbody2D>();
            playerCollision = GetComponent<PlayerCollision>();
        }

        private void OnEnable()
        {
            if (playerCollision != null) playerCollision.OnWallHit += ReverseDirection;
        }

        private void OnDisable()
        {
            if (playerCollision != null) playerCollision.OnWallHit -= ReverseDirection;
        }

        private void Start()
        {
            if (playerData != null)
            {
                rb.gravityScale = playerData.gravityScale;
            }
        }

        private void FixedUpdate()
        {
            if (playerData == null) return;
            rb.linearVelocity = new Vector2(currentDirection * playerData.moveSpeed, rb.linearVelocity.y);
        }

        public void ReverseDirection()
        {
            currentDirection *= -1;
        }
    }
}
