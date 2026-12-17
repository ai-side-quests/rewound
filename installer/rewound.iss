; Rewound's installer (SPEC §3). Build it with installer\build.ps1, which publishes the app and passes the version.
; For all users (asks for admin): installs to Program Files\Rewound. A fixed AppId makes new versions upgrade in
; place. Starting with Windows stays per person (each user's tray-mode setting and HKCU Run value), so anything that
; touches it runs as the person who started setup, not the admin account. The data folder (Documents\Rewound) and
; settings (%AppData%\Rewound) are never touched, on install or uninstall.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\app"
#endif
#define AppId "2C51540B-C080-4D78-BAF8-31C79E1C28DD"
#define RepoUrl "https://github.com/ai-side-quests/rewound"

[Setup]
AppId={{{#AppId}}
AppName=Rewound
AppVersion={#AppVersion}
AppVerName=Rewound {#AppVersion}
AppPublisher=Rewound
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
PrivilegesRequired=admin
; The [Code] below reads and clears the installing person's start-with-Windows value on purpose.
UsedUserAreasWarning=no
DefaultDirName={autopf}\Rewound
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
SetupIconFile=..\src\Rewound.App\Assets\rewound.ico
UninstallDisplayIcon={app}\Rewound.exe
UninstallDisplayName=Rewound
OutputDir=Output
OutputBaseFilename=Rewound-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
; Rewound holds this while it runs (App.RunningMutex): setup and the uninstaller ask for it to be closed first.
AppMutex=Rewound-App-Running
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Rewound"; Filename: "{app}\Rewound.exe"; Comment: "Your year in music, from your own iPhone and iTunes library"

[Run]
Filename: "{app}\Rewound.exe"; Description: "Open Rewound now"; Flags: postinstall nowait skipifsilent runasoriginaluser
; Rewound's updater runs setup with /SILENT after closing itself: open it again, on its Changelog.
Filename: "{app}\Rewound.exe"; Parameters: "--updated"; Flags: nowait runasoriginaluser; Check: WizardSilent

[UninstallDelete]
; WebView2's cache for the Rewind pages. Only a cache: the data folder and settings stay.
Type: filesandordirs; Name: "{localappdata}\Rewound\WebView2"
Type: dirifempty; Name: "{localappdata}\Rewound"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppId}}_is1';

var
  TrayCheck: TNewCheckBox;

{ The last page's "start with Windows" checkbox. On by default for a new install; on an upgrade it shows whether
  Rewound starts with Windows now. }
procedure InitializeWizard;
begin
  TrayCheck := TNewCheckBox.Create(WizardForm);
  TrayCheck.Parent := WizardForm.FinishedPage;
  TrayCheck.Caption := 'Run Rewound in the system tray when Windows starts';
  TrayCheck.Checked := (not RegKeyExists(HKLM, UninstallKey)) or RegValueExists(HKCU, RunKey, 'Rewound');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
  begin
    TrayCheck.Left := WizardForm.RunList.Left;
    TrayCheck.Width := WizardForm.RunList.Width;
    TrayCheck.Height := ScaleY(20);
    TrayCheck.Top := WizardForm.RunList.Top;
    WizardForm.RunList.Top := TrayCheck.Top + TrayCheck.Height + ScaleY(8);
  end;
end;

{ Rewound sets tray mode itself (the setting and the Run value), the same way its Settings switch does. This runs
  before "Open Rewound now", so a fresh start already has the tray icon. }
function NextButtonClick(CurPageID: Integer): Boolean;
var
  Code: Integer;
begin
  Result := True;
  if CurPageID = wpFinished then
  begin
    { As the person who started setup: their settings and their Run value, not the admin account's. }
    if TrayCheck.Checked then
      ExecAsOriginalUser(ExpandConstant('{app}\Rewound.exe'), '--tray-mode on', '', SW_HIDE, ewWaitUntilTerminated, Code)
    else if RegValueExists(HKCU, RunKey, 'Rewound') then
      ExecAsOriginalUser(ExpandConstant('{app}\Rewound.exe'), '--tray-mode off', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;

{ Uninstalling: stop starting with Windows, if the Run value points at this copy. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, RunKey, 'Rewound', Value) and
       (Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Value)) > 0) then
      RegDeleteValue(HKCU, RunKey, 'Rewound');
end;
