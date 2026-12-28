using System.Runtime.InteropServices;
using System.Text;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 繋がっているスマホとヘルパーの状態（メイン画面の「ホーム」の下半分）。開いたとき・「更新」を押したときだけ調べる（ポーリングしない）。
/// ヘルパーが無い・権限が足りないときは、ここから入れる・付与する
internal static unsafe class StatusWindow
{
    const int ID_TEXT = 10, ID_REFRESH = 11, ID_INSTALL = 12, ID_GRANT = 13, ID_PAIR = 14, ID_REPORT = 15, ID_GUIDE = 16, ID_COMPACT = 17;
    const int ID_G_TEXT = 30, ID_G_DOWNLOAD = 31, ID_G_CLOSE = 32;
    const uint WM_DONE = WM_APP + 3, WM_REPORTED = WM_APP + 4, ES_MULTILINE = 0x4, ES_READONLY = 0x800, ES_AUTOVSCROLL = 0x40;

    static nint _hwnd, _text, _install, _grant, _refresh, _report;
    static bool _registered, _busy, _reporting;
    static nint _guideHwnd;
    static bool _guideRegistered;
    /// 窓を作るたびに増やす。閉じて開き直したあとに届いた、古い窓で始めた調べの結果を使わないため
    static volatile int _gen;
    /// 裏の調べの結果と、それを始めた窓の番号
    static (int Gen, string Text)? _done;
    static readonly object _doneGate = new();

    /// メイン画面の「ホーム」の下半分（ヘルパーの状態）を parent の中に作る。作ったらすぐ調べる
    public static nint Create(nint parent, int x, int y, int h)
    {
        if (!_registered) { RegisterClass("ScrcpyLauncherStatus", &WndProc); _registered = true; }
        lock (_doneGate) { _gen++; _done = null; }
        _hwnd = Panel(parent, "ScrcpyLauncherStatus", x, y, MainWindow.ContentWidth, h);
        ShowWindow(_hwnd, SW_SHOW);
        _text = Child(_hwnd, "EDIT", "", ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL | WS_VSCROLL, 16, 0, 608, 124, ID_TEXT, WS_EX_CLIENTEDGE);
        // 操作ガイドは状態の欄と分け、よく使うものは常に見える 2 行にまとめる（詳しくは「操作一覧…」）
        Theme.Dim(Child(_hwnd, "EDIT", CompactGuide(), ES_MULTILINE | ES_READONLY, 16, 130, 608, 52, ID_COMPACT, WS_EX_CLIENTEDGE));
        // 困ったときの報告。診断情報をクリップボードに入れてから GitHub の報告画面を開く（自動では送らない）
        Child(_hwnd, "BUTTON", L.T("操作一覧…", "Controls…", "操作一览…"), WS_TABSTOP, 16, 192, 136, 32, ID_GUIDE);
        _report = Child(_hwnd, "BUTTON", L.T("不具合を報告…", "Report a problem…", "报告问题…"), WS_TABSTOP, 160, 192, 152, 32, ID_REPORT);
        Theme.Dim(Child(_hwnd, "STATIC", L.T("診断情報をコピーして、GitHub の報告画面を開きます（自動では送りません）",
            "Copies diagnostic information and opens the bug report page on GitHub (nothing is sent automatically)",
            "复制诊断信息并打开 GitHub 的问题报告页面（不会自动发送）"), 0, 320, 192, 304, 40, 0));
        _refresh = Child(_hwnd, "BUTTON", L.T("更新", "Refresh", "刷新"), WS_TABSTOP, 16, h - 52, 96, 36, ID_REFRESH);
        _install = Child(_hwnd, "BUTTON", L.T("ヘルパーを入れる", "Install helper app", "安装助手应用"), WS_TABSTOP, 120, h - 52, 164, 36, ID_INSTALL);
        _grant = Child(_hwnd, "BUTTON", L.T("権限を付与", "Grant permissions", "授予权限"), WS_TABSTOP, 292, h - 52, 156, 36, ID_GRANT);
        Child(_hwnd, "BUTTON", L.T("Wi-Fi でつなぐ…", "Connect over Wi-Fi…", "通过 Wi-Fi 连接…"), WS_TABSTOP, 456, h - 52, 168, 36, ID_PAIR);
        Work(null);
        return _hwnd;
    }

    /// 常に見える 2 行の操作ガイド（「操作一覧…」を開かなくても、大事な操作を忘れないように）
    static string CompactGuide() => L.T(
        "戻る: 右クリック / Alt+B　ホーム: Alt+H　最近: Alt+S\r\n貼り付け: Ctrl+V（文字と画像）　スクショ: Ctrl+Shift+S　入力切替: 半角/全角 / Ctrl+Space",
        "Back: right-click / Alt+B    Home: Alt+H    Recent: Alt+S\r\nPaste: Ctrl+V (text and images)    Screenshot: Ctrl+Shift+S    Input: Ctrl+Space",
        "返回：右键 / Alt+B　主屏幕：Alt+H　最近：Alt+S\r\n粘贴：Ctrl+V（文字和图片）　截图：Ctrl+Shift+S　切换输入：Ctrl+Space");

    static string GuideText()
    {
        var sb = new StringBuilder();
        AppendGuide(sb);
        return sb.ToString().Replace("\n", "\r\n").Replace("\r\r\n", "\r\n").TrimStart('\r', '\n');
    }

    /// 操作の一覧（キー・ダウンロード先）を別の小窓で開く
    static void OpenGuide()
    {
        if (_guideHwnd != 0) { SetForegroundWindow(_guideHwnd); return; }
        if (!_guideRegistered) { RegisterClass("ScrcpyLauncherGuide", &GuideProc); _guideRegistered = true; }
        const uint style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_CLIPCHILDREN;
        var r = new Win32.RECT { Right = Scale(560), Bottom = Scale(420) };
        AdjustWindowRectEx(ref r, style, false, 0);
        var owner = MainWindow.Current != 0 ? MainWindow.Current : GetAncestor(_hwnd, 2 /* GA_ROOT */);
        _guideHwnd = CreateWindowExW(0, "ScrcpyLauncherGuide", L.T("操作一覧", "Controls", "操作一览"), style,
            CW_USEDEFAULT, CW_USEDEFAULT, r.Right - r.Left, r.Bottom - r.Top, owner, 0, HInstance, 0);
        Theme.Window(_guideHwnd);
        Child(_guideHwnd, "EDIT", GuideText(), ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL | WS_VSCROLL | WS_BORDER, 16, 16, 528, 316, ID_G_TEXT);
        Child(_guideHwnd, "BUTTON", L.T("ダウンロードページを開く", "Open download page", "打开发布页面"), WS_TABSTOP, 16, 344, 220, 36, ID_G_DOWNLOAD);
        Child(_guideHwnd, "BUTTON", L.T("閉じる", "Close", "关闭"), WS_TABSTOP, 456, 344, 88, 36, ID_G_CLOSE);
        ShowWindow(_guideHwnd, SW_SHOW);
        SetForegroundWindow(_guideHwnd);
    }

    /// 開いていれば状態を調べ直す（ペアリング画面から呼ぶ）
    public static void Refresh() { if (_hwnd != 0) Work(null); }

    /// action を実行してから状態を調べ直す。adb は数秒かかるので別スレッドで
    static void Work(Func<Config, string, string>? action)
    {
        if (_busy) return;
        _busy = true;
        foreach (var b in new[] { _refresh, _install, _grant, _report }) EnableWindow(b, false);
        SetWindowTextW(_text, L.T("調べています…", "Checking…", "正在检查…"));
        var hwnd = _hwnd;
        int gen = _gen;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string text;
            try { text = Describe(action); }
            catch (Exception e) { text = L.T("エラー: ", "Error: ", "错误：") + e.Message; }
            lock (_doneGate) { if (gen != _gen) return; _done = (gen, text); }
            PostMessageW(hwnd, WM_DONE, gen, 0);
        });
    }

    static string Describe(Func<Config, string, string>? action)
    {
        var cfg = Config.Load();
        var sb = new StringBuilder();
        var serial = Connector.Resolve(cfg, useFallback: cfg.AutoConnectWifi, discover: cfg.AutoConnectWifi); // 画面を見ただけではつなぎに行かない（自動でつなぐ設定がオフのとき）
        if (serial == null)
        {
            sb.AppendLine(L.T("スマホが見つかりません。", "Phone not found.", "找不到手机。"));
            sb.AppendLine(L.T("・USB で繋ぐ（初回は USB デバッグを許可）か、", "• Connect by USB (allow USB debugging the first time), or", "・用 USB 连接（首次需允许 USB 调试），或"));
            sb.AppendLine(L.T("・同じ Wi-Fi でワイヤレスデバッグをオンにしてから「更新」を押してください。", "• turn on Wireless debugging on the same Wi-Fi, then press “Refresh”.", "・在同一 Wi-Fi 下开启无线调试，然后点击“刷新”。"));
            sb.AppendLine(L.T("  （Wi-Fi で初めてつなぐときは、USB でつないだまま「Wi-Fi でつなぐ…」を押してください）", "  (To connect over Wi-Fi for the first time, press “Connect over Wi-Fi…” with USB connected)", "  （首次通过 Wi-Fi 连接时，请在连接 USB 的状态下点击“通过 Wi-Fi 连接…”）"));
            return sb.ToString();
        }
        if (action != null) sb.AppendLine("▶ " + action(cfg, serial)).AppendLine();

        var devs = Connector.Online(cfg);
        sb.AppendLine(L.T("■ 繋がっているスマホ", "■ Connected phones", "■ 已连接的手机"));
        foreach (var d in devs)
        {
            var model = Tools.RunOut(Tools.Adb(cfg), ["-s", d.Serial, "shell", "getprop", "ro.product.model"]).output.Trim();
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
                ? L.T($"  → 新しい版（{Helper.BundledVersion}）があります。つながったときに自動で更新します（「ヘルパーを入れる」ですぐ更新できます）", $"  → A newer version ({Helper.BundledVersion}) is available. It updates automatically when connected (or press “Install helper app” now)", $"  → 有新版本（{Helper.BundledVersion}）。连接时会自动更新（也可点击“安装助手应用”立即更新）") : L.T("  （最新）", "  (up to date)", "  （最新）")));
            if (st.Accessibility != null)
            {
                sb.AppendLine(L.T("  貼り付け用のユーザー補助: ", "  Accessibility service for pasting: ", "  用于粘贴的无障碍服务：") + st.Accessibility switch
                { true => L.T("オン", "On", "开"),
                  false when st.Granted == true => L.T("オフ（PC でアプリを開いている間だけ、自動でオンになります）", "Off (turns on automatically only while an app is open on the PC)", "关（仅在电脑上打开应用期间自动开启）"),
                  false => L.T("オフ →「権限を付与」を押してください", "Off → press “Grant permissions”", "关 → 请点击“授予权限”") });
            }
            else if (st.Granted != null)
            {
                sb.AppendLine(L.T("  権限（Wi-Fi の自動切り替え）: ", "  Permission (auto Wi-Fi switching): ", "  权限（Wi-Fi 自动切换）：") + (st.Granted == true
                    ? L.T("付与済み", "Granted", "已授予")
                    : L.T("未付与 →「権限を付与」を押してください", "Not granted → press “Grant permissions”", "未授予 → 请点击“授予权限”")));
            }
            sb.AppendLine(L.T("  ワイヤレスデバッグを自動でオンにする Wi-Fi: ", "  Wi-Fi networks that auto-enable Wireless debugging: ", "  自动开启无线调试的 Wi-Fi：") + (string.IsNullOrEmpty(st.Trusted) ? L.T("未設定（スマホのヘルパーアプリで登録）", "None (add them in the helper app on the phone)", "未设置（在手机上的助手应用中添加）") : st.Trusted));
        }
        sb.AppendLine(L.T($"  ワイヤレスデバッグ: {(st.WirelessDebug ? "オン" : "オフ")}", $"  Wireless debugging: {(st.WirelessDebug ? "On" : "Off")}", $"  无线调试：{(st.WirelessDebug ? "开" : "关")}"));
        return sb.ToString();
    }

    static void AppendGuide(StringBuilder sb)
    {
        sb.AppendLine().AppendLine(L.T("■ アプリのウィンドウでの操作", "■ Keys in an app window", "■ 应用窗口中的操作"));
        sb.AppendLine(L.T("  戻る: 右クリック / Alt+B　　ホーム: Alt+H　　最近使ったアプリ: Alt+S",
            "  Back: right-click / Alt+B    Home: Alt+H    Recent apps: Alt+S",
            "  返回：右键 / Alt+B　　主屏幕：Alt+H　　最近使用的应用：Alt+S"));
        sb.AppendLine(L.T("  貼り付け: Ctrl+V（文字と画像）　　スクリーンショット: Ctrl+Shift+S（ピクチャの DroidWindow に保存）",
            "  Paste: Ctrl+V (text and images)    Screenshot: Ctrl+Shift+S (saved to Pictures\\DroidWindow)",
            "  粘贴：Ctrl+V（文字和图片）　　截图：Ctrl+Shift+S（保存到“图片”中的 DroidWindow）"));
        sb.AppendLine(L.T("  日本語の入力: 半角/全角キー　　スマホのキーボードの言語: Ctrl+Space",
            "  Switch the phone keyboard language: Ctrl+Space",
            "  切换手机键盘的语言：Ctrl+Space"));
        sb.AppendLine(L.T("  Android 13 以前: 窓を切り替えたら、窓の中を一度クリックしてから入力（打った文字が前の窓やスマホ本体に入るのを防ぐ）",
            "  Android 13 and earlier: after switching windows, click inside the window once before typing (otherwise text may go to the previous window or the phone itself)",
            "  Android 13 及更早版本：切换窗口后，先在窗口内点击一次再输入（否则文字可能输入到上一个窗口或手机本身）"));
        sb.AppendLine(L.T("  Android 12 以前: スマホがロック中はアプリを表示できません。スマホのロックを解除してください",
            "  Android 12 and earlier: apps can’t be shown while the phone is locked. Unlock the phone",
            "  Android 12 及更早版本：手机锁定时无法显示应用。请解锁手机"));
        sb.AppendLine().AppendLine(L.T("■ ダウンロード", "■ Download", "■ 下载"));
        sb.AppendLine(L.T("  PC 版・スマホ用ヘルパー: ", "  PC app & phone helper app: ", "  电脑版和手机助手应用：") + Helper.DownloadUrl);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &WndProcCore);

    static nint WndProcCore(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_REPORTED:
                _reporting = false;
                if (!_busy) EnableWindow(_report, true);
                return 0;
            case WM_DONE:
                (int Gen, string Text)? done;
                lock (_doneGate) { done = _done; _done = null; }
                if (done is not { } d || d.Gen != w || w != _gen) return 0;
                _busy = false;
                SetWindowTextW(_text, d.Text.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"));
                foreach (var b in new[] { _refresh, _install, _grant }) EnableWindow(b, true);
                if (!_reporting) EnableWindow(_report, true); // 報告を作っている間は押せないまま
                return 0;
            case WM_COMMAND:
                if (((w >> 16) & 0xFFFF) != 0) return 0; // ボタンのクリック（BN_CLICKED）だけ扱う（EDIT の EN_SETFOCUS 等を無視）
                switch ((int)(w & 0xFFFF))
                {
                    case ID_REFRESH: Work(null); break;
                    case ID_INSTALL:
                        Work(Helper.Install);
                        SetWindowTextW(_text, L.T("ヘルパーを入れています…\r\n\r\n", "Installing the helper app…\r\n\r\n", "正在安装助手应用…\r\n\r\n") + Helper.PlayProtectHint);
                        break;
                    case ID_GRANT: Work(Helper.Grant); break;
                    case ID_PAIR: PairWindow.Open(); break;
                    case ID_GUIDE: OpenGuide(); break;
                    case ID_REPORT:
                        // adb を何度か呼ぶので画面のスレッドでは作らない。作っている間はボタンを押せなくする
                        _reporting = true;
                        EnableWindow(_report, false);
                        // クリップボードの持ち主は、この画面の一番上の窓（作っている間にメイン画面を閉じられたら、Diag が常駐の窓に替える）
                        var hwnd = _hwnd;
                        var owner = GetAncestor(hwnd, 2 /* GA_ROOT */);
                        ThreadPool.QueueUserWorkItem(_ => { Diag.CopyAndOpenIssue(owner); PostMessageW(hwnd, WM_REPORTED, 0, 0); });
                        break;
                }
                return 0;
            case WM_DESTROY:
                _hwnd = 0;
                _busy = _reporting = false;
                lock (_doneGate) { _gen++; _done = null; }
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    [UnmanagedCallersOnly]
    static nint GuideProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &GuideProcCore);

    static nint GuideProcCore(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_COMMAND:
                if (((w >> 16) & 0xFFFF) != 0) return 0;
                switch ((int)(w & 0xFFFF))
                {
                    case ID_G_DOWNLOAD:
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Helper.DownloadUrl) { UseShellExecute = true }); }
                        catch (Exception e) { Tools.Error(h, e.Message); }
                        break;
                    case ID_G_CLOSE: DestroyWindow(h); break;
                }
                return 0;
            case WM_DESTROY:
                _guideHwnd = 0;
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }
}
