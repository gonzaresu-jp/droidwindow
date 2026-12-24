using ScrcpyLauncher;
using static ScrcpyLauncher.Win32;

Theme.Init(); // 右クリックのメニュー（トレイ）を暗くする
Config.ImportPersonal(); // Store 版: 個人版の設定があれば初めに 1 回だけ写す（写せたら「初めての起動」にはならない）
// 設定ファイルがまだ無い＝初めての起動（壊れていて Load が退避したときは初めてではないので、Load より前に見る）
var firstRun = !File.Exists(Config.FilePath);
var cfg = Config.Load();
if (Config.LoadError != null)
    Tools.Error(L.T($"設定ファイルが壊れていたので、既定の設定で起動しました。\n壊れたファイルは {Config.FilePath}.broken に残しています。\n\n", $"The settings file was damaged, so DroidWindow started with the default settings.\nThe damaged file was kept as {Config.FilePath}.broken.\n\n", $"设置文件已损坏，已使用默认设置启动。\n损坏的文件已保留为 {Config.FilePath}.broken。\n\n") + Config.LoadError);
var cmd = args.Length > 0 ? args[0] : "mirror";
// 初めての起動なら、スマホをつなぐ前なので、いきなり接続せず「はじめに」の案内を開く

try
{
    if (cmd == "settings") return MainWindow.RunStandalone(MainWindow.Tab.Settings);
    if (!File.Exists(Tools.Scrcpy(cfg)) || !File.Exists(Tools.Adb(cfg)))
    {
        cfg.Save();
        Tools.Error(cfg.ScrcpyDir.Trim() == ""
            ? L.T("このアプリには scrcpy が同梱されていません。\n\n次に開く設定画面で、scrcpy のフォルダー（scrcpy.exe と adb.exe があるところ）を指定してください。", "scrcpy is not bundled with this app.\n\nIn the settings window that opens next, specify the scrcpy folder (the one containing scrcpy.exe and adb.exe).", "此应用未附带 scrcpy。\n\n请在接下来打开的设置窗口中指定 scrcpy 文件夹（包含 scrcpy.exe 和 adb.exe 的文件夹）。")
            : L.T($"scrcpy.exe / adb.exe が見つかりません:\n{cfg.ScrcpyDir}\n\n次に開く設定画面で、scrcpy のフォルダーを指定してください。", $"scrcpy.exe / adb.exe not found:\n{cfg.ScrcpyDir}\n\nIn the settings window that opens next, specify the scrcpy folder.", $"找不到 scrcpy.exe / adb.exe：\n{cfg.ScrcpyDir}\n\n请在接下来打开的设置窗口中指定 scrcpy 文件夹。"));
        // scrcpy の場所を聞くだけなので、「保存」したら閉じて先へ進む（前と同じ流れ）
        SettingsWindow.Saved = () => DestroyWindow(MainWindow.Current);
        MainWindow.RunStandalone(MainWindow.Tab.Settings);
        SettingsWindow.Saved = null;
        cfg = Config.Load();
        // 初めての起動で、設定画面で scrcpy を指定してもらえたら、そのまま「はじめに」へ進む
        // （設定ファイルはもうできているので、ここで進まないと次の起動では案内が出ない）
        if (!firstRun || !File.Exists(Tools.Scrcpy(cfg)) || !File.Exists(Tools.Adb(cfg))) return 2;
    }
    if (!File.Exists(Config.FilePath)) cfg.Save();

    // パッケージ名は adb shell のコマンドとアイコンのファイル名に入る。形が正しくなければ、トレイに任せる前にも自分で開く前にも止める
    // （トレイが断ったのを「トレイが無い」と取り違えて、確かめないまま自分で開かないように）
    if (cmd is "app" or "record" && args.Length > 1 && !Helper.ValidPackage(args[1]))
    {
        Tools.Error(L.T($"アプリのパッケージ名が正しくありません: {args[1]}", $"Invalid app package name: {args[1]}", $"应用包名无效：{args[1]}"), diag: false);
        return 2;
    }

    switch (cmd)
    {
        case "mirror" when firstRun:
        case "welcome":
            return MainWindow.RunStandalone(MainWindow.Tab.Welcome);
        // 開く処理はトレイに任せる（通り道・つなぎ直しのため）。任せられなければ自分で開く
        case "mirror":
            return Tray.Forward("mirror", null) ? 0 : Launcher.Launch(cfg, null);
        case "app" when args.Length > 1:
            return Tray.Forward("app", args[1]) ? 0 : Launcher.Launch(cfg, args[1]);
        case "record":
            var recPkg = args.Length > 1 ? args[1] : null;
            return Tray.Forward("record", recPkg) ? 0 : Launcher.Launch(cfg, recPkg, record: true);
        case "tray":
            return Tray.Run(firstRun);
        case "setup":
            return MainWindow.RunStandalone(MainWindow.Tab.Apps);
        case "info":
            return MainWindow.RunStandalone(MainWindow.Tab.Home);
        case "open":
            // スタートメニューの「DroidWindow」から。初めてなら常駐して「はじめに」を開く。
            // そうでなければ常駐を始めて（もう動いていればそのまま）、常駐しているプロセスにホームを開いてもらう
            if (firstRun) return Tray.Run(true);
            return Tray.Forward("home", null) ? 0 : MainWindow.RunStandalone(MainWindow.Tab.Home);
        case "tcpip":
            Tools.EnsureConsole();
            return AdbCommand(cfg, ["tcpip", "5555"], L.T("固定ポート 5555 を設定しました（端末の再起動まで有効）。", "Set the fixed port 5555 (valid until the device restarts).", "已设置固定端口 5555（在设备重启前有效）。"));
        case "grant":
            Tools.EnsureConsole();
            return Grant(cfg);
        case "diag":
            // 不具合の報告に貼る診断情報を出す（トレイのメニューの「不具合を報告…」と同じ中身。最近のできごとはトレイにしか無い）
            Tools.EnsureConsole();
            Console.WriteLine(Diag.Report());
            return 0;
        case "status":
            Tools.EnsureConsole();
            var s = Connector.Resolve(cfg, Console.WriteLine);
            Console.WriteLine(s == null ? L.T("端末が見つかりません", "Device not found", "找不到设备") : L.T($"使用する端末: {s}", $"Using device: {s}", $"使用的设备：{s}"));
            return s == null ? 1 : 0;
        default:
            Tools.EnsureConsole();
            Console.WriteLine(L.T("使い方: DroidWindow [コマンド]", "Usage: DroidWindow [command]", "用法：DroidWindow [命令]"));
            Console.WriteLine(L.T("  (なし)          画面をミラーリング", "  (none)          Mirror the screen", "  (无)            镜像手机屏幕"));
            Console.WriteLine(L.T("  app <package>   アプリを独立ウィンドウで開く（--new-display --start-app）", "  app <package>   Open an app in its own window (--new-display --start-app)", "  app <package>   在独立窗口中打开应用（--new-display --start-app）"));
            Console.WriteLine(L.T("  record [package] 録画しながら開く（「ビデオ」の DroidWindow フォルダーに保存）", "  record [package] Open while recording (saved to the DroidWindow folder in Videos)", "  record [package] 打开并录屏（保存到“视频”中的 DroidWindow 文件夹）"));
            Console.WriteLine(L.T("  tray            タスクトレイに常駐（メニューからアプリを開く・選ぶ・スタートアップ登録）", "  tray            Stay in the system tray (open/choose apps, run at startup from the menu)", "  tray            常驻系统托盘（可从菜单打开/选择应用、设置开机启动）"));
            Console.WriteLine(L.T("  setup           アプリを選ぶ画面を開く", "  setup           Open the app chooser", "  setup           打开应用选择窗口"));
            Console.WriteLine(L.T("  info            接続状態とヘルパーの状態を表示（ヘルパーの導入もここから）", "  info            Show connection and helper app status (and install the helper app)", "  info            显示连接和助手应用状态（也可在此安装助手应用）"));
            Console.WriteLine(L.T("  welcome         はじめにの案内を開く", "  welcome         Open the getting-started guide", "  welcome         打开入门指南"));
            Console.WriteLine(L.T("  settings        設定画面を開く", "  settings        Open settings", "  settings        打开设置"));
            Console.WriteLine(L.T("  status          接続を試して結果を表示", "  status          Try connecting and show the result", "  status          尝试连接并显示结果"));
            Console.WriteLine(L.T("  diag            不具合の報告に貼る診断情報を表示（IP・シリアル番号・ユーザー名は伏せる）", "  diag            Show diagnostic information for bug reports (IP, serial and user name masked)", "  diag            显示用于问题报告的诊断信息（隐去 IP、序列号和用户名）"));
            Console.WriteLine(L.T("  tcpip           固定ポート 5555 を設定（USB 接続中に。Tailscale 経由用）", "  tcpip           Set fixed port 5555 (while on USB; for use via Tailscale)", "  tcpip           设置固定端口 5555（需 USB 连接；用于 Tailscale）"));
            Console.WriteLine(L.T("  grant           Android ヘルパーに WRITE_SECURE_SETTINGS を付与", "  grant           Grant WRITE_SECURE_SETTINGS to the Android helper app", "  grant           向 Android 助手应用授予 WRITE_SECURE_SETTINGS"));
            Console.WriteLine(L.T($"設定ファイル: {Config.FilePath}", $"Settings file: {Config.FilePath}", $"设置文件：{Config.FilePath}"));
            return 0;
    }
}
catch (Exception e)
{
    Tools.Error(e.Message);
    return 1;
}

// ヘルパーに権限を付与し、貼り付け用のユーザー補助サービスを有効にする（画面からは「接続状態」でも同じことができる）
static int Grant(Config cfg)
{
    var serial = Connector.Resolve(cfg, Console.WriteLine);
    if (serial == null) { Console.WriteLine(L.T("端末が見つかりません。", "Device not found.", "找不到设备。")); return 1; }
    Console.WriteLine(Helper.Grant(cfg, serial));
    return 0;
}

static int AdbCommand(Config cfg, string[] adbArgs, string ok)
{
    var serial = Connector.Resolve(cfg, Console.WriteLine);
    if (serial == null) { Console.WriteLine(L.T("端末が見つかりません。", "Device not found.", "找不到设备。")); return 1; }
    var (code, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, .. adbArgs]);
    Console.WriteLine(o.Trim());
    Console.WriteLine(code == 0 ? ok : L.T("失敗しました。", "Failed.", "失败。"));
    return code;
}
