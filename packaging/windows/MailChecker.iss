; Mail Checker Windows x64 Installer (Inno Setup 6)
; Packages the self-contained Windows portable executable (bundled .NET 10 runtime),
; checks for official Evergreen WebView2 Runtime (installing it automatically if missing),
; creates shortcuts, gracefully closes any running instance via --exit, and preserves
; user settings (%LocalAppData%\MailChecker) and Windows Credential Manager passwords.

#ifndef MyAppVersion
  #define MyAppVersion "1.4.0"
#endif

#ifndef MyAppNumericVersion
  #define MyAppNumericVersion "1.4.0.0"
#endif

#ifndef MySourceExe
  #define MySourceExe "..\..\publish\windows-release\MailChecker-1.4.0-win-x64-portable.exe"
#endif

#ifndef MyLicenseFile
  #define MyLicenseFile "..\..\LICENSE"
#endif

#ifndef MyNoticesFile
  #define MyNoticesFile "..\..\publish\windows-release\THIRD_PARTY_NOTICES.md"
#endif

#ifndef MyOutputDir
  #define MyOutputDir "..\..\publish\windows-release"
#endif

#ifndef MyOutputBaseFilename
  #define MyOutputBaseFilename "MailChecker-" + MyAppVersion + "-win-x64-setup"
#endif

[Setup]
AppId={{6B4D7E4A-8D6C-4C9B-B7B8-5A3D1F82C419}
AppName=Mail Checker
AppVersion={#MyAppVersion}
AppVerName=Mail Checker {#MyAppVersion}
AppPublisher=mikenavi
AppPublisherURL=https://github.com/mikenavi/mail-checker
AppSupportURL=https://github.com/mikenavi/mail-checker/issues
AppUpdatesURL=https://github.com/mikenavi/mail-checker/releases
DefaultDirName={localappdata}\Programs\MailChecker
DefaultGroupName=Mail Checker
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
#if VER >= 0x06030000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
#endif
SetupIconFile=..\..\src\MailChecker.App\Assets\MailChecker.ico
UninstallDisplayIcon={app}\MailChecker.exe
UninstallDisplayName=Mail Checker
LicenseFile={#MyLicenseFile}
OutputDir={#MyOutputDir}
OutputBaseFilename={#MyOutputBaseFilename}
Compression=lzma2/normal
SolidCompression=no
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#MyAppNumericVersion}
VersionInfoProductName=Mail Checker
VersionInfoProductVersion={#MyAppVersion}
VersionInfoDescription=Mail Checker Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.DownloadingWebView2Title=Downloading Microsoft Edge WebView2 Runtime
english.DownloadingWebView2Desc=Microsoft Edge WebView2 Runtime is required for the settings window and is being downloaded from Microsoft.
english.InstallingWebView2=Installing Microsoft Edge WebView2 Runtime...
english.WebView2DownloadFailed=Could not download Microsoft Edge WebView2 Runtime from Microsoft (check your internet connection).%n%nContinue installing Mail Checker without it? Background mail checking and the system tray will still work, and you can install WebView2 Runtime later.
english.CloseRunningAppFailed=Mail Checker is currently running and could not be closed automatically.%n%nRight-click the Mail Checker icon in the system tray, choose Exit, and run Setup again. Your settings and saved app passwords will be preserved.

russian.DownloadingWebView2Title=Загрузка Microsoft Edge WebView2 Runtime
russian.DownloadingWebView2Desc=Для окна настроек требуется Microsoft Edge WebView2 Runtime. Идёт загрузка официального установщика Microsoft.
russian.InstallingWebView2=Установка Microsoft Edge WebView2 Runtime...
russian.WebView2DownloadFailed=Не удалось загрузить Microsoft Edge WebView2 Runtime с сайта Microsoft (проверьте подключение к интернету).%n%nПродолжить установку Mail Checker без него? Фоновая проверка почты и трей продолжат работать, а WebView2 Runtime можно будет установить позже.
russian.CloseRunningAppFailed=Приложение Mail Checker сейчас запущено и не смогло завершиться автоматически.%n%nНажмите правой кнопкой мыши по иконке в системном трее, выберите «Выход» и повторите установку. Ваши настройки и сохранённые пароли сохранятся.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MySourceExe}"; DestDir: "{app}"; DestName: "MailChecker.exe"; Flags: ignoreversion
Source: "{#MyLicenseFile}"; DestDir: "{app}"; DestName: "LICENSE"; Flags: ignoreversion
Source: "{#MyNoticesFile}"; DestDir: "{app}"; DestName: "THIRD_PARTY_NOTICES.md"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Mail Checker"; Filename: "{app}\MailChecker.exe"
Name: "{autodesktop}\Mail Checker"; Filename: "{app}\MailChecker.exe"; Tasks: desktopicon

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "{cm:InstallingWebView2}"; Flags: runhidden waituntilterminated skipifdoesntexist; Check: ShouldInstallWebView2
Filename: "{app}\MailChecker.exe"; Description: "{cm:LaunchProgram,Mail Checker}"; Flags: nowait postinstall skipifsilent

[Code]
const
  SingleInstanceMutexName = 'Local\MailChecker_WinForms_SingleInstance_Mutex';
  AutoStartRegKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  AutoStartValueName = 'MailChecker';
  WebView2ClientGuid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2BootstrapperUrl = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';
  WebView2BootstrapperFile = 'MicrosoftEdgeWebview2Setup.exe';

var
  DownloadPage: TDownloadWizardPage;
  WebView2BootstrapperReady: Boolean;

function HasCmdLineSwitch(const SwitchName: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), SwitchName) = 0 then
    begin
      Result := True;
      exit;
    end;
  end;
end;

function IsValidWebView2Version(const Ver: String): Boolean;
var
  Trimmed: String;
begin
  Trimmed := Trim(Ver);
  Result := (Trimmed <> '') and (Trimmed <> '0.0.0.0');
end;

function IsWebView2Installed(): Boolean;
var
  Ver: String;
begin
  Result := False;

  if RegQueryStringValue(HKLM64, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\' + WebView2ClientGuid, 'pv', Ver) and
     IsValidWebView2Version(Ver) then
  begin
    Result := True;
    exit;
  end;

  if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2ClientGuid, 'pv', Ver) and
     IsValidWebView2Version(Ver) then
  begin
    Result := True;
    exit;
  end;

  if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2ClientGuid, 'pv', Ver) and
     IsValidWebView2Version(Ver) then
  begin
    Result := True;
    exit;
  end;

  if RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\' + WebView2ClientGuid, 'pv', Ver) and
     IsValidWebView2Version(Ver) then
  begin
    Result := True;
    exit;
  end;
end;

function ShouldDownloadWebView2(): Boolean;
begin
  Result := (not HasCmdLineSwitch('/SKIPWEBVIEW2')) and (not IsWebView2Installed());
end;

function ShouldInstallWebView2(): Boolean;
begin
  Result := WebView2BootstrapperReady and
            FileExists(ExpandConstant('{tmp}\' + WebView2BootstrapperFile)) and
            (not IsWebView2Installed());
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard();
begin
  WebView2BootstrapperReady := False;
  DownloadPage := CreateDownloadPage(
    CustomMessage('DownloadingWebView2Title'),
    CustomMessage('DownloadingWebView2Desc'),
    @OnDownloadProgress);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;

  if (CurPageID = wpReady) and ShouldDownloadWebView2() and (not WebView2BootstrapperReady) then
  begin
    DownloadPage.Clear;
    DownloadPage.Add(WebView2BootstrapperUrl, WebView2BootstrapperFile, '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        WebView2BootstrapperReady := True;
      except
        if DownloadPage.AbortedByUser then
        begin
          Result := False;
        end
        else
        begin
          WebView2BootstrapperReady := False;
          Result := MsgBox(CustomMessage('WebView2DownloadFailed'), mbConfirmation, MB_YESNO) = IDYES;
        end;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

function RequestGracefulExit(const HelperExe: String): Boolean;
var
  ResultCode: Integer;
  Attempt: Integer;
begin
  if not CheckForMutexes(SingleInstanceMutexName) then
  begin
    Result := True;
    exit;
  end;

  if FileExists(HelperExe) then
  begin
    if Exec(HelperExe, '--exit', ExtractFileDir(HelperExe), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      if ResultCode = 0 then
      begin
        for Attempt := 1 to 25 do
        begin
          if not CheckForMutexes(SingleInstanceMutexName) then
          begin
            Result := True;
            exit;
          end;
          Sleep(200);
        end;
      end;
    end;
  end;

  Result := not CheckForMutexes(SingleInstanceMutexName);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  HelperExe: String;
begin
  Result := '';

  if WizardSilent() and ShouldDownloadWebView2() and (not WebView2BootstrapperReady) then
  begin
    try
      DownloadTemporaryFile(WebView2BootstrapperUrl, WebView2BootstrapperFile, '', nil);
      WebView2BootstrapperReady := True;
    except
      WebView2BootstrapperReady := False;
    end;
  end;

  if CheckForMutexes(SingleInstanceMutexName) then
  begin
    ExtractTemporaryFile('MailChecker.exe');
    HelperExe := ExpandConstant('{tmp}\MailChecker.exe');
    if not RequestGracefulExit(HelperExe) then
    begin
      Result := CustomMessage('CloseRunningAppFailed');
      exit;
    end;
  end;
end;

procedure SyncAutoStartIfAlreadyEnabled();
var
  CurrentVal: String;
  TargetExe: String;
  ExpectedCmd: String;
begin
  if not RegQueryStringValue(HKCU, AutoStartRegKey, AutoStartValueName, CurrentVal) then
    exit;

  if Trim(CurrentVal) = '' then
    exit;

  TargetExe := ExpandConstant('{app}\MailChecker.exe');
  ExpectedCmd := '"' + TargetExe + '" --minimized';
  if CompareText(Trim(CurrentVal), ExpectedCmd) <> 0 then
  begin
    RegWriteStringValue(HKCU, AutoStartRegKey, AutoStartValueName, ExpectedCmd);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    SyncAutoStartIfAlreadyEnabled();
  end;
end;

function InitializeUninstall(): Boolean;
var
  InstalledExe: String;
begin
  Result := True;
  if CheckForMutexes(SingleInstanceMutexName) then
  begin
    InstalledExe := ExpandConstant('{app}\MailChecker.exe');
    if not RequestGracefulExit(InstalledExe) then
    begin
      if not UninstallSilent() then
      begin
        MsgBox(CustomMessage('CloseRunningAppFailed'), mbError, MB_OK);
      end;
      Result := False;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  CurrentVal: String;
  InstalledExe: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Remove HKCU Run entry only if it points to the uninstalled installation;
    // user data (%LocalAppData%\MailChecker) and Credential Manager passwords stay intact.
    if RegQueryStringValue(HKCU, AutoStartRegKey, AutoStartValueName, CurrentVal) then
    begin
      InstalledExe := Lowercase(ExpandConstant('{app}\MailChecker.exe'));
      if Pos(InstalledExe, Lowercase(CurrentVal)) > 0 then
      begin
        RegDeleteValue(HKCU, AutoStartRegKey, AutoStartValueName);
      end;
    end;
  end;
end;
