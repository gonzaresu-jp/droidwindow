using System.Diagnostics;

namespace ScrcpyLauncher;

/// トレイで開いた scrcpy を見守る（トレイのプロセスだけ）。
///  - スマホとの通り道（Channel）を作る
///  - 接続が切れて scrcpy が終わったら（終了コード 2）、つなぎ直して同じものを開き直す（設定でオフにできる）
/// scrcpy の終了を待つだけで、ポーリングはしない。つなぎ直すときだけ、最大 1 分のあいだ 5 秒おきに試す
internal static class Session
{
    /// scrcpy の終了コード: 0 = 閉じた、1 = 失敗、2 = 端末との接続が切れた（scrcpy の SCRCPY_EXIT_DISCONNECTED）
    const int ExitDisconnected = 2;
    static readonly TimeSpan RetryFor = TimeSpan.FromSeconds(60), RetryEvery = TimeSpan.FromSeconds(5);
    /// 開いてからこれより短い時間で切れたときは、つなぎ直さない（開いてはすぐ切れる、を繰り返さないため）
    static readonly TimeSpan MinUptime = TimeSpan.FromSeconds(30);

    /// 終わるまで待つので、スレッドプールではなく専用のスレッドで見守る
    public static void Track(Config cfg, string serial, string? package, bool record, Process p) =>
        new Thread(() =>
        {
            try { Channel.Connect(cfg, serial); }
            catch (Exception) { /* 通り道が無くても、アプリは使える */ }
            try { Watch(package, record, p); }
            catch (Exception e) { Tools.Error(e.Message); }
        }) { IsBackground = true, Name = "session" }.Start();

    static void Watch(string? package, bool record, Process p)
    {
        using (p)
        {
            p.WaitForExit();
            if (p.ExitCode != ExitDisconnected) return; // 閉じた・起動に失敗した
            if (p.ExitTime - p.StartTime < MinUptime)
            {
                Tray.Balloon(L.T("スマホとの接続が切れました", "Lost connection to the phone", "与手机的连接已断开"), L.T("開いてすぐに切れたので、つなぎ直しはしません。もう一度開いてください。", "It disconnected right after opening, so it won’t reconnect. Please open it again.", "打开后立即断开，因此不会重新连接。请再打开一次。"), null);
                return;
            }
        }
        var cfg = Config.Load();
        if (!cfg.AutoReconnect) return;
        Tray.Balloon(L.T("スマホとの接続が切れました", "Lost connection to the phone", "与手机的连接已断开"), L.T("つなぎ直しています（最大 1 分）…", "Reconnecting (up to 1 minute)…", "正在重新连接（最多 1 分钟）…"), null);
        var until = DateTime.UtcNow + RetryFor;
        while (DateTime.UtcNow < until)
        {
            Thread.Sleep(RetryEvery);
            if (Connector.Resolve(cfg) == null) continue;
            Launcher.Launch(Config.Load(), package, record); // 開き直した分も、また見守る
            return;
        }
        Tray.Balloon(L.T("スマホにつなぎ直せませんでした", "Couldn’t reconnect to the phone", "无法重新连接手机"), L.T("スマホの Wi-Fi やケーブルを確かめて、もう一度開いてください。", "Check the phone’s Wi-Fi or cable, then open it again.", "请检查手机的 Wi-Fi 或数据线，然后再打开一次。"), null);
    }
}
