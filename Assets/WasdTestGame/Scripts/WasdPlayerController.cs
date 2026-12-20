using UnityEngine;

namespace WasdDemo
{
    /// <summary>
    /// Basit W/A/S/D kontrollü 2D platform karakteri (AI Playtester'ın "standart" mekaniğini test etmek için).
    /// A/D veya ←/→: yatay hareket, W / Space / ↑: zıplama (erken bırakılırsa jump-cut), S / ↓: hızlı düşüş.
    /// Bu script Playtester'a hiçbir şekilde bağımlı değildir; araç parametreleri reflection ile okur.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    public class WasdPlayerController : MonoBehaviour
    {
        [Header("Hareket")]
        public float moveSpeed = 6f;
        public float jumpVelocity = 13f;
        public float gravityScale = 3f;
        public float fastFallMultiplier = 1.8f;

        [Header("Toleranslar")]
        public float coyoteTime = 0.1f;
        public float jumpCutMultiplier = 0.5f;

        [Header("Zemin")]
        public LayerMask groundMask = ~0;

        private Rigidbody2D _rb;
        private Collider2D _col;
        private float _coyote;
        private bool _jumpQueued, _jumpReleased;
        private float _horizontal;
        private bool _fastFall;

        private void Awake()
        {
            _rb = GetComponent<Rigidbody2D>();
            _col = GetComponent<Collider2D>();
            _rb.gravityScale = gravityScale;
            _rb.constraints = RigidbodyConstraints2D.FreezeRotation;
        }

        private void Update()
        {
            _horizontal = 0f;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) _horizontal -= 1f;
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) _horizontal += 1f;
            if (Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.UpArrow)) _jumpQueued = true;
            if (Input.GetKeyUp(KeyCode.W) || Input.GetKeyUp(KeyCode.Space) || Input.GetKeyUp(KeyCode.UpArrow)) _jumpReleased = true;
            _fastFall = Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow);
        }

        private void FixedUpdate()
        {
            bool grounded = IsGrounded();
            _coyote = grounded ? coyoteTime : Mathf.Max(0f, _coyote - Time.fixedDeltaTime);

            Vector2 v = _rb.linearVelocity;
            v.x = _horizontal * moveSpeed;
            if (_jumpQueued && _coyote > 0f)
            {
                v.y = jumpVelocity;
                _coyote = 0f;
            }
            if (_jumpReleased && v.y > 0f) v.y *= jumpCutMultiplier;
            _jumpQueued = false;
            _jumpReleased = false;

            _rb.gravityScale = _fastFall && v.y < 0f ? gravityScale * fastFallMultiplier : gravityScale;
            _rb.linearVelocity = v;
        }

        private bool IsGrounded()
        {
            Bounds b = _col.bounds;
            Collider2D[] hits = Physics2D.OverlapBoxAll(new Vector2(b.center.x, b.min.y - 0.05f), new Vector2(b.size.x * 0.9f, 0.1f), 0f, groundMask);
            foreach (var h in hits)
                if (h != null && h.gameObject != gameObject && !h.isTrigger) return true;
            return false;
        }
    }
}
