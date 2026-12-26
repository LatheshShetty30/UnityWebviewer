using System;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VrWebView
{
    /// <summary>Forwards the PC (or Bluetooth) keyboard to an <see cref="IKeyboardTarget"/>.</summary>
    class PhysicalKeyboardInput
    {
        const float RepeatDelay = 0.45f;
        const float RepeatInterval = 0.05f;

        static readonly (Key key, WebKey web)[] Special =
        {
            (Key.Enter, WebKey.Enter), (Key.NumpadEnter, WebKey.Enter), (Key.Backspace, WebKey.Backspace),
            (Key.Delete, WebKey.Delete), (Key.Tab, WebKey.Tab), (Key.Escape, WebKey.Escape),
            (Key.LeftArrow, WebKey.Left), (Key.RightArrow, WebKey.Right), (Key.UpArrow, WebKey.Up),
            (Key.DownArrow, WebKey.Down), (Key.Home, WebKey.Home), (Key.End, WebKey.End)
        };

        readonly IKeyboardTarget _target;
        readonly StringBuilder _typed = new StringBuilder();
        Keyboard _keyboard;
        WebKey _held;
        Key _heldSource;
        float _nextRepeat;

        public PhysicalKeyboardInput(IKeyboardTarget target) => _target = target;

        /// <summary>Call once per frame while this target should receive the keyboard.</summary>
        public void Tick()
        {
            if (Keyboard.current != _keyboard)
            {
                Detach();
                _keyboard = Keyboard.current;
                if (_keyboard != null) _keyboard.onTextInput += OnText;
            }
            if (_keyboard == null) return;

            var modifiers = WebModifiers.None;
            bool ctrl = _keyboard.ctrlKey.isPressed, alt = _keyboard.altKey.isPressed;
            if (ctrl) modifiers |= WebModifiers.Ctrl;
            if (alt) modifiers |= WebModifiers.Alt;
            if (_keyboard.shiftKey.isPressed) modifiers |= WebModifiers.Shift;
            if (_keyboard.leftMetaKey.isPressed || _keyboard.rightMetaKey.isPressed) modifiers |= WebModifiers.Meta;

            // AltGr reports Ctrl+Alt and produces ordinary text, so it is not treated as a shortcut.
            if (ctrl != alt || (modifiers & WebModifiers.Meta) != 0)
            {
                _typed.Clear();
                for (var key = Key.A; key <= Key.Z; key++)
                {
                    var control = _keyboard[key];
                    if (!control.wasPressedThisFrame) continue;
                    // displayName follows the active layout; fall back to the physical position.
                    var name = control.displayName;
                    char c = name != null && name.Length == 1 && name[0] < 128 ? name[0] : (char)('a' + (key - Key.A));
                    _target.Shortcut(char.ToLowerInvariant(c), modifiers);
                }
            }
            else if (_typed.Length > 0)
            {
                _target.TypeText(_typed.ToString());
                _typed.Clear();
            }

            foreach (var (key, web) in Special)
            {
                if (!_keyboard[key].wasPressedThisFrame) continue;
                _heldSource = key;
                _held = web;
                _nextRepeat = Time.unscaledTime + RepeatDelay;
                _target.PressKey(web, modifiers);
            }

            if (_heldSource != Key.None && !_keyboard[_heldSource].isPressed) _heldSource = Key.None;
            if (_heldSource != Key.None && Time.unscaledTime >= _nextRepeat)
            {
                _nextRepeat = Time.unscaledTime + RepeatInterval;
                _target.PressKey(_held, modifiers);
            }
        }

        public void Detach()
        {
            if (_keyboard != null) _keyboard.onTextInput -= OnText;
            _keyboard = null;
            _heldSource = Key.None;
            _typed.Clear();
        }

        void OnText(char c)
        {
            // Enter, Backspace, Tab etc. arrive here as control characters and are handled as keys.
            if (!char.IsControl(c)) _typed.Append(c);
        }
    }
}
