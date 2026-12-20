using UnityEngine;

namespace WasdDemo
{
    /// <summary>Kamerayı yatayda oyuncuyu izleyecek şekilde yumuşakça hareket ettirir.</summary>
    public class WasdCameraFollow : MonoBehaviour
    {
        public Transform target;
        public float smooth = 6f;
        public Vector2 offset = new Vector2(3f, 2f);

        private void LateUpdate()
        {
            if (target == null) return;
            Vector3 p = transform.position;
            Vector3 goal = new Vector3(target.position.x + offset.x, target.position.y + offset.y, p.z);
            transform.position = Vector3.Lerp(p, goal, 1f - Mathf.Exp(-smooth * Time.deltaTime));
        }
    }
}
