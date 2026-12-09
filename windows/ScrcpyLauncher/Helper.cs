using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// スマホ側ヘルパー（jp.gonzaresu.scrcpyhelper）とのやりとり。すべて必要なときだけ adb で 1 回呼ぶ（常駐・ポーリングなし）
internal static partial class Helper
{
    public const string Package = "jp.gonzaresu.scrcpyhelper";
    /// PC 版・ヘルパーの配布場所（両方の案内画面に出す）
    public const string DownloadUrl = "https://github.com/gonzaresu-jp/scrcpy-launcher/releases/latest";
    /// phonelaunch.exe と同じフォルダに置く同梱 APK
    public static string BundledApk => Path.Combine(AppContext.BaseDirectory, "scrcpy-helper.apk");

    /// PC に同梱しているヘルパー（scrcpy-helper.apk）の版。android/app/build.gradle の versionName を上げたら、ここも同じにする
    /// Install が成功したときの先頭の文言（WelcomeWindow が成功かどうかの判定に使う）
    public static string InstalledMessage => L.T("ヘルパーを入れました。", "Installed the helper app.", "已安装助手应用。");

    public static readonly Version BundledVersion = new(0, 8, 0);

    /// スマホのヘルパーが同梱の版より古いか（"0.4.0 以前" のように版が読めないものも古いとみなす）
    public static bool IsOutdated(string? version) =>
        version != null && (!Version.TryParse(version, out var v) || v < BundledVersion);

    static string Shell(Config cfg, string serial, params string[] a) =>
        Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", .. a], 20000).output.Trim();

    public sealed record Status(bool Installed, string? Version, bool? Accessibility, string? Trusted, bool WirelessDebug);

    public static Status GetStatus(Config cfg, string serial)
    {
        bool wifi = Shell(cfg, serial, "settings", "get", "global", "adb_wifi_enabled") == "1";
        if (!Shell(cfg, serial, "pm", "path", Package).StartsWith("package:"))
            return new(false, null, null, null, wifi);
        var data = Broadcast(cfg, serial, "STATUS");
        if (data == null) // 0.4.0 以前は STATUS を持たない
            return new(true, L.T("0.4.0 以前", "0.4.0 or earlier", "0.4.0 或更早"), null, null, wifi);
        var kv = data.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        return new(true, kv.GetValueOrDefault("version"), kv.GetValueOrDefault("a11y") == "true",
            kv.GetValueOrDefault("trusted")?.Replace("|", "、"), wifi);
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
        var list = cur is "" or "null" ? new List<string>() : cur.Split(':').ToList();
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
    public static string? ChannelToken(Config cfg, string serial, bool notify)
    {
        var data = Broadcast(cfg, serial, "CHANNEL", "--ez", "notify", notify ? "true" : "false");
        if (data == null || !data.StartsWith("token=")) return null;
        // 通知を読むサービスの許可（スマホの「通知へのアクセス」）も合わせる。オフなら外す
        Shell(cfg, serial, "cmd", "notification", notify ? "allow_listener" : "disallow_listener", $"{Package}/{Package}.NotifyService");
        return data[6..];
    }

    /// 同梱の APK を入れる（入っていれば更新）。結果を文章で返す
    public static string Install(Config cfg, string serial)
    {
        if (!File.Exists(BundledApk)) return L.T($"同梱の APK が見つかりません: {BundledApk}\nスマホで {DownloadUrl} から入れてください。", $"The bundled APK was not found: {BundledApk}\nInstall it on the phone from {DownloadUrl}.", $"找不到随附的 APK：{BundledApk}\n请在手机上从 {DownloadUrl} 安装。");
        var (code, o) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "install", "-r", BundledApk], 120000);
        // 入っているヘルパーと署名の鍵が違うと更新できない（開発版を debug の鍵で入れていて、正式な鍵の版に変えたときなど）。
        // 消すとヘルパーの設定も消えるので自動では消さず、入れ直し方を伝える
        if (o.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE"))
            return L.T("入っているヘルパーとは署名が違うため、更新できませんでした。\n", "Couldn’t update because the installed helper app has a different signature.\n", "已安装的助手应用签名不同，无法更新。\n") +
                   L.T("スマホの「設定」→「アプリ」→「phonelaunch helper」をアンインストールしてから、もう一度「ヘルパーを入れる」を押してください。", "On the phone, uninstall it from Settings → Apps → phonelaunch helper, then press “Install helper app” again.", "请在手机的“设置”→“应用”→“phonelaunch helper”中卸载后，再次点击“安装助手应用”。");
        if (!(code == 0 && o.Contains("Success"))) return L.T("インストールに失敗しました:\n", "Installation failed:\n", "安装失败：\n") + o.Trim();
        // 続けて権限とユーザー補助も入れる。更新するとユーザー補助が有効一覧から外れていた（実測）ので、更新のときも必要
        return InstalledMessage + "\n" + Grant(cfg, serial);
    }

    /// WRITE_SECURE_SETTINGS・位置情報（Wi-Fi 名を読むため）を付与し、貼り付け用のユーザー補助をオンにする
    public static string Grant(Config cfg, string serial)
    {
        var r = Shell(cfg, serial, "pm", "grant", Package, "android.permission.WRITE_SECURE_SETTINGS");
        if (r != "") return L.T("権限を付与できませんでした（ヘルパーは入っていますか？）:\n", "Couldn’t grant permissions (is the helper app installed?):\n", "无法授予权限（是否已安装助手应用？）：\n") + r;
        Shell(cfg, serial, "pm", "grant", Package, "android.permission.ACCESS_FINE_LOCATION");
        Shell(cfg, serial, "pm", "grant", Package, "android.permission.ACCESS_BACKGROUND_LOCATION");
        EnableInputService(cfg, serial);
        return L.T("ヘルパーに権限を付与し、貼り付け用のユーザー補助をオンにしました。", "Granted permissions to the helper app and turned on its accessibility service for pasting.", "已向助手应用授予权限，并开启了用于粘贴的无障碍服务。");
    }

    [GeneratedRegex("result=0, data=\"([^\"]*)\"")]
    private static partial Regex Result();
}
