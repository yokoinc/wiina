; Installeur de wiina (Inno Setup 6). Lancer build.ps1, qui prépare dist\app puis compile ce script.
#define AppName "wiina"
#define AppExe "wiina.exe"
#define AppVersion GetVersionNumbersString("..\dist\app\wiina.exe")
; Mêmes formats que Settings\FileAssociation.cs
#define Extensions "mp4 mkv avi mov webm flv wmv m4v ts mpg mpeg mp3 flac wav ogg m4a opus aac iso m3u m3u8 pls "

[Setup]
; Ne jamais changer AppId : c'est lui qui permet aux versions suivantes de remplacer celle-ci.
AppId={{6E0B5B0C-4C1E-4C39-9B63-7B1B0B6F2A51}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
; Installation pour l'utilisateur seul : pas besoin de droits administrateur.
PrivilegesRequired=lowest
ShowLanguageDialog=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
SetupIconFile=..\src\IinaWindows\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir=..\dist
OutputBaseFilename=wiina-{#AppVersion}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes

[Languages]
; Suit la langue de Windows ; la première sert pour toutes les autres.
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.OpenWith=Offer wiina in "Open with" for videos, music and playlists
fr.OpenWith=Proposer wiina dans « Ouvrir avec » pour les vidéos, la musique et les playlists
en.MediaFile=wiina media file
fr.MediaFile=Fichier média wiina
en.AppDescription=Video and audio player based on mpv
fr.AppDescription=Lecteur vidéo et audio basé sur mpv
en.ChooseDefault=Choose wiina as default player (opens Windows settings)
fr.ChooseDefault=Choisir wiina comme lecteur par défaut (ouvre les paramètres Windows)

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked
Name: "openwith"; Description: "{cm:OpenWith}"

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Équivalent de FileAssociation.Register() ; retiré à la désinstallation.
Root: HKCU; Subkey: "Software\Classes\wiina.Media"; ValueType: string; ValueData: "{cm:MediaFile}"; Flags: uninsdeletekey; Tasks: openwith
Root: HKCU; Subkey: "Software\Classes\wiina.Media\DefaultIcon"; ValueType: string; ValueData: """{app}\{#AppExe}"",0"; Tasks: openwith
Root: HKCU; Subkey: "Software\Classes\wiina.Media\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: openwith
Root: HKCU; Subkey: "Software\Classes\Applications\{#AppExe}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Flags: uninsdeletekey; Tasks: openwith
Root: HKCU; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: openwith
Root: HKCU; Subkey: "Software\wiina"; Flags: uninsdeletekey; Tasks: openwith
Root: HKCU; Subkey: "Software\wiina\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"; Tasks: openwith
Root: HKCU; Subkey: "Software\wiina\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "{cm:AppDescription}"; Tasks: openwith
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#AppName}"; ValueData: "Software\wiina\Capabilities"; Flags: uninsdeletevalue; Tasks: openwith
#sub EmitExtension
  #define Ext "." + Copy(Rest, 1, Pos(" ", Rest) - 1)
  #expr Rest = Copy(Rest, Pos(" ", Rest) + 1)
Root: HKCU; Subkey: "Software\Classes\{#Ext}\OpenWithProgids"; ValueType: string; ValueName: "wiina.Media"; ValueData: ""; Flags: uninsdeletevalue; Tasks: openwith
Root: HKCU; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: "{#Ext}"; ValueData: ""; Tasks: openwith
Root: HKCU; Subkey: "Software\wiina\Capabilities\FileAssociations"; ValueType: string; ValueName: "{#Ext}"; ValueData: "wiina.Media"; Tasks: openwith
#endsub
#define Rest Extensions
#for {0; Rest != ""; 0} EmitExtension

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Windows réserve ce choix à l'utilisateur : on ne peut qu'ouvrir la page de wiina.
Filename: "ms-settings:defaultapps?registeredAppUser={#AppName}"; Description: "{cm:ChooseDefault}"; Flags: shellexec nowait postinstall skipifsilent; Tasks: openwith; Check: IsFirstInstall

[Code]
// Une mise à jour ne repose pas la question du lecteur par défaut.
function IsFirstInstall: Boolean;
begin
  Result := WizardForm.PrevAppDir = '';
end;
