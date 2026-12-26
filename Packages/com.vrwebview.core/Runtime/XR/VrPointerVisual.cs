using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace VrWebView
{
    /// <summary>Visible beam and hit dot for a UI ray.</summary>
    public class VrPointerVisual : MonoBehaviour
    {
        const float IdleLength = 1.5f;
        const float ReticleSize = 0.014f;
        static readonly Color Idle = new Color(1f, 1f, 1f, 0.7f);
        static readonly Color Active = new Color(0.25f, 0.65f, 1f, 1f);

        public bool Pressed { get; set; }

        XRRayInteractor _ray;
        LineRenderer _line;
        SpriteRenderer _reticle;

        public void Initialize(XRRayInteractor ray, Material material)
        {
            _ray = ray;

            _line = gameObject.AddComponent<LineRenderer>();
            _line.sharedMaterial = material;
            _line.useWorldSpace = true;
            _line.positionCount = 2;
            _line.startWidth = 0.004f;
            _line.endWidth = 0.0015f;
            _line.sortingOrder = 30000;

            var reticle = new GameObject("Reticle");
            reticle.transform.SetParent(transform, false);
            _reticle = reticle.AddComponent<SpriteRenderer>();
            _reticle.sharedMaterial = material;
            _reticle.sprite = VrDot.Sprite;
            _reticle.sortingOrder = 30001;
        }

        void LateUpdate()
        {
            var origin = transform.position;
            var end = origin + transform.forward * IdleLength;
            var hasHit = _ray.TryGetCurrentUIRaycastResult(out var hit);
            if (hasHit) end = hit.worldPosition;

            var color = Pressed ? Active : Idle;
            _line.SetPosition(0, origin);
            _line.SetPosition(1, end);
            _line.startColor = new Color(color.r, color.g, color.b, 0.1f);
            _line.endColor = color;

            _reticle.enabled = hasHit;
            if (!hasHit) return;
            var normal = hit.gameObject != null ? -hit.gameObject.transform.forward : -transform.forward;
            var t = _reticle.transform;
            t.SetPositionAndRotation(end + normal * 0.002f, Quaternion.LookRotation(-normal, hit.gameObject != null ? hit.gameObject.transform.up : Vector3.up));
            t.localScale = Vector3.one * (Pressed ? ReticleSize * 0.7f : ReticleSize);
            _reticle.color = color;
        }

    }
}
