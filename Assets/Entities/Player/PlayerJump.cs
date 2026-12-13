using UnityEngine;

namespace TresLecheRunner.Player
{
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(PlayerCollision))]
    [RequireComponent(typeof(PlayerInput))]
    public class PlayerJump : MonoBehaviour
    {
        public PlayerData playerData;
        
        private Rigidbody2D rb;
        private PlayerCollision playerCollision;
        private PlayerInput playerInput;

        private void Awake()
        {
            rb = GetComponent<Rigidbody2D>();
            playerCollision = GetComponent<PlayerCollision>();
            playerInput = GetComponent<PlayerInput>();
        }

        private void OnEnable()
        {
            if (playerInput != null) 
            {
                playerInput.OnJumpAction += Jump;
                playerInput.OnJumpReleaseAction += OnJumpRelease;
            }
        }

        private void OnDisable()
        {
            if (playerInput != null) 
            {
                playerInput.OnJumpAction -= Jump;
                playerInput.OnJumpReleaseAction -= OnJumpRelease;
            }
        }

        private float coyoteTimeCounter;

        private void Update()
        {
            if (playerData == null) return;

            if (playerCollision.IsGrounded)
            {
                coyoteTimeCounter = playerData.coyoteTime;
            }
            else
            {
                coyoteTimeCounter -= Time.deltaTime;
            }
        }

        public void Jump()
        {
            if (playerData == null) 
            {
                Debug.LogWarning("Jump failed: playerData is null");
                return;
            }

            if (coyoteTimeCounter > 0f)
            {
                coyoteTimeCounter = 0f; // Tüketildi (çift zıplamayı önler)
                rb.linearVelocity = new Vector2(rb.linearVelocity.x, 0f);
                rb.AddForce(Vector2.up * playerData.jumpForce, ForceMode2D.Impulse);
                Debug.Log($"Jump executed! (Coyote Time Used)");
            }
        }

        private void OnJumpRelease()
        {
            if (playerData == null) return;

            // Eğer karakter hala yukarı doğru çıkıyorsa ve tuş bırakıldıysa hızı kes
            if (rb.linearVelocity.y > 0)
            {
                rb.linearVelocity = new Vector2(rb.linearVelocity.x, rb.linearVelocity.y * playerData.jumpCutMultiplier);
                Debug.Log("Jump cut early.");
            }
        }
    }
}
