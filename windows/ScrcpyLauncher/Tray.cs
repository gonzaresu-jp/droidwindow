using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// タスクトレイ常駐。メニューを開いたときだけ設定を読み、選ばれたときだけ接続する。
/// スマホとつながっているかは TrayStatus が見て、アイコン（つながっていなければ灰色）・ツールチップ・メニューの先頭に出す
internal static unsafe class Tray
{
    const uint WM_TRAY = WM_APP + 1, WM_STATUS = WM_APP + 2, WM_AUTOUPDATED = WM_APP + 3;
    const int ID_MIRROR = 1, ID_PICK = 2, ID_EXIT = 4, ID_WINDOW = 5, ID_BUY = 6, ID_RECORD_MIRROR = 8, ID_CONN = 9, ID_REPORT = 7,
        ID_FOLDER_PICS = 10, ID_FOLDER_VIDEOS = 11, ID_STOP_RING = 12, ID_APP = 1000, ID_RECORD = 3000, ID_SIZE = 10000;
    /// 画面の形の選択肢（表示名, 大きさ/密度）。--new-display に渡す。
    /// 横長・正方形は密度を下げて（240dpi）、スマホ用の拡大表示ではなくタブレット／PC 向けの表示にする
    internal static readonly (string Label, string Size)[] Sizes =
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
    const uint NIF_INFO = 0x10, NIM_MODIFY = 1, NIIF_INFO = 1, NIIF_USER = 4, NIIF_NOSOUND = 0x10, NIIF_LARGE_ICON = 0x20, NIN_BALLOONUSERCLICK = 0x405;
    static readonly object _balloonGate = new();
    static nint _balloonIcon; // 出している通知のアイコン。次の通知を出したら消す
    static object? _balloonOwner; // 出している通知の印（ClearBalloon で、その通知がまだ最後の通知のときだけ消すため）
    const string HelperUpdateMessage = "ScrcpyLauncherHelperUpdate";
    static List<PinnedApp> _menuApps = new();
    static List<(string Hw, string Name)> _menuPhones = new();
    // 「スマホ」のメニュー。ID_PHONE + i: 使うスマホ、ID_CUT + i: 切る、ID_RESUME + i: つなぐ、ID_FORGET + i: 一覧から外す（i は _menuPhones の番号）
    const int ID_PHONE_AUTO = 50, ID_PHONE = 51, ID_PHONE_ADD = 49, ID_CUT = 100, ID_RESUME = 150, ID_FORGET = 200, MaxPhones = 40;
    const uint WM_COPYDATA = 0x004A;

    [StructLayout(LayoutKind.Sequential)] internal struct COPYDATASTRUCT { public nint dwData; public uint cbData; public nint lpData; }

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
        // Store 版: ライセンスを裏で読んでおく（トレイのメニューの「購入…」、ホームの表示のため）
        License.RefreshInBackground(MainWindow.PostPhoneChanged);
        KeyHook.Install();
        WindowMemory.Install();
        // 名前を変える前のスタートメニューのフォルダー「Phone」が残っていれば移す（ショートカットを作るのと同じロックの中で）
        // exe の名前を DroidWindow.exe に変える前の phonelaunch.exe が残っていれば、ショートカットを向け直して消す（個人版）
        new Thread(() => { try { lock (Picker.SyncLock) { Shortcut.MigrateOldExe(); Shortcut.MigrateOldFolder(); } } catch { } }) { IsBackground = true }.Start();
        if (welcome) MainWindow.Open(MainWindow.Tab.Welcome);
        // Tab や Enter をダイアログとして処理する（メイン画面・ペアリング画面のうち、前面にあるものを優先する）
        RunLoop(MainWindow.DialogWindow);
        // メッセージを回さなくなったスレッドにキーのフックが残ると、Windows 全体のキー入力が 1 打ごとに遅れる。
        // 後片付け（Channel.Goodbye は adb を呼ぶので数秒かかる）より前に、必ず外す。トレイのアイコンは WM_DESTROY で消した
        KeyHook.Uninstall();
        WindowMemory.Uninstall();
        try { Channel.Goodbye(Config.Load()); } catch { }
        if (_restart)
        {
            // このプロセスは、保存の後始末のスレッド（ショートカットの作り直しなど）が終わるまで残ることがある。
            // その間に古い画面が残らないよう、ここで片付ける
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
        if (RequestText(cds) is not { } text) return false;
        var parts = text.Split('\t');
        if (parts.Length != 2) return false;
        string? pkg = parts[1] == "" ? null : parts[1];
        if (pkg != null && !Helper.ValidPackage(pkg)) return false;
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

    /// 依頼の文字列。中身の無い・ポインタの無い・長さのおかしい依頼は読まずに null（読みに行くとトレイごと落ちる）
    internal static string? RequestText(COPYDATASTRUCT* cds)
    {
        if (cds == null || cds->dwData != 0x53434C31 || cds->cbData == 0 || cds->lpData == 0 || cds->cbData > 1024 || cds->cbData % 2 != 0) return null;
        return new string((char*)cds->lpData, 0, (int)cds->cbData / 2);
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
    /// diag: 不具合の報告（Diag）に残すか。スマホの通知の中身やスマホの名前は残さない。
    /// silent: Windows の通知の音を鳴らさない（着信音を鳴らしているとき。Ringer）。owner: あとで ClearBalloon で消すときの印
    public static void Balloon(string title, string text, Action? onClick, string? icon = null, bool diag = true, bool silent = false, object? owner = null)
    {
        if (_hwnd == 0) return; // トレイ以外のプロセス（ショートカットから開いたとき）では出さない
        if (diag) Diag.Note($"notice: {title} / {text}".Replace('\n', ' '));
        lock (_balloonGate)
        {
            _balloonClick = onClick;
            _balloonOwner = owner;
            var d = IconData();
            d.uFlags = NIF_INFO;
            d.dwInfoFlags = NIIF_INFO;
            var h = icon == null ? 0 : Gp.IconFromPng(icon, GetSystemMetrics(11 /* SM_CXICON */));
            if (h != 0)
            {
                d.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON;
                d.hBalloonIcon = h;
            }
            if (silent) d.dwInfoFlags |= NIIF_NOSOUND;
            for (int i = 0; i < Math.Min(title.Length, 63); i++) d.szInfoTitle[i] = title[i];
            for (int i = 0; i < Math.Min(text.Length, 255); i++) d.szInfo[i] = text[i];
            Shell_NotifyIconW(NIM_MODIFY, d);
            // 前の通知のアイコンは、次の通知に置き換わってから消す（Windows は出す時に写しを取るが、念のため出している間は残す）
            if (_balloonIcon != 0) DestroyIcon(_balloonIcon);
            _balloonIcon = h;
        }
    }

    /// owner の印で出した通知が、まだ最後に出した通知なら消す（着信が終わったとき。Ringer）。
    /// あとから別の通知が出ていれば、そちらは消さない。Windows の通知センターに残った分が消えるかは Windows による
    public static void ClearBalloon(object? owner)
    {
        if (_hwnd == 0 || owner == null) return;
        lock (_balloonGate)
        {
            if (!ReferenceEquals(_balloonOwner, owner)) return;
            _balloonOwner = null;
            _balloonClick = null;
            var d = IconData();
            d.uFlags = NIF_INFO; // 本文を空にすると、出ている通知が消える（Shell_NotifyIcon の決まり）
            Shell_NotifyIconW(NIM_MODIFY, d);
        }
    }

    /// スマホの通知を押したとき: そのアプリを PC で開き（選んでいないアプリも）、通知に開く画面があれば（id が 0 でない）
    /// ヘルパーにその画面を PC のウィンドウ（scrcpy の仮想ディスプレイ）で開いてもらう。開けなければアプリの最初の画面のまま
    public static void OpenNotice(string package, string label, string serial, int id) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try
        {
            var cfg = Config.Load();
            // 通知が来たスマホで開く（スマホが複数つながっていても、別のスマホで開かない）。
            // Launch は仮想ディスプレイができるのを待ってから戻る。開いた画面の番号を渡して、そこに開いてもらう
            // （ほかの PC・ほかのウィンドウに割り込まないように）
            var opened = new Launcher.Opened();
            serial = Channel.OnlineSerialOf(cfg, serial, loneFallback: false) ?? serial; // USB を抜いて Wi-Fi だけになっていても、同じスマホで開く
            if (Launcher.Launch(cfg, package, false, label, target: serial, opened: opened) == 0 && id > 0)
            {
                var (ok, err) = Helper.OpenNotice(cfg, opened.Serial ?? serial, id, Launcher.DisplayOf(opened.Pid, 3000));
                if (!ok && err != null)
                    Balloon(L.T("通知の画面を開けませんでした", "Couldn’t open the notification screen", "无法打开通知页面"),
                        L.T($"アプリの最初の画面を開きました（{err}）。", $"Opened the app’s main screen instead ({err}).", $"已改为打开应用主界面（{err}）。"), null);
            }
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
        // つなぎ直しから戻っただけ（一時的に切れた）なら、更新の確認も通知もしない
        if (on && !(was is TrayStatus.State.Usb or TrayStatus.State.Wifi or TrayStatus.State.Reconnecting)) StartAutoUpdate();
        bool change = (was == TrayStatus.State.None && on) || (was is TrayStatus.State.Usb or TrayStatus.State.Wifi or TrayStatus.State.Reconnecting && now == TrayStatus.State.None);
        if (!change || DateTime.UtcNow - _lastStatusBalloon < TimeSpan.FromMinutes(5)) return;
        _lastStatusBalloon = DateTime.UtcNow;
        if (on)
            Balloon(L.T("スマホとつながりました", "Connected to your phone", "已连接手机"), TrayStatus.TextFor(now), null);
        else
            Balloon(L.T("スマホとの接続が切れました", "Disconnected from your phone", "与手机的连接已断开"),
                L.T("アプリを開くと、つなぎ直します。", "Open an app to reconnect.", "打开应用即可重新连接。"), OpenHome);
    }

    static int _autoUpdating;
    static volatile bool _autoUpdateFailed;

    /// つながったら、ヘルパーが古ければ裏で更新する。失敗したら（署名違いなど）このトレイの間は繰り返さず、更新の画面へ案内する
    static void StartAutoUpdate()
    {
        if (_autoUpdateFailed || Interlocked.Exchange(ref _autoUpdating, 1) == 1) return;
        new Thread(() =>
        {
            try
            {
                var cfg = Config.Load();
                var serial = Connector.Resolve(cfg, useFallback: false, discover: cfg.AutoConnectWifi);
                if (serial == null || !Helper.AutoUpdate(cfg, serial, out var msg)) return;
                TrayStatus.Relink(); // 入れ直したあとは念のため通り道を作り直す（通知の転送のオン・オフもヘルパーへ伝え直す）
                // 版が読めない（入れられなかった・途中で切れた）ときも失敗とする（IsOutdated(null) は false なので、そのままだと「更新しました」と出る）
                var version = Helper.GetStatus(cfg, serial).Version;
                bool ok = version != null && !Helper.IsOutdated(version);
                if (!ok) _autoUpdateFailed = true;
                var title = ok ? L.T($"スマホのヘルパーを {Helper.BundledVersion} に更新しました", $"Updated the phone helper app to {Helper.BundledVersion}", $"已将手机助手应用更新到 {Helper.BundledVersion}")
                               : L.T("スマホのヘルパーを更新できませんでした", "Couldn’t update the phone helper app", "无法更新手机助手应用");
                _pendingBalloon = new(title, ok ? "" : msg);
                PostMessageW(_hwnd, WM_AUTOUPDATED, 0, 0);
            }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine("helper auto-update: " + e); }
            finally { Interlocked.Exchange(ref _autoUpdating, 0); }
        }) { IsBackground = true }.Start();
    }
    /// 裏のスレッドが作り、トレイのスレッドが出す通知（2 つの文を一度に差し替える。途中の組み合わせを読まないように）
    sealed record PendingBalloon(string Title, string Text);
    static volatile PendingBalloon? _pendingBalloon;

    static void AddIcon() => Shell_NotifyIconW(NIM_ADD, IconData());
    static void RemoveIcon() => Shell_NotifyIconW(NIM_DELETE, IconData());

    static void ShowMenu()
    {
        var cfg = Config.Load();
        _menuApps = cfg.PinnedApps.ToList();
        var m = CreatePopupMenu();
        // 着信が鳴っている間は、いちばん上に止める項目を出す（電話に出ずに PC 側で鳴り終わらせるとき）
        if (Ringer.IsRinging)
        {
            AppendMenuW(m, MF_STRING, ID_STOP_RING, L.T("着信音を止める", "Stop ringing", "停止响铃"));
            AppendMenuW(m, MF_SEPARATOR, 0, null);
        }
        // 先頭に今の接続状態（押すとメイン画面のホーム）
        AppendMenuW(m, MF_STRING, ID_CONN, (TrayStatus.Connected ? "● " : "○ ") + TrayStatus.Text);
        // Store 版の体験中・体験期間が終わったとき
        if (License.Cached() is { Kind: not License.Kind.Full } lic) AppendMenuW(m, MF_STRING, ID_BUY, License.BuyLabel(lic));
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
                AppendMenuW(shape, MF_POPUP, sub, _menuApps[i].Name.Replace("&", "&&"));
            }
            AppendMenuW(m, MF_POPUP, shape, L.T("アプリの画面の形", "App window shape", "应用窗口形状"));
        }
        // 録画して開く（アプリごと・スマホの画面）
        var rec = CreatePopupMenu();
        for (int i = 0; i < _menuApps.Count; i++) AppendMenuW(rec, MF_STRING, ID_RECORD + i, _menuApps[i].Name.Replace("&", "&&"));
        AppendMenuW(rec, MF_STRING, ID_RECORD_MIRROR, L.T("スマホの画面をそのまま", "Phone screen (mirror)", "手机屏幕（镜像）"));
        // スクリーンショット・録画の保存先を開く
        AppendMenuW(rec, MF_SEPARATOR, 0, null);
        AppendMenuW(rec, MF_STRING, ID_FOLDER_PICS, L.T("スクリーンショットの保存先を開く", "Open screenshots folder", "打开截图文件夹"));
        AppendMenuW(rec, MF_STRING, ID_FOLDER_VIDEOS, L.T("録画の保存先を開く", "Open recordings folder", "打开录像文件夹"));
        AppendMenuW(m, MF_POPUP, rec, L.T("録画して開く", "Open and record", "打开并录屏"));
        // スマホを選ぶ・切る・つなぐ・足す・一覧から外す
        AppendMenuW(m, MF_POPUP, PhoneMenu(cfg), L.T("スマホ", "Phones", "手机"));
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        // 接続状態・設定・はじめにの案内・Windows 起動時の開始は、メイン画面のタブにまとめた
        AppendMenuW(m, MF_STRING, ID_PICK, L.T("アプリを選ぶ…", "Choose apps…", "选择应用…"));
        AppendMenuW(m, MF_STRING, ID_WINDOW, L.T("DroidWindow の画面を開く…", "Open DroidWindow window…", "打开 DroidWindow 窗口…"));
        AppendMenuW(m, MF_STRING, ID_REPORT, L.T("不具合を報告…", "Report a problem…", "报告问题…"));
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        AppendMenuW(m, MF_STRING, ID_EXIT, L.T("終了", "Exit", "退出"));

        GetCursorPos(out var p);
        SetForegroundWindow(_hwnd); // これが無いとメニュー外クリックで閉じない
        int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, p.X, p.Y, 0, _hwnd, 0);
        DestroyMenu(m);
        Handle(cmd);
    }

    /// 「スマホ」のメニュー。2 台以上を知っていれば使うスマホを選べる。つながっているスマホは切れ、切ったスマホはまたつなげる
    static nint PhoneMenu(Config cfg)
    {
        _menuPhones = Phones.Known(cfg).Take(MaxPhones).ToList();
        var m = CreatePopupMenu();
        string Name(int i) => _menuPhones[i].Name.Replace("&", "&&"); // 「&」がアクセスキーにならないように
        if (_menuPhones.Count >= 2)
        {
            AppendMenuW(m, MF_STRING | (cfg.CurrentPhone == "" ? MF_CHECKED | MF_RADIOCHECK : 0), ID_PHONE_AUTO,
                L.T("自動（USB のスマホを先に）", "Automatic (USB phone first)", "自动（优先 USB 手机）"));
            for (int i = 0; i < _menuPhones.Count; i++)
                AppendMenuW(m, MF_STRING | (cfg.CurrentPhone == _menuPhones[i].Hw ? MF_CHECKED | MF_RADIOCHECK : 0), ID_PHONE + i,
                    Name(i) + (cfg.PausedPhones.Contains(_menuPhones[i].Hw) ? L.T("（切っています）", " (disconnected)", "（已断开）") : ""));
            AppendMenuW(m, MF_SEPARATOR, 0, null);
        }
        // つながっているスマホは「切る」、切ったスマホは「つなぐ」
        var online = TrayStatus.OnlineHardware; // 見張りのスレッドが見たもの（ここで adb を呼んでメニューを待たせない）
        for (int i = 0; i < _menuPhones.Count; i++)
        {
            var hw = _menuPhones[i].Hw;
            if (cfg.PausedPhones.Contains(hw))
                AppendMenuW(m, MF_STRING, ID_RESUME + i, L.T($"「{Name(i)}」につなぐ", $"Connect “{Name(i)}”", $"连接“{Name(i)}”"));
            else if (online.Contains(hw))
                AppendMenuW(m, MF_STRING, ID_CUT + i, L.T($"「{Name(i)}」を切る", $"Disconnect “{Name(i)}”", $"断开“{Name(i)}”"));
        }
        AppendMenuW(m, MF_STRING, ID_PHONE_ADD, L.T("新しいスマホをつなぐ…", "Connect a new phone…", "连接新手机…"));
        if (_menuPhones.Count > 0)
        {
            var forget = CreatePopupMenu();
            for (int i = 0; i < _menuPhones.Count; i++) AppendMenuW(forget, MF_STRING, ID_FORGET + i, Name(i));
            AppendMenuW(m, MF_POPUP, forget, L.T("一覧から外す", "Remove from list", "从列表中移除"));
        }
        return m;
    }

    /// ホームの「スマホ…」から。押した位置にメニューを出す
    public static void ChoosePhone(nint owner)
    {
        var m = PhoneMenu(Config.Load());
        GetCursorPos(out var p);
        int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, p.X, p.Y, 0, owner, 0);
        DestroyMenu(m);
        if (cmd != 0) Handle(cmd);
    }

    static void UsePhone(string hw)
    {
        Phones.Select(hw);
        TrayStatus.Relink(); // 状態をすぐ調べ直す
        MainWindow.PhoneChanged();
        if (hw != "") ThreadPool.QueueUserWorkItem(_ => { try { Connector.ConnectPhone(Config.Load(), hw); TrayStatus.Kick(); } catch { } });
    }

    /// 切る・つなぐ・一覧から外すは adb を待つので、別スレッドで。終わったらホームとトレイの表示を直す
    static void PhoneAction(string hw, string name, int kind) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try
        {
            // 切る・一覧から外すは、USB でつながっていると切れない（false）
            bool done = kind switch { ID_CUT => Phones.Disconnect(hw), ID_FORGET => Phones.Forget(hw), _ => Phones.Resume(hw) };
            switch (kind)
            {
                case ID_CUT or ID_FORGET when !done:
                    Balloon(L.T($"「{name}」は USB でつながっています", $"“{name}” is connected by USB", $"“{name}”通过 USB 连接"),
                        L.T("PC から USB の接続は切れません。ケーブルを抜いてください。", "The PC can’t end a USB connection. Please unplug the cable.", "电脑无法断开 USB 连接。请拔掉数据线。"), null, diag: false);
                    break;
                case ID_RESUME when !done:
                    Balloon(L.T($"「{name}」が見つかりません", $"Couldn’t find “{name}”", $"找不到“{name}”"),
                        L.T("自動でつなぐようにしました。スマホのワイヤレスデバッグをオンにして同じ Wi-Fi につなぐか、USB でつないでください。", "It will connect automatically again. Turn on Wireless debugging on the phone and join the same Wi-Fi, or connect it by USB.", "已恢复自动连接。请在手机上开启无线调试并连接同一 Wi-Fi，或用 USB 连接。"), null, diag: false);
                    break;
            }
        }
        catch (Exception e) { Tools.Error(e.Message); }
        TrayStatus.Relink();
        MainWindow.PostPhoneChanged();
    });

    static void Handle(int cmd)
    {
        switch (cmd)
        {
            case ID_PHONE_AUTO: UsePhone(""); break;
            case ID_PHONE_ADD: PairWindow.Open(); break;
            case >= ID_PHONE and < ID_PHONE + MaxPhones when cmd - ID_PHONE < _menuPhones.Count: UsePhone(_menuPhones[cmd - ID_PHONE].Hw); break;
            case >= ID_CUT and < ID_CUT + MaxPhones when cmd - ID_CUT < _menuPhones.Count: PhoneAction(_menuPhones[cmd - ID_CUT].Hw, _menuPhones[cmd - ID_CUT].Name, ID_CUT); break;
            case >= ID_RESUME and < ID_RESUME + MaxPhones when cmd - ID_RESUME < _menuPhones.Count: PhoneAction(_menuPhones[cmd - ID_RESUME].Hw, _menuPhones[cmd - ID_RESUME].Name, ID_RESUME); break;
            case >= ID_FORGET and < ID_FORGET + MaxPhones when cmd - ID_FORGET < _menuPhones.Count: PhoneAction(_menuPhones[cmd - ID_FORGET].Hw, _menuPhones[cmd - ID_FORGET].Name, ID_FORGET); break;
            case ID_STOP_RING: Ringer.StopAll(); break;
            case ID_MIRROR: Background(null); break;
            case ID_REPORT: { var owner = _hwnd; ThreadPool.QueueUserWorkItem(_ => Diag.CopyAndOpenIssue(owner)); break; }
            case ID_FOLDER_PICS: OpenFolder(Environment.SpecialFolder.MyPictures); break;
            case ID_FOLDER_VIDEOS: OpenFolder(Environment.SpecialFolder.MyVideos); break;
            case ID_RECORD_MIRROR: Background(null, true); break;
            case >= ID_RECORD when cmd - ID_RECORD < _menuApps.Count: Background(_menuApps[cmd - ID_RECORD].Package, true); break;
            case ID_PICK: MainWindow.Open(MainWindow.Tab.Apps); break;
            case ID_WINDOW or ID_CONN: OpenHome(); break;
            case ID_EXIT: DestroyWindow(_hwnd); break;
            case ID_BUY: License.OpenStore(); break;
            case >= ID_SIZE when (cmd - ID_SIZE) / 10 < _menuApps.Count && (cmd - ID_SIZE) % 10 < Sizes.Length:
                SetSize(_menuApps[(cmd - ID_SIZE) / 10].Package, Sizes[(cmd - ID_SIZE) % 10].Size);
                break;
            case >= ID_APP when cmd - ID_APP < _menuApps.Count: Background(_menuApps[cmd - ID_APP].Package); break;
        }
    }

    static void OpenFolder(Environment.SpecialFolder root)
    {
        try { Capture.OpenFolder(root); }
        catch (Exception e) { Tools.Error(e.Message); }
    }

    static void SetSize(string package, string size) => Config.Update(cfg =>
    {
        var app = cfg.PinnedApps.FirstOrDefault(p => p.Package == package);
        if (app == null) return false;
        app.Size = size;
        app.Window = ""; // 形が変わると前の大きさは合わないので、覚えた大きさは捨てる
        return true;
    });

    /// 接続は数秒かかることがあるので、メニューを固めないよう別スレッドで
    static void Background(string? package, bool record = false) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try { Launcher.Launch(Config.Load(), package, record); }
        catch (Exception e) { Tools.Error(e.Message); }
    });

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &WndProcCore);

    static nint WndProcCore(nint h, uint msg, nint w, nint l)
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
            if (Interlocked.Exchange(ref _pendingBalloon, null) is not { } pending) return 0;
            var (title, text) = (pending.Title, pending.Text);
            Balloon(title, text == "" ? L.T("新しい機能が使えます。", "New features are ready.", "新功能已可使用。") : text, text == "" ? null : OpenHome);
            MainWindow.StatusChanged();
            return 0;
        }
        if (msg == WM_STATUS) { StatusChanged((TrayStatus.State)w, (TrayStatus.State)l); return 0; }
        if (msg == WM_COPYDATA) return Accept((COPYDATASTRUCT*)l) ? 1 : 0;
        if (msg == _taskbarCreated && _taskbarCreated != 0) { AddIcon(); return 0; } // Explorer 再起動時に戻す
        // アイコンは窓が消える前に消す（消えたあとでは Windows が窓を見つけられず、タスクバーに幽霊のアイコンが残る）
        if (msg == WM_DESTROY) { RemoveIcon(); PostQuitMessage(0); return 0; }
        return DefWindowProcW(h, msg, w, l);
    }
}
