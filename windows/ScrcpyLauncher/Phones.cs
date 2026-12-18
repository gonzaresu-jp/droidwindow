using System.Diagnostics;

namespace ScrcpyLauncher;

/// 複数のスマホ。adb の端末名（USB の製造番号や Wi-Fi の IP:ポート）から、どのスマホか（製造番号 ro.serialno）を調べ、
/// 使うスマホ（Config.CurrentPhone）を選ぶ
internal static class Phones
{
    static readonly Dictionary<string, (string? Hw, DateTime At)> _hw = new();
    static readonly HashSet<string> _remembered = new();

    /// 端末名 → 製造番号（分からなければ null）。Wi-Fi の IP:ポートは別のスマホに使い回されることがあるので、10 分で調べ直す。
    /// 調べられなかった（adb が一時的に返事をしなかった・つないだ直後など）ときは、30 秒で調べ直す
    /// （10 分覚えると、その間「使うスマホ」「切ったスマホ」の判定と、USB を挿し直したときの「切る」の解除が効かない）
    public static string? HardwareOf(Config cfg, string serial)
    {
        lock (_hw)
            if (_hw.TryGetValue(serial, out var e) && DateTime.UtcNow - e.At < (e.Hw == null ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10))) return e.Hw;
        var hw = Channel.HardwareSerial(cfg, serial);
        lock (_hw) _hw[serial] = (hw, DateTime.UtcNow);
        return hw;
    }

    /// 使うスマホか（選んでいなければ、どのスマホも使う）
    public static bool IsCurrent(Config cfg, string serial) => cfg.CurrentPhone == "" || HardwareOf(cfg, serial) == cfg.CurrentPhone;

    /// 切った（自動でつながない）スマホか
    public static bool IsPaused(Config cfg, string serial) =>
        cfg.PausedPhones.Count > 0 && HardwareOf(cfg, serial) is { } hw && cfg.PausedPhones.Contains(hw);

    /// つないで使ってよいスマホか（使うスマホで、切っていない）
    public static bool Usable(Config cfg, string serial) => IsCurrent(cfg, serial) && !IsPaused(cfg, serial);

    /// mDNS の名前が、切ったスマホのものか
    public static bool MdnsPaused(Config cfg, string name) => cfg.PausedPhones.Any(hw => MdnsNameIs(name, hw));

    /// mDNS の名前（adb-<製造番号>-xxxxxx）が、そのスマホのものか
    public static bool MdnsNameIs(string name, string hw) => name.StartsWith("adb-" + hw + "-", StringComparison.Ordinal);

    /// つないだスマホを覚える（2 台以上になったら、ホームとトレイで使うスマホを選べる）
    public static void Remember(Config cfg, string serial)
    {
        lock (_remembered) if (_remembered.Contains(serial)) return;
        var hw = HardwareOf(cfg, serial);
        if (hw == null) return; // 調べられなかった（あとでまた調べる）
        lock (_remembered) _remembered.Add(serial);
        if (Config.Load().Phones.ContainsKey(hw)) return;
        // 機種名を聞くのは（最大 15 秒かかることがあるので）設定を読み書きする間の外で。書くときに読み直す
        // （待っている間にほかの画面・プロセスが保存した変更を、古い設定で上書きしないように）
        var model = Tools.RunOut(Tools.Adb(cfg), ["-s", serial, "shell", "getprop", "ro.product.model"]).output.Trim();
        Config.Update(c =>
        {
            if (c.Phones.ContainsKey(hw)) return false;
            c.Phones[hw] = new PhoneInfo { Name = model.Length > 0 ? model : hw };
            return true;
        });
    }

    /// 選べるスマホ（2 台以上のときだけ選ぶ意味がある）
    public static List<(string Hw, string Name)> Known(Config cfg) =>
        cfg.Phones.Select(p => (p.Key, p.Value.Name.Length > 0 ? p.Value.Name : p.Key)).OrderBy(p => p.Item2).ToList();

    /// 使うスマホを変える（"" は自動）。アプリの一覧はそのスマホのものになる。切っていたスマホを選んだら、またつなぐ
    public static void Select(string hw)
    {
        Config.Update(c =>
        {
            // 選んであるスマホを切っていたら、また使う
            if (c.CurrentPhone == hw) return hw != "" && c.PausedPhones.Remove(hw);
            c.Save(); // 今のスマホの一覧を、そのスマホへ戻してから
            var n = Config.Load();
            n.CurrentPhone = hw;
            n.PausedPhones.Remove(hw);
            n.Save();
            return false;
        });
    }

    /// 切る。そのスマホで開いている PC のウィンドウを閉じ、Wi-Fi の接続を切って、自動ではつながないようにする。
    /// USB の接続は PC からは切れないので、USB でつながっていたら false（ケーブルを抜いてもらう）
    public static bool Disconnect(string hw)
    {
        Config.Update(c => { if (c.PausedPhones.Contains(hw)) return false; c.PausedPhones.Add(hw); return true; });
        var c = Config.Load();
        // ウィンドウの閉じるボタンと同じように閉じる（つなぎ直しはしない）。
        // PID が別のプロセスに使い回されていたら触らない（トレイが開いた scrcpy で、起動時刻も同じときだけ）
        var mine = Launcher.Windows.Where(w => HardwareOf(c, w.Value.Serial) == hw).Select(w => w.Key).ToList();
        foreach (var pid in mine)
            try { using var p = Launcher.OurProcess(pid); p?.CloseMainWindow(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { /* もう閉じていた */ }
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < until && mine.Any(Launcher.Windows.ContainsKey)) Thread.Sleep(200);
        // 閉じなかったウィンドウ（最小化していて閉じる指示が届かないなど）は終わらせる（USB だと、接続を切っても閉じないため）
        foreach (var pid in mine.Where(Launcher.Windows.ContainsKey))
            try { using var p = Launcher.OurProcess(pid); p?.Kill(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        bool usb = false;
        foreach (var d in Connector.Online(c))
        {
            if (HardwareOf(c, d.Serial) != hw) continue;
            if (d.Tcp) Tools.Run(Tools.Adb(c), ["disconnect", d.Serial], 3000);
            else
            {
                usb = true;
                Channel.Unlink(c, d.Serial); // USB はつながったままなので、通り道（通知・PC にコピー）を外す
            }
        }
        return !usb;
    }

    /// 一覧から外す。切ってから、覚えていたこと（名前とアプリの一覧）を消す。また USB でつなぐかペアリングすれば、一覧に戻る
    public static bool Forget(string hw)
    {
        bool cut = Disconnect(hw);
        if (Config.Load().CurrentPhone == hw) Select(""); // 使うスマホだったら自動に戻す（一覧を書き戻す先を、そのスマホから外す）
        Config.Update(c => c.Phones.Remove(hw));
        // また USB でつないだら、覚え直せるように
        lock (_hw) lock (_remembered) _remembered.RemoveWhere(s => _hw.TryGetValue(s, out var e) && e.Hw == hw);
        return cut;
    }

    /// 切ったスマホを、またつなぐ（同じ Wi-Fi にいれば、すぐ探してつなぐ）
    public static bool Resume(string hw)
    {
        Unpause(hw);
        return Connector.ConnectPhone(Config.Load(), hw);
    }

    /// 自動でつながないスマホから外す（USB でつないだ・ペアリングした・選んだとき）
    public static void Unpause(string? hw)
    {
        if (hw == null) return;
        Config.Update(c => c.PausedPhones.Remove(hw));
    }
}
