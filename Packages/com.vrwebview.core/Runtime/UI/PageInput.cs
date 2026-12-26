using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;
using XRController = UnityEngine.InputSystem.XR.XRController;
using CommonUsages = UnityEngine.InputSystem.CommonUsages;

namespace VrWebView
{
    /// <summary>
    /// Turns uGUI pointer events on the page image into surface pointer and scroll calls.
    /// The surface has a single pointer, so the first pointer to press owns it until it releases.
    /// </summary>
    class PageInput : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IDragHandler,
        IInitializePotentialDragHandler, IPointerMoveHandler, IPointerEnterHandler, IPointerExitHandler, IScrollHandler
    {
        const float MouseScrollPixels = 100f;
        const float StickScrollPixelsPerSecond = 1200f;
        const float StickDeadZone = 0.2f;

        struct Ray { public InteractorHandedness Hand; public Vector2 Point; }

        public Func<IWebSurface> Surface;
        public Action Pressed;

        readonly Dictionary<int, Ray> _rays = new Dictionary<int, Ray>(); // hovering XR pointers
        readonly HashSet<int> _hovering = new HashSet<int>();
        int? _owner;
        Vector2 _lastPoint;

        public bool IsPointerOver => _hovering.Count > 0;

        public void OnPointerEnter(PointerEventData e)
        {
            _hovering.Add(e.pointerId);
            Track(e, Map(e));
        }

        public void OnPointerExit(PointerEventData e)
        {
            _hovering.Remove(e.pointerId);
            _rays.Remove(e.pointerId);
        }

        public void OnPointerMove(PointerEventData e)
        {
            var point = Map(e);
            Track(e, point);
            if (_owner == null || _owner == e.pointerId) Move(point);
        }

        // Without this a small drag would be swallowed by the click threshold and scrolling would jump.
        public void OnInitializePotentialDrag(PointerEventData e) => e.useDragThreshold = false;

        public void OnPointerDown(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || _owner != null) return;
            _owner = e.pointerId;
            _lastPoint = Map(e);
            Pressed?.Invoke();
            var surface = Surface?.Invoke();
            surface?.PointerMove(_lastPoint);
            surface?.PointerDown(_lastPoint);
        }

        public void OnDrag(PointerEventData e)
        {
            if (_owner == e.pointerId) Move(Map(e));
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (_owner != e.pointerId) return;
            _lastPoint = Map(e);
            Release();
        }

        public void OnScroll(PointerEventData e)
        {
            // XR thumbsticks are read in Update; handling XRI's UI scroll too would scroll twice.
            if (e is TrackedDeviceEventData) return;
            var delta = new Vector2(Mathf.Clamp(e.scrollDelta.x, -1f, 1f), -Mathf.Clamp(e.scrollDelta.y, -1f, 1f));
            Surface?.Invoke()?.Scroll(Map(e), delta * MouseScrollPixels);
        }

        void Update()
        {
            var surface = Surface?.Invoke();
            if (surface == null || _rays.Count == 0) return;

            bool leftDone = false, rightDone = false;
            foreach (var ray in _rays.Values)
            {
                var stick = Vector2.zero;
                if (ray.Hand != InteractorHandedness.Right && !leftDone)
                {
                    var left = ReadStick(CommonUsages.LeftHand);
                    if (left.sqrMagnitude > stick.sqrMagnitude) stick = left;
                    leftDone = true;
                }
                if (ray.Hand != InteractorHandedness.Left && !rightDone)
                {
                    var right = ReadStick(CommonUsages.RightHand);
                    if (right.sqrMagnitude > stick.sqrMagnitude) stick = right;
                    rightDone = true;
                }
                if (stick.magnitude < StickDeadZone) continue;
                var delta = new Vector2(stick.x, -stick.y) * (StickScrollPixelsPerSecond * Time.unscaledDeltaTime);
                surface.Scroll(ray.Point, delta);
            }
        }

        void OnDisable()
        {
            Release();
            _rays.Clear();
            _hovering.Clear();
        }

        void Release()
        {
            if (_owner == null) return;
            _owner = null;
            Surface?.Invoke()?.PointerUp(_lastPoint);
        }

        void Move(Vector2 point)
        {
            if (point == _lastPoint) return;
            _lastPoint = point;
            Surface?.Invoke()?.PointerMove(point);
        }

        void Track(PointerEventData e, Vector2 point)
        {
            if (!(e is TrackedDeviceEventData tracked)) return;
            var interactor = tracked.interactor as XRBaseInteractor;
            var hand = interactor != null ? interactor.handedness : InteractorHandedness.None;
            _rays[e.pointerId] = new Ray { Hand = hand, Point = point };
        }

        Vector2 Map(PointerEventData e)
        {
            var rect = (RectTransform)transform;
            Vector2 local;
            var hit = e.pointerCurrentRaycast;
            if (e is TrackedDeviceEventData && hit.gameObject == gameObject)
                local = rect.InverseTransformPoint(hit.worldPosition);
            else
            {
                var camera = e.pointerCurrentRaycast.module != null ? e.enterEventCamera : e.pressEventCamera;
                if (camera == null) camera = GetComponentInParent<Canvas>().worldCamera;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, e.position, camera, out local))
                    return _lastPoint;
            }
            var r = rect.rect;
            return new Vector2(Mathf.Clamp01((local.x - r.xMin) / r.width), Mathf.Clamp01((r.yMax - local.y) / r.height));
        }

        static Vector2 ReadStick(UnityEngine.InputSystem.Utilities.InternedString hand)
        {
            // Hand-interaction devices are XRControllers too but have no stick, so search for one that does.
            Vector2Control stick = null;
            foreach (var device in InputSystem.devices)
            {
                if (!(device is XRController) || !System.Linq.Enumerable.Contains(device.usages, hand)) continue;
                stick = device.TryGetChildControl<Vector2Control>("thumbstick") ??
                        device.TryGetChildControl<Vector2Control>("primary2DAxis");
                if (stick != null) break;
            }
            return stick != null ? stick.ReadValue() : Vector2.zero;
        }
    }
}
