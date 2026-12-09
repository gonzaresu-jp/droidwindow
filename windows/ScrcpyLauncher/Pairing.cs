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
        if (!CodeFormat().IsMatch(code)) return L.T("ペア設定コード（6 桁の数字）を入れてください。", "Enter the pairing code (6 digits).", "请输入配对码（6 位数字）。");
        addr = addr.Trim();
        if (addr == "")
        {
            // 押した直後はまだ広告が届いていないことがあるので、少しだけ探し直す（利用者が押したときだけ・最長約 8 秒）
            for (int i = 0; i < 8 && addr == ""; i++)
            {
                if (i > 0) Thread.Sleep(1000);
                var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
                var m = PairingService().Match(mdns);
                if (m.Success) addr = m.Groups[1].Value;
            }
            if (addr == "")
                return L.T("スマホが見つかりませんでした。\n", "The phone was not found.\n", "找不到手机。\n") +
                       L.T("・スマホと PC が同じ Wi-Fi につながっているか\n", "• Are the phone and PC on the same Wi-Fi?\n", "・手机和电脑是否连接到同一 Wi-Fi\n") +
                       L.T("・スマホで「ペア設定コードによるデバイスのペア設定」の画面を開いたままか\n", "• Is the “Pair device with pairing code” screen still open on the phone?\n", "・手机上是否仍打开着“使用配对码配对设备”界面\n") +
                       L.T("を確かめてください。見つからない場合は、その画面の「IP アドレスとポート」を入れてください。", "If it still isn’t found, enter the “IP address & Port” shown on that screen.", "请检查以上两点。若仍找不到，请输入该界面上显示的“IP 地址和端口”。");
        }
        else if (!AddrFormat().IsMatch(addr))
            return L.T("IP アドレスとポートは 192.168.1.10:37000 のように入れてください。", "Enter the IP address and port like 192.168.1.10:37000.", "请按 192.168.1.10:37000 的格式输入 IP 地址和端口。");

        var (_, o) = Tools.Run(Tools.Adb(c), ["pair", addr, code], 30000);
        if (!o.Contains("Successfully paired"))
            return L.T("ペアリングできませんでした。コードが合っているか、スマホの画面が開いたままかを確かめてください。\n", "Pairing failed. Check that the code is correct and the screen is still open on the phone.\n", "配对失败。请确认配对码是否正确，以及手机上的界面是否仍打开着。\n") + o.Trim();

        // ペアリングできたら接続用の広告（_adb-tls-connect._tcp）に繋ぐ。広告が出るまで少し待つ。
        // USB が繋がっていると Connector.Resolve は USB を選ぶので、ここでは Wi-Fi に直接繋ぐ
        var ip = addr[..addr.LastIndexOf(':')];
        for (int i = 0; i < 5; i++)
        {
            if (i > 0) Thread.Sleep(2000);
            var (_, mdns) = Tools.Run(Tools.Adb(c), ["mdns", "services"]);
            foreach (Match m in ConnectService().Matches(mdns))
            {
                var target = m.Groups[1].Value;
                if (!target.StartsWith(ip + ":")) continue; // 同じ LAN の別のスマホには繋がない
                var (_, co) = Tools.Run(Tools.Adb(c), ["connect", target]);
                if (co.Contains("connected to"))
                    return L.T($"ペアリングして、Wi-Fi でつなぎました（{target}）。\n次からは、同じ Wi-Fi ならケーブルなしで使えます。", $"Paired and connected over Wi-Fi ({target}).\nFrom now on, you can use it without a cable on the same Wi-Fi.", $"已配对并通过 Wi-Fi 连接（{target}）。\n以后在同一 Wi-Fi 下无需数据线即可使用。");
            }
        }
        return L.T("ペアリングできましたが、まだ Wi-Fi でつながっていません。少し待ってから「更新」を押してください。", "Paired, but not connected over Wi-Fi yet. Wait a moment, then press “Refresh”.", "已配对，但尚未通过 Wi-Fi 连接。请稍候再点击“刷新”。");
    }

    [GeneratedRegex(@"^\d{6}$")]
    private static partial Regex CodeFormat();

    [GeneratedRegex(@"^\d{1,3}(?:\.\d{1,3}){3}:\d{1,5}$")]
    private static partial Regex AddrFormat();

    [GeneratedRegex(@"_adb-tls-connect\._tcp\.?\s+(\d{1,3}(?:\.\d{1,3}){3}:\d+)")]
    private static partial Regex ConnectService();

    [GeneratedRegex(@"_adb-tls-pairing\._tcp\.?\s+(\d{1,3}(?:\.\d{1,3}){3}:\d+)")]
    private static partial Regex PairingService();
}
