# Windows packaging

Run `.\scripts\Publish-Release.ps1` from a Windows checkout with the .NET 9 SDK. The release assets are `dist\release\VirtualShare-win-x64.exe` and its matching `.sha256` file. Upload only these files. The .NET runtime is included. Setup locates or downloads the capture libraries. The display driver and Microsoft Visual C++ runtime are offered in setup.

The older Package.ps1 script is an experimental local packaging workflow. It is not used for GitHub releases. Its bundled native library distribution needs a separate dependency and source review.


