using System.Collections.Generic;
using UnityEngine;
using PlaytesterAI.Core;

namespace PlaytesterAI.Environment
{
    /// <summary>Bir müfredat aşamasının prosedürel üretim parametreleri.</summary>
    [System.Serializable]
    public struct CurriculumStageParams
    {
        public int minPlatforms, maxPlatforms;
        public float minWidth, maxWidth;
        public float minGap;
        [Tooltip("Yatay boşluğun, o yükseklik farkındaki saf balistik menzile oranının üst sınırı.")]
        public float maxGapFractionOfReach;
        [Tooltip("Dikey fark aralığı (h_max'a oranla).")]
        public float minDyFraction, maxDyFraction;
        public float platformSpikeProbability;
        public float pitSpikeProbability;
        public float blockProbability;
        [Tooltip("Sadece-zıplama: duvardan sekip yön değiştirme; standart: geri dönüşlü merdiven.")]
        public float switchbackProbability;

        public static CurriculumStageParams ForStage(int stage)
        {
            switch (Mathf.Clamp(stage, 0, 3))
            {
                case 0:
                    return new CurriculumStageParams
                    {
                        minPlatforms = 3, maxPlatforms = 4, minWidth = 3.0f, maxWidth = 5.0f,
                        minGap = 0.6f, maxGapFractionOfReach = 0.45f, minDyFraction = -0.15f, maxDyFraction = 0.15f,
                        platformSpikeProbability = 0f, pitSpikeProbability = 0f, blockProbability = 0f, switchbackProbability = 0f
                    };
                case 1:
                    return new CurriculumStageParams
                    {
                        minPlatforms = 4, maxPlatforms = 6, minWidth = 2.5f, maxWidth = 4.5f,
                        minGap = 0.8f, maxGapFractionOfReach = 0.65f, minDyFraction = -0.4f, maxDyFraction = 0.4f,
                        platformSpikeProbability = 0.2f, pitSpikeProbability = 0.3f, blockProbability = 0.15f, switchbackProbability = 0.15f
                    };
                case 2:
                    return new CurriculumStageParams
                    {
                        minPlatforms = 5, maxPlatforms = 8, minWidth = 2.0f, maxWidth = 4.2f,
                        minGap = 1.0f, maxGapFractionOfReach = 0.8f, minDyFraction = -0.65f, maxDyFraction = 0.6f,
                        platformSpikeProbability = 0.3f, pitSpikeProbability = 0.45f, blockProbability = 0.25f, switchbackProbability = 0.3f
                    };
                default:
                    return new CurriculumStageParams
                    {
                        minPlatforms = 6, maxPlatforms = 10, minWidth = 1.6f, maxWidth = 4.0f,
                        minGap = 1.0f, maxGapFractionOfReach = 0.92f, minDyFraction = -0.85f, maxDyFraction = 0.75f,
                        platformSpikeProbability = 0.4f, pitSpikeProbability = 0.5f, blockProbability = 0.3f, switchbackProbability = 0.35f
                    };
            }
        }
    }

    /// <summary>Üretilen seviyenin özet bilgisi (değerlendirme ve rapor için).</summary>
    [System.Serializable]
    public class GeneratedLevelInfo
    {
        public int seed;
        public int stage;
        public int platformCount;
        public int platformSpikes;
        public int pitSpikes;
        public int blocks;
        public int switchbacks;
        public float initialDirection = 1f;
        public Vector3 spawnPosition;
    }

    /// <summary>
    /// Her iki kontrol mekaniği için müfredatlı (curriculum) prosedürel 2D platform seviyesi üreteci.
    ///
    /// Üretilen her ardışık platform geçişi, karakterin fizik parametrelerinden hesaplanan analitik kinematik zarfın
    /// içinde kalacak şekilde örneklenir (yatay boşluk ≤ k · R(Δy), Δy ≤ k · h_max). Aşama yükseldikçe k büyür,
    /// platformlar daralır; diken, engel bloğu ve (sadece-zıplama modunda) duvardan sekme / (standart modda) geri
    /// dönüşlü merdiven bölümleri eklenir. Nesneler havuzlanır; her epizotta yeniden kullanılır.
    /// </summary>
    public class CurriculumLevelGenerator : MonoBehaviour
    {
        public PlayerControlMechanic mechanic = PlayerControlMechanic.StandardHorizontalAndJump;
        public bool createVisuals = true;
        public string wallTag = "Wall";
        public float platformThickness = 0.6f;

        [Header("Son Üretim (Salt Okunur)")]
        public GeneratedLevelInfo lastLevel = new GeneratedLevelInfo();

        private readonly List<GameObject> _platformPool = new List<GameObject>();
        private readonly List<GameObject> _spikePool = new List<GameObject>();
        private readonly List<GameObject> _wallPool = new List<GameObject>();
        private readonly List<GameObject> _blockPool = new List<GameObject>();
        private GameObject _goal;
        private GameObject _abyss;
        private int _platformsUsed, _spikesUsed, _wallsUsed, _blocksUsed;

        private static Sprite _unitSprite;

        private struct Box
        {
            public Vector2 min, max;
            public Box(Vector2 min, Vector2 max) { this.min = min; this.max = max; }
            public static Box FromTop(float left, float right, float top, float thickness)
                => new Box(new Vector2(left, top - thickness), new Vector2(right, top));
            public bool Overlaps(Box o, float pad = 0f)
                => min.x - pad < o.max.x && max.x + pad > o.min.x && min.y - pad < o.max.y && max.y + pad > o.min.y;
        }

        private struct PlannedPlatform
        {
            public float left, right, top;
            public bool spike;
            public bool block;
            public float Width => right - left;
        }

        // ------------------------------------------------------------------------------------------------------
        // Üretim
        // ------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Seviyeyi üretir. Konumlar bu nesnenin yerel uzayındadır (arena ofseti otomatik uygulanır).
        /// </summary>
        public GeneratedLevelInfo Generate(int stage, int seed, PlatformerPhysicsConfig physics)
        {
            System.Random rng = new System.Random(seed);
            CurriculumStageParams sp = CurriculumStageParams.ForStage(stage);

            List<PlannedPlatform> plats = null;
            List<Box> walls = null;
            List<float> wallFaces = null;
            int switchbacks = 0;
            float initialDir = 1f;

            // Çakışmasız bir yerleşim bulunana kadar birkaç deneme yap.
            for (int attempt = 0; attempt < 8; attempt++)
            {
                initialDir = (mechanic == PlayerControlMechanic.StandardHorizontalAndJump && rng.NextDouble() < 0.3) ? -1f : 1f;
                if (TryPlan(rng, sp, physics, initialDir, out plats, out walls, out wallFaces, out switchbacks))
                    break;
            }

            BeginBuild();
            var info = new GeneratedLevelInfo { seed = seed, stage = stage, initialDirection = initialDir };
            float minTop = float.MaxValue;
            float minX = float.MaxValue, maxX = float.MinValue;

            for (int i = 0; i < plats.Count; i++)
            {
                PlannedPlatform p = plats[i];
                GameObject go = AcquirePlatform(i, p.left, p.right, p.top);
                minTop = Mathf.Min(minTop, p.top);
                minX = Mathf.Min(minX, p.left);
                maxX = Mathf.Max(maxX, p.right);

                float dir = DirectionOfPlatform(plats, i, initialDir);
                if (p.spike)
                {
                    float sx = dir > 0 ? p.left + 2.0f : p.right - 2.0f;
                    AcquireSpike(new Vector2(sx, p.top + 0.25f), new Vector2(0.8f, 0.5f));
                    info.platformSpikes++;
                }
                if (p.block)
                {
                    float bh = Mathf.Lerp(0.7f, Mathf.Min(1.6f, physics.MaxJumpHeight * 0.45f), (float)rng.NextDouble());
                    float bx = dir > 0 ? p.left + p.Width * 0.55f : p.right - p.Width * 0.55f;
                    AcquireBlock(new Vector2(bx, p.top + bh * 0.5f), new Vector2(0.7f, bh));
                    info.blocks++;
                }

                // Boşluk tabanına (SampleScene'deki gibi) çukur dikenleri.
                if (i > 0 && rng.NextDouble() < sp.pitSpikeProbability)
                {
                    PlannedPlatform prev = plats[i - 1];
                    bool rightward = p.left >= prev.right - 0.01f;
                    float gapL = rightward ? prev.right : p.right;
                    float gapR = rightward ? p.left : prev.left;
                    if (gapR - gapL > 1.2f)
                    {
                        float y = Mathf.Min(prev.top, p.top) - 2.6f;
                        AcquireSpike(new Vector2((gapL + gapR) * 0.5f, y), new Vector2(Mathf.Min(gapR - gapL - 0.4f, 2.4f), 0.5f));
                        info.pitSpikes++;
                    }
                }
            }

            for (int w = 0; w < walls.Count; w++)
            {
                AcquireWall(walls[w]);
            }

            // Hedef: son platformun gidiş yönündeki uç kısmında.
            PlannedPlatform last = plats[plats.Count - 1];
            float lastDir = DirectionOfPlatform(plats, plats.Count - 1, initialDir);
            float gx = lastDir > 0 ? last.right - 0.7f : last.left + 0.7f;
            PlaceGoal(new Vector2(gx, last.top + 0.85f), new Vector2(0.8f, 1.6f));

            // Uçurum (boşluğa düşme) bölgesi.
            float abyssY = minTop - 6.0f;
            PlaceAbyss(new Vector2((minX + maxX) * 0.5f, abyssY), new Vector2((maxX - minX) + 40f, 1.5f));

            EndBuild();

            PlannedPlatform first = plats[0];
            float spawnX = initialDir > 0 ? first.left + 0.9f : first.right - 0.9f;
            info.spawnPosition = transform.TransformPoint(new Vector3(spawnX, first.top + physics.characterSize.y * 0.5f + 0.05f, 0f));
            info.platformCount = plats.Count;
            info.switchbacks = switchbacks;
            lastLevel = info;
            return info;
        }

        /// <summary>Platform i'nin üzerindeyken karakterin hedefe doğru gittiği yön.</summary>
        private static float DirectionOfPlatform(List<PlannedPlatform> plats, int i, float initialDir)
        {
            if (i + 1 < plats.Count)
            {
                float c0 = (plats[i].left + plats[i].right) * 0.5f;
                float c1 = (plats[i + 1].left + plats[i + 1].right) * 0.5f;
                return c1 >= c0 ? 1f : -1f;
            }
            if (i > 0)
            {
                float c0 = (plats[i - 1].left + plats[i - 1].right) * 0.5f;
                float c1 = (plats[i].left + plats[i].right) * 0.5f;
                return c1 >= c0 ? 1f : -1f;
            }
            return initialDir;
        }

        private bool TryPlan(System.Random rng, CurriculumStageParams sp, PlatformerPhysicsConfig phys, float initialDir,
            out List<PlannedPlatform> plats, out List<Box> walls, out List<float> wallFaces, out int switchbacks)
        {
            plats = new List<PlannedPlatform>();
            walls = new List<Box>();
            wallFaces = new List<float>();
            switchbacks = 0;

            float hMax = phys.MaxJumpHeight;
            int count = sp.minPlatforms + rng.Next(sp.maxPlatforms - sp.minPlatforms + 1);
            float dir = initialDir;

            float w0 = Mathf.Max(3.0f, RandRange(rng, sp.minWidth, sp.maxWidth));
            plats.Add(dir > 0
                ? new PlannedPlatform { left = 0f, right = w0, top = 0f }
                : new PlannedPlatform { left = -w0, right = 0f, top = 0f });

            List<Box> solids = new List<Box> { Box.FromTop(plats[0].left, plats[0].right, 0f, platformThickness) };
            float lastDy = 0f;

            for (int i = 1; i < count; i++)
            {
                PlannedPlatform cur = plats[i - 1];
                bool placed = false;

                // ---- Geri dönüş (switchback) denemesi ----
                bool canSwitch = i >= 2 && i < count - 1 && lastDy >= 1.9f && !cur.spike && !cur.block && rng.NextDouble() < sp.switchbackProbability;
                if (canSwitch)
                {
                    PlannedPlatform prev = plats[i - 2];
                    for (int t = 0; t < 10 && !placed; t++)
                    {
                        float ndir = -dir;
                        float minTop = prev.top + hMax + 0.9f; // önceki platformdaki zıplama yayına çarpmasın
                        float maxTop = cur.top + hMax * Mathf.Min(0.78f, sp.maxDyFraction + 0.05f);
                        if (minTop > maxTop) break;
                        float top = RandRange(rng, minTop, maxTop);
                        float dy = top - cur.top;
                        float reach = Mathf.Max(0.5f, phys.EvaluateMaxHorizontalReachAtHeight(dy));
                        float gap = RandRange(rng, 0.3f, Mathf.Max(0.35f, Mathf.Min(reach * sp.maxGapFractionOfReach, reach - 0.3f)));
                        float width = RandRange(rng, sp.minWidth, sp.maxWidth);
                        float nearEdgeOfCur = ndir > 0 ? cur.right : cur.left;
                        float left = ndir > 0 ? nearEdgeOfCur + gap : nearEdgeOfCur - gap - width;
                        var cand = new PlannedPlatform { left = left, right = left + width, top = top };

                        Box candBox = Box.FromTop(cand.left, cand.right, cand.top, platformThickness);
                        Box candClear = new Box(new Vector2(cand.left - 0.3f, cand.top - platformThickness - 0.2f), new Vector2(cand.right + 0.3f, cand.top + 2.2f));
                        if (OverlapsAny(candClear, solids, cur, plats) ) continue;

                        if (mechanic == PlayerControlMechanic.AutoRunnerOrWallBounce_JumpOnly)
                        {
                            // Mevcut platformun uzak ucuna yön değiştirten yüksek duvar.
                            float wallGap = rng.NextDouble() < 0.5 ? 0f : RandRange(rng, 0.4f, 0.9f);
                            float farEdge = dir > 0 ? cur.right : cur.left;
                            float face = farEdge + dir * wallGap;
                            float wx0 = dir > 0 ? face : face - 0.6f;
                            Box wall = new Box(new Vector2(wx0, cur.top - 4.0f), new Vector2(wx0 + 0.6f, cur.top + hMax + 3.0f));
                            if (OverlapsAny(wall, solids, cur, plats, 0.05f)) continue;
                            walls.Add(wall);
                            wallFaces.Add(face);
                            solids.Add(wall);
                        }

                        plats.Add(cand);
                        solids.Add(candBox);
                        dir = ndir;
                        lastDy = dy;
                        switchbacks++;
                        placed = true;
                    }
                }

                // ---- Normal ileri geçiş ----
                for (int t = 0; t < 14 && !placed; t++)
                {
                    float dyFrac = RandRange(rng, sp.minDyFraction, sp.maxDyFraction);
                    float dy = dyFrac * hMax;
                    float reach = phys.EvaluateMaxHorizontalReachAtHeight(dy);
                    if (reach <= 0.5f) continue;
                    float maxGap = Mathf.Max(sp.minGap + 0.05f, reach * sp.maxGapFractionOfReach);
                    float gap = RandRange(rng, sp.minGap, maxGap);
                    float width = RandRange(rng, sp.minWidth, sp.maxWidth);

                    bool spike = i < count - 1 && rng.NextDouble() < sp.platformSpikeProbability;
                    bool block = !spike && i < count - 1 && rng.NextDouble() < sp.blockProbability;
                    if (spike) width = Mathf.Max(width, RandRange(rng, 5.6f, 7.0f));
                    if (block) width = Mathf.Max(width, 4.0f);

                    float farEdge = dir > 0 ? cur.right : cur.left;
                    float left = dir > 0 ? farEdge + gap : farEdge - gap - width;
                    var cand = new PlannedPlatform { left = left, right = left + width, top = cur.top + dy, spike = spike, block = block };

                    Box candBox = Box.FromTop(cand.left, cand.right, cand.top, platformThickness);
                    Box candClear = new Box(new Vector2(cand.left - 0.3f, cand.top - platformThickness - 0.2f), new Vector2(cand.right + 0.3f, cand.top + 2.2f));
                    if (OverlapsAny(candClear, solids, cur, plats)) continue;

                    plats.Add(cand);
                    solids.Add(candBox);
                    lastDy = dy;
                    placed = true;
                }

                if (!placed)
                {
                    // Yerleşim bulunamadı: seviyeyi burada bitir (en az 3 platform şartıyla).
                    if (plats.Count >= 3) break;
                    return false;
                }
            }

            // Son platformda diken/blok olmasın.
            var lastP = plats[plats.Count - 1];
            lastP.spike = false; lastP.block = false;
            plats[plats.Count - 1] = lastP;
            return plats.Count >= 3;
        }

        private bool OverlapsAny(Box candidate, List<Box> solids, PlannedPlatform ignore, List<PlannedPlatform> plats, float pad = 0f)
        {
            Box ignoreBox = Box.FromTop(ignore.left, ignore.right, ignore.top, platformThickness);
            foreach (var s in solids)
            {
                bool isIgnored = Mathf.Approximately(s.min.x, ignoreBox.min.x) && Mathf.Approximately(s.max.x, ignoreBox.max.x) && Mathf.Approximately(s.max.y, ignoreBox.max.y);
                if (isIgnored) continue;
                if (candidate.Overlaps(s, pad)) return true;
            }
            return false;
        }

        private static float RandRange(System.Random rng, float a, float b)
        {
            if (b < a) { float t = a; a = b; b = t; }
            return a + (float)rng.NextDouble() * (b - a);
        }

        // ------------------------------------------------------------------------------------------------------
        // Nesne havuzu
        // ------------------------------------------------------------------------------------------------------

        private void BeginBuild()
        {
            _platformsUsed = _spikesUsed = _wallsUsed = _blocksUsed = 0;
        }

        private void EndBuild()
        {
            for (int i = _platformsUsed; i < _platformPool.Count; i++) _platformPool[i].SetActive(false);
            for (int i = _spikesUsed; i < _spikePool.Count; i++) _spikePool[i].SetActive(false);
            for (int i = _wallsUsed; i < _wallPool.Count; i++) _wallPool[i].SetActive(false);
            for (int i = _blocksUsed; i < _blockPool.Count; i++) _blockPool[i].SetActive(false);
        }

        private GameObject AcquirePlatform(int index, float left, float right, float top)
        {
            GameObject go = Acquire(_platformPool, ref _platformsUsed, "Gen_Platform", new Color(0.36f, 0.42f, 0.5f));
            go.name = $"Gen_Platform_{index:D2}";
            SetBox(go, new Vector2((left + right) * 0.5f, top - platformThickness * 0.5f), new Vector2(right - left, platformThickness), false);
            PlatformNode node = go.GetComponent<PlatformNode>();
            if (node == null) node = go.AddComponent<PlatformNode>();
            node.platformId = go.name;
            node.sequenceIndex = index;
            node.isStartPlatform = index == 0;
            node.isGoalPlatform = false;
            return go;
        }

        private void AcquireSpike(Vector2 center, Vector2 size)
        {
            GameObject go = Acquire(_spikePool, ref _spikesUsed, "Gen_Spike", new Color(0.9f, 0.15f, 0.15f));
            SetBox(go, center, size, true);
            HazardZone hz = go.GetComponent<HazardZone>();
            if (hz == null) hz = go.AddComponent<HazardZone>();
            hz.zoneType = HazardType.SpikeTrap;
            hz.hazardId = go.name;
        }

        private void AcquireWall(Box b)
        {
            GameObject go = Acquire(_wallPool, ref _wallsUsed, "Gen_Wall", new Color(0.85f, 0.55f, 0.15f));
            SetBox(go, (b.min + b.max) * 0.5f, b.max - b.min, false);
            HazardZone hz = go.GetComponent<HazardZone>();
            if (hz == null) hz = go.AddComponent<HazardZone>();
            hz.zoneType = HazardType.CeilingObstacle;
            hz.hazardId = go.name;
            TrySetTag(go, wallTag);
        }

        private void AcquireBlock(Vector2 center, Vector2 size)
        {
            GameObject go = Acquire(_blockPool, ref _blocksUsed, "Gen_Block", new Color(0.55f, 0.45f, 0.35f));
            SetBox(go, center, size, false);
        }

        private void PlaceGoal(Vector2 center, Vector2 size)
        {
            if (_goal == null) _goal = CreatePiece("Gen_Goal", new Color(0.2f, 0.9f, 0.35f));
            _goal.SetActive(true);
            SetBox(_goal, center, size, true);
            HazardZone hz = _goal.GetComponent<HazardZone>();
            if (hz == null) hz = _goal.AddComponent<HazardZone>();
            hz.zoneType = HazardType.GoalFlag;
            hz.hazardId = "Goal";
        }

        private void PlaceAbyss(Vector2 center, Vector2 size)
        {
            if (_abyss == null) _abyss = CreatePiece("Gen_Abyss", new Color(0.3f, 0f, 0.3f, 0.3f), withVisual: false);
            _abyss.SetActive(true);
            SetBox(_abyss, center, size, true);
            HazardZone hz = _abyss.GetComponent<HazardZone>();
            if (hz == null) hz = _abyss.AddComponent<HazardZone>();
            hz.zoneType = HazardType.AbyssKillZone;
            hz.hazardId = "Abyss";
        }

        private GameObject Acquire(List<GameObject> pool, ref int used, string baseName, Color color)
        {
            GameObject go;
            if (used < pool.Count) go = pool[used];
            else
            {
                go = CreatePiece($"{baseName}_{pool.Count:D2}", color);
                pool.Add(go);
            }
            used++;
            go.SetActive(true);
            return go;
        }

        private GameObject CreatePiece(string name, Color color, bool withVisual = true)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.AddComponent<BoxCollider2D>();
            if (createVisuals && withVisual)
            {
                GameObject vis = new GameObject("Visual");
                vis.transform.SetParent(go.transform, false);
                SpriteRenderer sr = vis.AddComponent<SpriteRenderer>();
                sr.sprite = GetUnitSprite();
                sr.color = color;
            }
            return go;
        }

        private static void SetBox(GameObject go, Vector2 localCenter, Vector2 size, bool trigger)
        {
            go.transform.localPosition = new Vector3(localCenter.x, localCenter.y, 0f);
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            BoxCollider2D col = go.GetComponent<BoxCollider2D>();
            col.size = size;
            col.offset = Vector2.zero;
            col.isTrigger = trigger;
            Transform vis = go.transform.Find("Visual");
            if (vis != null) vis.localScale = new Vector3(size.x, size.y, 1f);
        }

        private static void TrySetTag(GameObject go, string tag)
        {
            if (string.IsNullOrEmpty(tag)) return;
            try { go.tag = tag; } catch (UnityException) { /* etiket tanımlı değil */ }
        }

        private static Sprite GetUnitSprite()
        {
            if (_unitSprite != null) return _unitSprite;
            Texture2D tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            Color[] c = new Color[16];
            for (int i = 0; i < c.Length; i++) c[i] = Color.white;
            tex.SetPixels(c);
            tex.Apply();
            _unitSprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
            return _unitSprite;
        }
    }
}
