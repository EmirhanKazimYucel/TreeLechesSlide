using UnityEngine;
using UnityEngine.SceneManagement;

namespace WasdDemo
{
    /// <summary>Diken / ölüm bölgesi: oyuncu değince GameOver → bölüm yeniden başlar (Respawn).</summary>
    public class WasdHazard : MonoBehaviour
    {
        private void OnTriggerEnter2D(Collider2D other)
        {
            if (other.CompareTag("Player")) GameOver();
        }

        private void GameOver()
        {
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex >= 0 ? SceneManager.GetActiveScene().name : "");
        }
    }
}
