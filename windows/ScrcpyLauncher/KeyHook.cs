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
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint fmt);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWinEvent(nint hook);
    const uint CF_UNICODETEXT = 13;

    static nint _hook, _winEvent;
    static uint _scrcpyPid;      // 前面にある scrcpy の PID（0 なら scrcpy は前面にない）
    static readonly object _gate = new();
    static bool _shotDown;       // Ctrl+Shift+S を押し続けているあいだ（キーのリピートで何枚も撮らない）
    static bool _spaceDown;      // Ctrl+Space を押し続けているあいだ（リピートのたびに IME を閉じに行かない）

    public static void Install()
    {
        _hook = SetWindowsHookExW(WH_KEYBOARD_LL, &OnKey, Win32.HInstance, 0);
        _winEvent = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, &OnForeground, 0, 0, WINEVENT_OUTOFCONTEXT);
        UpdateForeground(GetForegroundWindow());
    }

    /// キーのフックを外す（トレイを終えるとき・起動し直すとき。メッセージを回さなくなったスレッドにフックが残ると、全体のキー入力が遅れる）
    public static void Uninstall()
    {
        if (_hook != 0) UnhookWindowsHookEx(_hook);
        if (_winEvent != 0) UnhookWinEvent(_winEvent);
        _hook = _winEvent = 0;
        _scrcpyPid = 0;
    }

    [UnmanagedCallersOnly]
    static void OnForeground(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time)
    {
        // ここで例外が漏れるとトレイごと落ちる（NativeAOT）
        try { UpdateForeground(hwnd); } catch { _scrcpyPid = 0; }
    }

    static void UpdateForeground(nint hwnd)
    {
        _scrcpyPid = 0;
        if (hwnd == 0) return;
        GetWindowThreadProcessId(hwnd, out var pid);
        try { using var p = Process.GetProcessById((int)pid); if (p.ProcessName.Equals("scrcpy", StringComparison.OrdinalIgnoreCase)) _scrcpyPid = pid; }
        catch { return; }
        // scrcpy ではキーをそのままスマホへ送るので、Windows の IME は閉じておく
        if (_scrcpyPid != 0) SetWindowsIme(hwnd, false);
    }

    /// 前面のウィンドウの IME を開く・閉じる。相手（scrcpy）が固まっていても待ち続けない（キーのフックの中からも呼ぶので、
    /// 待つと Windows 全体のキー入力が止まり、時間切れでフックを外されてしまう）
    static void SetWindowsIme(nint hwnd, bool open)
    {
        var ime = ImmGetDefaultIMEWnd(hwnd);
        if (ime != 0) Win32.SendMessageTimeoutW(ime, WM_IME_CONTROL, (nint)IMC_SETOPENSTATUS, open ? 1 : 0, 0x2 /* SMTO_ABORTIFHUNG */, 100, out _);
    }

    static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // 「スマホの画面をそのまま表示」の scrcpy のプロセス（値: ヘルパーが入っているか）。
    // 文字の Ctrl+V は scrcpy に任せ、文字が無く画像があるときだけヘルパー導入済みなら display=0 宛てに画像を貼る
    static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, bool> _mirrorPids = new();
    public static void MarkMirror(int pid, bool hasHelper) => _mirrorPids[(uint)pid] = hasHelper;
    public static void UnmarkMirror(int pid) => _mirrorPids.TryRemove((uint)pid, out _);
    public static void NotifyHelperInstalled() { foreach (var pid in _mirrorPids.Keys) _mirrorPids[pid] = true; }

    /// キーのフック。ここは Windows 全体のキー入力を止めて呼ばれるので、すぐ戻る（既定 300 ミリ秒を超えると、Windows に黙ってフックを外される）。
    /// クリップボードの中身は読まない（持ち主のアプリが遅れて中身を作る形式だと、読むのに数秒かかることがある）。
    /// 例外が漏れるとトレイごと落ちる（NativeAOT）ので、全体を受け止め、そのキーはそのまま通す
    [UnmanagedCallersOnly]
    static nint OnKey(int code, nint w, nint l)
    {
        try
        {
            if (OnKeyCore(code, w, l)) return 1;
        }
        catch (Exception e) { try { Diag.Note("key hook: " + e.GetType().Name); } catch { } }
        return CallNextHookEx(_hook, code, w, l);
    }

    /// 横取りしたら true（Windows 側には渡さない）
    static bool OnKeyCore(int code, nint w, nint l)
    {
        if (code < 0) return false;
        var k = (KBDLLHOOKSTRUCT*)l;
        if ((w == WM_KEYUP || w == WM_SYSKEYUP) && (k->vkCode == VK_S || k->vkCode == 0x20))
        {
            if (k->vkCode == VK_S) _shotDown = false; else _spaceDown = false;
        }
        var scrcpy = _scrcpyPid;
        if (scrcpy == 0 || !(w == WM_KEYDOWN || w == WM_SYSKEYDOWN)) return false;
        // 前面が切り替わった直後は _scrcpyPid の更新が遅れることがあるので、前面のウィンドウが本当に scrcpy のものか確かめる
        // （ブラウザーやパスワード管理などに切り替えた直後の Ctrl+V・半角/全角を、横取りしないように）
        var fg = GetForegroundWindow();
        GetWindowThreadProcessId(fg, out var pid);
        if (pid != scrcpy) return false;

        if (k->vkCode == VK_V && Down(VK_CONTROL) && !Down(VK_SHIFT) && !Down(VK_MENU))
        {
            if (_mirrorPids.TryGetValue(pid, out var hasHelper))
            {
                // 「スマホの画面をそのまま表示」では、文字の貼り付けは scrcpy に任せる。
                // 文字が無く画像があるときだけ、ヘルパー導入済みなら display=0 宛てに画像を貼る（未導入時のみスルー）
                if (!hasHelper || IsClipboardFormatAvailable(CF_UNICODETEXT)) return false;
                if (ClipboardImage.Available()) { ThreadPool.QueueUserWorkItem(_ => PasteImage(pid, mirror: true)); return true; }
                return false;
            }
            // 文字があれば文字、無ければ画像を貼る。中身を読むのはフックの外で（形式があるかを見るだけなら待たない）
            if (IsClipboardFormatAvailable(CF_UNICODETEXT)) { ThreadPool.QueueUserWorkItem(_ => PasteClipboard(pid)); return true; }
            if (ClipboardImage.Available()) { ThreadPool.QueueUserWorkItem(_ => PasteImage(pid)); return true; }
        }
        else if (k->vkCode == VK_S && Down(VK_CONTROL) && Down(VK_SHIFT) && !Down(VK_MENU))
        {
            // スクリーンショット（Ctrl+Shift+S）。前面の scrcpy のウィンドウを写す
            if (!_shotDown) ThreadPool.QueueUserWorkItem(_ => Capture.Screenshot(fg));
            _shotDown = true;
            return true;
        }
        else if (k->vkCode == 0x20 /* VK_SPACE */ && Down(VK_CONTROL) && !Down(VK_SHIFT) && !Down(VK_MENU))
        {
            // Ctrl+Space はスマホのキーボードの言語切り替えとしてそのまま通す。
            // 中国語などの Windows の IME はこれで開いてしまうことがあるので、少し後に閉じ直す
            if (!_spaceDown)
                ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(80); SetWindowsIme(fg, false); });
            _spaceDown = true;
        }
        else if (ZenkakuKeys.Contains(k->vkCode))
        {
            // IME を閉じ直すのもフックの外で（相手が固まっていると待たされるため）
            ThreadPool.QueueUserWorkItem(_ => { SetWindowsIme(fg, false); ToggleImeOnPhone(pid); });
            return true; // Windows 側には渡さない
        }
        return false;
    }

    /// Ctrl+V: クリップボードの文字を読んで貼る。文字が空なら画像を貼る（フックの外。スレッドプール）
    static void PasteClipboard(uint pid)
    {
        string? text;
        try { text = ReadClipboard(); }
        catch (Exception e) { Tools.Error(L.T("貼り付けできませんでした。\n", "Couldn’t paste.\n", "无法粘贴。\n") + e.Message); return; }
        if (!string.IsNullOrEmpty(text)) Paste(text, pid);
        else if (ClipboardImage.Available()) PasteImage(pid);
    }

    /// 貼り付けられる長さ（PasteCore で断る長さ）より十分長く読んでも意味が無いので、読むのはここまで（文字数）
    const int MaxClipboardChars = 64 * 1024;

    static string? ReadClipboard()
    {
        for (int i = 0; i < 5; i++)
        {
            if (!OpenClipboard(0)) { Thread.Sleep(10); continue; }
            try
            {
                var h = GetClipboardData(CF_UNICODETEXT);
                if (h == 0) return null;
                // 終わりの \0 が無いデータでも、確保された大きさの外は読まない
                var chars = (int)Math.Min((ulong)GlobalSize(h) / 2, MaxClipboardChars + 1);
                var p = GlobalLock(h);
                if (p == 0) return null;
                try
                {
                    var span = new ReadOnlySpan<char>((char*)p, chars);
                    int end = span.IndexOf('\0');
                    return new string(end >= 0 ? span[..end] : span);
                }
                finally { GlobalUnlock(h); }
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

    /// 貼り付けの失敗結果。一時的な失敗（入力欄未選択・ロック中・文字数超過等）は Modal=false としてトレイ通知で軽く知らせ、
    /// セットアップ不備など対処が必要なエラーだけ Modal=true（モーダルダイアログ）で出す
    internal readonly record struct PasteOutcome(string? Message, bool Modal)
    {
        public static PasteOutcome Ok => default;
        public static PasteOutcome Balloon(string message) => new(message, false);
        public static PasteOutcome Dialog(string message) => new(message, true);
    }

    static void ReportPaste(string title, PasteOutcome outcome)
    {
        if (outcome.Message == null) return;
        if (outcome.Modal) Tools.Error(outcome.Message);
        else Tray.Balloon(title, outcome.Message, null, diag: false);
    }

    internal static PasteOutcome ClassifyPasteShellResult(int code, string res)
    {
        if (code == 0 && res == "ok") return PasteOutcome.Ok;
        if (res == "no_helper")
            return PasteOutcome.Dialog(L.T("スマホのヘルパーが入っていないため貼り付けできません。\nPC とつないだ状態で、DroidWindow のホームの「ヘルパーを入れる」を押してください。", "Can’t paste because the helper app isn’t installed on the phone.\nWith the phone connected, press “Install helper app” on the DroidWindow Home tab.", "手机上未安装助手应用，无法粘贴。\n请在手机连接电脑时，点击 DroidWindow 主页上的“安装助手应用”。"));
        if (res is "no_focus" or "failed")
            return PasteOutcome.Balloon(L.T("PC で開いているアプリの入力欄を選んでから、もう一度 Ctrl+V を押してください。", "Click a text field in the app opened on the PC, then press Ctrl+V again.", "请先选中电脑上所打开应用的输入框，再按一次 Ctrl+V。"));
        return PasteOutcome.Dialog(L.T("貼り付けできませんでした。\n", "Couldn’t paste.\n", "无法粘贴。\n") + res);
    }

    internal static PasteOutcome ClassifyPasteImageShellResult(int code, string res)
    {
        if (code == 0 && res == "ok") return PasteOutcome.Ok;
        if (res == "no_helper")
            return PasteOutcome.Dialog(L.T("スマホのヘルパーが入っていないため画像を貼れません。\nPC とつないだ状態で、DroidWindow のホームの「ヘルパーを入れる」を押してください。", "Can’t paste images because the helper app isn’t installed on the phone.\nWith the phone connected, press “Install helper app” on the DroidWindow Home tab.", "手机上未安装助手应用，无法粘贴图片。\n请在手机连接电脑时，点击 DroidWindow 主页上的“安装助手应用”。"));
        if (res == "locked")
            return PasteOutcome.Balloon(L.T("スマホがロック中のため、画像は貼れません（Android の制限です。文字は貼れます）。スマホのロックを解除してから、もう一度 Ctrl+V を押してください。", "Images can’t be pasted while the phone is locked (an Android limitation; text still works). Unlock the phone, then press Ctrl+V again.", "手机锁定时无法粘贴图片（Android 的限制；文字可以粘贴）。请解锁手机后再按一次 Ctrl+V。"));
        if (res is "no_focus" or "failed")
            return PasteOutcome.Balloon(L.T("入力欄を選んでから、もう一度 Ctrl+V を押してください。", "Click a text field, then press Ctrl+V again.", "请先选中输入框，再按一次 Ctrl+V。"));
        return PasteOutcome.Dialog(L.T("画像を貼れませんでした。\n", "Couldn’t paste the image.\n", "无法粘贴图片。\n") + res);
    }

    static void Paste(string text, uint pid)
    {
        // スレッドプールで動くので、ここで例外を拾わないとトレイごと落ちる。
        // エラー表示（モーダルダイアログ・トレイ通知）は lock (_gate) の外で行い、閉じるまでほかの貼り付けや半角/全角を止めないようにする
        PasteOutcome outcome;
        try { outcome = PasteCore(text, pid); }
        catch (Exception e) { outcome = PasteOutcome.Dialog(L.T("貼り付けできませんでした。\n", "Couldn’t paste.\n", "无法粘贴。\n") + e.Message); }
        ReportPaste(L.T("貼り付けできませんでした", "Couldn’t paste", "无法粘贴"), outcome);
    }

    static PasteOutcome PasteCore(string text, uint pid)
    {
        // 長さは先に見る（知らせる間、ロックを持ったままにしない）
        if (Encoding.UTF8.GetByteCount(text.Replace("\r\n", "\n")) * 4 / 3 + 4 > MaxPasteBase64)
            return PasteOutcome.Balloon(L.T("文が長すぎて貼り付けできません（およそ 6,000 文字まで）。分けて貼り付けてください。", "The text is too long to paste (up to about 6,000 characters). Paste it in parts.", "文本太长，无法粘贴（最多约 6,000 个字符）。请分段粘贴。"));
        lock (_gate)
        {
            var cfg = Config.Load();
            var (serial, display) = Target(cfg, pid);
            if (serial == null) return PasteOutcome.Ok;
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));
            // 0.9.21 以降はヘルパー APK 内の ShellTool（app_process / UiAutomation）で入力欄へ直接書き込む
            var (code, res) = Helper.RunShellTool(cfg, serial, "paste", display.ToString(), b64);
            if (res != "no_shell_tool") return ClassifyPasteShellResult(code, res);
            // 旧ヘルパー（0.9.20 以下）へのフォールバック
            var (_, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "am", "broadcast",
                "-a", "jp.yuzuki17.droidwindow.PASTE", "-n", "jp.yuzuki17.droidwindow/.PasteReceiver", "--es", "b64", b64, "--ei", "display", display.ToString()]);
            if (o.Contains("result=2"))
                return PasteOutcome.Dialog(L.T("スマホのヘルパーの「ユーザー補助」がオフのため貼り付けできません。\nPC とつないだ状態で、DroidWindow のホームの「権限を付与」を押してください。", "Can’t paste because the helper app’s accessibility service is off.\nWith the phone connected, press “Grant permissions” on the DroidWindow Home tab.", "助手应用的无障碍服务已关闭，无法粘贴。\n请在手机连接电脑时，点击 DroidWindow 主页上的“授予权限”。"));
            if (o.Contains("result=1"))
                return PasteOutcome.Balloon(L.T("PC で開いているアプリの入力欄を選んでから、もう一度 Ctrl+V を押してください。", "Click a text field in the app opened on the PC, then press Ctrl+V again.", "请先选中电脑上所打开应用的输入框，再按一次 Ctrl+V。"));
            return PasteOutcome.Ok;
        }
    }

    /// クリップボードの画像を PNG にしてヘルパーに渡し、入力欄に貼り付けさせる。
    /// 画像は大きいことがあるので、引数ではなくファイルで送る（adb push → ヘルパーの ImageProvider に content write）
    static void PasteImage(uint pid, bool mirror = false)
    {
        // ThreadPool で動くので、ここで例外が漏れるとトレイ常駐ごと落ちる。必ず受け止めて表示する。
        // エラー表示（モーダルダイアログ・トレイ通知）は lock (_gate) の外で行い、閉じるまでほかの貼り付けや半角/全角を止めないようにする
        PasteOutcome outcome;
        try { lock (_gate) outcome = PasteImageCore(pid, mirror); }
        catch (Exception e) { outcome = PasteOutcome.Dialog(L.T("画像を貼れませんでした。\n", "Couldn’t paste the image.\n", "无法粘贴图片。\n") + e.Message); }
        ReportPaste(L.T("画像を貼れませんでした", "Couldn’t paste the image", "无法粘贴图片"), outcome);
    }

    static PasteOutcome PasteImageCore(uint pid, bool mirror = false)
    {
        var png = ClipboardImage.Read();
        if (png == null)
            // Ctrl+V を横取りしたので、何も起きないままにはしない
            return PasteOutcome.Balloon(L.T("この画像は貼れません（対応していない形式か、大きすぎます）。", "This image can’t be pasted (unsupported format or too large).", "无法粘贴此图片（格式不支持或文件过大）。"));
        var cfg = Config.Load();
        var (serial, display) = Target(cfg, pid);
        if (serial == null) return PasteOutcome.Ok;
        if (mirror) display = 0;
        // 名前は毎回変える（複数の PC が同時に同じスマホへ貼っても、取り違えたり消し合ったりしないように）
        var tag = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var name = $"incoming-{tag}.png";
        var tmp = Path.Combine(Path.GetTempPath(), $"droidwindow-paste-{tag}.png");
        try
        {
            File.WriteAllBytes(tmp, png);
            var remote = $"/data/local/tmp/droidwindow-paste-{tag}.png";
            var (_, push) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "push", tmp, remote], 60000);
            if (!push.Contains("pushed")) return PasteOutcome.Dialog(L.T("画像をスマホに送れませんでした。\n", "Couldn’t send the image to the phone.\n", "无法将图片发送到手机。\n") + push.Trim());
            // 書き込みに失敗したら貼り付けない（前に残った画像を貼らないため）。一時ファイルはどちらでも消す
            // 0.9.16 以前のヘルパーは incoming-<乱数>.png を受け付けないので、書けなければ従来の incoming.png に書き直す
            var (_, wout) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell",
                $"if content write --uri content://jp.yuzuki17.droidwindow.images/{name} < {remote}; then echo name={name}; " +
                $"elif content write --uri content://jp.yuzuki17.droidwindow.images/incoming.png < {remote}; then echo name=incoming.png; fi; rm -f {remote}"]);
            var writtenName = wout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("name=", StringComparison.Ordinal))?["name=".Length..];
            if (string.IsNullOrEmpty(writtenName))
            {
                if (wout.Contains("Could not find provider") || wout.Contains("Unknown authority") || wout.Contains("Unknown URI"))
                    return PasteOutcome.Dialog(L.T("画像を貼るには、スマホのヘルパーを新しくしてください（0.7.0 以降）。\nDroidWindow のホームの「ヘルパーを入れる」で更新できます。", "To paste images, update the helper app on the phone (0.7.0 or later).\nUse “Install helper app” on the DroidWindow Home tab.", "要粘贴图片，请更新手机上的助手应用（0.7.0 或更高）。\n可在 DroidWindow 主页中点击“安装助手应用”进行更新。"));
                return PasteOutcome.Dialog(L.T("画像を貼れませんでした。\n", "Couldn’t paste the image.\n", "无法粘贴图片。\n") + wout.Trim());
            }
            // 0.9.21 以降は ShellTool（app_process / IClipboard + UiAutomation）で貼る
            var (scode, sres) = Helper.RunShellTool(cfg, serial, "paste-image", display.ToString(), writtenName);
            if (sres != "no_shell_tool") return ClassifyPasteImageShellResult(scode, sres);
            // 旧ヘルパー（0.9.20 以下）へのフォールバック
            var (_, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell",
                $"am broadcast -a jp.yuzuki17.droidwindow.PASTE_IMAGE -n jp.yuzuki17.droidwindow/.PasteReceiver --es name {writtenName} --ei display {display}"]);
            if (o.Contains("result=0")) return PasteOutcome.Ok;
            if (o.Contains("result=2"))
                return PasteOutcome.Dialog(L.T("スマホのヘルパーの「ユーザー補助」がオフのため貼り付けできません。\nPC とつないだ状態で、DroidWindow のホームの「権限を付与」を押してください。", "Can’t paste because the helper app’s accessibility service is off.\nWith the phone connected, press “Grant permissions” on the DroidWindow Home tab.", "助手应用的无障碍服务已关闭，无法粘贴。\n请在手机连接电脑时，点击 DroidWindow 主页上的“授予权限”。"));
            if (o.Contains("result=3"))
                return PasteOutcome.Balloon(L.T("スマホがロック中のため、画像は貼れません（Android の制限です。文字は貼れます）。スマホのロックを解除してから、もう一度 Ctrl+V を押してください。", "Images can’t be pasted while the phone is locked (an Android limitation; text still works). Unlock the phone, then press Ctrl+V again.", "手机锁定时无法粘贴图片（Android 的限制；文字可以粘贴）。请解锁手机后再按一次 Ctrl+V。"));
            if (o.Contains("result=1"))
                return PasteOutcome.Balloon(L.T("入力欄を選んでから、もう一度 Ctrl+V を押してください。", "Click a text field, then press Ctrl+V again.", "请先选中输入框，再按一次 Ctrl+V。"));
            return PasteOutcome.Dialog(L.T("画像を貼れませんでした。\n", "Couldn’t paste the image.\n", "无法粘贴图片。\n") + o.Trim());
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
