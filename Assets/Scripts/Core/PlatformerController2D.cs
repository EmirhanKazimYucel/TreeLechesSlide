using System;
using UnityEngine;

namespace PlaytesterAI.Core
{
    /// <summary>
    /// Evrensel 2D Platformer karakter kontrolcüsü (otonom test sırasında oyuncunun yerine geçen "gövde").
    ///
    /// İki kontrol mekaniğini destekler:
    ///  • StandardHorizontalAndJump  : A/D (sol/sağ) + W/Space (zıplama) — klasik platform oyunu.
    ///  • AutoRunnerOrWallBounce_JumpOnly : karakter sabit hızla koşar, "Wall" etiketli/duvar olarak sınıflanan
    ///    nesneye çarpınca yön değiştirir; oyuncu yalnızca zıplamayı kontrol eder (TreeLechesSlide).
    ///
    /// Fizik parametreleri (hız, zıplama hızı, yerçekimi çarpanı, coyote time, jump-cut) oyunun kendi
    /// script'lerinden <see cref="UniversalPlayerAdapter"/> ile okunur. Normal Play'de devre dışıdır.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    public class PlatformerController2D : MonoBehaviour
    {
        [Header("Fizik Yapılandırması")]
        public PlatformerPhysicsConfig physicsConfig = new PlatformerPhysicsConfig();

        [Header("Kontrol Modu")]
        [Tooltip("True ise otonom ajan tarafından, False ise oyuncunun kendi klavye kontrolü ile yönetilir.")]
        public bool isAutonomousMode = false;

        [Tooltip("True ise mekanik UniversalPlayerAdapter'dan değil aşağıdaki alandan okunur (eğitim arenaları).")]
        public bool overrideMechanic = false;
        public PlayerControlMechanic mechanicOverride = PlayerControlMechanic.StandardHorizontalAndJump;

        [Tooltip("Otomatik koşu modunda yön değiştirten duvar etiketi (adapter yoksa kullanılır).")]
        public string fallbackWallTag = "Wall";

        [Header("Zemin Algılama")]
        public LayerMask groundLayerMask = ~0;
        public float groundCheckExtraDepth = 0.22f;

        public bool IsGrounded { get; private set; }
        public bool HasLandedSinceReset { get; private set; }
        public bool CanJump => _coyoteTimer > 0f && HasLandedSinceReset && _jumpCooldownTimer <= 0f;
        public float CoyoteTimeRemaining => _coyoteTimer;
        public Vector2 Velocity => _rb != null ? _rb.linearVelocity : Vector2.zero;

        /// <summary>Karakterin üzerinde durduğu (veya en son durduğu) platform.</summary>
        public PlatformNode CurrentPlatform { get; private set; }

        /// <summary>Karakterin o anki hareket yönü (+1 = sağ, -1 = sol).</summary>
        public float CurrentMoveDirection { get; private set; } = 1.0f;

        public float TimeSinceLastDirectionReversal { get; private set; } = 99f;
        public int DirectionReversalCount { get; private set; }

        public PlayerControlMechanic ActiveMechanic
        {
            get
            {
                if (overrideMechanic) return mechanicOverride;
                if (_playerAdapter == null) _playerAdapter = GetComponent<UniversalPlayerAdapter>();
                return _playerAdapter != null ? _playerAdapter.detectedMechanic : PlayerControlMechanic.StandardHorizontalAndJump;
            }
        }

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
        private float _desiredHorizontalSpeed;
        private bool _jumpRequested;
        private bool _jumpCutRequested;
        private static PhysicsMaterial2D _zeroFrictionMaterial;
        private readonly Collider2D[] _groundHits = new Collider2D[16];

        public Bounds CharacterBounds => _collider != null ? _collider.bounds : new Bounds(transform.position, physicsConfig.characterSize);

        private void Awake()
        {
            InitializeComponents();
        }

        private void OnEnable()
        {
            InitializeComponents();
            if (_playerAdapter != null && isAutonomousMode)
                _playerAdapter.SetExternalPlayerScriptsActive(false);
        }

        private void OnDisable()
        {
            if (_playerAdapter != null && isAutonomousMode)
                _playerAdapter.SetExternalPlayerScriptsActive(true);
        }

        private void InitializeComponents()
        {
            if (_rb == null) _rb = GetComponent<Rigidbody2D>();
            if (_collider == null)
            {
                _collider = GetComponent<Collider2D>();
                if (_collider == null) _collider = GetComponentInChildren<Collider2D>();
            }
            if (_playerAdapter == null) _playerAdapter = GetComponent<UniversalPlayerAdapter>();
        }

        /// <summary>Otonom moda geçer/çıkar; oyunun kendi hareket script'lerini buna göre kapatır/açar.</summary>
        public void SetAutonomous(bool active)
        {
            InitializeComponents();
            isAutonomousMode = active;
            if (_playerAdapter != null)
                _playerAdapter.SetExternalPlayerScriptsActive(!active);
            if (active) ApplyPhysicsParameters();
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
            _rb.interpolation = RigidbodyInterpolation2D.None;

            if (_collider != null && Application.isPlaying)
            {
                if (_zeroFrictionMaterial == null)
                    _zeroFrictionMaterial = new PhysicsMaterial2D("PlaytesterZeroFriction") { friction = 0f, bounciness = 0f };
                _collider.sharedMaterial = _zeroFrictionMaterial;
            }
        }

        public void ResetToSpawn(Vector3 spawnPos, float initialDirection = 1f)
        {
            InitializeComponents();
            transform.position = spawnPos;
            if (_rb != null)
            {
                _rb.gravityScale = physicsConfig.gravityScale;
                _rb.position = spawnPos;
                _rb.linearVelocity = Vector2.zero;
                _rb.angularVelocity = 0f;
            }
            if (_playerAdapter != null)
                _playerAdapter.ResetExternalDirectionState();

            // Karakter havada doğabileceği için yere ilk kez değene kadar zıplayamaz.
            _coyoteTimer = 0f;
            HasLandedSinceReset = false;
            IsGrounded = false;
            _jumpCooldownTimer = 0f;
            _wallReversalCooldown = 0f;
            _desiredHorizontalSpeed = 0f;
            _jumpRequested = false;
            _jumpCutRequested = false;
            CurrentMoveDirection = initialDirection >= 0f ? 1f : -1f;
            TimeSinceLastDirectionReversal = 99f;
            DirectionReversalCount = 0;
            CurrentPlatform = null;
        }

        /// <summary>
        /// Ayrık aksiyon arayüzü. horizontal: 0 = sol, 1 = dur, 2 = sağ (otomatik koşu modunda yok sayılır).
        /// jump: zıplama tuşuna basma isteği; jumpCut: tuşu bırakma (yükselirken dikey hızı keser).
        /// </summary>
        public void SetInput(int horizontal, bool jump, bool jumpCut)
        {
            float speed = 0f;
            if (horizontal == 0) speed = -physicsConfig.maxMoveSpeed;
            else if (horizontal == 2) speed = physicsConfig.maxMoveSpeed;
            _desiredHorizontalSpeed = speed;
            if (jump) _jumpRequested = true;
            if (jumpCut) _jumpCutRequested = true;
        }

        public void SetAutonomousContinuousVelocity(float targetVx, bool requestJump, bool requestJumpCut = false)
        {
            _desiredHorizontalSpeed = Mathf.Clamp(targetVx, -physicsConfig.maxMoveSpeed, physicsConfig.maxMoveSpeed);
            if (requestJump) _jumpRequested = true;
            if (requestJumpCut) _jumpCutRequested = true;
        }

        /// <summary>Ajan tarafından otonom moddayken her FixedUpdate adımında bir kez çağrılır.</summary>
        /// <returns>Bu adımda zıplama gerçekleştiyse true.</returns>
        public bool StepCharacterPhysics()
        {
            if (_rb == null) return false;
            float dt = Time.fixedDeltaTime;

            if (_jumpCooldownTimer > 0f) _jumpCooldownTimer -= dt;
            if (_wallReversalCooldown > 0f) _wallReversalCooldown -= dt;
            TimeSinceLastDirectionReversal += dt;

            CheckGroundedState();

            Vector2 vel = _rb.linearVelocity;

            if (ActiveMechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly)
            {
                vel.x = CurrentMoveDirection * physicsConfig.maxMoveSpeed;
            }
            else
            {
                vel.x = _desiredHorizontalSpeed;
                if (Mathf.Abs(vel.x) > 0.1f)
                    CurrentMoveDirection = Mathf.Sign(vel.x);
            }

            bool jumped = false;
            if (_jumpRequested && CanJump)
            {
                vel.y = physicsConfig.jumpVelocity;
                _coyoteTimer = 0f;
                _jumpCooldownTimer = 0.14f;
                IsGrounded = false;
                jumped = true;
                OnJumpExecuted?.Invoke(transform.position);
            }
            _jumpRequested = false;

            if (_jumpCutRequested)
            {
                _jumpCutRequested = false;
                if (vel.y > 0f && !jumped)
                    vel.y *= physicsConfig.jumpCutMultiplier;
            }

            _rb.linearVelocity = vel;

            if (_playerAdapter != null)
                _playerAdapter.SyncVisualsAndAnimator(vel, IsGrounded);

            return jumped;
        }

        private void CheckGroundedState()
        {
            Bounds b = CharacterBounds;
            Vector2 boxCenter = new Vector2(b.center.x, b.min.y - (groundCheckExtraDepth * 0.5f));
            Vector2 boxSize = new Vector2(Mathf.Max(0.2f, b.size.x * 0.92f), groundCheckExtraDepth);

            ContactFilter2D filter = new ContactFilter2D();
            filter.SetLayerMask(groundLayerMask);
            filter.useTriggers = true;
            int count = Physics2D.OverlapBox(boxCenter, boxSize, 0f, filter, _groundHits);

            bool foundGround = false;
            PlatformNode detectedNode = null;

            if (_rb == null || _rb.linearVelocity.y <= 1.5f)
            {
                for (int i = 0; i < count; i++)
                {
                    Collider2D hit = _groundHits[i];
                    if (hit == null || hit.gameObject == gameObject || hit.transform.IsChildOf(transform))
                        continue;

                    PlatformNode nodeOnHit = hit.GetComponent<PlatformNode>();
                    if (hit.isTrigger)
                    {
                        // Tilemap'ten türetilmiş sanal platform düğümleri tetikleyicidir; yalnızca kimlik bilgisi için kullanılır.
                        if (nodeOnHit != null && detectedNode == null) detectedNode = nodeOnHit;
                        continue;
                    }

                    HazardZone hz = hit.GetComponent<HazardZone>();
                    if (hz != null && (hz.zoneType == HazardType.SpikeTrap || hz.zoneType == HazardType.AbyssKillZone))
                        continue;

                    bool standingOnTop = b.min.y >= hit.bounds.max.y - 0.35f;
                    bool complexSurface = hit is CompositeCollider2D || hit is EdgeCollider2D || hit is PolygonCollider2D
                                          || hit.GetType().Name.Contains("Tilemap");
                    if (standingOnTop || complexSurface)
                    {
                        foundGround = true;
                        if (nodeOnHit != null) detectedNode = nodeOnHit;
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
                _coyoteTimer = physicsConfig.coyoteTime;
            else
                _coyoteTimer = Mathf.Max(0f, _coyoteTimer - Time.fixedDeltaTime);
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (!isAutonomousMode) return;
            ProcessHazardOrGoalContact(other);
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            if (!isAutonomousMode || collision == null || collision.collider == null) return;

            ProcessHazardOrGoalContact(collision.collider);

            if (ActiveMechanic != PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly || _wallReversalCooldown > 0f)
                return;

            if (!IsWallBounceSurface(collision.collider)) return;

            int contactCount = collision.contactCount;
            for (int i = 0; i < contactCount; i++)
            {
                ContactPoint2D contact = collision.GetContact(i);
                // Yalnızca karakterin gidiş yönüne karşı gelen dik yüzey yön değiştirtir.
                if (Mathf.Abs(contact.normal.x) > 0.5f && Mathf.Sign(contact.normal.x) != Mathf.Sign(CurrentMoveDirection))
                {
                    CurrentMoveDirection *= -1f;
                    TimeSinceLastDirectionReversal = 0f;
                    DirectionReversalCount++;
                    _wallReversalCooldown = 0.1f;
                    break;
                }
            }
        }

        private bool IsWallBounceSurface(Collider2D col)
        {
            HazardZone hz = col.GetComponent<HazardZone>();
            if (hz != null && hz.zoneType == HazardType.CeilingObstacle) return true;

            string wallTag = (_playerAdapter != null && !string.IsNullOrEmpty(_playerAdapter.detectedWallBounceTag))
                ? _playerAdapter.detectedWallBounceTag
                : fallbackWallTag;
            if (string.IsNullOrEmpty(wallTag)) return false;
            try { return col.gameObject.CompareTag(wallTag); }
            catch (UnityException) { return false; } // Etiket projede tanımlı değil.
        }

        private void ProcessHazardOrGoalContact(Collider2D other)
        {
            if (other == null) return;
            HazardZone hazard = other.GetComponent<HazardZone>();
            if (hazard == null && other.transform.parent != null)
                hazard = other.GetComponentInParent<HazardZone>();
            if (hazard == null) return;

            if (hazard.zoneType == HazardType.GoalFlag)
                OnGoalReached?.Invoke(transform.position);
            else if (hazard.zoneType == HazardType.SpikeTrap || hazard.zoneType == HazardType.AbyssKillZone)
                OnHazardTriggered?.Invoke(hazard.zoneType, transform.position);
        }
    }
}
