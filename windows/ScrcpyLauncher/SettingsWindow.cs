using System.Diagnostics;
using System.Text;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// 設定画面。config.json を手で書き換えなくても、ふだん変える設定はここで変えられるようにする。
/// 開いたときに読み、「保存」で書く（ほかの項目＝選んだアプリなどはそのまま残す）
internal static unsafe class SettingsWindow
{
    const int ID_STARTUP = 10, ID_KEEPOFF = 11, ID_NAVBAR = 12, ID_REMEMBER = 20, ID_KEYBOARD = 13, ID_TIMEOUT = 14,
        ID_DIR = 15, ID_HOSTS = 16, ID_ARGS = 17, ID_APPARGS = 18, ID_OPENFILE = 19, ID_RECONNECT = 21, ID_NOTIFY = 22, ID_SAVE = 1, ID_CANCEL = 2;
    const uint BS_AUTOCHECKBOX = 0x3, BS_PUSHBUTTON = 0x0, BM_GETCHECK = 0xF0, BM_SETCHECK = 0xF1, CBS_DROPDOWNLIST = 0x3,
        CB_ADDSTRING = 0x143, CB_GETCURSEL = 0x147, CB_SETCURSEL = 0x14E,
        ES_NUMBER = 0x2000, ES_MULTILINE = 0x4, ES_AUTOVSCROLL = 0x40, ES_WANTRETURN = 0x1000;

    static nint _hwnd, _startup, _keepOff, _navbar, _remember, _reconnect, _notify, _keyboard, _timeout, _dir, _hosts, _args, _appArgs;
    static bool _registered, _standalone;

    public static nint Current => _hwnd;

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
        if (!_registered) { RegisterClass("ScrcpyLauncherSettings", &WndProc); _registered = true; }
        _hwnd = CreateWindowExW(0, "ScrcpyLauncherSettings", L.T("設定", "Settings", "设置"),
            WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX, CW_USEDEFAULT, CW_USEDEFAULT, Scale(600), Scale(730), 0, 0, HInstance, 0);

        int y = 14;
        // Store 版は Windows の設定で切り替える（Shortcut.StartupEnabled のコメント）。押すと設定を開くボタンにする
        _startup = Shortcut.Packaged
            ? Child(_hwnd, "BUTTON", L.T("Windows の起動時に常駐するかを設定する…", "Choose whether to start with Windows…", "设置是否随 Windows 启动…"), WS_TABSTOP | BS_PUSHBUTTON, 16, y, 360, 26, ID_STARTUP)
            : Child(_hwnd, "BUTTON", L.T("Windows の起動時に、タスクトレイに常駐する", "Start in the system tray when Windows starts", "Windows 启动时常驻系统托盘"), WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 560, 24, ID_STARTUP);
        y += 30;
        _keepOff = Child(_hwnd, "BUTTON", L.T("スマホの画面が消えていたら、PC でアプリを開いてもスマホの画面は消えたままにする", "If the phone screen is off, keep it off when opening apps on the PC", "如果手机屏幕已关闭，在电脑上打开应用时保持手机屏幕关闭"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 560, 24, ID_KEEPOFF);
        y += 30;
        _navbar = Child(_hwnd, "BUTTON", L.T("アプリのウィンドウの下に、Android の操作ボタン（戻る・ホーム）を出す", "Show Android buttons (Back, Home) below app windows", "在应用窗口下方显示 Android 操作按钮（返回、主屏幕）"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 560, 24, ID_NAVBAR);
        y += 30;
        _remember = Child(_hwnd, "BUTTON", L.T("アプリのウィンドウの位置と大きさを覚えて、次も同じ場所に開く", "Remember app window position and size, and reopen them there", "记住应用窗口的位置和大小，下次在同一位置打开"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 560, 24, ID_REMEMBER);
        y += 30;
        _reconnect = Child(_hwnd, "BUTTON", L.T("スマホとの接続が切れたら、つなぎ直して開き直す", "If the connection to the phone drops, reconnect and reopen", "与手机的连接断开时，自动重新连接并重新打开"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 560, 24, ID_RECONNECT);
        y += 30;
        _notify = Child(_hwnd, "BUTTON", L.T("スマホの通知を PC にも出す（通知の内容が PC に表示されます。ヘルパー 0.8.0 以降）", "Show phone notifications on the PC (content is shown; helper app 0.8.0+)", "在电脑上显示手机通知（会显示通知内容；需助手应用 0.8.0 及以上）"),
            WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 560, 24, ID_NOTIFY);

        y += 40;
        Child(_hwnd, "STATIC", L.T("日本語の入力", "Japanese text input", "日语输入"), 0, 16, y, 560, 22, 0);
        y += 24;
        _keyboard = Child(_hwnd, "COMBOBOX", null, WS_TABSTOP | CBS_DROPDOWNLIST | WS_VSCROLL, 16, y, 560, 200, ID_KEYBOARD);
        SendMessageStr(_keyboard, CB_ADDSTRING, 0, L.T("スマホの日本語入力で変換する（おすすめ）", "Convert with the phone’s Japanese keyboard (recommended)", "使用手机的日语输入法转换（推荐）"));
        SendMessageStr(_keyboard, CB_ADDSTRING, 0, L.T("PC の日本語入力で確定した文字を送る（英数字のみ確実）", "Send text confirmed by the PC’s Japanese IME (only letters/digits are reliable)", "发送电脑日语输入法确定的文字（仅字母和数字可靠）"));

        y += 42;
        Child(_hwnd, "STATIC", L.T("使っている間の画面のタイムアウト（分。ヘルパーが無いときだけ使います）", "Screen timeout while in use (minutes; only used without the helper app)", "使用期间的屏幕超时（分钟；仅在没有助手应用时使用）"), 0, 16, y, 560, 22, 0);
        y += 24;
        _timeout = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_NUMBER, 16, y, 100, 26, ID_TIMEOUT);

        y += 42;
        Child(_hwnd, "STATIC", L.T("scrcpy のフォルダー（scrcpy.exe と adb.exe があるところ。空欄なら同梱のものを使う）", "scrcpy folder (containing scrcpy.exe and adb.exe; leave empty to use the bundled one)", "scrcpy 文件夹（包含 scrcpy.exe 和 adb.exe；留空则使用随附的版本）"), 0, 16, y, 560, 22, 0);
        y += 24;
        _dir = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 16, y, 560, 26, ID_DIR);

        y += 42;
        Child(_hwnd, "STATIC", L.T("見つからないときに試す接続先（Tailscale など。1 行に 1 つ、例 100.64.0.1:5555）", "Fallback addresses (e.g. Tailscale; one per line, like 100.64.0.1:5555)", "找不到手机时尝试的地址（如 Tailscale；每行一个，例 100.64.0.1:5555）"), 0, 16, y, 560, 22, 0);
        y += 24;
        _hosts = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN | WS_VSCROLL, 16, y, 560, 64, ID_HOSTS);

        y += 76;
        Child(_hwnd, "STATIC", L.T("scrcpy に渡す追加のオプション（上級者向け。空白で区切る）", "Extra scrcpy options (advanced; separated by spaces)", "传给 scrcpy 的额外选项（高级；用空格分隔）"), 0, 16, y, 560, 22, 0);
        y += 24;
        Child(_hwnd, "STATIC", L.T("いつも", "Always", "始终"), 0, 16, y + 3, 120, 22, 0);
        _args = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 140, y, 436, 26, ID_ARGS);
        y += 32;
        Child(_hwnd, "STATIC", L.T("アプリを開くとき", "When opening apps", "打开应用时"), 0, 16, y + 3, 120, 22, 0);
        _appArgs = Child(_hwnd, "EDIT", "", WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL, 140, y, 436, 26, ID_APPARGS);

        y += 48;
        Child(_hwnd, "BUTTON", L.T("設定ファイルを開く", "Open settings file", "打开设置文件"), WS_TABSTOP, 16, y, 160, 30, ID_OPENFILE);
        Child(_hwnd, "BUTTON", L.T("保存", "Save", "保存"), WS_TABSTOP | BS_DEFPUSHBUTTON, 386, y, 92, 30, ID_SAVE);
        Child(_hwnd, "BUTTON", L.T("キャンセル", "Cancel", "取消"), WS_TABSTOP, 484, y, 92, 30, ID_CANCEL);

        Load();
        ShowWindow(_hwnd, SW_SHOW);
        SetForegroundWindow(_hwnd);
    }

    static void Load()
    {
        var c = Config.Load();
        if (!Shortcut.Packaged) Check(_startup, Shortcut.StartupEnabled);
        Check(_keepOff, c.KeepPhoneScreenOff);
        Check(_navbar, c.ShowNavigationBar);
        Check(_remember, c.RememberWindow);
        Check(_reconnect, c.AutoReconnect);
        Check(_notify, c.ForwardNotifications);
        SendMessageW(_keyboard, CB_SETCURSEL, c.Keyboard == "sdk" ? 1 : 0, 0);
        SetWindowTextW(_timeout, Math.Max(1, c.ScreenOffTimeoutSeconds / 60).ToString());
        SetWindowTextW(_dir, c.ScrcpyDir);
        SetWindowTextW(_hosts, string.Join("\r\n", c.FallbackHosts));
        SetWindowTextW(_args, JoinArgs(c.ScrcpyArgs));
        SetWindowTextW(_appArgs, JoinArgs(c.AppArgs));
    }

    /// 保存できたら true。入力に問題があれば理由を出して false
    static bool Save()
    {
        if (!int.TryParse(Text(_timeout).Trim(), out var minutes) || minutes < 1 || minutes > 24 * 60)
        {
            Tools.Error(L.T("画面のタイムアウトは 1〜1440 分で入れてください。", "Enter a screen timeout between 1 and 1440 minutes.", "请输入 1 到 1440 分钟之间的屏幕超时。"));
            return false;
        }
        var dir = Text(_dir).Trim().Trim('"');
        var check = dir == "" ? Tools.BundledScrcpyDir : dir;
        if (!File.Exists(Path.Combine(check, "scrcpy.exe")) || !File.Exists(Path.Combine(check, "adb.exe")))
        {
            Tools.Error(dir == ""
                ? L.T("このアプリには scrcpy が同梱されていません。scrcpy のフォルダーを指定してください。", "scrcpy is not bundled with this app. Please specify the scrcpy folder.", "此应用未附带 scrcpy。请指定 scrcpy 文件夹。")
                : L.T($"このフォルダーに scrcpy.exe と adb.exe がありません:\n{dir}", $"scrcpy.exe and adb.exe are not in this folder:\n{dir}", $"此文件夹中没有 scrcpy.exe 和 adb.exe：\n{dir}"));
            return false;
        }
        var hosts = Text(_hosts).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var bad = hosts.FirstOrDefault(h => !h.Contains(':'));
        if (bad != null)
        {
            Tools.Error(L.T($"接続先は「アドレス:ポート」の形で入れてください:\n{bad}", $"Enter addresses in the form address:port:\n{bad}", $"请以“地址:端口”的格式输入地址：\n{bad}"));
            return false;
        }

        // 画面に無い項目（選んだアプリ・キーコードなど）は、今のファイルの値をそのまま残す
        var c = Config.Load();
        bool notifyWas = c.ForwardNotifications;
        c.KeepPhoneScreenOff = Checked(_keepOff);
        c.ShowNavigationBar = Checked(_navbar);
        c.RememberWindow = Checked(_remember);
        c.AutoReconnect = Checked(_reconnect);
        c.ForwardNotifications = Checked(_notify);
        c.Keyboard = SendMessageW(_keyboard, CB_GETCURSEL, 0, 0) == 1 ? "sdk" : "";
        c.ScreenOffTimeoutSeconds = minutes * 60;
        c.ScrcpyDir = dir;
        c.FallbackHosts = hosts;
        c.ScrcpyArgs = SplitArgs(Text(_args));
        c.AppArgs = SplitArgs(Text(_appArgs));
        c.Save();
        // 通知の転送を切り替えたら、つながっているスマホにすぐ伝える（adb を呼ぶので画面を固めないよう別スレッドで）。
        // 設定画面だけを開いたとき（phonelaunch settings）は保存のすぐ後にプロセスが終わるので、終わる前に伝え終えるよう前景のスレッドにする
        if (c.ForwardNotifications != notifyWas) new Thread(() => Channel.ApplyNotifySetting(c)) { IsBackground = false }.Start();
        if (!Shortcut.Packaged && Checked(_startup) != Shortcut.StartupEnabled) Shortcut.SetStartup(Checked(_startup));
        return true;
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

    static void OpenFile()
    {
        if (!File.Exists(Config.FilePath)) Config.Load().Save();
        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { Config.FilePath }, UseShellExecute = false });
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    static nint WndProc(nint h, uint msg, nint w, nint l)
    {
        switch (msg)
        {
            case WM_COMMAND:
                switch ((int)(w & 0xFFFF))
                {
                    case ID_SAVE: if (Save()) DestroyWindow(h); break;
                    case ID_CANCEL: DestroyWindow(h); break;
                    case ID_OPENFILE: OpenFile(); break;
                    case ID_STARTUP when Shortcut.Packaged: Shortcut.OpenStartupSettings(); break;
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
