; Inno Setup script for CPU Boost Switch
; Microsoft Store Partner Center (EXE): set isSilentInstall=false and
; installerParameters=/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
; Put this file next to the "dist" folder (the one with CPUBoostSwitch.exe),
; Keep cpu_boost.ico in the same folder too (it is used as the installer icon).
; Open this file in Inno Setup and press F9 (Build -> Compile).
; The finished installer will appear in the "Output" folder.
;
; The version can be passed from the command line (the release workflow does this):
;   ISCC.exe /DAppVer=3.1.0 CPUBoostSwitch.iss
#ifndef AppVer
  #define AppVer "3.1.0"
#endif

[Setup]
; Unique ID of the app. Do not change it between versions.
; The in-app updater uses it to tell an installed copy from a portable one.
AppId={{28BE444C-0627-4B82-9A7D-F12A50F1FAB5}
AppName=CPU Boost Switch
AppVersion={#AppVer}
VersionInfoVersion={#AppVer}
AppPublisher=CPU Boost Switch
DefaultDirName={autopf}\CPU Boost Switch
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\CPUBoostSwitch.exe
SetupIconFile=cpu_boost.ico
OutputDir=Output
OutputBaseFilename=CPUBoostSwitch_Setup_{#AppVer}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=auto
; The app itself needs admin rights, so the installer asks for them too
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Same name as the single-instance mutex in App.xaml.cs: setup and uninstall
; ask to close a running CPU Boost Switch instead of failing to replace the exe.
AppMutex=CPUBoostSwitch_SingleInstance

[Languages]
; If the compiler complains about Russian.isl, just delete the "russian" line
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "dist\CPUBoostSwitch.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\CPU Boost Switch"; Filename: "{app}\CPUBoostSwitch.exe"
Name: "{autodesktop}\CPU Boost Switch"; Filename: "{app}\CPUBoostSwitch.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\CPUBoostSwitch.exe"; Description: "{cm:LaunchProgram,CPU Boost Switch}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""CPU Boost Switch - Apply profile"""; Flags: runhidden; RunOnceId: "DeleteApplyProfileTask"
