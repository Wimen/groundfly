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
VersionInfoDescription=Groundfly Setup
VersionInfoProductName=Groundfly
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Groundfly
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
AppMutex=Groundfly.DesktopHost
CloseApplications=no
RestartApplications=no
UninstallDisplayName=Groundfly
UninstallDisplayIcon={app}\Groundfly.exe
ShowLanguageDialog=no
WizardStyle=modern dynamic
SetupIconFile=..\src\Groundfly.Windows\Assets\Groundfly.ico
WizardSmallImageFile=..\docs\icon.png
WizardSmallImageFileDynamicDark=..\docs\icon.png
Compression=lzma2/fast
SolidCompression=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=Groundfly-Setup

[Languages]
Name: "zh_CN"; MessagesFile: "third-party\ChineseSimplified.isl"

[Messages]
WizardSelectTasks=安装 Groundfly
SelectTasksDesc=仅为当前 Windows 账户安装。
SelectTasksLabel2=安装后，可以从「开始」菜单打开 Groundfly。%n它不会随 Windows 自动启动。
ButtonNext=安装(&I)
FinishedHeadingLabel=Groundfly 已安装
FinishedLabel=点击翼标，试试输入「打开记事本」。%n%n按 Ctrl+Alt+G 可随时唤出输入框。将鼠标移到翼标上，点击 × 即可退出。
SetupAppRunningError=%1 正在运行。%n%n请将鼠标移到翼标上，点击 × 退出，再点「确定」继续安装。
UninstallAppRunningError=%1 正在运行。%n%n请将鼠标移到翼标上，点击 × 退出，再点「确定」继续卸载。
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
