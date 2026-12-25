using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// 不具合の報告を楽にする。
///  - Note: 最近のできごと（エラーの表示、scrcpy が失敗した・切れたときの出力の終わり、接続の変化）をメモリーに少しだけ残す（ファイルには書かない）
///  - Report: 版・Windows・スマホ・ヘルパー・設定・最近のできごとを、GitHub に貼れる Markdown にまとめる。
///    IP アドレス・シリアル番号・ユーザー名は伏せ、選んだアプリの名前は入れない（数だけ）
///  - CopyAndOpenIssue: まとめたものをクリップボードに入れ、案内してから GitHub の報告画面を開く。自動では何も送らない
internal static partial class Diag
{
    const int MaxEvents = 80;
    static readonly Queue<string> _events = new();

    public static void Note(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var line = $"{DateTime.Now:MM-dd HH:mm:ss} {text.Trim()}";
        lock (_events) { _events.Enqueue(line); while (_events.Count > MaxEvents) _events.Dequeue(); }
    }

    /// scrcpy の出力の終わり（Session が持っている数行）を残す
    public static void NoteLines(string title, IEnumerable<string>? lines)
    {
        Note(title);
        if (lines == null) return;
        foreach (var l in lines) Note("  " + l);
    }

    /// scrcpy の出力から、利用者やスマホが分かるものを除く: 録画先の行（ファイル名がアプリ名）を落とし、
    /// 開いていたスマホのシリアルとアプリのパッケージ名を置き換える。残りは Mask でも伏せる
    public static IEnumerable<string> Scrub(IEnumerable<string> lines, string serial, string? package) =>
        lines.Where(l => !l.Contains("Recording", StringComparison.OrdinalIgnoreCase) && !l.Contains("--record"))
             .Select(l =>
             {
                 if (serial.Length > 0) l = l.Replace(serial, "<serial>");
                 if (!string.IsNullOrEmpty(package)) l = l.Replace(package, "<app>");
                 return l;
             });

    public const string IssueUrl = "https://github.com/gonzaresu-jp/droidwindow/issues/new?template=bug_report.md";

    static int _running;

    /// ホームやトレイのメニューから。時間がかかる（adb を何度か呼ぶ）ので、画面のスレッドでは呼ばない。
    /// owner: クリップボードの持ち主にする窓（呼んだ側の窓。0 なら常駐の窓を探す）。持ち主が無いと SetClipboardData が失敗する。
    /// 2 か所から同時に押されても、1 つだけ動かす
    public static void CopyAndOpenIssue(nint owner)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try { CopyAndOpen(owner); }
        finally { Volatile.Write(ref _running, 0); }
    }

    static void CopyAndOpen(nint owner)
    {
        string report;
        try { report = Report(); }
        catch (Exception e) { report = Mask("DroidWindow diagnostics failed: " + e.Message); }
        if (!SetClipboardText(report, owner))
        {
            Tools.Error(L.T("診断情報をクリップボードに入れられませんでした。もう一度試してください。", "Couldn’t copy the diagnostic information to the clipboard. Please try again.", "无法将诊断信息复制到剪贴板。请再试一次。"));
            return;
        }
        const uint MB_YESNO = 0x4, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000, IDYES = 6;
        var r = Tools.Box(L.T(
            "診断情報（版・スマホの機種と Android の版・接続の状態・最近のエラーなど）をクリップボードにコピーしました。\nIP アドレス・シリアル番号・ユーザー名は伏せてあり、自動で送ることはありません。\n\nGitHub の不具合の報告画面を開きますか？\n「診断情報」の欄に貼り付けて（Ctrl+V）、何が起きたかを書いてください。\n（GitHub のアカウントが必要です。書いた内容は公開されるので、貼る前に中身を確かめてください）",
            "Copied diagnostic information (versions, phone model and Android version, connection state, recent errors and so on) to the clipboard.\nIP addresses, serial numbers and your user name are masked, and nothing is sent automatically.\n\nOpen the bug report page on GitHub?\nPaste it (Ctrl+V) into the “Diagnostics” section and describe what happened.\n(A GitHub account is required. What you post is public, so check the contents before pasting.)",
            "已将诊断信息（版本、手机型号与 Android 版本、连接状态、最近的错误等）复制到剪贴板。\nIP 地址、序列号和用户名已隐去，不会自动发送任何信息。\n\n要打开 GitHub 的问题报告页面吗？\n请将其粘贴（Ctrl+V）到“诊断信息”一栏，并描述发生了什么。\n（需要 GitHub 账户。发布的内容是公开的，粘贴前请先确认内容）"),
            MB_YESNO | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST);
        if (r != IDYES) return;
        try { Process.Start(new ProcessStartInfo(IssueUrl) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Tools.Error(e.Message); }
    }

    public static string Report()
    {
        var cfg = Config.Load();
        var sb = new StringBuilder();
        sb.AppendLine("### DroidWindow diagnostics");
        sb.AppendLine();
        var lic = License.Cached();
        sb.AppendLine($"- DroidWindow: {Helper.BundledVersion} ({(Shortcut.Packaged ? "Microsoft Store" : "installer / build")}{(lic.Kind == License.Kind.Full ? "" : ", " + lic.Kind.ToString().ToLowerInvariant())})");
        sb.AppendLine($"- Windows: {WindowsVersion()} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"- Language: {L.Current}{(cfg.Language == "" ? " (auto)" : "")}");
        // scrcpy・adb が無い（場所の設定が違う）ときこそ報告が要るので、読めなくても続ける
        sb.AppendLine($"- scrcpy: {(string.IsNullOrWhiteSpace(cfg.ScrcpyDir) ? "bundled" : "custom folder")}, {FirstLine(TryRun(Tools.Scrcpy(cfg), ["--version"]))}");
        sb.AppendLine($"- adb: {AdbVersion(TryRun(Tools.Adb(cfg), ["version"]))}");
        sb.AppendLine(Tray.InTray ? $"- Tray status: {TrayStatus.Current}" : "- Tray status: (run from the command line)");

        sb.AppendLine().AppendLine("#### Phones");
        List<Connector.Device> devs;
        try { devs = Connector.Online(cfg); }
        catch (Exception e) { devs = new(); sb.AppendLine("- adb devices failed: " + e.GetType().Name); }
        if (devs.Count == 0) sb.AppendLine("- (none online)");
        foreach (var d in devs)
        {
            var info = Tools.RunOut(Tools.Adb(cfg), ["-s", d.Serial, "shell",
                "echo $(getprop ro.product.manufacturer)'|'$(getprop ro.product.model)'|'$(getprop ro.build.version.release)'|'$(getprop ro.build.version.sdk)"], 8000).output.Trim().Split('|');
            var desc = info.Length == 4 ? $"{info[0]} {info[1]}, Android {info[2]} (API {info[3]})" : "(could not read)";
            sb.AppendLine($"- {desc}, {(d.Tcp ? "Wi-Fi" : "USB")}, {MaskSerial(d.Serial)}{(Phones.IsPaused(cfg, d.Serial) ? ", paused" : "")}");
            try
            {
                var st = Helper.GetStatus(cfg, d.Serial);
                sb.AppendLine(st.Installed
                    ? $"  - helper {st.Version}{(Helper.IsOutdated(st.Version) ? " (outdated)" : "")}, accessibility {(st.Accessibility == null ? "not-used" : Fmt(st.Accessibility))}, write-secure-settings {Fmt(st.Granted)}, trusted Wi-Fi {(string.IsNullOrEmpty(st.Trusted) ? "none" : "set")}, wireless debugging {(st.WirelessDebug ? "on" : "off")}"
                    : $"  - helper not installed, wireless debugging {(st.WirelessDebug ? "on" : "off")}");
            }
            catch (Exception e) { sb.AppendLine("  - helper status failed: " + e.Message); }
        }
        sb.AppendLine($"- known phones: {cfg.Phones.Count}, paused: {cfg.PausedPhones.Count}, chosen: {(cfg.CurrentPhone == "" ? "auto" : "fixed")}");

        sb.AppendLine().AppendLine("#### Settings");
        sb.AppendLine($"- pinned apps: {cfg.PinnedApps.Count}, auto-connect Wi-Fi: {cfg.AutoConnectWifi}, auto-reconnect: {cfg.AutoReconnect}, notifications: {cfg.ForwardNotifications}, ring on call: {cfg.RingOnIncomingCall}");
        sb.AppendLine($"- keep phone screen off: {cfg.KeepPhoneScreenOff}, screen-off timeout: {cfg.ScreenOffTimeoutSeconds}s, nav bar: {cfg.ShowNavigationBar}, remember window: {cfg.RememberWindow}, keyboard: {(cfg.Keyboard == "" ? "default" : cfg.Keyboard)}");
        // 追加の引数は値（シリアル・パス・アドレス）を含むことがあるので、オプションの名前だけ出す
        sb.AppendLine($"- extra scrcpy args: {ArgNames(cfg.ScrcpyArgs)} / for apps: {ArgNames(cfg.AppArgs)}, fallback hosts: {cfg.FallbackHosts.Count}");

        sb.AppendLine().AppendLine("#### Recent events");
        string[] events;
        lock (_events) events = _events.ToArray();
        // 最近のできごとには adb の出力（USB のシリアル番号を含む）が入ることがあるので、知っているスマホの番号を伏せる
        var serials = devs.Where(d => !d.Tcp).Select(d => d.Serial).Concat(cfg.Phones.Keys).Concat(cfg.PausedPhones)
            .Append(cfg.CurrentPhone).Where(x => x.Length >= 4).Distinct().OrderByDescending(x => x.Length).ToList();
        events = events.Select(e => serials.Aggregate(e, (t, x) => t.Replace(x, MaskSerial(x), StringComparison.OrdinalIgnoreCase))).ToArray();
        if (events.Length == 0) sb.AppendLine(Tray.InTray ? "(none)" : "(none — events are kept by the tray process only)");
        else
        {
            sb.AppendLine("```");
            foreach (var e in events) sb.AppendLine(e);
            sb.AppendLine("```");
        }
        return Mask(sb.ToString());
    }

    static string TryRun(string exe, string[] args)
    {
        try { return Tools.Run(exe, args, 5000).output; }
        catch (Exception e) { return "(could not run: " + e.GetType().Name + ")"; }
    }

    static string ArgNames(List<string> args)
    {
        var names = args.Where(a => a.StartsWith('-')).Select(a => a.Split('=', 2)[0]).ToList();
        return args.Count == 0 ? "none" : $"{args.Count} ({(names.Count == 0 ? "-" : string.Join(' ', names))})";
    }

    static string Fmt(bool? b) => b switch { true => "on", false => "off", null => "unknown" };

    /// "Android Debug Bridge version 1.0.41" の次の行の "Version 37.0.1-android-tools" も入れる（自前ビルドかどうかが分かる）
    static string AdbVersion(string s)
    {
        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "(not found)" : string.Join(", ", lines.Take(2));
    }

    static string FirstLine(string s)
    {
        var l = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return l == "" ? "(not found)" : l;
    }

    static string WindowsVersion()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var name = k?.GetValue("ProductName") as string ?? "Windows";
            // Windows 11 でも ProductName は "Windows 10 …" のことがあるので、ビルド番号で直す
            if (Environment.OSVersion.Version.Build >= 22000) name = name.Replace("Windows 10", "Windows 11");
            return $"{name} {k?.GetValue("DisplayVersion")} build {Environment.OSVersion.Version.Build}.{k?.GetValue("UBR")}";
        }
        catch { return Environment.OSVersion.VersionString; }
    }

    /// シリアル番号は最初の 2 文字だけ残す（Wi-Fi の名前は IP:ポート や mDNS の名前なので、Mask でも伏せる）
    static string MaskSerial(string s)
    {
        if (s.Contains(':') || s.Contains("_adb-tls-connect") || IPv4().IsMatch(s)) return "wifi-device"; // IPv4・IPv6・mDNS
        return s.Length <= 2 ? "**" : s[..2] + new string('*', Math.Min(6, s.Length - 2));
    }

    /// 貼る前の念のため: IPv4 は最後の数字だけ残す、IPv6・adb-<シリアル>-xxx の mDNS 名・Tailscale などの名前、
    /// ユーザーのフォルダー（パス）とユーザー名を伏せる
    public static string Mask(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (profile.Length > 3)
        {
            // C:\Users\name・C:/Users/name・JSON などで \ を重ねた C:\\Users\\name のどれで書かれていても伏せる
            foreach (var p in new[] { profile.Replace("\\", "\\\\"), profile, profile.Replace('\\', '/') })
                text = text.Replace(p, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        text = IPv4().Replace(text, m => "x.x.x." + m.Groups[4].Value);
        text = IPv6Candidate().Replace(text, m => LooksLikeIPv6(m.Value) ? "<ipv6>" : m.Value);
        text = MdnsName().Replace(text, "adb-***");
        text = HostName().Replace(text, "<host>");
        // ユーザー名と、ユーザーのフォルダーの名前（Microsoft アカウントでは、ユーザー名と違うことがある）
        foreach (var user in new[] { Environment.UserName, Path.GetFileName(profile) }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // 短い名前は、ほかの言葉の一部まで置き換えて報告を壊すので、3 文字以上を単語として置き換える
            if (user.Length >= 3) text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(user)}(?![\p{{L}}\p{{N}}])", "<user>", RegexOptions.IgnoreCase);
        }
        return text;
    }

    /// IPv6 らしいもの: 書式として正しい IPv6（"fe80::"・"2001:db8::1"・"[fe80::1%wlan0]" など）か、
    /// 3 つ以上の「:」で区切った 16 進（MAC アドレスのようなもの。時刻の 12:30:45 は当たらない）
    static bool LooksLikeIPv6(string s)
    {
        var v = s.Trim('[', ']');
        int pct = v.IndexOf('%');
        if (pct >= 0) v = v[..pct];
        if (!v.Contains(':')) return false;
        if (v.Contains("::")) return System.Net.IPAddress.TryParse(v, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        return HexGroups().IsMatch(v);
    }

    [GeneratedRegex(@"\b(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})\b")]
    private static partial Regex IPv4();
    /// IPv6 の候補（英数字や「:」の続きの途中からは始めない。"std::bad_alloc" の "d::bad" を拾わないように）。中身は LooksLikeIPv6 で確かめる
    [GeneratedRegex(@"(?<![\w:.])\[?[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,7}(?:%[\w.]+)?\]?(?![\w:])")]
    private static partial Regex IPv6Candidate();
    [GeneratedRegex(@"^(?:[0-9A-Fa-f]{1,4}:){3,7}[0-9A-Fa-f]{1,4}$")]
    private static partial Regex HexGroups();
    /// Tailscale・ローカルの名前（Windows の版などの普通の文には当たらないよう、よく使う最後の部分だけ）
    [GeneratedRegex(@"\b[\w-]+(?:\.[\w-]+)*\.(?:ts\.net|local|lan|home\.arpa)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HostName();
    /// mDNS の名前 adb-<製造番号>-<乱数>（製造番号に - や _ が入っていても、最後まで伏せる）。
    /// "_adb-tls-connect" の "adb-" には当たらない（前が英数字・_ のときは使わない）
    [GeneratedRegex(@"(?<![\w])adb-[A-Za-z0-9_-]+")]
    private static partial Regex MdnsName();

    // ---- クリップボード（文字） ----
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint owner);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] private static partial nint SetClipboardData(uint fmt, nint h);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint h);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint h);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint h);

    static unsafe bool SetClipboardText(string text, nint owner)
    {
        var bytes = (text.Length + 1) * 2;
        for (int i = 0; i < 10; i++)
        {
            // 持ち主の窓が無い・もう閉じた（報告を作っている間にメイン画面を閉じた）ときは、常駐の窓を持ち主にする
            var o = owner != 0 && Win32.IsWindow(owner) ? owner : Win32.FindWindowW("ScrcpyLauncherTray", null);
            if (!OpenClipboard(o)) { Thread.Sleep(20); continue; }
            try
            {
                EmptyClipboard();
                var h = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, (nuint)bytes);
                if (h == 0) return false;
                var p = (char*)GlobalLock(h);
                if (p == null) { GlobalFree(h); return false; }
                text.AsSpan().CopyTo(new Span<char>(p, text.Length));
                p[text.Length] = '\0';
                GlobalUnlock(h);
                if (SetClipboardData(13 /* CF_UNICODETEXT */, h) != 0) return true;
                GlobalFree(h);
                return false;
            }
            finally { CloseClipboard(); }
        }
        return false;
    }
}
