using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// design.md §3.1 のフォールバック式接続。返り値は scrcpy に -s で渡すシリアル（見つからなければ null）
internal static partial class Connector
{
    public sealed record Device(string Serial, bool Tcp)
    {
        /// Android Studio などのエミュレーター（USB のスマホより後に選ぶ）
        public bool Emulator => Serial.StartsWith("emulator-", StringComparison.Ordinal);
    }

    public static List<Device> Online(Config c)
    {
        var (_, o) = Tools.Run(Tools.Adb(c), ["devices"]);
        var list = new List<Device>();
        foreach (var line in o.Split('\n').Skip(1))
        {
            var parts = line.Trim().Split('\t');
            if (parts.Length == 2 && parts[1] == "device")
                list.Add(new Device(parts[0], parts[0].Contains(':') || parts[0].Contains("_adb-tls-connect")));
        }
        return list;
    }

    /// useFallback: 予備の接続先（fallbackHosts）まで試すか（トレイの起動直後の確認では試さない）
    /// deadline: この時刻を過ぎたら、mDNS の残りの候補は試さない（古いポートが並んでいても待ちが延びないように）
    /// discover: 見つかっていないスマホを mDNS で探してつなぐか（オフなら、もうつながっているものだけ）
    public static string? Resolve(Config c, Action<string>? log = null, bool useFallback = true, DateTime? deadline = null, bool discover = true)
    {
        log ??= _ => { };
        // 1. USB 接続中  2. すでに TCP/IP 接続済み  3. エミュレーター（使うスマホを選んでいれば、そのスマホだけ）
        var devs = Online(c).Where(d => Phones.Usable(c, d.Serial)).ToList();
        var usb = devs.FirstOrDefault(d => !d.Tcp && !d.Emulator);
        if (usb != null) { log($"USB: {usb.Serial}"); return usb.Serial; }
        var tcp = devs.FirstOrDefault(d => d.Tcp);
        if (tcp != null) { log(L.T($"接続済み: {tcp.Serial}", $"Already connected: {tcp.Serial}", $"已连接：{tcp.Serial}")); return tcp.Serial; }
        var emu = devs.FirstOrDefault(d => d.Emulator);
        if (emu != null) { log(emu.Serial); return emu.Serial; }

        if (!discover) return null;
        // 3. 同一 LAN: mDNS でペアリング済み端末の「現在の」ポートを拾う
        var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
        // 使うスマホを選んでいればそのスマホだけ。選んでいなければ、つないだことのあるスマホから試す
        // （同じ Wi-Fi にいるほかの人のスマホにつなぎに行って、時間を使い切らないように）
        var found = MdnsConnect().Matches(mdns).Select(m => (Name: m.Groups[1].Value, Addr: m.Groups[2].Value))
            .Where(f => (c.CurrentPhone == "" || Phones.MdnsNameIs(f.Name, c.CurrentPhone)) && !Phones.MdnsPaused(c, f.Name)) // 切ったスマホにはつながない
            .OrderBy(f => c.Phones.Keys.Any(hw => Phones.MdnsNameIs(f.Name, hw)) ? 0 : 1).ToList();
        foreach (var (_, addr) in found)
        {
            if (deadline is { } dl && DateTime.UtcNow >= dl) return null;
            log(L.T($"mDNS: {addr} に接続", $"mDNS: connecting to {addr}", $"mDNS：正在连接 {addr}"));
            if (TryConnect(c, addr)) return addr;
        }

        // 4. 家の外: tailnet IP + 固定ポート（config の fallbackHosts）
        foreach (var host in useFallback ? c.FallbackHosts : [])
        {
            log(L.T($"フォールバック: {host} に接続", $"Fallback: connecting to {host}", $"备用：正在连接 {host}"));
            // 使うスマホを選んでいれば、そのスマホのときだけ（予備の接続先が別のスマホのこともある）
            if (!TryConnect(c, host)) continue;
            if (Phones.Usable(c, host)) return host;
            // 切ったスマホだった。つないだままにしない
            if (Phones.IsPaused(c, host)) Tools.Run(Tools.Adb(c), ["disconnect", host], 3000);
        }
        return null;
    }

    /// そのスマホ（製造番号）を、同じ Wi-Fi（mDNS）で探してつなぐ。もうつながっていれば true
    public static bool ConnectPhone(Config c, string hw)
    {
        if (Online(c).Any(d => Phones.HardwareOf(c, d.Serial) == hw)) return true;
        var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
        foreach (Match m in MdnsConnect().Matches(mdns))
            if (Phones.MdnsNameIs(m.Groups[1].Value, hw) && TryConnect(c, m.Groups[2].Value)) return true;
        return false;
    }

    static bool TryConnect(Config c, string addr)
    {
        var (_, o) = Tools.Run(Tools.Adb(c), ["connect", addr], 8000);
        if (o.Contains("connected to") && Online(c).Any(d => d.Serial == addr)) return true;
        // つなげなかった（ペアリングしていないスマホなど）。unauthorized・offline のまま残さない
        Tools.Run(Tools.Adb(c), ["disconnect", addr], 3000);
        return false;
    }

    // 例: "adb-XXXX-abc	_adb-tls-connect._tcp	192.168.1.5:37123"（1 つ目が名前、2 つ目が IP:ポート）
    [GeneratedRegex(@"(\S+)\s+_adb-tls-connect\._tcp\.?\s+(\d{1,3}(?:\.\d{1,3}){3}:\d+)")]
    private static partial Regex MdnsConnect();
}
