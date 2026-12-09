using System.Runtime.InteropServices;
using System.Text;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 繋がっているスマホとヘルパーの状態を見る画面。開いたとき・「更新」を押したときだけ調べる（ポーリングしない）。
/// ヘルパーが無い・権限が足りないときは、ここから入れる・付与する
internal static unsafe class StatusWindow
{
    const int ID_TEXT = 10, ID_REFRESH = 11, ID_INSTALL = 12, ID_GRANT = 13, ID_PAIR = 14, ID_CLOSE = 2;
    const uint WM_DONE = WM_APP + 3, ES_MULTILINE = 0x4, ES_READONLY = 0x800, ES_AUTOVSCROLL = 0x40;

    static nint _hwnd, _text, _install, _grant, _refresh;
    static bool _registered, _standalone, _busy;
    static string _result = "";

    public static nint Current => _hwnd;

    public static int RunStandalone()
    {
        _standalone = true;
        Open();
        RunLoop(() => PairWindow.Current != 0 ? PairWindow.Current : _hwnd);
        return 0;
    }

    public static void Open()
    {
        if (_hwnd != 0) { SetForegroundWindow(_hwnd); return; }
        if (!_registered) { RegisterClass("ScrcpyLauncherStatus", &WndProc); _registered = true; }
        _hwnd = CreateWindowExW(0, "ScrcpyLauncherStatus", L.T("接続状態・ヘルパー", "Connection & helper app", "连接状态与助手应用"),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX, CW_USEDEFAULT, CW_USEDEFAULT, Scale(560), Scale(480), 0, 0, HInstance, 0);
        _text = Child(_hwnd, "EDIT", "", ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL | WS_VSCROLL, 12, 12, 520, 330, ID_TEXT, WS_EX_CLIENTEDGE);
        _refresh = Child(_hwnd, "BUTTON", L.T("更新", "Refresh", "刷新"), WS_TABSTOP, 12, 352, 92, 30, ID_REFRESH);
        _install = Child(_hwnd, "BUTTON", L.T("ヘルパーを入れる", "Install helper app", "安装助手应用"), WS_TABSTOP, 112, 352, 140, 30, ID_INSTALL);
        _grant = Child(_hwnd, "BUTTON", L.T("権限を付与", "Grant permissions", "授予权限"), WS_TABSTOP, 260, 352, 140, 30, ID_GRANT);
        Child(_hwnd, "BUTTON", L.T("Wi-Fi でペアリング…", "Pair over Wi-Fi…", "通过 Wi-Fi 配对…"), WS_TABSTOP, 12, 390, 180, 30, ID_PAIR);
        Child(_hwnd, "BUTTON", L.T("閉じる", "Close", "关闭"), WS_TABSTOP | BS_DEFPUSHBUTTON, 440, 390, 92, 30, ID_CLOSE);
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
        Work(null);
    }

    /// 開いていれば状態を調べ直す（ペアリング画面から呼ぶ）
    public static void Refresh() { if (_hwnd != 0) Work(null); }

    /// action を実行してから状態を調べ直す。adb は数秒かかるので別スレッドで
    static void Work(Func<Config, string, string>? action)
    {
        if (_busy) return;
        _busy = true;
        foreach (var b in new[] { _refresh, _install, _grant }) EnableWindow(b, false);
        SetWindowTextW(_text, L.T("調べています…", "Checking…", "正在检查…"));
        var hwnd = _hwnd;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { _result = Describe(action); }
            catch (Exception e) { _result = L.T("エラー: ", "Error: ", "错误：") + e.Message; }
            PostMessageW(hwnd, WM_DONE, 0, 0);
        });
    }

    static string Describe(Func<Config, string, string>? action)
    {
        var cfg = Config.Load();
        var sb = new StringBuilder();
        var serial = Connector.Resolve(cfg);
        if (serial == null)
        {
            sb.AppendLine(L.T("スマホが見つかりません。", "Phone not found.", "找不到手机。"));
            sb.AppendLine(L.T("・USB で繋ぐ（初回は USB デバッグを許可）か、", "• Connect by USB (allow USB debugging the first time), or", "・用 USB 连接（首次需允许 USB 调试），或"));
            sb.AppendLine(L.T("・同じ Wi-Fi でワイヤレスデバッグをオンにしてから「更新」を押してください。", "• turn on Wireless debugging on the same Wi-Fi, then press “Refresh”.", "・在同一 Wi-Fi 下开启无线调试，然后点击“刷新”。"));
            sb.AppendLine(L.T("  （Wi-Fi で初めてつなぐときは「Wi-Fi でペアリング…」を押してください）", "  (To connect over Wi-Fi for the first time, press “Pair over Wi-Fi…”)", "  （首次通过 Wi-Fi 连接时，请点击“通过 Wi-Fi 配对…”）"));
            AppendGuide(sb);
            return sb.ToString();
        }
        if (action != null) sb.AppendLine("▶ " + action(cfg, serial)).AppendLine();

        var devs = Connector.Online(cfg);
        sb.AppendLine(L.T("■ 繋がっているスマホ", "■ Connected phones", "■ 已连接的手机"));
        foreach (var d in devs)
        {
            var model = Tools.Run(Tools.Adb(cfg), ["-s", d.Serial, "shell", "getprop", "ro.product.model"]).output.Trim();
            sb.AppendLine($"  {model}  {(d.Tcp ? "Wi-Fi" : "USB")}  {d.Serial}{(d.Serial == serial ? L.T("  ← 使用中", "  ← in use", "  ← 使用中") : "")}");
        }
        var st = Helper.GetStatus(cfg, serial);
        sb.AppendLine().AppendLine(L.T("■ スマホ側ヘルパー（", "■ Helper app on the phone (", "■ 手机上的助手应用（") + Helper.Package + L.T("）", ")", "）"));
        if (!st.Installed)
        {
            sb.AppendLine(L.T("  入っていません。「ヘルパーを入れる」を押すとこの PC から入れます。", "  Not installed. Press “Install helper app” to install it from this PC.", "  未安装。点击“安装助手应用”即可从此电脑安装。"));
            sb.AppendLine(L.T("  （無くてもアプリは開けますが、ロック中の貼り付け・画面が暗くならない機能・Wi-Fi ごとの設定が使えません）", "  (Apps still open without it, but pasting while locked, keeping the screen awake and per-Wi-Fi settings won’t work)", "  （没有它也能打开应用，但无法使用锁屏时粘贴、保持屏幕常亮和按 Wi-Fi 设置等功能）"));
        }
        else
        {
            sb.AppendLine(L.T($"  バージョン: {st.Version}", $"  Version: {st.Version}", $"  版本：{st.Version}") + (Helper.IsOutdated(st.Version)
                ? L.T($"  → 新しい版（{Helper.BundledVersion}）があります。「ヘルパーを入れる」で更新できます", $"  → A newer version ({Helper.BundledVersion}) is available. Update with “Install helper app”", $"  → 有新版本（{Helper.BundledVersion}）。可点击“安装助手应用”更新") : ""));
            sb.AppendLine(L.T("  貼り付け用のユーザー補助: ", "  Accessibility service for pasting: ", "  用于粘贴的无障碍服务：") + st.Accessibility switch
            { true => L.T("オン", "On", "开"), false => L.T("オフ →「権限を付与」を押してください", "Off → press “Grant permissions”", "关 → 请点击“授予权限”"), null => L.T("不明", "Unknown", "未知") });
            sb.AppendLine(L.T("  ワイヤレスデバッグを自動でオンにする Wi-Fi: ", "  Wi-Fi networks that auto-enable Wireless debugging: ", "  自动开启无线调试的 Wi-Fi：") + (string.IsNullOrEmpty(st.Trusted) ? L.T("未設定（スマホのヘルパーアプリで登録）", "None (add them in the helper app on the phone)", "未设置（在手机上的助手应用中添加）") : st.Trusted));
        }
        sb.AppendLine(L.T($"  ワイヤレスデバッグ: {(st.WirelessDebug ? "オン" : "オフ")}", $"  Wireless debugging: {(st.WirelessDebug ? "On" : "Off")}", $"  无线调试：{(st.WirelessDebug ? "开" : "关")}"));
        AppendGuide(sb);
        return sb.ToString();
    }

    static void AppendGuide(StringBuilder sb)
    {
        sb.AppendLine().AppendLine(L.T("■ ダウンロード", "■ Download", "■ 下载"));
        sb.AppendLine(L.T("  PC 版・スマホ用ヘルパー: ", "  PC app & phone helper app: ", "  电脑版和手机助手应用：") + Helper.DownloadUrl);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        switch (msg)
        {
            case WM_DONE:
                _busy = false;
                SetWindowTextW(_text, _result.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"));
                foreach (var b in new[] { _refresh, _install, _grant }) EnableWindow(b, true);
                return 0;
            case WM_COMMAND:
                switch ((int)(w & 0xFFFF))
                {
                    case ID_REFRESH: Work(null); break;
                    case ID_INSTALL: Work(Helper.Install); break;
                    case ID_GRANT: Work(Helper.Grant); break;
                    case ID_PAIR: PairWindow.Open(); break;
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
