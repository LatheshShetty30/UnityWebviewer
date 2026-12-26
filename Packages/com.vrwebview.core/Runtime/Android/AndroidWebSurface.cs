#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace VrWebView
{
    sealed class AndroidWebSurface : IWebSurface, IWebCharacterKeys
    {
        const string Lib = "vrwebview";
        const float GpuFirstFrameTimeout = 8f;

        [DllImport(Lib)] static extern int vrw_supported();
        [DllImport(Lib)] static extern int vrw_create(int width, int height);
        [DllImport(Lib)] static extern void vrw_set_target(int slot, IntPtr texture);
        [DllImport(Lib)] static extern int vrw_status(int slot);
        [DllImport(Lib)] static extern int vrw_needs_update(int slot);
        [DllImport(Lib)] static extern IntPtr vrw_error(int slot);
        [DllImport(Lib)] static extern void vrw_close(int slot);
        [DllImport(Lib)] static extern int vrw_event_id(int slot, int destroy);
        [DllImport(Lib)] static extern IntPtr vrw_event_func();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Register() => WebSurfaceFactory.Register((w, h, url) => new AndroidWebSurface(w, h, url));

        readonly AndroidRenderPath _path;
        AndroidJavaObject _host;
        Texture2D _texture;
        bool _hasFrame;
        int _slot = -1;
        float _waiting;
        int _stateVersion = -1;
        int _frameSeq;
        IntPtr _copyFrame;
        string _javaError, _gpuError;
        bool _disposed;

        public Texture Texture => _hasFrame ? _texture : null;
        // Both capture paths deliver the top row first.
        public Rect UvRect => new Rect(0, 1, 1, -1);
        public Vector2Int Size { get; }
        public bool IsReady { get; private set; }
        public bool IsLoading { get; private set; }
        public string Url { get; private set; }
        public string Title { get; private set; } = "";
        public bool CanGoBack { get; private set; }
        public bool CanGoForward { get; private set; }
        public string Error => _gpuError ?? _javaError;
        public event Action StateChanged;

        public AndroidWebSurface(int width, int height, string url)
        {
            width = Mathf.Clamp(width, 64, SystemInfo.maxTextureSize);
            height = Mathf.Clamp(height, 64, SystemInfo.maxTextureSize);
            Size = new Vector2Int(width, height);
            Url = url;

            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            _path = ReadRenderPath(activity);
            if (_path != AndroidRenderPath.Software) TryStartGpu();

            // Density chosen so a page lays out roughly 1024 CSS pixels wide, readable in a headset.
            int dpi = Mathf.Clamp(Mathf.RoundToInt(width * 160f / 1024f), 120, 320);
            _host = new AndroidJavaObject("com.vrwebview.core.WebViewHost", activity, width, height, dpi, url, _slot);
            _copyFrame = AndroidJNI.GetMethodID(_host.GetRawClass(), "copyFrame", "(Ljava/nio/ByteBuffer;)I");

            if (_slot >= 0 && _host.Call<bool>("isSoftware")) AbandonGpu("could not create the GPU surface");
            if (_slot < 0 && _path == AndroidRenderPath.Gpu) _gpuError ??= "GPU rendering is not available";
        }

        static AndroidRenderPath ReadRenderPath(AndroidJavaObject activity)
        {
            using var intent = activity.Call<AndroidJavaObject>("getIntent");
            var value = intent?.Call<string>("getStringExtra", "vrwebview_render");
            return Enum.TryParse(value, true, out AndroidRenderPath path) ? path : AndroidWebOptions.RenderPath;
        }

        void TryStartGpu()
        {
            var api = SystemInfo.graphicsDeviceType;
            if (api != GraphicsDeviceType.Vulkan && api != GraphicsDeviceType.OpenGLES3) return;
            try
            {
                if (vrw_supported() == 0)
                {
                    Debug.Log("[VrWebView] GPU capture unsupported on this device; using software capture.");
                    return;
                }
                _slot = vrw_create(Size.x, Size.y);
                if (_slot < 0) return;

                _texture = NewTexture();
                _texture.Apply(false, true); // upload once and drop the CPU copy; the plugin writes to it
                vrw_set_target(_slot, _texture.GetNativeTexturePtr());
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                Debug.LogWarning("[VrWebView] Native plugin unavailable, using software capture: " + e.Message);
                _slot = -1;
            }
        }

        Texture2D NewTexture() => new Texture2D(Size.x, Size.y, TextureFormat.RGBA32, false, false)
        {
            name = "VrWebView",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };

        void AbandonGpu(string reason)
        {
            ReleaseGpu();
            if (_path == AndroidRenderPath.Gpu)
            {
                _gpuError = "GPU rendering failed: " + reason;
                StateChanged?.Invoke();
                return;
            }
            Debug.LogWarning("[VrWebView] Falling back to software capture: " + reason);
            _host.Call("useSoftware");
        }

        void ReleaseGpu()
        {
            if (_slot >= 0)
            {
                vrw_close(_slot);
                GL.IssuePluginEvent(vrw_event_func(), vrw_event_id(_slot, 1));
                _slot = -1;
            }
            DestroyTexture();
        }

        void DestroyTexture()
        {
            if (_texture != null) UnityEngine.Object.Destroy(_texture);
            _texture = null;
            _hasFrame = false;
        }

        public void Tick()
        {
            if (_disposed) return;
            if (_slot >= 0) TickGpu();
            else if (_path != AndroidRenderPath.Gpu) TickSoftware();
            SyncState();
        }

        void TickGpu()
        {
            int frames = vrw_status(_slot);
            if (frames < 0)
            {
                AbandonGpu(Marshal.PtrToStringAnsi(vrw_error(_slot)));
                return;
            }
            if (frames > 0)
            {
                _hasFrame = true;
            }
            else if (IsReady)
            {
                // Clamp so that a long hitch or a suspend does not count as the producer being silent.
                _waiting += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
                if (_waiting > GpuFirstFrameTimeout)
                {
                    AbandonGpu("no frame arrived from the virtual display");
                    return;
                }
            }
            if (vrw_needs_update(_slot) != 0)
                GL.IssuePluginEvent(vrw_event_func(), vrw_event_id(_slot, 0));
        }

        void TickSoftware()
        {
            if (_host.Call<int>("getFrameSeq") == _frameSeq) return;
            if (_texture == null) _texture = NewTexture();

            // Java copies straight into the texture's CPU buffer and keeps no reference to it.
            NativeArray<byte> pixels = _texture.GetRawTextureData<byte>();
            IntPtr buffer = AndroidJNI.NewDirectByteBuffer(pixels);
            try
            {
                var args = new jvalue[1];
                args[0].l = buffer;
                int seq = AndroidJNI.CallIntMethod(_host.GetRawObject(), _copyFrame, args);
                if (seq == 0) return;
                _frameSeq = seq;
            }
            finally
            {
                AndroidJNI.DeleteLocalRef(buffer);
            }
            _texture.Apply(false, false);
            _hasFrame = true;
        }

        void SyncState()
        {
            IsReady = _host.Call<bool>("isReady");
            int version = _host.Call<int>("getStateVersion");
            if (version == _stateVersion) return;
            _stateVersion = version;
            Url = _host.Call<string>("getUrl");
            Title = _host.Call<string>("getTitle");
            _javaError = _host.Call<string>("getError");
            IsLoading = _host.Call<bool>("isLoading");
            CanGoBack = _host.Call<bool>("canGoBack");
            CanGoForward = _host.Call<bool>("canGoForward");
            StateChanged?.Invoke();
        }

        void Call(string method, params object[] args)
        {
            if (!_disposed) _host.Call(method, args);
        }

        public void Navigate(string url) => Call("navigate", UrlUtil.Normalize(url));
        public void GoBack() => Call("goBack");
        public void GoForward() => Call("goForward");
        public void Reload() => Call("reload");
        public void Stop() => Call("stop");

        public void PointerMove(Vector2 point) => Pointer(0, point);
        public void PointerDown(Vector2 point) => Pointer(1, point);
        public void PointerUp(Vector2 point) => Pointer(2, point);
        void Pointer(int action, Vector2 p) => Call("pointer", action, Mathf.Clamp01(p.x), Mathf.Clamp01(p.y));

        public void Scroll(Vector2 point, Vector2 delta) =>
            Call("scroll", Mathf.Clamp01(point.x), Mathf.Clamp01(point.y), delta.x, delta.y);

        public void TypeText(string text)
        {
            if (!string.IsNullOrEmpty(text)) Call("typeText", text);
        }

        public void PressKey(WebKey key, WebModifiers modifiers = WebModifiers.None) =>
            Call("pressKey", KeyCode(key), (int)modifiers);

        public void PressCharacter(char character, WebModifiers modifiers) =>
            Call("pressCharacter", character, (int)modifiers);

        // android.view.KeyEvent key codes.
        static int KeyCode(WebKey key) => key switch
        {
            WebKey.Enter => 66,
            WebKey.Backspace => 67,
            WebKey.Delete => 112,
            WebKey.Tab => 61,
            WebKey.Escape => 111,
            WebKey.Left => 21,
            WebKey.Right => 22,
            WebKey.Up => 19,
            WebKey.Down => 20,
            WebKey.Home => 122,
            WebKey.End => 123,
            _ => 0
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _host.Call("destroy");
            _host.Dispose();
            _host = null;
            ReleaseGpu();
        }
    }
}
#endif
