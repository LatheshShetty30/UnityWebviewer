using UnityEngine;

namespace VrWebView
{
    /// <summary>
    /// Drop on an empty GameObject to get a complete XR rig (head, controllers, hands, UI input).
    /// Runs before other scripts so that Camera.main and the EventSystem exist for them.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public class VrBootstrap : MonoBehaviour
    {
        [Tooltip("Render tracked hands and allow pinch and poke input.")]
        public bool handTracking = true;

        public Color backgroundColor = new Color(0.04f, 0.045f, 0.06f, 1f);

        void Awake()
        {
            if (FindAnyObjectByType<VrRig>() == null)
                VrRig.Create(handTracking, backgroundColor);
        }
    }
}
