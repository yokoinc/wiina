[English](README.md) | Français

# wiina

Un lecteur vidéo pour Windows, inspiré d'[IINA](https://github.com/iina/iina) sur macOS.
La lecture est assurée par [mpv](https://mpv.io), comme dans IINA. L'interface est écrite de zéro en C# et WPF.

![wiina en lecture, avec la playlist ouverte](docs/window.png)

| Plein écran | Préférences |
|---|---|
| ![Plein écran, avec la barre de contrôle sur la vidéo](docs/fullscreen.png) | ![Fenêtre des préférences](docs/preferences.png) |

wiina est tout jeune (version 0.0.0.3) et n'est pas affilié aux projets IINA et mpv.

## Fonctions

- Fichiers locaux, playlists (M3U, PLS) et DVD avec leurs menus.
- Playlist, chapitres, pistes audio et sous-titres, aperçus sur la barre de progression, mode PiP, plein écran.
- Images calées sur le balayage de l'écran, pour une lecture sans à-coups.
- Films HDR convertis pour un écran normal par la carte graphique. Vulkan est nécessaire ; sinon, les zones très claires sont brûlées.
- Musique avec pochette, titre et artiste, et un mini-lecteur.
- Touches multimédia du clavier et du casque, titre en cours affiché par Windows, et choix de la sortie audio.
- En option : mode audio exclusif (WASAPI), et effet d'un plugin VST® 3 appliqué au son, pour corriger un casque.
- Reprise de chaque vidéo là où on l'a quittée, et épisode suivant du même dossier lancé automatiquement.
- Clair ou sombre, selon Windows.
- Principaux raccourcis clavier de mpv, modifiables dans les préférences. Usage avancé : un `input.conf` au format mpv,
  placé dans `%APPDATA%\IINA-Windows`, les remplace tous, y compris ceux des préférences.
- Français et anglais. Un seul fichier suffit pour ajouter une langue : voir [TRANSLATING.md](TRANSLATING.md) (en anglais).

## Compiler

Il faut :

- Windows 10 (1809 ou plus récent) ou Windows 11, en 64 bits (x64) ;
- le [SDK .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0), version x64 ;
- `libmpv-2.dll`, la version Windows 64 bits de libmpv, par exemple dans les
  [builds de shinchiro](https://sourceforge.net/projects/mpv-player-windows/files/libmpv/) (`mpv-dev-x86_64-…7z` ; les fichiers `-v3-` demandent un processeur avec AVX2).

Puis, dans PowerShell, depuis le dossier du projet :

```powershell
dotnet build src\IinaWindows -c Release
Copy-Item "C:\chemin\vers\libmpv-2.dll" src\IinaWindows\bin\Release\net8.0-windows\
.\src\IinaWindows\bin\Release\net8.0-windows\wiina.exe
```

Pour les plugins VST3, en option : il faut aussi git, et Visual Studio ou ses Build Tools avec « Développement Desktop en C++ ».
Le premier lancement télécharge le kit VST3 de Steinberg. Sans `wiina-vst.exe`, l'option n'apparaît pas dans les préférences.

```powershell
powershell -ExecutionPolicy Bypass -File src\VstHost\build.ps1
Copy-Item publish\wiina-vst.exe src\IinaWindows\bin\Release\net8.0-windows\
```

### Installeur

Installer [Inno Setup 6](https://jrsoftware.org/isdl.php) (pas la 7 ; ou lancer `winget install JRSoftware.InnoSetup`), mettre `libmpv-2.dll` dans un dossier `publish` à la racine du projet, puis lancer :

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

On obtient `dist\wiina-<version>-setup.exe`, .NET et `wiina-vst.exe` compris (il faut donc git et les outils C++ ci-dessus). La version se change à un seul endroit : `<Version>` dans `IinaWindows.csproj`.

## Où trouver quoi

| Chemin | Contenu |
|---|---|
| `src/IinaWindows/MainWindow.*` | Fenêtre, barre de contrôle, messages à l'écran et filtres d'image |
| `src/IinaWindows/Mpv` | Liaison avec libmpv, affichage des images, pistes et chapitres |
| `src/IinaWindows/Playlist` | Playlist, fichiers de playlist, épisode suivant, fichiers récents |
| `src/IinaWindows/Input` | Raccourcis clavier et `input.conf` |
| `src/IinaWindows/Interop` | Fonctions de Windows : thème, balayage de l'écran, veille, instance unique |
| `src/IinaWindows/Localization` | Langues |
| `src/VstHost` | `wiina-vst.exe`, le programme à part qui ouvre les plugins VST3 et mesure leur effet |
| `installer`, `tools` | Installeur, et contrôle des traductions |

wiina garde ses réglages, les fichiers récents et ses journaux dans `%APPDATA%\IINA-Windows`.

## Participer

Traduire est le plus simple pour aider : [TRANSLATING.md](TRANSLATING.md) explique comment.
Les commentaires du code sont en français ; tickets et propositions sont bienvenus en français ou en anglais.

En cas de problème, joindre `mpv.log` (lecture) et, s'il existe, `erreurs.log` (plantages), dans `%APPDATA%\IINA-Windows`.
Copier `mpv.log` avant de relancer wiina : il est réécrit à chaque lancement.
Les relire avant : ils peuvent contenir le nom et le dossier de vos fichiers, et votre nom d'utilisateur Windows.

## Licence

Copyright © 2026 yokoinc. [GNU GPL v3](LICENSE), comme IINA. L'installeur contient aussi mpv, .NET et du code du kit VST3, sous leurs propres licences : voir [THIRD-PARTY.md](THIRD-PARTY.md).
