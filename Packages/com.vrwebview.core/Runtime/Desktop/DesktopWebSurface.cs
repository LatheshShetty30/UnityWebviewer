#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace VrWebView.Desktop
{
    /// <summary>
    /// A page in a headless Edge/Chrome, mirrored into a texture through the DevTools screencast.
    /// Public members run on the Unity main thread; browser events arrive on the CDP receive thread
    /// and reach the public state only through <see cref="_mainThread"/>.
    /// </summary>
    sealed class DesktopWebSurface : IWebSurface, IWebCharacterKeys
    {
        const int StartupTimeoutMs = 20000;
        const int LaunchAttempts = 3;
        const long PopupWindowMs = 2000;
        const long DoubleClickMs = 500;
        const long TitlePollMs = 250;

        readonly int _width, _height;
        readonly string _profileRoot;
        readonly object _gate = new object();
        readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        readonly ConcurrentQueue<Action> _mainThread = new ConcurrentQueue<Action>();

        // Guarded by _gate.
        BrowserProcess _browser;
        BrowserProfile _profile;
        CdpClient _cdp;
        bool _tornDown;

        // Written during startup, before the events that read them are enabled.
        string _session, _targetId, _mainFrameId;

        // Receive thread only.
        readonly HashSet<string> _popups = new HashSet<string>();
        readonly Stopwatch _sinceWindowOpen = new Stopwatch();

        byte[] _latestFrame;
        Texture2D _texture;

        // Main thread only.
        string _pendingUrl;
        bool _hideInitialBlank;
        bool _disposed, _stateDirty;
        bool _pointerDown;
        int _clickCount;
        Vector2 _lastClickPoint;
        readonly Stopwatch _sinceClick = new Stopwatch();
        readonly Stopwatch _sincePoll = Stopwatch.StartNew();

        public Texture Texture => _texture;
        public Rect UvRect => new Rect(0, 0, 1, 1);
        public Vector2Int Size => new Vector2Int(_width, _height);
        public bool IsReady { get; private set; }
        public bool IsLoading { get; private set; }
        public string Url { get; private set; }
        public string Title { get; private set; } = "";
        public bool CanGoBack { get; private set; }
        public bool CanGoForward { get; private set; }
        public string Error { get; private set; }
        public event Action StateChanged;

        /// <summary>Raised (on any thread) once the browser is gone.</summary>
        internal event Action<DesktopWebSurface> TornDown;

        public DesktopWebSurface(int width, int height, string url)
        {
            _width = Mathf.Clamp(width, 64, 4096);
            _height = Mathf.Clamp(height, 64, 4096);
            _profileRoot = Path.Combine(Application.persistentDataPath, "VrWebView");
            _pendingUrl = UrlUtil.Normalize(url);
            _hideInitialBlank = _pendingUrl != "about:blank";
            Url = _pendingUrl;
            IsLoading = true;
        }

        public void Start()
        {
            var exe = BrowserProcess.Find(out var error);
            if (exe == null)
            {
                Post(() => Fail(error));
                return;
            }
            Task.Run(() => StartAsync(exe));
        }

        // ---- Startup (background) ----

        async Task StartAsync(string exe)
        {
            try
            {
                var endpoint = await LaunchAsync(exe).ConfigureAwait(false);
                var cdp = new CdpClient();
                lock (_gate)
                {
                    if (_tornDown) { cdp.Dispose(); return; }
                    _cdp = cdp;
                }
                await cdp.ConnectAsync(endpoint, _cancel.Token).ConfigureAwait(false);
                await SetUpPageAsync(cdp).ConfigureAwait(false);
                Post(() =>
                {
                    IsReady = true;
                    IsLoading = false;
                    var url = _pendingUrl;
                    _pendingUrl = null;
                    if (url != null && url != "about:blank") Navigate(url);
                    else RefreshHistory();
                    _stateDirty = true;
                });
            }
            catch (Exception e)
            {
                if (_cancel.IsCancellationRequested) return;
                Post(() => Fail("Could not start the browser: " + e.Message));
                Teardown();
            }
        }

        async Task<Uri> LaunchAsync(string exe)
        {
            var firstSlot = 0;
            for (var attempt = 1; ; attempt++)
            {
                var profile = BrowserProfile.Acquire(_profileRoot, firstSlot);
                BrowserProcess browser = null;
                var keep = false;
                try
                {
                    // A port file that cannot be deleted means another browser still owns this profile.
                    var portFile = Path.Combine(profile.Directory, "DevToolsActivePort");
                    File.Delete(portFile);

                    lock (_gate)
                    {
                        _cancel.Token.ThrowIfCancellationRequested();
                        browser = BrowserProcess.Start(exe, Arguments(profile.Directory));
                        _browser = browser;
                        _profile = profile;
                    }

                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < StartupTimeoutMs)
                    {
                        var endpoint = ReadEndpoint(portFile);
                        if (endpoint != null)
                        {
                            keep = true;
                            return endpoint;
                        }
                        // A locked profile makes the new process hand over to the old one and exit.
                        if (browser.HasExited) throw new IOException("the browser exited during startup (" + exe + ")");
                        await Task.Delay(50, _cancel.Token).ConfigureAwait(false);
                    }
                    throw new IOException("timed out waiting for the browser's debugging port (" + exe + ")");
                }
                catch (Exception e) when (attempt < LaunchAttempts && (e is IOException || e is UnauthorizedAccessException))
                {
                    firstSlot = profile.Slot + 1;
                }
                finally
                {
                    if (!keep)
                        lock (_gate)
                        {
                            browser?.Dispose();
                            profile.Dispose();
                            if (_browser == browser) _browser = null;
                            if (_profile == profile) _profile = null;
                        }
                }
            }
        }

        string Arguments(string profileDirectory) =>
            "--headless=new --remote-debugging-port=0 " +
            "--user-data-dir=\"" + profileDirectory + "\" " +
            "--window-size=" + _width + "," + _height + " " +
            "--no-first-run --no-default-browser-check --do-not-de-elevate " +
            "--disable-background-timer-throttling --disable-renderer-backgrounding " +
            "--disable-backgrounding-occluded-windows --disable-background-mode " +
            // Machine-installed extensions would otherwise load here and open their own welcome tabs.
            "--disable-extensions --disable-sync " +
            "about:blank";

        static Uri ReadEndpoint(string portFile)
        {
            try
            {
                if (!File.Exists(portFile)) return null;
                var lines = File.ReadAllLines(portFile);
                if (lines.Length < 2 || !int.TryParse(lines[0], out var port) || !lines[1].StartsWith("/devtools/"))
                    return null;
                return new Uri("ws://127.0.0.1:" + port + lines[1]);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        async Task SetUpPageAsync(CdpClient cdp)
        {
            var targets = await cdp.CallAsync("Target.getTargets").ConfigureAwait(false);
            foreach (var target in (JArray)targets["targetInfos"])
                if ((string)target["type"] == "page")
                {
                    _targetId = (string)target["targetId"];
                    break;
                }
            if (_targetId == null)
                _targetId = (string)(await cdp.CallAsync("Target.createTarget", new JObject { ["url"] = "about:blank" })
                    .ConfigureAwait(false))["targetId"];

            _session = (string)(await cdp.CallAsync("Target.attachToTarget",
                new JObject { ["targetId"] = _targetId, ["flatten"] = true }).ConfigureAwait(false))["sessionId"];
            var tree = await cdp.CallAsync("Page.getFrameTree", null, _session).ConfigureAwait(false);
            _mainFrameId = (string)tree["frameTree"]["frame"]["id"];

            cdp.Event += OnEvent;
            cdp.Closed += () => Post(() => Fail("The browser closed unexpectedly."));

            await cdp.CallAsync("Page.enable", null, _session).ConfigureAwait(false);
            await cdp.CallAsync("Inspector.enable", null, _session).ConfigureAwait(false);
            await cdp.CallAsync("Target.setDiscoverTargets", new JObject { ["discover"] = true }).ConfigureAwait(false);
            cdp.Send("Browser.setDownloadBehavior", new JObject { ["behavior"] = "deny" });

            // Sites treat "HeadlessChrome" as a bot; a person is using this browser.
            var version = await cdp.CallAsync("Browser.getVersion").ConfigureAwait(false);
            var userAgent = (string)version["userAgent"];
            if (userAgent != null && userAgent.Contains("HeadlessChrome"))
                await cdp.CallAsync("Network.setUserAgentOverride",
                    new JObject { ["userAgent"] = userAgent.Replace("HeadlessChrome", "Chrome") }, _session)
                    .ConfigureAwait(false);

            await cdp.CallAsync("Emulation.setDeviceMetricsOverride", new JObject
            {
                ["width"] = _width, ["height"] = _height, ["deviceScaleFactor"] = 1, ["mobile"] = false,
            }, _session).ConfigureAwait(false);
            cdp.Send("Emulation.setFocusEmulationEnabled", new JObject { ["enabled"] = true }, _session);
            await cdp.CallAsync("Page.startScreencast", new JObject
            {
                ["format"] = "jpeg", ["quality"] = 85,
                ["maxWidth"] = _width, ["maxHeight"] = _height, ["everyNthFrame"] = 1,
            }, _session).ConfigureAwait(false);
        }

        // ---- Browser events (receive thread) ----

        void OnEvent(string method, JObject data, string session)
        {
            if (session == _session) OnPageEvent(method, data);
            else if (session == null) OnBrowserEvent(method, data);
        }

        void OnPageEvent(string method, JObject data)
        {
            switch (method)
            {
                case "Page.screencastFrame":
                    Interlocked.Exchange(ref _latestFrame, Convert.FromBase64String((string)data["data"]));
                    _cdp.Send("Page.screencastFrameAck", new JObject { ["sessionId"] = data["sessionId"] }, _session);
                    break;
                case "Page.frameStartedLoading":
                    if ((string)data["frameId"] == _mainFrameId) Post(() => SetLoading(true));
                    break;
                case "Page.frameStoppedLoading":
                    if ((string)data["frameId"] == _mainFrameId)
                    {
                        Post(() => SetLoading(false));
                        RefreshHistory();
                    }
                    break;
                case "Page.frameNavigated":
                    var frame = data["frame"];
                    if (frame["parentId"] != null) break;
                    _mainFrameId = (string)frame["id"];
                    if (!IsAllowed((string)frame["url"])) SendNavigate("about:blank");
                    RefreshHistory();
                    break;
                case "Page.navigatedWithinDocument":
                    if ((string)data["frameId"] == _mainFrameId) RefreshHistory();
                    break;
                case "Page.javascriptDialogOpening":
                    // Alerts are acknowledged and leaving a page is allowed; confirm/prompt are cancelled.
                    var type = (string)data["type"];
                    _cdp.Send("Page.handleJavaScriptDialog",
                        new JObject { ["accept"] = type == "alert" || type == "beforeunload" }, _session);
                    break;
                case "Page.windowOpen":
                    var url = (string)data["url"];
                    if (!IsWeb(url)) break;
                    _sinceWindowOpen.Restart();
                    SendNavigate(url);
                    foreach (var popup in _popups) ClosePopup(popup);
                    _popups.Clear();
                    break;
                case "Inspector.targetCrashed":
                    Post(() => Fail("The web page crashed. Reload to try again."));
                    break;
                case "Inspector.targetReloadedAfterCrash":
                    Post(() => { Error = null; _stateDirty = true; });
                    break;
            }
        }

        void OnBrowserEvent(string method, JObject data)
        {
            if (method == "Target.targetDestroyed")
            {
                var id = (string)data["targetId"];
                _popups.Remove(id);
                if (id == _targetId) Post(() => Fail("The browser page was closed."));
                return;
            }
            if (method != "Target.targetCreated" && method != "Target.targetInfoChanged") return;

            var info = data["targetInfo"];
            if ((string)info["type"] != "page") return;
            var targetId = (string)info["targetId"];
            if (targetId == _targetId) return;

            // Tabs the browser opened by itself (welcome pages and the like) are closed, never followed.
            if ((string)info["openerId"] != _targetId && !_popups.Contains(targetId))
            {
                if (method == "Target.targetCreated") ClosePopup(targetId);
                return;
            }

            // A popup or new tab opened by our page: show it in our page instead.
            var url = (string)info["url"];
            if (_sinceWindowOpen.IsRunning && _sinceWindowOpen.ElapsedMilliseconds < PopupWindowMs)
            {
                if (method == "Target.targetCreated") ClosePopup(targetId);
            }
            else if (IsWeb(url))
            {
                // e.g. window.open() followed by an assignment to its location.
                if (_popups.Remove(targetId))
                {
                    SendNavigate(url);
                    ClosePopup(targetId);
                }
                else if (method == "Target.targetCreated")
                {
                    SendNavigate(url);
                    ClosePopup(targetId);
                }
            }
            else if (method == "Target.targetCreated") _popups.Add(targetId);
        }

        void ClosePopup(string targetId)
        {
            _cdp.Send("Target.closeTarget", new JObject { ["targetId"] = targetId });
            _cdp.Send("Target.activateTarget", new JObject { ["targetId"] = _targetId });
        }

        void RefreshHistory()
        {
            _cdp?.Send("Page.getNavigationHistory", null, _session, message =>
            {
                var result = message?["result"];
                if (result == null) return;
                var index = (int)result["currentIndex"];
                var entries = (JArray)result["entries"];
                if (index < 0 || index >= entries.Count) return;
                var url = (string)entries[index]["url"];
                var title = (string)entries[index]["title"];
                var firstBlank = (string)entries[0]["url"] == "about:blank";
                var count = entries.Count;
                Post(() =>
                {
                    var first = _hideInitialBlank && firstBlank ? 1 : 0;
                    // The startup blank page is not worth reporting while the first URL loads.
                    if (index < first) return;
                    Set(url, title ?? "", index > first, index < count - 1);
                });
            });
        }

        // ---- Main thread ----

        void Post(Action action) => _mainThread.Enqueue(action);

        void Set(string url, string title, bool back, bool forward)
        {
            if (Url == url && Title == title && CanGoBack == back && CanGoForward == forward) return;
            Url = url;
            Title = title;
            CanGoBack = back;
            CanGoForward = forward;
            _stateDirty = true;
        }

        void SetLoading(bool loading)
        {
            if (IsLoading == loading) return;
            IsLoading = loading;
            _stateDirty = true;
        }

        void Fail(string message)
        {
            Error = message;
            IsLoading = false;
            _stateDirty = true;
            Debug.LogError("[VrWebView] " + message);
        }

        public void Tick()
        {
            if (_disposed) return;
            while (_mainThread.TryDequeue(out var action)) action();

            var frame = Interlocked.Exchange(ref _latestFrame, null);
            if (frame != null)
            {
                if (_texture == null)
                {
                    _texture = new Texture2D(2, 2, TextureFormat.RGB24, false) { wrapMode = TextureWrapMode.Clamp };
                    _stateDirty = true;
                }
                _texture.LoadImage(frame);
            }

            // The browser sends no event when a script changes the title, so ask.
            if (CanSend && _sincePoll.ElapsedMilliseconds >= TitlePollMs)
            {
                _sincePoll.Restart();
                RefreshHistory();
            }

            if (!_stateDirty) return;
            _stateDirty = false;
            StateChanged?.Invoke();
        }

        bool CanSend => IsReady && !_disposed && _cdp != null;

        void SendPage(string method, JObject parameters = null) => _cdp.Send(method, parameters, _session);

        void SendNavigate(string url) => _cdp.Send("Page.navigate", new JObject { ["url"] = url }, _session);

        static bool IsWeb(string url) =>
            url != null && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        static bool IsAllowed(string url) =>
            IsWeb(url) || url == "about:blank" ||
            (url != null && url.StartsWith("chrome-error://", StringComparison.Ordinal));

        public void Navigate(string url)
        {
            // Normalize only ever yields http, https or about:blank.
            url = UrlUtil.Normalize(url);
            if (CanSend) SendNavigate(url);
            else if (!IsReady) _pendingUrl = url;
        }

        public void GoBack() => Travel(-1);
        public void GoForward() => Travel(1);

        void Travel(int step)
        {
            if (!CanSend || (step < 0 ? !CanGoBack : !CanGoForward)) return;
            var cdp = _cdp;
            cdp.Send("Page.getNavigationHistory", null, _session, message =>
            {
                var result = message?["result"];
                if (result == null) return;
                var index = (int)result["currentIndex"] + step;
                var entries = (JArray)result["entries"];
                if (index >= 0 && index < entries.Count)
                    cdp.Send("Page.navigateToHistoryEntry", new JObject { ["entryId"] = entries[index]["id"] }, _session);
            });
        }

        public void Reload()
        {
            if (CanSend) SendPage("Page.reload");
        }

        public void Stop()
        {
            if (!CanSend) return;
            SendPage("Page.stopLoading");
            SetLoading(false);
            RefreshHistory();
        }

        public void PointerMove(Vector2 point)
        {
            if (CanSend) Mouse("mouseMoved", point, _pointerDown ? "left" : "none", _pointerDown ? 1 : 0, 0);
        }

        public void PointerDown(Vector2 point)
        {
            if (!CanSend || _pointerDown) return;
            var near = Vector2.Distance(ToPixels(point), _lastClickPoint) < 12;
            _clickCount = near && _sinceClick.IsRunning && _sinceClick.ElapsedMilliseconds < DoubleClickMs
                ? _clickCount + 1 : 1;
            _lastClickPoint = ToPixels(point);
            _sinceClick.Restart();
            _pointerDown = true;
            Mouse("mouseMoved", point, "none", 0, 0);
            Mouse("mousePressed", point, "left", 1, _clickCount);
        }

        public void PointerUp(Vector2 point)
        {
            if (!CanSend || !_pointerDown) return;
            _pointerDown = false;
            Mouse("mouseReleased", point, "left", 0, _clickCount);
        }

        public void Scroll(Vector2 point, Vector2 delta)
        {
            if (!CanSend) return;
            var pixels = ToPixels(point);
            SendPage("Input.dispatchMouseEvent", new JObject
            {
                ["type"] = "mouseWheel", ["x"] = pixels.x, ["y"] = pixels.y,
                ["deltaX"] = delta.x, ["deltaY"] = delta.y, ["buttons"] = _pointerDown ? 1 : 0,
            });
        }

        Vector2 ToPixels(Vector2 point) =>
            new Vector2(Mathf.Clamp(point.x * _width, 0, _width - 1), Mathf.Clamp(point.y * _height, 0, _height - 1));

        void Mouse(string type, Vector2 point, string button, int buttons, int clickCount)
        {
            var pixels = ToPixels(point);
            SendPage("Input.dispatchMouseEvent", new JObject
            {
                ["type"] = type, ["x"] = pixels.x, ["y"] = pixels.y,
                ["button"] = button, ["buttons"] = buttons, ["clickCount"] = clickCount,
            });
        }

        public void TypeText(string text)
        {
            if (CanSend && !string.IsNullOrEmpty(text))
                SendPage("Input.insertText", new JObject { ["text"] = text });
        }

        public void PressKey(WebKey key, WebModifiers modifiers = WebModifiers.None)
        {
            if (!CanSend) return;
            string name, text = null;
            int code;
            switch (key)
            {
                case WebKey.Enter: name = "Enter"; code = 13; text = "\r"; break;
                case WebKey.Backspace: name = "Backspace"; code = 8; break;
                case WebKey.Delete: name = "Delete"; code = 46; break;
                case WebKey.Tab: name = "Tab"; code = 9; break;
                case WebKey.Escape: name = "Escape"; code = 27; break;
                case WebKey.Left: name = "ArrowLeft"; code = 37; break;
                case WebKey.Up: name = "ArrowUp"; code = 38; break;
                case WebKey.Right: name = "ArrowRight"; code = 39; break;
                case WebKey.Down: name = "ArrowDown"; code = 40; break;
                case WebKey.Home: name = "Home"; code = 36; break;
                case WebKey.End: name = "End"; code = 35; break;
                default: return;
            }
            if ((modifiers & (WebModifiers.Ctrl | WebModifiers.Alt | WebModifiers.Meta)) != 0) text = null;

            var down = Key(text != null ? "keyDown" : "rawKeyDown", name, code, modifiers, name);
            if (text != null)
            {
                down["text"] = text;
                down["unmodifiedText"] = text;
            }
            SendPage("Input.dispatchKeyEvent", down);
            SendPage("Input.dispatchKeyEvent", Key("keyUp", name, code, modifiers, name));
        }

        public void PressCharacter(char character, WebModifiers modifiers)
        {
            if (!CanSend || char.IsControl(character)) return;
            var upper = char.ToUpperInvariant(character);
            var ctrl = (modifiers & WebModifiers.Ctrl) != 0 &&
                       (modifiers & (WebModifiers.Alt | WebModifiers.Meta)) == 0;

            // The headless browser has a clipboard of its own, and its paste command can crash it,
            // so the clipboard shortcuts go through the system clipboard here instead.
            if (ctrl && upper == 'V')
            {
                TypeText(GUIUtility.systemCopyBuffer);
                return;
            }
            if (ctrl && (upper == 'C' || upper == 'X'))
            {
                CopySelection(upper == 'X');
                return;
            }
            var name = character.ToString();
            var code = "";
            var virtualKey = 0;
            if (upper >= 'A' && upper <= 'Z')
            {
                code = "Key" + upper;
                virtualKey = upper;
            }
            else if (upper >= '0' && upper <= '9')
            {
                code = "Digit" + upper;
                virtualKey = upper;
            }
            else if (character == ' ')
            {
                code = "Space";
                virtualKey = 32;
            }

            var shortcut = (modifiers & (WebModifiers.Ctrl | WebModifiers.Alt | WebModifiers.Meta)) != 0;
            var down = Key(shortcut ? "rawKeyDown" : "keyDown", name, virtualKey, modifiers, code);
            if (!shortcut)
            {
                down["text"] = name;
                down["unmodifiedText"] = name;
            }
            else if (ctrl)
            {
                // Synthetic key events do not reach the browser's editing accelerators; name the command.
                var command = EditingCommand(upper, (modifiers & WebModifiers.Shift) != 0);
                if (command != null) down["commands"] = new JArray(command);
            }
            SendPage("Input.dispatchKeyEvent", down);
            SendPage("Input.dispatchKeyEvent", Key("keyUp", name, virtualKey, modifiers, code));
        }

        // Covers the main frame and same-origin frames; passwords are never copied.
        const string SelectionScript =
            "(function(cut){var d=document,e=d.activeElement;" +
            "while(e&&e.contentDocument){d=e.contentDocument;e=d.activeElement;}" +
            "var t;if(e&&typeof e.selectionStart==='number'){" +
            "if(e.type==='password')return '';t=e.value.substring(e.selectionStart,e.selectionEnd);}" +
            "else t=String(d.getSelection());" +
            "if(cut&&t)d.execCommand('delete');return t;})";

        void CopySelection(bool cut)
        {
            var parameters = new JObject
            {
                ["expression"] = SelectionScript + (cut ? "(true)" : "(false)"),
                ["returnByValue"] = true,
            };
            _cdp.Send("Runtime.evaluate", parameters, _session, message =>
            {
                var text = (string)message?["result"]?["result"]?["value"];
                if (!string.IsNullOrEmpty(text)) Post(() => GUIUtility.systemCopyBuffer = text);
            });
        }

        static string EditingCommand(char key, bool shift)
        {
            switch (key)
            {
                case 'A': return "selectAll";
                case 'Z': return shift ? "redo" : "undo";
                case 'Y': return "redo";
                default: return null;
            }
        }

        static JObject Key(string type, string key, int virtualKey, WebModifiers modifiers, string code) => new JObject
        {
            ["type"] = type, ["key"] = key, ["code"] = code, ["modifiers"] = (int)modifiers,
            ["windowsVirtualKeyCode"] = virtualKey, ["nativeVirtualKeyCode"] = virtualKey,
        };

        // ---- Shutdown ----

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            IsReady = false;
            StateChanged = null;
            if (_texture != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_texture);
                else UnityEngine.Object.DestroyImmediate(_texture);
                _texture = null;
            }
            // Closing the browser can take a moment; do not stall the frame.
            Task.Run(Teardown);
        }

        /// <summary>
        /// Ends the browser and waits for it. Safe to call repeatedly and from any thread; a second caller
        /// blocks until the first has finished.
        /// </summary>
        internal void Teardown()
        {
            lock (_gate)
            {
                if (_tornDown) return;
                _tornDown = true;
                _cancel.Cancel();
                if (_cdp != null && _browser != null)
                {
                    // A clean exit lets cookies reach disk; the job object kills whatever remains.
                    _cdp.Send("Browser.close");
                    _browser.WaitForExit(1500);
                }
                _cdp?.Dispose();
                _browser?.Dispose();
                _profile?.Dispose();
                _browser = null;
                _profile = null;
            }
            TornDown?.Invoke(this);
        }
    }
}
#endif
