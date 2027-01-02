English | [Français](README.fr.md)

# wiina

A video player for Windows, inspired by [IINA](https://github.com/iina/iina) on macOS.
Playback is handled by [mpv](https://mpv.io), as in IINA. The interface is written from scratch in C# and WPF.

![wiina playing a video, with the playlist open](docs/window.png)

| Full screen | Preferences |
|---|---|
| ![Full screen, with the control bar over the video](docs/fullscreen.png) | ![Preferences window](docs/preferences.png) |

wiina is young (version 0.0.0.3) and is not affiliated with the IINA or mpv projects.

## Features

- Local files, playlists (M3U, PLS) and DVDs with their menus.
- Playlist, chapters, audio and subtitle tracks, previews over the seek bar, picture-in-picture, full screen.
- Frames timed to the screen refresh, for smooth playback.
- HDR films converted for a normal screen by the graphics card. This needs Vulkan; without it, very bright areas are blown out.
- Music with its cover, title and artist, and a mini player.
- Media keys on the keyboard and headset, current title shown by Windows, and choice of the audio output.
- Optional: exclusive audio mode (WASAPI), and the effect of a VST® 3 plugin applied to the sound, for headphone correction.
- Remembers where each video stopped, and continues with the next episode in the folder.
- Light or dark, following Windows.
- mpv's main keyboard shortcuts, which you can change in the preferences. For advanced use, an mpv-style `input.conf`
  in `%APPDATA%\IINA-Windows` replaces all of them, including those set in the preferences.
- English and French. Adding a language takes one file: see [TRANSLATING.md](TRANSLATING.md).

## Building

You need:

- Windows 10 (1809 or later) or Windows 11, 64-bit (x64);
- the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), x64 version;
- `libmpv-2.dll`, the 64-bit Windows build of libmpv, for example from the
  [builds by shinchiro](https://sourceforge.net/projects/mpv-player-windows/files/libmpv/) (`mpv-dev-x86_64-…7z`; the `-v3-` files need a processor with AVX2).

Then, in PowerShell, from the project folder:

```powershell
dotnet build src\IinaWindows -c Release
Copy-Item "C:\path\to\libmpv-2.dll" src\IinaWindows\bin\Release\net8.0-windows\
.\src\IinaWindows\bin\Release\net8.0-windows\wiina.exe
```

For VST3 plugins, which are optional, you also need git, and Visual Studio or its Build Tools with "Desktop development with C++".
The first run downloads Steinberg's VST3 SDK. Without `wiina-vst.exe`, the option does not appear in the preferences.

```powershell
powershell -ExecutionPolicy Bypass -File src\VstHost\build.ps1
Copy-Item publish\wiina-vst.exe src\IinaWindows\bin\Release\net8.0-windows\
```

### Installer

Install [Inno Setup 6](https://jrsoftware.org/isdl.php) (not 7; or run `winget install JRSoftware.InnoSetup`), put `libmpv-2.dll` in a folder named `publish` at the root of the project, then run:

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

This makes `dist\wiina-<version>-setup.exe`, with .NET and `wiina-vst.exe` included (so git and the C++ tools above are needed). The version is set in one place: `<Version>` in `IinaWindows.csproj`.

## Where things are

| Path | What it holds |
|---|---|
| `src/IinaWindows/MainWindow.*` | The window, control bar, on-screen messages and picture filters |
| `src/IinaWindows/Mpv` | libmpv bindings, frame rendering, tracks and chapters |
| `src/IinaWindows/Playlist` | Playlist, playlist files, next episode, recent files |
| `src/IinaWindows/Input` | Keyboard shortcuts and `input.conf` |
| `src/IinaWindows/Interop` | Windows features: theme, screen refresh, sleep, single instance |
| `src/IinaWindows/Localization` | Languages |
| `src/VstHost` | `wiina-vst.exe`, the separate program that opens VST3 plugins and measures their effect |
| `installer`, `tools` | Installer, and the translation check |

wiina keeps its settings, recent files and logs in `%APPDATA%\IINA-Windows`.

## Contributing

Translations are the easiest way to help: [TRANSLATING.md](TRANSLATING.md) explains how.
Comments in the code are in French; issues and pull requests are welcome in English or French.

When something goes wrong, please attach `mpv.log` (playback) and, if it exists, `erreurs.log` (crashes), both in `%APPDATA%\IINA-Windows`.
Copy `mpv.log` before starting wiina again: it is rewritten each time.
Read them first: they can contain the names and folders of your files, and your Windows user name.

## License

Copyright © 2026 yokoinc. [GNU GPL v3](LICENSE), like IINA. The installer also contains mpv, .NET and code from the VST3 SDK, under their own licenses: see [THIRD-PARTY.md](THIRD-PARTY.md).
