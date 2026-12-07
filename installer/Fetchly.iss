; Inno Setup script for Vexrin. Build with scripts\build-installer.ps1.
#ifndef AppVersion
  #define AppVersion "0.9"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts"
#endif

[Setup]
AppId={{6F3C2A58-91B4-4E7D-A0C5-3B8E1D27F4A9}
AppName=Vexrin
AppVersion={#AppVersion}
AppVerName=Vexrin {#AppVersion}
AppPublisher=Vexrin
DefaultDirName={autopf}\Vexrin
DefaultGroupName=Vexrin
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\DownloadManager.App\Assets\app.ico
UninstallDisplayIcon={app}\Vexrin.exe
UninstallDisplayName=Vexrin
OutputDir={#SourceDir}\installer
OutputBaseFilename=Vexrin-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; Flags: unchecked
Name: "browserintegration"; Description: "Set up Vexrin in your default Chromium browser"; Flags: checkedonce

[Files]
Source: "{#SourceDir}\Vexrin.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Vexrin.NativeHost.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\extension\*"; DestDir: "{app}\extension"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\scripts\register-native-host.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\scripts\setup-browser-extension.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
; Edge external-extension registration.
Root: HKLM; Subkey: "Software\Microsoft\Edge\Extensions\cbafdifjimnbobpngmfljjlhnaklfkpe"; ValueType: string; ValueName: "update_url"; ValueData: "https://edge.microsoft.com/extensionwebstorebase/v1/crx"; Flags: uninsdeletekey

[Icons]
Name: "{group}\Vexrin"; Filename: "{app}\Vexrin.exe"
Name: "{group}\Vexrin browser extension folder"; Filename: "{app}\extension"
Name: "{group}\Uninstall Vexrin"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Vexrin"; Filename: "{app}\Vexrin.exe"; Tasks: desktopicon

[Run]
; Remove the per-user registration written by installers before 0.9 (as the user who is installing), then register
; the native host machine-wide (HKLM, manifest in {app}). Machine scope works for every Windows account, and the
; uninstaller can remove it whichever administrator account confirms the uninstall.
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\register-native-host.ps1"" -Scope User -Uninstall"; \
  Flags: runhidden runasoriginaluser; StatusMsg: "Connecting Vexrin to Chrome, Edge and Brave..."
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\register-native-host.ps1"" -Scope Machine -HostPath ""{app}\Vexrin.NativeHost.exe"""; \
  Flags: runhidden; StatusMsg: "Connecting Vexrin to Chrome, Edge and Brave..."
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup-browser-extension.ps1"" -ExtensionPath ""{app}\extension"""; \
  Flags: postinstall; Tasks: browserintegration; StatusMsg: "Opening browser extension setup..."
Filename: "{app}\Vexrin.exe"; Description: "Launch Vexrin"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\register-native-host.ps1"" -Scope Machine -HostPath ""{app}\Vexrin.NativeHost.exe"" -Uninstall"; \
  Flags: runhidden; RunOnceId: "UnregisterNativeHost"

[UninstallDelete]
Type: files; Name: "{app}\com.fetchly.nativehost.json"

[Code]
procedure StopVexrin();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Vexrin.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Vexrin.NativeHost.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopVexrin();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopVexrin();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    // Remove Start with Windows if the user had turned it on. Downloads and settings in %LocalAppData%\Vexrin are kept.
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Vexrin');
end;
