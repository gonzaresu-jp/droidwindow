using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// スマホのアプリ一覧を自動で取得し、PC で開きたいものを選ぶ画面。
/// 左 = スマホのアプリ一覧（検索可）、右 = PC で開くアプリ。ダブルクリックかボタンで移す。
/// メイン画面（MainWindow）の「アプリを選ぶ」タブの中身
internal static unsafe partial class Picker
{
    const int ID_FILTER = 10, ID_ALL = 11, ID_STATUS = 12, ID_PINNED = 13, ID_ADD = 14, ID_REMOVE = 15, ID_RELOAD = 16,
        ID_UP = 17, ID_DOWN = 18, ID_SHAPE = 19, ID_SEL = 20, ID_OK = 1, ID_CANCEL = 2;
    const uint WM_LOADED = WM_APP + 2, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, LBN_SELCHANGE = 1, LBN_DBLCLK = 2, LB_GETCURSEL = 0x188,
        CBN_SELCHANGE = 1, CB_ADDSTRING = 0x143, CB_GETCURSEL = 0x147, CB_SETCURSEL = 0x14E, VK_SPACE = 0x20, VK_DELETE = 0x2E,
        VK_UP = 0x26, VK_DOWN = 0x28, VK_CONTROL = 0x11, VK_MENU = 0x12;

    static nint _hwnd, _filter, _allList, _pinnedList, _status, _ok, _reload, _up, _down, _shape, _sel, _selList;
    static bool _registered, _loading, _dirty;
    static List<PinnedApp> _all = new();     // スマホのアプリ
    static List<PinnedApp> _shown = new();   // 左に表示中（検索・選択済みを除く）
    static List<PinnedApp> _pinned = new();  // 右（PC で開くアプリ、並び順どおり）
    static string _phone = "";               // _pinned がどのスマホの一覧か（開いている間に使うスマホを変えたら、保存しない）
    static string? _loadError;
    /// この画面で画面の形を変えたアプリ（パッケージ → 新しく選んだ大きさ）。
    /// 保存するときに、いじっていないアプリの形・ウィンドウの記憶は今の設定ファイルの値を残すため
    static readonly Dictionary<string, string> _shapeEdits = new();

    /// 未保存の変更があるか（メイン画面を閉じるときの確認に使う）
    public static bool HasUnsaved => _hwnd != 0 && _dirty;
    /// 窓を作るたびに増やす。閉じて開き直したあとに届いた、古い窓で始めた一覧の取得の結果を使わないため
    static volatile int _gen;
    static (int Gen, List<PinnedApp> Apps, string? Error)? _loaded;
    static readonly object _loadGate = new();
    internal static readonly object SyncLock = new(); // 続けて保存したときに、ショートカットの作り直しが重ならないように

    /// メイン画面の「アプリを選ぶ」タブの中身を parent の中に作る（作ったパネルを返す。表示はメイン画面がする）
    public static nint Create(nint parent, int x, int y)
    {
        if (!_registered) { RegisterClass("ScrcpyLauncherPicker", &WndProc); _registered = true; }
        lock (_loadGate) { _gen++; _loaded = null; }
        _loading = false;
        _dirty = false;
        _selList = 0;
        _shapeEdits.Clear();
        _all = new();
        _hwnd = Panel(parent, "ScrcpyLauncherPicker", x, y, MainWindow.ContentWidth, MainWindow.ContentHeight);
        Theme.Title(Child(_hwnd, "STATIC", L.T("スマホのアプリ", "Apps on the phone", "手机上的应用"), 0, 16, 16, 176, 26, 0));
        // スマホに新しく入れたアプリを出すため（一覧はタブを開いたときに一度だけ取る）
        _reload = Child(_hwnd, "BUTTON", L.T("読み直す", "Reload", "重新读取"), WS_TABSTOP, 196, 12, 84, 32, ID_RELOAD);
        Theme.Title(Child(_hwnd, "STATIC", L.T("PC で開くアプリ", "Apps to open on the PC", "在电脑上打开的应用"), 0, 388, 16, 236, 26, 0));
        _filter = Child(_hwnd, "EDIT", "", WS_TABSTOP | ES_AUTOHSCROLL, 16, 52, 264, 36, ID_FILTER, WS_EX_CLIENTEDGE);
        SendMessageStr(_filter, 0x1501 /* EM_SETCUEBANNER */, 1, L.T("検索", "Search", "搜索"));
        _allList = Child(_hwnd, "LISTBOX", null, WS_TABSTOP | WS_VSCROLL | LBS_NOTIFY | LBS_NOINTEGRALHEIGHT | LBS_HASSTRINGS,
            16, 96, 264, 408, ID_ALL, WS_EX_CLIENTEDGE);
        Child(_hwnd, "BUTTON", L.T("追加 →", "Add →", "添加 →"), WS_TABSTOP, 290, 236, 88, 36, ID_ADD);
        Child(_hwnd, "BUTTON", L.T("← 外す", "← Remove", "← 移除"), WS_TABSTOP, 290, 280, 88, 36, ID_REMOVE);
        _pinnedList = Child(_hwnd, "LISTBOX", null, WS_TABSTOP | WS_VSCROLL | LBS_NOTIFY | LBS_NOINTEGRALHEIGHT | LBS_HASSTRINGS,
            388, 52, 186, 360, ID_PINNED, WS_EX_CLIENTEDGE);
        // 右の一覧の並び替え（ホームとトレイのメニューの順番になる）
        _up = Child(_hwnd, "BUTTON", "↑", WS_TABSTOP, 582, 52, 42, 34, ID_UP);
        _down = Child(_hwnd, "BUTTON", "↓", WS_TABSTOP, 582, 92, 42, 34, ID_DOWN);
        // 右で選択中のアプリの画面の形（縦長・横長・正方形）
        Child(_hwnd, "STATIC", L.T("画面の形（右で選択中）", "Window shape (selected on right)", "屏幕形状（右侧所选）"), 0, 388, 420, 236, 22, 0);
        _shape = Child(_hwnd, "COMBOBOX", null, WS_TABSTOP | 0x3 /* CBS_DROPDOWNLIST */ | WS_VSCROLL, 388, 444, 236, 200, ID_SHAPE);
        foreach (var s in Tray.Sizes) SendMessageStr(_shape, CB_ADDSTRING, 0, s.Label);
        EnableWindow(_shape, false);
        _sel = Theme.Dim(Child(_hwnd, "STATIC", "", 0x4000 /* SS_ENDELLIPSIS */, 16, 512, 608, 22, ID_SEL));
        _status = Theme.Dim(Child(_hwnd, "STATIC", "", 0, 16, 536, 608, 52, ID_STATUS));
        _ok = Child(_hwnd, "BUTTON", L.T("保存", "Save", "保存"), WS_TABSTOP | BS_DEFPUSHBUTTON, 424, 600, 96, 36, ID_OK);
        Child(_hwnd, "BUTTON", L.T("元に戻す", "Revert", "还原"), WS_TABSTOP, 528, 600, 96, 36, ID_CANCEL);
        EnableWindow(_ok, false);
        SetWindowSubclass(_allList, &ListProc, 1, 0);
        SetWindowSubclass(_pinnedList, &ListProc, 1, 0);

        var cfg0 = Config.Load();
        _phone = cfg0.CurrentPhone;
        _pinned = cfg0.PinnedApps.ToList();
        FillPinned();
        Load();
        return _hwnd;
    }

    /// タブを開いたとき。前に一覧を取れなかった（スマホが見つからなかった）なら、取り直す
    public static void OnShow()
    {
        if (_hwnd != 0 && !_loading && _loadError != null) Load();
    }

    static void Load()
    {
        _loading = true;
        _loadError = null;
        EnableWindow(_reload, false); // 取得中は「読み直す」を押せないようにする
        SetWindowTextW(_status, L.T("スマホからアプリ一覧を取得しています…", "Getting the app list from the phone…", "正在从手机获取应用列表…"));
        var hwnd = _hwnd;
        int gen = _gen;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            List<PinnedApp> all; string? error;
            try { all = LoadApps(Config.Load(), out error); }
            catch (Exception e) { all = new(); error = e.Message; }
            // 一覧は画面のスレッドで受け取る（裏で _all を差し替えると、表示中の一覧と食い違う）。窓が変わっていたら渡さない
            lock (_loadGate) { if (gen != _gen) return; _loaded = (gen, all, error); }
            PostMessageW(hwnd, WM_LOADED, gen, 0);
        });
    }

    static List<PinnedApp> LoadApps(Config cfg, out string? error)
    {
        error = null;
        var serial = Connector.Resolve(cfg, useFallback: cfg.AutoConnectWifi, discover: cfg.AutoConnectWifi); // 画面を見ただけではつなぎに行かない（自動でつなぐ設定がオフのとき）
        if (serial == null) { error = L.T("スマホが見つかりません。USB で繋ぐか、ワイヤレスデバッグをオンにしてから、このタブを開き直してください。", "Phone not found. Connect it by USB or turn on Wireless debugging, then open this tab again.", "找不到手机。请用 USB 连接或开启无线调试后重新打开此标签页。"); return new(); }
        var (_, o) = Tools.Run(Tools.Scrcpy(cfg), ["-s", serial, "--list-apps"], 60000);
        var apps = ParseAppList(o)
            .Where(a => Helper.ValidPackage(a.Package)) // パッケージ名として正しいものだけ（adb shell・ファイル名に入るため）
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
        UpdateSel(_allList);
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
        var a = _shown[i];
        _pinned.Add(new PinnedApp { Name = a.Name, Package = a.Package, Size = a.Size, Window = a.Window });
        FillPinned();
        if (_all.Count > 0) Refill();
        SendMessageW(_allList, 0x186 /* LB_SETCURSEL */, Math.Min(i, Math.Max(0, _shown.Count - 1)), 0);
        _dirty = true;
        UpdateSel(_allList);
        UpdateStatus();
    }

    static void Remove()
    {
        int i = (int)SendMessageW(_pinnedList, LB_GETCURSEL, 0, 0);
        if (i < 0 || i >= _pinned.Count) return;
        _shapeEdits.Remove(_pinned[i].Package);
        _pinned.RemoveAt(i);
        FillPinned();
        if (_all.Count > 0) Refill();
        SendMessageW(_pinnedList, 0x186, Math.Min(i, _pinned.Count - 1), 0);
        _dirty = true;
        UpdateSel(_pinnedList);
        UpdateStatus();
    }

    /// 右の一覧で選択中のアプリを、1 つ上（-1）・下（+1）へ動かす。ホームとトレイのメニューの並び順になる
    static void Move(int delta)
    {
        int i = (int)SendMessageW(_pinnedList, LB_GETCURSEL, 0, 0), j = i + delta;
        if (i < 0 || i >= _pinned.Count || j < 0 || j >= _pinned.Count) return;
        (_pinned[i], _pinned[j]) = (_pinned[j], _pinned[i]);
        FillPinned();
        SendMessageW(_pinnedList, 0x186 /* LB_SETCURSEL */, j, 0);
        _dirty = true;
        UpdateSel(_pinnedList);
        UpdateStatus();
    }

    /// 右で選択中のアプリの画面の形を変える（次に開くときから。覚えているウィンドウの大きさは捨てる）
    static void SetShape(int idx)
    {
        int i = (int)SendMessageW(_pinnedList, LB_GETCURSEL, 0, 0);
        if (i < 0 || i >= _pinned.Count || idx < 0 || idx >= Tray.Sizes.Length) return;
        var p = _pinned[i];
        var size = Tray.Sizes[idx].Size;
        if (p.Size == size) return;
        p.Size = size;
        p.Window = "";
        _shapeEdits[p.Package] = size;
        _dirty = true;
        UpdateStatus();
    }

    /// 選択中のアプリの名前とパッケージ名を補足表示し、右なら画面の形の欄を有効にする
    static void UpdateSel(nint list = 0)
    {
        if (list != 0) _selList = list;
        PinnedApp? app = null;
        bool pinned = false;
        if (_selList == _allList)
        {
            int i = (int)SendMessageW(_allList, LB_GETCURSEL, 0, 0);
            if (i >= 0 && i < _shown.Count) app = _shown[i];
        }
        else if (_selList == _pinnedList)
        {
            int i = (int)SendMessageW(_pinnedList, LB_GETCURSEL, 0, 0);
            if (i >= 0 && i < _pinned.Count) { app = _pinned[i]; pinned = true; }
        }
        SetWindowTextW(_sel, app == null ? "" : $"{app.Name}  ·  {app.Package}");
        EnableWindow(_shape, pinned);
        if (pinned && app != null)
        {
            int si = Array.FindIndex(Tray.Sizes, s => s.Size == app.Size);
            SendMessageW(_shape, CB_SETCURSEL, Math.Max(0, si), 0);
        }
    }

    static void UpdateStatus() =>
        SetWindowTextW(_status, L.T($"左をダブルクリック / Enter / Space で追加、右をダブルクリック / Delete で削除、右で Alt+↑/↓ でも並べ替え。PC で開くアプリ {_pinned.Count} 個（スマホのアプリ {_all.Count} 個）", $"Double-click / Enter / Space on the left to add; double-click / Delete on the right to remove; Alt+↑/↓ reorders on the right. {_pinned.Count} {(_pinned.Count == 1 ? "app" : "apps")} to open on the PC ({_all.Count} {(_all.Count == 1 ? "app" : "apps")} on the phone)", $"双击左侧或按 Enter / Space 添加；双击右侧或按 Delete 移除；在右侧按 Alt+↑/↓ 可调整顺序。在电脑上打开的应用：{_pinned.Count} 个（手机上的应用：{_all.Count} 个）"));

    /// 保存する内容を決める。画面の形を変えたアプリは新しい形にしてウィンドウの記憶を捨て、
    /// それ以外は、この画面を開いている間にトレイが書き換えていることがあるので今の設定ファイルの形・ウィンドウを引き継ぐ
    internal static List<PinnedApp> MergeForSave(IEnumerable<PinnedApp> before, IEnumerable<PinnedApp> pinned, IReadOnlyDictionary<string, string> shapeEdits)
    {
        var old = before.GroupBy(b => b.Package).ToDictionary(g => g.Key, g => g.First());
        var list = new List<PinnedApp>();
        foreach (var p in pinned)
        {
            var copy = new PinnedApp { Name = p.Name, Package = p.Package, Size = p.Size, Window = p.Window };
            if (shapeEdits.TryGetValue(copy.Package, out var size)) { copy.Size = size; copy.Window = ""; }
            else if (old.TryGetValue(copy.Package, out var cur)) { copy.Size = cur.Size; copy.Window = cur.Window; }
            list.Add(copy);
        }
        return list;
    }

    static void Save()
    {
        List<PinnedApp> before = new(), after = new();
        bool phoneChanged = false;
        try
        {
            Config.Update(cfg =>
            {
                // 開いている間に使うスマホを変えた。前のスマホの一覧を新しいスマホに書かない
                if (cfg.CurrentPhone != _phone) { phoneChanged = true; return false; }
                before = cfg.PinnedApps.ToList();
                cfg.PinnedApps = after = MergeForSave(before, _pinned, _shapeEdits);
                return true;
            });
        }
        catch (Exception e)
        {
            SetWindowTextW(_status, L.T("保存できませんでした: ", "Couldn’t save: ", "无法保存：") + e.Message);
            return;
        }
        if (phoneChanged)
        {
            SetWindowTextW(_status, L.T("使うスマホが変わったので保存しませんでした。「元に戻す」で今のスマホの一覧を読み直してください。", "The phone in use changed, so nothing was saved. Press “Revert” to load this phone’s list.", "使用的手机已更改，因此未保存。请点击“还原”重新读取当前手机的列表。"));
            return;
        }
        // ショートカット作成（アイコン取得を含む）は数秒かかるので別スレッドで。
        // 単独で開いたとき（DroidWindow setup）にすぐ画面を閉じてもプロセスが終わる前に済むよう、前景のスレッドにする
        // （PowerShell は 1 回だけ起動し、時間を区切って待つ。Shortcut.Sync）。
        // アイコンの保存が終わったらホームを描き直して、取得したアイコンをタイルに出す
        new Thread(() =>
        {
            try { lock (SyncLock) Shortcut.Sync(before, after, onDone: MainWindow.PostPhoneChanged); }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine("shortcut sync: " + e); }
        }) { IsBackground = false }.Start();
        _pinned = after.ToList();
        _shapeEdits.Clear();
        _dirty = false;
        UpdateStatus();
        SetWindowTextW(_status, GetText(_status) + L.T("  — 保存しました", "  — Saved", "  — 已保存"));
        UpdateSel();
        MainWindow.PinnedChanged();
    }

    /// 保存していない変更を捨てて、今の設定に戻す
    static void Revert()
    {
        var cfg1 = Config.Load();
        _phone = cfg1.CurrentPhone;
        _pinned = cfg1.PinnedApps.ToList();
        _shapeEdits.Clear();
        _dirty = false;
        FillPinned();
        if (_all.Count > 0) Refill();
        else UpdateStatus();
        _selList = 0;
        UpdateSel();
    }

    internal enum ListAction { None, Add, Remove, MoveUp, MoveDown }

    /// 一覧のキー入力から実行する操作を決める。Alt+↑/↓ は Win32 では WM_SYSKEYDOWN で届く
    internal static ListAction ResolveListKey(bool isAllList, bool isPinnedList, uint msg, int key, bool alt, bool ctrl)
    {
        if (msg == WM_KEYDOWN && !alt && !ctrl)
        {
            if (isAllList && key == VK_SPACE) return ListAction.Add;
            if (isPinnedList && key == VK_DELETE) return ListAction.Remove;
        }
        if ((msg == WM_SYSKEYDOWN || msg == WM_KEYDOWN) && isPinnedList && alt && !ctrl)
        {
            if (key == VK_UP) return ListAction.MoveUp;
            if (key == VK_DOWN) return ListAction.MoveDown;
        }
        return ListAction.None;
    }

    /// 左一覧 = Enter/Space で追加、右一覧 = Delete で削除、Alt+↑/↓ で並べ替え。
    /// Enter はダイアログの処理（IsDialogMessage）が先に IDOK に変えるので、WndProcCore の IDOK 側で扱う
    [UnmanagedCallersOnly]
    static nint ListProc(nint h, uint msg, nint w, nint l, nuint id, nuint data)
    {
        switch (msg)
        {
            case WM_KEYDOWN:
            case WM_SYSKEYDOWN:
                var action = ResolveListKey(h == _allList, h == _pinnedList, msg, (int)w,
                    (GetKeyState((int)VK_MENU) & 0x8000) != 0, (GetKeyState((int)VK_CONTROL) & 0x8000) != 0);
                if (action == ListAction.Add) { Add(); return 0; }
                if (action == ListAction.Remove) { Remove(); return 0; }
                if (action == ListAction.MoveUp) { Move(-1); return 0; }
                if (action == ListAction.MoveDown) { Move(1); return 0; }
                break;
            case 0x0082 /* WM_NCDESTROY */:
                RemoveWindowSubclass(h, &ListProc, 1);
                break;
        }
        return DefSubclassProc(h, msg, w, l);
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &WndProcCore);

    static nint WndProcCore(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_LOADED:
                (int Gen, List<PinnedApp> Apps, string? Error)? loaded;
                lock (_loadGate) { loaded = _loaded; _loaded = null; }
                if (loaded is not { } r || r.Gen != w || w != _gen) return 0;
                _all = r.Apps;
                _loadError = r.Error;
                _loading = false;
                EnableWindow(_reload, true); // 取得が終わったら「読み直す」をまた押せるようにする
                EnableWindow(_ok, true);
                if (_loadError != null) SetWindowTextW(_status, _loadError);
                else Refill();
                return 0;
            case WM_COMMAND:
                int id = (int)(w & 0xFFFF), code = (int)((w >> 16) & 0xFFFF);
                if (id == ID_FILTER && code == EN_CHANGE && _all.Count > 0) Refill();
                else if ((id == ID_ALL || id == ID_PINNED) && code == LBN_SELCHANGE)
                    UpdateSel(id == ID_ALL ? _allList : _pinnedList);
                else if ((id == ID_ALL && code == LBN_DBLCLK) || (id == ID_ADD && code == 0)) Add();
                else if ((id == ID_PINNED && code == LBN_DBLCLK) || (id == ID_REMOVE && code == 0)) Remove();
                else if (id == ID_UP && code == 0) Move(-1);
                else if (id == ID_DOWN && code == 0) Move(1);
                else if (id == ID_SHAPE && code == CBN_SELCHANGE) SetShape((int)SendMessageW(_shape, CB_GETCURSEL, 0, 0));
                // Enter（IDOK）は、フォーカスがある部品で意味を変える。保存は「保存」ボタンのときだけ
                // （一覧やほかのボタンの上で Enter を押しても保存しない）
                else if (id == ID_OK)
                {
                    var f = GetFocus();
                    if (f == _allList) Add();
                    else if (f == _filter)
                    {
                        SetFocus(_allList);
                        if (SendMessageW(_allList, 0x18B /* LB_GETCOUNT */, 0, 0) > 0) SendMessageW(_allList, 0x186 /* LB_SETCURSEL */, 0, 0);
                        UpdateSel(_allList);
                    }
                    // スマホにつながっていなくても、外すことと保存はできる（追加はスマホのアプリの一覧が要る）
                    else if (f == _ok && IsWindowEnabled(_ok)) Save();
                }
                else if (id == ID_CANCEL) Revert();
                else if (id == ID_RELOAD && code == 0 && !_loading) Load();
                return 0;
            case WM_DESTROY:
                _hwnd = 0;
                _all = new();
                _pinned = new();
                _shapeEdits.Clear();
                _dirty = false;
                _selList = 0;
                _loading = false; // 取得の途中で閉じても、次に開いたときに取り直せるように
                lock (_loadGate) { _gen++; _loaded = null; }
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
