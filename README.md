<p align="center"><img src="virtual-share-logo.svg" width="96" alt=""></p>
<h1 align="center">Virtual Share</h1>
<p align="center">Combine windows, displays and a camera into one screen for Discord.</p>
<p align="center"><a href="https://github.com/08Robfin/VirtualShare/releases/tag/v0.1.0-beta.1">Download for Windows</a> · <a href="#first-run">Setup</a> · <a href="#share-a-scene">How to share</a> · <a href="https://github.com/08Robfin/VirtualShare/issues">Report a bug</a></p>

![Illustration of the Virtual Share editor with a code window and a website side by side](assets/many-screens.svg)

I built Virtual Share because I wanted to show two monitors in one Discord stream. You can also pick individual windows, put your camera in a corner, or add a title. Discord sees the finished scene as one extra monitor.

## First run

1. Install [OBS Studio 32.0.1 for Windows x64](https://github.com/obsproject/obs-studio/releases/tag/32.0.1). Beta 1 uses its capture libraries. OBS itself can stay closed.
2. [Download VirtualShare-win-x64.exe](https://github.com/08Robfin/VirtualShare/releases/download/v0.1.0-beta.1/VirtualShare-win-x64.exe) and run it. The unsigned Windows x64 beta includes .NET.
3. Pick a theme, accent color and frame rate. Try 30 FPS if you’re playing a demanding game.
4. Choose **Download and install** to set up the virtual display driver. Windows asks for administrator approval. You can revisit this step in **Settings**.

<details>
<summary>Installed OBS on another drive?</summary>

For beta 1, open PowerShell in the folder containing Virtual Share. Point it at the OBS folder containing `bin`, `data` and `obs-plugins`.

```powershell
$env:VIRTUAL_SHARE_OBS_ROOT = 'D:\Apps\obs-studio'
.\VirtualShare-win-x64.exe
```

</details>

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

In beta 1, enable **Keep sharing in the tray** and close the editor with **X**. Minimize uses the taskbar. Right-click the tray icon to stop sharing or quit.

Beta 1 has a known Direct3D 11 crash. If the editor disappears, check the tray and Task Manager before reopening. Verify that the extra monitor is gone in Windows Display Settings. Logs under `%LOCALAPPDATA%\VirtualShare` may contain window titles and paths, so review them before posting.

## Development

Build with the .NET 9 SDK on Windows using `dotnet run --project SharePrototype.csproj`. See the [packaging guide](docs/PACKAGING.md) for release builds.

[GPL-2.0-or-later](LICENSE) · [Third-party notices](docs/THIRD-PARTY-NOTICES.md) · Independent project, unaffiliated with Discord or OBS Studio.
