using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 初回の案内。「USB デバッグをオン → USB でつなぐ → ヘルパーを入れる → アプリを選ぶ →（任意）Wi-Fi」を、
/// いまの状態を見せながら順に進めてもらう。メイン画面の「はじめに」タブ。初めて起動したとき（設定ファイルが無いとき）はこのタブで開く。
/// 状態は作ったとき・ボタンの操作のあと・このタブ（メイン画面）に戻ってきたときに調べる。加えて、このタブが見えている間は
/// 2 秒ごとに黙って調べ直す（USB デバッグをオンにした・ケーブルをつないだ・許可を押した、をすぐ表示に出すため）。見えていない間は調べない
internal static unsafe class WelcomeWindow
{
    const int ID_INSTALL = 20, ID_PICK = 21, ID_PAIR = 22, ID_REFRESH = 23;
    const uint WM_DONE = WM_APP + 5, WM_TIMER = 0x0113;
    const nuint PollTimer = 1;
    const uint PollMs = 2000;
    const int Steps = 5;
    /// 1 手順の高さ。見出し＋説明（2 行）＋状態（2 行まで）が重ならず収まる大きさ
    const int Row = 117;

    static nint _hwnd, _install, _pick, _refresh;
    static readonly nint[] _state = new nint[Steps];
    static bool _registered, _busy;
    /// 裏の調べの結果。調べるたびに作り、どの窓（_gen）で始めたものかを付けて渡す
    /// （窓を閉じて開き直したあとも古い調べが動いていることがあり、静的な欄に書くと新しい窓の結果と混ざるため）
    sealed record Result(int Gen, string[] Lines, bool CanInstall, bool CanPick, string ActionMessage);
    static Result? _done;
    static readonly object _doneGate = new();
    /// いま表示している文（定期の調べ直しで、変わったところだけ書き直すため）
    static readonly string[] _shown = new string[Steps];
    static Func<Config, string, string>? _pending;
    static bool _hasPending;
    static string? _pendingHint;
    /// 窓を作り直すたびに増やす。古い窓で始めた調べの結果（WM_DONE）を捨てるため
    static volatile int _gen;

    /// メイン画面の「はじめに」タブの中身を parent の中に作る（作ったパネルを返す。表示はメイン画面がする）。作ったらすぐ調べる
    public static nint Create(nint parent, int x, int top)
    {
        if (!_registered) { RegisterClass("ScrcpyLauncherWelcome", &WndProc); _registered = true; }
        _hwnd = Panel(parent, "ScrcpyLauncherWelcome", x, top, MainWindow.ContentWidth, MainWindow.ContentHeight);

        Child(_hwnd, "STATIC", L.T("スマホのアプリを PC で使えるようにします。上から順に進めてください（初回のみ）。", "Set up your PC to use your phone’s apps. Follow the steps in order (one-time setup).", "让你在电脑上使用手机应用。请按顺序完成以下步骤（只需设置一次）。"),
            0, 16, 14, 608, 22, 0);
        string[] titles =
        [
            L.T("1. スマホで「USB デバッグ」をオンにする", "1. Turn on “USB debugging” on the phone", "1. 在手机上开启“USB 调试”"),
            L.T("2. スマホと PC を USB ケーブルでつなぐ", "2. Connect the phone to the PC with a USB cable", "2. 用 USB 数据线连接手机和电脑"),
            L.T("3. スマホ用のヘルパーを入れる", "3. Install the helper app on the phone", "3. 在手机上安装助手应用"),
            L.T("4. PC で開くアプリを選ぶ", "4. Choose apps to open on the PC", "4. 选择要在电脑上打开的应用"),
            L.T("5. （任意）ケーブルなしの Wi-Fi でも使う", "5. (Optional) Use it over Wi-Fi without a cable", "5. （可选）无需数据线，通过 Wi-Fi 使用"),
        ];
        string[] how =
        [
            L.T("設定 → デバイス情報 →「ビルド番号」を 7 回タップ → 設定 → システム → 開発者向けオプション →「USB デバッグ」をオン", "Settings → About phone → tap “Build number” 7 times. Then Developer options → turn on “USB debugging”", "设置 → 关于手机 → 连续点按“版本号”7 次 → 设置 → 系统 → 开发者选项 → 开启“USB 调试”"),
            L.T("スマホに「USB デバッグを許可しますか？」と出たら、「このパソコンからのアクセスを常に許可する」にチェックして「許可」", "When the phone asks “Allow USB debugging?”, check “Always allow from this computer” and tap “Allow”", "手机上出现“允许 USB 调试吗？”时，勾选“一律允许使用这台计算机进行调试”，然后点击“允许”"),
            L.T("貼り付け・画面のオン/オフなどを助ける小さなアプリです。この PC からスマホに入れます", "A small app that helps with pasting, turning the screen on/off and more. It is installed from this PC", "一个协助粘贴、开关屏幕等功能的小应用。将从此电脑安装到手机"),
            L.T("選んだアプリは、スタートメニューの「DroidWindow」フォルダーとタスクトレイのメニューから開けます", "Chosen apps can be opened from the “DroidWindow” folder in the Start menu and from the tray menu", "选好的应用可以从开始菜单的“DroidWindow”文件夹和托盘菜单中打开"),
            L.T("USB でつないだまま「Wi-Fi でつなぐ…」を押すと無線で使えます。だめなときは QR コードを読み取ります", "With USB still connected, press “Connect over Wi-Fi…” to use it without a cable. If that fails, scan a QR code", "保持 USB 连接并点击“通过 Wi-Fi 连接…”，即可无需数据线使用。如果不行，请扫描二维码"),
        ];
        // 手順ごとにカードにする（見出し・やりかた・いまの状態）。ボタンはカードの右（手順 3〜5 のみ）
        const int Top = 44;
        int y = Top;
        for (int i = 0; i < Steps; i++)
        {
            int textW = i < 2 ? 576 : 416;
            Theme.Card(_hwnd, 16, y, 608, Row - 6);
            Theme.Title(Child(_hwnd, "STATIC", titles[i], 0, 32, y + 6, textW, 22, 0));
            Theme.Dim(Child(_hwnd, "STATIC", how[i], 0, 32, y + 28, textW, 44, 0));
            _state[i] = Theme.StatusText(Child(_hwnd, "STATIC", "", 0, 32, y + 72, 576, 36, 0));
            y += Row;
        }
        _install = Child(_hwnd, "BUTTON", L.T("ヘルパーを入れる", "Install helper app", "安装助手应用"), WS_TABSTOP, 456, Top + Row * 2 + 28, 152, 36, ID_INSTALL);
        _pick = Child(_hwnd, "BUTTON", L.T("アプリを選ぶ…", "Choose apps…", "选择应用…"), WS_TABSTOP, 456, Top + Row * 3 + 28, 152, 36, ID_PICK);
        Child(_hwnd, "BUTTON", L.T("Wi-Fi でつなぐ…", "Connect over Wi-Fi…", "通过 Wi-Fi 连接…"), WS_TABSTOP, 456, Top + Row * 4 + 28, 152, 36, ID_PAIR);
        _refresh = Child(_hwnd, "BUTTON", L.T("状態を調べ直す", "Check again", "重新检查"), WS_TABSTOP, 16, Top + Row * Steps + 4, 160, 36, ID_REFRESH);
        // 写真の送りかた。共有画面の上にある Android の「コピー」はスマホの中だけなので、取り違えやすい
        Theme.Dim(Child(_hwnd, "STATIC", L.T("写真を PC へ送るには、フォトなどの「共有」→「PC にコピー」を選びます（上の「コピー」ボタンはスマホの中だけ）",
            "To send a photo to the PC, tap “Share” → “Copy to PC” (the “Copy” button at the top copies only on the phone)",
            "要把照片发到电脑，请点“分享”→“复制到电脑”（上方的“复制”按钮只复制到手机）"),
            0, 192, Top + Row * Steps + 2, 432, 42, 0));
        Work(null);
        SetTimer(_hwnd, PollTimer, PollMs, 0);
        return _hwnd;
    }

    /// ほかの画面（アプリを選ぶ・ペアリング・スマホ側の操作）から戻ってきたら調べ直す（メイン画面から呼ぶ）
    public static void Refresh() { if (_hwnd != 0 && !_busy) Work(null); }

    /// action を実行してから状態を調べる。adb は数秒かかるので別スレッドで
    /// quiet: 定期の調べ直し。表示を「調べています…」にせず、ボタンも止めない（2 秒ごとにちらつかないように）
    /// hint: 調べている間、手順 3 の欄に出す案内（ヘルパーを入れている間の Play プロテクトの案内）
    static void Work(Func<Config, string, string>? action, bool quiet = false, string? hint = null)
    {
        // 定期の調べ直しの最中にボタンが押されたら、捨てずに、終わってからやる（定期の間はボタンを止めないので）
        if (_busy)
        {
            if (quiet) return;
            _pending = action; _hasPending = true; _pendingHint = hint;
            ShowChecking(hint); // 押したことが見て分かるように（保留の間も）
            return;
        }
        _busy = true;
        if (!quiet) ShowChecking(hint);
        var hwnd = _hwnd;
        var gen = _gen;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Result r;
            try { r = Check(gen, action); }
            catch (Exception e) { r = new(gen, [L.T("エラー: ", "Error: ", "错误：") + e.Message, "", "", "", ""], false, false, ""); }
            // 窓が変わっていたら渡さない（新しい窓の結果を古い結果で上書きしない）
            lock (_doneGate) { if (gen != _gen) return; _done = r; }
            PostMessageW(hwnd, WM_DONE, gen, 0);
        });
    }

    static void ShowChecking(string? hint)
    {
        foreach (var b in new[] { _install, _pick, _refresh }) EnableWindow(b, false);
        for (int i = 0; i < Steps; i++) { _shown[i] = i == 0 ? L.T("調べています…", "Checking…", "正在检查…") : i == 2 && hint != null ? hint : ""; SetWindowTextW(_state[i], _shown[i]); }
    }

    static Result Check(int gen, Func<Config, string, string>? action)
    {
        var cfg = Config.Load();
        var r = new string[Steps];
        var (_, devices) = Tools.Run(Tools.Adb(cfg), ["devices"]);
        bool unauthorized = devices.Contains("\tunauthorized");
        // USB のスマホを先に（Wi-Fi でつながっているスマホがあっても、いま USB でつないだスマホを準備する。使うスマホを選んでいても、新しいスマホを準備できるよう全部から）
        var online = Connector.Online(cfg);
        var serial = (online.FirstOrDefault(d => !d.Tcp && !d.Emulator) ?? online.FirstOrDefault(d => d.Tcp) ?? online.FirstOrDefault())?.Serial;
        var actionMessage = serial != null && action != null ? action(cfg, serial) : "";
        bool canInstall, canPick;

        if (serial == null)
        {
            r[0] = unauthorized ? L.T("→ オンになっています", "→ It’s on", "→ 已开启") : L.T("→ 済んだら、次の手順へ", "→ When done, go to the next step", "→ 完成后进入下一步");
            r[1] = unauthorized
                ? L.T("→ スマホで「USB デバッグを許可」を押してください（出ていなければケーブルを抜き差し）", "→ Tap “Allow” for USB debugging on the phone (if not shown, replug the cable)", "→ 请在手机上允许 USB 调试（如未出现，请重新插拔数据线）")
                : L.T("→ スマホが見つかりません。つなぐと、ここの表示が自動で変わります", "→ Phone not found. This updates automatically once it’s connected", "→ 找不到手机。连接后此处会自动更新");
            r[2] = r[3] = r[4] = "";
            canInstall = canPick = false;
        }
        else
        {
            var model = Tools.RunOut(Tools.Adb(cfg), ["-s", serial, "shell", "getprop", "ro.product.model"]).output.Trim();
            r[0] = L.T("✓ オンになっています", "✓ It’s on", "✓ 已开启");
            r[1] = L.T($"✓ つながっています（{model}）", $"✓ Connected ({model})", $"✓ 已连接（{model}）");
            var st = Helper.GetStatus(cfg, serial);
            r[2] = !st.Installed ? L.T("→「ヘルパーを入れる」を押してください", "→ Press “Install helper app”", "→ 请点击“安装助手应用”")
                : Helper.IsOutdated(st.Version) ? L.T($"→ 入っています（{st.Version}）が、新しい版（{Helper.BundledVersion}）があります。「ヘルパーを入れる」で更新できます", $"→ Installed ({st.Version}); update to {Helper.BundledVersion} with “Install helper app”", $"→ 已安装（{st.Version}），有新版本（{Helper.BundledVersion}），可点击“安装助手应用”更新")
                : st.Accessibility == null && st.Granted == false ? L.T($"→ 入っています（{st.Version}）が、権限がありません。「ヘルパーを入れる」を押すと付与します", $"→ Installed ({st.Version}), but permissions aren’t granted. Press “Install helper app” to grant them", $"→ 已安装（{st.Version}），但尚未授予权限。点击“安装助手应用”即可授予")
                // 旧ヘルパー（0.9.20 以下）向け: ユーザー補助は自動でオンにする許可（Granted）があればオフでよい
                : st.Accessibility == false && st.Granted == true ? L.T($"✓ 入っています（{st.Version}）。ユーザー補助は PC でアプリを開いている間だけ自動でオンになります", $"✓ Installed ({st.Version}). Accessibility turns on automatically only while an app is open on the PC", $"✓ 已安装（{st.Version}）。仅在电脑上打开应用期间自动开启无障碍服务")
                : st.Accessibility == false ? L.T($"→ 入っています（{st.Version}）が、ユーザー補助を自動でオンにする許可がありません。「ヘルパーを入れる」を押すと許可します", $"→ Installed ({st.Version}), but it can’t turn on accessibility automatically. Press “Install helper app” to allow it", $"→ 已安装（{st.Version}），但没有自动开启无障碍服务的权限。点击“安装助手应用”即可授权")
                : L.T($"✓ 入っています（{st.Version}）", $"✓ Installed ({st.Version})", $"✓ 已安装（{st.Version}）");
            canInstall = true;
            canPick = true;
            var hw = Phones.HardwareOf(cfg, serial);
            r[4] = Connector.Online(cfg).Any(d => d.Tcp && (d.Serial == serial || (hw != null && Phones.HardwareOf(cfg, d.Serial) == hw))) ? L.T("✓ Wi-Fi でもつながっています", "✓ Also connected over Wi-Fi", "✓ 也已通过 Wi-Fi 连接") : L.T("（あとからでもできます）", "(You can do this later)", "（也可以稍后再做）");
        }
        r[3] = cfg.PinnedApps.Count > 0 ? L.T($"✓ {cfg.PinnedApps.Count} 個のアプリを選んでいます", (cfg.PinnedApps.Count == 1 ? "✓ 1 app chosen" : $"✓ {cfg.PinnedApps.Count} apps chosen"), $"✓ 已选择 {cfg.PinnedApps.Count} 个应用") : serial == null ? "" : L.T("→「アプリを選ぶ…」を押してください", "→ Press “Choose apps…”", "→ 请点击“选择应用…”");
        return new(gen, r, canInstall, canPick, actionMessage);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &WndProcCore);

    static nint WndProcCore(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_DONE:
                if (w != _gen) return 0; // 作り直す前の窓で始めた調べの結果は使わない
                Result? done;
                lock (_doneGate) { done = _done; _done = null; }
                if (done == null || done.Gen != w) return 0;
                _busy = false;
                var message = done.ActionMessage;
                // 変わったところだけ書き直す（定期の調べ直しでちらつかないように）。保留のボタン操作があるときは、
                // すぐそれを始めるので書き直さない（押したときの「調べています…」や案内を消さないため）
                if (!_hasPending) for (int i = 0; i < Steps; i++) if (_shown[i] != (done.Lines[i] ?? "")) { _shown[i] = done.Lines[i] ?? ""; SetWindowTextW(_state[i], _shown[i]); }
                EnableWindow(_install, done.CanInstall);
                EnableWindow(_pick, done.CanPick);
                EnableWindow(_refresh, true);
                if (_hasPending) { _hasPending = false; var a = _pending; _pending = null; Work(a, hint: _pendingHint); _pendingHint = null; }
                // うまくいったときは状態の表示で分かるので、失敗したときだけ理由を出す。ボタンと保留を片付けてから
                // （ダイアログの間も WM_TIMER は届くが、保留を走らせていれば _busy で飛ばされる）
                // 持ち主をこの画面にして、出ている間はこの画面を操作できなくする（続けて押す・表示中に閉じるのを防ぐ）
                if (message != "" && !message.StartsWith(Helper.InstalledMessage)) Tools.Error(h, message);
                return 0;
            case WM_COMMAND:
                switch ((int)(w & 0xFFFF))
                {
                    case ID_INSTALL:
                        // 入れている間の案内（Play プロテクトの確認に答えないと、入らずに失敗するため）
                        // 欄は 1 行なので短い文にする（長い文はホームの状態の欄と、失敗したときの文に出す）
                        Work(Helper.Install, hint: Helper.PlayProtectHintShort);
                        break;
                    case ID_PICK: MainWindow.Open(MainWindow.Tab.Apps); break;
                    case ID_PAIR: PairWindow.Open(); break;
                    case ID_REFRESH: Work(null); break;
                }
                return 0;
            case WM_TIMER:
                // 見えているときだけ（ほかのタブにいる・メイン画面が隠れている間は調べない）。ボタンの処理の途中なら次の回に
                // メイン画面が最小化されている間も子の IsWindowVisible は true のままなので、最上位の窓も見る
                if (w == (nint)PollTimer && IsWindowVisible(h) && !IsIconic(GetAncestor(h, 2 /* GA_ROOT */)) && !_busy) Work(null, quiet: true);
                return 0;
            case WM_DESTROY:
                KillTimer(h, PollTimer);
                lock (_doneGate) { _gen++; _done = null; }
                _hwnd = 0;
                _hasPending = false;
                _pending = null;
                _pendingHint = null;
                Array.Clear(_shown);
                _busy = false;
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }
}
