using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VrWebView
{
    /// <summary>
    /// Minimal single-line editor fed by the virtual and physical keyboards. An InputField is avoided
    /// because it would open the system keyboard and lose focus when a virtual key is pressed.
    /// </summary>
    class AddressBar : MonoBehaviour, IPointerDownHandler
    {
        public Action Focused;
        public Action<string> Submitted;
        public Action Cancelled;
        /// <summary>Shows the URL without letting the user edit it.</summary>
        public bool ReadOnly;

        Text _label;
        Image _image;
        string _url = "";
        string _text = "";
        int _caret;
        bool _selectAll;
        int _visibleChars = 60;

        public bool HasFocus { get; private set; }

        public void Init(Image image, Text label, int visibleChars)
        {
            _image = image;
            _label = label;
            _visibleChars = Mathf.Max(10, visibleChars);
            Render();
        }

        public void ShowUrl(string url)
        {
            _url = url ?? "";
            if (!HasFocus) Render();
        }

        public void OnPointerDown(PointerEventData e)
        {
            if (ReadOnly) return;
            if (!HasFocus)
            {
                HasFocus = true;
                _text = _url == "about:blank" ? "" : _url;
                _caret = _text.Length;
                _selectAll = true;
            }
            else
            {
                _selectAll = false;
            }
            Render();
            Focused?.Invoke();
        }

        public void Blur()
        {
            HasFocus = false;
            _selectAll = false;
            Render();
        }

        public void Insert(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            text = text.Replace("\r", "").Replace("\n", "").Replace("\t", "");
            if (_selectAll) Clear();
            _text = _text.Insert(_caret, text);
            _caret += text.Length;
            Render();
        }

        public void Press(WebKey key)
        {
            switch (key)
            {
                case WebKey.Enter:
                    Submitted?.Invoke(_text);
                    return;
                case WebKey.Escape:
                case WebKey.Tab:
                    Cancelled?.Invoke();
                    return;
                case WebKey.Backspace:
                    if (_selectAll) Clear();
                    else if (_caret > 0) _text = _text.Remove(--_caret, 1);
                    break;
                case WebKey.Delete:
                    if (_selectAll) Clear();
                    else if (_caret < _text.Length) _text = _text.Remove(_caret, 1);
                    break;
                case WebKey.Left: _caret = _selectAll ? 0 : Mathf.Max(0, _caret - 1); break;
                case WebKey.Right: _caret = _selectAll ? _text.Length : Mathf.Min(_text.Length, _caret + 1); break;
                case WebKey.Up:
                case WebKey.Home: _caret = 0; break;
                case WebKey.Down:
                case WebKey.End: _caret = _text.Length; break;
            }
            _selectAll = false;
            Render();
        }

        /// <summary>Ctrl+A/C/X/V. There is no partial selection, so copy and cut act on the whole text.</summary>
        public void Shortcut(char character)
        {
            switch (char.ToLowerInvariant(character))
            {
                case 'a': _selectAll = true; break;
                case 'c': GUIUtility.systemCopyBuffer = _text; break;
                case 'x': GUIUtility.systemCopyBuffer = _text; Clear(); break;
                case 'v': Insert(GUIUtility.systemCopyBuffer); return;
            }
            Render();
        }

        void Clear()
        {
            _text = "";
            _caret = 0;
            _selectAll = false;
        }

        void Render()
        {
            if (_label == null) return;
            _image.color = HasFocus
                ? (_selectAll ? Color.Lerp(UiFactory.FieldColor, UiFactory.Accent, 0.55f) : Color.Lerp(UiFactory.FieldColor, Color.white, 0.1f))
                : UiFactory.FieldColor;

            var shown = HasFocus ? _text.Insert(_caret, "|") : _url;
            if (shown.Length > _visibleChars)
            {
                int start = HasFocus ? Mathf.Clamp(_caret - _visibleChars / 2, 0, shown.Length - _visibleChars) : 0;
                shown = shown.Substring(start, _visibleChars);
            }
            _label.text = shown;
        }
    }
}
