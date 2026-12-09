; OpenTaskbar installer — build with: ISCC.exe installer\OpenTaskbar.iss
; Expects the self-contained build in dist\app (see README).

#define AppName "OpenTaskbar"
#define AppVer "1.3.0"
#define AppExe "OpenTaskbar.exe"
#define HasArabic FileExists(AddBackslash(CompilerPath) + "Languages\Arabic.isl")

[Setup]
AppId={{8F2A6C1E-5B7D-4E3A-9C41-0D2E7B6A9F13}
AppName={#AppName}
AppVersion={#AppVer}
AppVerName={#AppName} {#AppVer}
AppPublisher={#AppName}
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename={#AppName}-Setup-{#AppVer}
SetupIconFile=..\src\OpenTaskbar\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.18362
CloseApplications=no

[Languages]
#if HasArabic
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
#endif
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
#if HasArabic
ar.StartupTask=تشغيل OpenTaskbar تلقائياً مع بدء ويندوز
ar.LaunchNow=تشغيل OpenTaskbar الآن
#endif
en.StartupTask=Start OpenTaskbar automatically with Windows
en.LaunchNow=Launch OpenTaskbar now

[Tasks]
Name: "startup"; Description: "{cm:StartupTask}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\dist\app\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\OpenTaskbar\Assets\Fonts\OFL.txt"; DestDir: "{app}"; DestName: "Cairo-Font-License.txt"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
; the configuration this installer was built with — used as the starting point on first run
Source: "..\dist\defaults.json"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; the app owns its "launch at sign-in" setting, so ask it to switch it on
Filename: "{app}\{#AppExe}"; Parameters: "--set-startup on"; Tasks: startup; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent

[Code]
// Close a running copy gracefully (it restores the Windows taskbar) before files are replaced.
procedure QuitRunningApp(const Exe: String);
var
  Code, I: Integer;
begin
  if FileExists(Exe) then
  begin
    Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
    // wait until the running copy has really exited (it holds this mutex), max ~15 s
    I := 0;
    while CheckForMutexes('OpenTaskbar.SingleInstance') and (I < 60) do
    begin
      Sleep(250);
      I := I + 1;
    end;
    Sleep(300);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  QuitRunningApp(ExpandConstant('{app}\{#AppExe}'));
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Exe: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    Exe := ExpandConstant('{app}\{#AppExe}');
    QuitRunningApp(Exe);
    if FileExists(Exe) then
      Exec(Exe, '--set-startup off', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;
