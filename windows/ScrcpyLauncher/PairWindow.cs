using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 「Wi-Fi でつなぐ」画面。開くと、次の順につなぎにいく（利用者がすることを、できるだけ減らす）:
/// 1. USB でつながっていれば、USB 越しにワイヤレス デバッグをオンにして、ペアリングなしで Wi-Fi でもつなぐ（Pairing.ConnectOverUsb）
/// 2. それでだめなとき・USB が無いときは、QR コードを出して待つ。スマホで読み取ると自動でペアリングしてつなぐ（Pairing.PairByQr）
/// 3. カメラが使えないときは、スマホに出る 6 桁のコードを入れてペアリングする（今までのやり方。Pairing.Pair）
internal static unsafe partial class PairWindow
{
    /// 上の状態の欄を、もとの高さ（64）より高くした分。その下のものはすべてこの分だけ下げてある
    const int StatusExtra = 44;
    /// 中身（右端 544・下端 624）に余白を足した、ウィンドウの内側の大きさから外側の大きさを出す（枠とタイトルバーの分は Windows の設定で変わる）
    static int OuterW => Outer().w;
    static int OuterH => Outer().h;
    static (int w, int h) Outer()
    {
        var r = new RECT { Right = Scale(560), Bottom = Scale(640) };
        AdjustWindowRectEx(ref r, WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU, false, 0);
        return (r.Right - r.Left, r.Bottom - r.Top);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.LibraryImport("user32.dll")] [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool AdjustWindowRectEx(ref RECT r, uint style, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool menu, uint ex);

    const int ID_CODE = 10, ID_ADDR = 11, ID_PAIR = 1, ID_CLOSE = 2, ID_RESULT = 12, ID_QR = 13;
    const int ID_OPEN = 14;
    const uint WM_OPENED = WM_APP + 8;
    const uint WM_DONE = WM_APP + 4, WM_USBDONE = WM_APP + 6, WM_QRDONE = WM_APP + 7, ES_NUMBER = 0x2000, EM_LIMITTEXT = 0xC5;
    const int QrSize = 216;

    static nint _hwnd, _code, _addr, _pair, _open, _result, _status;
    static bool _registered, _busy, _opening;
    static bool[,]? _qr;
    /// 窓を開くたびに増やす。閉じた窓の QR の待ち受けと、途中の処理の結果を止めるため
    static volatile int _gen;

    /// 開いた 1 回分の、裏の処理の結果。窓を開くたびに作り直す（閉じた窓の処理が、新しい窓の状態や文を書き換えないように）
    sealed class Run(int gen)
    {
        public readonly int Gen = gen;
        /// Wi-Fi でつながった（USB 経由・QR のどちらでも）。QR の待ち受けを止めるため
        public volatile bool Connected;
        public volatile string UsbMessage = "", QrMessage = "", Progress = "", Message = "", OpenMessage = "";
    }
    static Run _run = new(0);

    public static nint Current => _hwnd;

    public static void Open()
    {
        if (_hwnd != 0) { SetForegroundWindow(_hwnd); return; }
        if (!_registered)
        {
            RegisterClass("ScrcpyLauncherPair", &WndProc);
            RegisterClass("ScrcpyLauncherQr", &QrProc);
            _registered = true;
        }
        _hwnd = CreateWindowExW(0, "ScrcpyLauncherPair", L.T("Wi-Fi でつなぐ", "Connect over Wi-Fi", "通过 Wi-Fi 连接"),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_CLIPCHILDREN, CW_USEDEFAULT, CW_USEDEFAULT, OuterW, OuterH, 0, 0, HInstance, 0);
        Theme.Window(_hwnd);
        _status = Theme.StatusText(Child(_hwnd, "STATIC", "", 0, 16, 16, 528, 64 + StatusExtra, 0)); // USB から adb tcpip でつないだときの注意は 5 行ほどある

        var (name, password, text) = Pairing.NewQr();
        _qr = QrCode.Encode(text);
        Child(_hwnd, "ScrcpyLauncherQr", "", 0, 16, 136, QrSize, QrSize, ID_QR);
        // この QR コードはワイヤレス デバッグのペアリング専用（中身は WIFI:T:ADB;…）。カメラアプリで読むと Wi-Fi の QR コードに見えるが
        // つながらないので、読み取る画面をはっきり書き、その画面まで開くボタンを置く
        Theme.Title(Child(_hwnd, "STATIC", L.T("カメラアプリでは読めません", "Not with the Camera app", "不能用相机应用扫描"), 0, 248, 136, 296, 24, 0));
        Child(_hwnd, "STATIC",
            L.T("1. 下のボタンで、スマホの開発者向けオプションを開く\r\n2.「ワイヤレス デバッグ」→「QR コードによるデバイスのペア設定」を押す\r\n3. 左の QR コードを読み取る（自動でつながります）",
                "1. Open Developer options on the phone with the button below\r\n2. Tap “Wireless debugging” → “Pair device with QR code”\r\n3. Scan the QR code on the left (it connects automatically)",
                "1. 用下方按钮在手机上打开开发者选项\r\n2. 点击“无线调试”→“使用二维码配对设备”\r\n3. 扫描左侧的二维码（会自动连接）"),
            0, 248, 164, 296, 148, 0);
        _open = Child(_hwnd, "BUTTON", L.T("スマホで設定を開く", "Open settings on the phone", "在手机上打开设置"), WS_TABSTOP, 248, 92 + QrSize - 36 + StatusExtra, 296, 36, ID_OPEN);

        Theme.Title(Child(_hwnd, "STATIC", L.T("カメラが使えないとき", "If the camera can’t be used", "无法使用相机时"), 0, 16, 368, 528, 24, 0));
        Theme.Dim(Child(_hwnd, "STATIC", L.T("同じ画面の「ペア設定コードによるデバイスのペア設定」に出る 6 桁のコードを入れて「ペアリング」を押します。", "Enter the 6-digit code shown under “Pair device with pairing code” on the same screen, then press “Pair”.", "输入同一界面中“使用配对码配对设备”显示的 6 位配对码，然后点击“配对”。"), 0, 16, 394, 528, 40, 0));
        Child(_hwnd, "STATIC", L.T("ペア設定コード（6 桁）", "Pairing code (6 digits)", "配对码（6 位）"), 0, 16, 440, 172, 22, 0);
        Theme.Dim(Child(_hwnd, "STATIC", L.T("IP アドレスとポート（見つからないときだけ）", "IP address and port (only if not found)", "IP 地址和端口（仅在找不到时）"), 0, 200, 440, 344, 22, 0));
        _code = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_NUMBER, 16, 464, 172, 36, ID_CODE);
        SendMessageW(_code, EM_LIMITTEXT, 6, 0);
        // 長いアドレス（IPv6・名前）も入れられるよう、欄の幅を超えたら横に流す
        _addr = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 200, 464, 196, 36, ID_ADDR);
        // Enter で押されるのは「ペアリング」（ID 1）なので、緑の主ボタンもこちらにする（「閉じる」が主に見えないように）
        _pair = Child(_hwnd, "BUTTON", L.T("ペアリング", "Pair", "配对"), WS_TABSTOP | BS_DEFPUSHBUTTON, 408, 464, 136, 36, ID_PAIR);
        _result = Child(_hwnd, "STATIC", "", 0, 16, 512, 528, 64, ID_RESULT);
        Child(_hwnd, "BUTTON", L.T("閉じる", "Close", "关闭"), WS_TABSTOP, 456, 588, 88, 36, ID_CLOSE);
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);

        var hwnd = _hwnd;
        var run = _run = new Run(++_gen);
        int gen = run.Gen;
        _okShown = false;
        _opening = false;
        SetWindowTextW(_status, L.T("→ 調べています…", "→ Checking…", "→ 正在检查…"));
        // 1. USB でつながっていれば、まずペアリングなしで試す
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var cfg = Config.Load();
            try
            {
                var online = Connector.Online(cfg);
                var usb = online.FirstOrDefault(d => !d.Tcp && !d.Emulator);
                // USB のスマホが、もう Wi-Fi でもつながっているか（ほかのスマホが Wi-Fi でつながっていても、USB の 2 台目はつなぐ）。
                // USB がなく Wi-Fi のスマホだけなら、2 台目を QR コードでつなげるよう待つ
                var usbHw = usb != null ? Phones.HardwareOf(cfg, usb.Serial) : null;
                if (usbHw != null && online.Any(d => d.Tcp && Phones.HardwareOf(cfg, d.Serial) == usbHw))
                {
                    run.Connected = true;
                    run.UsbMessage = L.T("✓ もう Wi-Fi でつながっています。この画面は閉じてかまいません。", "✓ Already connected over Wi-Fi. You can close this window.", "✓ 已通过 Wi-Fi 连接。可以关闭此窗口。");
                }
                else if (usb == null)
                    run.UsbMessage = L.T("→ 下の QR コードを、スマホで読み取ってください（USB でつないだまま開くと、読み取らずにつながることがあります）", "→ Scan the QR code below with the phone (if you open this with USB connected, it may connect without scanning)", "→ 请用手机扫描下方的二维码（如果在连接 USB 时打开，可能无需扫描即可连接）");
                else
                {
                    run.Progress = L.T("→ USB 越しに、Wi-Fi でもつないでいます…（スマホに「このネットワークでワイヤレス デバッグを許可しますか？」と出たら「許可」）", "→ Connecting over Wi-Fi via USB… (if the phone asks “Allow wireless debugging on this network?”, tap “Allow”)", "→ 正在通过 USB 建立 Wi-Fi 连接…（如果手机询问“要允许在此网络上进行无线调试吗？”，请点击“允许”）");
                    if (gen == _gen) PostMessageW(hwnd, WM_USBDONE, gen, 1);
                    var r = Pairing.ConnectOverUsb(cfg, usb.Serial);
                    if (r.Connected) run.Connected = true;
                    run.UsbMessage = r.Connected ? "✓ " + r.Message
                        : r.NeedPairing ? L.T("→ この PC はまだ Wi-Fi で使う許可がありません。下の QR コードをスマホで読み取ってください（はじめの 1 回だけです）", "→ This PC isn’t allowed over Wi-Fi yet. Scan the QR code below with the phone (one time only)", "→ 此电脑尚未获准通过 Wi-Fi 使用。请用手机扫描下方的二维码（只需一次）")
                        : "→ " + r.Message;
                }
            }
            catch (Exception e) { run.UsbMessage = L.T("→ エラー: ", "→ Error: ", "→ 错误：") + e.Message; }
            if (gen == _gen) PostMessageW(hwnd, WM_USBDONE, gen, 0);
        });
        // 2. QR コードを読み取ってもらうのを待つ（窓を閉じるまで。ペアリングに失敗したら待ち直す）
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var cfg = Config.Load();
            while (gen == _gen)
            {
                Pairing.QrResult? r;
                try { r = Pairing.PairByQr(cfg, name, password, () => gen != _gen || run.Connected); }
                catch (Exception e) { r = new(false, L.T("エラー: ", "Error: ", "错误：") + e.Message); Thread.Sleep(3000); }
                if (r == null || gen != _gen) return;
                if (r.Connected) run.Connected = true;
                run.QrMessage = (r.Connected ? "✓ " : "→ ") + r.Message;
                PostMessageW(hwnd, WM_QRDONE, gen, 0);
                if (r.Connected || r.GiveUp) return;
            }
        });
    }

    static void Start()
    {
        if (_busy) return;
        _busy = true;
        EnableWindow(_pair, false);
        SetWindowTextW(_result, L.T("ペアリングしています…（10 秒ほどかかることがあります）", "Pairing… (this can take about 10 seconds)", "正在配对…（可能需要约 10 秒）"));
        string code = GetText(_code), addr = GetText(_addr);
        var hwnd = _hwnd;
        var run = _run;
        int gen = run.Gen;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { run.Message = Pairing.Pair(Config.Load(), code, addr); }
            catch (Exception e) { run.Message = L.T("エラー: ", "Error: ", "错误：") + e.Message; }
            if (gen == _gen) PostMessageW(hwnd, WM_DONE, gen, 0);
        });
    }

    /// スマホの開発者向けオプションを、ワイヤレス デバッグの項目を目立たせて開く（adb でつながっているときだけ。
    /// ワイヤレス デバッグの画面そのものは外から開けない＝公開されていないため）
    static void OpenOnPhone(nint hwnd)
    {
        // 押し続けても重ねて開かない（終わるまでボタンを止める）
        if (_opening) return;
        _opening = true;
        EnableWindow(_open, false);
        SetWindowTextW(_result, L.T("スマホで開いています…", "Opening on the phone…", "正在手机上打开…"));
        var run = _run;
        int gen = run.Gen;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string msg;
            try
            {
                var cfg = Config.Load();
                var devs = Connector.Online(cfg);
                var dev = devs.FirstOrDefault(d => !d.Tcp) ?? devs.FirstOrDefault(); // USB でつないでいるスマホを優先
                if (dev == null)
                    msg = L.T("スマホが PC とつながっていないので、ここからは開けません。スマホのヘルパーの「ワイヤレス デバッグを開く」を押すか、設定 → システム → 開発者向けオプションを開いてください。",
                        "The phone isn’t connected to this PC, so it can’t be opened from here. Tap “Open Wireless debugging” in the phone’s helper app, or open Settings → System → Developer options.",
                        "手机未连接到此电脑，无法从这里打开。请在手机助手应用中点击“打开无线调试”，或打开 设置 → 系统 → 开发者选项。");
                else
                {
                    var (code, o) = Tools.Run(Tools.Adb(cfg), ["-s", dev.Serial, "shell", "am", "start", "-a", "android.settings.APPLICATION_DEVELOPMENT_SETTINGS", "--es", ":settings:fragment_args_key", "toggle_adb_wireless"], 10000);
                    msg = code == 0 && !o.Contains("Error") && !o.Contains("Exception")
                        ? L.T("スマホで開発者向けオプションを開きました（画面のロックを解除してください）。「ワイヤレス デバッグ」を押してください。", "Opened Developer options on the phone (unlock the screen). Tap “Wireless debugging”.", "已在手机上打开开发者选项（请解锁屏幕）。请点击“无线调试”。")
                        : L.T("スマホで開けませんでした。設定 → システム → 開発者向けオプションを開いてください。", "Couldn’t open it on the phone. Open Settings → System → Developer options.", "无法在手机上打开。请打开 设置 → 系统 → 开发者选项。");
                }
            }
            catch (Exception e) { msg = L.T("エラー: ", "Error: ", "错误：") + e.Message; }
            run.OpenMessage = msg;
            if (gen == _gen) PostMessageW(hwnd, WM_OPENED, gen, 0);
        });
    }

    /// QR コードを描く子ウィンドウ。白地に黒、まわりに 4 マスの余白（読み取りに要る）
    [UnmanagedCallersOnly]
    static nint QrProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &QrProcCore);

    static nint QrProcCore(nint h, uint msg, nint w, nint l)
    {
        if (msg == 0x000F /* WM_PAINT */)
        {
            var hdc = Theme.BeginPaint(h, out var ps);
            int px = Scale(QrSize);
            Theme.Fill(hdc, new Theme.Rc(0, 0, px, px), 0xFFFFFF);
            var qr = _qr;
            if (qr != null)
            {
                int n = qr.GetLength(0), cells = n + 8, cell = px / cells, off = (px - cell * cells) / 2 + cell * 4;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                        if (qr[y, x]) Theme.Fill(hdc, new Theme.Rc(off + x * cell, off + y * cell, off + (x + 1) * cell, off + (y + 1) * cell), 0x000000);
            }
            Theme.EndPaint(h, ps);
            return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &WndProcCore);

    static nint WndProcCore(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_USBDONE:
                if (w != _run.Gen) return 0;
                ShowStatus(l == 1 ? _run.Progress : _run.UsbMessage);
                if (l == 0) Refreshed();
                return 0;
            case WM_QRDONE:
                if (w != _run.Gen) return 0;
                ShowStatus(_run.QrMessage);
                Refreshed();
                return 0;
            case WM_OPENED:
                if (w != _run.Gen) return 0;
                _opening = false;
                EnableWindow(_open, true);
                SetWindowTextW(_result, _run.OpenMessage);
                return 0;
            case WM_DONE:
                if (w != _run.Gen) return 0;
                _busy = false;
                EnableWindow(_pair, true);
                SetWindowTextW(_result, _run.Message.Replace("\n", "\r\n"));
                Refreshed();
                return 0;
            case WM_COMMAND:
                switch ((int)(w & 0xFFFF))
                {
                    case ID_PAIR: Start(); break;
                    case ID_OPEN: OpenOnPhone(h); break;
                    case ID_CLOSE: DestroyWindow(h); break;
                }
                return 0;
            case WM_CLOSE:
                DestroyWindow(h);
                return 0;
            case WM_DESTROY:
                _gen++; // QR の待ち受けと、途中の処理の結果を止める
                _hwnd = 0;
                _busy = _opening = false;
                _qr = null;
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    /// 上の状態の欄に出す。一度「✓」（つながった）を出したら、あとから来た途中経過や失敗の文では消さない
    static void ShowStatus(string s)
    {
        if (_okShown && !s.StartsWith('✓')) return;
        _okShown = s.StartsWith('✓');
        SetWindowTextW(_status, s.Replace("\n", "\r\n"));
    }
    static bool _okShown;

    /// つながったかもしれないので、ホームと「はじめに」の表示を調べ直す
    static void Refreshed()
    {
        StatusWindow.Refresh();
        WelcomeWindow.Refresh();
    }
}
