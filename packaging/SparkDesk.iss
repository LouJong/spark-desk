#define AppName "火花助手"
#define Binary "SparkDesk.exe"
#define AppVersion GetStringFileInfo(PublishDir + "\" + Binary, "ProductVersion")

[Setup]
AppId=SparkDesk
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#GetFileVersion(PublishDir + "\" + Binary)}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription={#AppName}安装程序
VersionInfoProductName={#AppName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\SparkDesk
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\app\{#Binary}
UninstallFilesDir={app}\uninstall
RestartApplications=no
WizardStyle=modern dynamic
#if FileExists(SourcePath + "..\Assets\app-icon.ico") && FileExists(SourcePath + "..\Assets\app-icon.png")
SetupIconFile=..\Assets\app-icon.ico
WizardSmallImageFile=..\Assets\app-icon.png
#else
SetupIconFile=..\Assets\spark.ico
WizardSmallImageFile=..\Assets\spark.png
#endif
OutputBaseFilename={#AppName}-安装包-{#AppVersion}-x64
Compression=lzma2/normal
SolidCompression=yes

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Messages]
FinishedLabel=可在“开始”菜单中搜索“{#AppName}”来打开程序。
ConfirmUninstall=确定要卸载“{#AppName}”吗？%n%n本机的登录信息、主题偏好和其他个人设置会保留。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式"

[Files]
Source: "{#Bootstrapper}"; Flags: dontcopy
Source: "{#PublishDir}\*"; DestDir: "{app}\app"; Excludes: "*.xml,*.pdb"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\app\{#Binary}"; WorkingDir: "{app}\app"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\app\{#Binary}"; WorkingDir: "{app}\app"; Tasks: desktopicon
Name: "{app}\{#AppName}"; Filename: "{app}\app\{#Binary}"; WorkingDir: "{app}\app"

[Run]
Filename: "{app}\app\{#Binary}"; WorkingDir: "{app}\app"; Description: "打开{#AppName}"; Flags: nowait postinstall skipifsilent unchecked

[Code]
function HasWebView2(RootKey: Integer): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(RootKey,
    'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
    'pv', Version) and (Version <> '') and (Version <> '0.0.0.0');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Progress: TOutputProgressWizardPage;
  ExitCode: Integer;
begin
  Result := '';
  if HasWebView2(HKLM32) or HasWebView2(HKCU) then
    Exit;

  Progress := CreateOutputProgressPage('正在安装 Microsoft Edge WebView2',
    '登录窗口需要此组件，请保持网络连接。');
  Progress.Show;
  try
    ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
    if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'),
      '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, ExitCode)
      or not (HasWebView2(HKLM32) or HasWebView2(HKCU)) then
    begin
      Log(Format('WebView2 bootstrapper exit code: %d', [ExitCode]));
      Result := '未能安装 Microsoft Edge WebView2 运行时。请检查网络连接后重试，或从微软官网下载并安装 WebView2 运行时。';
    end;
  finally
    Progress.Hide;
  end;
end;
