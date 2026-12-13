using UnityEngine;
using UnityEngine.SceneManagement;
using TresLecheRunner.Core;

namespace TresLecheRunner.Environment
{
    [RequireComponent(typeof(Collider2D))]
    public class Obstacle : MonoBehaviour
    {
        private void OnTriggerEnter2D(Collider2D collision)
        {
            // Unity'de OnTriggerEnter2D bileşen kapalıyken (enabled = false) bile çağrıldığı için mutlaka kontrol et!
            if (!isActiveAndEnabled) return;

            if (collision != null && collision.CompareTag("Player"))
            {
                TriggerGameOver();
            }
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            if (!isActiveAndEnabled) return;

            if (collision != null && collision.gameObject.CompareTag("Player"))
            {
                TriggerGameOver();
            }
        }

        private void TriggerGameOver()
        {
            if (GameManager.Instance != null)
            {
                GameManager.Instance.GameOver();
            }
            else if (!string.IsNullOrEmpty(SceneManager.GetActiveScene().name))
            {
                SceneManager.LoadScene(SceneManager.GetActiveScene().name);
            }
        }
    }
}
