using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace VrWebView
{
    /// <summary>
    /// Grab bar. With an XR pointer the target keeps its pose relative to the interactor and keeps facing
    /// the camera; with the mouse it is dragged in its own plane.
    /// </summary>
    class PanelHandle : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IDragHandler,
        IInitializePotentialDragHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public Transform Target;

        Image _image;
        int? _owner;
        Transform _interactor;
        Vector3 _offset;
        Vector3 _last;
        Plane _plane;

        void Awake() => _image = GetComponent<Image>();

        public void OnPointerEnter(PointerEventData e) => Paint(true);
        public void OnPointerExit(PointerEventData e) => Paint(_owner != null);
        public void OnInitializePotentialDrag(PointerEventData e) => e.useDragThreshold = false;

        public void OnPointerDown(PointerEventData e)
        {
            if (_owner != null || Target == null) return;
            _owner = e.pointerId;
            _interactor = (e as TrackedDeviceEventData)?.interactor is Component c ? c.transform : null;
            if (_interactor != null)
                _offset = _interactor.InverseTransformPoint(Target.position);
            else
            {
                _last = e.pointerCurrentRaycast.worldPosition;
                _plane = new Plane(Target.forward, _last);
            }
            Paint(true);
        }

        public void OnDrag(PointerEventData e)
        {
            if (_owner != e.pointerId || _interactor != null || e.pressEventCamera == null) return;
            var ray = e.pressEventCamera.ScreenPointToRay(e.position);
            if (!_plane.Raycast(ray, out float distance)) return;
            var hit = ray.GetPoint(distance);
            Target.position += hit - _last;
            _last = hit;
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (_owner != e.pointerId) return;
            _owner = null;
            _interactor = null;
            Paint(false);
        }

        void LateUpdate()
        {
            if (_interactor == null) return;
            Target.position = _interactor.TransformPoint(_offset);
            var camera = Camera.main;
            if (camera == null) return;
            var away = Target.position - camera.transform.position;
            if (away.sqrMagnitude > 0.01f) Target.rotation = Quaternion.LookRotation(away, Vector3.up);
        }

        void OnDisable()
        {
            _owner = null;
            _interactor = null;
        }

        void Paint(bool active)
        {
            if (_image != null) _image.color = active ? UiFactory.Accent : UiFactory.KeyColor;
        }
    }
}
