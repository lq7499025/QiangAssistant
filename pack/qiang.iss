; 强哥小秘 Inno Setup 安装器脚本。由 pack\build-installer.ps1 调用，宏都在那里传进来：
;   /DAppVersion=0.9.0      版本号（取自 Directory.Build.props）
;   /DPublish=<.pack\publish>     self-contained 发布产物（程序本体）
;   /DEngines=<.pack\engines>     引擎缓存：ffmpeg / libreoffice / 7zip [/ gs]
;   /DAgent=<.pack\agent\qiang-agent>  冻结后的 Python 组件
;   /DLic=<pack\licenses>        第三方许可说明
;   /DOutDir=<.pack\out>       安装器输出目录
;   /DRepo=<仓库根>            只为了取 Setup 图标
;   /DPackRoot=<pack 目录>      可选的简体中文语言包放这里
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Publish
  #error 必须用 /DPublish= 指定 dotnet publish 产物（请跑 pack\build-installer.ps1）
#endif
#ifndef Engines
  #define Engines "."
#endif
#ifndef Agent
  #define Agent "."
#endif
#ifndef Lic
  #define Lic "."
#endif
#ifndef OutDir
  #define OutDir "."
#endif
#ifndef Repo
  #define Repo "."
#endif
#ifndef PackRoot
  #define PackRoot "."
#endif

#define MyAppName "强哥小秘"
#define MyAppExe "QiangAssistant.exe"
#define ZhCn PackRoot + "\languages\ChineseSimplified.isl"

[Setup]
AppName={#MyAppName}
AppId=QiangAssistant
AppVersion={#AppVersion}
AppVerName={#MyAppName} {#AppVersion}
AppPublisher={#MyAppName}
DefaultDirName={autopf}\QiangAssistant
DefaultGroupName={#MyAppName}
UninstallDisplayName={#MyAppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
OutputDir={#OutDir}
OutputBaseFilename=QiangAssistant-Setup-{#AppVersion}
SetupIconFile={#Repo}\src\QiangAssistant.App\Assets\qiang.ico
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; 无管理员权限也能装（{autopf} 会落到 LocalAppData）；1.5GB 的包不去折腾 UAC
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; 覆盖安装时先让正在跑的悬浮球退出，否则文件被占住
CloseApplications=yes
RestartApplications=no
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
LicenseFile={#Lic}\THIRD-PARTY.txt

[Languages]
; 简体中文语言包不在 Inno 官方发行里，缺失时退回英文，至少装得上
#if FileExists(ZhCn)
Name: "chinesesimplified"; MessagesFile: "{#ZhCn}"
#else
Name: "english"; MessagesFile: "compiler:Default.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"
Name: "autostart"; Description: "开机后自动运行（登录后在桌面显示悬浮球）"

[Files]
; 程序本体
Source: "{#Publish}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
; 随包引擎：装到 {app}\tools\，代码里 BundledTools 就按这个相对位置找
Source: "{#Engines}\ffmpeg\*"; DestDir: "{app}\tools\ffmpeg"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "{#Engines}\libreoffice\*"; DestDir: "{app}\tools\libreoffice"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "{#Engines}\7zip\*"; DestDir: "{app}\tools\7zip"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "{#Agent}\*"; DestDir: "{app}\tools\agent"; Flags: recursesubdirs createallsubdirs ignoreversion
; Ghostscript（AGPL）默认不进包：缓存目录里有才装
#if FileExists(Engines + "\\gs\\bin\\gswin64c.exe")
Source: "{#Engines}\gs\*"; DestDir: "{app}\tools\gs"; Flags: recursesubdirs createallsubdirs ignoreversion
#endif
Source: "{#Lic}\*"; DestDir: "{app}\licenses"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{group}\卸载{#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
  ValueName: "QiangAssistant"; ValueData: """{app}\{#MyAppExe}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "现在就启动 {#MyAppName}"; \
  Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 引擎目录里可能有用户自己换过的文件，卸载时一并清掉，不留半套
Type: filesandordirs; Name: "{app}\tools"
