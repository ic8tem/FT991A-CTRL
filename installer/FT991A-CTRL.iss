; Installer di FT991A-CTRL (Inno Setup 6).
; Compilato dalla GitHub Action dopo il publish single-file:
;   iscc /DAppVersion=0.3.0 /DSourceDir=..\publish /DOutputDir=..\dist installer\FT991A-CTRL.iss
; Le impostazioni e i log in %AppData%\FT991A-CTRL non vengono toccati né all'aggiornamento né alla disinstallazione.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "FT991A-CTRL"
#define AppExe  "FT991A-CTRL.exe"

[Setup]
; AppId fisso: le versioni successive si installano sopra la precedente.
AppId={{C6E6FFA1-223F-433F-B076-667645036BBE}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=IC8TEM
AppPublisherURL=https://github.com/ic8tem/FT991A-CTRL
AppSupportURL=https://github.com/ic8tem/FT991A-CTRL/issues
AppUpdatesURL=https://github.com/ic8tem/FT991A-CTRL/releases
AppCopyright=Copyright (C) 2026 IC8TEM · GPL-3.0-or-later
VersionInfoVersion={#AppVersion}
; Di default per il solo utente (niente amministratore); il dialogo permette di installare per tutti.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\src\FT991A.Ctrl\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} {#AppVersion}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Il programma usa un mutex di istanza unica: l'installer chiede di chiuderlo se è aperto.
AppMutex=Local\FT991A-CTRL.single-instance
CloseApplications=yes
OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-v{#AppVersion}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
