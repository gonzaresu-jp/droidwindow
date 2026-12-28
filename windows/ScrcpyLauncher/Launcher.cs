using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

internal static unsafe partial class Launcher
{
    /// 最後に scrcpy を起動した端末（どの scrcpy のウィンドウか分からないときの、トレイのキー処理の送り先）
    public static string? LastSerial;

    /// トレイが開いた scrcpy のプロセスごとの情報（端末・仮想ディスプレイの番号・アプリのパッケージ・ウィンドウ）。
    /// 貼り付け・入力の切り替え・通知を開く先を、前面のウィンドウのもの（そのスマホの、その画面）にするため。
    /// 仮想ディスプレイの番号は分かるまで -1。パッケージが null ならスマホの画面そのまま（ミラーリング）
    public sealed class OpenWindow
    {
        public string Serial = "";
        public int Display = -1;
        public string? Package;
        public nint Hwnd;
    }
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<int, OpenWindow> Windows = new();

    /// トレイが開いた scrcpy のプロセスの起動時刻（PID が別のプロセスに使い回されたときに、取り違えて閉じないため）
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> _started = new();

    /// 起動処理中の app（パッケージまたはミラーリング）を見分ける印。連続で押されたときの二重起動を防ぎ、軽く知らせる
    sealed class LaunchLease : IDisposable
    {
        readonly string _key;
        readonly System.Threading.ManualResetEventSlim _done = new(false);
        public string Serial = "";
        public int Pid;
        public LaunchLease(string key) => _key = key;
        public void Complete(string serial, int pid) { Serial = serial; Pid = pid; _done.Set(); }
        public bool Wait(int ms) => _done.Wait(ms);
        public void Dispose()
        {
            lock (_launchGate) _launching.TryRemove(new KeyValuePair<string, LaunchLease>(_key, this));
            _done.Set();
        }
    }
    static readonly object _launchGate = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LaunchLease> _launching = new();

    /// 起動中のアプリの表示名（通知・フィードバック用）
    static string LaunchName(Config cfg, string? package, string? title) =>
        package == null ? L.T("スマホの画面", "Phone screen", "手机屏幕")
        : cfg.PinnedApps.FirstOrDefault(p => p.Package == package)?.Name ?? title ?? package;

    [StructLayout(LayoutKind.Sequential)]
    struct EnumState { public int Pid; public nint Found; }

    [UnmanagedCallersOnly]
    static int EnumWindowProc(nint h, nint l)
    {
        var st = (EnumState*)l;
        Win32.GetWindowThreadProcessId(h, out var pid);
        if (pid != (uint)st->Pid || !Win32.IsWindowVisible(h)) return 1;
        // 所有されていないトップレベルのウィンドウ（scrcpy のメインウィンドウ）だけ
        if (Win32.GetWindow(h, 4 /* GW_OWNER */) != 0) return 1;
        st->Found = h;
        return 0;
    }

    /// pid の scrcpy のトップレベルウィンドウを探す（無ければ 0）
    static nint FindScrcpyWindow(int pid)
    {
        var st = new EnumState { Pid = pid };
        Win32.EnumWindows(&EnumWindowProc, (nint)(&st));
        return st.Found;
    }

    /// 起動直後の scrcpy のウィンドウハンドルを覚えておく（前面に出すときにすぐ使うため。届かなくても Foreground で探し直す）
    static void WatchWindow(int pid) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try
        {
            for (int i = 0; i < 100; i++)
            {
                if (!Windows.TryGetValue(pid, out var w)) return;
                if (w.Hwnd == 0 || !Win32.IsWindow(w.Hwnd)) w.Hwnd = FindScrcpyWindow(pid);
                if (w.Hwnd != 0 && w.Display >= 0) return;
                Thread.Sleep(100);
            }
        }
        catch (Exception) { }
    });

    /// scrcpy のウィンドウを前面に出す（最小化されていれば元に戻す）。pid がトレイの開いた scrcpy でなければ false
    public static bool Foreground(int pid)
    {
        if (!Windows.TryGetValue(pid, out var w)) return false;
        using var p = OurProcess(pid);
        if (p == null) { Forget(pid); return false; }
        var hwnd = w.Hwnd;
        if (hwnd == 0 || !Win32.IsWindow(hwnd))
        {
            hwnd = FindScrcpyWindow(pid);
            if (hwnd == 0)
            {
                try { p.Refresh(); hwnd = p.MainWindowHandle; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
            }
            w.Hwnd = hwnd;
        }
        if (hwnd == 0 || !Win32.IsWindow(hwnd)) return false;
        if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, 9 /* SW_RESTORE */);
        else Win32.ShowWindow(hwnd, 5 /* SW_SHOW */);
        if (!Win32.SetForegroundWindow(hwnd))
        {
            // 前面の権利が無いとき（別のプロセスが前面のとき）は、前面のスレッドに一時的に入力をつないで頼む
            var fg = Win32.GetForegroundWindow();
            uint cur = Win32.GetCurrentThreadId();
            uint fgTid = fg != 0 ? Win32.GetWindowThreadProcessId(fg, out _) : 0;
            bool attached = fgTid != 0 && fgTid != cur && Win32.AttachThreadInput(cur, fgTid, true);
            try { Win32.BringWindowToTop(hwnd); Win32.SetForegroundWindow(hwnd); }
            finally { if (attached) Win32.AttachThreadInput(cur, fgTid, false); }
        }
        return true;
    }

    /// 同じ端末・同じアプリの既存ウィンドウがあれば前面に出す。あれば true（Opened も埋める）
    static bool ForegroundExisting(string serial, string? package, Opened? opened)
    {
        foreach (var (pid, w) in Windows)
        {
            if (w.Serial != serial || w.Package != package) continue;
            using var p = OurProcess(pid);
            if (p == null) { Forget(pid); continue; }
            Foreground(pid);
            if (opened != null) { opened.Serial = serial; opened.Pid = pid; }
            return true;
        }
        return false;
    }

    /// 終わった scrcpy を一覧から外す（Exited と Session.Watch の両方から呼ぶ）
    public static void Forget(int pid)
    {
        Windows.TryRemove(pid, out _);
        _started.TryRemove(pid, out _);
        KeyHook.UnmarkMirror(pid);
    }

    /// pid が、トレイが開いてまだ動いている scrcpy ならそのプロセス（使い終わったら Dispose）。違えば null
    public static Process? OurProcess(int pid)
    {
        Process? p = null;
        try
        {
            p = Process.GetProcessById(pid);
            // 起動時刻を覚えられなかったときは、名前だけで確かめる
            if (p.ProcessName.Equals("scrcpy", StringComparison.OrdinalIgnoreCase)
                && (!_started.TryGetValue(pid, out var at) || p.StartTime == at)) { var r = p; p = null; return r; }
            return null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
        finally { p?.Dispose(); }
    }

    /// 開いた結果（通知から開くときに、どの端末のどの画面に開いたかを知るため）
    public sealed class Opened { public string? Serial; public int Pid; }

    /// pid の scrcpy の仮想ディスプレイの番号。分かるまで最大 wait ミリ秒待つ。分からなければ -1
    public static int DisplayOf(int pid, int wait = 0)
    {
        for (var until = Environment.TickCount64 + wait; ; Thread.Sleep(100))
        {
            if (Windows.TryGetValue(pid, out var w) && w.Display >= 0) return w.Display;
            if (Environment.TickCount64 >= until) return -1;
        }
    }

    /// 接続先を解決して scrcpy を起動する。package が null ならミラーリング
    /// title: 選んでいないアプリのウィンドウの題名（通知から開くときのアプリ名）。無ければパッケージ名
    /// record が true なら録画もする（「ビデオ\DroidWindow」に保存。ウィンドウを閉じると書き終わる）
    /// target: この端末で開く（通知を押したとき・開き直すとき。つながっていなければ見つかりませんにする）
    public static int Launch(Config cfg, string? package, bool record = false, string? title = null, bool waitReconnect = true, string? target = null, Opened? opened = null)
    {
        // パッケージ名は scrcpy・adb shell の引数とアイコンのファイル名に入る。どこから来ても（設定ファイルを手で書き換えたなど）形を確かめる
        if (package != null && !Helper.ValidPackage(package))
        {
            Tools.Error(L.T($"アプリのパッケージ名が正しくありません: {package}", $"Invalid app package name: {package}", $"应用包名无效：{package}"), diag: false);
            return 1;
        }
        // target は、Wi-Fi のポートが変わって別の名前でつなぎ直していても、同じスマホを探す（Channel.OnlineSerialOf）
        // Store 版の体験期間が終わっていたら開かない（買ったばかりかもしれないので、Store に聞き直してから）。
        // Session の開き直し（waitReconnect: false）では案内を出さない（つなぎ直すたびに出ないように）
        if (License.Current().Kind == License.Kind.Expired && License.Current(fresh: true).Kind == License.Kind.Expired)
        {
            if (waitReconnect) License.ShowExpired();
            // Session の開き直しでは、「つなぎ直しています」のあと何も出ないと分からないので、トレイの通知で知らせる
            else if (Tray.InTray) Tray.Balloon(L.T("体験期間が終わりました", "Your trial has ended", "试用期已结束"),
                L.T("購入すると、また開けます。", "Buy DroidWindow to open it again.", "购买后即可再次打开。"), License.OpenStore);
            return 1;
        }
        string? Find() => target != null ? Channel.OnlineSerialOf(cfg, target, loneFallback: false) : Connector.Resolve(cfg);
        var serial = Find();
        // トレイが「つなぎ直しています」「探しています」の途中（スマホ側の adb が再起動してポートが変わった直後・起動直後）なら、
        // 少し待って探し直す。つながっていないと分かっているとき・トレイの外（知らせを出せない）・Session の開き直しでは待たない
        bool wait = waitReconnect && Tray.InTray && TrayStatus.Current is TrayStatus.State.Reconnecting or TrayStatus.State.Checking;
        if (serial == null && wait)
            Tray.Balloon(L.T("スマホを探しています…", "Looking for your phone…", "正在查找手机…"),
                L.T("見つかりしだい開きます（最大 15 秒）。", "It will open as soon as the phone is found (up to 15 seconds).", "找到手机后即会打开（最多 15 秒）。"), null);
        for (var until = DateTime.UtcNow.AddSeconds(15); serial == null && wait && DateTime.UtcNow < until;)
        {
            Thread.Sleep(2000);
            if (target != null) Connector.Resolve(cfg, useFallback: false, deadline: until); // つなぎ直しを待つ間、新しいポートを探す
            serial = target != null ? Find() : Connector.Resolve(cfg, useFallback: false, deadline: until);
        }
        if (serial == null)
        {
            // 切ったスマホがあれば、つなぎ直し方も出す
            var paused = cfg.PausedPhones.Count > 0
                ? L.T("\n\n「切る」で切ったスマホは、ホームの「スマホ…」から「つなぐ」を選ぶと、また使えます。", "\n\nTo use a phone you disconnected, choose “Connect” under “Phones…” on the Home tab.", "\n\n已断开的手机，可在主页的“手机…”中选择“连接”后再次使用。")
                : "";
            Tools.Error(L.T("スマホが見つかりません。\n・USB で繋ぐ、または\n・スマホのワイヤレスデバッグをオンにして同じ Wi-Fi に接続（初回はペアリングが必要）\nしてから、もう一度開いてください。", "Phone not found.\nEither:\n• connect it by USB, or\n• turn on Wireless debugging on the phone and join the same Wi-Fi (pairing needed the first time)\nthen open it again.", "找不到手机。\n请先：\n・用 USB 连接，或\n・在手机上开启无线调试并连接同一 Wi-Fi（首次需要配对）\n然后再打开一次。") + paused);
            return 1;
        }
        // すでに同じスマホ・同じアプリ（ミラーリングも含む）のウィンドウが開いていれば、新しく開かずに前面に出す。
        // 録画は別のファイルに録りたいので、開いてあっても新しく開く
        if (!record && ForegroundExisting(serial, package, opened)) return 0;
        // 起動処理中（端末を起こす・scrcpy がウィンドウを出すまで）に続けて押されたら、二重に起動しない。
        // 軽く知らせて、先の起動が終わったら既存のウィンドウを前面に出す
        string launchKey = serial + "\t" + (package ?? "") + "\t" + (record ? "r" : "n");
        LaunchLease? busy, lease = null;
        lock (_launchGate)
        {
            if (!_launching.TryGetValue(launchKey, out busy)) _launching[launchKey] = lease = new LaunchLease(launchKey);
        }
        if (lease == null)
        {
            var name = LaunchName(cfg, package, title);
            if (Tray.InTray)
                Tray.Balloon(L.T("開いています…", "Opening…", "正在打开…"),
                    L.T($"「{name}」を開いています。しばらくお待ちください。", $"Opening “{name}”. Please wait a moment.", $"正在打开“{name}”，请稍候。"), null, diag: false);
            bool done = busy!.Wait(15000);
            if (!record)
            {
                if (!done || busy.Pid == 0) return 1;
                if (!ForegroundExisting(serial, package, opened) && opened != null) { opened.Serial = busy.Serial != "" ? busy.Serial : serial; opened.Pid = busy.Pid; }
            }
            return 0;
        }
        using var held = lease;
        LastSerial = serial;
        Tray.EnsureRunning(); // Ctrl+V / 半角全角の処理はトレイが行う
        bool wasAsleep = WakeIfAsleep(cfg, serial);
        // Android 12 以前は、ロック中は仮想ディスプレイにアプリを出せず、ロック画面の時計が映る
        // （scrcpy がロック中でも表示する指定を付けられるのは Android 13 以降。XQ-BT44 / Android 12 で実測）。
        // そのときはスマホの画面を消さず、ロックの解除を頼む。解除すればそのまま PC の窓にアプリが出る
        bool lockedOld = package != null && IsLockedOldAndroid(cfg, serial);
        if (lockedOld)
            Tray.Balloon(L.T("スマホのロックを解除してください", "Unlock your phone", "请解锁手机"),
                L.T("Android 12 以前のスマホでは、ロック中はアプリを PC に表示できません。スマホのロックを解除すると表示されます。",
                    "On Android 12 and earlier, apps can’t be shown on the PC while the phone is locked. Unlock the phone and the app will appear.",
                    "在 Android 12 及更早版本上，手机锁定时无法在电脑上显示应用。解锁手机后即可显示。"), null);
        // ヘルパー 0.6.0 以降なら、アプリ使用中の電源の扱いはヘルパーに任せる
        // （スマホを本当には寝かせず、本体の画面は --turn-screen-off で消す。PC 側は止まらない。
        // 0.9.18 からは黒い覆いを使わず、0.9.21 からはユーザー補助も使わない）
        string? helperVersion = null;
        bool helperPower = package != null && Helper.HandlesPower(cfg, serial, out helperVersion);
        bool mirrorHelper = package == null && Helper.IsInstalled(cfg, serial);
        // ヘルパーが同梱の版より古ければ、トレイに知らせる。更新はトレイがつながったときに行う
        // （ここで更新すると、ウィンドウが開くまで待たせるうえ、別のプロセスの更新と重なるため。今は使用中なのでトレイは通知だけ出す）
        if (Helper.IsOutdated(helperVersion)) Tray.NotifyHelperUpdate();
        // 0.9.18 以降のヘルパーは黒い覆いを使わない。本体の画面は、PC でアプリを開いている間ずっと --turn-screen-off で消す
        // （点いていたスマホも消す。覆いが無いので、点いたままにするとスリープもロックもできず、減光で点き続けるため）。
        // 0.9.17 以前のヘルパーは、更新されるまで今までどおり（消えていたときだけ消し、覆いを掛ける）
        bool noCover = helperPower && Version.TryParse(helperVersion, out var hv) && hv >= new Version(0, 9, 18);
        bool screenOff = cfg.KeepPhoneScreenOff && !lockedOld && (wasAsleep || noCover);
        var a = new List<string> { "-s", serial };
        // 放置するとスマホがタイムアウトでスリープし、仮想ディスプレイの描画が止まる。
        // ヘルパーに任せないときは、scrcpy 使用中はタイムアウトを延長する（終了時に元の値へ戻る）。
        // 任せるときは延長しない（スマホを手で使っているときは普段どおりのタイムアウトで消えて見えるように）
        if (!helperPower) a.Add("--screen-off-timeout=" + cfg.ScreenOffTimeoutSeconds);
        // 既定は uhid: 物理キーボードとして送り、日本語変換はスマホ側の IME が行う。
        // PC の IME で確定した文字を送る sdk 方式は日本語が届かなかった（Xperia / Android 17 で実測）
        a.Add("--keyboard=" + (cfg.Keyboard == "" ? "uhid" : cfg.Keyboard));
        if (cfg.Keyboard == "sdk") a.Add("--prefer-text");
        a.AddRange(cfg.ScrcpyArgs);
        if (package != null)
        {
            var size = cfg.PinnedApps.FirstOrDefault(p => p.Package == package)?.Size ?? "";
            a.Add(size == "" ? "--new-display" : "--new-display=" + size);
            a.Add("--start-app=" + package);
            // 仮想ディスプレイ下部の Android ナビゲーションバーを出さない（戻る = 右クリック / Alt+B、ホーム = Alt+H）
            if (!cfg.ShowNavigationBar) a.Add("--no-vd-system-decorations");
            // スマホ側 IME の変換候補を PC のウィンドウ内に出す
            a.Add("--display-ime-policy=local");
            var pinned = cfg.PinnedApps.FirstOrDefault(p => p.Package == package);
            a.Add("--window-title=" + (pinned?.Name ?? title ?? package));
            a.AddRange(WindowMemory.Args(cfg, pinned)); // 前回の位置と大きさ
            if (screenOff)
            {
                // 本体パネルだけ消す（仮想ディスプレイの描画は続く。Xperia / Android 17 で実測）。
                // スリープしないようにするのはヘルパー（またはヘルパーが無いときの --screen-off-timeout）。
                // 消えていたスマホは、PC のウィンドウを閉じたら元どおりスリープさせる。点いていたスマホは、閉じると scrcpy が点け直す
                a.Add("--turn-screen-off");
                // 閉じたら画面を消すのは、0.9.17 以降のヘルパーに任せる（どの PC も使い終わったときに消す。
                // scrcpy の --power-off-on-close は、ほかの PC が同じスマホを使っている最中でも画面を消す・覆いを反転させる）
                if (!SleepByHelper(helperPower, helperVersion)) a.Add("--power-off-on-close");
            }
            a.AddRange(cfg.AppArgs);
        }
        string? recordPath = null;
        if (record)
        {
            var name = package == null ? L.T("スマホ", "Phone", "手机") : cfg.PinnedApps.FirstOrDefault(p => p.Package == package)?.Name ?? package;
            recordPath = Capture.RecordPath(name);
            a.Add("--record=" + recordPath);
            Tray.Balloon(L.T("録画しています", "Recording", "正在录屏"), L.T($"「{name}」のウィンドウを閉じると、「ビデオ」の DroidWindow フォルダーに保存します。", $"Close the “{name}” window to save the video to the DroidWindow folder in Videos.", $"关闭“{name}”窗口后，录像将保存到“视频”中的 DroidWindow 文件夹。"), null, diag: false);
        }
        // 音は圧縮せずに送る（scrcpy の既定の Opus は、無音でもスマホで圧縮し続けて CPU 1 コアの約 27% を使う。
        // raw なら約 3%（Xperia / Android 17、止まった画面で実測）。通信は約 1.5 Mbps 増える）。
        // 録画は raw を入れられないので既定のまま。利用者が scrcpy の引数で音を指定していればそれに従う
        // --audio-codec= と --audio-codec-options、--audio-bit-rate（raw では効かない）、引数で直接渡した録画（--record / -r）も見る
        if (!record && !a.Any(x => x.StartsWith("--audio-") || x is "--no-audio" or "-r" || x.StartsWith("--record")))
            a.Add("--audio-codec=raw");
        var psi = new ProcessStartInfo(Tools.Scrcpy(cfg))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Tools.ScrcpyDir(cfg),
        };
        foreach (var x in a) psi.ArgumentList.Add(x);
        // ウィンドウとタスクバーのアイコンを、scrcpy のものではなくスマホのアプリのアイコンにする（用意できなくても開く）
        try
        {
            if (package != null && Helper.IconDirFor(cfg, serial, package) is { } icons)
                psi.Environment["SCRCPY_ICON_DIR"] = icons;
        }
        catch (Exception e) { Diag.Note("app icon: " + e.GetType().Name); }
        // トレイで開くときは scrcpy の出力の終わりの数行を取っておき、開けなかったときに理由を出す（Session）。
        // トレイの外では誰も読まないので、つながない（読まないと scrcpy が出力で止まる）
        Queue<string>? tail = Tray.InTray ? new() : null;
        if (tail != null)
        {
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = System.Text.Encoding.UTF8;
        }
        var proc = Process.Start(psi); // ランチャー自身は scrcpy の終了を待たない
        if (proc != null && tail != null)
        {
            int pid = proc.Id;
            try { _started[pid] = proc.StartTime; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            Windows[pid] = new OpenWindow { Serial = serial, Display = package == null ? 0 : -1, Package = package };
            lease.Complete(serial, pid);
            WatchWindow(pid);
            // そのままの画面では、文字の貼り付けは scrcpy に任せ、画像のみヘルパー導入時なら display=0 宛てに貼る（KeyHook）
            bool mirror = package == null;
            if (mirror) KeyHook.MarkMirror(pid, mirrorHelper);
            // 終わったら外す。Exited は EnableRaisingEvents より前に付ける（すぐ終わったときに取りこぼさないように）。
            // Session.Watch も終わったときに外す（こちらが届かなくても残らないように）
            proc.Exited += (_, _) => Forget(pid);
            proc.EnableRaisingEvents = true;
            DataReceivedEventHandler keep = (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                // scrcpy は作った仮想ディスプレイの番号を出す（例 "[server] INFO: New display: 1080x2400/420 (id=115)"）。
                // 終わって外したあとに遅れて届いた行で、登録し直さない（まだあるときだけ書き換える）
                if (NewDisplay().Match(e.Data) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var id)
                    && Windows.TryGetValue(pid, out var cur))
                    cur.Display = id;
                lock (tail) { tail.Enqueue(e.Data); while (tail.Count > 12) tail.Dequeue(); }
            };
            proc.OutputDataReceived += keep;
            proc.ErrorDataReceived += keep;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            if (proc.HasExited) Forget(pid);
        }
        // トレイで開いたときは、トレイが見守る（スマホとの通り道・切れたときのつなぎ直し）
        if (opened != null) { opened.Serial = serial; opened.Pid = proc?.Id ?? 0; }
        if (proc != null && Tray.InTray) Session.Track(cfg, serial, package, record, proc, tail, recordPath);
        else proc?.Dispose();
        // ロック画面中は Android が約 10 秒でスリープさせ描画が止まる。Android ヘルパーに使用中だけ起こしておいてもらう。
        // ヘルパーは scrcpy の仮想ディスプレイが消えたら自分で止まる。未インストールなら何もしない
        if (package != null)
        {
            Thread.Sleep(3000); // 仮想ディスプレイができるのを待つ
            Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "am", "start-foreground-service",
                "-n", "jp.yuzuki17.droidwindow/.KeepAwakeService",
                "--ez", "blank", !noCover && wasAsleep && cfg.KeepPhoneScreenOff && !lockedOld ? "true" : "false", // 0.9.18 以降は読まない
                "--ez", "sleepOnEnd", wasAsleep && cfg.KeepPhoneScreenOff && !lockedOld && SleepByHelper(helperPower, helperVersion) ? "true" : "false"]);
        }
        return 0;
    }

    static bool SleepByHelper(bool helperPower, string? version) =>
        helperPower && Version.TryParse(version, out var v) && v >= new Version(0, 9, 17);

    /// Android 12 以前（API 32 以下）で、ロック画面が出ているか
    static bool IsLockedOldAndroid(Config cfg, string serial)
    {
        // adb の呼び出しは 1 回。13 以降は版を読むだけで終わる。dumpsys window は大きいのでスマホ側で絞る
        // （XQ-BT44 / Android 12 で 0.1 秒。ロック中は "isKeyguardShowing=true" が出る）
        var (_, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell",
            "s=$(getprop ro.build.version.sdk); echo sdk=$s; [ \"$s\" -lt 33 ] && dumpsys window | grep -m1 -o 'isKeyguardShowing=[a-z]*'"], 5000);
        return o.Contains("isKeyguardShowing=true");
    }

    /// スマホがスリープ中だと仮想ディスプレイが描画されず、PC 側のウィンドウが出ない（Xperia / Android 17 で実測）。
    /// 起動前に起こす。ロック画面は解除しないが、Android 13 以降なら scrcpy の仮想ディスプレイはロック中でも表示される。
    /// 返り値: スリープしていたら true
    static bool WakeIfAsleep(Config cfg, string serial)
    {
        var (_, power) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "dumpsys", "power"]);
        if (power.Contains("mWakefulness=Awake")) return false;
        Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "input", "keyevent", "KEYCODE_WAKEUP"]);
        Thread.Sleep(500);
        return true;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"New display: .*\(id=(\d+)\)")]
    private static partial System.Text.RegularExpressions.Regex NewDisplay();
}
