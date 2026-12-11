using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// タスクトレイ常駐。メニューを開いたときだけ設定を読み、選ばれたときだけ接続する。
/// スマホとつながっているかは TrayStatus が見て、アイコン（つながっていなければ灰色）・ツールチップ・メニューの先頭に出す
internal static unsafe class Tray
{
    const uint WM_TRAY = WM_APP + 1, WM_STATUS = WM_APP + 2, WM_AUTOUPDATED = WM_APP + 3;
    const int ID_MIRROR = 1, ID_PICK = 2, ID_EXIT = 4, ID_WINDOW = 5, ID_RECORD_MIRROR = 8, ID_CONN = 9, ID_APP = 1000, ID_RECORD = 3000, ID_SIZE = 10000;
    /// 画面の形の選択肢（表示名, 大きさ/密度）。--new-display に渡す。
    /// 横長・正方形は密度を下げて（240dpi）、スマホ用の拡大表示ではなくタブレット／PC 向けの表示にする
    static readonly (string Label, string Size)[] Sizes =
    [
        (L.T("スマホと同じ（縦長）", "Same as phone (portrait)", "与手机相同（竖屏）"), ""),
        (L.T("横長 16:9（1920×1080）", "Landscape 16:9 (1920×1080)", "横屏 16:9（1920×1080）"), "1920x1080/240"),
        (L.T("横長 16:10（1920×1200）", "Landscape 16:10 (1920×1200)", "横屏 16:10（1920×1200）"), "1920x1200/240"),
        (L.T("正方形（1440×1440）", "Square (1440×1440)", "正方形（1440×1440）"), "1440x1440/240"),
    ];
    static nint _hwnd;
    static uint _taskbarCreated, _helperUpdate;
    static bool _updateShown;
    static volatile Action? _balloonClick;
    const uint NIF_INFO = 0x10, NIM_MODIFY = 1, NIIF_INFO = 1, NIIF_USER = 4, NIIF_LARGE_ICON = 0x20, NIN_BALLOONUSERCLICK = 0x405;
    static readonly object _balloonGate = new();
    static nint _balloonIcon; // 出している通知のアイコン。次の通知を出したら消す
    const string HelperUpdateMessage = "ScrcpyLauncherHelperUpdate";
    static List<PinnedApp> _menuApps = new();
    const uint WM_COPYDATA = 0x004A;

    [StructLayout(LayoutKind.Sequential)] struct COPYDATASTRUCT { public nint dwData; public uint cbData; public nint lpData; }

    /// このプロセスがトレイか（トレイのウィンドウを持っているか）
    public static bool InTray => _hwnd != 0;

    const string AppId = "DroidWindow";

    /// Windows の通知の差出人を「DroidWindow」と DroidWindow のアイコンにする（何もしないと exe の説明欄か名前で出る）。
    /// 個人版だけ: アプリの ID を名乗り、その名前とアイコンを HKCU の AppUserModelId に登録する。Store 版はパッケージの表示名とロゴが使われる。
    /// この登録はアンインストール（フォルダーを消す）では残る。名前とアイコンのパスだけで、害は無い
    static void RegisterAppId()
    {
        if (Shortcut.Packaged) return;
        try
        {
            var ico = Path.Combine(AppContext.BaseDirectory, "droidwindow.ico");
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId))
            {
                k.SetValue("DisplayName", "DroidWindow");
                if (File.Exists(ico)) k.SetValue("IconUri", ico);
            }
            SetCurrentProcessExplicitAppUserModelID(AppId);
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine("app id: " + e.Message); }
    }

    /// welcome: 初めての起動なら、メイン画面を「はじめに」のタブで開く
    public static int Run(bool welcome = false)
    {
        using var mutex = new Mutex(true, "scrcpy-launcher-tray", out var first);
        if (!first) return 0; // すでに常駐中

        RegisterAppId();
        RegisterClass("ScrcpyLauncherTray", &WndProc);
        _hwnd = CreateWindowExW(0, "ScrcpyLauncherTray", "DroidWindow", 0, 0, 0, 0, 0, 0, 0, HInstance, 0);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _helperUpdate = RegisterWindowMessageW(HelperUpdateMessage);
        AddIcon();
        var hwnd = _hwnd;
        TrayStatus.Start((was, now) => PostMessageW(hwnd, WM_STATUS, (nint)was, (nint)now), channel: true);
        KeyHook.Install();
        WindowMemory.Install();
        // 名前を変える前のスタートメニューのフォルダー「Phone」が残っていれば移す（ショートカットを作るのと同じロックの中で）
        // exe の名前を DroidWindow.exe に変える前の phonelaunch.exe が残っていれば、ショートカットを向け直して消す（個人版）
        new Thread(() => { try { lock (Picker.SyncLock) { Shortcut.MigrateOldExe(); Shortcut.MigrateOldFolder(); } } catch { } }) { IsBackground = true }.Start();
        if (welcome) MainWindow.Open(MainWindow.Tab.Welcome);
        // Tab や Enter をダイアログとして処理する（メイン画面・ペアリング画面のうち、前面にあるものを優先する）
        RunLoop(MainWindow.DialogWindow);
        RemoveIcon();
        if (_restart)
        {
            // このプロセスは、保存の後始末のスレッド（ショートカットの作り直しなど）が終わるまで残ることがある。
            // その間に古い画面やキーのフックが残らないよう、ここで片付ける
            KeyHook.Uninstall();
            if (MainWindow.Current != 0) DestroyWindow(MainWindow.Current);
            // 起動し直す（言語を変えたとき）。トレイのウィンドウはもう無く、ここでミューテックスも手放してから新しいトレイを起動するので、
            // 新しいトレイが「すでに常駐中」と思って終わることはない
            mutex.ReleaseMutex();
            mutex.Dispose();
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "tray") { UseShellExecute = false }); }
            catch (Exception e) { Tools.Error(e.Message); }
        }
        return 0;
    }

    static bool _restart;

    /// トレイを起動し直す（トレイのスレッドから）。トレイのウィンドウを閉じ、Run の終わりで新しいトレイを起動する
    public static void Restart()
    {
        if (_hwnd == 0) return;
        _restart = true;
        PostMessageW(_hwnd, WM_CLOSE, 0, 0);
    }

    /// 別のプロセスで動いているトレイに、起動し直してもらう。トレイが動いていなければ何もしない（次に起動したときに反映される）
    public static void RequestRestart()
    {
        var tray = FindWindowW("ScrcpyLauncherTray", null);
        if (tray != 0) Send(tray, "restart\t");
    }

    /// トレイが動いていなければ起動する（ショートカットから直接アプリを開いたとき用）
    public static void EnsureRunning()
    {
        if (Mutex.TryOpenExisting("scrcpy-launcher-tray", out var m)) { m.Dispose(); return; }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "tray") { UseShellExecute = false });
    }

    static NOTIFYICONDATAW IconData()
    {
        var d = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _hwnd, uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP, uCallbackMessage = WM_TRAY, hIcon = TrayStatus.Icon,
        };
        var tip = "DroidWindow\n" + TrayStatus.Text;
        for (int i = 0; i < Math.Min(tip.Length, 127); i++) d.szTip[i] = tip[i];
        return d;
    }

    /// ショートカットなど、トレイ以外のプロセスから開くときは、開く処理をトレイに任せる
    /// （トレイで開くと、通り道・つなぎ直しが使える）。トレイが動いていなければ起動して、ウィンドウができるまで最大 5 秒待つ。
    /// 任せられなければ false（呼び出し側が自分で開く）
    public static bool Forward(string command, string? package)
    {
        EnsureRunning();
        nint tray = 0;
        for (int i = 0; i < 50 && (tray = FindWindowW("ScrcpyLauncherTray", null)) == 0; i++) Thread.Sleep(100);
        if (tray == 0) return false;
        // トレイのプロセスが窓を前に出せるようにする（スタートメニューから開いたのはこちらなので、前面に出す権利を渡す）
        GetWindowThreadProcessId(tray, out var trayPid);
        AllowSetForegroundWindow((int)trayPid);
        return Send(tray, command + "\t" + (package ?? ""));
    }

    static bool Send(nint tray, string text)
    {
        fixed (char* p = text)
        {
            var cds = new COPYDATASTRUCT { dwData = 0x53434C31 /* "SCL1" */, cbData = (uint)(text.Length * 2), lpData = (nint)p };
            // トレイが固まっていても、ショートカットのプロセスが待ち続けないよう 5 秒で諦める（SMTO_ABORTIFHUNG）
            return SendMessageTimeoutW(tray, WM_COPYDATA, 0, (nint)(&cds), 0x2, 5000, out var r) != 0 && r == 1;
        }
    }

    /// Forward で届いた依頼。コマンドとパッケージ名の形だけ受け付ける（同じユーザーのプロセスからしか届かない）
    static bool Accept(COPYDATASTRUCT* cds)
    {
        if (cds->dwData != 0x53434C31 || cds->cbData > 1024 || cds->cbData % 2 != 0) return false;
        var parts = new string((char*)cds->lpData, 0, (int)cds->cbData / 2).Split('\t');
        if (parts.Length != 2) return false;
        string? pkg = parts[1] == "" ? null : parts[1];
        if (pkg != null && (pkg.Length > 255 || !pkg.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'))) return false;
        switch (parts[0])
        {
            case "mirror" when pkg == null: Background(null); return true;
            case "app" when pkg != null: Background(pkg); return true;
            case "record": Background(pkg, true); return true;
            case "restart" when pkg == null: Restart(); return true;
            case "home" when pkg == null: OpenHome(); return true;
            default: return false;
        }
    }

    /// アプリ（package が null ならスマホの画面そのまま）を開く（トレイのスレッドから。メイン画面のボタンなど）
    public static void Launch(string? package) => Background(package);

    static void OpenHome() => MainWindow.Open(MainWindow.Tab.Home);

    /// 「ヘルパーの更新があります」をトレイの通知で出してもらう。アプリを開くのはトレイ以外のプロセス（ショートカット）のこともあるので、
    /// トレイのウィンドウにメッセージを送る。トレイが動いていなければ何もしない（次に開いたときに出る）
    public static void NotifyHelperUpdate()
    {
        var tray = FindWindowW("ScrcpyLauncherTray", null);
        if (tray != 0) PostMessageW(tray, RegisterWindowMessageW(HelperUpdateMessage), 0, 0);
    }

    /// 通知はトレイを起動している間に 1 回だけ（アプリを開くたびには出さない）
    static void ShowHelperUpdate()
    {
        if (_updateShown) return;
        _updateShown = true;
        Balloon(L.T("スマホのヘルパーに更新があります", "An update for the phone helper app is available", "手机助手应用有可用更新"),
            L.T($"新しい版（{Helper.BundledVersion}）を入れると、すべての機能が使えます。ここをクリックすると、更新する画面を開きます。", $"Install the new version ({Helper.BundledVersion}) to use all features. Click here to open the update window.", $"安装新版本（{Helper.BundledVersion}）即可使用全部功能。点击此处打开更新窗口。"),
            OpenHome);
    }

    /// トレイの通知を出す。onClick は通知を押したときに（トレイのスレッドで）呼ぶ。トレイのプロセスからだけ呼べる。
    /// Windows の「通知を押した」には、どの通知かの情報が無い。押して動くのは最後に出した通知だけ（前の通知を押しても最後の通知の動きになる）。
    /// icon: 通知に大きく出す画像（PNG。スマホのアプリのアイコン）。読めなければ DroidWindow のアイコン
    public static void Balloon(string title, string text, Action? onClick, string? icon = null)
    {
        if (_hwnd == 0) return; // トレイ以外のプロセス（ショートカットから開いたとき）では出さない
        lock (_balloonGate)
        {
            _balloonClick = onClick;
            var d = IconData();
            d.uFlags = NIF_INFO;
            d.dwInfoFlags = NIIF_INFO;
            var h = icon == null ? 0 : Gp.IconFromPng(icon, GetSystemMetrics(11 /* SM_CXICON */));
            if (h != 0)
            {
                d.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON;
                d.hBalloonIcon = h;
            }
            for (int i = 0; i < Math.Min(title.Length, 63); i++) d.szInfoTitle[i] = title[i];
            for (int i = 0; i < Math.Min(text.Length, 255); i++) d.szInfo[i] = text[i];
            Shell_NotifyIconW(NIM_MODIFY, d);
            // 前の通知のアイコンは、次の通知に置き換わってから消す（Windows は出す時に写しを取るが、念のため出している間は残す）
            if (_balloonIcon != 0) DestroyIcon(_balloonIcon);
            _balloonIcon = h;
        }
    }

    /// スマホの通知を押したとき: そのアプリを PC で開き（選んでいないアプリも）、通知に開く画面があれば（id が 0 でない）
    /// ヘルパーにその画面を PC のウィンドウ（scrcpy の仮想ディスプレイ）で開いてもらう。開けなければアプリの最初の画面のまま
    public static void OpenNotice(string package, string label, string serial, int id) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try
        {
            var cfg = Config.Load();
            // Launch は仮想ディスプレイができるのを待ってから戻る。別の端末で開いたなら、その端末には番号が無いので送らない
            if (Launcher.Launch(cfg, package, false, label) == 0 && id > 0 && Launcher.LastSerial == serial)
                Helper.OpenNotice(cfg, serial, id);
        }
        catch (Exception e) { Tools.Error(e.Message); }
    });

    static DateTime _lastStatusBalloon;

    /// アイコンとツールチップを今の状態にし、つながった・切れたときは通知も出す。
    /// 起動直後の「探しています」からの変化では出さない。つながる・切れるを繰り返すときに通知が続かないよう、5 分に 1 回まで
    static void StatusChanged(TrayStatus.State was, TrayStatus.State now)
    {
        Shell_NotifyIconW(NIM_MODIFY, IconData());
        MainWindow.StatusChanged(); // メイン画面が開いていれば、接続状態の表示も変える
        bool on = now is TrayStatus.State.Usb or TrayStatus.State.Wifi;
        if (on && !(was is TrayStatus.State.Usb or TrayStatus.State.Wifi)) StartAutoUpdate();
        bool change = (was == TrayStatus.State.None && on) || (was is TrayStatus.State.Usb or TrayStatus.State.Wifi && now == TrayStatus.State.None);
        if (!change || DateTime.UtcNow - _lastStatusBalloon < TimeSpan.FromMinutes(5)) return;
        _lastStatusBalloon = DateTime.UtcNow;
        if (on)
            Balloon(L.T("スマホとつながりました", "Connected to your phone", "已连接手机"), TrayStatus.TextFor(now), null);
        else
            Balloon(L.T("スマホとの接続が切れました", "Disconnected from your phone", "与手机的连接已断开"),
                L.T("アプリを開くと、つなぎ直します。", "Open an app to reconnect.", "打开应用即可重新连接。"), OpenHome);
    }

    static int _autoUpdating;
    static bool _autoUpdateFailed;

    /// つながったら、ヘルパーが古ければ裏で更新する。失敗したら（署名違いなど）このトレイの間は繰り返さず、更新の画面へ案内する
    static void StartAutoUpdate()
    {
        if (_autoUpdateFailed || Interlocked.Exchange(ref _autoUpdating, 1) == 1) return;
        new Thread(() =>
        {
            try
            {
                var cfg = Config.Load();
                var serial = Connector.Resolve(cfg, useFallback: false);
                if (serial == null || !Helper.AutoUpdate(cfg, serial, out var msg)) return;
                TrayStatus.Relink(); // 入れ直したあとは念のため通り道を作り直す（通知の転送のオン・オフもヘルパーへ伝え直す）
                bool ok = !Helper.IsOutdated(Helper.GetStatus(cfg, serial).Version);
                if (!ok) _autoUpdateFailed = true;
                var title = ok ? L.T($"スマホのヘルパーを {Helper.BundledVersion} に更新しました", $"Updated the phone helper app to {Helper.BundledVersion}", $"已将手机助手应用更新到 {Helper.BundledVersion}")
                               : L.T("スマホのヘルパーを更新できませんでした", "Couldn’t update the phone helper app", "无法更新手机助手应用");
                _pendingBalloon = (title, ok ? "" : msg);
                PostMessageW(_hwnd, WM_AUTOUPDATED, 0, 0);
            }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine("helper auto-update: " + e); }
            finally { Interlocked.Exchange(ref _autoUpdating, 0); }
        }) { IsBackground = true }.Start();
    }
    static (string Title, string Text) _pendingBalloon;

    static void AddIcon() => Shell_NotifyIconW(NIM_ADD, IconData());
    static void RemoveIcon() => Shell_NotifyIconW(NIM_DELETE, IconData());

    static void ShowMenu()
    {
        var cfg = Config.Load();
        _menuApps = cfg.PinnedApps.ToList();
        var m = CreatePopupMenu();
        // 先頭に今の接続状態（押すとメイン画面のホーム）
        AppendMenuW(m, MF_STRING, ID_CONN, (TrayStatus.Connected ? "● " : "○ ") + TrayStatus.Text);
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        foreach (var (app, i) in _menuApps.Select((a, i) => (a, i)))
            AppendMenuW(m, MF_STRING, ID_APP + i, app.Name.Replace("&", "&&")); // 「H&M」などの & がアクセスキーにならないように
        if (_menuApps.Count == 0) AppendMenuW(m, MF_STRING | MF_GRAYED, 0, L.T("（アプリ未登録）", "(No apps added)", "（未添加应用）"));
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        AppendMenuW(m, MF_STRING, ID_MIRROR, L.T("スマホの画面をそのまま表示", "Mirror the phone screen", "镜像手机屏幕"));
        if (_menuApps.Count > 0)
        {
            // アプリごとの画面の形（次に開いたときから反映）
            var shape = CreatePopupMenu();
            for (int i = 0; i < _menuApps.Count; i++)
            {
                var sub = CreatePopupMenu();
                for (int j = 0; j < Sizes.Length; j++)
                    AppendMenuW(sub, MF_STRING | (_menuApps[i].Size == Sizes[j].Size ? MF_CHECKED | MF_RADIOCHECK : 0),
                        ID_SIZE + i * 10 + j, Sizes[j].Label);
                AppendMenuW(shape, MF_POPUP, sub, _menuApps[i].Name);
            }
            AppendMenuW(m, MF_POPUP, shape, L.T("アプリの画面の形", "App window shape", "应用窗口形状"));
        }
        // 録画して開く（アプリごと・スマホの画面）
        var rec = CreatePopupMenu();
        for (int i = 0; i < _menuApps.Count; i++) AppendMenuW(rec, MF_STRING, ID_RECORD + i, _menuApps[i].Name);
        AppendMenuW(rec, MF_STRING, ID_RECORD_MIRROR, L.T("スマホの画面をそのまま", "Phone screen (mirror)", "手机屏幕（镜像）"));
        AppendMenuW(m, MF_POPUP, rec, L.T("録画して開く", "Open and record", "打开并录屏"));
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        // 接続状態・設定・はじめにの案内・Windows 起動時の開始は、メイン画面のタブにまとめた
        AppendMenuW(m, MF_STRING, ID_PICK, L.T("アプリを選ぶ…", "Choose apps…", "选择应用…"));
        AppendMenuW(m, MF_STRING, ID_WINDOW, L.T("DroidWindow の画面を開く…", "Open DroidWindow window…", "打开 DroidWindow 窗口…"));
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        AppendMenuW(m, MF_STRING, ID_EXIT, L.T("終了", "Exit", "退出"));

        GetCursorPos(out var p);
        SetForegroundWindow(_hwnd); // これが無いとメニュー外クリックで閉じない
        int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, p.X, p.Y, 0, _hwnd, 0);
        DestroyMenu(m);
        Handle(cmd);
    }

    static void Handle(int cmd)
    {
        switch (cmd)
        {
            case ID_MIRROR: Background(null); break;
            case ID_RECORD_MIRROR: Background(null, true); break;
            case >= ID_RECORD when cmd - ID_RECORD < _menuApps.Count: Background(_menuApps[cmd - ID_RECORD].Package, true); break;
            case ID_PICK: MainWindow.Open(MainWindow.Tab.Apps); break;
            case ID_WINDOW or ID_CONN: OpenHome(); break;
            case ID_EXIT: DestroyWindow(_hwnd); break;
            case >= ID_SIZE when (cmd - ID_SIZE) / 10 < _menuApps.Count && (cmd - ID_SIZE) % 10 < Sizes.Length:
                SetSize(_menuApps[(cmd - ID_SIZE) / 10].Package, Sizes[(cmd - ID_SIZE) % 10].Size);
                break;
            case >= ID_APP when cmd - ID_APP < _menuApps.Count: Background(_menuApps[cmd - ID_APP].Package); break;
        }
    }

    static void SetSize(string package, string size)
    {
        var cfg = Config.Load();
        var app = cfg.PinnedApps.FirstOrDefault(p => p.Package == package);
        if (app == null) return;
        app.Size = size;
        app.Window = ""; // 形が変わると前の大きさは合わないので、覚えた大きさは捨てる
        cfg.Save();
    }

    /// 接続は数秒かかることがあるので、メニューを固めないよう別スレッドで
    static void Background(string? package, bool record = false) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try { Launcher.Launch(Config.Load(), package, record); }
        catch (Exception e) { Tools.Error(e.Message); }
    });

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        // 左クリックはメイン画面（ホーム）、右クリックはすぐ使う項目のメニュー
        if (msg == WM_TRAY && (uint)l == WM_LBUTTONUP) { OpenHome(); return 0; }
        if (msg == WM_TRAY && (uint)l == WM_RBUTTONUP) { ShowMenu(); return 0; }
        if (msg == WM_TRAY && (uint)l == NIN_BALLOONUSERCLICK)
        {
            // ここで例外が漏れるとトレイごと落ちる
            try { _balloonClick?.Invoke(); } catch (Exception e) { Tools.Error(e.Message); }
            return 0;
        }
        if (msg == _helperUpdate && _helperUpdate != 0) { ShowHelperUpdate(); return 0; }
        if (msg == WM_AUTOUPDATED)
        {
            var (title, text) = _pendingBalloon;
            Balloon(title, text == "" ? L.T("新しい機能が使えます。", "New features are ready.", "新功能已可使用。") : text, text == "" ? null : OpenHome);
            MainWindow.StatusChanged();
            return 0;
        }
        if (msg == WM_STATUS) { StatusChanged((TrayStatus.State)w, (TrayStatus.State)l); return 0; }
        if (msg == WM_COPYDATA) return Accept((COPYDATASTRUCT*)l) ? 1 : 0;
        if (msg == _taskbarCreated && _taskbarCreated != 0) { AddIcon(); return 0; } // Explorer 再起動時に戻す
        if (msg == WM_DESTROY) { PostQuitMessage(0); return 0; }
        return DefWindowProcW(h, msg, w, l);
    }
}
