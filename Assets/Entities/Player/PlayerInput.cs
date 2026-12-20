using UnityEngine;
using System;

namespace TresLecheRunner.Player
{
    public class PlayerInput : MonoBehaviour
    {
        public event Action OnJumpAction;
        public event Action OnJumpReleaseAction;

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Space))
            {
                OnJumpAction?.Invoke();
            }

            if (Input.GetKeyUp(KeyCode.Space))
            {
                OnJumpReleaseAction?.Invoke();
            }
        }
    }
}
