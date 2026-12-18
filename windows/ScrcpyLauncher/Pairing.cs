using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// Wi-Fi（ワイヤレスデバッグ）の初回ペアリング。
/// スマホの「ペア設定コードによるデバイスのペア設定」画面を開いている間、スマホは mDNS で
/// _adb-tls-pairing._tcp を出すので、IP アドレスとポートは自動で見つけ、利用者には 6 桁のコードだけ入れてもらう
internal static partial class Pairing
{
    /// ペアリングして接続まで行い、結果を文章で返す。addr が空なら mDNS で探す。
    /// 数秒〜十数秒かかるので UI スレッドから呼ばない
    public static string Pair(Config c, string code, string addr)
    {
        code = code.Trim();
        addr = addr.Trim();
        // コードが空で「IP アドレスとポート」だけあれば、ペアリング済みのスマホにつなぐだけにする
        // （mDNS が使えない adb では、ペアリングのあとにつなぐ先を自分で見つけられないため）
        if (code == "" && Connector.ValidHostPort(addr))
        {
            var (_, co) = Tools.Run(Tools.Adb(c), ["connect", addr], 15000);
            // "connected to" は、つながりかけて許可待ち（unauthorized）・offline のままでも出る。一覧で使える状態になったかも見る
            bool ok = co.Contains("connected to") && Connector.Online(c).Any(d => d.Serial == addr);
            if (ok) Phones.Unpause(Phones.HardwareOf(c, addr)); // 自分でつないだスマホは、切っていても、また使う
            else if (co.Contains("connected to")) Tools.Run(Tools.Adb(c), ["disconnect", addr], 3000); // 使えないまま残さない
            return ok
                ? L.T($"Wi-Fi でつなぎました（{addr}）。", $"Connected over Wi-Fi ({addr}).", $"已通过 Wi-Fi 连接（{addr}）。") + Trust(c, addr)
                : L.T("つなげませんでした。スマホの「ワイヤレス デバッグ」の画面のいちばん上にある「IP アドレスとポート」か、まだペアリングしていなければペア設定コードを入れてください。\n", "Couldn’t connect. Enter the “IP address & Port” at the top of the phone’s Wireless debugging screen, or the pairing code if this PC isn’t paired yet.\n", "无法连接。请输入手机“无线调试”界面顶部的“IP 地址和端口”；如果尚未配对，请输入配对码。\n") + co.Trim();
        }
        if (!CodeFormat().IsMatch(code)) return L.T("ペア設定コード（6 桁の数字）を入れてください。", "Enter the pairing code (6 digits).", "请输入配对码（6 位数字）。");
        var candidates = new List<string>();
        if (addr == "")
        {
            // 押した直後はまだ広告が届いていないことがあるので、少しだけ探し直す（利用者が押したときだけ・最長約 8 秒）
            for (int i = 0; i < 8 && addr == ""; i++)
            {
                if (i > 0) Thread.Sleep(1000);
                var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
                if (NoMdns(mdns))
                    return L.T("この PC の adb ではスマホを自動で見つけられません。ペア設定コードの画面に出ている「IP アドレスとポート」も入れてください。", "This PC’s adb can’t find the phone automatically. Also enter the “IP address & Port” shown on the pairing code screen.", "此电脑的 adb 无法自动查找手机。请同时输入配对码界面上显示的“IP 地址和端口”。");
                // 同じ Wi-Fi で、ほかのスマホもペアリングの画面を開いていることがある。見つかったものを全部試す
                candidates = PairingService().Matches(mdns).Select(m => m.Groups[1].Value).Where(Connector.ValidHostPort).Distinct().ToList();
                if (candidates.Count > 0) addr = candidates[0];
            }
            if (addr == "")
                return L.T("スマホが見つかりませんでした。\n", "The phone was not found.\n", "找不到手机。\n") +
                       L.T("・スマホと PC が同じ Wi-Fi につながっているか\n", "• Are the phone and PC on the same Wi-Fi?\n", "・手机和电脑是否连接到同一 Wi-Fi\n") +
                       L.T("・スマホで「ペア設定コードによるデバイスのペア設定」の画面を開いたままか\n", "• Is the “Pair device with pairing code” screen still open on the phone?\n", "・手机上是否仍打开着“使用配对码配对设备”界面\n") +
                       L.T("を確かめてください。見つからない場合は、その画面の「IP アドレスとポート」を入れてください。", "If it still isn’t found, enter the “IP address & Port” shown on that screen.", "请检查以上两点。若仍找不到，请输入该界面上显示的“IP 地址和端口”。");
        }
        else if (!Connector.ValidHostPort(addr))
            return L.T("IP アドレスとポートは 192.168.1.10:37000 のように入れてください。", "Enter the IP address and port like 192.168.1.10:37000.", "请按 192.168.1.10:37000 的格式输入 IP 地址和端口。");

        var (_, o) = Tools.Run(Tools.Adb(c), ["pair", addr, code], 30000);
        foreach (var other in candidates.Skip(1))
        {
            if (o.Contains("Successfully paired")) break;
            addr = other;
            o = Tools.Run(Tools.Adb(c), ["pair", addr, code], 30000).output;
        }
        if (!o.Contains("Successfully paired"))
            return L.T("ペアリングできませんでした。コードが合っているか、スマホの画面が開いたままかを確かめてください。\n", "Pairing failed. Check that the code is correct and the screen is still open on the phone.\n", "配对失败。请确认配对码是否正确，以及手机上的界面是否仍打开着。\n") + o.Trim();

        return ConnectAfterPair(c, addr[..addr.LastIndexOf(':')]).Message;
    }

    /// GiveUp: 待ち直しても無駄なとき（この adb では QR コードが使えない）
    public sealed record QrResult(bool Connected, string Message, bool GiveUp = false);

    /// この adb が mDNS（スマホを自動で見つける仕組み）を使えないか。使えないと「mdns is not supported by this version of adb」と返す
    static bool NoMdns(string output) => output.Contains("not supported", StringComparison.OrdinalIgnoreCase) && output.Contains("mdns", StringComparison.OrdinalIgnoreCase);

    static string NoMdnsConnectHint => L.T(
        "ペアリングできました。続けて、スマホの「ワイヤレス デバッグ」の画面のいちばん上にある「IP アドレスとポート」を下の欄に入れ、コードは空のまま「ペアリング」を押すとつながります。",
        "Paired. Now enter the “IP address & Port” shown at the top of the phone’s Wireless debugging screen in the field below, leave the code empty, and press “Pair” to connect.",
        "已配对。接下来请在下方输入手机“无线调试”界面顶部的“IP 地址和端口”，配对码留空，然后点击“配对”即可连接。");

    /// ペアリングできたら接続用の広告（_adb-tls-connect._tcp）に繋ぐ。広告が出るまで少し待つ。
    /// USB が繋がっていると Connector.Resolve は USB を選ぶので、ここでは Wi-Fi に直接繋ぐ
    static QrResult ConnectAfterPair(Config c, string ip)
    {
        for (int i = 0; i < 5; i++)
        {
            if (i > 0) Thread.Sleep(2000);
            var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
            if (NoMdns(mdns)) return new(false, NoMdnsConnectHint);
            foreach (Match m in ConnectService().Matches(mdns))
            {
                var target = m.Groups[1].Value;
                if (!target.StartsWith(ip + ":")) continue; // 同じ LAN の別のスマホには繋がない
                var (_, co) = Tools.Run(Tools.Adb(c), ["connect", target]);
                // "connected to" は unauthorized・offline のままでも出るので、一覧で使える状態かも見る
                if (!co.Contains("connected to") || !Connector.Online(c).Any(d => d.Serial == target)) continue;
                Phones.Unpause(Phones.HardwareOf(c, target)); // ペアリングしてつないだスマホは、切っていても、また使う
                return new(true, L.T($"ペアリングして、Wi-Fi でつなぎました（{target}）。\n次からは、同じ Wi-Fi ならケーブルなしで使えます。", $"Paired and connected over Wi-Fi ({target}).\nFrom now on, you can use it without a cable on the same Wi-Fi.", $"已配对并通过 Wi-Fi 连接（{target}）。\n以后在同一 Wi-Fi 下无需数据线即可使用。") + Trust(c, target));
            }
        }
        return new(false, L.T("ペアリングできましたが、まだ Wi-Fi でつながっていません。少し待ってから、もう一度「Wi-Fi でつなぐ…」を押してください。", "Paired, but not connected over Wi-Fi yet. Wait a moment, then press “Connect over Wi-Fi…” again.", "已配对，但尚未通过 Wi-Fi 连接。请稍候，再点击一次“通过 Wi-Fi 连接…”。"));
    }

    public sealed record WifiResult(bool Connected, bool NeedPairing, string Message);

    /// USB でつないでいる間に、ペアリングなしで Wi-Fi でもつなぐ。
    /// 1. ヘルパーに今の Wi-Fi を信頼させる（次からはこの Wi-Fi でワイヤレス デバッグが自動でオンになる）
    /// 2. ワイヤレス デバッグをオンにして、スマホの IP アドレスとポートを USB 越しに聞き、adb connect する。
    /// USB で「常に許可」した PC の鍵をスマホが Wi-Fi でも受け入れればつながる。受け入れなければ NeedPairing（QR かコードでペアリング）。
    /// 数秒〜20 秒ほどかかるので UI スレッドから呼ばない
    public static WifiResult ConnectOverUsb(Config c, string serial)
    {
        string Sh(params string[] a) => Tools.RunOut(Tools.Adb(c), ["-s", serial, "shell", .. a], 15000).output.Trim();
        Phones.Unpause(Phones.HardwareOf(c, serial)); // Wi-Fi でつなぐと押したスマホは、切っていても、また使う
        // Wi-Fi の口は wlan0 とは限らない（wlan1 などの機種がある）。wlan<番号> のうち、アドレスのあるものを使う。
        // swlan0 などはテザリング（スマホがアクセスポイントになる）の口のことが多いので使わない
        var ipm = Inet().Matches(Sh("ip", "-f", "inet", "addr", "show"))
            .Where(m => WlanName().IsMatch(m.Groups[2].Value))
            .OrderBy(m => m.Groups[2].Value == "wlan0" ? 0 : 1).FirstOrDefault();
        if (ipm == null)
            return new(false, false, L.T("スマホが Wi-Fi につながっていません。スマホを PC と同じ Wi-Fi につないでから、もう一度押してください。", "The phone isn’t on Wi-Fi. Connect it to the same Wi-Fi as the PC, then press again.", "手机未连接 Wi-Fi。请将手机连接到与电脑相同的 Wi-Fi 后再点击一次。"));
        var ip = ipm.Groups[1].Value;
        // つながらなかったら元に戻す（オフだったものをオンのまま残さない）
        bool wasOn = Sh("settings", "get", "global", "adb_wifi_enabled") == "1";
        Sh("settings", "put", "global", "adb_wifi_enabled", "1");
        // 初めての Wi-Fi では、スマホに「このネットワークでワイヤレス デバッグを許可しますか？」が出る。押してもらう間、待つ
        // ポートは、スマホが mDNS で出す接続の広告（名前が "adb-<USB のシリアル>-…"）から取る。
        // getprop service.adb.tls.port は読めない機種がある（Xperia / Android 17 で実測）ので、そちらは予備
        var mine = new Regex(@"adb-" + Regex.Escape(serial) + @"-\S*\s+_adb-tls-connect\._tcp\.?\s+(" + AddrPattern + ")");
        string addr = "";
        bool noMdns = false;
        for (int i = 0; i < 25 && addr == ""; i++)
        {
            if (i > 0) Thread.Sleep(1000);
            // mDNS が使えないと分かったら、もう聞かない（ポートは getprop だけで探す）
            var o = noMdns ? "" : Tools.Run(Tools.Adb(c), ["mdns", "services"]).output;
            noMdns |= NoMdns(o);
            var m = mine.Match(o);
            if (m.Success && Connector.ValidHostPort(m.Groups[1].Value)) addr = m.Groups[1].Value;
            else if (int.TryParse(Sh("getprop", "service.adb.tls.port"), out var port) && port is > 0 and < 65536) addr = $"{ip}:{port}"; // 未設定は "" や "-1"
            else if (noMdns && i >= 5) break; // mDNS が使えず、ポートも読めない。待っても見つからないので下の方法に移る
        }
        if (addr == "" && noMdns)
        {
            // mDNS が使えない adb では、昔からある方法（adb tcpip）で Wi-Fi でも待ち受けてもらう。
            // USB で許可した鍵をそのまま使うのでペアリングは要らない（スマホを再起動すると、もう一度 USB でつなぐまで Wi-Fi では使えない）
            if (!wasOn) Sh("settings", "put", "global", "adb_wifi_enabled", "0");
            Tools.Run(Tools.Adb(c), ["-s", serial, "tcpip", "5555"], 15000);
            var legacy = $"{ip}:5555";
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(1500);
                if (Tools.Run(Tools.Adb(c), ["connect", legacy], 10000).output.Contains("connected to") && Connector.Online(c).Any(d => d.Serial == legacy))
                    // ヘルパーの「信頼する Wi-Fi」には入れない（mDNS が使えない adb では、自動でオンになったワイヤレス デバッグを見つけられず、約束どおりにならないため）
                    return new(true, false, L.T($"Wi-Fi でもつなぎました（{legacy}）。ケーブルを抜いても使えます。スマホを再起動したら、もう一度 USB でつないでこのボタンを押してください。\nスマホを再起動するまでは、同じ Wi-Fi の他の機器からも接続を試みられます。スマホに見覚えのない PC の「USB デバッグを許可しますか？」が出たら、許可しないでください。", $"Connected over Wi-Fi too ({legacy}). You can unplug the cable. After restarting the phone, connect it by USB and press this button again.\nUntil the phone restarts, other devices on the same Wi-Fi can also try to connect. If the phone asks “Allow USB debugging?” for a PC you don’t recognize, don’t allow it.", $"已同时通过 Wi-Fi 连接（{legacy}）。可以拔掉数据线了。手机重启后，请再次用 USB 连接并点击此按钮。\n在手机重启之前，同一 Wi-Fi 中的其他设备也可以尝试连接。如果手机上出现陌生电脑的“允许 USB 调试吗？”，请不要允许。"));
            }
            // つながらなかった。Wi-Fi での待ち受けをやめてもらう（USB がつなぎ直されるのを少し待ってから）
            Tools.Run(Tools.Adb(c), ["disconnect", legacy]);
            Tools.Run(Tools.Adb(c), ["-s", serial, "wait-for-usb-device"], 10000);
            Tools.Run(Tools.Adb(c), ["-s", serial, "usb"], 10000);
            return new(false, false, L.T("Wi-Fi でつなげませんでした。スマホと PC が同じ Wi-Fi につながっているかを確かめて、もう一度押してください。", "Couldn’t connect over Wi-Fi. Check that the phone and PC are on the same Wi-Fi, then press again.", "无法通过 Wi-Fi 连接。请确认手机和电脑连接到同一 Wi-Fi，然后再点击一次。"));
        }
        if (addr == "")
        {
            if (!wasOn) Sh("settings", "put", "global", "adb_wifi_enabled", "0");
            return new(false, false, L.T("ワイヤレス デバッグがオンになりませんでした。スマホに「このネットワークでワイヤレス デバッグを許可しますか？」と出ていたら「許可」を押して、もう一度押してください。", "Wireless debugging didn’t turn on. If the phone asks “Allow wireless debugging on this network?”, tap “Allow”, then press again.", "无线调试未能开启。如果手机上出现“要允许在此网络上进行无线调试吗？”，请点击“允许”，然后再点击一次。"));
        }

        Tools.Run(Tools.Adb(c), ["connect", addr], 10000);
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) Thread.Sleep(1000);
            if (Connector.Online(c).Any(d => d.Serial == addr))
                return new(true, false, L.T($"Wi-Fi でもつなぎました（{addr}）。ケーブルを抜いても使えます。", $"Connected over Wi-Fi too ({addr}). You can unplug the cable.", $"已同时通过 Wi-Fi 连接（{addr}）。可以拔掉数据线了。") + Trust(c, serial));
        }
        // 鍵を受け入れてもらえなかった（つながりかけで止まったものは外しておく）。ワイヤレス デバッグは QR でのペアリングに要るのでオンのまま
        Tools.Run(Tools.Adb(c), ["disconnect", addr]);
        return new(false, true, "");
    }

    /// つながったあとで、今の Wi-Fi をヘルパーの「信頼する Wi-Fi」に入れ、そのことを知らせる文を返す（つながらなかった Wi-Fi は信頼しない）
    static string Trust(Config c, string serial)
    {
        var ssid = Helper.TrustWifi(c, serial);
        return ssid == null ? "" // ヘルパーが入っていない・古い
            : ssid == "" ? L.T("\nこの Wi-Fi のネットワークを読めなかったので、次からも自動でつながるよう、スマホのヘルパーでこの Wi-Fi を「信頼する」にしてください。", "\nThis Wi-Fi network couldn’t be read. To connect automatically next time, mark this Wi-Fi as trusted in the helper app.", "\n无法读取此 Wi-Fi 网络。若希望下次自动连接，请在手机助手应用中将此 Wi-Fi 设为“信任”。")
            : L.T($"\nこの Wi-Fi（{ssid}）を信頼する Wi-Fi にしました（スマホのヘルパーで外せます）。次からはこの Wi-Fi なら自動でつながります。", $"\nThis Wi-Fi ({ssid}) is now trusted (you can remove it in the helper app). Next time it connects automatically on this Wi-Fi.", $"\n已将此 Wi-Fi（{ssid}）设为信任的 Wi-Fi（可在手机助手应用中移除）。以后在此 Wi-Fi 下会自动连接。");
    }

    /// QR コードでペアリングするときの名前と合言葉を作る（QR に入れる文と、待つときに使う）
    public static (string Name, string Password, string QrText) NewQr()
    {
        const string chars = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        string Rand(int n) => string.Create(n, 0, (span, _) => { for (int i = 0; i < span.Length; i++) span[i] = chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)]; });
        var name = "droidwindow-" + Rand(8);
        var pass = Rand(10);
        return (name, pass, $"WIFI:T:ADB;S:{name};P:{pass};;");
    }

    /// スマホが QR コードを読むと、name の名前でペアリングの広告（_adb-tls-pairing._tcp）を出すので、見つけたらペアリングしてつなぐ。
    /// 見つかるまで 1 秒ごとに探す。cancelled が true になったら null を返す。UI スレッドから呼ばない
    public static QrResult? PairByQr(Config c, string name, string password, Func<bool> cancelled)
    {
        var re = new Regex(Regex.Escape(name) + @"\s+_adb-tls-pairing\._tcp\.?\s+(" + AddrPattern + ")");
        string addr = "";
        var waitUntil = DateTime.UtcNow.AddMinutes(3);
        while (addr == "")
        {
            if (cancelled()) return null;
            Thread.Sleep(1000);
            var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
            if (NoMdns(mdns))
                return new(false, L.T("この PC の adb では QR コードでのペアリングが使えません（スマホを自動で見つける仕組み mDNS に対応していないため）。USB でつないで「Wi-Fi でつなぐ…」を押すか、下の 6 桁のコードと「IP アドレスとポート」でペアリングしてください。", "QR code pairing isn’t available with this PC’s adb (it doesn’t support mDNS, which finds the phone automatically). Connect by USB and press “Connect over Wi-Fi…”, or pair with the 6-digit code and the “IP address & Port” below.", "此电脑的 adb 不支持二维码配对（不支持自动查找手机的 mDNS）。请用 USB 连接后点击“通过 Wi-Fi 连接…”，或使用下方的 6 位配对码和“IP 地址和端口”进行配对。"), GiveUp: true);
            var m = re.Match(mdns);
            if (m.Success && Connector.ValidHostPort(m.Groups[1].Value)) addr = m.Groups[1].Value;
            else if (DateTime.UtcNow > waitUntil)
                return new(false, L.T("まだ QR コードが読み取られていません。スマホの「QR コードによるデバイスのペア設定」で読み取ってください（カメラアプリでは読めません）。スマホと PC が同じ Wi-Fi につながっているかも確かめてください。", "The QR code hasn’t been scanned yet. Scan it from “Pair device with QR code” on the phone (the camera app can’t read it). Also check that the phone and PC are on the same Wi-Fi.", "尚未扫描二维码。请在手机的“使用二维码配对设备”中扫描（相机应用无法识别）。另请确认手机和电脑连接到同一 Wi-Fi。"));
        }
        var (_, o) = Tools.Run(Tools.Adb(c), ["pair", addr, password], 30000);
        if (!o.Contains("Successfully paired"))
            return new(false, L.T("ペアリングできませんでした。もう一度 QR コードを読み取ってください。\n", "Pairing failed. Scan the QR code again.\n", "配对失败。请重新扫描二维码。\n") + o.Trim());
        return ConnectAfterPair(c, addr[..addr.LastIndexOf(':')]);
    }

    // 例: "    inet 192.168.1.24/24 brd 192.168.1.255 scope global wlan0"（1 つ目がアドレス、2 つ目が口の名前）
    [GeneratedRegex(@"inet (\d{1,3}(?:\.\d{1,3}){3})/\d+.*?([\w.-]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex Inet();

    [GeneratedRegex(@"^wlan\d+$")]
    private static partial Regex WlanName();

    [GeneratedRegex(@"^\d{6}$")]
    private static partial Regex CodeFormat();

    /// mDNS の一覧に出る「アドレス:ポート」（IPv4 か "[IPv6]"）。数字の範囲は Connector.ValidHostPort で確かめる
    const string AddrPattern = @"\d{1,3}(?:\.\d{1,3}){3}:\d+|\[[0-9A-Fa-f:.%\w]+\]:\d+";

    [GeneratedRegex(@"_adb-tls-connect\._tcp\.?\s+(" + AddrPattern + ")")]
    private static partial Regex ConnectService();

    [GeneratedRegex(@"_adb-tls-pairing\._tcp\.?\s+(" + AddrPattern + ")")]
    private static partial Regex PairingService();
}
