using UnityEngine;
using UnityEngine.SceneManagement;

namespace WasdDemo
{
    /// <summary>Bitiş bayrağı: oyuncu değince LevelComplete → bölüm yeniden yüklenir.</summary>
    public class WasdGoal : MonoBehaviour
    {
        private void OnTriggerEnter2D(Collider2D other)
        {
            if (other.CompareTag("Player")) LevelComplete();
        }

        private void LevelComplete()
        {
            Debug.Log("[WASD] Level complete!");
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }
    }
}
