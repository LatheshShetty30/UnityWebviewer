package com.vrwebview.core;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.Application;
import android.app.Presentation;
import android.content.Context;
import android.content.pm.PackageInfo;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.Image;
import android.media.ImageReader;
import android.net.Uri;
import android.net.http.SslError;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.Log;
import android.view.InputDevice;
import android.view.KeyCharacterMap;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.Surface;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.ViewGroup;
import android.view.ViewTreeObserver;
import android.view.Window;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.webkit.JsPromptResult;
import android.webkit.JsResult;
import android.webkit.PermissionRequest;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.SslErrorHandler;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;

import org.json.JSONObject;

import java.nio.ByteBuffer;

/**
 * One WebView in a Presentation on a private VirtualDisplay. Public methods may be called from any
 * thread; view work is posted to the Android UI thread. State is read back through the getters.
 */
public final class WebViewHost {
    private static final String TAG = "VrWebView";
    private static final long CAPTURE_INTERVAL_MS = 33;
    private static boolean nativeLoaded;

    private final Activity activity;
    private final int width, height, dpi;
    private final Handler ui = new Handler(Looper.getMainLooper());

    // UI thread only.
    private VirtualDisplay display;
    private Presentation presentation;
    private FrameLayout root;
    private BrowserView web;
    private View fullscreenView;
    private WebChromeClient.CustomViewCallback fullscreenCallback;
    private ImageReader drain;
    private Bitmap bitmap;
    private Canvas canvas;
    private long downTime;
    private boolean pointerDown, paused, destroyed, dirty;
    private Application.ActivityLifecycleCallbacks lifecycle;

    private Surface gpuSurface;
    private volatile boolean software;

    // Frame handoff (guarded by frameLock).
    private final Object frameLock = new Object();
    private ByteBuffer frame;
    private volatile int frameSeq;

    // Page state, written on the UI thread.
    private volatile int stateVersion;
    private volatile String url, title = "", error;
    private volatile boolean loading, canGoBack, canGoForward, ready;

    private static native Surface nativeSurface(int slot);

    /** @param gpuSlot native session to render into, or -1 for software capture. */
    public WebViewHost(Activity activity, int width, int height, int dpi, String startUrl, int gpuSlot) {
        this.activity = activity;
        this.width = width;
        this.height = height;
        this.dpi = dpi;
        this.url = startUrl;
        if (gpuSlot >= 0) {
            try {
                loadNative();
                gpuSurface = nativeSurface(gpuSlot);
            } catch (Throwable t) {
                Log.w(TAG, "GPU surface unavailable", t);
            }
        }
        software = gpuSurface == null;
        post(() -> create(startUrl));
    }

    private static synchronized void loadNative() {
        if (nativeLoaded) return;
        System.loadLibrary("vrwebview");
        nativeLoaded = true;
    }

    private void post(Runnable action) {
        ui.post(() -> {
            if (destroyed) return;
            try {
                action.run();
            } catch (Throwable t) {
                Log.e(TAG, "WebView operation failed", t);
                fail("WebView error: " + t.getMessage());
            }
        });
    }

    // ---- setup ----

    private void create(String startUrl) {
        PackageInfo pkg = WebView.getCurrentWebViewPackage();
        Log.i(TAG, "WebView package: " + (pkg == null ? "none" : pkg.packageName + " " + pkg.versionName));
        if (pkg == null) {
            fail("No Android System WebView is installed");
            return;
        }

        Surface surface = software ? createDrainSurface() : gpuSurface;
        DisplayManager manager = (DisplayManager) activity.getSystemService(Context.DISPLAY_SERVICE);
        display = manager.createVirtualDisplay("VrWebView", width, height, dpi, surface,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_PRESENTATION
                        | DisplayManager.VIRTUAL_DISPLAY_FLAG_OWN_CONTENT_ONLY);
        presentation = new Presentation(activity, display.getDisplay());
        Window window = presentation.getWindow();
        // Not focusable: the window never takes focus from Unity and the system IME cannot attach.
        window.addFlags(WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                | WindowManager.LayoutParams.FLAG_HARDWARE_ACCELERATED);
        window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_HIDDEN);

        root = new FrameLayout(presentation.getContext());
        root.setBackgroundColor(Color.BLACK);
        presentation.setContentView(root, new ViewGroup.LayoutParams(width, height));
        createWebView();
        presentation.show();
        root.getViewTreeObserver().addOnDrawListener(drawListener);
        registerLifecycle();
        ready = true;
        changed();
        load(startUrl);
        if (software) startCapture();
    }

    private final ViewTreeObserver.OnDrawListener drawListener = () -> dirty = true;

    @SuppressLint("SetJavaScriptEnabled")
    private void createWebView() {
        web = new BrowserView(presentation.getContext());
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setDatabaseEnabled(true);
        s.setUseWideViewPort(true);
        s.setLoadWithOverviewMode(true);
        s.setAllowFileAccess(false);
        s.setAllowContentAccess(false);
        s.setGeolocationEnabled(false);
        s.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        // Without multiple-window support, window.open and target=_blank load in this view.
        s.setSupportMultipleWindows(false);
        web.setWebViewClient(new Client());
        web.setWebChromeClient(new Chrome());
        web.setFocusable(true);
        web.setFocusableInTouchMode(true);
        web.setLayerType(software ? View.LAYER_TYPE_SOFTWARE : View.LAYER_TYPE_NONE, null);
        root.addView(web, new FrameLayout.LayoutParams(width, height));
        web.requestFocus();
        web.dispatchWindowFocusChanged(true);
    }

    private void registerLifecycle() {
        lifecycle = new Application.ActivityLifecycleCallbacks() {
            @Override public void onActivityPaused(Activity a) {
                if (a != activity) return;
                paused = true;
                if (web != null) web.onPause();
            }
            @Override public void onActivityResumed(Activity a) {
                if (a != activity) return;
                paused = false;
                if (web != null) {
                    web.onResume();
                    web.invalidate();
                }
                dirty = true;
            }
            @Override public void onActivityCreated(Activity a, Bundle b) {}
            @Override public void onActivityStarted(Activity a) {}
            @Override public void onActivityStopped(Activity a) {}
            @Override public void onActivitySaveInstanceState(Activity a, Bundle b) {}
            @Override public void onActivityDestroyed(Activity a) {}
        };
        activity.getApplication().registerActivityLifecycleCallbacks(lifecycle);
    }

    // ---- software capture ----

    private Surface createDrainSurface() {
        // Keeps the virtual display on; the frames themselves are discarded.
        drain = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 2);
        drain.setOnImageAvailableListener(reader -> {
            try (Image image = reader.acquireLatestImage()) {
                // closed immediately
            } catch (RuntimeException e) {
                Log.w(TAG, "drain failed", e);
            }
        }, ui);
        return drain.getSurface();
    }

    /** Switches a GPU-path host to software capture without reloading the page. */
    public void useSoftware() {
        post(() -> {
            if (software) return;
            software = true;
            if (display == null) return;
            display.setSurface(createDrainSurface());
            if (web != null) {
                web.setLayerType(View.LAYER_TYPE_SOFTWARE, null);
                web.invalidate();
            }
            startCapture();
        });
    }

    private final Runnable capture = new Runnable() {
        @Override public void run() {
            if (destroyed) return;
            if (dirty && !paused && inputTarget() != null) {
                dirty = false;
                try {
                    drawFrame();
                } catch (Throwable t) {
                    Log.e(TAG, "capture failed", t);
                    fail("Page capture failed: " + t.getMessage());
                }
            }
            ui.postDelayed(this, CAPTURE_INTERVAL_MS);
        }
    };

    private void startCapture() {
        if (bitmap == null) {
            bitmap = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888);
            canvas = new Canvas(bitmap);
            synchronized (frameLock) {
                frame = ByteBuffer.allocateDirect(width * height * 4);
            }
        }
        dirty = true;
        ui.removeCallbacks(capture);
        ui.post(capture);
    }

    private void drawFrame() {
        View target = inputTarget();
        bitmap.eraseColor(target == web ? Color.WHITE : Color.BLACK);
        canvas.save();
        // View.draw does not apply the view's own scroll offset; its parent normally would.
        canvas.translate(-target.getScrollX(), -target.getScrollY());
        target.draw(canvas);
        canvas.restore();
        synchronized (frameLock) {
            frame.clear();
            bitmap.copyPixelsToBuffer(frame);
            frameSeq++;
        }
    }

    public int getFrameSeq() {
        return frameSeq;
    }

    /** Copies the newest frame (RGBA, top row first) into a direct buffer and returns its sequence. */
    public int copyFrame(ByteBuffer destination) {
        synchronized (frameLock) {
            if (frame == null || destination.capacity() < frame.capacity()) return 0;
            frame.rewind();
            destination.clear();
            destination.put(frame);
            return frameSeq;
        }
    }

    // ---- state ----

    public boolean isSoftware() { return software; }
    public boolean isReady() { return ready; }
    public int getStateVersion() { return stateVersion; }
    public String getUrl() { return url; }
    public String getTitle() { return title; }
    public String getError() { return error; }
    public boolean isLoading() { return loading; }
    public boolean canGoBack() { return canGoBack; }
    public boolean canGoForward() { return canGoForward; }

    private void changed() {
        if (web != null) {
            canGoBack = web.canGoBack();
            canGoForward = web.canGoForward();
        }
        dirty = true;
        stateVersion++;
    }

    private void fail(String message) {
        error = message;
        loading = false;
        stateVersion++;
    }

    // ---- navigation ----

    private static boolean isAllowed(String address) {
        if (address == null) return false;
        if (address.equals("about:blank")) return true;
        String scheme = Uri.parse(address).getScheme();
        return "http".equalsIgnoreCase(scheme) || "https".equalsIgnoreCase(scheme);
    }

    private void load(String address) {
        if (!isAllowed(address)) {
            fail("Only http and https addresses can be opened");
            return;
        }
        if (web != null) web.loadUrl(address);
    }

    public void navigate(String address) {
        post(() -> {
            recreateIfGone();
            load(address);
        });
    }

    public void reload() {
        post(() -> {
            if (recreateIfGone()) load(url);
            else if (web != null) web.reload();
        });
    }

    private boolean recreateIfGone() {
        if (web != null || root == null) return false;
        error = null;
        createWebView();
        changed();
        return true;
    }

    public void goBack() { post(() -> { if (web != null && web.canGoBack()) web.goBack(); }); }
    public void goForward() { post(() -> { if (web != null && web.canGoForward()) web.goForward(); }); }
    public void stop() {
        post(() -> {
            if (web == null) return;
            web.stopLoading();
            loading = false;
            changed();
        });
    }

    // ---- input ----

    private View inputTarget() {
        return fullscreenView != null ? fullscreenView : web;
    }

    /** action: 0 move, 1 down, 2 up. Coordinates are normalized, origin top-left. */
    public void pointer(int action, float x, float y) {
        post(() -> {
            View target = inputTarget();
            if (target == null) return;
            float px = x * width, py = y * height;
            long now = SystemClock.uptimeMillis();
            if (action == 1) {
                downTime = now;
                pointerDown = true;
                target.requestFocus();
                touch(target, MotionEvent.ACTION_DOWN, now, px, py);
            } else if (action == 2) {
                if (!pointerDown) return;
                pointerDown = false;
                touch(target, MotionEvent.ACTION_UP, now, px, py);
            } else if (pointerDown) {
                touch(target, MotionEvent.ACTION_MOVE, now, px, py);
            } else {
                mouse(target, MotionEvent.ACTION_HOVER_MOVE, now, px, py, 0, 0);
            }
            dirty = true;
        });
    }

    private void touch(View target, int action, long now, float x, float y) {
        MotionEvent event = MotionEvent.obtain(downTime, now, action, x, y, 0);
        event.setSource(InputDevice.SOURCE_TOUCHSCREEN);
        target.dispatchTouchEvent(event);
        event.recycle();
    }

    private void mouse(View target, int action, long now, float x, float y, float hScroll, float vScroll) {
        MotionEvent.PointerProperties properties = new MotionEvent.PointerProperties();
        properties.toolType = MotionEvent.TOOL_TYPE_MOUSE;
        MotionEvent.PointerCoords coords = new MotionEvent.PointerCoords();
        coords.x = x;
        coords.y = y;
        coords.setAxisValue(MotionEvent.AXIS_HSCROLL, hScroll);
        coords.setAxisValue(MotionEvent.AXIS_VSCROLL, vScroll);
        MotionEvent event = MotionEvent.obtain(now, now, action, 1,
                new MotionEvent.PointerProperties[]{properties}, new MotionEvent.PointerCoords[]{coords},
                0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_MOUSE, 0);
        target.dispatchGenericMotionEvent(event);
        event.recycle();
    }

    /** Delta in view pixels; positive y scrolls towards the bottom of the page. */
    public void scroll(float x, float y, float dx, float dy) {
        post(() -> {
            View target = inputTarget();
            if (target == null) return;
            ViewConfiguration config = ViewConfiguration.get(target.getContext());
            mouse(target, MotionEvent.ACTION_SCROLL, SystemClock.uptimeMillis(), x * width, y * height,
                    dx / config.getScaledHorizontalScrollFactor(), -dy / config.getScaledVerticalScrollFactor());
            dirty = true;
        });
    }

    public void typeText(String text) {
        if (text == null || text.isEmpty()) return;
        post(() -> {
            if (web == null) return;
            String[] lines = text.split("\n", -1);
            for (int i = 0; i < lines.length; i++) {
                if (i > 0) sendKey(KeyEvent.KEYCODE_ENTER, 0);
                if (!lines[i].isEmpty()) insert(lines[i]);
            }
            dirty = true;
        });
    }

    private void insert(String text) {
        InputConnection connection = web.onCreateInputConnection(new EditorInfo());
        if (connection == null) {
            insertFallback(text);
            return;
        }
        Handler handler = connection.getHandler();
        Runnable commit = () -> {
            if (!connection.commitText(text, 1)) post(() -> insertFallback(text));
        };
        if (handler != null && handler.getLooper() != Looper.myLooper()) handler.post(commit);
        else commit.run();
    }

    private void insertFallback(String text) {
        if (web == null) return;
        KeyEvent[] events = KeyCharacterMap.load(KeyCharacterMap.VIRTUAL_KEYBOARD).getEvents(text.toCharArray());
        if (events != null) {
            for (KeyEvent event : events) web.dispatchKeyEvent(event);
        } else {
            // Characters with no key mapping (emoji, most non-Latin scripts).
            web.evaluateJavascript("document.execCommand('insertText',false," + JSONObject.quote(text) + ")", null);
        }
    }

    /** modifiers: 1 alt, 2 ctrl, 4 meta, 8 shift. */
    public void pressKey(int keyCode, int modifiers) {
        post(() -> {
            if (keyCode == KeyEvent.KEYCODE_ESCAPE && fullscreenView != null) {
                exitFullscreen();
                return;
            }
            sendKey(keyCode, metaState(modifiers));
            dirty = true;
        });
    }

    /** A character key with modifiers, for page shortcuts such as Ctrl+A/C/V/X/Z. */
    public void pressCharacter(char character, int modifiers) {
        int keyCode = keyCodeFor(character);
        if (keyCode != KeyEvent.KEYCODE_UNKNOWN) {
            pressKey(keyCode, modifiers);
        } else if ((modifiers & (1 | 2 | 4)) == 0) {
            typeText(String.valueOf(character));
        }
    }

    private static int keyCodeFor(char c) {
        char lower = Character.toLowerCase(c);
        if (lower >= 'a' && lower <= 'z') return KeyEvent.KEYCODE_A + (lower - 'a');
        if (c >= '0' && c <= '9') return KeyEvent.KEYCODE_0 + (c - '0');
        KeyEvent[] events = KeyCharacterMap.load(KeyCharacterMap.VIRTUAL_KEYBOARD).getEvents(new char[]{c});
        if (events != null) {
            for (KeyEvent event : events) {
                if (!KeyEvent.isModifierKey(event.getKeyCode())) return event.getKeyCode();
            }
        }
        return KeyEvent.KEYCODE_UNKNOWN;
    }

    private static int metaState(int modifiers) {
        int meta = 0;
        if ((modifiers & 1) != 0) meta |= KeyEvent.META_ALT_ON | KeyEvent.META_ALT_LEFT_ON;
        if ((modifiers & 2) != 0) meta |= KeyEvent.META_CTRL_ON | KeyEvent.META_CTRL_LEFT_ON;
        if ((modifiers & 4) != 0) meta |= KeyEvent.META_META_ON | KeyEvent.META_META_LEFT_ON;
        if ((modifiers & 8) != 0) meta |= KeyEvent.META_SHIFT_ON | KeyEvent.META_SHIFT_LEFT_ON;
        return meta;
    }

    private void sendKey(int keyCode, int meta) {
        View target = inputTarget();
        if (target == null) return;
        long now = SystemClock.uptimeMillis();
        for (int action : new int[]{KeyEvent.ACTION_DOWN, KeyEvent.ACTION_UP}) {
            target.dispatchKeyEvent(new KeyEvent(now, now, action, keyCode, 0, meta,
                    KeyCharacterMap.VIRTUAL_KEYBOARD, 0, KeyEvent.FLAG_SOFT_KEYBOARD, InputDevice.SOURCE_KEYBOARD));
        }
    }

    // ---- teardown ----

    public void destroy() {
        ui.post(() -> {
            if (destroyed) return;
            destroyed = true;
            ready = false;
            ui.removeCallbacks(capture);
            if (lifecycle != null) activity.getApplication().unregisterActivityLifecycleCallbacks(lifecycle);
            try {
                exitFullscreen();
                destroyWebView();
                if (presentation != null) presentation.dismiss();
                if (display != null) display.release();
                if (drain != null) drain.close();
                if (gpuSurface != null) gpuSurface.release();
            } catch (Throwable t) {
                Log.w(TAG, "destroy failed", t);
            }
            synchronized (frameLock) {
                frame = null;
            }
            bitmap = null;
            canvas = null;
        });
    }

    private void destroyWebView() {
        if (web == null) return;
        root.removeView(web);
        web.destroy();
        web = null;
    }

    private void exitFullscreen() {
        if (fullscreenView == null) return;
        root.removeView(fullscreenView);
        fullscreenView = null;
        WebChromeClient.CustomViewCallback callback = fullscreenCallback;
        fullscreenCallback = null;
        if (callback != null) callback.onCustomViewHidden();
        dirty = true;
    }

    // ---- WebView classes ----

    private final class BrowserView extends WebView {
        BrowserView(Context context) {
            super(context);
        }

        // The window is not focusable, but Chromium needs to believe it is to show a caret and accept text.
        @Override public boolean hasWindowFocus() {
            return true;
        }

        @Override public void invalidate() {
            super.invalidate();
            dirty = true;
        }
    }

    private final class Client extends WebViewClient {
        @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
            boolean blocked = !isAllowed(request.getUrl().toString());
            if (blocked) Log.i(TAG, "blocked non-http navigation: " + request.getUrl().getScheme());
            return blocked;
        }

        @Override public void onPageStarted(WebView view, String address, Bitmap favicon) {
            url = address;
            title = "";
            error = null;
            loading = true;
            changed();
        }

        @Override public void onPageFinished(WebView view, String address) {
            url = address;
            loading = false;
            changed();
        }

        @Override public void doUpdateVisitedHistory(WebView view, String address, boolean isReload) {
            url = address;
            changed();
        }

        @Override public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError failure) {
            if (!request.isForMainFrame()) return;
            Log.w(TAG, "page load failed: " + failure.getDescription());
            loading = false;
            changed();
        }

        @Override public void onReceivedSslError(WebView view, SslErrorHandler handler, SslError failure) {
            handler.cancel();
            Log.w(TAG, "TLS certificate rejected (error " + failure.getPrimaryError() + ")");
            // Subresource failures are only logged.
            if (failure.getUrl() != null && failure.getUrl().equals(url))
                fail("This site's security certificate is not trusted");
        }

        @Override public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
            Log.e(TAG, "render process gone, crashed=" + detail.didCrash());
            fullscreenView = null;
            fullscreenCallback = null;
            root.removeAllViews();
            view.destroy();
            web = null;
            canGoBack = canGoForward = false;
            fail("The page's renderer process stopped. Reload to continue.");
            return true;
        }
    }

    private final class Chrome extends WebChromeClient {
        @Override public void onReceivedTitle(WebView view, String value) {
            title = value == null ? "" : value;
            changed();
        }

        @Override public void onProgressChanged(WebView view, int progress) {
            boolean now = progress < 100;
            if (now != loading) {
                loading = now;
                changed();
            }
        }

        @Override public void onShowCustomView(View view, CustomViewCallback callback) {
            exitFullscreen();
            fullscreenView = view;
            fullscreenCallback = callback;
            root.addView(view, new FrameLayout.LayoutParams(width, height));
            dirty = true;
        }

        @Override public void onHideCustomView() {
            exitFullscreen();
        }

        // Native dialogs need an activity window, which the Presentation cannot provide.
        @Override public boolean onJsAlert(WebView view, String address, String message, JsResult result) {
            result.confirm();
            return true;
        }

        @Override public boolean onJsConfirm(WebView view, String address, String message, JsResult result) {
            result.cancel();
            return true;
        }

        @Override public boolean onJsPrompt(WebView view, String address, String message, String value,
                                            JsPromptResult result) {
            result.cancel();
            return true;
        }

        @Override public boolean onJsBeforeUnload(WebView view, String address, String message, JsResult result) {
            result.confirm();
            return true;
        }

        @Override public void onPermissionRequest(PermissionRequest request) {
            request.deny();
        }
    }
}
