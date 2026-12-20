using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlaytesterAI.Core
{
    /// <summary>
    /// Bir ajanın üzerinde çalıştığı seviyenin (bölümün) çalışma zamanı bilgisi.
    ///
    /// Eğitimde her paralel arena kendi bağlamına sahiptir (restrictToChildren = true) ve yalnızca kendi alt
    /// nesnelerindeki platform/tehlike bileşenlerini görür. Mevcut bir oyun sahnesi tarandığında ise bağlam tüm sahneyi
    /// kapsar (restrictToChildren = false). Böylece ajan kodu "sahnede tek bölüm var" varsayımına bağlı kalmaz.
    /// </summary>
    public class PlaytesterLevelContext : MonoBehaviour
    {
        [Tooltip("True: yalnızca bu nesnenin alt nesnelerindeki PlatformNode/HazardZone bileşenleri kullanılır (paralel eğitim arenaları).\n" +
                 "False: tüm sahne taranır (mevcut bir oyun bölümü).")]
        public bool restrictToChildren = false;

        [Tooltip("Karakterin her epizot başında yerleştirileceği nokta.")]
        public Vector3 spawnPosition;
        public bool hasSpawnPosition = false;

        [Tooltip("Oyunun kendi kuralı: kamera görüş alanından çıkınca ölüm (TreeLechesSlide PlayerCollision gibi).")]
        public bool cameraBoundsKillPlayer = false;

        [Tooltip("Bu yüksekliğin altına düşen karakter ölmüş sayılır (Refresh() otomatik hesaplar).")]
        public float abyssY = -10f;

        [Header("Salt Okunur")]
        public PlatformNode[] orderedPlatforms = Array.Empty<PlatformNode>();
        public HazardZone[] hazards = Array.Empty<HazardZone>();
        public HazardZone goal;
        public Bounds levelBounds;

        private readonly Dictionary<PlatformNode, int> _indexOf = new Dictionary<PlatformNode, int>();

        public int PlatformCount => orderedPlatforms != null ? orderedPlatforms.Length : 0;

        /// <summary>Platform ve tehlike listelerini yeniden toplar, sıralar ve sınırları hesaplar.</summary>
        public void Refresh()
        {
            PlatformNode[] plats;
            HazardZone[] hz;
            if (restrictToChildren)
            {
                plats = GetComponentsInChildren<PlatformNode>(false);
                hz = GetComponentsInChildren<HazardZone>(false);
            }
            else
            {
                plats = PlaytesterSceneQuery.FindAll<PlatformNode>();
                hz = PlaytesterSceneQuery.FindAll<HazardZone>();
                plats = Array.FindAll(plats, p => p != null && p.isActiveAndEnabled && p.GetComponentInParent<PlaytesterLevelContext>() is var c && (c == null || !c.restrictToChildren || c == this));
                hz = Array.FindAll(hz, h => h != null && h.isActiveAndEnabled && h.GetComponentInParent<PlaytesterLevelContext>() is var c && (c == null || !c.restrictToChildren || c == this));
            }

            Array.Sort(plats, (a, b) => a.sequenceIndex.CompareTo(b.sequenceIndex));
            orderedPlatforms = plats;
            hazards = hz;

            _indexOf.Clear();
            for (int i = 0; i < plats.Length; i++)
                _indexOf[plats[i]] = i;

            goal = null;
            foreach (var h in hz)
            {
                if (h != null && h.zoneType == HazardType.GoalFlag)
                {
                    goal = h;
                    break;
                }
            }

            bool first = true;
            Bounds b = new Bounds(hasSpawnPosition ? spawnPosition : transform.position, Vector3.one);
            foreach (var p in plats)
            {
                if (p == null) continue;
                if (first) { b = p.WorldBounds; first = false; }
                else b.Encapsulate(p.WorldBounds);
            }
            foreach (var h in hz)
            {
                if (h == null || h.zoneType == HazardType.AbyssKillZone) continue;
                b.Encapsulate(h.WorldBounds);
            }
            if (hasSpawnPosition) b.Encapsulate(spawnPosition);
            levelBounds = b;

            float minTop = float.MaxValue;
            foreach (var p in plats)
                if (p != null) minTop = Mathf.Min(minTop, p.WorldBounds.min.y);
            if (minTop == float.MaxValue) minTop = b.min.y;
            abyssY = minTop - 4.0f;
        }

        public int IndexOf(PlatformNode p)
        {
            if (p == null) return -1;
            return _indexOf.TryGetValue(p, out int i) ? i : -1;
        }

        public PlatformNode GetPlatform(int index)
        {
            if (orderedPlatforms == null || index < 0 || index >= orderedPlatforms.Length) return null;
            return orderedPlatforms[index];
        }

        public Vector2 GoalPosition
        {
            get
            {
                if (goal != null) return goal.WorldBounds.center;
                if (PlatformCount > 0)
                {
                    var last = orderedPlatforms[PlatformCount - 1];
                    if (last != null) return last.TopCenter + Vector2.up * 0.6f;
                }
                return transform.position;
            }
        }

        public Vector3 SpawnPosition => hasSpawnPosition ? spawnPosition : transform.position;
    }

    /// <summary>Unity sürümünden bağımsız sahne sorgu yardımcıları (eski FindObjectsOfType API'si kullanılmaz).</summary>
    public static class PlaytesterSceneQuery
    {
        public static T[] FindAll<T>() where T : UnityEngine.Object
        {
#if UNITY_2023_1_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType<T>();
#endif
        }

        public static T FindOne<T>() where T : UnityEngine.Object
        {
#if UNITY_2023_1_OR_NEWER
            return UnityEngine.Object.FindAnyObjectByType<T>();
#else
            return UnityEngine.Object.FindObjectOfType<T>();
#endif
        }
    }
}
