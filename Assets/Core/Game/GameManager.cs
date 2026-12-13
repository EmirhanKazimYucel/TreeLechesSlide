using UnityEngine;
using UnityEngine.SceneManagement;
using PlaytesterAI.Core;

namespace TresLecheRunner.Core
{
    public class GameManager : MonoBehaviour
    {
        private static GameManager _instance;

        public static GameManager Instance
        {
            get
            {
                if (_instance == null)
                {
#if UNITY_2023_1_OR_NEWER
                    _instance = FindFirstObjectByType<GameManager>();
#else
                    _instance = FindObjectOfType<GameManager>();
#endif
                    if (_instance == null && Application.isPlaying)
                    {
                        GameObject gmObj = new GameObject("GameManager");
                        _instance = gmObj.AddComponent<GameManager>();
                    }
                }
                return _instance;
            }
            private set => _instance = value;
        }

        public bool IsGamePlaying { get; private set; }

        private void Awake()
        {
            if (_instance == null)
            {
                _instance = this;
            }
            else if (_instance != this)
            {
                Destroy(gameObject);
            }
        }

        private Vector3 _initialPlayerPos;
        private bool _capturedInitialPos;

        private void Start()
        {
            GameObject player = GameObject.FindGameObjectWithTag("Player");
            if (player != null)
            {
                _initialPlayerPos = player.transform.position;
                _capturedInitialPos = true;
            }
            StartGame();
        }

        public void StartGame()
        {
            IsGamePlaying = true;
        }

        private bool IsAutonomousPlaytesterRunning()
        {
#if UNITY_2023_1_OR_NEWER
            PlatformerController2D ctrl = FindFirstObjectByType<PlatformerController2D>();
#else
            PlatformerController2D ctrl = FindObjectOfType<PlatformerController2D>();
#endif
            return ctrl != null && ctrl.isAutonomousMode;
        }

        public void GameOver()
        {
            // Otonom AI Playtester çalışıyorken sahneyi LoadScene ile sıfırlama (Ajan kendi epizotunu sıfırlar!)
            if (IsAutonomousPlaytesterRunning())
                return;

            IsGamePlaying = false;
            Debug.Log("Game Over! Restarting Level...");
            ReloadOrResetCurrentScene();
        }

        public void LevelComplete()
        {
            // Otonom AI Playtester çalışıyorken sahneyi LoadScene ile sıfırlama (Ajan kendi epizotunu sıfırlar!)
            if (IsAutonomousPlaytesterRunning())
                return;

            IsGamePlaying = false;
            Debug.Log("Level Complete! Restarting Level...");
            ReloadOrResetCurrentScene();
        }

        private void ReloadOrResetCurrentScene()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!string.IsNullOrEmpty(activeScene.path))
            {
                SceneManager.LoadScene(activeScene.path);
            }
            else if (!string.IsNullOrEmpty(activeScene.name))
            {
                SceneManager.LoadScene(activeScene.name);
            }
            else
            {
                // Sahne henüz diske kaydedilmemişse (Untitled) Player'ı başlangıç konumuna sıfırla!
                GameObject player = GameObject.FindGameObjectWithTag("Player");
                if (player != null && _capturedInitialPos)
                {
                    player.transform.position = _initialPlayerPos;
                    Rigidbody2D rb = player.GetComponent<Rigidbody2D>();
                    if (rb != null)
                    {
                        rb.position = _initialPlayerPos;
                        rb.linearVelocity = Vector2.zero;
                    }
                }
                IsGamePlaying = true;
            }
        }
    }
}
