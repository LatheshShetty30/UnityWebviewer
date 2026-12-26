using System.Collections.Generic;
using UnityEngine;

namespace VrWebView
{
    /// <summary>
    /// World-space on-screen keyboard built from code. Keys fire on press, track each pointer separately
    /// (two controllers can type at once) and never take UI focus.
    /// </summary>
    public class VirtualKeyboard : MonoBehaviour
    {
        public const int PixelWidth = 1200;
        public const int PixelHeight = 412;
        const float Unit = 79f;      // width of one key unit
        const float RowHeight = 80f;
        const float Gap = 6f;
        const float DoubleTap = 0.4f;

        [Tooltip("Physical width of the keyboard in metres.")]
        [SerializeField] float physicalWidth = 0.96f;

        /// <summary>Where keys are sent.</summary>
        public IKeyboardTarget Target { get; set; }

        enum Kind { Char, Text, Special, Shift, Caps, Ctrl, Alt, Layer }

        class KeyDef
        {
            public Kind Kind;
            public string Label, Shifted;
            public WebKey Web;
            public float Width = 1f;
            public bool Repeat;
        }

        class Key
        {
            public KeyDef Def;
            public UiButton Button;
        }

        readonly List<Key> _keys = new List<Key>();
        GameObject _letters, _symbols;
        bool _shift, _caps, _ctrl, _alt, _symbolLayer;
        float _lastShiftTap = -1f;

        public float PhysicalHeight => physicalWidth * PixelHeight / PixelWidth;

        void Awake() => Build();

        static KeyDef C(string normal, string shifted = null) =>
            new KeyDef { Kind = Kind.Char, Label = normal, Shifted = shifted ?? normal.ToUpperInvariant() };
        static KeyDef T(string text, float width) => new KeyDef { Kind = Kind.Text, Label = text, Width = width };
        static KeyDef S(string label, WebKey key, float width = 1f, bool repeat = false) =>
            new KeyDef { Kind = Kind.Special, Label = label, Web = key, Width = width, Repeat = repeat };
        static KeyDef M(Kind kind, string label, float width = 1f) => new KeyDef { Kind = kind, Label = label, Width = width };
        static KeyDef Space(float width) =>
            new KeyDef { Kind = Kind.Char, Label = " ", Shifted = " ", Width = width, Repeat = true };

        static KeyDef[] BottomRow(string layerLabel) => new[]
        {
            M(Kind.Ctrl, "Ctrl", 1.25f), M(Kind.Alt, "Alt", 1.25f), M(Kind.Layer, layerLabel, 1.5f),
            T("https://", 1.75f), Space(4.75f), T(".com", 1.5f),
            S("←", WebKey.Left, 1f, true), S("↓", WebKey.Down, 1f, true), S("→", WebKey.Right, 1f, true)
        };

        void Build()
        {
            var canvas = UiFactory.CreateCanvas("Keyboard Canvas", transform,
                new Vector2(PixelWidth, PixelHeight), physicalWidth / PixelWidth);
            UiFactory.Image("Background", canvas.transform, 0, 0, PixelWidth, PixelHeight, UiFactory.Background);

            _letters = BuildLayer(canvas.transform, "Letters",
                new[]
                {
                    S("Esc", WebKey.Escape), C("`", "~"), C("1", "!"), C("2", "@"), C("3", "#"), C("4", "$"),
                    C("5", "%"), C("6", "^"), C("7", "&"), C("8", "*"), C("9", "("), C("0", ")"), C("-", "_"),
                    C("=", "+"), S("Bksp", WebKey.Backspace, 1f, true)
                },
                new[]
                {
                    S("Tab", WebKey.Tab), C("q"), C("w"), C("e"), C("r"), C("t"), C("y"), C("u"), C("i"),
                    C("o"), C("p"), C("[", "{"), C("]", "}"), C("\\", "|"), S("Del", WebKey.Delete, 1f, true)
                },
                new[]
                {
                    M(Kind.Caps, "Caps", 1.75f), C("a"), C("s"), C("d"), C("f"), C("g"), C("h"), C("j"), C("k"),
                    C("l"), C(";", ":"), C("'", "\""), S("Enter", WebKey.Enter, 2.25f)
                },
                new[]
                {
                    M(Kind.Shift, "Shift", 2.25f), C("z"), C("x"), C("c"), C("v"), C("b"), C("n"), C("m"),
                    C(",", "<"), C(".", ">"), C("/", "?"), S("↑", WebKey.Up, 1f, true), M(Kind.Shift, "Shift", 1.75f)
                },
                BottomRow("?123"));

            _symbols = BuildLayer(canvas.transform, "Symbols",
                new[]
                {
                    S("Esc", WebKey.Escape), Sym("1"), Sym("2"), Sym("3"), Sym("4"), Sym("5"), Sym("6"), Sym("7"),
                    Sym("8"), Sym("9"), Sym("0"), Sym("."), Sym(","), S("Bksp", WebKey.Backspace, 2f, true)
                },
                new[]
                {
                    S("Tab", WebKey.Tab, 1.5f), Sym("!"), Sym("@"), Sym("#"), Sym("$"), Sym("%"), Sym("^"),
                    Sym("&"), Sym("*"), Sym("("), Sym(")"), Sym("`"), Sym("~"), S("Del", WebKey.Delete, 1.5f, true)
                },
                new[]
                {
                    S("Home", WebKey.Home, 1.75f), Sym("-"), Sym("_"), Sym("="), Sym("+"), Sym("["), Sym("]"),
                    Sym("{"), Sym("}"), Sym("\\"), Sym("|"), S("Enter", WebKey.Enter, 3.25f)
                },
                new[]
                {
                    S("End", WebKey.End, 2.25f), Sym(";"), Sym(":"), Sym("'"), Sym("\""), Sym("<"), Sym(">"),
                    Sym("/"), Sym("?"), T("www.", 1.75f), S("↑", WebKey.Up, 1f, true), M(Kind.Shift, "Shift", 2f)
                },
                BottomRow("ABC"));

            Refresh();
        }

        // Symbol-layer keys ignore Shift and Caps.
        static KeyDef Sym(string symbol) => C(symbol, symbol);

        GameObject BuildLayer(Transform parent, string name, params KeyDef[][] rows)
        {
            var layer = UiFactory.Rect(name, parent, 0, 0, PixelWidth, PixelHeight);
            for (int r = 0; r < rows.Length; r++)
            {
                float total = 0f;
                foreach (var def in rows[r]) total += def.Width;
                float x = (PixelWidth - total * Unit) * 0.5f;
                foreach (var def in rows[r])
                {
                    float width = def.Width * Unit;
                    var button = UiFactory.Button(layer, def.Label, x + Gap * 0.5f, 6f + r * RowHeight + Gap * 0.5f,
                        width - Gap, RowHeight - Gap, def.Label.Length > 1 ? 26 : 34);
                    var key = new Key { Def = def, Button = button };
                    button.FireOnDown = true;
                    button.Repeat = def.Repeat;
                    button.Pressed = () => Press(key.Def);
                    _keys.Add(key);
                    x += width;
                }
            }
            return layer.gameObject;
        }

        void Press(KeyDef def)
        {
            switch (def.Kind)
            {
                case Kind.Shift:
                    // Tap: shift the next key. Double tap: caps lock. Tap again: off.
                    if (_caps) _caps = _shift = false;
                    else if (_shift && Time.unscaledTime - _lastShiftTap < DoubleTap) { _caps = true; _shift = false; }
                    else _shift = !_shift;
                    _lastShiftTap = Time.unscaledTime;
                    break;
                case Kind.Caps: _caps = !_caps; _shift = false; break;
                case Kind.Ctrl: _ctrl = !_ctrl; break;
                case Kind.Alt: _alt = !_alt; break;
                case Kind.Layer: _symbolLayer = !_symbolLayer; break;
                case Kind.Text:
                    Target?.TypeText(def.Label);
                    ReleaseStickyKeys();
                    break;
                case Kind.Special:
                    Target?.PressKey(def.Web, Modifiers);
                    ReleaseStickyKeys();
                    break;
                case Kind.Char:
                    var text = CharFor(def);
                    if ((_ctrl || _alt) && text != " ") Target?.Shortcut(def.Label[0], Modifiers);
                    else Target?.TypeText(text);
                    ReleaseStickyKeys();
                    break;
            }
            Refresh();
        }

        WebModifiers Modifiers =>
            (_ctrl ? WebModifiers.Ctrl : 0) | (_alt ? WebModifiers.Alt : 0) | (_shift ? WebModifiers.Shift : 0);

        void ReleaseStickyKeys() => _shift = _ctrl = _alt = false;

        string CharFor(KeyDef def)
        {
            // Caps Lock only affects letters; Shift affects every key.
            bool upper = char.IsLetter(def.Label[0]) ? _shift ^ _caps : _shift;
            return upper ? def.Shifted : def.Label;
        }

        void Refresh()
        {
            _letters.SetActive(!_symbolLayer);
            _symbols.SetActive(_symbolLayer);
            foreach (var key in _keys)
            {
                switch (key.Def.Kind)
                {
                    case Kind.Char: key.Button.Label.text = key.Def.Label == " " ? "Space" : CharFor(key.Def); break;
                    case Kind.Shift: key.Button.Latched = _shift || _caps; break;
                    case Kind.Caps: key.Button.Latched = _caps; break;
                    case Kind.Ctrl: key.Button.Latched = _ctrl; break;
                    case Kind.Alt: key.Button.Latched = _alt; break;
                }
            }
        }
    }
}
