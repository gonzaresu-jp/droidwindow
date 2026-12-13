using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// scrcpy のウィンドウが前面のときだけ、一部のキーをランチャー側で処理する（トレイ常駐中のみ）。
///  - Ctrl+V: クリップボードのテキストを Android ヘルパーに送り、入力欄へ直接書き込む（ロック中でも貼れる）。
///    テキストが無く画像があれば、画像を送って貼り付けさせる（受け付けるかは貼り付け先のアプリしだい）
///  - 半角/全角: Windows の IME を切り替えず、スマホ側の IME を切り替える
///  - Ctrl+Shift+S: スクリーンショット（Capture）
/// キー入力のイベントで動くだけで、ポーリングはしない。
internal static unsafe partial class KeyHook
{
    const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105;
    const int VK_CONTROL = 0x11, VK_SHIFT = 0x10, VK_MENU = 0x12, VK_V = 0x56, VK_S = 0x53;
    // 半角/全角キー（環境により VK_OEM_AUTO / VK_OEM_ENLW / VK_KANJI のどれかで届く）
    static readonly HashSet<uint> ZenkakuKeys = [0xF3, 0xF4, 0x19];
    const uint WM_IME_CONTROL = 0x283, IMC_SETOPENSTATUS = 0x6;
    const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public nint extra; }

    [LibraryImport("user32.dll")] private static partial nint SetWindowsHookExW(int id, delegate* unmanaged<int, nint, nint, nint> fn, nint mod, uint thread);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWindowsHookEx(nint hook);
    [LibraryImport("user32.dll")] private static partial nint CallNextHookEx(nint h, int code, nint w, nint l);
    [LibraryImport("user32.dll")] private static partial nint SetWinEventHook(uint min, uint max, nint mod, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> fn, uint pid, uint tid, uint flags);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint h, out uint pid);
    [LibraryImport("user32.dll")] private static partial short GetAsyncKeyState(int vk);
    [LibraryImport("imm32.dll")] private static partial nint ImmGetDefaultIMEWnd(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint fmt);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint h);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint h);

    static nint _hook;
    static uint _scrcpyPid;      // 前面にある scrcpy の PID（0 なら scrcpy は前面にない）
    static readonly object _gate = new();
    static bool _shotDown;       // Ctrl+Shift+S を押し続けているあいだ（キーのリピートで何枚も撮らない）
    static bool _spaceDown;      // Ctrl+Space を押し続けているあいだ（リピートのたびに IME を閉じに行かない）

    public static void Install()
    {
        _hook = SetWindowsHookExW(WH_KEYBOARD_LL, &OnKey, Win32.HInstance, 0);
        SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, &OnForeground, 0, 0, WINEVENT_OUTOFCONTEXT);
        UpdateForeground(GetForegroundWindow());
    }

    /// キーのフックを外す（起動し直すとき。メッセージを回さなくなったスレッドにフックが残ると、全体のキー入力が遅れる）
    public static void Uninstall()
    {
        if (_hook != 0) UnhookWindowsHookEx(_hook);
        _hook = 0;
        _scrcpyPid = 0;
    }

    [UnmanagedCallersOnly]
    static void OnForeground(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time) => UpdateForeground(hwnd);

    static void UpdateForeground(nint hwnd)
    {
        _scrcpyPid = 0;
        if (hwnd == 0) return;
        GetWindowThreadProcessId(hwnd, out var pid);
        try { if (Process.GetProcessById((int)pid).ProcessName.Equals("scrcpy", StringComparison.OrdinalIgnoreCase)) _scrcpyPid = pid; }
        catch { return; }
        // scrcpy ではキーをそのままスマホへ送るので、Windows の IME は閉じておく
        if (_scrcpyPid != 0) SetWindowsIme(hwnd, false);
    }

    static void SetWindowsIme(nint hwnd, bool open)
    {
        var ime = ImmGetDefaultIMEWnd(hwnd);
        if (ime != 0) Win32.SendMessageW(ime, WM_IME_CONTROL, (nint)IMC_SETOPENSTATUS, open ? 1 : 0);
    }

    static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // 「スマホの画面をそのまま表示」の scrcpy のプロセス。こちらでは文字の Ctrl+V を横取りせず、scrcpy に任せる
    // （scrcpy が PC のクリップボードをスマホに写してから Ctrl+V を送る。ヘルパーのユーザー補助は、アプリを開いたときにしか
    // オンにならないので、そのままの画面ではヘルパーでは貼れない）
    static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, byte> _mirrorPids = new();
    public static void MarkMirror(int pid) => _mirrorPids[(uint)pid] = 0;
    public static void UnmarkMirror(int pid) => _mirrorPids.TryRemove((uint)pid, out _);

    [UnmanagedCallersOnly]
    static nint OnKey(int code, nint w, nint l)
    {
        if (code >= 0 && (w == WM_KEYUP || w == WM_SYSKEYUP) && ((KBDLLHOOKSTRUCT*)l)->vkCode is var up && (up == VK_S || up == 0x20))
        {
            if (up == VK_S) _shotDown = false; else _spaceDown = false;
        }
        if (code >= 0 && _scrcpyPid != 0 && (w == WM_KEYDOWN || w == WM_SYSKEYDOWN))
        {
            var k = (KBDLLHOOKSTRUCT*)l;
            if (k->vkCode == VK_V && Down(VK_CONTROL) && !Down(VK_SHIFT) && !Down(VK_MENU))
            {
                var text = ReadClipboard();
                if (!string.IsNullOrEmpty(text) && _mirrorPids.ContainsKey(_scrcpyPid)) return CallNextHookEx(_hook, code, w, l);
                var pastePid = _scrcpyPid;
                if (!string.IsNullOrEmpty(text)) { ThreadPool.QueueUserWorkItem(_ => Paste(text, pastePid)); return 1; }
                // 文字が無く画像があるときは画像を貼る（読み出しと変換は時間がかかるのでフックの外で）
                if (ClipboardImage.Available()) { ThreadPool.QueueUserWorkItem(_ => PasteImage(pastePid)); return 1; }
            }
            else if (k->vkCode == VK_S && Down(VK_CONTROL) && Down(VK_SHIFT) && !Down(VK_MENU))
            {
                // スクリーンショット（Ctrl+Shift+S）。前面の scrcpy のウィンドウを写す。
                // 前面が切り替わった直後は _scrcpyPid の更新が遅れることがあるので、前面のウィンドウが scrcpy のものか確かめる
                var fg = GetForegroundWindow();
                GetWindowThreadProcessId(fg, out var pid);
                if (pid == _scrcpyPid)
                {
                    if (!_shotDown) ThreadPool.QueueUserWorkItem(_ => Capture.Screenshot(fg));
                    _shotDown = true;
                    return 1;
                }
            }
            else if (k->vkCode == 0x20 /* VK_SPACE */ && Down(VK_CONTROL) && !Down(VK_SHIFT) && !Down(VK_MENU))
            {
                // Ctrl+Space はスマホのキーボードの言語切り替えとしてそのまま通す。
                // 中国語などの Windows の IME はこれで開いてしまうことがあるので、少し後に閉じ直す
                // 前面が本当に scrcpy のときだけ（切り替わった直後に、ほかのアプリの IME を閉じないように）
                var fg = GetForegroundWindow();
                GetWindowThreadProcessId(fg, out var pid);
                if (pid == _scrcpyPid && !_spaceDown)
                    ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(80); SetWindowsIme(fg, false); });
                _spaceDown = true;
            }
            else if (ZenkakuKeys.Contains(k->vkCode))
            {
                SetWindowsIme(GetForegroundWindow(), false);
                var imePid = _scrcpyPid;
                ThreadPool.QueueUserWorkItem(_ => ToggleImeOnPhone(imePid));
                return 1; // Windows 側には渡さない
            }
        }
        return CallNextHookEx(_hook, code, w, l);
    }

    static string? ReadClipboard()
    {
        for (int i = 0; i < 5; i++)
        {
            if (!OpenClipboard(0)) { Thread.Sleep(10); continue; }
            try
            {
                var h = GetClipboardData(13); // CF_UNICODETEXT
                if (h == 0) return null;
                var p = GlobalLock(h);
                if (p == 0) return null;
                try { return new string((char*)p); } finally { GlobalUnlock(h); }
            }
            finally { CloseClipboard(); }
        }
        return null;
    }

    /// 送り先: 前面の scrcpy のウィンドウを開いたスマホと、その仮想ディスプレイ（分からなければ -1）。
    /// トレイが開いたウィンドウでなければ（分からなければ）、最後に開いたスマホ
    static (string? Serial, int Display) Target(Config cfg, uint pid)
    {
        if (Launcher.Windows.TryGetValue((int)pid, out var w)) return (w.Serial, w.Display);
        return (Launcher.LastSerial ?? Connector.Online(cfg).FirstOrDefault(d => !Phones.IsPaused(cfg, d.Serial))?.Serial, -1); // 切ったスマホには送らない
    }

    // Windows のコマンドラインは 32,767 文字まで。adb の引数に入れる Base64 はそれより十分短くする
    const int MaxPasteBase64 = 24000;

    static void Paste(string text, uint pid)
    {
        // スレッドプールで動くので、ここで例外を拾わないとトレイごと落ちる
        try { PasteCore(text, pid); }
        catch (Exception e) { Tools.Error(L.T("貼り付けできませんでした。\n", "Couldn’t paste.\n", "无法粘贴。\n") + e.Message); }
    }

    static void PasteCore(string text, uint pid)
    {
        // 長さは先に見る（知らせる間、ロックを持ったままにしない）
        if (Encoding.UTF8.GetByteCount(text.Replace("\r\n", "\n")) * 4 / 3 + 4 > MaxPasteBase64)
        {
            Tools.Error(L.T("文が長すぎて貼り付けできません（およそ 6,000 文字まで）。分けて貼り付けてください。", "The text is too long to paste (up to about 6,000 characters). Paste it in parts.", "文本太长，无法粘贴（最多约 6,000 个字符）。请分段粘贴。"));
            return;
        }
        lock (_gate)
        {
            var cfg = Config.Load();
            var (serial, display) = Target(cfg, pid);
            if (serial == null) return;
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));
            // display: そのウィンドウの画面の入力欄に貼る（ほかの PC・ほかのウィンドウに貼らない。古いヘルパーは無視する）
            var (_, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "am", "broadcast",
                "-a", "jp.yuzuki17.droidwindow.PASTE", "-n", "jp.yuzuki17.droidwindow/.PasteReceiver", "--es", "b64", b64, "--ei", "display", display.ToString()]);
            if (o.Contains("result=2"))
                Tools.Error(L.T("スマホのヘルパーの「ユーザー補助」がオフのため貼り付けできません。\nPC とつないだ状態で、DroidWindow のホームの「権限を付与」を押してください。", "Can’t paste because the helper app’s accessibility service is off.\nWith the phone connected, press “Grant permissions” on the DroidWindow Home tab.", "助手应用的无障碍服务已关闭，无法粘贴。\n请在手机连接电脑时，点击 DroidWindow 主页上的“授予权限”。"));
        }
    }

    /// クリップボードの画像を PNG にしてヘルパーに渡し、入力欄に貼り付けさせる。
    /// 画像は大きいことがあるので、引数ではなくファイルで送る（adb push → ヘルパーの ImageProvider に content write）
    static void PasteImage(uint pid)
    {
        // ThreadPool で動くので、ここで例外が漏れるとトレイ常駐ごと落ちる。必ず受け止めて表示する
        try { lock (_gate) PasteImageCore(pid); }
        catch (Exception e) { Tools.Error(L.T("画像を貼れませんでした。\n", "Couldn’t paste the image.\n", "无法粘贴图片。\n") + e.Message); }
    }

    static void PasteImageCore(uint pid)
    {
        var png = ClipboardImage.Read();
        if (png == null)
        {
            // Ctrl+V を横取りしたので、何も起きないままにはしない
            Tools.Error(L.T("この画像は貼れません（対応していない形式か、大きすぎます）。", "This image can’t be pasted (unsupported format or too large).", "无法粘贴此图片（格式不支持或文件过大）。"));
            return;
        }
        var cfg = Config.Load();
        var (serial, display) = Target(cfg, pid);
        if (serial == null) return;
        // 名前は毎回変える（複数の PC が同時に同じスマホへ貼っても、取り違えたり消し合ったりしないように）
        var tag = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var name = $"incoming-{tag}.png";
        var tmp = Path.Combine(Path.GetTempPath(), $"droidwindow-paste-{tag}.png");
        try
        {
            File.WriteAllBytes(tmp, png);
            var remote = $"/data/local/tmp/droidwindow-paste-{tag}.png";
            var (_, push) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "push", tmp, remote], 60000);
            if (!push.Contains("pushed")) { Tools.Error(L.T("画像をスマホに送れませんでした。\n", "Couldn’t send the image to the phone.\n", "无法将图片发送到手机。\n") + push.Trim()); return; }
            // 書き込みに失敗したら broadcast しない（前に残った画像を貼らないため）。一時ファイルはどちらでも消す
            // 0.9.16 以前のヘルパーは incoming-<乱数>.png を受け付けないので、書けなければ従来の incoming.png に書き直す
            var (_, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell",
                $"if content write --uri content://jp.yuzuki17.droidwindow.images/{name} < {remote}; then n={name}; " +
                $"elif content write --uri content://jp.yuzuki17.droidwindow.images/incoming.png < {remote}; then n=incoming.png; else n=; fi; rm -f {remote}; " +
                $"[ -n \"$n\" ] && am broadcast -a jp.yuzuki17.droidwindow.PASTE_IMAGE -n jp.yuzuki17.droidwindow/.PasteReceiver --es name $n --ei display {display}"]);
            if (o.Contains("result=0")) return;
            if (o.Contains("Could not find provider") || o.Contains("Unknown authority") || o.Contains("Unknown URI"))
                Tools.Error(L.T("画像を貼るには、スマホのヘルパーを新しくしてください（0.7.0 以降）。\nDroidWindow のホームの「ヘルパーを入れる」で更新できます。", "To paste images, update the helper app on the phone (0.7.0 or later).\nUse “Install helper app” on the DroidWindow Home tab.", "要粘贴图片，请更新手机上的助手应用（0.7.0 或更高）。\n可在 DroidWindow 主页中点击“安装助手应用”进行更新。"));
            else if (o.Contains("result=2"))
                Tools.Error(L.T("スマホのヘルパーの「ユーザー補助」がオフのため貼り付けできません。\nPC とつないだ状態で、DroidWindow のホームの「権限を付与」を押してください。", "Can’t paste because the helper app’s accessibility service is off.\nWith the phone connected, press “Grant permissions” on the DroidWindow Home tab.", "助手应用的无障碍服务已关闭，无法粘贴。\n请在手机连接电脑时，点击 DroidWindow 主页上的“授予权限”。"));
            else if (o.Contains("result=3"))
                Tools.Error(L.T("スマホがロック中のため、画像は貼れません（Android の制限です。文字は貼れます）。\nスマホのロックを解除してから、もう一度 Ctrl+V を押してください。", "Images can’t be pasted while the phone is locked (an Android limitation; text still works).\nUnlock the phone, then press Ctrl+V again.", "手机锁定时无法粘贴图片（Android 的限制；文字可以粘贴）。\n请解锁手机后再按一次 Ctrl+V。"));
            else if (o.Contains("result=1"))
                Tools.Error(L.T("画像を貼れませんでした。\nPC で開いているアプリの入力欄を選んでから、もう一度 Ctrl+V を押してください。", "Couldn’t paste the image.\nClick a text field in the app opened on the PC, then press Ctrl+V again.", "无法粘贴图片。\n请先选中电脑上所打开应用的输入框，再按一次 Ctrl+V。"));
            else
                Tools.Error(L.T("画像を貼れませんでした。\n", "Couldn’t paste the image.\n", "无法粘贴图片。\n") + o.Trim());
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
    }

    /// スマホ側 IME の日本語/英数を切り替える（PC で開いている仮想ディスプレイへ送る）
    static void ToggleImeOnPhone(uint pid)
    {
        try { ToggleImeOnPhoneCore(pid); }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine("ime toggle: " + e.Message); } // 切り替えられなくても落とさない
    }

    static void ToggleImeOnPhoneCore(uint pid)
    {
        lock (_gate)
        {
            var cfg = Config.Load();
            var (serial, id) = Target(cfg, pid);
            if (serial == null) return;
            // 前面のウィンドウの画面が分からないときだけ、いちばん新しい仮想ディスプレイへ送る
            if (id < 0)
            {
                var (_, displays) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "dumpsys", "display"]);
                id = ScrcpyDisplay().Matches(displays).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
            }
            Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "input", "-d", id.ToString(), "keyevent", cfg.ImeToggleKeycode.ToString()]);
        }
    }

    [GeneratedRegex(@"DisplayInfo\{""scrcpy"", displayId (\d+)")]
    private static partial Regex ScrcpyDisplay();
}
