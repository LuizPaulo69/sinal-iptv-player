; Instalador do Sinal IPTV Player (Inno Setup 6).
; Quem gera é o tools\empacotar.ps1, que passa a versão e a pasta do programa já publicado.
; Instala só para a pessoa (sem pedir administrador), em %LOCALAPPDATA%\Programs\Sinal IPTV Player.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artefatos\Sinal IPTV Player"
#endif
#ifndef OutputDir
  #define OutputDir "..\artefatos"
#endif

#define AppName "Sinal IPTV Player"
#define AppExe "IptvPlayer.exe"
#define AppUrl "https://github.com/LuizPaulo69/sinal-iptv-player"

[Setup]
; Nunca muda: é por ele que o Windows sabe que uma versão nova substitui a anterior.
AppId={{DB70E66B-B363-462F-826D-CEA9E4083D97}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
OutputDir={#OutputDir}
OutputBaseFilename=SinalIPTVPlayer-{#AppVersion}-instalador-win-x64
SetupIconFile=..\src\IptvPlayer.App\Assets\sinal.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoDescription=Instalador do {#AppName}

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; Uma versão nova troca a pasta do VLC inteira, para não sobrar módulo de uma versão antiga.
Type: filesandordirs; Name: "{app}\libvlc"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
