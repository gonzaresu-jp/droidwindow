using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// ひとつにまとめたメイン画面。左のタブ（ホーム・アプリを選ぶ・設定・はじめに）で右の中身を切り替える。
/// 中身はそれぞれの画面のクラス（StatusWindow・Picker・SettingsWindow・WelcomeWindow）が子パネルとして作る。
/// タブの中身は初めて開いたときに作り、あとは表示を切り替えるだけ（入力途中の内容は、タブを切り替えても残る）。
/// トレイからも、コマンド（settings・welcome・info・setup）からも、同時に開くのは 1 枚だけ
internal static unsafe partial class MainWindow
{
    public enum Tab { Home, Apps, Settings, Welcome }

    /// 右側（タブの中身）の大きさ。各パネルはこの中に収める
    public const int ContentWidth = 640, ContentHeight = 680;
    /// 左の帯（ロゴとタブ）の幅と、ロゴの部分の高さ
    const int NavWidth = 200, HeaderHeight = 72, ContentX = NavWidth + 4, ContentY = 0;
    const int ID_NAV = 100, ID_MIRROR = 101, ID_PICK = 102, ID_APP = 200, MaxAppButtons = 12;
    const int IDOK = 1, IDCANCEL = 2;
    const uint WM_STATUS = WM_APP + 10, WM_ACTIVATE = 0x0006, LB_SETCURSEL = 0x186, LB_GETCURSEL = 0x188;
    const int SW_RESTORE = 9;

    static nint _hwnd, _nav, _home, _conn, _appsLabel, _mirror, _pick;
    static readonly nint[] _panels = new nint[4];
    static readonly List<nint> _appButtons = new();
    static List<PinnedApp> _apps = new();
    static Tab _tab;
    static bool _registered, _standalone, _statusStarted;

    public static nint Current => _hwnd;

    /// コマンド（settings・welcome・info・setup）から、トレイとは別のプロセスで開くとき。閉じたら終わる
    public static int RunStandalone(Tab tab)
    {
        _standalone = true;
        // トレイ以外のプロセスでは接続状態を見張っていないので、この画面のために見る
        if (!Tray.InTray && !_statusStarted)
        {
            _statusStarted = true;
            TrayStatus.Start((_, _) => { var h = _hwnd; if (h != 0) PostMessageW(h, WM_STATUS, 0, 0); });
        }
        Open(tab);
        RunLoop(DialogWindow);
        // 初回の設定のあとトレイに進むことがある。そこで画面を閉じてもトレイごと終わらないように戻す
        _standalone = false;
        return 0;
    }

    /// Tab や Enter をダイアログとして処理するウィンドウ。ペアリング画面が前面ならそちら、それ以外はこの画面
    public static nint DialogWindow()
    {
        nint[] mine = [PairWindow.Current, _hwnd];
        var front = GetForegroundWindow();
        return front != 0 && mine.Contains(front) ? front : mine.FirstOrDefault(w => w != 0);
    }

    /// 開く（開いていれば前に出す）。tab のタブを表示する
    public static void Open(Tab tab = Tab.Home)
    {
        bool created = _hwnd == 0;
        if (created) Create();
        // 初めて出すときは、中身を描き終えるまで DWM で隠しておく（白や途中の描画が一瞬見えるちらつきを防ぐ）
        if (created) Theme.Cloak(_hwnd, true);
        try
        {
            Select(tab);
            if (IsIconic(_hwnd)) ShowWindow(_hwnd, SW_RESTORE);
            ShowWindow(_hwnd, SW_SHOW);
            if (created) Theme.PaintNow(_hwnd);
        }
        finally
        {
            if (created) Theme.Cloak(_hwnd, false); // 途中で失敗しても、見えないままにしない
        }
        SetForegroundWindow(_hwnd);
    }

    static void Create()
    {
        if (!_registered)
        {
            RegisterClass("ScrcpyLauncherMain", &WndProc);
            RegisterClass("ScrcpyLauncherHome", &HomeProc);
            _registered = true;
        }
        const uint style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
        var r = new RECT { Right = Scale(ContentX + ContentWidth + 4), Bottom = Scale(ContentY + ContentHeight + 4) };
        AdjustWindowRectEx(ref r, style, false, 0);
        _hwnd = CreateWindowExW(WS_EX_CONTROLPARENT, "ScrcpyLauncherMain", "DroidWindow", style | WS_CLIPCHILDREN,
            CW_USEDEFAULT, CW_USEDEFAULT, r.Right - r.Left, r.Bottom - r.Top, 0, 0, HInstance, 0);
        Theme.Window(_hwnd);
        // 左のタブは自前で描く（選んでいるタブは丸い背景と緑の印）
        _nav = Child(_hwnd, "LISTBOX", null, WS_TABSTOP | LBS_NOTIFY | LBS_NOINTEGRALHEIGHT | LBS_HASSTRINGS | 0x10 /* LBS_OWNERDRAWFIXED */,
            0, HeaderHeight + 12, NavWidth, ContentHeight - HeaderHeight - 12, ID_NAV);
        SendMessageW(_nav, 0x1A0 /* LB_SETITEMHEIGHT */, 0, Scale(40));
        foreach (var name in new[]
        {
            L.T("ホーム", "Home", "主页"),
            L.T("アプリを選ぶ", "Choose apps", "选择应用"),
            L.T("設定", "Settings", "设置"),
            L.T("はじめに", "Getting started", "入门"),
        })
            SendMessageStr(_nav, LB_ADDSTRING, 0, name);
        Array.Clear(_panels);
    }

    /// タブを切り替える。中身がまだ無ければ作る
    static void Select(Tab tab)
    {
        _tab = tab;
        int i = (int)tab;
        SendMessageW(_nav, LB_SETCURSEL, i, 0);
        if (_panels[i] == 0)
            _panels[i] = tab switch
            {
                Tab.Home => CreateHome(),
                Tab.Apps => Picker.Create(_hwnd, ContentX, ContentY),
                Tab.Settings => SettingsWindow.Create(_hwnd, ContentX, ContentY),
                _ => WelcomeWindow.Create(_hwnd, ContentX, ContentY),
            };
        else if (tab == Tab.Home) { UpdateConnection(); FillApps(); }
        else if (tab == Tab.Apps) Picker.OnShow();
        else if (tab == Tab.Welcome) WelcomeWindow.Refresh();
        for (int j = 0; j < _panels.Length; j++)
            if (_panels[j] != 0) ShowWindow(_panels[j], j == i ? SW_SHOW : 0 /* SW_HIDE */);
    }

    static nint CreateHome()
    {
        _home = Panel(_hwnd, "ScrcpyLauncherHome", ContentX, ContentY, ContentWidth, ContentHeight);
        // 接続状態のカード（左に緑・赤の点）
        Theme.Card(_home, 16, 16, 608, 56);
        Theme.Dot(_home, 34, 38, 12, () => TrayStatus.Connected ? Theme.Green : Theme.Danger);
        _conn = Theme.Title(Child(_home, "STATIC", "", 0x200 /* SS_ENDELLIPSIS */, 58, 31, 550, 26, 0));
        _appsLabel = Theme.Title(Child(_home, "STATIC", L.T("PC で開くアプリ", "Apps to open on the PC", "在电脑上打开的应用"), 0, 16, 92, 608, 26, 0));
        _mirror = Child(_home, "BUTTON", L.T("スマホの画面をそのまま表示", "Mirror the phone screen", "镜像手机屏幕"), WS_TABSTOP | BS_DEFPUSHBUTTON, 16, 290, 300, 36, ID_MIRROR);
        _pick = Child(_home, "BUTTON", L.T("アプリを選ぶ…", "Choose apps…", "选择应用…"), WS_TABSTOP, 324, 290, 160, 36, ID_PICK);
        Theme.Title(Child(_home, "STATIC", L.T("スマホとヘルパーの状態", "Phone and helper app status", "手机与助手应用状态"), 0, 16, 346, 608, 26, 0));
        StatusWindow.Create(_home, 0, 380, ContentHeight - 380);
        UpdateConnection();
        FillApps();
        return _home;
    }

    /// 選んだアプリのボタンを作り直す（4 列 × 3 行まで。多いときはトレイのメニューから）
    static void FillApps()
    {
        if (_home == 0) return;
        foreach (var b in _appButtons) DestroyWindow(b);
        _appButtons.Clear();
        _apps = Config.Load().PinnedApps.ToList();
        for (int i = 0; i < Math.Min(_apps.Count, MaxAppButtons); i++)
        {
            // ボタンの文字は & をアクセスキーとして扱うので、そのまま出すために重ねる
            var b = Theme.Tile(Child(_home, "BUTTON", _apps[i].Name.Replace("&", "&&"), WS_TABSTOP, 16 + (i % 4) * 154, 128 + (i / 4) * 52, 146, 44, ID_APP + i), Helper.CachedIcon(_apps[i].Package));
            // Tab の順番がボタンの並びどおりになるよう、「スマホの画面をそのまま表示」の前に入れる
            SetWindowPos(b, i == 0 ? _appsLabel : _appButtons[^1], 0, 0, 0, 0, 0x13 /* SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE */);
            _appButtons.Add(b);
        }
        SetWindowTextW(_appsLabel, _apps.Count == 0
            ? L.T("PC で開くアプリはまだありません。「アプリを選ぶ…」で選んでください。", "No apps chosen yet. Choose some with “Choose apps…”.", "尚未选择应用。请点击“选择应用…”进行选择。")
            : _apps.Count > MaxAppButtons
                ? L.T($"PC で開くアプリ（ほかの {_apps.Count - MaxAppButtons} 個はタスクトレイのメニューから）", $"Apps to open on the PC ({_apps.Count - MaxAppButtons} more in the tray menu)", $"在电脑上打开的应用（另外 {_apps.Count - MaxAppButtons} 个在托盘菜单中）")
                : L.T("PC で開くアプリ", "Apps to open on the PC", "在电脑上打开的应用"));
    }

    static void UpdateConnection()
    {
        if (_conn == 0) return;
        SetWindowTextW(_conn, TrayStatus.Text);
        Theme.InvalidateRect(_home, 0, 0); // 点の色
    }

    /// スマホとの接続が変わったとき（トレイから呼ぶ）
    public static void StatusChanged()
    {
        if (_hwnd == 0) return;
        UpdateConnection();
        StatusWindow.Refresh(); // ヘルパーの状態も、つながった・切れたで変わるので調べ直す
    }

    /// 「アプリを選ぶ」で保存したとき
    public static void PinnedChanged() => FillApps();

    /// アプリ（package が null ならスマホの画面そのまま）を開く。トレイのプロセスならトレイが開き、
    /// コマンドから開いた画面なら、ショートカットと同じく別のプロセスに任せる（この画面を閉じても開いたままにするため）
    static void Launch(string? package)
    {
        if (Tray.InTray) { Tray.Launch(package); return; }
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (package != null) { psi.ArgumentList.Add("app"); psi.ArgumentList.Add(package); }
            else psi.ArgumentList.Add("mirror");
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception e) { Tools.Error(e.Message); }
    }

    [UnmanagedCallersOnly]
    static nint HomeProc(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_COMMAND:
                int id = (int)(w & 0xFFFF);
                if (id == ID_MIRROR) Launch(null);
                else if (id == ID_PICK) Select(Tab.Apps);
                else if (id >= ID_APP && id - ID_APP < _apps.Count) Launch(_apps[id - ID_APP].Package);
                return 0;
            case WM_DESTROY:
                _home = _conn = _appsLabel = _mirror = _pick = 0;
                _appButtons.Clear();
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        if (msg == 0x000F /* WM_PAINT */) { PaintSidebar(h); return 0; }
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_COMMAND:
                int id = (int)(w & 0xFFFF), code = (int)((w >> 16) & 0xFFFF);
                if (id == ID_NAV && code == LBN_SELCHANGE)
                {
                    int i = (int)SendMessageW(_nav, LB_GETCURSEL, 0, 0);
                    if (i >= 0 && i < _panels.Length) Select((Tab)i);
                }
                // Enter（既定のボタン）は、表示中のタブに渡す（設定・アプリを選ぶの「保存」）。Esc は画面を閉じる
                else if (id == IDOK && _panels[(int)_tab] != 0) SendMessageW(_panels[(int)_tab], WM_COMMAND, w, l);
                else if (id == IDCANCEL) DestroyWindow(h);
                return 0;
            case WM_STATUS:
                StatusChanged();
                return 0;
            case WM_ACTIVATE:
                // ほかの画面（ペアリング・スマホ側の操作）から戻ってきたら、「はじめに」は状態を調べ直す
                if ((w & 0xFFFF) != 0 && _tab == Tab.Welcome) WelcomeWindow.Refresh();
                break;
            case WM_DESTROY:
                _hwnd = _nav = 0;
                Array.Clear(_panels);
                if (_standalone) PostQuitMessage(0);
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    /// 左の帯: 上にアイコンと「DroidWindow」（紺）、その下はタブの背景
    static void PaintSidebar(nint h)
    {
        var hdc = Theme.BeginPaint(h, out var ps);
        int nw = Scale(NavWidth), hh = Scale(HeaderHeight);
        Theme.Fill(hdc, new Theme.Rc(0, 0, nw, Scale(ContentY + ContentHeight + 4)), Theme.Surface);
        Theme.Fill(hdc, new Theme.Rc(0, 0, nw, hh), Theme.Navy);
        int icon = Scale(32);
        Theme.DrawIconEx(hdc, Scale(18), (hh - icon) / 2, AppIcon, icon, icon, 0, 0, 3 /* DI_NORMAL */);
        Theme.Write(hdc, "DroidWindow", new Theme.Rc(Scale(18) + icon + Scale(10), 0, nw - Scale(8), hh), Theme.Text, 0x4 | 0x20 | 0x800, Theme.TitleFont);
        Theme.EndPaint(h, ps);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustWindowRectEx(ref RECT r, uint style, [MarshalAs(UnmanagedType.Bool)] bool menu, uint ex);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
}
