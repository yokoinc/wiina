# Third-party components

wiina itself is © 2026 yokoinc, under the [GNU GPL v3](LICENSE). This repository holds no third-party code. The default keyboard shortcuts follow mpv's.
The installer also contains the components below.

## mpv (`libmpv-2.dll`)

mpv itself is under the GNU GPL, version 2 or later. This build also contains FFmpeg with its GPLv3 option, and OpenSSL, so
`libmpv-2.dll` as a whole is under the GNU GPL, version 3 or later. All these license texts are installed with wiina, in `licences`.

| | Version | Source code |
|---|---|---|
| mpv | v0.42.0-269-gafd386480 | <https://github.com/mpv-player/mpv>, commit `afd386480` |
| FFmpeg, inside libmpv | N-129782-ga08586ab6 | <https://github.com/FFmpeg/FFmpeg>, commit `a08586ab6` |
| Build scripts, which list every other library inside libmpv | release 20261210, commit `75033c1` | <https://github.com/shinchiro/mpv-winbuild-cmake/tree/20261210> |

Anyone who shares an installer built with another `libmpv-2.dll` should update this table: the GPL asks for the matching source code.

## .NET 8 (runtime and Windows Desktop)

MIT license, © .NET Foundation and Contributors. Source code: <https://github.com/dotnet/runtime>, <https://github.com/dotnet/wpf>, <https://github.com/dotnet/winforms>.
The MIT license and the third-party notices are installed with wiina, in `licences`.

Four Windows files of .NET are under Microsoft terms instead, which apply to anyone who uses or shares them
([Microsoft's list](https://github.com/dotnet/core/blob/main/license-information-windows.md)):

- `PresentationNative_cor3.dll`, `vcruntime140_cor3.dll` and `wpfgfx_cor3.dll`: [.NET Library License](https://dotnet.microsoft.com/dotnet_library_license.htm);
- `D3DCompiler_47_cor3.dll`: [Windows SDK License](https://learn.microsoft.com/legal/windows-sdk/license).

## VST 3 SDK (inside `wiina-vst.exe`)

MIT license, © 2026 Steinberg Media Technologies GmbH. Version v3.8.1_build_84, source code: <https://github.com/steinbergmedia/vst3sdk/tree/v3.8.1_build_84>.
The license text is installed with wiina, in `licences`. No plugin is included.

## Names

VST is a registered trademark of Steinberg Media Technologies GmbH. beyerdynamic and HEADPHONE LAB belong to beyerdynamic.
IINA, mpv, FFmpeg, Windows and .NET belong to their respective owners. wiina is an unofficial project.
