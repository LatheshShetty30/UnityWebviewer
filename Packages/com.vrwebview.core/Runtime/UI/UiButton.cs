using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VrWebView
{
    /// <summary>
    /// Button with hover/press feedback that tracks every pointer separately, so two controllers can
    /// hold different buttons at once. Not a Selectable: it never takes focus or reacts to Submit.
    /// </summary>
    class UiButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler,
        IPointerExitHandler, IPointerClickHandler
    {
        const float RepeatDelay = 0.45f;
        const float RepeatInterval = 0.06f;

        public Action Pressed;
        /// <summary>Fire when the pointer goes down (keys) instead of on click (toolbar).</summary>
        public bool FireOnDown;
        public bool Repeat;

        readonly HashSet<int> _hovering = new HashSet<int>();
        readonly HashSet<int> _pressing = new HashSet<int>();
        Image _image;
        bool _latched;
        bool _interactable = true;
        float _nextRepeat;

        public Text Label { get; private set; }

        public bool Latched
        {
            set { _latched = value; Paint(); }
        }

        public bool Interactable
        {
            set { if (_interactable == value) return; _interactable = value; Paint(); }
        }

        public void Init(Image image, Text label)
        {
            _image = image;
            Label = label;
            Paint();
        }

        public void OnPointerEnter(PointerEventData e) { _hovering.Add(e.pointerId); Paint(); }

        public void OnPointerExit(PointerEventData e) { _hovering.Remove(e.pointerId); Paint(); }

        public void OnPointerDown(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || !_interactable) return;
            _pressing.Add(e.pointerId);
            _nextRepeat = Time.unscaledTime + RepeatDelay;
            Paint();
            if (FireOnDown) Pressed?.Invoke();
        }

        public void OnPointerUp(PointerEventData e) { _pressing.Remove(e.pointerId); Paint(); }

        public void OnPointerClick(PointerEventData e)
        {
            if (!FireOnDown && _interactable && e.button == PointerEventData.InputButton.Left) Pressed?.Invoke();
        }

        void Update()
        {
            // Repeat only while a pressing pointer is still over the key.
            if (!Repeat || _pressing.Count == 0 || !_pressing.Overlaps(_hovering)) return;
            if (Time.unscaledTime < _nextRepeat) return;
            _nextRepeat = Time.unscaledTime + RepeatInterval;
            Pressed?.Invoke();
        }

        void OnDisable()
        {
            _hovering.Clear();
            _pressing.Clear();
            Paint();
        }

        void Paint()
        {
            if (_image == null) return;
            Color color = _latched ? UiFactory.Accent : UiFactory.KeyColor;
            if (_pressing.Count > 0) color = Color.Lerp(UiFactory.Accent, Color.white, 0.35f);
            else if (_interactable && _hovering.Count > 0) color = Color.Lerp(color, Color.white, 0.18f);
            _image.color = color;
            if (Label != null)
                Label.color = _interactable ? UiFactory.TextColor : new Color(1f, 1f, 1f, 0.3f);
        }
    }
}
