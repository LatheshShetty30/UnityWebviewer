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

## Set up a scene in Unity

`Assets/Scenes/Example.unity` is a ready-made example that opens Wikipedia. Open it and press **Play**.

To build the same scene yourself:

1. Run **VR WebView > Configure Project** once.
2. Choose **File > New Scene** and pick the empty template.
3. Create an empty GameObject named `VR Bootstrap` and add the **Vr Bootstrap** component. It creates the camera,
   controllers, hands and `EventSystem` when the app starts.
4. Create an empty GameObject named `Web Browser`, leave its position at `0, 0, 0` and add the
   **Web Browser Panel** component.
5. Set the fields you need in the Inspector, save the scene and press **Play**.

| Field | What it does |
|---|---|
| Home Url | The page that opens first, and where **Home** returns |
| Lock Url | Makes the address bar read-only |
| Pixel Width / Height | Resolution of the web page |
| Physical Width | Width of the window in metres |
| Show Keyboard On Start | Whether the in-VR keyboard is open at launch |
| Auto Place | Moves a panel left at `0, 0, 0` in front of the headset. Move the object elsewhere to pin it there. |

The build menu items only build `Main.unity` and `FixedUrl.unity`. To build your own scene, add it in
**File > Build Profiles** and build from there.

To use this in another project, copy `Packages/com.vrwebview.core` into its `Packages` folder, run
**Configure Project**, then follow the steps above.

## Status

| Area | State |
|---|---|
| Windows player build | Builds; loads and renders a page on the panel in desktop (no headset) mode |
| Windows web backend | Click, typing, shortcuts, scroll, navigation and popups tested against Edge outside Unity |
| Quest APK | Tested on a Quest 3S and working, with both the editable and the fixed address |
| PCVR over Quest Link | Starts with Link connected and shows the page in the headset with head tracking and the controller ray |
| Hand tracking | **Not yet confirmed** |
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
