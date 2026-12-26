using System;

namespace VrWebView
{
    /// <summary>Each platform backend registers itself here before the first scene loads.</summary>
    public static class WebSurfaceFactory
    {
        static Func<int, int, string, IWebSurface> _create;

        public static void Register(Func<int, int, string, IWebSurface> create) => _create = create;

        public static bool IsSupported => _create != null;

        public static IWebSurface Create(int width, int height, string url)
        {
            if (_create == null)
                throw new PlatformNotSupportedException("No web backend for this platform (Windows and Android are supported).");
            return _create(width, height, UrlUtil.Normalize(url));
        }
    }
}
