# Third-party components

Virtual Share's capture integration uses libobs and selected OBS Studio plugins from OBS Studio 32.0.1. OBS Studio is licensed under GPL-2.0-or-later. A distribution containing this linked application must use compatible GPL terms and include the applicable license and complete corresponding source arrangements. Virtual Share's own source in a linked distribution is offered under GPL-2.0-or-later.

- OBS Studio source and notices: https://github.com/obsproject/obs-studio/tree/32.0.1
- OBS license: https://github.com/obsproject/obs-studio/blob/32.0.1/COPYING
- Virtual Display Driver 26.12.3, MIT: https://github.com/VirtualDrivers/Virtual-Display-Driver/tree/26.12.3
- Microsoft .NET 9, associated licenses and third-party notices: included by the self-contained publish where applicable; https://github.com/dotnet/runtime
- Microsoft Visual C++ Redistributable: distributed as Microsoft's signed installer, subject to its redistribution terms. It is not licensed under the application's GPL.

The native OBS dependency folder can contain additional libraries with their own licenses. The packaging script prepares an internal development build; completing the matching dependency source and license inventory is required before public redistribution. See PACKAGING.md.

The GitHub EXE includes .NET. Its [runtime license](../licenses/dotnet-LICENSE.txt), [Windows Desktop license](../licenses/WindowsDesktop-LICENSE.txt) and [third-party notices](../licenses/dotnet-NOTICES.txt) are included in this repository. OBS, the driver and the Visual C++ installer are separate downloads.

