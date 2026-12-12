<p align="center"><img src="virtual-share-logo.svg" width="96" alt=""></p>
<h1 align="center">Virtual Share</h1>
<p align="center">Combine windows, displays and a camera into one screen for Discord.</p>
<p align="center"><a href="https://github.com/08Robfin/VirtualShare/releases/tag/v0.1.1">Download 0.1.1 for Windows</a> · <a href="#first-run">Setup</a> · <a href="#share-a-scene">How to share</a> · <a href="https://github.com/08Robfin/VirtualShare/issues">Report a bug</a></p>

![Illustration of the Virtual Share editor with a code window and a website side by side](assets/many-screens.svg)

I built Virtual Share because I wanted to show two monitors in one Discord stream. You can also pick individual windows, put your camera in a corner, or add a title. Discord sees the finished scene as one extra monitor.

## First run

1. [Download VirtualShare-win-x64.exe](https://github.com/08Robfin/VirtualShare/releases/download/v0.1.1/VirtualShare-win-x64.exe) and run it on Windows x64. The unsigned app includes .NET.
2. Choose a theme, accent color and frame rate. Try 30 FPS if you’re playing a demanding game.
3. If setup says **Ready to share**, continue directly to the editor. Otherwise choose **Download and install**. Setup reuses OBS Studio 32.0.1 if available. Otherwise it downloads the official 184 MB archive, checks its SHA-256 digest and extracts the capture libraries locally. You don’t need to install or open OBS.
4. Approve the Windows prompts for the virtual display driver and any missing Microsoft Visual C++ runtime. You can revisit setup in **Settings**.

**OBS missing?** Choose **Locate OBS…** and select a trusted OBS Studio 32.0.1 x64 folder containing `bin`, `data` and `obs-plugins`. Restart after switching libraries.

## Share a scene

1. Click **Add source** for each window or display. For two monitors, choose **Canvas → 2 screens · 32:9** and then **Arrange displays side by side**.
2. Drag sources into place. The first item in **Sources** appears in front. Check your preview for private information.
3. Click **Start sharing** and approve the Windows prompt. In Discord, choose **Share Your Screen → Screens** and select the new display by its preview. Discord handles audio and stream quality.
4. End the stream in Discord, then click **Stop sharing** in Virtual Share to remove the extra display. The driver stays installed.

![Illustration of the Sources panel and text color controls in Virtual Share](assets/layers.svg)

## Editing shortcuts

| Action | Control |
| --- | --- |
| Resize a source | Drag a corner |
| Ignore snapping | Hold Alt while dragging |
| Move by 1 or 10 pixels | Arrow keys or Shift + arrow |
| Add an image | Drop it onto the canvas |
| Cancel a drag or undo an edit | Esc or Ctrl + Z |
| Stop output and reopen the editor | Ctrl + Shift + F12, if available |

## Running in the background

With **Send Close and Minimize to the system tray** enabled, both buttons hide the editor. Sharing continues. Double-click the purple tray icon to restore the editor or right-click it to **Stop sharing** or **Quit**. Quitting fully removes the virtual screen and leaves the driver installed.

## Troubleshooting

- **No preview?** Check the capture components in Settings and try **Retry preview**.
- **Missing tray icon?** Expand the hidden icons next to the Windows clock. If the process exited unexpectedly, check Windows Display Settings to verify the extra monitor disappeared.
- **Reporting a crash?** Include your GPU, source types and steps to reproduce. Check logs in `%LOCALAPPDATA%\VirtualShare` for private file paths and window titles before posting.

## Development

Build with the .NET 9 SDK on Windows using `dotnet run --project SharePrototype.csproj`. See the [packaging guide](docs/PACKAGING.md) for release builds.

[GPL-2.0-or-later](LICENSE) · [Third-party notices](docs/THIRD-PARTY-NOTICES.md) · Independent project, unaffiliated with Discord or OBS Studio.



