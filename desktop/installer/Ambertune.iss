; Ambertune's setup for Windows (Inno Setup 7). Build it with build-installer.ps1, which publishes the app first and
; passes the version: Output\Ambertune-Setup-<version>.exe.
;
; - Installs for the current user, without an administrator prompt (the wizard can offer "all users" instead).
; - Needs Microsoft's .NET 10 Desktop Runtime, which isn't included. Without it, setup offers "Install it for me"
;   (downloads Microsoft's latest .NET 10 Desktop Runtime, checks it's signed by Microsoft and installs it quietly:
;   one administrator prompt, since the runtime is for the whole PC) or "I'll do it myself" (opens its page).
; - Start menu shortcut, and a desktop one (a box to untick).
; - Ambertune's own "Update now" runs it with /SILENT /UPDATE /WAITPID=<its process>: it waits for that Ambertune to
;   end, installs with a small progress window and opens Ambertune again.
; - Uninstalling leaves the library, settings and profiles (in %LOCALAPPDATA%\Ambertune) and the music alone.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define RepoUrl "https://github.com/BagOfMayo/Ambertune"
; The .NET major version the app needs (a test build may ask for one that isn't there).
#ifndef RuntimeMajor
  #define RuntimeMajor "10"
#endif

[Setup]
AppId={{CFED8D7D-6319-4400-B1EE-2E593DCC0E79}
AppName=Ambertune
AppVersion={#AppVersion}
AppVerName=Ambertune {#AppVersion}
AppPublisher=Ambertune
AppCopyright=Copyright 2026 BagOfMayo
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Ambertune
VersionInfoDescription=Ambertune setup
DefaultDirName={autopf}\Ambertune
DefaultGroupName=Ambertune
DisableProgramGroupPage=yes
DisableReadyPage=no
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 2004 or later, as the app (Windows' media controls).
MinVersion=10.0.19041
OutputDir=Output
OutputBaseFilename=Ambertune-Setup-{#AppVersion}
SetupIconFile=..\src\Ambertune.App\Assets\Ambertune.ico
UninstallDisplayIcon={app}\Ambertune.exe
UninstallDisplayName=Ambertune
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; An Ambertune that's still open is closed first (asked in the wizard); it isn't started again by Windows.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Put a shortcut on the desktop"; GroupDescription: "Shortcuts:"

[InstallDelete]
; The last version's program files go first, so none it had and this one doesn't are left behind.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; The license and its notice (name, author, link), and the open-source works it uses, next to the program.
Source: "..\..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\..\NOTICE"; DestDir: "{app}"; DestName: "NOTICE.txt"; Flags: ignoreversion
Source: "..\..\notices\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Ambertune"; Filename: "{app}\Ambertune.exe"
Name: "{autodesktop}\Ambertune"; Filename: "{app}\Ambertune.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Ambertune.exe"; Description: "Open Ambertune"; Flags: nowait postinstall skipifsilent
; After "Update now": Ambertune opens again by itself.
Filename: "{app}\Ambertune.exe"; Flags: nowait; Check: IsUpdate

[Code]
const
  SYNCHRONIZE = $00100000;
  RuntimePage = 'https://dotnet.microsoft.com/download/dotnet/10.0';
  RuntimeUrl = 'https://aka.ms/dotnet/{#RuntimeMajor}.0/windowsdesktop-runtime-win-x64.exe';
  RuntimeFile = 'windowsdesktop-runtime-win-x64.exe';

var
  InstallRuntime: Boolean;
  DownloadPage: TDownloadWizardPage;

function OpenProcess(Access: Cardinal; Inherit: Boolean; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

{ Ambertune's "Update now" started this setup. }
function IsUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/UPDATE') = 0 then
      Result := True;
end;

{ Microsoft's .NET 10 Desktop Runtime (x64) is installed: a 10.x folder in dotnet\shared\Microsoft.WindowsDesktop.App. }
function HasDesktopRuntime: Boolean;
var
  Found: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\{#RuntimeMajor}.*'), Found) then
  begin
    try
      repeat
        if Found.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
          Result := True;
      until Result or not FindNext(Found);
    finally
      FindClose(Found);
    end;
  end;
end;

{ The Ambertune that asked for the update closes itself: wait for it (up to a minute). }
procedure WaitForAmbertune;
var
  Pid: Cardinal;
  Handle: THandle;
begin
  Pid := StrToIntDef(ExpandConstant('{param:WAITPID|0}'), 0);
  if Pid = 0 then
    Exit;
  Handle := OpenProcess(SYNCHRONIZE, False, Pid);
  if Handle <> 0 then
  begin
    WaitForSingleObject(Handle, 60000);
    CloseHandle(Handle);
  end;
end;

procedure OpenRuntimePage;
var
  ErrorCode: Integer;
begin
  ShellExec('open', RuntimePage, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

function InitializeSetup: Boolean;
var
  Labels: TArrayOfString;
begin
  Result := True;
  InstallRuntime := False;
  if not HasDesktopRuntime then
  begin
    Result := False;
    if WizardSilent then
      Exit;
    SetArrayLength(Labels, 3);
    Labels[0] := 'Install it for me';
    Labels[1] := 'I''ll do it myself';
    Labels[2] := 'Cancel';
    case TaskDialogMsgBox('Ambertune needs Microsoft''s .NET 10 Desktop Runtime',
           'It isn''t on this PC yet.' + #13#10#13#10 +
           'Install it for me: setup downloads it from Microsoft (about 55 MB) and installs it along with Ambertune. ' +
           'Windows will ask for administrator permission once, because the runtime is for the whole PC.' + #13#10#13#10 +
           'I''ll do it myself: opens Microsoft''s download page (choose .NET Desktop Runtime 10 for Windows x64); ' +
           'run this setup again afterwards.',
           mbConfirmation, MB_YESNOCANCEL, Labels, IDYES) of
      IDYES:
        begin
          InstallRuntime := True;
          Result := True;
        end;
      IDNO:
        OpenRuntimePage;
    end;
    if not Result then
      Exit;
  end;
  WaitForAmbertune;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage('Getting .NET 10 Desktop Runtime',
    'Setup is downloading Microsoft''s .NET 10 Desktop Runtime, which Ambertune needs.', nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo,
  MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := '';
  if InstallRuntime then
    Result := 'First:' + NewLine + Space + 'Download and install Microsoft''s .NET 10 Desktop Runtime' +
      ' (Windows asks for administrator permission)' + NewLine + NewLine;
  if MemoDirInfo <> '' then
    Result := Result + MemoDirInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then
    Result := Result + MemoTasksInfo + NewLine;
end;

{ The downloaded file is signed by Microsoft (Windows' own signature check). }
function SignedByMicrosoft(const FileName: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "$s = Get-AuthenticodeSignature -LiteralPath ''' +
    FileName + '''; if ($s.Status -eq ''Valid'' -and $s.SignerCertificate.Subject -match ''O=Microsoft Corporation'') ' +
    '{ exit 0 } else { exit 1 }"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

{ Downloads and installs the runtime; False (after a message) when that didn't work out. }
function GetRuntime: Boolean;
var
  FileName: String;
  ResultCode: Integer;
begin
  Result := False;
  FileName := ExpandConstant('{tmp}\') + RuntimeFile;
  DownloadPage.Clear;
  DownloadPage.Add(RuntimeUrl, RuntimeFile, '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if not DownloadPage.AbortedByUser then
        if MsgBox('Setup couldn''t download the .NET 10 Desktop Runtime (' + GetExceptionMessage + ').' + #13#10#13#10 +
                  'Check the internet connection and press Install again, or open Microsoft''s download page ' +
                  'to install it yourself?', mbError, MB_YESNO) = IDYES then
          OpenRuntimePage;
      Exit;
    end;
    DownloadPage.SetText('Checking the download...', '');
    if not SignedByMicrosoft(FileName) then
    begin
      DeleteFile(FileName);
      MsgBox('The downloaded file isn''t signed by Microsoft, so setup didn''t run it.', mbError, MB_OK);
      Exit;
    end;
    DownloadPage.SetText('Installing the .NET 10 Desktop Runtime...', 'Windows asks for administrator permission.');
    if not ShellExec('runas', FileName, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      if MsgBox('The .NET 10 Desktop Runtime wasn''t installed (it needs administrator permission).' + #13#10#13#10 +
                'Open Microsoft''s download page to install it another way?', mbError, MB_YESNO) = IDYES then
        OpenRuntimePage;
      Exit;
    end;
    if HasDesktopRuntime then
      Result := True
    else if MsgBox('Microsoft''s installer ended without installing the runtime (code ' + IntToStr(ResultCode) + ').' + #13#10#13#10 +
                   'Open Microsoft''s download page to install it yourself?', mbError, MB_YESNO) = IDYES then
      OpenRuntimePage;
  finally
    DownloadPage.Hide;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and InstallRuntime and not HasDesktopRuntime then
    Result := GetRuntime;
end;
