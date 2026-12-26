# UnityWebviewer

Browse and interact with a web page inside VR, built with Unity. Runs on PCVR (Windows, OpenXR over
Quest Link) and standalone on Meta Quest, with an in-VR keyboard. No paid web-view plugin is needed.

> **Status: early (0.1.0).** See [Status](#status) for what has and has not been tested.

## Demo

[![Demo video: editable and fixed address](docs/media/demo.jpg)](docs/media/demo.mp4)

[Watch the video](docs/media/demo.mp4) (74 seconds, no sound). It shows the PC build with an editable address and then
with a fixed one. It was recorded from the PC window with a Quest 3S connected over Link but not being worn, so the
input is mouse and keyboard.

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

The full walkthrough, including Quest Link, installing on a headset and troubleshooting, is in
[docs/SETUP.md](docs/SETUP.md). In short:

1. Clone the repository and open the folder in Unity 6000.3.
2. Use the **VR WebView** menu to configure the project and create the scene.
3. Open `Assets/Scenes/Main.unity` and press Play.

Command-line builds (close the Editor first):

```powershell
./tools/build.ps1
```

## Fixed-URL version

`Assets/Scenes/FixedUrl.unity` shows one page whose address cannot be edited in the built app.

1. Select `Assets/Prefabs/FixedUrlWebPanel.prefab` and set **Home Url** (it is set to YouTube as an example).
2. Build it with **VR WebView > Build Windows (Fixed URL)** or **Build Android (Fixed URL)**, or run
   `./tools/build.ps1 -FixedUrl`.

The address bar is read-only and **Home** returns to your URL. Links inside the page can still lead elsewhere, including
to other sites. The Android build installs as a separate app, **VR WebView Fixed URL**, next to the normal one.

## Using it in your own project

Copy `Packages/com.vrwebview.core` into your project's `Packages` folder, then add a `WebBrowserPanel`
component to an empty GameObject. Your scene needs a camera tagged `MainCamera`, an `EventSystem` with
`XRUIInputModule`, and interactors with UI interaction enabled.

## Status

| Area | State |
|---|---|
| Windows player build | Builds; loads and renders a page on the panel in desktop (no headset) mode |
| Windows web backend | Click, typing, shortcuts, scroll, navigation and popups tested against Edge outside Unity |
| Quest APK | Runs on a Quest 3S: the page renders in both eyes, YouTube video plays and the controller ray shows |
| PCVR over Quest Link | Starts with Link connected and shows the page in the headset with head tracking and the controller ray |
| Controller clicking and scrolling, in-VR keyboard typing, hand tracking | **Not yet confirmed** |
| Quest rendering of WebGL | **Not yet tested**; falls back to software rendering on failure |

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
