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
    const int ID_NAV = 100, ID_MIRROR = 101, ID_PICK = 102, ID_PHONE = 103, ID_BUY = 104, ID_SHOTS = 105, ID_VIDEOS = 106, ID_APP = 200, MaxAppButtons = 12;
    const int IDOK = 1, IDCANCEL = 2;
    const uint WM_STATUS = WM_APP + 10, WM_PHONECHANGED = WM_APP + 11, WM_ACTIVATE = 0x0006, LB_SETCURSEL = 0x186, LB_GETCURSEL = 0x188;
    const int SW_RESTORE = 9;

    static nint _hwnd, _nav, _home, _conn, _appsLabel, _mirror, _pick, _phone, _buy;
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
        KeepFocusVisible();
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
        FitToScreen(r.Right - r.Left, r.Bottom - r.Top);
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

    // 画面（作業領域）に収まらないとき（1366×768 や、1080p で 150% 表示のノート PC など）は、ウィンドウを作業領域の高さにして
    // 右にスクロールバーを出し、右側の中身（タブのパネル）を上下に動かす。左の帯（ロゴとタブ）は動かさない
    static int _scroll, _scrollMax, _wheel;

    static void FitToScreen(int outerW, int outerH)
    {
        _scroll = _scrollMax = 0;
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!GetMonitorInfoW(MonitorFromWindow(_hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref mi)) return;
        int workH = mi.rcWork.Bottom - mi.rcWork.Top;
        // テスト用: 環境変数 DROIDWINDOW_TEST_WORKH で作業領域の高さを小さく見せる（小さい画面での見え方を確かめる）
        if (int.TryParse(Environment.GetEnvironmentVariable("DROIDWINDOW_TEST_WORKH"), out var testH) && testH > 200) workH = Math.Min(workH, testH);
        if (outerH <= workH) return;
        SetWindowLongW(_hwnd, -16 /* GWL_STYLE */, GetWindowLongW(_hwnd, -16) | (int)WS_VSCROLL);
        // 上端を作業領域の上に合わせ、スクロールバーの幅だけ広げる
        GetWindowRect(_hwnd, out var wr);
        int x = Math.Clamp(wr.Left, mi.rcWork.Left, Math.Max(mi.rcWork.Left, mi.rcWork.Right - outerW));
        SetWindowPos(_hwnd, 0, x, mi.rcWork.Top, outerW + GetSystemMetrics(2 /* SM_CXVSCROLL */), workH, 0x0004 /* SWP_NOZORDER */ | 0x0020 /* SWP_FRAMECHANGED */);
        GetClientRect(_hwnd, out var cr);
        var si = new SCROLLINFO { cbSize = (uint)sizeof(SCROLLINFO), fMask = 0x1 | 0x2 | 0x4 /* SIF_RANGE | SIF_PAGE | SIF_POS */,
            nMin = 0, nMax = Scale(ContentY + ContentHeight + 4) - 1, nPage = (uint)(cr.Bottom - cr.Top), nPos = 0 };
        _scrollMax = Math.Max(0, si.nMax + 1 - (int)si.nPage);
        SetScrollInfo(_hwnd, 1 /* SB_VERT */, ref si, true);
    }

    static void ScrollTo(int pos)
    {
        pos = Math.Clamp(pos, 0, _scrollMax);
        if (pos == _scroll) return;
        _scroll = pos;
        var si = new SCROLLINFO { cbSize = (uint)sizeof(SCROLLINFO), fMask = 0x4 /* SIF_POS */, nPos = pos };
        SetScrollInfo(_hwnd, 1 /* SB_VERT */, ref si, true);
        foreach (var p in _panels) if (p != 0) PlacePanel(p);
    }

    static nint _lastFocus;
    /// Tab キーで、見えていない部品（スクロールの外）にフォーカスが移ったら、そこまでスクロールする。
    /// メッセージのたびに呼ばれる（DialogWindow から）ので、フォーカスが変わったときだけ調べる
    static void KeepFocusVisible()
    {
        if (_scrollMax == 0 || _hwnd == 0) return;
        var f = GetFocus();
        if (f == _lastFocus) return;
        _lastFocus = f;
        if (f == 0 || f == _nav || GetAncestor(f, 2 /* GA_ROOT */) != _hwnd) return;
        GetWindowRect(f, out var fr);
        GetClientRect(_hwnd, out var cr);
        var top = new POINT(); ClientToScreen(_hwnd, ref top);
        int pad = Scale(8), viewTop = top.Y, viewBottom = top.Y + cr.Bottom;
        if (fr.Top < viewTop) ScrollTo(_scroll - (viewTop - fr.Top) - pad);
        else if (fr.Bottom > viewBottom) ScrollTo(_scroll + (fr.Bottom - viewBottom) + pad);
    }

    static void PlacePanel(nint panel) =>
        SetWindowPos(panel, 0, Scale(ContentX), Scale(ContentY) - _scroll, 0, 0, 0x0001 /* SWP_NOSIZE */ | 0x0004 /* SWP_NOZORDER */ | 0x0010 /* SWP_NOACTIVATE */);

    static void OnScroll(int code)
    {
        var si = new SCROLLINFO { cbSize = (uint)sizeof(SCROLLINFO), fMask = 0x10 | 0x2 /* SIF_TRACKPOS | SIF_PAGE */ };
        GetScrollInfo(_hwnd, 1, ref si);
        int line = Scale(40), page = Math.Max(line, (int)si.nPage - line);
        ScrollTo(code switch
        {
            0 /* SB_LINEUP */ => _scroll - line,
            1 /* SB_LINEDOWN */ => _scroll + line,
            2 /* SB_PAGEUP */ => _scroll - page,
            3 /* SB_PAGEDOWN */ => _scroll + page,
            4 or 5 /* SB_THUMBPOSITION / SB_THUMBTRACK */ => si.nTrackPos,
            6 /* SB_TOP */ => 0,
            7 /* SB_BOTTOM */ => _scrollMax,
            _ => _scroll,
        });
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
        if (_scroll != 0) PlacePanel(_panels[i]); // スクロールしている分、新しく作ったパネルも合わせる
        for (int j = 0; j < _panels.Length; j++)
            if (_panels[j] != 0) ShowWindow(_panels[j], j == i ? SW_SHOW : 0 /* SW_HIDE */);
    }

    static nint CreateHome()
    {
        _home = Panel(_hwnd, "ScrcpyLauncherHome", ContentX, ContentY, ContentWidth, ContentHeight);
        // 接続状態のカード（左に緑・赤の点）
        Theme.Card(_home, 16, 16, 608, 56);
        Theme.Dot(_home, 34, 38, 12, () => TrayStatus.Connected ? Theme.Green : TrayStatus.Current is TrayStatus.State.Checking or TrayStatus.State.Reconnecting ? Theme.BorderStrong : Theme.Danger);
        // 右に「スマホ…」（使うスマホを選ぶ・切る・つなぐ・新しいスマホをつなぐ・一覧から外す）
        _conn = Theme.Title(Child(_home, "STATIC", "", 0x4000 /* SS_ENDELLIPSIS */, 58, 31, 380, 26, 0));
        _phone = Child(_home, "BUTTON", L.T("スマホ…", "Phones…", "手机…"), WS_TABSTOP, 448, 26, 164, 36, ID_PHONE);
        _appsLabel = Theme.Title(Child(_home, "STATIC", L.T("PC で開くアプリ", "Apps to open on the PC", "在电脑上打开的应用"), 0x4000 /* SS_ENDELLIPSIS */, 16, 92, 608, 26, 0));
        // Store 版の体験中・体験期間が終わったときだけ、右に「購入…」（UpdateBuy）
        _buy = Child(_home, "BUTTON", "", WS_TABSTOP, 404, 87, 220, 34, ID_BUY);
        _mirror = Child(_home, "BUTTON", L.T("スマホの画面をそのまま表示", "Mirror the phone screen", "镜像手机屏幕"), WS_TABSTOP | BS_DEFPUSHBUTTON, 16, 290, 300, 36, ID_MIRROR);
        _pick = Child(_home, "BUTTON", L.T("アプリを選ぶ…", "Choose apps…", "选择应用…"), WS_TABSTOP, 324, 290, 160, 36, ID_PICK);
        Theme.Title(Child(_home, "STATIC", L.T("スマホとヘルパーの状態", "Phone and helper app status", "手机与助手应用状态"), 0, 16, 346, 280, 26, 0));
        // スクリーンショット・録画の保存先を開く
        Child(_home, "BUTTON", L.T("スクショの保存先", "Screenshots folder", "截图文件夹"), WS_TABSTOP, 304, 340, 150, 32, ID_SHOTS);
        Child(_home, "BUTTON", L.T("録画の保存先", "Recordings folder", "录像文件夹"), WS_TABSTOP, 460, 340, 148, 32, ID_VIDEOS);
        StatusWindow.Create(_home, 0, 380, ContentHeight - 380);
        UpdateConnection();
        FillApps();
        UpdateBuy();
        License.RefreshInBackground(PostPhoneChanged); // Store に聞いて分かったら、表示を合わせる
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

    /// 「購入…」を、体験中・体験期間が終わったときだけ出す（そのぶん「PC で開くアプリ」の見出しを短くする）
    static void UpdateBuy()
    {
        if (_buy == 0) return;
        var lic = License.Cached();
        bool show = lic.Kind != License.Kind.Full;
        if (show) SetWindowTextW(_buy, License.BuyLabel(lic));
        ShowWindow(_buy, show ? 5 /* SW_SHOW */ : 0 /* SW_HIDE */);
        SetWindowPos(_appsLabel, 0, 0, 0, Scale(show ? 380 : 608), Scale(26), 0x0002 /* SWP_NOMOVE */ | 0x0004 /* SWP_NOZORDER */ | 0x0010 /* SWP_NOACTIVATE */);
    }

    static void UpdateConnection()
    {
        if (_conn == 0) return;
        var cfg = Config.Load();
        // 使うスマホを選んでいれば、その名前も出す
        var name = cfg.CurrentPhone != "" && cfg.Phones.TryGetValue(cfg.CurrentPhone, out var p) ? p.Name : null;
        SetWindowTextW(_conn, name != null ? $"{TrayStatus.Text} · {name}" : TrayStatus.Text);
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

    /// ほかのスレッドから: 使うスマホ・切ったスマホが変わった（画面のスレッドで PhoneChanged を呼ぶ）
    public static void PostPhoneChanged() { var h = _hwnd; if (h != 0) PostMessageW(h, WM_PHONECHANGED, 0, 0); }

    /// 使うスマホを変えたとき（アプリの一覧と、スマホの状態が変わる）
    public static void PhoneChanged()
    {
        if (_hwnd == 0) return;
        FillApps();
        UpdateBuy();
        StatusChanged();
    }

    static void OpenCaptureFolder(Environment.SpecialFolder root)
    {
        try { Capture.OpenFolder(root); }
        catch (Exception e) { Tools.Error(_hwnd, e.Message); }
    }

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
        catch (Exception e) { Tools.Error(_hwnd, e.Message); }
    }

    [UnmanagedCallersOnly]
    static nint HomeProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &HomeProcCore);

    static nint HomeProcCore(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_COMMAND:
                int id = (int)(w & 0xFFFF);
                if (id == ID_MIRROR) Launch(null);
                else if (id == ID_PICK) Select(Tab.Apps);
                else if (id == ID_PHONE) Tray.ChoosePhone(_hwnd);
                else if (id == ID_BUY) License.OpenStore();
                else if (id == ID_SHOTS) OpenCaptureFolder(Environment.SpecialFolder.MyPictures);
                else if (id == ID_VIDEOS) OpenCaptureFolder(Environment.SpecialFolder.MyVideos);
                else if (id >= ID_APP && id - ID_APP < _apps.Count) Launch(_apps[id - ID_APP].Package);
                return 0;
            case WM_DESTROY:
                _home = _conn = _appsLabel = _mirror = _pick = _phone = _buy = 0;
                _appButtons.Clear();
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &WndProcCore);

    static nint WndProcCore(nint h, uint msg, nint w, nint l)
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
                // Enter（既定のボタン）は、表示中のタブに渡す（設定・アプリを選ぶの「保存」）。
                // Esc では閉じない（設定やアプリの選択を保存しないまま、確かめずに消えてしまうため）。閉じるのは右上の ×
                else if (id == IDOK && _panels[(int)_tab] != 0) SendMessageW(_panels[(int)_tab], WM_COMMAND, w, l);
                return 0;
            // 右上の × で閉じるとき、保存していない変更があれば確かめる（Esc では閉じない）
            case WM_CLOSE:
                if (Picker.HasUnsaved || SettingsWindow.HasUnsaved)
                {
                    if (!Tools.Ask(h, L.T("保存していない変更があります。保存せずに閉じますか？", "You have unsaved changes. Close without saving?", "有未保存的更改。不保存就关闭吗？"))) return 0;
                }
                DestroyWindow(h);
                return 0;
            case WM_PHONECHANGED:
                PhoneChanged();
                return 0;
            case WM_STATUS:
                StatusChanged();
                return 0;
            case 0x0115 /* WM_VSCROLL */:
                if (_scrollMax > 0) OnScroll((int)(w & 0xFFFF));
                return 0;
            case 0x020A /* WM_MOUSEWHEEL */:
                // 中身のパネルの上で回したホイールもここに来る（一覧や入力欄の上では、そちらが先に使う）
                // タッチパッドの小さい回転（120 未満）も、余りを持ち越して足していく
                if (_scrollMax > 0)
                {
                    _wheel += (short)((w >> 16) & 0xFFFF) * Scale(40);
                    int px = _wheel / 120; _wheel -= px * 120;
                    ScrollTo(_scroll - px);
                }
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
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct SCROLLINFO { public uint cbSize, fMask; public int nMin, nMax; public uint nPage; public int nPos, nTrackPos; }
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint h, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint h, ref POINT p);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint m, ref MONITORINFO mi);
    [LibraryImport("user32.dll")] private static partial int SetScrollInfo(nint h, int bar, ref SCROLLINFO si, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetScrollInfo(nint h, int bar, ref SCROLLINFO si);
    [LibraryImport("user32.dll")] private static partial int GetWindowLongW(nint h, int index);
    [LibraryImport("user32.dll")] private static partial int SetWindowLongW(nint h, int index, int value);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint h, out RECT r);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint h, out RECT r);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustWindowRectEx(ref RECT r, uint style, [MarshalAs(UnmanagedType.Bool)] bool menu, uint ex);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
}
