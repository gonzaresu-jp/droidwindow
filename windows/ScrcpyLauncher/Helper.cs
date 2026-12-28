using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// スマホ側ヘルパー（jp.yuzuki17.droidwindow）とのやりとり。すべて必要なときだけ adb で 1 回呼ぶ（常駐・ポーリングなし）
internal static partial class Helper
{
    public const string Package = "jp.yuzuki17.droidwindow";
    /// 2026-12-11 より前のヘルパーのパッケージ名。入っていれば、新しい名前のヘルパーを入れたあとに消す（別のアプリとして残るため）
    public const string OldPackage = "jp.gonzaresu.scrcpyhelper";
    /// PC 版・ヘルパーの配布場所（両方の案内画面に出す）
    public const string DownloadUrl = "https://droidwindow.app/";
    /// DroidWindow.exe と同じフォルダに置く同梱 APK
    public static string BundledApk => Path.Combine(AppContext.BaseDirectory, "droidwindow-helper.apk");

    /// PC に同梱しているヘルパー（droidwindow-helper.apk）の版。android/app/build.gradle の versionName を上げたら、ここも同じにする
    /// Install が成功したときの先頭の文言（WelcomeWindow が成功かどうかの判定に使う）
    public static string InstalledMessage => L.T("ヘルパーを入れました。", "Installed the helper app.", "已安装助手应用。");

    public static readonly Version BundledVersion = new(0, 9, 22);

    /// 0.9.21 以降のヘルパーはユーザー補助サービスを使わず、ShellTool（app_process）と SESSION_END を使う
    static readonly Version NoA11yVersion = new(0, 9, 21);

    internal static bool UsesLegacyA11y(string? version) =>
        version != null && Version.TryParse(version, out var v) && v < NoA11yVersion;

    internal static bool? ParseA11yStatus(string? value) =>
        value switch { "true" => true, "false" => false, _ => null };

    /// スマホのヘルパーが同梱の版より古いか（"0.4.0 以前" のように版が読めないものも古いとみなす）
    public static bool IsOutdated(string? version) =>
        version != null && (!Version.TryParse(version, out var v) || v < BundledVersion);

    /// Android のパッケージ名として正しいか（"com.example.app" の形。区切りごとに英字で始まり、英数字と _ だけ。2 つ以上の区切り）。
    /// パッケージ名は adb shell のコマンド（スマホの sh が解釈する）とファイル名（アイコンの保存先）に入るので、
    /// 外から受け取る所（コマンドの引数・トレイへの依頼・スマホの通知・設定ファイル）では必ずこれで確かめる
    public static bool ValidPackage(string? s) => s is { Length: > 0 and <= 255 } && PackageName().IsMatch(s);

    /// adb shell に渡す値を、スマホの sh の 1 つの語として渡す（' で囲む）。adb shell は引数を空白でつないで sh -c で動かすため
    internal static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// 値を読むとき用（標準出力だけ。adb の案内やスマホ側の警告を値に混ぜない）
    static string Shell(Config cfg, string serial, params string[] a) =>
        Tools.RunOut(Tools.Adb(cfg), ["-s", serial, "shell", .. a], 20000).output.Trim();

    /// Accessibility: 0.9.21 以降はユーザー補助を使わないため null（"a11y=none"）。0.9.20 以前は true/false。
    /// Granted: WRITE_SECURE_SETTINGS があるか（0.9.1 より前のヘルパーは null）
    public sealed record Status(bool Installed, string? Version, bool? Accessibility, string? Trusted, bool WirelessDebug, bool? Granted = null);

    /// ヘルパーが端末に入っているか（ミラーリング時の画像貼り付け可否や状態確認に使う）
    public static bool IsInstalled(Config cfg, string serial) =>
        Shell(cfg, serial, "pm", "path", Package).StartsWith("package:");

    public static Status GetStatus(Config cfg, string serial)
    {
        bool wifi = Shell(cfg, serial, "settings", "get", "global", "adb_wifi_enabled") == "1";
        if (!IsInstalled(cfg, serial))
            return new(false, null, null, null, wifi);
        var data = Broadcast(cfg, serial, "STATUS");
        if (data == null) // 0.4.0 以前は STATUS を持たない
            return new(true, L.T("0.4.0 以前", "0.4.0 or earlier", "0.4.0 或更早"), null, null, wifi);
        // 同じ名前が二度出ても落ちないよう、最初のものを使う（古いヘルパーが返す Wi-Fi の名前に ; や = が入っていても、ほかの値を壊さない）
        var kv = data.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
        bool? a11y = ParseA11yStatus(kv.GetValueOrDefault("a11y"));
        return new(true, kv.GetValueOrDefault("version"), a11y,
            kv.GetValueOrDefault("trusted")?.Replace("|", L.T("、", ", ", "、")), wifi,
            kv.TryGetValue("grant", out var g) ? g == "true" : null);
    }

    /// ヘルパーがアプリ使用中の電源を扱えるか（0.6.0 以降）。
    /// 0.9.20 以前の古いヘルパーはユーザー補助を使うため、切れていたらオンに戻す。
    /// 0.9.21 以降はユーザー補助を使わないため enabled_accessibility_services を一切触らない。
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
        if (ver < NoA11yVersion && !data.Contains("a11y=true")) EnableInputService(cfg, serial);
        return true;
    }

    /// 貼り付け用のユーザー補助をオンにする（他のアプリのユーザー補助は残す）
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
        // 内部クラスのサービス（com.a/.Outer$Inner）の $ をスマホの sh が展開して壊さないよう、' で囲んで 1 つの値として渡す
        Shell(cfg, serial, "settings", "put", "secure", "enabled_accessibility_services", ShQuote(string.Join(':', list)));
        Shell(cfg, serial, "settings", "put", "secure", "accessibility_enabled", "1");
    }

    /// アプリのアイコンを .ico にして保存し、そのパスを返す（取れなければ null）
    public static string? IconFile(Config cfg, string serial, string pkg)
    {
        if (!ValidPackage(pkg) || IconPath(pkg, ".png") is not { } pngPath || IconPath(pkg, ".ico") is not { } path) return null;
        var b64 = Broadcast(cfg, serial, "ICON", "--es", "pkg", pkg);
        if (b64 == null) return null;
        byte[] png;
        try { png = Convert.FromBase64String(b64); } catch (FormatException) { return null; }
        // ICO は PNG をそのまま 1 枚入れられる（Vista 以降）。幅・高さの 0 は 256 の意味なので 96 を入れる
        var ico = new MemoryStream();
        using (var w = new BinaryWriter(ico, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)1);           // ICONDIR
            w.Write((byte)96); w.Write((byte)96); w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32); w.Write(png.Length); w.Write(6 + 16); // ICONDIRENTRY
            w.Write(png);
        }
        // 同じアプリを同時に開いた・通知と重なったときも落ちないよう、一時ファイルに書いてから置き換える。
        // 置き換えられなければ（ほかが読んでいる最中など）、前に保存したものを使う
        try
        {
            Directory.CreateDirectory(IconDir);
            Replace(pngPath, png); // scrcpy のウィンドウ用（IconDirFor が使う）
            Replace(path, ico.ToArray());
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return File.Exists(path) ? path : null; }
    }

    static void Replace(string path, byte[] data)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// scrcpy のウィンドウ・タスクバーに出すアイコンのフォルダー（SCRCPY_ICON_DIR に渡す）。
    /// scrcpy 5 はこのフォルダーの scrcpy.png（通常）と disconnected.png（切断時）を読むので、
    /// アプリごとに icons\window\<pkg>\ を作り、アプリのアイコンと scrcpy 同梱の切断アイコンを置く。
    /// 保存済みならそれを使い、無ければスマホから取る。用意できなければ null（scrcpy のアイコンのまま開く）
    public static string? IconDirFor(Config cfg, string serial, string pkg)
    {
        if (!ValidPackage(pkg) || IconPath(pkg, ".png") is not { } png || IconPath(Path.Combine("window", SafeName(pkg)), "") is not { } dir) return null;
        try
        {
            if (!File.Exists(png)) IconFile(cfg, serial, pkg);
            if (!File.Exists(png)) return null;
            Directory.CreateDirectory(dir);
            var icon = Path.Combine(dir, "scrcpy.png");
            if (!File.Exists(icon) || File.GetLastWriteTimeUtc(icon) < File.GetLastWriteTimeUtc(png)) File.Copy(png, icon, true);
            var disc = Path.Combine(dir, "disconnected.png");
            var src = Path.Combine(Tools.ScrcpyDir(cfg), "disconnected.png");
            if (!File.Exists(disc) && File.Exists(src))
                try { File.Copy(src, disc); } catch (IOException) when (File.Exists(disc)) { /* 同時に開いたほうが先に置いた */ }
            return dir;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// 保存済みのアプリのアイコン（PNG）。無ければ null（スマホには取りに行かない）
    public static string? CachedIcon(string pkg)
    {
        if (!ValidPackage(pkg)) return null;
        var p = IconPath(pkg, ".png");
        return p != null && File.Exists(p) ? p : null;
    }

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// Windows のファイル名にしてよい形にする（"con.example" のように、最初の区切りが予約された名前（CON・NUL など）だと
    /// "con.example.png" がファイルではなく装置を指すので、前に _ を付ける）
    internal static string SafeName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd(' ');
        return ReservedNames.Contains(stem) ? "_" + name : name;
    }

    /// アイコンのフォルダーの中のパス。フォルダーの外を指す（.. や絶対パスが混ざった）ときは null
    static string? IconPath(string relative, string ext)
    {
        var root = Path.GetFullPath(IconDir);
        var full = Path.GetFullPath(Path.Combine(root, SafeName(relative) + ext));
        return full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// MSIX 版ではアプリ本体の AppData への書き込みが仮想化され、エクスプローラーからアイコンが見えなくなる。
    /// パッケージ自身のデータフォルダー（LocalState）は本物の場所なのでそこへ置く
    static string IconDir => AppPackage.LocalState is { } state
        ? Path.Combine(state, "icons")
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
        // call: この PC は電話の着信を CALL で受け取れる（鳴っている間だけ知らせる。0.9.20 より前のヘルパーは無視する）
        // imgsha: この PC は画像の本文の SHA-256 を確かめる（付いていない画像は受け取らない。知らないヘルパーは無視する）
        // この接続に共通の名前の入口があれば、更新前のこの PC が作ったもの。ヘルパーに共通の名前の登録を消してもらう（同じ PC へ二重に届かないように）
        bool legacy = Tools.Run(Tools.Adb(cfg), ["-s", serial, "reverse", "--list"]).output.Contains("localabstract:" + Channel.SocketName + " ");
        var data = Broadcast(cfg, serial, "CHANNEL", "--ez", "notify", notify ? "true" : "false", "--ez", "ntfid", "true", "--ez", "call", "true", "--ez", "imgsha", "true", "--es", "sock", sock, "--ez", "dropLegacy", legacy ? "true" : "false");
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

    static string? QueryVersion(Config cfg, string serial)
    {
        var data = Broadcast(cfg, serial, "STATUS");
        if (data == null) return null;
        return data.Split(';')
            .Select(p => p.Split('=', 2))
            .FirstOrDefault(p => p.Length == 2 && p[0] == "version")?[1];
    }

    /// 0.9.21 以降のヘルパー APK 内の ShellTool を app_process（com.android.shell）で実行する。
    /// 返り値: (終了コード, 最後の結果行)。旧ヘルパー（0.9.20 以下で ShellTool が無い）は (1, "no_shell_tool")、未導入は (1, "no_helper")
    public static (int Code, string Output) RunShellTool(Config cfg, string serial, params string[] toolArgs)
    {
        var quoted = string.Join(' ', toolArgs.Select(ShQuote));
        var cmd = $"p=$(pm path {Package} | head -n1); p=${{p#package:}}; [ -n \"$p\" ] || {{ echo no_helper; exit 1; }}; CLASSPATH=\"$p\" app_process / {Package}.ShellTool {quoted}";
        var (code, raw) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", cmd], 20000);
        return ParseShellToolOutput(code, raw, () => QueryVersion(cfg, serial));
    }

    internal static (int Code, string Output) ParseShellToolOutput(int code, string raw, Func<string?>? probeVersion = null)
    {
        if (code == -1 && raw == "timeout") return (1, "error=timeout");
        var line = raw.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
        if (line == "no_helper") return (1, "no_helper");
        if (line is "ok" or "no_focus" or "locked" or "failed" || line.StartsWith("error=", StringComparison.Ordinal))
            return (code, line);
        // 結果が読み取れなかった場合（旧ヘルパー 0.9.20 以下で ShellTool が無いと、例外は logcat のみに出て
        // adb には exit 134 / "Aborted" しか返らない）、STATUS でヘルパーの版を確かめ、
        // 旧ヘルパー（UsesLegacyA11y）のときだけ no_shell_tool として旧方式へフォールバックする
        if (probeVersion != null && UsesLegacyA11y(probeVersion()))
            return (1, "no_shell_tool");
        return (1, line.Length > 0 ? "error=" + line : "error=no_response");
    }

    internal static (bool Ok, string? Error) ResolveOpenNotice((int Code, string Output) shellResult, Func<string?> legacyFallback)
    {
        var (code, o) = shellResult;
        if (code == 0 && o == "ok") return (true, null);
        // 通知が既に消えた・キャンセル済み・仮想ディスプレイ無しは想定内の状態なのでエラー通知を出さない
        if (o is "error=gone" or "error=nodisplay" or "error=canceled") return (false, null);
        // ActivityManager が 100 以上の非成功結果コード（START_SWITCHES_CANCELED / START_ABORTED 等）を返した。
        // 権限の少ない OPEN_NOTICE（PendingIntent.send）へ回すと結果コード 100 以上を無視して ok を返し通知も消してしまうためフォールバックしない
        // （なお Android 11〜16 では BAL ブロック時の 102 が 0 に置き換えられるため、ここに来るのは 100 以上がそのまま返る場合）
        if (o.StartsWith("error=start_failed:", StringComparison.Ordinal)) return (false, o);
        var fb = legacyFallback();
        if (fb == "ok") return (true, null);
        if (o == "no_shell_tool")
            return (false, fb is null or "error=gone" or "error=nodisplay" or "error=canceled" ? null : fb);
        return (false, string.IsNullOrEmpty(o) ? (fb ?? "error=unknown") : o);
    }

    /// 通知の番号 id を押したときの画面（contentIntent）を、scrcpy の仮想ディスプレイで開いてもらう（ヘルパー 0.9.3 以降）。
    /// 0.9.21 以降は ShellTool（com.android.shell の START_ACTIVITIES_FROM_BACKGROUND）経由で開く。
    /// 旧ヘルパー（0.9.20 以下）や ShellTool の想定外エラー時は従来の OPEN_NOTICE ブロードキャストへフォールバックする。
    /// 成功時は (true, null)、想定内失敗時は (false, null)、想定外エラー時は (false, 理由) を返す
    public static (bool Ok, string? Error) OpenNotice(Config cfg, string serial, int id, int display = -1) =>
        ResolveOpenNotice(
            RunShellTool(cfg, serial, "open-notice", id.ToString(), display.ToString()),
            () => Broadcast(cfg, serial, "OPEN_NOTICE", "--ei", "id", id.ToString(), "--ei", "display", display.ToString()));

    internal const int DefaultSessionEndWaitMs = 15500;
    internal const int MaxSessionEndWaitMs = 15000;
    internal const int SessionEndWaitMarginMs = 500;

    /// SESSION_END の応答が開始直後の猶予（"wait" または "wait:<残りms>"）なら待つ時間（ミリ秒）を返す。それ以外は null
    internal static int? ParseSessionEndWaitMs(string? response)
    {
        if (response == "wait") return DefaultSessionEndWaitMs;
        if (response != null && response.StartsWith("wait:", StringComparison.Ordinal)
            && int.TryParse(response["wait:".Length..], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var rem))
            return Math.Min(rem, MaxSessionEndWaitMs) + SessionEndWaitMarginMs;
        return null;
    }

    /// SESSION_END の判定を実行し、画面を消すべきなら true を返す。
    /// サービス開始直後の猶予中（"wait" / "wait:<残りms>"）なら、猶予が明けたあとにもう一度だけ問い合わせ直す
    internal static bool ResolveSessionEnd(Func<string?> sendSessionEnd, Action<int> sleep)
    {
        var res = sendSessionEnd();
        if (res == "sleep") return true;
        if (ParseSessionEndWaitMs(res) is { } waitMs)
        {
            sleep(waitMs);
            return sendSessionEnd() == "sleep";
        }
        return false;
    }

    /// PC のアプリウィンドウが閉じたときに呼ぶ（0.9.21 以降）。
    /// ほかの仮想ディスプレイが無く、画面が消えていたスマホを使い始めて誰も本体を起こさなかったときだけ KEYCODE_SLEEP で画面を消す。
    /// サービス開始直後の猶予中（"wait"）は猶予後に 1 回だけ問い合わせ直す
    public static void SessionEnd(Config cfg, string serial)
    {
        if (ResolveSessionEnd(() => Broadcast(cfg, serial, "SESSION_END"), Thread.Sleep))
            Shell(cfg, serial, "input", "keyevent", "223");
    }

    /// 入っているヘルパーが同梱の版より古ければ、聞かずに更新する（入っていないときは入れない）。
    /// 更新したら true と結果の文章を返す。スマホで PC の画面を使っている最中（scrcpy が動いている）は、ヘルパーが止まるので更新しない
    public static bool AutoUpdate(Config cfg, string serial, out string message)
    {
        message = "";
        // 入れるのは同時に 1 つだけ（プロセスをまたいでも）。ほかが入れている最中なら今回は見送る
        using var m = new Mutex(false, InstallMutexName);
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

    const string InstallMutexName = @"Local\DroidWindowHelperInstall";

    /// 同梱の APK を入れる（入っていれば更新）。結果を文章で返す。
    /// 自動の更新（AutoUpdate）やほかの画面が入れている最中なら、重ねて入れずにそう伝える
    public static string Install(Config cfg, string serial)
    {
        // AutoUpdate から呼ぶときは同じスレッドがもう持っている（Mutex は同じスレッドなら重ねて取れる）
        using var m = new Mutex(false, InstallMutexName);
        bool owned;
        try { owned = m.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
        if (!owned)
            return L.T("ほかの処理がヘルパーを入れている最中です。終わってから、もう一度押してください。",
                "The helper app is already being installed. Press again after it finishes.",
                "其他操作正在安装助手应用。请在完成后再点击一次。");
        try { return InstallCore(cfg, serial); }
        finally { m.ReleaseMutex(); }
    }

    static string InstallCore(Config cfg, string serial)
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
        // 続けて権限を付与する（0.9.21 以降はユーザー補助を使わない）
        var msg = InstalledMessage + "\n" + Grant(cfg, serial);
        // 古い名前のヘルパーが残っていれば消す（通知の転送が二重に動かないように）。設定は引き継げない（別のアプリのため）
        if (OldInstalled(cfg, serial) && Shell(cfg, serial, "pm", "uninstall", OldPackage).Contains("Success"))
            msg += "\n" + L.T("古い名前のヘルパーを消しました。", "Removed the helper app with the old name.", "已删除旧名称的助手应用。");
        // 新しいヘルパーに、この PC が受け取れるもの（imgsha など）をすぐ伝え直す（待つと最大 5 分、「PC にコピー」が断られることがある）。
        // 画面を途中で閉じても伝わるよう、ボタンの画面（ホーム・はじめに）ではなくここで呼ぶ
        TrayStatus.Relink();
        KeyHook.NotifyHelperInstalled();
        return msg;
    }

    static bool OldInstalled(Config cfg, string serial) => Shell(cfg, serial, "pm", "path", OldPackage).Contains("package:");

    /// WRITE_SECURE_SETTINGS と POST_NOTIFICATIONS を付与する。
    /// 0.9.20 以前の古いヘルパーが入っているときだけ、貼り付け用のユーザー補助もオンにする
    public static string Grant(Config cfg, string serial)
    {
        // 失敗の理由は標準エラーに出るので、こちらは両方を見る（adb がサーバーを起こしたときの案内は Tools.Run が除く）
        var r = Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "pm", "grant", Package, "android.permission.WRITE_SECURE_SETTINGS"], 20000).output.Trim();
        if (r != "") return L.T("権限を付与できませんでした（ヘルパーは入っていますか？）:\n", "Couldn’t grant permissions (is the helper app installed?):\n", "无法授予权限（是否已安装助手应用？）：\n") + r;
        // Android 13 以降: 使用中の常駐の通知を出すため（12 以前は権限が無く、失敗しても構わない）
        Shell(cfg, serial, "pm", "grant", Package, "android.permission.POST_NOTIFICATIONS");
        var st = GetStatus(cfg, serial);
        if (UsesLegacyA11y(st.Version))
        {
            EnableInputService(cfg, serial);
            return L.T("ヘルパーに権限を付与し、貼り付け用のユーザー補助をオンにしました。", "Granted permissions to the helper app and turned on its accessibility service for pasting.", "已向助手应用授予权限，并开启了用于粘贴的无障碍服务。");
        }
        return L.T("ヘルパーに権限を付与しました。", "Granted permissions to the helper app.", "已向助手应用授予权限。");
    }

    [GeneratedRegex("result=0, data=\"([^\"]*)\"")]
    private static partial Regex Result();

    // "com.a/.Svc" のような、ユーザー補助のサービス 1 つ（パッケージ/クラス。クラス名は英数字・_・.・内部クラスの $ だけ）。
    // これ以外の文字（sh が解釈する ; | & ` ' " など）が入っていたら、書き戻さない
    // 末尾は \z（$ だと "…\n" のような末尾の改行も通してしまう）
    [GeneratedRegex(@"^[A-Za-z0-9_.]+/[A-Za-z0-9_.$]+\z")]
    private static partial Regex A11yService();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+\z")]
    private static partial Regex PackageName();
}
