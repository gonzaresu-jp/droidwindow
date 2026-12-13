using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// スマホ側ヘルパー（jp.yuzuki17.droidwindow）とのやりとり。すべて必要なときだけ adb で 1 回呼ぶ（常駐・ポーリングなし）
internal static partial class Helper
{
    public const string Package = "jp.yuzuki17.droidwindow";
    /// 2026-12-11 より前のヘルパーのパッケージ名。入っていれば、新しい名前のヘルパーを入れたあとに消す（別のアプリとして残るため）
    public const string OldPackage = "jp.gonzaresu.scrcpyhelper";
    /// PC 版・ヘルパーの配布場所（両方の案内画面に出す）
    public const string DownloadUrl = "https://droidwindow.honna-yuzuki.com/";
    /// DroidWindow.exe と同じフォルダに置く同梱 APK
    public static string BundledApk => Path.Combine(AppContext.BaseDirectory, "droidwindow-helper.apk");

    /// PC に同梱しているヘルパー（droidwindow-helper.apk）の版。android/app/build.gradle の versionName を上げたら、ここも同じにする
    /// Install が成功したときの先頭の文言（WelcomeWindow が成功かどうかの判定に使う）
    public static string InstalledMessage => L.T("ヘルパーを入れました。", "Installed the helper app.", "已安装助手应用。");

    public static readonly Version BundledVersion = new(0, 9, 17);

    /// スマホのヘルパーが同梱の版より古いか（"0.4.0 以前" のように版が読めないものも古いとみなす）
    public static bool IsOutdated(string? version) =>
        version != null && (!Version.TryParse(version, out var v) || v < BundledVersion);

    static string Shell(Config cfg, string serial, params string[] a) =>
        Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", .. a], 20000).output.Trim();

    /// Granted: WRITE_SECURE_SETTINGS があるか（0.9.1 より前のヘルパーは null）。あればユーザー補助は PC で使っている間だけ自動でオンになる
    public sealed record Status(bool Installed, string? Version, bool? Accessibility, string? Trusted, bool WirelessDebug, bool? Granted = null);

    public static Status GetStatus(Config cfg, string serial)
    {
        bool wifi = Shell(cfg, serial, "settings", "get", "global", "adb_wifi_enabled") == "1";
        if (!Shell(cfg, serial, "pm", "path", Package).StartsWith("package:"))
            return new(false, null, null, null, wifi);
        var data = Broadcast(cfg, serial, "STATUS");
        if (data == null) // 0.4.0 以前は STATUS を持たない
            return new(true, L.T("0.4.0 以前", "0.4.0 or earlier", "0.4.0 或更早"), null, null, wifi);
        // 同じ名前が二度出ても落ちないよう、最初のものを使う（古いヘルパーが返す Wi-Fi の名前に ; や = が入っていても、ほかの値を壊さない）
        var kv = data.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
        return new(true, kv.GetValueOrDefault("version"), kv.GetValueOrDefault("a11y") == "true",
            kv.GetValueOrDefault("trusted")?.Replace("|", L.T("、", ", ", "、")), wifi,
            kv.TryGetValue("grant", out var g) ? g == "true" : null);
    }

    /// ヘルパーがアプリ使用中の電源を扱えるか（0.6.0 以降で、黒い覆いに使うユーザー補助がオン）。
    /// ユーザー補助が切れていたらオンに戻す: ヘルパーを更新すると有効一覧から外れていた（Xperia / Android 17 で実測）。
    /// 外れたままだと黒い覆いもロック中の貼り付けも効かない
    /// version には、入っているヘルパーの版を返す（入っていない・読めないときは null。0.4.0 以前は "0.4.0 以前"）
    public static bool HandlesPower(Config cfg, string serial, out string? version)
    {
        version = null;
        var data = Broadcast(cfg, serial, "STATUS");
        if (data == null)
        {
            if (Shell(cfg, serial, "pm", "path", Package).StartsWith("package:")) version = L.T("0.4.0 以前", "0.4.0 or earlier", "0.4.0 或更早");
            return false;
        }
        var v = data.Split(';').FirstOrDefault(p => p.StartsWith("version="))?[8..];
        version = v;
        if (!Version.TryParse(v, out var ver) || ver < new Version(0, 6, 0)) return false;
        if (!data.Contains("a11y=true")) EnableInputService(cfg, serial);
        return true;
    }

    /// 貼り付け・黒い覆い用のユーザー補助をオンにする（他のアプリのユーザー補助は残す）
    static void EnableInputService(Config cfg, string serial)
    {
        const string Svc = Package + "/.InputService";
        var cur = Shell(cfg, serial, "settings", "get", "secure", "enabled_accessibility_services");
        // 読めた値が「パッケージ/クラス」の並びでなければ（エラーの文や adb の案内が混ざったなど）書き戻さない。
        // そのまま書くと、ほかのアプリ（TalkBack やパスワード管理など）のユーザー補助を壊してしまう
        var list = cur is "" or "null" ? new List<string>() : cur.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (list.Any(x => !A11yService().IsMatch(x)))
        {
            System.Diagnostics.Debug.WriteLine("enabled_accessibility_services の形が想定外なので書き戻さない: " + cur);
            return;
        }
        if (!list.Contains(Svc)) list.Add(Svc);
        Shell(cfg, serial, "settings", "put", "secure", "enabled_accessibility_services", string.Join(':', list));
        Shell(cfg, serial, "settings", "put", "secure", "accessibility_enabled", "1");
    }

    /// アプリのアイコンを .ico にして保存し、そのパスを返す（取れなければ null）
    public static string? IconFile(Config cfg, string serial, string pkg)
    {
        var b64 = Broadcast(cfg, serial, "ICON", "--es", "pkg", pkg);
        if (b64 == null) return null;
        byte[] png;
        try { png = Convert.FromBase64String(b64); } catch (FormatException) { return null; }
        var dir = IconDir;
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, pkg + ".png"), png); // scrcpy のウィンドウ用（IconDirFor が使う）
        var path = Path.Combine(dir, pkg + ".ico");
        // ICO は PNG をそのまま 1 枚入れられる（Vista 以降）。幅・高さの 0 は 256 の意味なので 96 を入れる
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((short)0); w.Write((short)1); w.Write((short)1);           // ICONDIR
        w.Write((byte)96); w.Write((byte)96); w.Write((byte)0); w.Write((byte)0);
        w.Write((short)1); w.Write((short)32); w.Write(png.Length); w.Write(6 + 16); // ICONDIRENTRY
        w.Write(png);
        return path;
    }

    /// scrcpy のウィンドウ・タスクバーに出すアイコンのフォルダー（SCRCPY_ICON_DIR に渡す）。
    /// scrcpy 5 はこのフォルダーの scrcpy.png（通常）と disconnected.png（切断時）を読むので、
    /// アプリごとに icons\window\<pkg>\ を作り、アプリのアイコンと scrcpy 同梱の切断アイコンを置く。
    /// 保存済みならそれを使い、無ければスマホから取る
    public static string? IconDirFor(Config cfg, string serial, string pkg)
    {
        var png = Path.Combine(IconDir, pkg + ".png");
        if (!File.Exists(png)) IconFile(cfg, serial, pkg);
        if (!File.Exists(png)) return null;
        var dir = Path.Combine(IconDir, "window", pkg);
        Directory.CreateDirectory(dir);
        var icon = Path.Combine(dir, "scrcpy.png");
        if (!File.Exists(icon) || File.GetLastWriteTimeUtc(icon) < File.GetLastWriteTimeUtc(png)) File.Copy(png, icon, true);
        var disc = Path.Combine(dir, "disconnected.png");
        var src = Path.Combine(Tools.ScrcpyDir(cfg), "disconnected.png");
        if (!File.Exists(disc) && File.Exists(src)) File.Copy(src, disc);
        return dir;
    }

    /// 保存済みのアプリのアイコン（PNG）。無ければ null（スマホには取りに行かない）
    public static string? CachedIcon(string pkg)
    {
        var p = Path.Combine(IconDir, pkg + ".png");
        return File.Exists(p) ? p : null;
    }

    /// MSIX 版ではアプリ本体の AppData への書き込みが仮想化され、エクスプローラーからアイコンが見えなくなる。
    /// パッケージ自身のデータフォルダー（LocalState）は本物の場所なのでそこへ置く
    static string IconDir => AppPackage.FamilyName is { } fam
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", fam, "LocalState", "icons")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "scrcpy-launcher", "icons");

    static string? Broadcast(Config cfg, string serial, string action, params string[] extra)
    {
        var o = Shell(cfg, serial, ["am", "broadcast", "-a", $"{Package}.{action}", "-n", $"{Package}/.InfoReceiver", .. extra]);
        var m = Result().Match(o);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// スマホとの通り道（Channel）の合言葉を受け取り、通知の転送のオン・オフを伝える。
    /// 合言葉は adb の出力で受け取る（コマンドの引数には出さない）。0.8.0 より前のヘルパーは null
    /// 通り道の合言葉と、スマホ側の入口の名前を受け取る。sock: この PC 用の入口の名前（0.9.16 以降のヘルパーが覚え、
    /// 複数の PC のそれぞれへ送る）。古いヘルパーは名前を覚えないので、共通の名前（Channel.SocketName）を返す
    public static (string Token, string Socket)? ChannelToken(Config cfg, string serial, bool notify, string sock)
    {
        // ntfid: この PC は通知の番号（6 つ目）を受け取れる（0.9.3 より前のヘルパーは無視する）
        // この接続に共通の名前の入口があれば、更新前のこの PC が作ったもの。ヘルパーに共通の名前の登録を消してもらう（同じ PC へ二重に届かないように）
        bool legacy = Tools.Run(Tools.Adb(cfg), ["-s", serial, "reverse", "--list"]).output.Contains("localabstract:" + Channel.SocketName + " ");
        var data = Broadcast(cfg, serial, "CHANNEL", "--ez", "notify", notify ? "true" : "false", "--ez", "ntfid", "true", "--es", "sock", sock, "--ez", "dropLegacy", legacy ? "true" : "false");
        if (data == null || !data.StartsWith("token=")) return null;
        var kv = data.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
        if (!kv.TryGetValue("token", out var token)) return null;
        bool perPc = kv.GetValueOrDefault("sock") == sock;
        // 通知を読むサービスの許可（スマホの「通知へのアクセス」）も合わせる。この PC がオフでも、ほかの PC が通知を受けているなら外さない
        bool anyNotify = notify || (perPc ? kv.GetValueOrDefault("anyNotify") == "true" : false);
        Shell(cfg, serial, "cmd", "notification", anyNotify ? "allow_listener" : "disallow_listener", $"{Package}/{Package}.NotifyService");
        return (token, perPc ? sock : Channel.SocketName);
    }

    /// 今つながっている Wi-Fi を、ヘルパーの「信頼する Wi-Fi」に入れる（ヘルパー 0.9.9 以降）。
    /// 入れた Wi-Fi を表す文字列（0.9.15 からはネットワークの範囲とルーター、0.9.14 までは Wi-Fi 名）を返す。読めなかったら ""、ヘルパーが入っていない・古いときは null
    public static string? TrustWifi(Config cfg, string serial)
    {
        var data = Broadcast(cfg, serial, "TRUST");
        return data != null && data.StartsWith("ssid=") ? data[5..] : null;
    }

    /// 通知の番号 id を押したときの画面（contentIntent）を、scrcpy の仮想ディスプレイで開いてもらう（ヘルパー 0.9.3 以降）。開けたら true
    /// display: 開く仮想ディスプレイ（分からなければ -1。0.9.17 より前のヘルパーは無視して、いちばん新しいものに開く）
    public static bool OpenNotice(Config cfg, string serial, int id, int display = -1) =>
        Broadcast(cfg, serial, "OPEN_NOTICE", "--ei", "id", id.ToString(), "--ei", "display", display.ToString()) == "ok";

    /// 入っているヘルパーが同梱の版より古ければ、聞かずに更新する（入っていないときは入れない）。
    /// 更新したら true と結果の文章を返す。スマホで PC の画面を使っている最中（scrcpy が動いている）は、ヘルパーが止まるので更新しない
    public static bool AutoUpdate(Config cfg, string serial, out string message)
    {
        message = "";
        // 入れるのは同時に 1 つだけ（プロセスをまたいでも）。ほかが入れている最中なら今回は見送る
        using var m = new Mutex(false, @"Local\DroidWindowHelperInstall");
        try { if (!m.WaitOne(0)) return false; } catch (AbandonedMutexException) { }
        try
        {
            if (System.Diagnostics.Process.GetProcessesByName("scrcpy").Length > 0) return false;
            // ほかの PC がこのスマホを使っている最中（scrcpy の仮想ディスプレイがある）も更新しない（ヘルパーが止まり、その PC の画面の維持や貼り付けが切れる）
            if (Shell(cfg, serial, "dumpsys", "display").Contains("DisplayInfo{\"scrcpy\"")) return false;
            // 接続が止まっているときは黙って見送る（失敗にすると、トレイが動いている間は二度と自動で更新しなくなる。押すボタンも無い）
            if (Unresponsive(cfg, serial) != null) return false;
            var st = GetStatus(cfg, serial);
            // 古い名前のヘルパーだけが入っているときも、新しい名前のものに入れ替える（Install が古いものを消す）
            var migrate = !st.Installed && OldInstalled(cfg, serial);
            if (!migrate && (!st.Installed || !IsOutdated(st.Version))) return false;
            message = Install(cfg, serial);
            return true;
        }
        finally { m.ReleaseMutex(); }
    }

    /// 同梱の APK を入れる（入っていれば更新）。結果を文章で返す
    /// 入れている間にスマホに出ることがある確認の案内（Play ストア以外から入れるアプリなので、Google Play プロテクトが聞いてくる）
    public static string PlayProtectHint => L.T("スマホに Google Play プロテクトの確認（「アプリをスキャンのために送信しますか？」など）が出たら、「送信」か「インストールする」を押してください。",
        "If the phone shows a Google Play Protect prompt (such as “Send app for a security scan?”), tap “Send” or “Install anyway”.",
        "如果手机上出现 Google Play 保护机制的确认（如“要发送应用进行安全扫描吗？”），请点击“发送”或“仍然安装”。");

    /// 「はじめに」の手順 3 の 1 行の欄に入る短い案内
    public static string PlayProtectHintShort => L.T("→ 入れています…　スマホに確認が出たら「送信」か「インストールする」を押す",
        "→ Installing… If the phone asks, tap “Send” or “Install anyway”", "→ 正在安装…　如手机出现确认，请点“发送”或“仍然安装”");

    /// スマホが adb のコマンドに返事をするか。一覧には「つながっている」と出るのに、どのコマンドも返ってこないことがある
    /// （USB の接続が途中で止まったとき。XQ-BT44 で実測。ケーブルを差し直すと直った）。返事がなければ案内の文を返す
    public static string? Unresponsive(Config cfg, string serial)
    {
        var (_, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "echo", "ok"], 8000);
        // adb の警告（"daemon not running; starting now" など）が混ざることがあるので、"ok" だけの行があるかで見る
        if (o.Split('\n').Any(line => line.Trim() == "ok")) return null;
        return serial.Contains(':') || serial.Contains("_adb-tls")
            ? L.T("スマホとの Wi-Fi の接続が止まっているようです（スマホから返事がありません）。スマホのワイヤレス デバッグを一度オフにしてオンに戻すか、USB でつないでから、もう一度押してください。", "The Wi-Fi connection to the phone seems stuck (no response). Turn wireless debugging off and on again on the phone, or connect with USB, then press again.", "与手机的 Wi-Fi 连接似乎卡住了（手机没有响应）。请在手机上关闭再开启无线调试，或改用 USB 连接后再点击一次。")
            : L.T("スマホとの USB の接続が止まっているようです（スマホから返事がありません）。USB ケーブルを差し直してから、もう一度押してください。直らなければ、スマホの「USB デバッグ」を一度オフにしてオンに戻してください。", "The USB connection to the phone seems stuck (no response). Unplug and replug the USB cable, then press again. If that doesn’t help, turn “USB debugging” off and on again on the phone.", "与手机的 USB 连接似乎卡住了（手机没有响应）。请重新插拔 USB 数据线后再点击一次。如果仍不行，请在手机上关闭再开启“USB 调试”。");
    }

    public static string Install(Config cfg, string serial)
    {
        // 接続が止まっていると、install は 2 分待ってから失敗する。先に確かめて、すぐ理由を伝える
        if (Unresponsive(cfg, serial) is { } stuck) return stuck;
        if (!File.Exists(BundledApk)) return L.T($"同梱の APK が見つかりません: {BundledApk}\nスマホで {DownloadUrl} から入れてください。", $"The bundled APK was not found: {BundledApk}\nInstall it on the phone from {DownloadUrl}.", $"找不到随附的 APK：{BundledApk}\n请在手机上从 {DownloadUrl} 安装。");
        var (code, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "install", "-r", BundledApk], 120000);
        // 入っているヘルパーと署名の鍵が違うと更新できない（開発版を debug の鍵で入れていて、正式な鍵の版に変えたときなど）。
        // 消すとヘルパーの設定も消えるので自動では消さず、入れ直し方を伝える
        if (o.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE"))
            return L.T("入っているヘルパーとは署名が違うため、更新できませんでした。\n", "Couldn’t update because the installed helper app has a different signature.\n", "已安装的助手应用签名不同，无法更新。\n") +
                   L.T("スマホの「設定」→「アプリ」→「DroidWindow」をアンインストールしてから、もう一度「ヘルパーを入れる」を押してください。", "On the phone, uninstall it from Settings → Apps → DroidWindow, then press “Install helper app” again.", "请在手机的“设置”→“应用”→“DroidWindow”中卸载后，再次点击“安装助手应用”。");
        if (!(code == 0 && o.Contains("Success")))
            // 案内を先に（トレイの吹き出しは 255 文字で切れるので、長い adb の出力はうしろに）
            return (o == "timeout" ? L.T("インストールが時間内に終わりませんでした。", "Installation didn’t finish in time.", "安装未能在规定时间内完成。") : L.T("インストールに失敗しました。", "Installation failed.", "安装失败。"))
                + "\n" + PlayProtectHint + L.T("そのあと、もう一度「ヘルパーを入れる」を押してください。", " Then press “Install helper app” again.", "然后再次点击“安装助手应用”。")
                + (o == "timeout" ? "" : "\n\n" + o.Trim());
        // 続けて権限とユーザー補助も入れる。更新するとユーザー補助が有効一覧から外れていた（実測）ので、更新のときも必要
        var msg = InstalledMessage + "\n" + Grant(cfg, serial);
        // 古い名前のヘルパーが残っていれば消す（ユーザー補助・通知の転送が二重に動かないように）。設定は引き継げない（別のアプリのため）
        if (OldInstalled(cfg, serial) && Shell(cfg, serial, "pm", "uninstall", OldPackage).Contains("Success"))
            msg += "\n" + L.T("古い名前のヘルパーを消しました。", "Removed the helper app with the old name.", "已删除旧名称的助手应用。");
        return msg;
    }

    static bool OldInstalled(Config cfg, string serial) => Shell(cfg, serial, "pm", "path", OldPackage).Contains("package:");

    /// WRITE_SECURE_SETTINGS を付与し（位置情報は 0.9.15 から使わない。Wi-Fi 名を読まなくなったため）、貼り付け用のユーザー補助をオンにする
    public static string Grant(Config cfg, string serial)
    {
        var r = Shell(cfg, serial, "pm", "grant", Package, "android.permission.WRITE_SECURE_SETTINGS");
        if (r != "") return L.T("権限を付与できませんでした（ヘルパーは入っていますか？）:\n", "Couldn’t grant permissions (is the helper app installed?):\n", "无法授予权限（是否已安装助手应用？）：\n") + r;
        // Android 13 以降: 使用中の常駐の通知を出すため（12 以前は権限が無く、失敗しても構わない）
        Shell(cfg, serial, "pm", "grant", Package, "android.permission.POST_NOTIFICATIONS");
        EnableInputService(cfg, serial);
        return L.T("ヘルパーに権限を付与し、貼り付け用のユーザー補助をオンにしました。", "Granted permissions to the helper app and turned on its accessibility service for pasting.", "已向助手应用授予权限，并开启了用于粘贴的无障碍服务。");
    }

    [GeneratedRegex("result=0, data=\"([^\"]*)\"")]
    private static partial Regex Result();

    // "com.a/.Svc" のような、ユーザー補助のサービス 1 つ（パッケージ/クラス。クラス名には英数字以外の文字も許す）
    [GeneratedRegex(@"^[A-Za-z0-9_.]+/[^\s/:]+$")]
    private static partial Regex A11yService();
}
