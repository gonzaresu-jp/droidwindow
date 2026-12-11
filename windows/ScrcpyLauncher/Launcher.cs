using System.Diagnostics;

namespace ScrcpyLauncher;

internal static class Launcher
{
    /// 最後に scrcpy を起動した端末（トレイのキー処理が送り先に使う）
    public static string? LastSerial;

    /// 接続先を解決して scrcpy を起動する。package が null ならミラーリング
    /// title: 選んでいないアプリのウィンドウの題名（通知から開くときのアプリ名）。無ければパッケージ名
    /// record が true なら録画もする（「ビデオ\scrcpy-launcher」に保存。ウィンドウを閉じると書き終わる）
    public static int Launch(Config cfg, string? package, bool record = false, string? title = null)
    {
        var serial = Connector.Resolve(cfg);
        if (serial == null)
        {
            Tools.Error(L.T("スマホが見つかりません。\n・USB で繋ぐ、または\n・スマホのワイヤレスデバッグをオンにして同じ Wi-Fi に接続（初回はペアリングが必要）\nしてから、もう一度開いてください。", "Phone not found.\nEither:\n• connect it by USB, or\n• turn on Wireless debugging on the phone and join the same Wi-Fi (pairing needed the first time)\nthen open it again.", "找不到手机。\n请先：\n・用 USB 连接，或\n・在手机上开启无线调试并连接同一 Wi-Fi（首次需要配对）\n然后再打开一次。"));
            return 1;
        }
        LastSerial = serial;
        Tray.EnsureRunning(); // Ctrl+V / 半角全角の処理はトレイが行う
        bool wasAsleep = WakeIfAsleep(cfg, serial);
        // ヘルパー 0.6.0 以降＋ユーザー補助オンなら、アプリ使用中の電源の扱いはヘルパーに任せる
        // （スマホを本当には寝かせず、「画面オフ」は黒い覆いで見せる。PC 側は止まらない）
        string? helperVersion = null;
        bool helperPower = package != null && Helper.HandlesPower(cfg, serial, out helperVersion);
        // ヘルパーが同梱の版より古ければ、トレイに知らせる。更新はトレイがつながったときに行う
        // （ここで更新すると、ウィンドウが開くまで待たせるうえ、別のプロセスの更新と重なるため。今は使用中なのでトレイは通知だけ出す）
        if (Helper.IsOutdated(helperVersion)) Tray.NotifyHelperUpdate();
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
            if (wasAsleep && cfg.KeepPhoneScreenOff)
            {
                // スマホの画面が消えていたなら、消えたまま PC で使う（Xperia / Android 17 で実測）:
                //  - 本体パネルだけ消す（仮想ディスプレイの描画は続く）
                //  - 使っている間にタイムアウトでスリープして止まらないよう延長（scrcpy 終了時に元の値へ戻る）
                //  - PC のウィンドウを閉じたら元どおりスリープさせる
                a.Add("--turn-screen-off");
                a.Add("--power-off-on-close");
            }
            a.AddRange(cfg.AppArgs);
        }
        if (record)
        {
            var name = package == null ? L.T("スマホ", "Phone", "手机") : cfg.PinnedApps.FirstOrDefault(p => p.Package == package)?.Name ?? package;
            a.Add("--record=" + Capture.RecordPath(name));
            Tray.Balloon(L.T("録画しています", "Recording", "正在录屏"), L.T($"「{name}」のウィンドウを閉じると、「ビデオ」の scrcpy-launcher フォルダーに保存します。", $"Close the “{name}” window to save the video to the scrcpy-launcher folder in Videos.", $"关闭“{name}”窗口后，录像将保存到“视频”中的 scrcpy-launcher 文件夹。"), null);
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
        // ウィンドウとタスクバーのアイコンを、scrcpy のものではなくスマホのアプリのアイコンにする
        if (package != null && Helper.IconDirFor(cfg, serial, package) is { } icons)
            psi.Environment["SCRCPY_ICON_DIR"] = icons;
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
            DataReceivedEventHandler keep = (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                lock (tail) { tail.Enqueue(e.Data); while (tail.Count > 12) tail.Dequeue(); }
            };
            proc.OutputDataReceived += keep;
            proc.ErrorDataReceived += keep;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        if (proc != null && package == null && Tray.InTray)
        {
            // そのままの画面では、文字の貼り付けを scrcpy に任せる（KeyHook）。閉じたら外す
            int mirrorPid = proc.Id;
            KeyHook.MarkMirror(mirrorPid);
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) => KeyHook.UnmarkMirror(mirrorPid);
        }
        // トレイで開いたときは、トレイが見守る（スマホとの通り道・切れたときのつなぎ直し）
        if (proc != null && Tray.InTray) Session.Track(cfg, serial, package, record, proc, tail);
        else proc?.Dispose();
        // ロック画面中は Android が約 10 秒でスリープさせ描画が止まる。Android ヘルパーに使用中だけ起こしておいてもらう。
        // ヘルパーは scrcpy の仮想ディスプレイが消えたら自分で止まる。未インストールなら何もしない
        if (package != null)
        {
            Thread.Sleep(3000); // 仮想ディスプレイができるのを待つ
            Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "am", "start-foreground-service",
                "-n", "jp.yuzuki17.droidwindow/.KeepAwakeService",
                "--ez", "blank", wasAsleep && cfg.KeepPhoneScreenOff ? "true" : "false"]);
        }
        return 0;
    }

    /// スマホがスリープ中だと仮想ディスプレイが描画されず、PC 側のウィンドウが出ない（Xperia / Android 17 で実測）。
    /// 起動前に起こす。ロック画面は解除しないが、scrcpy の仮想ディスプレイはロック中でも表示される。
    /// 返り値: スリープしていたら true
    static bool WakeIfAsleep(Config cfg, string serial)
    {
        var (_, power) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "dumpsys", "power"]);
        if (power.Contains("mWakefulness=Awake")) return false;
        Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "input", "keyevent", "KEYCODE_WAKEUP"]);
        Thread.Sleep(500);
        return true;
    }
}
