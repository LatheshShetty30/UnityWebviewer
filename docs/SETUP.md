# Setting up the project

This guide goes from a fresh clone to the app running on a PC or a Quest. Commands are for PowerShell on Windows.

The standalone build has been tested on a Quest 3S. See [Status](../README.md#status) for details.

## 1. Install the tools

| Tool | Needed for | Notes |
|---|---|---|
| [Git](https://git-scm.com/download/win) | Cloning | |
| [Unity Hub](https://unity.com/download) and Unity **6000.3.17f1** | Everything | The version is pinned in `ProjectSettings/ProjectVersion.txt`. |
| Unity module **Android Build Support**, with **OpenJDK** and **Android SDK & NDK Tools** | Quest builds | In Unity Hub: Installs > the gear on 6000.3.17f1 > Add modules. |
| Microsoft Edge or Google Chrome | PC (Editor and PCVR) | Used in headless mode to draw the page. |
| Meta Quest Link app | PCVR | |

Unity downloads the packages it needs from its registry the first time, so you need an internet connection.

## 2. Clone and open

```powershell
git clone https://github.com/LatheshShetty30/UnityWebviewer.git
cd UnityWebviewer
```

In Unity Hub choose **Add > Add project from disk**, pick the folder, and open it. The first import takes several
minutes.

Then run **VR WebView > Configure Project** from the menu bar. It sets the player, rendering and OpenXR settings,
creates any missing scenes and is safe to run again. If it asks you to restart the Editor, do so.

## 3. Run on the PC without a headset

Open `Assets/Scenes/Main.unity` and press **Play**. With no headset connected you get a fixed camera. Use the mouse
on the page and the on-screen keyboard, or type on your own keyboard.

## 4. Run in PCVR over Quest Link

1. In the Meta Quest Link app, open **Settings > General** and set Meta Quest Link as the active OpenXR runtime.
2. Connect the headset and start Link.
3. Press **Play** in Unity, or build a Windows player (step 6) and run `Builds\Windows\VrWebView.exe`.

For hand tracking over Link you may also need to turn on developer runtime features in the Meta Quest Link app.

## 5. Run standalone on Quest

1. Turn on developer mode for the headset in the Meta Horizon phone app. This needs a Meta developer account.
2. Connect the headset by USB and accept **Allow USB debugging** inside the headset.
3. Build the APK (step 6), then install and start it:

```powershell
$adb = "C:\Program Files\Unity\Hub\Editor\6000.3.17f1\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe"
& $adb devices                                  # the headset should be listed as "device"
& $adb install -r Builds\Android\VrWebView.apk
& $adb shell monkey -p com.vrwebview.viewer -c android.intent.category.LAUNCHER 1
```

Later you can start it in the headset from the app library, under **Unknown Sources**.

## 6. Build

From the Editor, use **VR WebView > Build Windows (PCVR)** or **Build Android (Quest)**.

From the command line, close the Editor first:

```powershell
.\tools\build.ps1 -Target Windows    # or Android, All, Configure
```

If Unity is installed somewhere else, pass `-UnityPath "D:\...\Unity.exe"` or set the `UNITY_PATH` environment
variable. If PowerShell blocks the script, run
`powershell -ExecutionPolicy Bypass -File .\tools\build.ps1 -Target Windows`.

Output goes to `Builds\` and logs to `Logs\`. The first Android build can take more than 10 minutes.

## 7. Choose the web page

**Normal app:** open `Main.unity`, select **Web Browser**, set **Home Url** and save the scene. Users can still type
other addresses.

**Fixed address:** select `Assets/Prefabs/FixedUrlWebPanel.prefab` and set **Home Url**. Then use
**Build Windows (Fixed URL)** or **Build Android (Fixed URL)**, or:

```powershell
.\tools\build.ps1 -Target Android -FixedUrl
```

The address bar is read-only in this version, but links in the page can still lead elsewhere. The APK is
`Builds\Android\VrWebViewFixedUrl.apk` and it installs as a separate app, **VR WebView Fixed URL**, with the ID
`com.vrwebview.viewer.fixedurl`.

To add the panel to a scene of your own, see [Set up a scene in Unity](../README.md#set-up-a-scene-in-unity) or
open `Assets/Scenes/Example.unity`.

## Controls in the headset

| Action | Controller | Hand |
|---|---|---|
| Click or drag | Point and pull the trigger | Point and pinch, or poke with the index finger |
| Scroll | Point at the page and use the thumbstick | Quest standalone: pinch and drag the page. On PC, use a controller: dragging acts as a mouse drag. |

Drag the bar under the page to move the window. **Keys** shows or hides the keyboard, and **-** and **+** resize it.

## Troubleshooting

| Problem | What to try |
|---|---|
| "No browser found" on PC | Install Edge or Chrome, or set `VRWEBVIEW_BROWSER` to the browser's `.exe` and restart Unity Hub. |
| Play mode shows the desktop camera with Link connected | Start Link before pressing Play, and check the active OpenXR runtime. |
| Android target is unavailable or the build cannot find the SDK or NDK | Add the Android modules from step 1. |
| `adb devices` shows `unauthorized` | Put the headset on and accept the USB debugging prompt. |
| Something fails on the headset | Run `& $adb logcat -s Unity` while reproducing it. |

## Contributing

- The code is in `Packages/com.vrwebview.core`.
- Commit the `.meta` file next to every asset or script you add.
- `Library/`, `Builds/`, `Logs/` and APK files are ignored by Git. Keep them out of commits.
