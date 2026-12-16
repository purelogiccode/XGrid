; XGrid Windows installer template.
;
; Built by scripts/package.ps1 with:
;   /DVersion=<version> /DRid=<win-rid> /DArch=<x64os|arm64>
;   /DSourceDir=<published frontend directory> /DOutputDir=<dist>
;
; The installer is per-user: it needs no elevation and writes only below the
; user's local application-data folder. User data (settings, firmware, HDD,
; screenshots) is never removed by the uninstaller.

#ifndef Version
  #define Version "0.2.0"
#endif
#ifndef Rid
  #define Rid "win-x64"
#endif
#ifndef Arch
  #define Arch "x64os"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\frontend\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{21FCA5AE-A0F8-443B-9DDB-F01C164B1CE6}
AppName=XGrid
AppVersion={#Version}
AppVerName=XGrid {#Version}
AppPublisher=XGrid
AppPublisherURL=https://github.com/purelogiccode/XGrid
AppSupportURL=https://github.com/purelogiccode/XGrid/issues
AppUpdatesURL=https://github.com/purelogiccode/XGrid/releases
DefaultDirName={localappdata}\Programs\XGrid
DefaultGroupName=XGrid
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=XGrid-Setup-{#Rid}
SetupIconFile=..\assets\icon.ico
UninstallDisplayIcon={app}\XGrid.exe
UninstallDisplayName=XGrid
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed={#Arch}
ArchitecturesInstallIn64BitMode={#Arch}
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
VersionInfoVersion={#Version}.0
VersionInfoProductName=XGrid
VersionInfoDescription=XGrid installer
VersionInfoCompany=XGrid
LicenseFile={#SourceDir}\COPYING

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\XGrid"; Filename: "{app}\XGrid.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\XGrid"; Filename: "{app}\XGrid.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\XGrid.exe"; Description: "Launch XGrid"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
