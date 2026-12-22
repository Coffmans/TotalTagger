; Built by build.ps1, which passes Version, Files and Output.

[Setup]
AppId={{6E0B6B0F-5A1C-4B0E-9C39-3C1B8E0F7A52}
AppName=TotalTagger
AppVersion={#Version}
AppVerName=TotalTagger {#Version}
AppPublisherURL=https://github.com/Coffmans/TotalTagger
; For the current user only, so no administrator rights are needed.
PrivilegesRequired=lowest
DefaultDirName={autopf}\TotalTagger
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
SetupIconFile=..\src\TotalTagger\Assets\icon.ico
UninstallDisplayIcon={app}\TotalTagger.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
OutputDir={#Output}
OutputBaseFilename=TotalTagger-{#Version}-setup

[Tasks]
Name: desktopicon; Description: "Put a shortcut on the desktop"; Flags: unchecked

[InstallDelete]
; An older version can have files that this one does not.
Type: filesandordirs; Name: "{app}\libvlc"

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\TotalTagger"; Filename: "{app}\TotalTagger.exe"
Name: "{autodesktop}\TotalTagger"; Filename: "{app}\TotalTagger.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\TotalTagger.exe"; Description: "Start TotalTagger"; Flags: nowait postinstall skipifsilent
