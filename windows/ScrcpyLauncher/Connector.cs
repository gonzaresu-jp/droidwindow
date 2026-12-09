using System.Text.RegularExpressions;

namespace ScrcpyLauncher;

/// design.md §3.1 のフォールバック式接続。返り値は scrcpy に -s で渡すシリアル（見つからなければ null）
internal static partial class Connector
{
    public sealed record Device(string Serial, bool Tcp);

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
    public static string? Resolve(Config c, Action<string>? log = null, bool useFallback = true)
    {
        log ??= _ => { };
        // 1. USB 接続中  2. すでに TCP/IP 接続済み
        var devs = Online(c);
        var usb = devs.FirstOrDefault(d => !d.Tcp);
        if (usb != null) { log($"USB: {usb.Serial}"); return usb.Serial; }
        var tcp = devs.FirstOrDefault(d => d.Tcp);
        if (tcp != null) { log(L.T($"接続済み: {tcp.Serial}", $"Already connected: {tcp.Serial}", $"已连接：{tcp.Serial}")); return tcp.Serial; }

        // 3. 同一 LAN: mDNS でペアリング済み端末の「現在の」ポートを拾う
        var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
        foreach (Match m in MdnsConnect().Matches(mdns))
        {
            var addr = m.Groups[1].Value;
            log(L.T($"mDNS: {addr} に接続", $"mDNS: connecting to {addr}", $"mDNS：正在连接 {addr}"));
            if (TryConnect(c, addr)) return addr;
        }

        // 4. 家の外: tailnet IP + 固定ポート（config の fallbackHosts）
        foreach (var host in useFallback ? c.FallbackHosts : [])
        {
            log(L.T($"フォールバック: {host} に接続", $"Fallback: connecting to {host}", $"备用：正在连接 {host}"));
            if (TryConnect(c, host)) return host;
        }
        return null;
    }

    static bool TryConnect(Config c, string addr)
    {
        var (_, o) = Tools.Run(Tools.Adb(c), ["connect", addr], 8000);
        if (!o.Contains("connected to")) return false;
        return Online(c).Any(d => d.Serial == addr);
    }

    // 例: "adb-XXXX-abc	_adb-tls-connect._tcp	192.168.1.5:37123"
    [GeneratedRegex(@"_adb-tls-connect\._tcp\.?\s+(\d{1,3}(?:\.\d{1,3}){3}:\d+)")]
    private static partial Regex MdnsConnect();
}
