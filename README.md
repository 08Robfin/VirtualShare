<p align="center"><img src="virtual-share-logo.svg" width="112" alt="Virtual Share"></p>

# Virtual Share

Build a scene from multiple monitors, individual windows, a camera, images and text. Virtual Share draws it on one virtual Windows display that you can share in Discord. Your real screens stay available for work or games.

**[Download the Windows x64 beta](https://github.com/08Robfin/VirtualShare/releases/tag/v0.1.0-beta.1)** · [Report a bug](https://github.com/08Robfin/VirtualShare/issues)

## First run

1. Use 64-bit Windows with a Direct3D 11 GPU. Install [OBS Studio 32.0.1 for Windows x64](https://github.com/obsproject/obs-studio/releases/tag/32.0.1). Virtual Share uses its capture libraries. You can leave OBS closed.
2. Download **VirtualShare-win-x64.exe** from the release page and run it from a folder you control. The unsigned beta includes the .NET runtime.
3. Pick a theme, accent color, frame rate and cursor preference. Try 30 FPS if a game is using most of your GPU.
4. Choose **Download and install** to set up the virtual display driver and any missing Microsoft Visual C++ runtime. Windows asks for administrator approval. You can return to this step in **Settings**.

If OBS is installed outside `C:\Program Files\obs-studio`, point `VIRTUAL_SHARE_OBS_ROOT` at the folder containing `bin`, `data` and `obs-plugins`. For example, run these commands in PowerShell from the folder containing Virtual Share.

```powershell
$env:VIRTUAL_SHARE_OBS_ROOT = 'D:\Apps\obs-studio'
.\VirtualShare-win-x64.exe
```

## Share two monitors

1. Click **Add source → Display** twice and pick a different monitor each time.
2. Choose **Canvas → 2 screens · 32:9**, then **Canvas → Arrange displays side by side**. Both displays must be visible and unlocked.
3. Add windows, a camera, text or images. The top item in **Sources** appears in front. Check the preview for private content before sharing.
4. Click **Start sharing** and approve the Windows prompt. In Discord, choose **Share Your Screen → Screens** and select the new display by its preview. Choose your audio and stream quality in Discord.
5. End the stream in Discord, then click **Stop sharing** in Virtual Share to remove the extra screen. The driver stays installed.

## Editing shortcuts

| Action | Control |
| --- | --- |
| Move or resize | Drag the source or a corner |
| Bypass snapping | Hold Alt while dragging |
| Fine positioning | Arrow keys, or Shift + arrow for 10 pixels |
| Cancel a drag | Escape |
| Undo the last scene edit | Ctrl + Z |
| Add image overlays | Drop image files onto the canvas |
| Stop output and reopen the editor | Ctrl + Shift + F12, if available |

Select a text layer to pick a swatch, custom color or hex value. The optional outline improves contrast. Text redraws at higher resolution after you release a resize handle.

## Tray and troubleshooting

- With **Keep sharing in the tray** enabled, close the editor with **X**. Double-click its notification-area icon to reopen it. Right-click for **Stop sharing** or **Quit**. Minimize currently uses the taskbar.
- If the preview is unavailable, verify the OBS path and version, then try **Retry preview**. Stop sharing before changing the canvas shape.
- This beta has a known Direct3D 11 crash during use. If the editor disappears, check the tray and Task Manager before reopening. Verify the extra display has disappeared in Windows Display Settings.
- The virtual display uses the closest supported output mode. Discord controls the final stream resolution and frame rate.
- Scenes, settings and diagnostic logs live under `%LOCALAPPDATA%\VirtualShare`. Review logs for private window titles and paths before posting them.

## Build from source

Use Windows x64 and the .NET 9 SDK. Run `dotnet build SharePrototype.csproj` and then `dotnet run --project SharePrototype.csproj`. To produce the single-file EXE and checksum, run `.\Publish-Release.ps1`. The script runs the self-tests before writing the checksum.

## License

[GPL-2.0-or-later](LICENSE). See [third-party notices](THIRD-PARTY-NOTICES.md). This is an independent project, unaffiliated with Discord or OBS Studio.
