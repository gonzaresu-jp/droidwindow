using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 初回の案内。「USB デバッグをオン → USB でつなぐ → ヘルパーを入れる → アプリを選ぶ →（任意）Wi-Fi」を、
/// いまの状態を見せながら順に進めてもらう。初めて起動したとき（設定ファイルが無いとき）に開き、トレイのメニューからも開ける。
/// 状態は開いたとき・ボタンの操作のあと・このウィンドウに戻ってきたときだけ調べる（ポーリングしない）
internal static unsafe class WelcomeWindow
{
    const int ID_INSTALL = 20, ID_PICK = 21, ID_PAIR = 22, ID_REFRESH = 23, ID_CLOSE = 2;
    const uint WM_DONE = WM_APP + 5, WM_ACTIVATE = 0x0006;
    const int Steps = 5;
    /// 1 手順の高さ。説明は英語だと 3 行になるので 3 行分とる
    const int Row = 110;

    static nint _hwnd, _install, _pick, _refresh;
    static readonly nint[] _state = new nint[Steps];
    static bool _registered, _standalone, _busy;
    static string[] _result = new string[Steps];
    static bool _canInstall, _canPick;
    static string _actionMessage = "";

    public static nint Current => _hwnd;

    public static int RunStandalone()
    {
        _standalone = true;
        Open();
        RunLoop(() =>
        {
            nint[] mine = [Picker.Current, PairWindow.Current, SettingsWindow.Current, _hwnd];
            var front = GetForegroundWindow();
            return front != 0 && mine.Contains(front) ? front : mine.FirstOrDefault(w => w != 0);
        });
        return 0;
    }

    public static void Open()
    {
        if (_hwnd != 0) { SetForegroundWindow(_hwnd); return; }
        if (!_registered) { RegisterClass("ScrcpyLauncherWelcome", &WndProc); _registered = true; }
        _hwnd = CreateWindowExW(0, "ScrcpyLauncherWelcome", L.T("はじめに — phonelaunch", "Getting started — phonelaunch", "入门 — phonelaunch"),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX, CW_USEDEFAULT, CW_USEDEFAULT, Scale(640), Scale(670), 0, 0, HInstance, 0);

        Child(_hwnd, "STATIC", L.T("スマホのアプリを PC で使えるようにします。上から順に進めてください（はじめの 1 回だけです）。", "Set up your PC to use your phone’s apps. Follow the steps in order (one-time setup).", "让你在电脑上使用手机应用。请按顺序完成以下步骤（只需设置一次）。"),
            0, 16, 12, 600, 22, 0);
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
            L.T("選んだアプリは、スタートメニューの「Phone」フォルダーとタスクトレイのメニューから開けます", "Chosen apps can be opened from the “Phone” folder in the Start menu and from the tray menu", "选好的应用可以从开始菜单的“Phone”文件夹和托盘菜单中打开"),
            L.T("スマホの「ワイヤレス デバッグ」→「ペア設定コードによるデバイスのペア設定」に出る 6 桁のコードを入れます", "Enter the 6-digit code shown on the phone under Wireless debugging → “Pair device with pairing code”", "输入手机“无线调试”→“使用配对码配对设备”中显示的 6 位配对码"),
        ];
        int y = 44;
        for (int i = 0; i < Steps; i++)
        {
            Child(_hwnd, "STATIC", titles[i], 0, 16, y, 440, 22, 0);
            Child(_hwnd, "STATIC", how[i], 0, 32, y + 22, 424, 54, 0);
            _state[i] = Child(_hwnd, "STATIC", "", 0, 32, y + 78, 424, 22, 0);
            y += Row;
        }
        _install = Child(_hwnd, "BUTTON", L.T("ヘルパーを入れる", "Install helper app", "安装助手应用"), WS_TABSTOP, 468, 44 + Row * 2 + 20, 150, 30, ID_INSTALL);
        _pick = Child(_hwnd, "BUTTON", L.T("アプリを選ぶ…", "Choose apps…", "选择应用…"), WS_TABSTOP, 468, 44 + Row * 3 + 20, 150, 30, ID_PICK);
        Child(_hwnd, "BUTTON", L.T("Wi-Fi でペアリング…", "Pair over Wi-Fi…", "通过 Wi-Fi 配对…"), WS_TABSTOP, 468, 44 + Row * 4 + 20, 150, 30, ID_PAIR);
        _refresh = Child(_hwnd, "BUTTON", L.T("状態を調べ直す", "Check again", "重新检查"), WS_TABSTOP, 16, 44 + Row * Steps + 4, 150, 30, ID_REFRESH);
        Child(_hwnd, "BUTTON", L.T("閉じる", "Close", "关闭"), WS_TABSTOP | BS_DEFPUSHBUTTON, 526, 44 + Row * Steps + 4, 92, 30, ID_CLOSE);
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
        Work(null);
    }

    /// action を実行してから状態を調べる。adb は数秒かかるので別スレッドで
    static void Work(Func<Config, string, string>? action)
    {
        if (_busy) return;
        _busy = true;
        foreach (var b in new[] { _install, _pick, _refresh }) EnableWindow(b, false);
        for (int i = 0; i < Steps; i++) SetWindowTextW(_state[i], i == 0 ? L.T("調べています…", "Checking…", "正在检查…") : "");
        var hwnd = _hwnd;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { Check(action); }
            catch (Exception e) { _result = [L.T("エラー: ", "Error: ", "错误：") + e.Message, "", "", "", ""]; _canInstall = _canPick = false; }
            PostMessageW(hwnd, WM_DONE, 0, 0);
        });
    }

    static void Check(Func<Config, string, string>? action)
    {
        var cfg = Config.Load();
        var r = new string[Steps];
        var (_, devices) = Tools.Run(Tools.Adb(cfg), ["devices"]);
        bool unauthorized = devices.Contains("\tunauthorized");
        var serial = Connector.Online(cfg).Select(d => d.Serial).FirstOrDefault();
        _actionMessage = serial != null && action != null ? action(cfg, serial) : "";

        if (serial == null)
        {
            r[0] = unauthorized ? L.T("→ オンになっています", "→ It’s on", "→ 已开启") : L.T("→ 済んだら、次の手順へ", "→ When done, go to the next step", "→ 完成后进入下一步");
            r[1] = unauthorized
                ? L.T("→ スマホで「USB デバッグを許可」を押してください（出ていなければケーブルを抜き差し）", "→ Tap “Allow” for USB debugging on the phone (if not shown, replug the cable)", "→ 请在手机上允许 USB 调试（如未出现，请重新插拔数据线）")
                : L.T("→ スマホが見つかりません。つないだら「状態を調べ直す」を押してください", "→ Phone not found. After connecting, press “Check again”", "→ 找不到手机。连接后请点击“重新检查”");
            r[2] = r[3] = r[4] = "";
            _canInstall = _canPick = false;
        }
        else
        {
            var model = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "getprop", "ro.product.model"]).output.Trim();
            r[0] = L.T("✓ オンになっています", "✓ It’s on", "✓ 已开启");
            r[1] = L.T($"✓ つながっています（{model}）", $"✓ Connected ({model})", $"✓ 已连接（{model}）");
            var st = Helper.GetStatus(cfg, serial);
            r[2] = !st.Installed ? L.T("→「ヘルパーを入れる」を押してください", "→ Press “Install helper app”", "→ 请点击“安装助手应用”")
                : Helper.IsOutdated(st.Version) ? L.T($"→ 入っています（{st.Version}）が、新しい版（{Helper.BundledVersion}）があります。「ヘルパーを入れる」で更新できます", $"→ Installed ({st.Version}); update to {Helper.BundledVersion} with “Install helper app”", $"→ 已安装（{st.Version}），有新版本（{Helper.BundledVersion}），可点击“安装助手应用”更新")
                : st.Accessibility == false ? L.T($"→ 入っています（{st.Version}）が、ユーザー補助がオフです。「ヘルパーを入れる」を押すとオンにします", $"→ Installed ({st.Version}), but accessibility is off. Press “Install helper app” to fix", $"→ 已安装（{st.Version}），但无障碍服务已关闭。点击“安装助手应用”即可开启")
                : L.T($"✓ 入っています（{st.Version}）", $"✓ Installed ({st.Version})", $"✓ 已安装（{st.Version}）");
            _canInstall = true;
            _canPick = true;
            r[4] = Connector.Online(cfg).Any(d => d.Tcp) ? L.T("✓ Wi-Fi でもつながっています", "✓ Also connected over Wi-Fi", "✓ 也已通过 Wi-Fi 连接") : L.T("（あとからでもできます）", "(You can do this later)", "（也可以稍后再做）");
        }
        r[3] = cfg.PinnedApps.Count > 0 ? L.T($"✓ {cfg.PinnedApps.Count} 個のアプリを選んでいます", $"✓ {cfg.PinnedApps.Count} apps chosen", $"✓ 已选择 {cfg.PinnedApps.Count} 个应用") : serial == null ? "" : L.T("→「アプリを選ぶ…」を押してください", "→ Press “Choose apps…”", "→ 请点击“选择应用…”");
        _result = r;
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        switch (msg)
        {
            case WM_DONE:
                _busy = false;
                for (int i = 0; i < Steps; i++) SetWindowTextW(_state[i], _result[i] ?? "");
                // うまくいったときは状態の表示で分かるので、失敗したときだけ理由を出す
                if (_actionMessage != "" && !_actionMessage.StartsWith(Helper.InstalledMessage)) Tools.Error(_actionMessage);
                EnableWindow(_install, _canInstall);
                EnableWindow(_pick, _canPick);
                EnableWindow(_refresh, true);
                return 0;
            case WM_ACTIVATE:
                // ほかの画面（アプリを選ぶ・ペアリング・スマホ側の操作）から戻ってきたら調べ直す
                if ((w & 0xFFFF) != 0 && !_busy) Work(null);
                break;
            case WM_COMMAND:
                switch ((int)(w & 0xFFFF))
                {
                    case ID_INSTALL: Work(Helper.Install); break;
                    case ID_PICK: Picker.Open(); break;
                    case ID_PAIR: PairWindow.Open(); break;
                    case ID_REFRESH: Work(null); break;
                    case ID_CLOSE: DestroyWindow(h); break;
                }
                return 0;
            case WM_CTLCOLORSTATIC:
                return GetSysColorBrush(COLOR_WINDOW);
            case WM_CLOSE:
                DestroyWindow(h);
                return 0;
            case WM_DESTROY:
                _hwnd = 0;
                if (_standalone) PostQuitMessage(0);
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }
}
