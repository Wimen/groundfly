; Build with installer/build.ps1. Keep this ID stable for in-place upgrades.
#if PREPROCVER != 0x06070100
  #error This installer targets Inno Setup 6.7.1.
#endif
#ifndef AppVersion
  #error Build through installer/build.ps1 to verify the Windows executable.
#endif

[Setup]
AppId=Wimen.Groundfly
AppName=Groundfly
AppVersion={#AppVersion}
AppPublisher=Groundfly
AppPublisherURL=https://github.com/Wimen/groundfly
AppUpdatesURL=https://github.com/Wimen/groundfly/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoDescription=Groundfly Setup
VersionInfoProductName=Groundfly
; Screen capture must exclude the floating assistant (WDA_EXCLUDEFROMCAPTURE).
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Groundfly
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
AppMutex=Groundfly.DesktopHost
SetupMutex=Groundfly.UserSetup
CloseApplications=no
RestartApplications=no
UninstallDisplayName=Groundfly
UninstallDisplayIcon={app}\Groundfly.exe
ShowLanguageDialog=no
WizardStyle=modern dynamic windows11
WizardSizePercent=104,100
WizardKeepAspectRatio=no
SetupIconFile=..\src\Groundfly.Windows\Assets\Groundfly.ico
WizardImageFile=..\src\Groundfly.Windows\Assets\Wing.png
WizardImageFileDynamicDark=..\src\Groundfly.Windows\Assets\Wing.png
WizardSmallImageFile=..\src\Groundfly.Windows\Assets\Wing.png
WizardSmallImageFileDynamicDark=..\src\Groundfly.Windows\Assets\Wing.png
Compression=lzma2/fast
SolidCompression=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=Groundfly-Setup

[Languages]
Name: "zh_CN"; MessagesFile: "third-party\ChineseSimplified.isl"

[LangOptions]
DialogFontName=Microsoft YaHei UI
DialogFontSize=9
WelcomeFontName=Microsoft YaHei UI

[Messages]
SetupWindowTitle=%1
WizardSelectTasks=安装 Groundfly {#AppVersion}
SelectTasksDesc=仅安装到当前 Windows 账户。
SelectTasksLabel2=以后从「开始」菜单打开。Groundfly 不会开机自启。%n更新时会保留你的设置。
ButtonNext=安装(&I)
FinishedHeadingLabel=Groundfly 已安装
FinishedLabel=点屏幕上方的翼标配置语音，再点一次开始。%n看到「正在听」，说「打开浏览器」。
ClickFinish=按 Esc 结束协作。右键点击翼标可退出。
SetupAppRunningError=%1 正在运行。%n%n按 Esc 结束协作，右键点击翼标，选择「退出 Groundfly」。%n退出后点「确定」继续安装。
UninstallAppRunningError=%1 正在运行。%n%n按 Esc 结束协作，右键点击翼标，选择「退出 Groundfly」。%n退出后点「确定」继续卸载。
ConfirmUninstall=要卸载 %1 吗？%n%n此账户的设置和已保存的密钥会保留。

[Tasks]
Name: "desktopicon"; Description: "在桌面创建快捷方式"; Flags: unchecked

[Files]
Source: "..\artifacts\app\Groundfly.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\app\SHA256SUMS.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\app\NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "third-party\inno-setup-license.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "third-party\chinese-translation-license.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Groundfly"; Filename: "{app}\Groundfly.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\Groundfly"; Filename: "{app}\Groundfly.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Groundfly.exe"; WorkingDir: "{app}"; Description: "打开 Groundfly"; Flags: nowait postinstall skipifsilent

[Code]
// Fit the same 800 x 480 wing used by the application into the wizard's
// square header and portrait finish area without stretching it.
procedure InitializeWizard;
var
  Mark: TBitmapImage;
  NewWidth, NewHeight: Integer;
begin
  Mark := WizardForm.WizardSmallBitmapImage;
  NewWidth := Mark.Height * 5 div 3;
  Mark.Left := Mark.Left + Mark.Width - NewWidth;
  Mark.Width := NewWidth;
  Mark := WizardForm.WizardBitmapImage2;
  NewHeight := Mark.Width * 3 div 5;
  Mark.Top := Mark.Top + (Mark.Height - NewHeight) div 2;
  Mark.Height := NewHeight;
end;
