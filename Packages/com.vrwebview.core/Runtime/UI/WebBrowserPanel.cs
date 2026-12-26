using System;
using UnityEngine;
using UnityEngine.UI;

namespace VrWebView
{
    /// <summary>
    /// A floating browser window: toolbar, page, status line, grab bar and virtual keyboard, built from code.
    /// Needs a camera tagged MainCamera and an EventSystem with an XR or Input System UI input module.
    /// The panel's forward axis points away from the viewer.
    /// </summary>
    public class WebBrowserPanel : MonoBehaviour, IKeyboardTarget
    {
        const float ToolbarHeight = 80f;
        const float StatusHeight = 36f;
        const float HandleHeight = 48f;

        [SerializeField] string homeUrl = "https://duckduckgo.com";
        [Tooltip("The address cannot be edited in the player. Links inside the page still work, and Home returns to Home Url.")]
        [SerializeField] bool lockUrl;
        [SerializeField] int pixelWidth = 1280;
        [SerializeField] int pixelHeight = 800;
        [SerializeField] float physicalWidth = 1.6f;
        [SerializeField] bool showKeyboardOnStart = true;
        [Tooltip("If the panel is at the world origin, move it in front of the headset on start.")]
        [SerializeField] bool autoPlace = true;

        static WebBrowserPanel _active; // the panel that receives the physical keyboard

        IWebSurface _surface;
        string _pendingUrl;
        string _createError;
        bool _built;
        Canvas _canvas;
        RawImage _page;
        PageInput _pageInput;
        AddressBar _address;
        UiButton _back, _forward, _reload, _keyboardButton;
        Text _status, _message;
        VirtualKeyboard _keyboard;
        PhysicalKeyboardInput _physical;
        float _placeAt;
        bool _needsPlacing;

        public IWebSurface Surface => _surface;
        public VirtualKeyboard Keyboard => _keyboard;
        /// <summary>True while any pointer is over the page; use it to stop thumbstick locomotion.</summary>
        public bool IsPointerOverPage => _pageInput != null && _pageInput.IsPointerOver;

        public bool IsUrlLocked => lockUrl;
        /// <summary>Ignored when the URL is locked.</summary>
        public string HomeUrl { get => homeUrl; set { if (!lockUrl) homeUrl = value; } }

        public bool KeyboardVisible
        {
            get => _keyboard != null && _keyboard.gameObject.activeSelf;
            set
            {
                if (_keyboard == null) return;
                _keyboard.gameObject.SetActive(value);
                _keyboardButton.Latched = value;
            }
        }

        /// <summary>Loads a URL or searches for the text. Safe to call before Start.
        /// When the URL is locked only the home URL is accepted.</summary>
        public void Open(string url)
        {
            var normalized = UrlUtil.Normalize(url);
            if (lockUrl && normalized != UrlUtil.Normalize(homeUrl)) return;
            if (_surface != null) _surface.Navigate(normalized);
            else
            {
                _pendingUrl = normalized;
                if (_built) CreateSurface();
            }
        }

        void Start()
        {
            Build();
            _physical = new PhysicalKeyboardInput(this);
            CreateSurface();
            if (_active == null) _active = this;
            _needsPlacing = autoPlace && transform.position == Vector3.zero;
            _placeAt = Time.unscaledTime + 0.5f; // the head pose is not valid on the first frames
        }

        void Update()
        {
            if (_canvas.worldCamera == null)
                foreach (var canvas in GetComponentsInChildren<Canvas>(true)) canvas.worldCamera = Camera.main;

            if (_needsPlacing && Time.unscaledTime >= _placeAt && Camera.main != null)
            {
                PlaceInFrontOfCamera();
                // A head still at the tracking origin is not tracked yet (headset off): place again once it is.
                _needsPlacing = Camera.main.transform.localPosition == Vector3.zero;
                _placeAt = Time.unscaledTime + 0.5f;
            }

            if (IsPointerOverPage) _active = this;
            if (_active == this && Application.isFocused) _physical.Tick();
            else _physical.Detach();

            if (_surface == null) return;
            _surface.Tick();
            var texture = _surface.Texture;
            _page.texture = texture;
            _page.uvRect = texture != null ? _surface.UvRect : new Rect(0f, 0f, 1f, 1f);
            _page.color = texture != null ? Color.white : UiFactory.FieldColor;
            _message.enabled = texture == null || !string.IsNullOrEmpty(_surface.Error);
        }

        void OnDisable() => _physical?.Detach();

        void OnDestroy()
        {
            if (_active == this) _active = null;
            _physical?.Detach();
            if (_surface == null) return;
            _surface.StateChanged -= RefreshState;
            _surface.Dispose();
            _surface = null;
        }

        /// <summary>Puts the panel about 1.5 m ahead of the main camera, facing it.</summary>
        public void PlaceInFrontOfCamera()
        {
            _needsPlacing = false;
            var camera = Camera.main;
            if (camera == null) return;
            var forward = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up).normalized;
            if (forward == Vector3.zero) forward = Vector3.forward;
            transform.SetPositionAndRotation(camera.transform.position + forward * 1.5f, Quaternion.LookRotation(forward));
        }

        void CreateSurface()
        {
            try
            {
                _surface = WebSurfaceFactory.Create(pixelWidth, pixelHeight, _pendingUrl ?? homeUrl);
                _surface.StateChanged += RefreshState;
                _createError = null;
            }
            catch (Exception e)
            {
                Debug.LogException(e, this);
                _createError = e.Message;
            }
            _pendingUrl = null;
            RefreshState();
        }

        void Build()
        {
            float width = pixelWidth;
            float height = ToolbarHeight + pixelHeight + StatusHeight + HandleHeight;
            float scale = physicalWidth / width;
            _canvas = UiFactory.CreateCanvas("Browser Canvas", transform, new Vector2(width, height), scale);
            var root = _canvas.transform;
            UiFactory.Image("Background", root, 0, 0, width, height, UiFactory.Background);

            // Toolbar
            float x = 8f;
            UiButton Tool(string label, float w, Action action)
            {
                var button = UiFactory.Button(root, label, x, 8f, w, ToolbarHeight - 16f);
                button.Pressed = action;
                x += w + 8f;
                return button;
            }

            _back = Tool("←", 72f, () => _surface?.GoBack());
            _forward = Tool("→", 72f, () => _surface?.GoForward());
            _reload = Tool("Reload", 120f, ReloadOrStop);
            Tool("Home", 100f, () => { FocusPage(); Open(homeUrl); });

            const float rightWidth = 72f * 2 + 90f + 8f * 3;
            float addressWidth = width - x - rightWidth - 8f;
            var field = UiFactory.Image("Address", root, x, 8f, addressWidth, ToolbarHeight - 16f, UiFactory.FieldColor);
            _address = field.gameObject.AddComponent<AddressBar>();
            _address.ReadOnly = lockUrl;
            _address.Init(field, UiFactory.Label(field.transform, "", 28, TextAnchor.MiddleLeft, 14f),
                (int)((addressWidth - 28f) / 15.5f));
            _address.Focused = () => { _active = this; KeyboardVisible = true; };
            _address.Submitted = text =>
            {
                FocusPage();
                if (!string.IsNullOrWhiteSpace(text)) Open(text);
            };
            _address.Cancelled = FocusPage;
            x += addressWidth + 8f;

            _keyboardButton = Tool("Keys", 90f, () => KeyboardVisible = !KeyboardVisible);
            Tool("-", 72f, () => Resize(1f / 1.15f));
            Tool("+", 72f, () => Resize(1.15f));

            // Page
            _page = UiFactory.Rect("Page", root, 0, ToolbarHeight, width, pixelHeight).gameObject.AddComponent<RawImage>();
            _page.color = UiFactory.FieldColor;
            _message = UiFactory.Label(_page.transform, "", 32, TextAnchor.MiddleCenter, 40f);
            _message.horizontalOverflow = HorizontalWrapMode.Wrap;
            _pageInput = _page.gameObject.AddComponent<PageInput>();
            _pageInput.Surface = () => _surface;
            _pageInput.Pressed = FocusPage;

            // Status line and grab bar
            var status = UiFactory.Rect("Status", root, 12f, ToolbarHeight + pixelHeight, width - 24f, StatusHeight);
            status.gameObject.AddComponent<RectMask2D>();
            _status = UiFactory.Label(status, "", 22, TextAnchor.MiddleLeft);
            var grab = UiFactory.Image("Grab Bar", root, width * 0.3f, height - HandleHeight + 8f,
                width * 0.4f, HandleHeight - 20f, UiFactory.KeyColor);
            grab.gameObject.AddComponent<PanelHandle>().Target = transform;

            // Keyboard: below the window, pulled toward the viewer and tilted back.
            var keyboardObject = new GameObject("Virtual Keyboard");
            keyboardObject.transform.SetParent(transform, false);
            _keyboard = keyboardObject.AddComponent<VirtualKeyboard>();
            _keyboard.Target = this;
            var tilt = Quaternion.Euler(40f, 0f, 0f);
            var topEdge = new Vector3(0f, -height * scale * 0.5f - 0.03f, -0.08f);
            keyboardObject.transform.localRotation = tilt;
            keyboardObject.transform.localPosition = topEdge - tilt * Vector3.up * (_keyboard.PhysicalHeight * 0.5f);
            KeyboardVisible = showKeyboardOnStart;

            _built = true;
        }

        void Resize(float factor)
        {
            float scale = Mathf.Clamp(transform.localScale.x * factor, 0.4f, 2.5f);
            transform.localScale = Vector3.one * scale;
        }

        void ReloadOrStop()
        {
            if (_surface == null) CreateSurface();
            else if (_surface.IsLoading) _surface.Stop();
            else _surface.Reload();
        }

        void FocusPage()
        {
            _active = this;
            _address.Blur();
        }

        void RefreshState()
        {
            var error = _surface != null ? _surface.Error : _createError;
            bool loading = _surface != null && _surface.IsLoading;

            _back.Interactable = _surface != null && _surface.CanGoBack;
            _forward.Interactable = _surface != null && _surface.CanGoForward;
            _reload.Label.text = loading ? "Stop" : "Reload";
            _address.ShowUrl(_surface != null ? _surface.Url : "");

            _status.color = string.IsNullOrEmpty(error) ? UiFactory.TextColor : new Color(1f, 0.45f, 0.4f);
            _status.text = !string.IsNullOrEmpty(error) ? error : loading ? "Loading…" : _surface?.Title ?? "";
            _message.text = !string.IsNullOrEmpty(error) ? error : "Loading…";
            _message.enabled = !string.IsNullOrEmpty(error) || _surface == null || _surface.Texture == null;
        }

        public void TypeText(string text)
        {
            if (_address.HasFocus) _address.Insert(text);
            else _surface?.TypeText(text);
        }

        public void PressKey(WebKey key, WebModifiers modifiers)
        {
            if (_address.HasFocus) _address.Press(key);
            else _surface?.PressKey(key, modifiers);
        }

        public void Shortcut(char character, WebModifiers modifiers)
        {
            if (_address.HasFocus)
            {
                if ((modifiers & (WebModifiers.Ctrl | WebModifiers.Meta)) != 0) _address.Shortcut(character);
                return;
            }
            if (_surface == null) return;
            if (_surface is IWebCharacterKeys keys) keys.PressCharacter(character, modifiers);
            else if (char.ToLowerInvariant(character) == 'v' && (modifiers & WebModifiers.Ctrl) != 0)
            {
                var clipboard = GUIUtility.systemCopyBuffer;
                if (!string.IsNullOrEmpty(clipboard)) _surface.TypeText(clipboard);
            }
            else _status.text = "This web backend does not support that keyboard shortcut.";
        }
    }
}
