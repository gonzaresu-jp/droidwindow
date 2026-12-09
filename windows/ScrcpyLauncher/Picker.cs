using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// スマホのアプリ一覧を自動で取得し、PC で開きたいものを選ぶ画面。
/// 左 = スマホのアプリ一覧（検索可）、右 = PC で開くアプリ。ダブルクリックかボタンで移す
internal static unsafe partial class Picker
{
    const int ID_FILTER = 10, ID_ALL = 11, ID_STATUS = 12, ID_PINNED = 13, ID_ADD = 14, ID_REMOVE = 15, ID_OK = 1, ID_CANCEL = 2;
    const uint WM_LOADED = WM_APP + 2, LBN_DBLCLK = 2, LB_GETCURSEL = 0x188;

    static nint _hwnd, _filter, _allList, _pinnedList, _status, _ok;
    static bool _registered, _standalone;
    static List<PinnedApp> _all = new();     // スマホのアプリ
    static List<PinnedApp> _shown = new();   // 左に表示中（検索・選択済みを除く）
    static List<PinnedApp> _pinned = new();  // 右（PC で開くアプリ、並び順どおり）
    static string? _loadError;

    public static nint Current => _hwnd;

    /// setup コマンドから単独で開くとき
    public static int RunStandalone()
    {
        _standalone = true;
        Open();
        RunLoop(() => _hwnd);
        return 0;
    }

    public static void Open()
    {
        if (_hwnd != 0) { SetForegroundWindow(_hwnd); return; }
        if (!_registered) { RegisterClass("ScrcpyLauncherPicker", &WndProc); _registered = true; }

        _hwnd = CreateWindowExW(0, "ScrcpyLauncherPicker", L.T("PC で開くアプリを選ぶ", "Choose apps to open on the PC", "选择要在电脑上打开的应用"),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX, CW_USEDEFAULT, CW_USEDEFAULT, Scale(720), Scale(580), 0, 0, HInstance, 0);
        Child(_hwnd, "STATIC", L.T("スマホのアプリ", "Apps on the phone", "手机上的应用"), 0, 12, 10, 300, 20, 0);
        Child(_hwnd, "STATIC", L.T("PC で開くアプリ", "Apps to open on the PC", "在电脑上打开的应用"), 0, 400, 10, 300, 20, 0);
        _filter = Child(_hwnd, "EDIT", "", WS_TABSTOP | ES_AUTOHSCROLL, 12, 34, 290, 26, ID_FILTER, WS_EX_CLIENTEDGE);
        SendMessageStr(_filter, 0x1501 /* EM_SETCUEBANNER */, 1, L.T("検索", "Search", "搜索"));
        _allList = Child(_hwnd, "LISTBOX", null, WS_TABSTOP | WS_VSCROLL | LBS_NOTIFY | LBS_NOINTEGRALHEIGHT | LBS_HASSTRINGS,
            12, 66, 290, 380, ID_ALL, WS_EX_CLIENTEDGE);
        Child(_hwnd, "BUTTON", L.T("追加 →", "Add →", "添加 →"), WS_TABSTOP, 312, 200, 78, 32, ID_ADD);
        Child(_hwnd, "BUTTON", L.T("← 外す", "← Remove", "← 移除"), WS_TABSTOP, 312, 240, 78, 32, ID_REMOVE);
        _pinnedList = Child(_hwnd, "LISTBOX", null, WS_TABSTOP | WS_VSCROLL | LBS_NOTIFY | LBS_NOINTEGRALHEIGHT | LBS_HASSTRINGS,
            400, 34, 290, 412, ID_PINNED, WS_EX_CLIENTEDGE);
        _status = Child(_hwnd, "STATIC", L.T("スマホからアプリ一覧を取得しています…", "Getting the app list from the phone…", "正在从手机获取应用列表…"), 0, 12, 456, 680, 40, ID_STATUS);
        _ok = Child(_hwnd, "BUTTON", L.T("保存", "Save", "保存"), WS_TABSTOP | BS_DEFPUSHBUTTON, 498, 500, 92, 30, ID_OK);
        Child(_hwnd, "BUTTON", L.T("キャンセル", "Cancel", "取消"), WS_TABSTOP, 598, 500, 92, 30, ID_CANCEL);
        EnableWindow(_ok, false);

        _pinned = Config.Load().PinnedApps.ToList();
        FillPinned();
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);

        var hwnd = _hwnd;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { _all = LoadApps(Config.Load(), out _loadError); }
            catch (Exception e) { _all = new(); _loadError = e.Message; }
            PostMessageW(hwnd, WM_LOADED, 0, 0);
        });
    }

    static List<PinnedApp> LoadApps(Config cfg, out string? error)
    {
        error = null;
        var serial = Connector.Resolve(cfg);
        if (serial == null) { error = L.T("スマホが見つかりません。USB で繋ぐか、ワイヤレスデバッグをオンにしてから開き直してください。", "Phone not found. Connect it by USB or turn on Wireless debugging, then reopen this window.", "找不到手机。请用 USB 连接或开启无线调试后重新打开此窗口。"); return new(); }
        var (_, o) = Tools.Run(Tools.Scrcpy(cfg), ["-s", serial, "--list-apps"], 60000);
        var apps = ParseAppList(o)
            .GroupBy(a => a.Package).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (apps.Count == 0) error = L.T("アプリ一覧を取得できませんでした。", "Couldn’t get the app list.", "无法获取应用列表。");
        return apps;
    }

    /// scrcpy --list-apps の出力を読む。
    ///   " * 表示名      com.example.app"  （* = プリインストール、- = 自分で入れたアプリ。どちらも出す）
    /// 表示名が長いと、パッケージ名だけが次の行に折り返される（Xperia で実測）
    internal static List<PinnedApp> ParseAppList(string output)
    {
        var list = new List<PinnedApp>();
        string? pendingName = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var full = AppLine().Match(line);
            if (full.Success)
            {
                list.Add(new PinnedApp { Name = full.Groups[1].Value.Trim(), Package = full.Groups[2].Value });
                pendingName = null;
                continue;
            }
            var head = AppHead().Match(line);
            if (head.Success) { pendingName = head.Groups[1].Value.Trim(); continue; }
            var pkg = PackageOnly().Match(line);
            if (pendingName != null && pkg.Success)
                list.Add(new PinnedApp { Name = pendingName, Package = pkg.Groups[1].Value });
            pendingName = null;
        }
        return list;
    }

    static void Refill()
    {
        var f = GetText(_filter).Trim();
        _shown = _all.Where(a => _pinned.All(p => p.Package != a.Package)
                              && (f == "" || a.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
                                          || a.Package.Contains(f, StringComparison.OrdinalIgnoreCase))).ToList();
        SendMessageW(_allList, LB_RESETCONTENT, 0, 0);
        foreach (var a in _shown) SendMessageStr(_allList, LB_ADDSTRING, 0, a.Name);
        UpdateStatus();
    }

    static void FillPinned()
    {
        SendMessageW(_pinnedList, LB_RESETCONTENT, 0, 0);
        foreach (var p in _pinned) SendMessageStr(_pinnedList, LB_ADDSTRING, 0, p.Name);
    }

    static void Add()
    {
        int i = (int)SendMessageW(_allList, LB_GETCURSEL, 0, 0);
        if (i < 0 || i >= _shown.Count) return;
        _pinned.Add(_shown[i]);
        FillPinned();
        Refill();
        SendMessageW(_allList, 0x186 /* LB_SETCURSEL */, Math.Min(i, _shown.Count - 1), 0);
    }

    static void Remove()
    {
        int i = (int)SendMessageW(_pinnedList, LB_GETCURSEL, 0, 0);
        if (i < 0 || i >= _pinned.Count) return;
        _pinned.RemoveAt(i);
        FillPinned();
        if (_all.Count > 0) Refill();
        SendMessageW(_pinnedList, 0x186, Math.Min(i, _pinned.Count - 1), 0);
    }

    static void UpdateStatus() =>
        SetWindowTextW(_status, L.T($"左のアプリをダブルクリック（または「追加 →」）で右へ。右をダブルクリックで外せます。PC で開くアプリ {_pinned.Count} 個（スマホのアプリ {_all.Count} 個）", $"Double-click an app on the left (or press “Add →”) to add it; double-click on the right to remove. {_pinned.Count} apps to open on the PC ({_all.Count} apps on the phone)", $"双击左侧的应用（或点击“添加 →”）即可添加到右侧；双击右侧的应用即可移除。在电脑上打开的应用：{_pinned.Count} 个（手机上的应用：{_all.Count} 个）"));

    static void Save()
    {
        var cfg = Config.Load();
        var before = cfg.PinnedApps.ToList();
        // 画面の形・ウィンドウの位置は、この画面を開いている間にトレイが書き換えていることがあるので、今のファイルの値を引き継ぐ
        foreach (var p in _pinned)
            if (before.FirstOrDefault(b => b.Package == p.Package) is { } cur) { p.Size = cur.Size; p.Window = cur.Window; }
        cfg.PinnedApps = _pinned.ToList();
        cfg.Save();
        ShowWindow(_hwnd, 0 /* SW_HIDE */);
        // ショートカット作成（アイコン取得を含む）は数秒かかるので画面を隠してから。
        // setup 単独起動ではプロセスが終わる前に済ませる必要があるので同期で
        if (_standalone) { Shortcut.Sync(before, cfg.PinnedApps); DestroyWindow(_hwnd); }
        else { DestroyWindow(_hwnd); ThreadPool.QueueUserWorkItem(_ => Shortcut.Sync(before, cfg.PinnedApps)); }
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        switch (msg)
        {
            case WM_LOADED:
                if (_loadError != null) SetWindowTextW(_status, _loadError);
                else { EnableWindow(_ok, true); Refill(); }
                return 0;
            case WM_COMMAND:
                int id = (int)(w & 0xFFFF), code = (int)((w >> 16) & 0xFFFF);
                if (id == ID_FILTER && code == EN_CHANGE && _all.Count > 0) Refill();
                else if ((id == ID_ALL && code == LBN_DBLCLK) || (id == ID_ADD && code == 0)) Add();
                else if ((id == ID_PINNED && code == LBN_DBLCLK) || (id == ID_REMOVE && code == 0)) Remove();
                else if (id == ID_OK && _all.Count > 0) Save();
                else if (id == ID_CANCEL) DestroyWindow(h);
                return 0;
            case WM_CTLCOLORSTATIC:
                return GetSysColorBrush(COLOR_WINDOW); // 静的テキストの背景をウィンドウ色に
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

    [GeneratedRegex(@"^ [\*\-] (.+?)\s{2,}([A-Za-z][\w]*(?:\.[\w]+)+)$")]
    private static partial Regex AppLine();

    [GeneratedRegex(@"^ [\*\-] (.+)$")]
    private static partial Regex AppHead();

    [GeneratedRegex(@"^\s{4,}([A-Za-z][\w]*(?:\.[\w]+)+)$")]
    private static partial Regex PackageOnly();
}
