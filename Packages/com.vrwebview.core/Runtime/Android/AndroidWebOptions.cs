namespace VrWebView
{
    public enum AndroidRenderPath
    {
        /// <summary>GPU capture, falling back to software if anything fails.</summary>
        Auto,
        /// <summary>WebView.draw into a bitmap. No video or WebGL.</summary>
        Software,
        /// <summary>GPU capture only; failures are reported through IWebSurface.Error.</summary>
        Gpu
    }

    /// <summary>
    /// Settings for the Quest/Android backend, read when a surface is created. For testing they can be
    /// overridden with: adb shell am start -n &lt;package&gt;/&lt;activity&gt; -e vrwebview_render software|gpu
    /// </summary>
    public static class AndroidWebOptions
    {
        public static AndroidRenderPath RenderPath = AndroidRenderPath.Auto;
    }
}
