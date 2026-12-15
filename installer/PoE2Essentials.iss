; Inno Setup 6 script for PoE 2 Essentials.  Build with:  ISCC.exe /DMyAppVersion=0.3.0 installer\PoE2Essentials.iss
; Expects the published app in ..\publish (see build\publish.ps1). The output name PoE2Essentials-Setup-<version>.exe is what the app's own
; update check looks for in a GitHub release (see Services/AppInfo.cs, InstallerPattern).
#ifndef MyAppVersion
  #define MyAppVersion "0.3.0"
#endif
#define MyAppName "PoE 2 Essentials"
#define MyExe "PoE2Essentials.exe"

[Setup]
; Never change this GUID: it is how Windows recognises an earlier install when updating.
AppId={{9F2A7C54-6B1E-4D0A-8E3C-5A41D7B0C2E1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppName}
DefaultDirName={autopf}\PoE2Essentials
DefaultGroupName={#MyAppName}
; Installs for the current user by default (no administrator prompt); the user can choose "for all users" in the first dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=PoE2Essentials-Setup-{#MyAppVersion}
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#MyExe}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
DisableProgramGroupPage=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyExe}"; Description: "Start {#MyAppName}"; Flags: nowait postinstall skipifsilent
; A silent install is what the app's own "Update" button runs; start the new version again when it finishes.
Filename: "{app}\{#MyExe}"; Flags: nowait runasoriginaluser; Check: WizardSilent

; The app's settings, logs and downloaded data live in %LOCALAPPDATA%\PoE2Essentials and are left in place when uninstalling,
; so a reinstall keeps them. Delete that folder by hand for a complete removal.

[Code]
// The app shows websites with Microsoft's WebView2 runtime. Windows 11 has it; Windows 10 usually does. If it is missing, download
// Microsoft's own bootstrapper (an official, signed Microsoft installer) and run it quietly.
const WebView2Guid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function WebView2Installed: Boolean;
var v: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2Guid, 'pv', v) then Result := (v <> '') and (v <> '0.0.0.0');
  if (not Result) and RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\' + WebView2Guid, 'pv', v) then Result := (v <> '') and (v <> '0.0.0.0');
end;

var DownloadPage: TDownloadWizardPage;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and (not WebView2Installed) then
  begin
    DownloadPage.Clear;
    DownloadPage.Add('https://go.microsoft.com/fwlink/p/?LinkId=2124703', 'MicrosoftEdgeWebview2Setup.exe', '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
      except
        if not DownloadPage.AbortedByUser then
          SuppressibleMsgBox('The WebView2 runtime could not be downloaded: ' + GetExceptionMessage + #13#10 +
            'You can install it from https://developer.microsoft.com/microsoft-edge/webview2/ and run this setup again.', mbCriticalError, MB_OK, IDOK);
        Result := False;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var ResultCode: Integer;
begin
  if (CurStep = ssPostInstall) and (not WebView2Installed) and FileExists(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe')) then
    Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '', SW_SHOW, ewWaitUntilTerminated, ResultCode);
end;
