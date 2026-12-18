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
AppPublisherURL=https://droidwindow.app/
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

[CustomMessages]
japanese.StillRunning=DroidWindow を終了できませんでした。タスクトレイの DroidWindow を右クリックして「終了」を選び、開いているスマホのアプリのウィンドウを閉じてから、もう一度実行してください。
english.StillRunning=Couldn’t close DroidWindow. Right-click DroidWindow in the system tray, choose “Exit”, close any open phone app windows, then run this again.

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
; 手で入れていた頃に scrcpy を同梱した版のフォルダー
; （名前を変える前のスタートメニューのフォルダー「Phone」は、ほかのアプリと名前がぶつかりうるので丸ごとは消さない。
;   DroidWindow のショートカットだけを [Code] の RemoveShortcutsTo で消す）
Type: filesandordirs; Name: "{app}\scrcpy"

[Code]
const
  // インストール先から動いているもの（DroidWindow・開いているウィンドウの scrcpy・同梱の adb のサーバー）を、この利用者の分だけ止める。
  // taskkill /FI "USERNAME eq ..." は、ほかのプロセスの持ち主を調べる途中で止まり、戻ってこないことがある（Windows 11 で実測）。
  // 止められないまま入れ替えると、[InstallDelete] で scrcpy フォルダーなどを消したあとに DroidWindow.exe を置き換えられず、
  // 巻き戻しでも消したものは戻らないので、アプリが動かなくなる。そこで PowerShell でパスを見て止め、止まったかを確かめる。
  // アンインストーラー（unins000.exe）は自分自身なので止めない（止めると呼び出し元にアンインストールの失敗が返る）。
  // ほかの利用者のプロセスは、管理者でないとパスが読めないので対象にならない。Android Studio などのほかの adb は、パスが違うので止めない
  // - AppLocker / WDAC で制約付き言語モード（Constrained Language Mode）になっている PC でも動くよう、.NET の静的メソッド
  //   （[IO.Path]::GetFileName など）は呼ばない（CLM では「この言語モードではメソッドを呼び出せない」エラーになり、
  //   DroidWindow が動いていなくても StillRunning で止まる）。型名に頼らないよう、パスの先頭は Substring と -ieq（大文字小文字を区別しない）で比べる。
  //   プロセス名は $_.Name（拡張子なし）で見る。途中で失敗したら止まったと見なさない（$ErrorActionPreference = 'Stop'）
  // - インストール先はコマンドラインに埋め込まず、環境変数 DROIDWINDOW_APP_DIR で渡す（利用者名に ’ などの
  //   PowerShell が引用符と見なす文字があっても壊れないように）。空や短すぎる値なら何も止めずに失敗にする
  StopScript = '$ErrorActionPreference = ''Stop''; $d = $env:DROIDWINDOW_APP_DIR; ' +
    'if (-not $d -or -not $d.EndsWith(''\'') -or $d.Length -lt 4) { exit 2 }; ' +
    '$f = { $_.Path -and $_.Path.Length -ge $d.Length -and $_.Path.Substring(0, $d.Length) -ieq $d -and $_.Name -notmatch ''^unins\d+$'' }; ' +
    '$p = @(Get-Process | Where-Object $f); ' +
    '$p | Stop-Process -Force -ErrorAction SilentlyContinue; $p | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue; ' +
    'if (@(Get-Process | Where-Object $f).Count) { exit 1 } else { exit 0 }';

// 子プロセス（PowerShell）に渡す環境変数を、このプロセスに設定する
function SetEnvironmentVariable(lpName, lpValue: String): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

// 止められたら True（何も動いていなかったときも True）。PowerShell を起こせなかったときは確かめようがないので、今までどおり進める
function StopProcessesIn(Dir: String): Boolean;
var
  Code: Integer;
begin
  if not SetEnvironmentVariable('DROIDWINDOW_APP_DIR', AddBackslash(Dir)) then
  begin
    Result := False;
    Exit;
  end;
  if Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' + StopScript + '"',
    '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := Code = 0
  else
    Result := True;
end;

// 名前を変える前のスタートメニューのフォルダー「Phone」から、DroidWindow（インストール先の exe）を指すショートカットだけを消す。
// フォルダーは空になったときだけ消す（「Phone」はほかのアプリも使いうる名前なので、丸ごとは消さない。Shortcut.MigrateOldFolder と同じ考え方）
procedure RemoveShortcutsTo(Folder, AppDir: String);
var
  Lnk: String;
  FindRec: TFindRec;
  Shell, Link: Variant;
begin
  if not DirExists(Folder) then
    Exit;
  AppDir := AnsiLowercase(AddBackslash(AppDir));
  if Length(AppDir) < 4 then
    Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
  except
    Exit; // ショートカットの中身を読めないなら、何も消さない
  end;
  if FindFirst(Folder + '\*.lnk', FindRec) then
  begin
    try
      repeat
        Lnk := Folder + '\' + FindRec.Name;
        try
          Link := Shell.CreateShortcut(Lnk);
          if Pos(AppDir, AnsiLowercase(Link.TargetPath)) = 1 then
            DeleteFile(Lnk);
        except
          // 読めないショートカットは残す
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
  RemoveDir(Folder); // 空でなければ消えない
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RemoveShortcutsTo(ExpandConstant('{userprograms}\Phone'), ExpandConstant('{app}'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // 止められなければ、何も消さないうちにやめる（ここで返すと [InstallDelete] の前に終わる）
  if StopProcessesIn(ExpandConstant('{app}')) then
    Result := ''
  else
  begin
    Result := CustomMessage('StillRunning');
    // 一部だけ止まったときに、トレイが無いまま残らないよう起動し直す（動いていればトレイ側が二重には起動しない）
    if FileExists(ExpandConstant('{app}\DroidWindow.exe')) then
      ExecAsOriginalUser(ExpandConstant('{app}\DroidWindow.exe'), 'tray', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := StopProcessesIn(ExpandConstant('{app}'));
  if not Result then
    SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_OK, IDOK); // /SUPPRESSMSGBOXES のときは出さずに進む
end;
