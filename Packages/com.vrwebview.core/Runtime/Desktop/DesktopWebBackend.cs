#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace VrWebView.Desktop
{
    /// <summary>Registers the Windows backend and makes sure no browser outlives the app or play session.</summary>
    static class DesktopWebBackend
    {
        static readonly List<DesktopWebSurface> Live = new List<DesktopWebSurface>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Register()
        {
            WebSurfaceFactory.Register(Create);

            Application.quitting -= ShutdownAll;
            Application.quitting += ShutdownAll;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ShutdownAll;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ShutdownAll;
            UnityEditor.EditorApplication.quitting -= ShutdownAll;
            UnityEditor.EditorApplication.quitting += ShutdownAll;
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeChanged;
#endif
        }

#if UNITY_EDITOR
        static void OnPlayModeChanged(UnityEditor.PlayModeStateChange change)
        {
            if (change == UnityEditor.PlayModeStateChange.ExitingPlayMode) ShutdownAll();
        }
#endif

        static IWebSurface Create(int width, int height, string url)
        {
            var surface = new DesktopWebSurface(width, height, url);
            surface.TornDown += Remove;
            lock (Live) Live.Add(surface);
            surface.Start();
            return surface;
        }

        static void Remove(DesktopWebSurface surface)
        {
            lock (Live) Live.Remove(surface);
        }

        static void ShutdownAll()
        {
            DesktopWebSurface[] surfaces;
            lock (Live) surfaces = Live.ToArray();
            foreach (var surface in surfaces)
            {
                surface.Dispose();
                surface.Teardown();
            }
        }
    }
}
#endif
