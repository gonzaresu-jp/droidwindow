using System.Diagnostics;
using System.Text;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 設定画面（メイン画面の「設定」タブの中身）。config.json を手で書き換えなくても、ふだん変える設定はここで変えられるようにする。
/// 作ったときに読み、「保存」で書く。「元に戻す」で保存してある値に戻す（ほかの項目＝選んだアプリなどはそのまま残す）
internal static unsafe class SettingsWindow
{
    const int ID_STARTUP = 10, ID_KEEPOFF = 11, ID_NAVBAR = 12, ID_REMEMBER = 20, ID_KEYBOARD = 13, ID_TIMEOUT = 14,
        ID_DIR = 15, ID_HOSTS = 16, ID_ARGS = 17, ID_APPARGS = 18, ID_OPENFILE = 19, ID_LICENSES = 24, ID_RECONNECT = 21, ID_NOTIFY = 22, ID_LANG = 23, ID_AUTOWIFI = 25,
        ID_RING = 26, ID_NOTIFY_FILTER = 27, ID_BROWSE = 28, ID_SAVE = 1, ID_CANCEL = 2;
    const uint BS_AUTOCHECKBOX = 0x3, BS_PUSHBUTTON = 0x0, BM_GETCHECK = 0xF0, BM_SETCHECK = 0xF1, CBS_DROPDOWNLIST = 0x3,
        CB_ADDSTRING = 0x143, CB_GETCURSEL = 0x147, CB_SETCURSEL = 0x14E, CBN_SELCHANGE = 1,
        ES_NUMBER = 0x2000, ES_MULTILINE = 0x4, ES_AUTOVSCROLL = 0x40, ES_WANTRETURN = 0x1000;

    static nint _hwnd, _startup, _keepOff, _navbar, _remember, _reconnect, _autoWifi, _notify, _ring, _notifyFilter, _notifyLabel,
        _keyboard, _lang, _timeout, _dir, _browse, _hosts, _args, _appArgs, _saved;
    static bool _registered, _dirty;

    /// 保存したら呼ぶ（scrcpy の場所を聞くために設定画面だけを出したとき、保存したら閉じるため）
    public static Action? Saved;

    /// 未保存の変更があるか（メイン画面を閉じるときの確認に使う）
    public static bool HasUnsaved => _hwnd != 0 && _dirty;

    /// メイン画面の「設定」タブの中身を parent の中に作る（作ったパネルを返す。表示はメイン画面がする）
    public static nint Create(nint parent, int x, int top)
    {
        if (!_registered) { RegisterClass("ScrcpyLauncherSettings", &WndProc); _registered = true; }
        _hwnd = Panel(parent, "ScrcpyLauncherSettings", x, top, MainWindow.ContentWidth, MainWindow.ContentHeight);

        int y = 14;
        // Store 版は Windows の設定で切り替える（Shortcut.StartupEnabled のコメント）。押すと設定を開くボタンにする
        _startup = Shortcut.Packaged
            ? Child(_hwnd, "BUTTON", L.T("Windows の起動時に常駐するかを設定する…", "Choose whether to start with Windows…", "设置是否随 Windows 启动…"), WS_TABSTOP | BS_PUSHBUTTON, 16, y, 360, 26, ID_STARTUP)
            : Child(_hwnd, "BUTTON", L.T("Windows の起動時に、タスクトレイに常駐する", "Start in the system tray when Windows starts", "Windows 启动时常驻系统托盘"), WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 608, 26, ID_STARTUP);
        y += 26;
        _keepOff = Child(_hwnd, "BUTTON", L.T("PC でアプリを開いている間は、スマホの画面を消す（電源ボタンで点けられます）", "Turn the phone screen off while apps are open on the PC (press the power button to turn it on)", "在电脑上打开应用期间关闭手机屏幕（按电源键可点亮）"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 608, 26, ID_KEEPOFF);
        y += 26;
        _navbar = Child(_hwnd, "BUTTON", L.T("アプリのウィンドウの下に、Android の操作ボタン（戻る・ホーム）を出す", "Show Android buttons (Back, Home) below app windows", "在应用窗口下方显示 Android 操作按钮（返回、主屏幕）"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 608, 26, ID_NAVBAR);
        y += 26;
        _remember = Child(_hwnd, "BUTTON", L.T("アプリのウィンドウの位置と大きさを覚えて、次も同じ場所に開く", "Remember app window position and size, and reopen them there", "记住应用窗口的位置和大小，下次在同一位置打开"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 608, 26, ID_REMEMBER);
        y += 26;
        _reconnect = Child(_hwnd, "BUTTON", L.T("スマホとの接続が切れたら、つなぎ直して開き直す", "If the connection to the phone drops, reconnect and reopen", "与手机的连接断开时，自动重新连接并重新打开"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 608, 26, ID_RECONNECT);
        y += 26;
        _autoWifi = Child(_hwnd, "BUTTON", L.T("同じ Wi-Fi のスマホに自動でつなぐ（オフでも、アプリを開くときはつなぐ）", "Auto-connect to the phone on the same Wi-Fi (opening an app still connects)", "自动连接同一 Wi-Fi 的手机（关闭后，打开应用时仍会连接）"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 608, 26, ID_AUTOWIFI);
        y += 26;
        _notify = Child(_hwnd, "BUTTON", L.T("スマホの通知を PC にも出す（内容が表示されます。ヘルパー 0.8.0 以降）", "Show phone notifications on the PC (content is shown; helper app 0.8.0+)", "在电脑上显示手机通知（会显示通知内容；需助手应用 0.8.0 及以上）"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 608, 26, ID_NOTIFY);
        y += 26;
        // 通知の転送の直下。通知の転送がオフのときは変えられない（Load / SyncNotifyEnabled）
        _ring = Child(_hwnd, "BUTTON", L.T("電話の着信時は PC でも着信音を鳴らす", "Ring on the PC when the phone receives a call", "手机来电时电脑也响铃"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 36, y, 588, 26, ID_RING);
        y += 26;
        _notifyLabel = Child(_hwnd, "STATIC", L.T("通知を転送するアプリ", "Notifications to forward", "转发通知的应用"), 0, 36, y + 4, 180, 22, 0);
        _notifyFilter = Child(_hwnd, "COMBOBOX", null, WS_TABSTOP | CBS_DROPDOWNLIST | WS_VSCROLL, 224, y, 400, 200, ID_NOTIFY_FILTER);
        SendMessageStr(_notifyFilter, CB_ADDSTRING, 0, L.T("すべてのアプリ", "All apps", "所有应用"));
        SendMessageStr(_notifyFilter, CB_ADDSTRING, 0, L.T("PC で開くアプリのみ", "Only apps opened on the PC", "仅电脑上打开的应用"));
        y += 34;

        // 違う言語になってしまっても見つけられるよう、見出しは 3 つの言語を並べる。選択肢の言語名もその言語で書く
        Child(_hwnd, "STATIC", "言語 / Language / 语言", 0, 16, y + 5, 200, 22, 0);
        _lang = Child(_hwnd, "COMBOBOX", null, WS_TABSTOP | CBS_DROPDOWNLIST | WS_VSCROLL, 224, y, 400, 200, ID_LANG);
        SendMessageStr(_lang, CB_ADDSTRING, 0, L.T("自動（Windows に合わせる）", "Automatic (follow Windows)", "自动（跟随 Windows）"));
        foreach (var name in LangNames) SendMessageStr(_lang, CB_ADDSTRING, 0, name);

        y += 34;
        // 仕組み（scrcpy --keyboard=uhid でスマホの入力アプリが変換する）はどの言語でも同じなので、日本語に限った書き方はしない
        Child(_hwnd, "STATIC", L.T("文字の入力", "Text input", "文字输入"), 0, 16, y, 608, 22, 0);
        y += 22;
        _keyboard = Child(_hwnd, "COMBOBOX", null, WS_TABSTOP | CBS_DROPDOWNLIST | WS_VSCROLL, 16, y, 608, 200, ID_KEYBOARD);
        SendMessageStr(_keyboard, CB_ADDSTRING, 0, L.T("スマホの入力アプリで変換する（おすすめ）", "Use the phone's keyboard app for conversion (recommended)", "使用手机的输入法进行转换（推荐）"));
        SendMessageStr(_keyboard, CB_ADDSTRING, 0, L.T("PC の入力で確定した文字を送る（英数字のみ確実）", "Send text confirmed by the PC's input method (only letters/digits are reliable)", "发送电脑输入法确定的文字（仅字母和数字可靠）"));
        y += 32;
        Theme.Dim(Child(_hwnd, "STATIC", L.T("入力の切り替え: 半角/全角キー（日本語）。Ctrl+Space でスマホのキーボードの言語を切り替え",
            "Switch input: Ctrl+Space = phone keyboard language (半角/全角 on Japanese keyboards)",
            "切换输入：Ctrl+Space 切换手机键盘的语言；拼音输入时按 Shift 切换中/英"), 0, 16, y, 608, 22, 0));

        y += 24;
        Child(_hwnd, "STATIC", L.T("使っている間の画面のタイムアウト（分。ヘルパーが無いときだけ使います）", "Screen timeout while in use (minutes; only used without the helper app)", "使用期间的屏幕超时（分钟；仅在没有助手应用时使用）"), 0, 16, y + 4, 512, 22, 0);
        _timeout = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_NUMBER, 536, y, 88, 30, ID_TIMEOUT);

        y += 36;
        Child(_hwnd, "STATIC", L.T("scrcpy のフォルダー（scrcpy.exe と adb.exe があるところ。空欄なら同梱のものを使う）", "scrcpy folder (containing scrcpy.exe and adb.exe; leave empty to use the bundled one)", "scrcpy 文件夹（包含 scrcpy.exe 和 adb.exe；留空则使用随附的版本）"), 0, 16, y, 608, 22, 0);
        y += 22;
        _dir = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 16, y, 484, 30, ID_DIR);
        _browse = Child(_hwnd, "BUTTON", L.T("参照…", "Browse…", "浏览…"), WS_TABSTOP, 508, y, 116, 30, ID_BROWSE);

        y += 36;
        Child(_hwnd, "STATIC", L.T("見つからないときに試す接続先（Tailscale など。1 行に 1 つ、例 100.64.0.1:5555）", "Fallback addresses (e.g. Tailscale; one per line, like 100.64.0.1:5555)", "找不到手机时尝试的地址（如 Tailscale；每行一个，例 100.64.0.1:5555）"), 0, 16, y, 608, 22, 0);
        y += 22;
        _hosts = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN | WS_VSCROLL, 16, y, 608, 36, ID_HOSTS);

        y += 42;
        Child(_hwnd, "STATIC", L.T("scrcpy に渡す追加のオプション（上級者向け。空白で区切る）", "Extra scrcpy options (advanced; separated by spaces)", "传给 scrcpy 的额外选项（高级；用空格分隔）"), 0, 16, y, 608, 22, 0);
        y += 22;
        Child(_hwnd, "STATIC", L.T("いつも", "Always", "始终"), 0, 16, y + 4, 140, 22, 0);
        _args = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 160, y, 464, 30, ID_ARGS);
        y += 32;
        Child(_hwnd, "STATIC", L.T("アプリを開くとき", "When opening apps", "打开应用时"), 0, 16, y + 4, 140, 22, 0);
        _appArgs = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 160, y, 464, 30, ID_APPARGS);

        y = MainWindow.ContentHeight - 52;
        Child(_hwnd, "BUTTON", L.T("設定ファイルを開く", "Open settings file", "打开设置文件"), WS_TABSTOP, 16, y, 144, 36, ID_OPENFILE);
        // 同梱しているもの（scrcpy・adb・FFmpeg など）のライセンス。Store 版はインストール先を開けないので、サイトのページを開く
        Child(_hwnd, "BUTTON", L.T("ライセンス", "Licenses", "许可证"), WS_TABSTOP, 168, y, 100, 36, ID_LICENSES);
        // 「保存しました（言語は再起動後）」は 2 行になることがあるので、ボタンと同じ高さにする
        _saved = Theme.Dim(Child(_hwnd, "STATIC", "", 0, 276, y, 140, 38, 0));
        Child(_hwnd, "BUTTON", L.T("保存", "Save", "保存"), WS_TABSTOP | BS_DEFPUSHBUTTON, 424, y, 96, 36, ID_SAVE);
        Child(_hwnd, "BUTTON", L.T("元に戻す", "Revert", "还原"), WS_TABSTOP, 528, y, 96, 36, ID_CANCEL);

        Load();
        return _hwnd;
    }

    // 言語の選択肢（「自動」の次）。設定の値と、その言語自身で書いた名前
    static readonly string[] LangCodes = ["ja", "en", "zh"];
    static readonly string[] LangNames = ["日本語", "English", "简体中文"];

    static void Load()
    {
        var c = Config.Load();
        if (!Shortcut.Packaged) Check(_startup, Shortcut.StartupEnabled);
        Check(_keepOff, c.KeepPhoneScreenOff);
        Check(_navbar, c.ShowNavigationBar);
        Check(_remember, c.RememberWindow);
        Check(_reconnect, c.AutoReconnect);
        Check(_autoWifi, c.AutoConnectWifi);
        Check(_notify, c.ForwardNotifications);
        Check(_ring, c.RingOnIncomingCall);
        SendMessageW(_notifyFilter, CB_SETCURSEL, c.ForwardOnlyPinnedApps ? 1 : 0, 0);
        SyncNotifyEnabled();
        SendMessageW(_keyboard, CB_SETCURSEL, c.Keyboard == "sdk" ? 1 : 0, 0);
        SendMessageW(_lang, CB_SETCURSEL, Array.IndexOf(LangCodes, c.Language.Trim().ToLowerInvariant()) + 1, 0);
        SetWindowTextW(_timeout, Math.Max(1, c.ScreenOffTimeoutSeconds / 60).ToString());
        SetWindowTextW(_dir, c.ScrcpyDir);
        SetWindowTextW(_hosts, string.Join("\r\n", c.FallbackHosts));
        SetWindowTextW(_args, JoinArgs(c.ScrcpyArgs));
        SetWindowTextW(_appArgs, JoinArgs(c.AppArgs));
        _dirty = false;
    }

    /// 電話の着信音・転送するアプリの選択は、通知の転送がオンのときだけ変えられる
    static void SyncNotifyEnabled()
    {
        bool on = Checked(_notify);
        EnableWindow(_ring, on);
        EnableWindow(_notifyFilter, on);
        EnableWindow(_notifyLabel, on);
    }

    /// 編集されたら未保存の印を付け、前に出した「保存しました」を消す
    static void MarkDirty()
    {
        _dirty = true;
        SetWindowTextW(_saved, "");
    }

    /// 「参照…」: フォルダー選択ダイアログで scrcpy のフォルダーを選ぶ
    static void Browse()
    {
        var start = Text(_dir).Trim().Trim('"');
        if (start == "" || !Directory.Exists(start)) start = Tools.BundledScrcpyDir;
        var picked = PickFolder(GetAncestor(_hwnd, 2 /* GA_ROOT */),
            L.T("scrcpy のフォルダーを選ぶ", "Choose the scrcpy folder", "选择 scrcpy 文件夹"), start);
        if (picked == null || picked == Text(_dir)) return;
        SetWindowTextW(_dir, picked);
        MarkDirty();
    }

    /// 保存できたら true。入力に問題があれば理由を出して false。langChanged: 画面の言語の設定を変えたか
    static bool Save(out bool langChanged)
    {
        langChanged = false;
        if (!int.TryParse(Text(_timeout).Trim(), out var minutes) || minutes < 1 || minutes > 24 * 60)
        {
            Tools.Error(_hwnd, L.T("画面のタイムアウトは 1〜1440 分で入れてください。", "Enter a screen timeout between 1 and 1440 minutes.", "请输入 1 到 1440 分钟之间的屏幕超时。"));
            return false;
        }
        var dir = Text(_dir).Trim().Trim('"');
        var check = dir == "" ? Tools.BundledScrcpyDir : dir;
        if (!File.Exists(Path.Combine(check, "scrcpy.exe")) || !File.Exists(Path.Combine(check, "adb.exe")))
        {
            Tools.Error(_hwnd, dir == ""
                ? L.T("このアプリには scrcpy が同梱されていません。scrcpy のフォルダーを指定してください。", "scrcpy is not bundled with this app. Please specify the scrcpy folder.", "此应用未附带 scrcpy。请指定 scrcpy 文件夹。")
                : L.T($"このフォルダーに scrcpy.exe と adb.exe がありません:\n{dir}", $"scrcpy.exe and adb.exe are not in this folder:\n{dir}", $"此文件夹中没有 scrcpy.exe 和 adb.exe：\n{dir}"));
            return false;
        }
        var hosts = Text(_hosts).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var bad = hosts.FirstOrDefault(h => !h.Contains(':'));
        if (bad != null)
        {
            Tools.Error(_hwnd, L.T($"接続先は「アドレス:ポート」の形で入れてください:\n{bad}", $"Enter addresses in the form address:port:\n{bad}", $"请以“地址:端口”的格式输入地址：\n{bad}"), diag: false);
            return false;
        }

        // 画面に無い項目（選んだアプリ・キーコードなど）は、今のファイルの値をそのまま残す
        // （読んでから書くまでの間に、ほかのスレッド・プロセスが書いた変更を消さないよう Config.Update で）
        bool keepOff = Checked(_keepOff), navbar = Checked(_navbar), remember = Checked(_remember), reconnect = Checked(_reconnect),
            autoWifi = Checked(_autoWifi), notify = Checked(_notify), ring = Checked(_ring),
            onlyPinned = SendMessageW(_notifyFilter, CB_GETCURSEL, 0, 0) == 1;
        var keyboard = SendMessageW(_keyboard, CB_GETCURSEL, 0, 0) == 1 ? "sdk" : "";
        int li = (int)SendMessageW(_lang, CB_GETCURSEL, 0, 0);
        var language = li >= 1 && li <= LangCodes.Length ? LangCodes[li - 1] : "";
        List<string> scrcpyArgs = SplitArgs(Text(_args)), appArgs = SplitArgs(Text(_appArgs));
        Config c = null!;
        bool notifyWas = false, changedLang = false;
        Config.Update(cur =>
        {
            notifyWas = cur.ForwardNotifications;
            cur.KeepPhoneScreenOff = keepOff;
            cur.ShowNavigationBar = navbar;
            cur.RememberWindow = remember;
            cur.AutoReconnect = reconnect;
            cur.AutoConnectWifi = autoWifi;
            cur.ForwardNotifications = notify;
            cur.ForwardOnlyPinnedApps = onlyPinned;
            cur.RingOnIncomingCall = ring;
            cur.Keyboard = keyboard;
            changedLang = language != cur.Language.Trim().ToLowerInvariant();
            cur.Language = language;
            cur.ScreenOffTimeoutSeconds = minutes * 60;
            cur.ScrcpyDir = dir;
            cur.FallbackHosts = hosts;
            cur.ScrcpyArgs = scrcpyArgs;
            cur.AppArgs = appArgs;
            c = cur;
            return true;
        });
        langChanged = changedLang;
        // 通知の転送を切り替えたら、つながっているスマホにすぐ伝える（adb を呼ぶので画面を固めないよう別スレッドで）。
        // 画面だけを開いたとき（DroidWindow settings）は保存のすぐ後に閉じてプロセスが終わることがあるので、終わる前に伝え終えるよう前景のスレッドにする
        if (c.ForwardNotifications != notifyWas) new Thread(() => Channel.ApplyNotifySetting(c)) { IsBackground = false }.Start();
        // スタートアップの登録は PowerShell を呼ぶので、画面を固めないよう別スレッドで（終わる前に閉じてもよいよう前景のスレッド）
        bool wantStartup = Checked(_startup);
        if (!Shortcut.Packaged && wantStartup != Shortcut.StartupEnabled)
            new Thread(() => { try { Shortcut.SetStartup(wantStartup); } catch (Exception e) { Tools.Error(e.Message); } }) { IsBackground = false }.Start();
        if (langChanged)
        {
            // スタートメニューの固定の名前（「スマホの画面」など）を新しい言語にする。このプロセスの言語は再起動まで変わらないので、言語を渡す。
            // adb を呼ぶことがあるので別スレッドで。すぐ閉じる・起動し直すこともあるので、終わるまでプロセスが残るよう前景のスレッドにする
            var lang = L.Resolve(c.Language);
            var apps = c.PinnedApps;
            new Thread(() => { try { lock (Picker.SyncLock) Shortcut.Sync(apps, apps, lang); } catch (Exception e) { Debug.WriteLine("shortcut sync: " + e); } }) { IsBackground = false }.Start();
        }
        return true;
    }

    /// 言語を変えて保存したあと。今すぐ起動し直すかを聞き、「はい」なら起動し直す
    static void OfferRestart()
    {
        // 初めの scrcpy の場所を聞く流れ（Saved がある）ではまだトレイが無く、起動し直す先が無い。このあとの起動から新しい言語になる
        if (Saved != null) return;
        var lang = L.Resolve(Config.Load().Language);
        if (!Tools.Ask(MainWindow.Current, L.For(lang,
            "言語は DroidWindow を起動し直すと変わります。今すぐ再起動しますか？",
            "The language changes after DroidWindow restarts. Restart now?",
            "重新启动 DroidWindow 后语言才会更改。现在重新启动吗？"))) return;
        if (Tray.InTray) { Tray.Restart(); return; } // この画面ごと閉じて、新しいトレイが起動する
        // 別のプロセスの画面（DroidWindow settings）: 動いているトレイに起動し直してもらい、この画面も開き直す。
        // 初めの scrcpy の場所を聞く流れ（Saved がある）では、閉じた後に先へ進むので開き直さない
        Tray.RequestRestart();
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "settings") { UseShellExecute = false }); }
        catch (Exception e) { Tools.Error(_hwnd, e.Message); return; }
        DestroyWindow(MainWindow.Current);
    }

    static void Check(nint h, bool on) => SendMessageW(h, BM_SETCHECK, on ? 1 : 0, 0);
    static bool Checked(nint h) => SendMessageW(h, BM_GETCHECK, 0, 0) == 1;

    static string Text(nint h)
    {
        int n = GetWindowTextLengthW(h);
        if (n <= 0) return "";
        var buf = new char[n + 1];
        fixed (char* p = buf) n = GetWindowTextW(h, p, buf.Length);
        return new string(buf, 0, n);
    }

    /// 空白区切り。空白を含むものは "..." で囲める
    internal static List<string> SplitArgs(string s)
    {
        var list = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false, any = false;
        foreach (var ch in s)
        {
            if (ch == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (any) { list.Add(cur.ToString()); cur.Clear(); any = false; }
            }
            else { cur.Append(ch); any = true; }
        }
        if (any) list.Add(cur.ToString());
        return list;
    }

    internal static string JoinArgs(IEnumerable<string> args) =>
        string.Join(" ", args.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? $"\"{a}\"" : a));

    static void OpenLicenses()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "licenses");
        try
        {
            if (!Shortcut.Packaged && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo(L.T("https://droidwindow.app/licenses.html", "https://droidwindow.app/en/licenses.html", "https://droidwindow.app/zh/licenses.html")) { UseShellExecute = true });
        }
        catch (Exception e) { Tools.Error(_hwnd, e.Message); }
    }

    static void OpenFile()
    {
        try
        {
            if (!File.Exists(Config.FilePath)) Config.Load().Save();
            // メモ帳が無い Windows（Windows 11 で外せる）では、.json に関連付けられたアプリで開く
            try { Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { Config.FilePath }, UseShellExecute = false })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { Process.Start(new ProcessStartInfo(Config.FilePath) { UseShellExecute = true })?.Dispose(); }
        }
        catch (Exception e) { Tools.Error(_hwnd, e.Message); }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l) => Guard(h, msg, w, l, &WndProcCore);

    static nint WndProcCore(nint h, uint msg, nint w, nint l)
    {
        if (Theme.Handle(h, msg, w, l, out var res)) return res;
        switch (msg)
        {
            case WM_COMMAND:
                int id = (int)(w & 0xFFFF), code = (int)((w >> 16) & 0xFFFF);
                switch (id)
                {
                    case ID_SAVE:
                        bool ok, langChanged = false;
                        // ファイルに書けない（ほかのアプリが開いている・権限が無い）ときも画面を落とさず、理由を出す
                        try { ok = Save(out langChanged); }
                        catch (Exception e) { ok = false; SetWindowTextW(_saved, L.T("保存できませんでした: ", "Couldn’t save: ", "无法保存：") + e.Message); }
                        if (ok)
                        {
                            _dirty = false;
                            SetWindowTextW(_saved, langChanged ? L.T("保存しました（言語は再起動後）", "Saved (language after restart)", "已保存（语言在重启后生效）") : L.T("保存しました", "Saved", "已保存"));
                            if (langChanged) OfferRestart();
                            Saved?.Invoke();
                        }
                        break;
                    case ID_CANCEL: Load(); SetWindowTextW(_saved, ""); break;
                    case ID_OPENFILE: if (code == 0) OpenFile(); break;
                    case ID_LICENSES: if (code == 0) OpenLicenses(); break;
                    case ID_STARTUP:
                        if (Shortcut.Packaged)
                        {
                            if (code == 0) try { Shortcut.OpenStartupSettings(); } catch (Exception e) { Tools.Error(h, e.Message); }
                        }
                        else if (code == 0) MarkDirty();
                        break;
                    case ID_NOTIFY:
                        if (code == 0) { SyncNotifyEnabled(); MarkDirty(); }
                        break;
                    case ID_BROWSE:
                        if (code == 0) Browse();
                        break;
                    case ID_NOTIFY_FILTER:
                        if (code == (int)CBN_SELCHANGE) MarkDirty();
                        break;
                    case ID_KEEPOFF or ID_NAVBAR or ID_REMEMBER or ID_RECONNECT or ID_AUTOWIFI or ID_RING:
                        if (code == 0) MarkDirty();
                        break;
                    default:
                        if (code == (int)EN_CHANGE || code == (int)CBN_SELCHANGE) MarkDirty();
                        break;
                }
                return 0;
            case WM_DESTROY:
                _hwnd = 0;
                _dirty = false;
                return 0;
        }
        return DefWindowProcW(h, msg, w, l);
    }
}
