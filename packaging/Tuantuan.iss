; Inno Setup 6.7.3. Keep this AppId stable across every production release.
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef PublishDir
  #error PublishDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif
#ifdef TestMode
  #define ProductId "{0C68AD6A-09D7-4939-B455-20C670F04E82}"
  #define ProductName "团团安装验证"
  #define RunningMutex "Local\Tuantuan.Setup.Test.Running"
#else
  #define ProductId "{8E897603-83A3-4E76-B24A-37744F4698B7}"
  #define ProductName "团团"
  #define RunningMutex "Local\Tuantuan.Setup.Running"
#endif

[Setup]
AppId={{#ProductId}
AppName={#ProductName}
AppVersion={#AppVersion}
AppVerName={#ProductName} {#AppVersion}
AppPublisher=Tuantuan
DefaultDirName={localappdata}\Programs\Tuantuan
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
OutputDir={#OutputDir}
OutputBaseFilename=Tuantuan-{#AppVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupLogging=yes
UninstallDisplayIcon={app}\Tuantuan.exe
UninstallDisplayName={#ProductName}
CloseApplications=no
RestartApplications=no
AppMutex={#RunningMutex}
SetupMutex=Tuantuan.Setup.Installing

[Languages]
Name: "chinesesimp"; MessagesFile: "ChineseSimplified.isl"

[Messages]
WindowsVersionNotSupported=团团需要 Windows 10 22H2（19045）或更新版本的 64 位 Windows。

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{app}\TactileUI.Wpf.xml"
Type: files; Name: "{app}\Resources\Files\Fonts\README.md"
; Only old installed runtime files are removed; user saves under LocalAppData stay untouched.
Type: filesandordirs; Name: "{app}\Home"
Type: filesandordirs; Name: "{app}\licenses\Home"

#ifndef TestMode
[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; Flags: checkedonce

[Icons]
Name: "{userprograms}\团团"; Filename: "{app}\Tuantuan.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\团团"; Filename: "{app}\Tuantuan.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Tuantuan.exe"; Description: "启动团团"; Flags: nowait postinstall skipifsilent
#endif

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#ProductId}_is1';
  StartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function VersionError(): String;
var
  InstalledVersion: String;
  Installed, Incoming: Int64;
begin
  Result := '';
  if RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', InstalledVersion) then
  begin
    if not StrToVersion(InstalledVersion, Installed) then
      Result := '无法识别已安装版本，请先检查安装状态。'
    else if StrToVersion('{#AppVersion}', Incoming) and (ComparePackedVersion(Installed, Incoming) > 0) then
      Result := '已经安装了较新的团团 ' + InstalledVersion + '，不能用 {#AppVersion} 覆盖。';
  end;
end;

function RunningError(): String;
var
  Locator, Services, Processes: Variant;
begin
  Result := '';
  if CheckForMutexes('{#RunningMutex}') then
  begin
    Result := '团团仍在运行。请从托盘正常退出团团，再继续安装或卸载。';
    exit;
  end;
  // Legacy portable builds have no fixed setup mutex. Never force-close them.
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('', 'root\CIMV2');
#ifdef TestMode
    Processes := Services.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''Tuantuan.InstallerTest.exe'' OR Name = ''Tuantuan.Home.InstallerTest.exe''');
#else
    Processes := Services.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''Tuantuan.exe'' OR Name = ''Tuantuan.Home.exe''');
#endif
    if Processes.Count > 0 then
      Result := '请先保存并退出“我的家”，再从托盘正常退出所有团团，然后重试。';
  except
    Result := '无法检查团团是否已经退出，请确认 Windows Management Instrumentation 服务可用后重试。';
  end;
end;

function InitializeSetup(): Boolean;
var
  ErrorText: String;
begin
  ErrorText := VersionError();
  Result := ErrorText = '';
  if not Result then SuppressibleMsgBox(ErrorText, mbError, MB_OK, IDOK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := VersionError();
  if Result = '' then Result := RunningError();
end;

function InitializeUninstall(): Boolean;
var
  ErrorText: String;
begin
  ErrorText := RunningError();
  Result := ErrorText = '';
  if not Result then SuppressibleMsgBox(ErrorText, mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExistingStartup: String;
begin
#ifndef TestMode
  if (CurStep = ssPostInstall) and RegQueryStringValue(HKCU, StartupKey, 'Tuantuan', ExistingStartup) then
    RegWriteStringValue(HKCU, StartupKey, 'Tuantuan', '"' + ExpandConstant('{app}\Tuantuan.exe') + '"');
#endif
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ExistingStartup: String;
begin
#ifndef TestMode
  if (CurUninstallStep = usUninstall) and RegQueryStringValue(HKCU, StartupKey, 'Tuantuan', ExistingStartup) then
    if CompareText(ExistingStartup, '"' + ExpandConstant('{app}\Tuantuan.exe') + '"') = 0 then
      RegDeleteValue(HKCU, StartupKey, 'Tuantuan');
#endif
end;
