using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PlaytesterAI.Core
{
    /// <summary>
    /// Oyunun kontrol ve hareket mekaniği türü.
    /// </summary>
    public enum PlayerControlMechanic
    {
        [Tooltip("Standart 2D Platformer: Oyuncu hem Sağa/Sola yön verir hem de Zıplar")]
        StandardHorizontalAndJump = 0,

        [Tooltip("Otomatik Koşu / Duvar Sekmeli (Sadece Zıplama): Karakter kendisi sabit hızla sağa/sola gider, duvara çarpınca yön değiştirir; bot sadece zıplama zamanlamasını yönetir")]
        AutoRunnerOrWallBounce_JumpOnly = 1
    }

    /// <summary>
    /// Mevcut bir 2D platform oyunundaki halihazırda var olan Player nesnesini analiz eden adaptör sınıfı.
    /// 1. C# Reflection (MonoBehaviour + bağlı ScriptableObject / veri sınıfları dahil derin tarama) ve
    ///    Kaynak Kod (MonoScript) analizi ile geliştiricinin yazdığı Player scriptlerini inceler.
    /// 2. Hız (moveSpeed), Zıplama Kuvveti (jumpForce), Yerçekimi (gravityScale), Coyote Time ve Jump Cut
    ///    parametrelerini ScriptableObject (örn. PlayerData) içinde bile olsa otomatik bulup çıkarır.
    /// 3. Oyunun "Tam Kontrollü (Sağ/Sol + Zıplama)" mı yoksa "Otomatik Giden / Duvara Çarpınca Yön Değiştiren (Sadece Zıplama)"
    ///    mekaniğine mi sahip olduğunu ve hangi Tag ile yön değiştirdiğini (örn. "Wall") otomatik tespit eder.
    /// </summary>
    [ExecuteAlways]
    public class UniversalPlayerAdapter : MonoBehaviour
    {
        [Header("Keşfedilen Mevcut Player Bileşenleri")]
        public Rigidbody2D playerRigidbody;
        public Collider2D playerCollider;
        public Animator playerAnimator;
        public SpriteRenderer playerSpriteRenderer;

        [Header("Otomatik Tespit Edilen Oyun Mekaniği")]
        public PlayerControlMechanic detectedMechanic = PlayerControlMechanic.StandardHorizontalAndJump;
        public string mechanicAnalysisSummary = "Standart Sağ/Sol + Zıplama";
        public string detectedWallBounceTag = "Wall";

        [Tooltip("Oyuncunun kendi hareket scriptleri")]
        public List<MonoBehaviour> externalMovementScripts = new List<MonoBehaviour>();

        [Header("Reflection ve ScriptableObject Analizi İle Okunan Fizik Değerleri")]
        public string detectedScriptName = "Yok";
        public string detectedSpeedFieldName = "Varsayılan (5.0)";
        public string detectedJumpFieldName = "Varsayılan (15.0)";
        public string detectedGravityFieldName = "Rigidbody2D (3.0)";
        public float extractedMoveSpeed = 5.0f;
        public float extractedJumpVelocity = 15.0f;
        public float extractedGravityScale = 3.0f;
        public float extractedCoyoteTime = 0.15f;
        public float extractedJumpCutMultiplier = 0.5f;

        private float _rawJumpValue;
        private string _rawJumpFieldLower = "";
        private string _rawJumpFieldPath = "";

        private static readonly string[] SpeedKeywords = new string[]
        {
            "movespeed", "runspeed", "walkspeed", "maxspeed", "speed", "hiz", "harekethizi", "yatayhiz", "velocityx"
        };

        private static readonly string[] JumpKeywords = new string[]
        {
            "jumpforce", "jumppower", "jumpvelocity", "jumpspeed", "jumpheight", "ziplamagucu", "ziplamahizi", "ziplamakuvveti"
        };

        private static readonly string[] GravityKeywords = new string[]
        {
            "gravityscale", "gravitymultiplier", "fallgravity", "yercekimi"
        };

        private static readonly string[] CoyoteKeywords = new string[]
        {
            "coyotetime", "coyoteduration", "coyote", "hangtime"
        };

        private static readonly string[] JumpCutKeywords = new string[]
        {
            "jumpcutmultiplier", "jumpcut", "lowjumpmultiplier", "shortjump"
        };

        private static readonly string[] DirectionFieldKeywords = new string[]
        {
            "currentdirection", "dir", "direction", "movedir", "movedirection", "yon", "hareketyonu", "facingright", "isright", "goingright"
        };

        /// <summary>
        /// Mevcut Player nesnesi üzerindeki tüm bileşenleri, bağlı ScriptableObject varlıklarını (örn. PlayerData)
        /// ve C# kaynak kodunu derinlemesine tarayarak hız, zıplama kuvveti, yerçekimi ve hareket mekaniğini çıkarır.
        /// </summary>
        public void InspectAndAdaptExistingPlayer(PlatformerPhysicsConfig targetConfig)
        {
            playerRigidbody = GetComponent<Rigidbody2D>();
            playerCollider = GetComponent<Collider2D>();
            if (playerCollider == null) playerCollider = GetComponentInChildren<Collider2D>();
            playerAnimator = GetComponentInChildren<Animator>();
            playerSpriteRenderer = GetComponentInChildren<SpriteRenderer>();

            if (playerRigidbody != null)
            {
                extractedGravityScale = Mathf.Max(0.1f, playerRigidbody.gravityScale);
                detectedGravityFieldName = $"Rigidbody2D.gravityScale = {extractedGravityScale:F2}";
                targetConfig.baseGravity = Mathf.Abs(Physics2D.gravity.y) > 0.01f ? Mathf.Abs(Physics2D.gravity.y) : 9.81f;
            }

            if (playerCollider != null)
            {
                Bounds b = playerCollider.bounds;
                if (b.size.x > 0.05f && b.size.y > 0.05f)
                {
                    targetConfig.characterSize = new Vector2(b.size.x, b.size.y);
                }
            }

            externalMovementScripts.Clear();
            MonoBehaviour[] allScripts = GetComponents<MonoBehaviour>();

            bool foundSpeed = false;
            bool foundJump = false;
            bool foundGravity = false;
            bool foundCoyote = false;
            bool foundJumpCut = false;
            bool hasDirectionField = false;
            bool sourceHasHorizontalInput = false;
            bool sourceHasAutoReverseOnWall = false;
            bool inspectedAnySource = false;

            List<string> discoveredScriptNames = new List<string>();
            HashSet<object> visitedObjects = new HashSet<object>();

            foreach (MonoBehaviour mb in allScripts)
            {
                if (mb == null) continue;
                Type t = mb.GetType();
                string ns = t.Namespace ?? "";

                // Kendi PlaytesterAI script'lerimizi ve Unity paket bileşenlerini (ML-Agents BehaviorParameters,
                // DecisionRequester vb.) atla; yalnızca oyunun kendi script'lerini incele / devre dışı bırak.
                if (ns.StartsWith("PlaytesterAI") || ns.StartsWith("Unity"))
                    continue;

                externalMovementScripts.Add(mb);
                if (!discoveredScriptNames.Contains(t.Name))
                    discoveredScriptNames.Add(t.Name);

                // 1. Derin Alan (Field) Taraması: Hem MonoBehaviour hem de içindeki ScriptableObject (PlayerData vb.) nesnelerini tara!
                InspectObjectFieldsRecursive(
                    mb,
                    t.Name,
                    0,
                    visitedObjects,
                    ref foundSpeed,
                    ref foundJump,
                    ref foundGravity,
                    ref foundCoyote,
                    ref foundJumpCut,
                    ref hasDirectionField,
                    targetConfig.baseGravity);

                // 2. C# Kaynak Kodunu (MonoScript) analiz et
#if UNITY_EDITOR
                UnityEditor.MonoScript monoScript = UnityEditor.MonoScript.FromMonoBehaviour(mb);
                if (monoScript != null && !string.IsNullOrEmpty(monoScript.text))
                {
                    inspectedAnySource = true;
                    string rawCode = monoScript.text;
                    string codeLower = rawCode.ToLowerInvariant();

                    // Yatay klavye girdisi var mı?
                    if (codeLower.Contains("\"horizontal\"") ||
                        codeLower.Contains("keycode.a") || codeLower.Contains("keycode.d") ||
                        codeLower.Contains("keycode.leftarrow") || codeLower.Contains("keycode.rightarrow") ||
                        codeLower.Contains("moveinput.x") || codeLower.Contains("input.getaxis") ||
                        codeLower.Contains(".akey") || codeLower.Contains(".dkey") ||
                        codeLower.Contains(".leftarrowkey") || codeLower.Contains(".rightarrowkey") ||
                        codeLower.Contains("readvalue<vector2>"))
                    {
                        sourceHasHorizontalInput = true;
                    }

                    // Çarpışmada otomatik yön değiştirme (Wall-Bounce / Auto-Reverse) kalıpları var mı?
                    bool hasCollisionOrEvent = codeLower.Contains("oncollisionenter2d") || codeLower.Contains("ontriggerenter2d") ||
                                               codeLower.Contains("onwallhit") || codeLower.Contains("reversedirection");
                    bool hasReversalMath = codeLower.Contains("*= -1") || codeLower.Contains("= -dir") || codeLower.Contains("= -currentdirection") ||
                                           codeLower.Contains("= -speed") || codeLower.Contains("= -movespeed") ||
                                           codeLower.Contains("reversedirection") || codeLower.Contains("onwallhit");

                    if (hasCollisionOrEvent && hasReversalMath)
                    {
                        sourceHasAutoReverseOnWall = true;
                    }

                    // Duvar Tag'i var mı? (Örn: CompareTag("Wall"))
                    Match tagMatch = Regex.Match(rawCode, @"CompareTag\s*\(\s*""([^""]+)""\s*\)", RegexOptions.IgnoreCase);
                    if (tagMatch.Success && !string.IsNullOrEmpty(tagMatch.Groups[1].Value))
                    {
                        string tagCandidate = tagMatch.Groups[1].Value;
                        if (!tagCandidate.Equals("Player", StringComparison.OrdinalIgnoreCase))
                        {
                            detectedWallBounceTag = tagCandidate;
                        }
                    }
                }
#endif
            }

            // Zıplama değerini, yerçekimi çarpanı (ScriptableObject içinde bile olsa) bulunduktan SONRA hıza çevir.
            if (foundJump)
            {
                float effG = targetConfig.baseGravity * extractedGravityScale;
                extractedJumpVelocity = ConvertJumpValueToVelocity(_rawJumpValue, _rawJumpFieldLower, effG);
                detectedJumpFieldName = $"{_rawJumpFieldPath} = {_rawJumpValue:F2} (→ v0y={extractedJumpVelocity:F2})";
            }

            detectedScriptName = discoveredScriptNames.Count > 0 ? string.Join(", ", discoveredScriptNames) : "Yok";

            // Mekaniğe karar ver:
            if (sourceHasAutoReverseOnWall || (inspectedAnySource && !sourceHasHorizontalInput) || (!sourceHasHorizontalInput && hasDirectionField))
            {
                detectedMechanic = PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly;
                mechanicAnalysisSummary = $"Otomatik Koşu & '{detectedWallBounceTag}' Çarpışmasında Yön Değiştirme (Sadece Zıplama)";
            }
            else
            {
                detectedMechanic = PlayerControlMechanic.StandardHorizontalAndJump;
                mechanicAnalysisSummary = "Standart Sağ/Sol Yön + Zıplama Kontrollü";
            }

            // Okunan gerçek fizik değerlerini hedef konfigürasyona aktar
            targetConfig.maxMoveSpeed = extractedMoveSpeed;
            targetConfig.gravityScale = extractedGravityScale;
            targetConfig.jumpVelocity = extractedJumpVelocity;
            targetConfig.coyoteTime = extractedCoyoteTime;
            targetConfig.jumpCutMultiplier = extractedJumpCutMultiplier;

            // Not: Rigidbody2D.gravityScale burada DEĞİŞTİRİLMEZ (sahne verisini bozmamak için);
            // otonom mod başlarken PlatformerController2D.ApplyPhysicsParameters() uygular.

            Debug.Log($"[UniversalPlayerAdapter] Mevcut Player ('{gameObject.name}') derinlemesine analiz edildi!\n" +
                      $"• Tespit Edilen Mekanik: {mechanicAnalysisSummary}\n" +
                      $"• Scriptler: {detectedScriptName}\n" +
                      $"• Okunan Hız: {detectedSpeedFieldName} | Zıplama: {detectedJumpFieldName} | Yerçekimi: {detectedGravityFieldName}\n" +
                      $"• CoyoteTime: {extractedCoyoteTime:F2}s | JumpCut: {extractedJumpCutMultiplier:F2} | h_max: {targetConfig.MaxJumpHeight:F2}m | Menzil: {targetConfig.MaxFlatHorizontalReach:F2}m (Efektif: {targetConfig.MaxFlatEffectiveReach:F2}m)");
        }

        private void InspectObjectFieldsRecursive(
            object targetObj,
            string ownerPath,
            int depth,
            HashSet<object> visited,
            ref bool foundSpeed,
            ref bool foundJump,
            ref bool foundGravity,
            ref bool foundCoyote,
            ref bool foundJumpCut,
            ref bool hasDirectionField,
            float baseGravity)
        {
            if (targetObj == null || depth > 2 || visited.Contains(targetObj))
                return;

            visited.Add(targetObj);
            Type t = targetObj.GetType();

            FieldInfo[] fields = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            foreach (FieldInfo fi in fields)
            {
                string lowerName = fi.Name.ToLowerInvariant();
                if (MatchesDirectionField(fi.Name))
                {
                    hasDirectionField = true;
                }

                object rawFieldVal = null;
                try { rawFieldVal = fi.GetValue(targetObj); } catch { continue; }
                if (rawFieldVal == null) continue;

                Type ft = fi.FieldType;

                // Sayısal alan mı? (float / int)
                if (ft == typeof(float) || ft == typeof(int))
                {
                    float val = Mathf.Abs(Convert.ToSingle(rawFieldVal));

                    if (!foundGravity && MatchesKeyword(lowerName, GravityKeywords) && val >= 0.1f && val <= 25f)
                    {
                        extractedGravityScale = val;
                        detectedGravityFieldName = $"{ownerPath}.{fi.Name} = {val:F2}";
                        foundGravity = true;
                    }
                    else if (!foundSpeed && MatchesKeyword(lowerName, SpeedKeywords) && val >= 0.5f && val <= 50f)
                    {
                        extractedMoveSpeed = val;
                        detectedSpeedFieldName = $"{ownerPath}.{fi.Name} = {val:F2}";
                        foundSpeed = true;
                    }
                    else if (!foundJump && MatchesKeyword(lowerName, JumpKeywords) && val >= 1.0f && val <= 2000f)
                    {
                        _rawJumpValue = val;
                        _rawJumpFieldLower = lowerName;
                        _rawJumpFieldPath = $"{ownerPath}.{fi.Name}";
                        foundJump = true;
                    }
                    else if (!foundCoyote && MatchesKeyword(lowerName, CoyoteKeywords) && val >= 0.01f && val <= 1.0f)
                    {
                        extractedCoyoteTime = val;
                        foundCoyote = true;
                    }
                    else if (!foundJumpCut && MatchesKeyword(lowerName, JumpCutKeywords) && val >= 0.05f && val <= 1.0f)
                    {
                        extractedJumpCutMultiplier = val;
                        foundJumpCut = true;
                    }
                    continue;
                }

                // Bağlı bir ScriptableObject (örn. PlayerData) veya özel veri sınıfı mı?
                if (typeof(ScriptableObject).IsAssignableFrom(ft) ||
                    (ft.IsClass && ft != typeof(string) && !(ft.Namespace ?? "").StartsWith("UnityEngine") && !(ft.Namespace ?? "").StartsWith("System")))
                {
                    string subPath = rawFieldVal is UnityEngine.Object uObj ? $"{ownerPath}.{fi.Name}({uObj.name})" : $"{ownerPath}.{fi.Name}";
                    InspectObjectFieldsRecursive(
                        rawFieldVal,
                        subPath,
                        depth + 1,
                        visited,
                        ref foundSpeed,
                        ref foundJump,
                        ref foundGravity,
                        ref foundCoyote,
                        ref foundJumpCut,
                        ref hasDirectionField,
                        baseGravity);
                }
            }
        }

        /// <summary>
        /// Otonom simülasyon sırasında oyunun klavye ve kendi FixedUpdate/Update scriptlerinin
        /// deterministik RL fiziğiyle çakışmaması için geçici olarak devre dışı bırakır;
        /// simülasyon bittiğinde tekrar aktif eder.
        /// </summary>
        public void SetExternalPlayerScriptsActive(bool active)
        {
            foreach (var mb in externalMovementScripts)
            {
                if (mb != null)
                {
                    mb.enabled = active;
                }
            }
        }

        /// <summary>
        /// Mevcut Player scriptinde yön değişkeni (currentDirection / dir = 1 veya -1) varsa başlangıçta sağa (+1) sıfırlar.
        /// </summary>
        public void ResetExternalDirectionState()
        {
            foreach (var mb in externalMovementScripts)
            {
                if (mb == null) continue;
                FieldInfo[] fields = mb.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (FieldInfo fi in fields)
                {
                    string lower = fi.Name.ToLowerInvariant();
                    if (MatchesDirectionField(fi.Name))
                    {
                        if (fi.FieldType == typeof(float)) fi.SetValue(mb, 1.0f);
                        else if (fi.FieldType == typeof(int)) fi.SetValue(mb, 1);
                        else if (fi.FieldType == typeof(bool) && (lower.Contains("right") || lower.Contains("sag"))) fi.SetValue(mb, true);
                    }
                }
            }
        }

        /// <summary>
        /// Mevcut Player'ın görsel yönünü (flipX / localScale) ve varsa Animator parametrelerini günceller.
        /// </summary>
        public void SyncVisualsAndAnimator(Vector2 velocity, bool isGrounded)
        {
            if (playerSpriteRenderer != null && Mathf.Abs(velocity.x) > 0.1f)
            {
                if (transform.localScale.x > 0f)
                    playerSpriteRenderer.flipX = (velocity.x < -0.1f);
            }

            if (playerAnimator != null && playerAnimator.runtimeAnimatorController != null)
            {
                foreach (AnimatorControllerParameter param in playerAnimator.parameters)
                {
                    string pLower = param.name.ToLowerInvariant();
                    if (param.type == AnimatorControllerParameterType.Float)
                    {
                        if (pLower.Contains("speed") || pLower.Contains("hiz") || pLower.Contains("velx") || pLower == "xvelocity")
                            playerAnimator.SetFloat(param.name, Mathf.Abs(velocity.x));
                        else if (pLower.Contains("vely") || pLower == "yvelocity" || pLower.Contains("vertical"))
                            playerAnimator.SetFloat(param.name, velocity.y);
                    }
                    else if (param.type == AnimatorControllerParameterType.Bool)
                    {
                        if (pLower.Contains("ground") || pLower.Contains("yerde"))
                            playerAnimator.SetBool(param.name, isGrounded);
                        else if (pLower.Contains("jump") || pLower.Contains("zipla"))
                            playerAnimator.SetBool(param.name, !isGrounded);
                        else if (pLower.Contains("run") || pLower.Contains("walk") || pLower.Contains("move"))
                            playerAnimator.SetBool(param.name, Mathf.Abs(velocity.x) > 0.1f);
                    }
                }
            }
        }

        /// <summary>Yön alanı eşleşmesi kelime parçalarıyla yapılır ("redirectCount" bir yön alanı değildir).</summary>
        private static bool MatchesDirectionField(string fieldName)
        {
            string clean = fieldName.StartsWith("m_") ? fieldName.Substring(2) : fieldName.TrimStart('_');
            var tokens = PlaytesterAI.Environment.UniversalSceneScanner.Tokenize(clean);
            foreach (string t in tokens)
                foreach (string kw in DirectionFieldKeywords)
                    if (t == kw) return true;
            return false;
        }

        private static bool MatchesKeyword(string fieldNameLower, string[] keywords)
        {
            foreach (string kw in keywords)
            {
                if (fieldNameLower.Contains(kw))
                    return true;
            }
            return false;
        }

        private float ConvertJumpValueToVelocity(float rawVal, string fieldNameLower, float effectiveGravity)
        {
            float mass = (playerRigidbody != null && playerRigidbody.mass > 0.01f) ? playerRigidbody.mass : 1.0f;

            if (rawVal > 60f)
            {
                return Mathf.Clamp((rawVal / mass) * Time.fixedDeltaTime, 6.0f, 25.0f);
            }

            if (fieldNameLower.Contains("height") && rawVal <= 6.5f)
            {
                return Mathf.Sqrt(2f * effectiveGravity * rawVal);
            }

            return Mathf.Clamp(rawVal / mass, 5.0f, 30.0f);
        }
    }
}
