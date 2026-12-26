# UnityWebviewer

Browse and interact with a web page inside VR, built with Unity. Runs on PCVR (Windows, OpenXR over
Quest Link) and standalone on Meta Quest, with an in-VR keyboard. No paid web-view plugin is needed.

Inspired by [vuplex/meta-xr-webview-example](https://github.com/vuplex/meta-xr-webview-example), which
relies on the commercial 3D WebView plugin. This project uses its own web backends instead.

> **Status: early (0.1.0).** See [Status](#status) for what has and has not been tested.

## How it works

| Platform | Web engine | Notes |
|---|---|---|
| Windows (Editor and PCVR) | Your installed Microsoft Edge (or Chrome), headless, over the DevTools Protocol | Nothing extra to download. Mono scripting backend only. |
| Meta Quest (standalone) | Android system WebView on a virtual display | GPU path for video/WebGL, with a software fallback. |

Both implement one interface, `IWebSurface`, and the VR panel and keyboard only talk to that.

## Requirements

- Unity 6000.3 LTS, with Android Build Support for Quest builds
- Windows 10/11 with Microsoft Edge or Google Chrome for PCVR
- A Quest headset in developer mode for standalone testing

## Getting started

1. Clone the repository and open the folder in Unity 6000.3.
2. Use the **VR WebView** menu to configure the project and create the scene.
3. Open `Assets/Scenes/Main.unity` and press Play.

Command-line builds (close the Editor first):

```powershell
./tools/build.ps1
```

## Using it in your own project

Copy `Packages/com.vrwebview.core` into your project's `Packages` folder, then add a `WebBrowserPanel`
component to an empty GameObject. Your scene needs a camera tagged `MainCamera`, an `EventSystem` with
`XRUIInputModule`, and interactors with UI interaction enabled.

## Status

| Area | State |
|---|---|
| Windows player build | Builds; loads and renders a page on the panel in desktop (no headset) mode |
| Windows web backend | Click, typing, shortcuts, scroll, navigation and popups tested against Edge outside Unity |
| Quest APK | Builds and installs on a Quest 3S; **not yet run in the headset** |
| PCVR over Quest Link | **Not yet tested** |
| Controllers, hand tracking, in-VR keyboard | **Not yet tested in a headset** |
| Quest GPU rendering (video, WebGL) | **Not yet tested**; falls back to software rendering on failure |

Known limits: `<select>` dropdowns may not appear or work, and on Windows, sign-in popups that report back
to the opening page will not work.

## Licensing

The code is [MIT](LICENSE). The Unity native plugin headers in
`Packages/com.vrwebview.core/Plugins/Android/vrwebview.androidlib/src/main/cpp/Unity/` are under the
Unity Companion License, and the Unity packages this project depends on have their own licenses.
Edge, Chrome and Android WebView are used as installed on the device and are not redistributed.

## Security notes

- The Quest build allows cleartext `http://` traffic so that such pages load; this applies to the whole app.
- On Windows, the headless browser opens a DevTools port on localhost. Other programs running on the
  same PC could connect to it while the app is running.
