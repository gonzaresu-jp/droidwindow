using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// Wi-Fi の初回ペアリング画面。スマホに出る 6 桁のコードを入れて「ペアリング」を押すだけ。
/// IP アドレスとポートは mDNS で自動で見つける（見つからないときだけ手で入れる）
internal static unsafe class PairWindow
{
    const int ID_CODE = 10, ID_ADDR = 11, ID_PAIR = 1, ID_CLOSE = 2, ID_RESULT = 12;
    const uint WM_DONE = WM_APP + 4, ES_NUMBER = 0x2000, EM_LIMITTEXT = 0xC5;

    static nint _hwnd, _code, _addr, _pair, _result;
    static bool _registered, _busy;
    static string _message = "";

    public static nint Current => _hwnd;

    public static void Open()
    {
        if (_hwnd != 0) { SetForegroundWindow(_hwnd); return; }
        if (!_registered) { RegisterClass("ScrcpyLauncherPair", &WndProc); _registered = true; }
        _hwnd = CreateWindowExW(0, "ScrcpyLauncherPair", L.T("Wi-Fi でペアリング", "Pair over Wi-Fi", "通过 Wi-Fi 配对"),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_CLIPCHILDREN, CW_USEDEFAULT, CW_USEDEFAULT, Scale(500), Scale(450), 0, 0, HInstance, 0);
        Theme.Window(_hwnd);
        Child(_hwnd, "STATIC",
            L.T("スマホと PC を同じ Wi-Fi につないでから、スマホで次の画面を開いてください。\r\n", "Connect the phone and PC to the same Wi-Fi, then on the phone open:\r\n", "将手机和电脑连接到同一 Wi-Fi，然后在手机上打开：\r\n") +
            L.T("設定 → システム → 開発者向けオプション → ワイヤレス デバッグ\r\n", "Settings → System → Developer options → Wireless debugging\r\n", "设置 → 系统 → 开发者选项 → 无线调试\r\n") +
            L.T("→「ペア設定コードによるデバイスのペア設定」\r\n\r\n", "→ “Pair device with pairing code”\r\n\r\n", "→“使用配对码配对设备”\r\n\r\n") +
            L.T("画面に出た 6 桁のコードを入れて「ペアリング」を押します。\r\n", "Enter the 6-digit code shown there and press “Pair”.\r\n", "输入屏幕上显示的 6 位配对码，然后点击“配对”。\r\n") +
            L.T("ペアリングが終わるまで、スマホの画面は閉じないでください。", "Keep that screen open on the phone until pairing finishes.", "配对完成前，请不要关闭手机上的该界面。"),
            0, 16, 16, 460, 120, 0);
        Theme.Title(Child(_hwnd, "STATIC", L.T("ペア設定コード（6 桁）", "Pairing code (6 digits)", "配对码（6 位）"), 0, 16, 146, 300, 24, 0));
        _code = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_NUMBER, 16, 174, 140, 36, ID_CODE);
        SendMessageW(_code, EM_LIMITTEXT, 6, 0);
        Child(_hwnd, "STATIC", L.T("IP アドレスとポート（自動で見つからないときだけ入力）", "IP address and port (only if not found automatically)", "IP 地址和端口（仅在无法自动找到时填写）"), 0, 16, 220, 460, 22, 0);
        _addr = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER, 16, 246, 220, 36, ID_ADDR);
        _result = Child(_hwnd, "STATIC", "", 0, 16, 292, 460, 64, ID_RESULT);
        _pair = Child(_hwnd, "BUTTON", L.T("ペアリング", "Pair", "配对"), WS_TABSTOP | BS_DEFPUSHBUTTON, 264, 364, 116, 36, ID_PAIR);
        Child(_hwnd, "BUTTON", L.T("閉じる", "Close", "关闭"), WS_TABSTOP, 388, 364, 88, 36, ID_CLOSE);
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
        SetFocus(_code);
    }

    static string Text(nint h)
    {
        var buf = stackalloc char[64];
        int n = GetWindowTextW(h, buf, 64);
        return new string(buf, 0, n);
    }

    static void Start()
    {
        if (_busy) return;
        _busy = true;
        EnableWindow(_pair, false);
        SetWindowTextW(_result, L.T("ペアリングしています…（10 秒ほどかかることがあります）", "Pairing… (this can take about 10 seconds)", "正在配对…（可能需要约 10 秒）"));
        string code = Text(_code), addr = Text(_addr);
        var hwnd = _hwnd;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { _message = Pairing.Pair(Config.Load(), code, addr); }
            catch (Exception e) { _message = L.T("エラー: ", "Error: ", "错误：") + e.Message; }
            PostMessageW(hwnd, WM_DONE, 0, 0);
        });
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_DONE:
                _busy = false;
                EnableWindow(_pair, true);
                SetWindowTextW(_result, _message.Replace("\n", "\r\n"));
                StatusWindow.Refresh(); // 開いていれば、繋がった状態を見せる
                return 0;
            case WM_COMMAND:
                switch ((int)(w & 0xFFFF))
                {
                    case ID_PAIR: Start(); break;
                    case ID_CLOSE: DestroyWindow(h); break;
                }
                return 0;
            case WM_CLOSE:
                DestroyWindow(h);
                return 0;
            case WM_DESTROY:
                _hwnd = 0;
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }
}
