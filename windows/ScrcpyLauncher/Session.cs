using System.Diagnostics;

namespace ScrcpyLauncher;

/// トレイで開いた scrcpy を見守る（トレイのプロセスだけ）。
///  - スマホとの通り道（Channel）を作る
///  - 接続が切れて scrcpy が終わったら（終了コード 2）、つなぎ直して同じものを開き直す（設定でオフにできる）
/// scrcpy の終了を待つだけで、ポーリングはしない。つなぎ直すときだけ、最大 1 分のあいだ 5 秒おきに試す
internal static class Session
{
    /// scrcpy の終了コード: 0 = 閉じた、1 = 失敗、2 = 端末との接続が切れた（scrcpy の SCRCPY_EXIT_DISCONNECTED）
    const int ExitFailed = 1, ExitDisconnected = 2;

    /// scrcpy の出力の終わりから、いちばん後の「ERROR:」の行を理由として取り出す（通知に入るよう短くする）
    static string Reason(Queue<string>? tail)
    {
        if (tail == null) return "";
        string line;
        lock (tail) line = tail.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal)) ?? "";
        if (line == "") return "";
        line = line["ERROR:".Length..].Trim();
        return line.Length > 180 ? line[..180] + "…" : line;
    }
    static readonly TimeSpan RetryFor = TimeSpan.FromSeconds(60), RetryEvery = TimeSpan.FromSeconds(5);
    /// 開いてからこれより短い時間で切れたときは、つなぎ直さない（開いてはすぐ切れる、を繰り返さないため）
    static readonly TimeSpan MinUptime = TimeSpan.FromSeconds(30);

    /// 終わるまで待つので、スレッドプールではなく専用のスレッドで見守る
    public static void Track(Config cfg, string serial, string? package, bool record, Process p, Queue<string>? tail = null, string? recordPath = null) =>
        new Thread(() =>
        {
            try { Channel.Connect(cfg, serial); }
            catch (Exception) { /* 通り道が無くても、アプリは使える */ }
            try { Watch(serial, package, record, p, tail, recordPath); }
            catch (Exception e) { Tools.Error(e.Message); }
        }) { IsBackground = true, Name = "session" }.Start();

    static void Watch(string serial, string? package, bool record, Process p, Queue<string>? tail, string? recordPath)
    {
        using (p)
        {
            int pid = p.Id;
            // 引数なしの WaitForExit は出力を読み終えるまで待つ。scrcpy が起こした adb のサーバーが出力の口を受け継ぐと
            // いつまでも読み終わらないので、終わったかだけを見て、出力は少しだけ待つ
            try { while (!p.WaitForExit(1000)) { } }
            finally
            {
                // 終わったら（見守りが例外で止まっても）、トレイが開いたウィンドウの一覧から必ず外す（Exited が届かなかったときも残さない）
                Launcher.Forget(pid);
            }
            if (tail != null) Thread.Sleep(300);
            // 出力を読むのをやめる（adb のサーバーが出力の口を受け継いでいても、読み続けない）
            try { p.CancelOutputRead(); p.CancelErrorRead(); } catch (InvalidOperationException) { }
            if (p.ExitCode is ExitFailed or ExitDisconnected)
            {
                string[] last = [];
                if (tail != null) lock (tail) last = tail.ToArray();
                Diag.NoteLines($"scrcpy exited {p.ExitCode} ({(package == null ? "mirror" : "app")}, after {(int)(p.ExitTime - p.StartTime).TotalSeconds}s)",
                    Diag.Scrub(last, serial, package));
            }
            if (p.ExitCode == ExitFailed && Reason(tail) is { Length: > 0 } why)
            {
                // 起動に失敗した（スマホが Android の対応外・仮想ディスプレイを作れない・アプリが無いなど）。何も出さずに終わらない。
                // ERROR の行が無いとき（つないでいる途中で閉じた・ケーブルを抜いた）は、利用者がしたことなので知らせない
                Tray.Balloon(L.T("アプリを開けませんでした", "Couldn’t open the app", "无法打开应用"), why, null, diag: false); // 理由は上で伏せて残した
                return;
            }
            if (p.ExitCode != ExitDisconnected)
            {
                // 通常終了（閉じた）: 0.9.21 以降のヘルパーはユーザー補助を持たないため、
                // ほかの仮想ディスプレイが無く画面を消すべきときだけ PC から KEYCODE_SLEEP を送る
                if (p.ExitCode == 0 && package != null)
                {
                    try { Helper.SessionEnd(Config.Load(), serial); } catch (Exception) { }
                }
                // 録画はウィンドウを閉じたときに MP4 が書き終わる。0 バイトでないファイルが保存できていれば、クリックで Explorer の選択表示を開けるようにする
                if (p.ExitCode == 0 && record && IsRecordedFile(recordPath))
                {
                    var path = recordPath!;
                    Tray.Balloon(L.T("録画を保存しました", "Recording saved", "录屏已保存"),
                        L.T($"{path}\nここをクリックすると、保存した場所を開きます。", $"{path}\nClick here to show the saved file.", $"{path}\n点击此处可在文件夹中显示保存的文件。"),
                        () => Capture.ShowInFolder(path), diag: false);
                }
                return;
            }
            if (p.ExitTime - p.StartTime < MinUptime)
            {
                Tray.Balloon(L.T("スマホとの接続が切れました", "Lost connection to the phone", "与手机的连接已断开"), L.T("開いてすぐに切れたので、つなぎ直しはしません。もう一度開いてください。", "It disconnected right after opening, so it won’t reconnect. Please open it again.", "打开后立即断开，因此不会重新连接。请再打开一次。"), null);
                return;
            }
        }
        var cfg = Config.Load();
        if (!cfg.AutoReconnect) return;
        if (Phones.IsPaused(cfg, serial)) return; // 利用者が「切る」で切った
        Tray.Balloon(L.T("スマホとの接続が切れました", "Lost connection to the phone", "与手机的连接已断开"), L.T("つなぎ直しています（最大 1 分）…", "Reconnecting (up to 1 minute)…", "正在重新连接（最多 1 分钟）…"), null);
        var until = DateTime.UtcNow + RetryFor;
        while (DateTime.UtcNow < until)
        {
            Thread.Sleep(RetryEvery);
            cfg = Config.Load(); // つなぎ直している間に「切る」を押されたら、やめる
            if (Phones.IsPaused(cfg, serial)) return;
            // 開いていたのと同じスマホで開き直す（ほかのスマホがつながっていても、そちらで開かない。Wi-Fi のポートが変わっても同じスマホを探す）
            var again = Channel.OnlineSerialOf(cfg, serial);
            if (again == null)
            {
                // 見つからなければ、そのスマホ（製造番号）を同じ Wi-Fi（mDNS）で探してつなぐ。Connector.Resolve は、ほかのスマホが
                // つながっているとそれを返して探しに行かないので、それだけでは、ポートが変わったこのスマホにつなぎ直せない
                var hw = Channel.KnownHardware(serial);
                if (hw != null && (cfg.CurrentPhone == "" || cfg.CurrentPhone == hw)) Connector.ConnectPhone(cfg, hw);
                else Connector.Resolve(cfg);
                again = Channel.OnlineSerialOf(cfg, serial);
            }
            if (again == null) continue;
            // 開き直した分も、また見守る（ここで待ったので、中では待たない）。録画は新しいファイルになる
            Launcher.Launch(Config.Load(), package, record, waitReconnect: false, target: again);
            return;
        }
        Tray.Balloon(L.T("スマホにつなぎ直せませんでした", "Couldn’t reconnect to the phone", "无法重新连接手机"), L.T("スマホの Wi-Fi やケーブルを確かめて、もう一度開いてください。", "Check the phone’s Wi-Fi or cable, then open it again.", "请检查手机的 Wi-Fi 或数据线，然后再打开一次。"), null);
    }

    /// 録画ファイルが存在し、0 バイトより大きいか（フレーム到達前に閉じた空ファイルを除外するため）
    internal static bool IsRecordedFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try { var fi = new FileInfo(path); return fi.Exists && fi.Length > 0; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
