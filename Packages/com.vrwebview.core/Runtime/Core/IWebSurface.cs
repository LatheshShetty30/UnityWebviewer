using System;
using UnityEngine;

namespace VrWebView
{
    public enum WebKey { Enter, Backspace, Delete, Tab, Escape, Left, Right, Up, Down, Home, End }

    [Flags]
    public enum WebModifiers { None = 0, Alt = 1, Ctrl = 2, Meta = 4, Shift = 8 }

    /// <summary>
    /// One live web page rendered into a texture. All members are called on the Unity main thread.
    /// Pointer coordinates are normalized page coordinates: (0,0) is top-left, (1,1) is bottom-right.
    /// </summary>
    public interface IWebSurface : IDisposable
    {
        /// <summary>Null until the first frame arrives. The instance may change over time.</summary>
        Texture Texture { get; }
        /// <summary>uvRect to give a RawImage so that the page appears upright.</summary>
        Rect UvRect { get; }
        Vector2Int Size { get; }

        bool IsReady { get; }
        bool IsLoading { get; }
        string Url { get; }
        string Title { get; }
        bool CanGoBack { get; }
        bool CanGoForward { get; }
        /// <summary>Non-null when the backend failed; human readable.</summary>
        string Error { get; }

        /// <summary>Raised on the main thread (from Tick) when Url, Title, loading, history or Error change.</summary>
        event Action StateChanged;

        /// <summary>Call once per frame.</summary>
        void Tick();

        void Navigate(string url);
        void GoBack();
        void GoForward();
        void Reload();
        void Stop();

        void PointerMove(Vector2 point);
        void PointerDown(Vector2 point);
        void PointerUp(Vector2 point);
        /// <summary>Delta in page pixels. Positive y scrolls towards the bottom of the page.</summary>
        void Scroll(Vector2 point, Vector2 delta);

        /// <summary>Insert text into the focused element.</summary>
        void TypeText(string text);
        void PressKey(WebKey key, WebModifiers modifiers = WebModifiers.None);
    }
}
