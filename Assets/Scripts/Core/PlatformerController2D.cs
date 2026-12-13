using System;
using UnityEngine;

namespace PlaytesterAI.Core
{
    /// <summary>
    /// Evrensel 2D Platformer karakter kontrolcüsü.
    /// Hem standart (Sağ/Sol + Zıplama) oyunları hem de "Otomatik sağa giden ve duvara çarpınca sola dönen (Sadece Zıplama)"
    /// oyun mekaniklerini yüksek hızlarda (Time.timeScale >= 50x) deterministik olarak simüle eder.
    /// Normal Play tuşuna basıldığında devreye girmez (oyuncuya bırakır); yalnızca Otonom Test başlatıldığında devreye girer.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    public class PlatformerController2D : MonoBehaviour
    {
        [Header("Fizik Yapılandırması")]
        public PlatformerPhysicsConfig physicsConfig = new PlatformerPhysicsConfig();

        [Header("Kontrol Modu")]
        [Tooltip("True ise otonom RL ajanı tarafından, False ise oyuncunun kendi klavye kontrolü ile yönetilir.")]
        public bool isAutonomousMode = false;

        [Header("Zemin Algılama")]
        public LayerMask groundLayerMask = ~0;
        public float groundCheckExtraDepth = 0.22f;

        public bool IsGrounded { get; private set; }
        public bool HasLandedSinceReset { get; private set; }
        public bool CanJump => _coyoteTimer > 0f && HasLandedSinceReset;
        public Vector2 Velocity => _rb != null ? _rb.linearVelocity : Vector2.zero;
        public PlatformNode CurrentPlatform { get; private set; }

        /// <summary>
        /// Karakterin o anki gerçek hareket yönü (+1 = Sağ, -1 = Sol).
        /// </summary>
        public float CurrentMoveDirection { get; private set; } = 1.0f;

        /// <summary>
        /// Karakterin bir duvara/engele çarpıp yön değiştirmesinden bu yana geçen süre (saniye).
        /// </summary>
        public float TimeSinceLastDirectionReversal { get; private set; } = 99f;

        public PlayerControlMechanic ActiveMechanic =>
            _playerAdapter != null ? _playerAdapter.detectedMechanic : PlayerControlMechanic.StandardHorizontalAndJump;

        public event Action<Vector2> OnJumpExecuted;
        public event Action<PlatformNode> OnNewPlatformLanded;
        public event Action<HazardType, Vector2> OnHazardTriggered;
        public event Action<Vector2> OnGoalReached;

        private Rigidbody2D _rb;
        private Collider2D _collider;
        private UniversalPlayerAdapter _playerAdapter;
        private float _coyoteTimer;
        private float _jumpCooldownTimer;
        private float _wallReversalCooldown;
        private float _desiredHorizontalSpeed = 0f;
        private bool _jumpRequested = false;
        private bool _jumpCutRequested = false;

        public Bounds CharacterBounds => _collider != null ? _collider.bounds : new Bounds(transform.position, physicsConfig.characterSize);

        private void Awake()
        {
            InitializeComponents();
        }

        private void OnEnable()
        {
            InitializeComponents();
            if (_playerAdapter != null)
            {
                _playerAdapter.SetExternalPlayerScriptsActive(!isAutonomousMode);
            }
        }

        private void OnDisable()
        {
            if (_playerAdapter != null)
            {
                _playerAdapter.SetExternalPlayerScriptsActive(true);
            }
        }

        private void InitializeComponents()
        {
            if (_rb == null) _rb = GetComponent<Rigidbody2D>();
            if (_collider == null)
            {
                _collider = GetComponent<Collider2D>();
                if (_collider == null)
                    _collider = GetComponentInChildren<Collider2D>();
            }
            if (_playerAdapter == null) _playerAdapter = GetComponent<UniversalPlayerAdapter>();
        }

        public void ApplyPhysicsParameters()
        {
            InitializeComponents();
            if (_rb == null) return;

            _rb.bodyType = RigidbodyType2D.Dynamic;
            _rb.gravityScale = physicsConfig.gravityScale;
            _rb.constraints = RigidbodyConstraints2D.FreezeRotation;
            _rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            _rb.sleepMode = RigidbodySleepMode2D.NeverSleep;

            if (_collider != null)
            {
                PhysicsMaterial2D zeroFrictionMat = new PhysicsMaterial2D("ZeroFrictionAgent")
                {
                    friction = 0f,
                    bounciness = 0f
                };
                _collider.sharedMaterial = zeroFrictionMat;
            }
        }

        public void ResetToSpawn(Vector3 customSpawnPos)
        {
            InitializeComponents();
            transform.position = customSpawnPos;
            if (_rb != null)
            {
                _rb.gravityScale = physicsConfig.gravityScale;
                _rb.position = customSpawnPos;
                _rb.linearVelocity = Vector2.zero;
                _rb.angularVelocity = 0f;
            }
            if (_playerAdapter != null)
            {
                _playerAdapter.ResetExternalDirectionState();
            }
            Physics2D.SyncTransforms();

            // ÖNEMLİ: Karakter havada doğabileceği için yere ilk kez değene kadar CoyoteTimer = 0 olmalıdır!
            _coyoteTimer = 0f;
            HasLandedSinceReset = false;
            IsGrounded = false;
            _jumpCooldownTimer = 0f;
            _wallReversalCooldown = 0f;
            _desiredHorizontalSpeed = physicsConfig.maxMoveSpeed;
            _jumpRequested = false;
            _jumpCutRequested = false;
            CurrentMoveDirection = 1.0f;
            TimeSinceLastDirectionReversal = 99f;
            CurrentPlatform = null;

            // Eğer doğduğu noktada zaten zemine değiyorsa hemen algıla
            CheckGroundedState();
        }

        public void SetAutonomousAction(int horizontalBranch, int jumpBranch)
        {
            float speed = 0f;
            if (horizontalBranch == 1) speed = -physicsConfig.maxMoveSpeed;
            else if (horizontalBranch == 2) speed = physicsConfig.maxMoveSpeed;

            SetAutonomousContinuousVelocity(speed, jumpBranch == 1, jumpBranch == 2);
        }

        public void SetAutonomousContinuousVelocity(float targetVx, bool requestJump, bool requestJumpCut = false)
        {
            _desiredHorizontalSpeed = Mathf.Clamp(targetVx, -physicsConfig.maxMoveSpeed, physicsConfig.maxMoveSpeed);
            if (requestJump)
                _jumpRequested = true;
            if (requestJumpCut)
                _jumpCutRequested = true;
        }

        /// <summary>
        /// PlaytesterAgent tarafından yalnızca Otonom Mod aktifken her FixedUpdate adımında çağrılır.
        /// </summary>
        public void StepCharacterPhysics()
        {
            if (_rb == null) return;

            if (_playerAdapter != null && isAutonomousMode)
            {
                _playerAdapter.SetExternalPlayerScriptsActive(false);
            }

            if (_jumpCooldownTimer > 0f)
                _jumpCooldownTimer -= Time.fixedDeltaTime;
            if (_wallReversalCooldown > 0f)
                _wallReversalCooldown -= Time.fixedDeltaTime;

            TimeSinceLastDirectionReversal += Time.fixedDeltaTime;

            CheckGroundedState();

            Vector2 vel = _rb.linearVelocity;

            // DURUM A: Oyun "Otomatik Sağa Giden ve Duvara Çarpınca Sola Dönen (Sadece Zıplama)" mekaniğine sahipse:
            if (ActiveMechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly)
            {
                vel.x = CurrentMoveDirection * physicsConfig.maxMoveSpeed;
            }
            else
            {
                // DURUM B: Standart Sağ/Sol + Zıplama kontrolü
                vel.x = _desiredHorizontalSpeed;
                if (Mathf.Abs(vel.x) > 0.1f)
                    CurrentMoveDirection = Mathf.Sign(vel.x);
            }

            // Zıplama kararını uygula (Yalnızca yere indikten sonra CanJump true olduğunda!)
            if (_jumpRequested && CanJump && _jumpCooldownTimer <= 0f)
            {
                vel.y = physicsConfig.jumpVelocity;
                _coyoteTimer = 0f;
                _jumpCooldownTimer = 0.14f;
                IsGrounded = false;
                OnJumpExecuted?.Invoke(transform.position);
            }
            _jumpRequested = false;

            // Değişken zıplama yüksekliği (Jump Cut)
            if (_jumpCutRequested)
            {
                _jumpCutRequested = false;
                if (vel.y > 0f)
                {
                    vel.y *= physicsConfig.jumpCutMultiplier;
                }
            }

            _rb.linearVelocity = vel;

            if (_playerAdapter != null)
            {
                _playerAdapter.SyncVisualsAndAnimator(vel, IsGrounded);
            }
        }

        private void FixedUpdate()
        {
            if (!isAutonomousMode)
            {
                if (_playerAdapter != null && _playerAdapter.externalMovementScripts.Count > 0)
                {
                    _playerAdapter.SetExternalPlayerScriptsActive(true);
                    return;
                }
            }
        }

        private void CheckGroundedState()
        {
            Bounds b = CharacterBounds;
            Vector2 boxCenter = new Vector2(b.center.x, b.min.y - (groundCheckExtraDepth * 0.5f));
            Vector2 boxSize = new Vector2(Mathf.Max(0.2f, b.size.x * 0.92f), groundCheckExtraDepth);

            Collider2D[] hits = Physics2D.OverlapBoxAll(boxCenter, boxSize, 0f, groundLayerMask);
            bool foundGround = false;
            PlatformNode detectedNode = null;

            if (_rb == null || _rb.linearVelocity.y <= 1.5f)
            {
                foreach (Collider2D hit in hits)
                {
                    if (hit == null || hit.gameObject == gameObject || hit.transform.IsChildOf(transform))
                        continue;

                    PlatformNode nodeOnHit = hit.GetComponent<PlatformNode>();
                    if (nodeOnHit != null && detectedNode == null)
                    {
                        detectedNode = nodeOnHit;
                    }

                    if (hit.isTrigger)
                        continue;

                    HazardZone hz = hit.GetComponent<HazardZone>();
                    if (hz != null && (hz.zoneType == HazardType.SpikeTrap || hz.zoneType == HazardType.AbyssKillZone))
                        continue;

                    string hitTypeName = hit.GetType().Name;
                    if (b.min.y >= hit.bounds.max.y - 0.35f || hitTypeName.Contains("Tilemap") || hit is CompositeCollider2D || hit is EdgeCollider2D || hit is PolygonCollider2D)
                    {
                        foundGround = true;
                        if (nodeOnHit != null)
                            detectedNode = nodeOnHit;
                    }
                }
            }

            if (foundGround)
            {
                HasLandedSinceReset = true;
                if (detectedNode != null && detectedNode != CurrentPlatform)
                {
                    CurrentPlatform = detectedNode;
                    OnNewPlatformLanded?.Invoke(detectedNode);
                }
            }

            IsGrounded = foundGround;
            if (IsGrounded)
            {
                _coyoteTimer = physicsConfig.coyoteTime;
            }
            else
            {
                _coyoteTimer = Mathf.Max(0f, _coyoteTimer - Time.fixedDeltaTime);
            }
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (!isAutonomousMode) return;
            ProcessHazardOrGoalContact(other);
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            if (!isAutonomousMode) return;
            if (collision == null || collision.collider == null) return;

            ProcessHazardOrGoalContact(collision.collider);

            // AutoRunner / Wall-Bounce modunda duvara çarpınca yön değiştir:
            if (ActiveMechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly && _wallReversalCooldown <= 0f)
            {
                string wallTag = (_playerAdapter != null && !string.IsNullOrEmpty(_playerAdapter.detectedWallBounceTag))
                    ? _playerAdapter.detectedWallBounceTag
                    : "Wall";

                bool isWallObject = false;
                try { isWallObject = collision.gameObject.CompareTag(wallTag); } catch { }

                HazardZone hz = collision.collider.GetComponent<HazardZone>();
                if (hz != null && hz.zoneType == HazardType.CeilingObstacle)
                    isWallObject = true;

                if (isWallObject)
                {
                    foreach (ContactPoint2D contact in collision.contacts)
                    {
                        if (Mathf.Abs(contact.normal.x) > 0.5f)
                        {
                            CurrentMoveDirection *= -1f;
                            TimeSinceLastDirectionReversal = 0f;
                            _wallReversalCooldown = 0.1f;
                            break;
                        }
                    }
                }
            }
        }

        private void ProcessHazardOrGoalContact(Collider2D other)
        {
            if (other == null) return;
            HazardZone hazard = other.GetComponent<HazardZone>();
            if (hazard == null && other.transform.parent != null)
                hazard = other.GetComponentInParent<HazardZone>();

            if (hazard != null)
            {
                if (hazard.zoneType == HazardType.GoalFlag)
                {
                    OnGoalReached?.Invoke(transform.position);
                }
                else if (hazard.zoneType == HazardType.SpikeTrap || hazard.zoneType == HazardType.AbyssKillZone)
                {
                    OnHazardTriggered?.Invoke(hazard.zoneType, transform.position);
                }
            }
        }
    }
}
