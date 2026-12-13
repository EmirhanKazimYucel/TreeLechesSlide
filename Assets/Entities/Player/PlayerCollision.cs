using UnityEngine;
using System;
using TresLecheRunner.Core;

namespace TresLecheRunner.Player
{
    public class PlayerCollision : MonoBehaviour
    {
        [Header("Ground Detection")]
        public float groundCheckOffset = 0.5f;
        public float groundCheckRadius = 0.2f;
        public LayerMask groundLayer = ~0;

        [Header("Camera & Fall Out-Of-Bounds Reset")]
        [Tooltip("True ise karakter kameranın altından/dışından veya çukur sınırından düştüğünde bölüm baştan başlar.")]
        public bool restartOnFallOutOfCamera = true;
        public float extraFallMarginBelowObjects = 4.5f;

        public event Action OnWallHit;
        public bool IsGrounded { get; private set; }

        private Camera _mainCam;
        private float _calculatedMinSceneY = -4.5f;

        private void Start()
        {
            _mainCam = Camera.main;
            CalculateSceneFallThreshold();
        }

        private void CalculateSceneFallThreshold()
        {
            float minY = transform.position.y;
#if UNITY_2023_1_OR_NEWER
            Collider2D[] allCols = FindObjectsByType<Collider2D>(FindObjectsSortMode.None);
#else
            Collider2D[] allCols = FindObjectsOfType<Collider2D>();
#endif
            foreach (var col in allCols)
            {
                if (col == null || col.gameObject == gameObject) continue;
                minY = Mathf.Min(minY, col.bounds.min.y);
            }
            _calculatedMinSceneY = minY - extraFallMarginBelowObjects;
        }

        private void Update()
        {
            CheckGrounded();
            CheckOutOfBoundsOrCameraFall();
        }

        private void CheckOutOfBoundsOrCameraFall()
        {
            if (!restartOnFallOutOfCamera) return;

            Vector3 pos = transform.position;

            // 1. Sahnedeki en alt nesnenin (platform/spike) altına düştüyse baştan başlat
            if (pos.y < _calculatedMinSceneY)
            {
                if (GameManager.Instance != null)
                    GameManager.Instance.GameOver();
                return;
            }

            // 2. Main Camera görüş alanının altından veya yanlarından tamamen çıktıysa baştan başlat
            if (_mainCam == null) _mainCam = Camera.main;
            if (_mainCam != null && _mainCam.orthographic)
            {
                float camHalfHeight = _mainCam.orthographicSize;
                float camHalfWidth = camHalfHeight * _mainCam.aspect;
                Vector3 camPos = _mainCam.transform.position;

                float bottomLimit = camPos.y - camHalfHeight - 0.8f;
                float leftLimit = camPos.x - camHalfWidth - 1.2f;
                float rightLimit = camPos.x + camHalfWidth + 1.2f;

                if (pos.y < bottomLimit || pos.x < leftLimit || pos.x > rightLimit)
                {
                    if (GameManager.Instance != null)
                        GameManager.Instance.GameOver();
                }
            }
        }

        private void CheckGrounded()
        {
            // Eğer Inspector'da groundLayer yanlışlıkla Nothing (0) bırakıldıysa Default (~0) kullan
            int effectiveMask = groundLayer.value != 0 ? groundLayer.value : ~0;
            Vector2 checkPos = (Vector2)transform.position + Vector2.down * groundCheckOffset;
            Collider2D[] hits = Physics2D.OverlapCircleAll(checkPos, groundCheckRadius, effectiveMask);

            IsGrounded = false;
            foreach (var hit in hits)
            {
                if (hit.gameObject != gameObject && !hit.isTrigger)
                {
                    IsGrounded = true;
                    break;
                }
            }
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            if (collision.gameObject.CompareTag("Wall"))
            {
                foreach (ContactPoint2D contact in collision.contacts)
                {
                    if (Mathf.Abs(contact.normal.x) > 0.5f)
                    {
                        OnWallHit?.Invoke();
                        break;
                    }
                }
            }
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = Color.green;
            Vector2 checkPos = (Vector2)transform.position + Vector2.down * groundCheckOffset;
            Gizmos.DrawWireSphere(checkPos, groundCheckRadius);
        }
    }
}
