; DroidWindow 個人版（Store を通さない版）のインストーラー。Inno Setup 6 で作る
; 作り方: scripts/build/build-installer.sh（dotnet publish の出力を SourceDir に渡す）
; - 管理者の権限は要らない（利用者ごとに %LOCALAPPDATA%\scrcpy-launcher に入れる。今までの手で入れた場所と同じ）
; - 入れる前に動いている DroidWindow を止め、フォルダーの中身をまとめて入れ替える（exe だけ新しくなるのを防ぐ）
; - 設定（%APPDATA%\scrcpy-launcher）は、入れ替えでもアンインストールでも消さない

#ifndef SourceDir
  #error SourceDir を /DSourceDir=... で渡してください（dotnet publish の出力フォルダー）
#endif
#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(AddBackslash(SourceDir) + "DroidWindow.exe")
#endif

[Setup]
; AppId は変えない（変えると別のアプリとして入り、入れ替えにならない）
AppId={{6F2B7C1E-4A3D-4E8B-9C5F-D1A0B7E3C942}
AppName=DroidWindow
AppVersion={#AppVersion}
AppPublisher=yuzuki17
AppPublisherURL=https://droidwindow.honna-yuzuki.com/
DefaultDirName={localappdata}\scrcpy-launcher
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
UsePreviousAppDir=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile={#SourceDir}\droidwindow.ico
UninstallDisplayIcon={app}\DroidWindow.exe
UninstallDisplayName=DroidWindow
OutputBaseFilename=DroidWindow-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; 動いている DroidWindow は [Code] で止める（トレイは隠れたウィンドウなので、再起動マネージャーでは閉じられないことがある）
CloseApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
; 前の版のファイルが混ざらないよう、アプリのフォルダーの中身はまとめて入れ替える（下の [InstallDelete]）
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; 名前を変える前の exe（phonelaunch.exe）と、前の版で入れたファイル。icons はアプリのアイコンの控え（取り直せる）なので残す
Type: files; Name: "{app}\phonelaunch.exe"
Type: files; Name: "{app}\scrcpy-helper.apk"
Type: files; Name: "{app}\droidwindow-helper.apk"
Type: files; Name: "{app}\DroidWindow.exe"
Type: filesandordirs; Name: "{app}\licenses"
Type: filesandordirs; Name: "{app}\scrcpy"

[Icons]
; アプリが作るショートカット（「スマホの画面」「DroidWindow（トレイ）」、ピン留めしたアプリ）と同じフォルダーに置く
Name: "{userprograms}\DroidWindow\DroidWindow"; Filename: "{app}\DroidWindow.exe"; Parameters: "open"; IconFilename: "{app}\droidwindow.ico"

[Run]
; サイレントで入れたときも、止めたトレイを起動し直す（skipifsilent は付けない）
Filename: "{app}\DroidWindow.exe"; Parameters: "tray"; Flags: nowait postinstall; Description: "{cm:LaunchProgram,DroidWindow}"

[UninstallDelete]
; アプリが作ったショートカット（スタートメニューのフォルダーと、ログイン時に起動するもの）とアイコンの控え
Type: filesandordirs; Name: "{userprograms}\DroidWindow"
Type: files; Name: "{userstartup}\DroidWindow.lnk"
Type: filesandordirs; Name: "{app}\icons"
; 名前を変える前のスタートメニューのフォルダーと、手で入れていた頃に scrcpy を同梱した版のフォルダー
Type: filesandordirs; Name: "{userprograms}\Phone"
Type: filesandordirs; Name: "{app}\scrcpy"

[Code]
procedure StopDroidWindow();
var
  Code: Integer;
begin
  // 同梱の adb のサーバーは DroidWindow とは別のプロセスで、残っていると adb.exe と DLL を上書き・削除できない。
  // 動いている adb のうち、同梱の adb.exe そのものだけを止める（Android Studio などのほかの adb は止めない）
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "Get-CimInstance Win32_Process -Filter ''Name=''''adb.exe'''''' | Where-Object { $_.ExecutablePath -ieq ''' + ExpandConstant('{app}\scrcpy\adb.exe') + ''' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  // この利用者の DroidWindow だけを止める（/FI で自分のものに絞る）
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM DroidWindow.exe /FI "USERNAME eq ' + GetUserNameString + '"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM phonelaunch.exe /FI "USERNAME eq ' + GetUserNameString + '"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopDroidWindow();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopDroidWindow();
  Result := True;
end;
