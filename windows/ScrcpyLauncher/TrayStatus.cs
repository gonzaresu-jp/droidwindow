using System.Runtime.InteropServices;
using static ScrcpyLauncher.Win32;

namespace ScrcpyLauncher;

/// トレイに出す「スマホとつながっているか」。
/// 起動直後はつなぎに行き（USB → 接続済み → 同じ Wi-Fi（mDNS）の順。予備の接続先（Tailscale など）には行かない）、
/// 見つかるまで 2 秒ごとに最大 30 秒探す（更新直後は adb が起きたばかりで、mDNS がスマホを見つけるまで数秒かかる）。
/// その後は adb devices を 15 秒ごとに見るだけにする（予備の接続先へは、アプリを開いたときだけつなぐ）。
/// 見えなくなったら「つなぎ直しています」にして 5 秒ごとに探し直し、30 秒見つからなければ「つながっていません」にする
/// （Android 12 の Xperia はスリープ・解除のたびにスマホ側の adb が再起動し、ポートが変わって約 15 秒切れる。XQ-BT44 で実測）
internal static unsafe partial class TrayStatus
{
    public enum State { Checking, Usb, Wifi, None, Reconnecting }

    public static volatile State Current = State.Checking;
    static nint _gray;
    static readonly object _lock = new();
    static bool _started;
    static volatile Action<State, State> _notify = (_, _) => { };

    /// 状態が変わったら notify（トレイのウィンドウへのメッセージ送り）を呼ぶ。別のスレッドで動く
    /// 2 回目以降の呼び出しは、知らせる先を差し替えるだけ（見張りのスレッドは 1 本だけ）
    /// channel: トレイのプロセスだけ true。スマホを見つけたら、アプリを開かなくても通り道（Channel）を作る
    /// （共有メニューの「PC にコピー」と通知の転送を、トレイを起動しただけで使えるようにする）
    public static void Start(Action<State, State> notify, bool channel = false)
    {
        if (channel) _channel = true;
        lock (_lock)
        {
            _notify = notify;
            if (_started) { notify(Current, Current); return; }
            _started = true;
        }
        new Thread(() =>
        {
            try
            {
                var cfg0 = Config.Load();
                // adb がまだ無い（初めての起動で、設定画面で scrcpy の場所を指定してもらう前）なら、置かれるまで待ってから探し始める
                // （先に始めると adb が無いまま「つながっていません」で終わり、指定したあとトレイに進んでも、最初の Wi-Fi の探索をしない）
                if (!File.Exists(Tools.Adb(cfg0)))
                {
                    Set(State.None, _notify);
                    while (!File.Exists(Tools.Adb(cfg0))) { _wake.WaitOne(2000); cfg0 = Config.Load(); }
                    Set(State.Checking, _notify);
                }
                var until = DateTime.UtcNow + Grace;
                string? s0;
                // 自動でつながない設定なら、探し続けない（見つかるはずがないので「探しています」のまま待たせない）
                while ((s0 = Connector.Resolve(cfg0, useFallback: false, deadline: until, discover: cfg0.AutoConnectWifi)) == null && cfg0.AutoConnectWifi && DateTime.UtcNow < until) Thread.Sleep(2000);
                Set(ToState(s0), _notify);
                if (s0 != null) Link(cfg0, [s0]);
            }
            catch { Set(State.None, _notify); }
            var lostAt = DateTime.MinValue;
            HashSet<string>? usbSeen = null; // 最初の回は、挿してあるものを覚えるだけ（トレイを起動し直しても、切ったスマホを戻さない）
            while (true)
            {
                _wake.WaitOne(Current == State.Reconnecting ? 5000 : 15000);
                try
                {
                    var cfg = Config.Load();
                    var devs = Connector.Online(cfg);
                    // 新しく USB でつないだスマホは、切っていても、また使う（ケーブルを挿したのは使いたいから）
                    var usbNow = devs.Where(x => !x.Tcp && !x.Emulator).Select(x => x.Serial).ToHashSet();
                    foreach (var s in usbSeen == null ? [] : usbNow.Where(s => !usbSeen.Contains(s)))
                        if (Phones.IsPaused(cfg, s)) { Phones.Unpause(Phones.HardwareOf(cfg, s)); cfg = Config.Load(); MainWindow.PostPhoneChanged(); }
                    usbSeen = usbNow;
                    // メニューの「切る」に出す、つながっているスマホ（メニューを開くたびに adb を呼ばないよう、ここで覚えておく）
                    OnlineHardware = devs.Select(x => Phones.HardwareOf(cfg, x.Serial)).OfType<string>().Distinct().ToList();
                    // 切ったスマホは覚え直さない（一覧から外したスマホが、USB を挿したままでも戻ってこないように）
                    foreach (var x in devs) if (!Phones.IsPaused(cfg, x.Serial)) Phones.Remember(cfg, x.Serial);
                    // 状態は使うスマホのもの（選んでいなければ、どれか）。切ったスマホは数えない
                    devs = devs.Where(x => !Phones.IsPaused(cfg, x.Serial)).ToList();
                    var mine = devs.Where(x => Phones.IsCurrent(cfg, x.Serial)).ToList();
                    if (mine.Count == 0 && Current == State.Reconnecting)
                    {
                        // つなぎ直している間だけ、mDNS でスマホの新しいポートを探してつなぐ
                        if (Connector.Resolve(cfg, useFallback: false, deadline: lostAt + Grace, discover: cfg.AutoConnectWifi) != null)
                        {
                            devs = Connector.Online(cfg).Where(x => !Phones.IsPaused(cfg, x.Serial)).ToList();
                            mine = devs.Where(x => Phones.IsCurrent(cfg, x.Serial)).ToList();
                        }
                    }
                    var d = mine.FirstOrDefault(x => !x.Tcp && !x.Emulator) ?? mine.FirstOrDefault(x => x.Tcp) ?? mine.FirstOrDefault();
                    if (d == null)
                    {
                        // 自動でつながない設定なら、つなぎ直しもしないので、すぐ「つながっていません」にする
                        if (Connected && cfg.AutoConnectWifi) { lostAt = DateTime.UtcNow; Set(State.Reconnecting, _notify); continue; }
                        if (Current == State.Reconnecting && DateTime.UtcNow - lostAt < Grace) continue;
                    }
                    Set(d == null ? State.None : d.Tcp ? State.Wifi : State.Usb, _notify);
                    // つながっている全部のスマホに通り道を作る（2 台目のスマホからも「PC にコピー」と通知の転送を使えるように）
                    if (_relink) { _relink = false; _linked.Clear(); }
                    Link(cfg, devs.Select(x => x.Serial).ToList());
                }
                catch { /* adb が無い・固まったなど。次の回にまた見る */ }
            }
        }) { IsBackground = true, Name = "TrayStatus" }.Start();
    }

    static readonly AutoResetEvent _wake = new(false);
    /// すぐ調べ直す（スマホを切った・つないだ・選んだとき）
    public static void Kick() => _wake.Set();

    /// 見張りのスレッドが最後に見た、つながっているスマホ（製造番号。切ったスマホも入る）
    public static volatile List<string> OnlineHardware = new();

    /// 起動直後に探し続ける時間・切れてから「つながっていません」にするまでの時間
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

    static volatile bool _channel;
    // 端末ごとの「次に通り道を作り直す時刻」と、続けて失敗した回数（見張りのスレッドだけが触る）
    static readonly Dictionary<string, (DateTime Next, int Fails)> _linked = new();
    static readonly TimeSpan Refresh = TimeSpan.FromMinutes(5);

    /// 新しく見つかった端末に通り道を作る。見えなくなった端末は忘れる（つなぎ直したら adb reverse が消えているので作り直す）。
    /// 一覧に残ったまま adb reverse や合言葉だけ消えることもある（adb の再起動、ヘルパーの更新）ので、作れた端末も 5 分ごとに作り直す。
    /// 失敗したら 1 分、2 分…と間を空けて（上限 15 分）試し直す（古いヘルパーなどに adb を呼び続けない）
    static void Link(Config cfg, List<string> online)
    {
        if (!_channel) return;
        foreach (var gone in _linked.Keys.Where(k => !online.Contains(k)).ToList()) _linked.Remove(gone);
        var now = DateTime.UtcNow;
        foreach (var s in online)
        {
            if (_linked.TryGetValue(s, out var e) && now < e.Next) continue;
            var r = Channel.LinkResult.Failed;
            try { r = Channel.Connect(cfg, s); }
            catch { /* ヘルパーが古い・adb が遅いなど */ }
            int fails = r == Channel.LinkResult.Failed ? Math.Min((e.Fails) + 1, 15) : 0;
            // もう一方の接続（USB と Wi-Fi）に通り道があるときは、そちらが切れたら早めに作れるよう 1 分後に試す（見えなくなった端末は Link が忘れるので、
            // 抜いた USB の代わりに Wi-Fi に作るのは最大 1 分後）
            _linked[s] = (now + r switch { Channel.LinkResult.Ok => Refresh, Channel.LinkResult.Shared => TimeSpan.FromMinutes(1), _ => TimeSpan.FromMinutes(fails) }, fails);
        }
    }

    /// ヘルパーを更新したあとなど、すぐに通り道を作り直してほしいとき（次の見張りの回で作る）
    public static void Relink() { _relink = true; Kick(); }
    static volatile bool _relink;

    static State ToState(string? serial)
    {
        if (serial == null) return State.None;
        return serial.Contains(':') || serial.Contains("_adb-tls-connect") ? State.Wifi : State.Usb;
    }

    static void Set(State s, Action<State, State> notify)
    {
        var old = Current;
        if (old == s) return;
        Current = s;
        Diag.Note($"status {old} -> {s}");
        notify(old, s);
    }

    public static string Text => TextFor(Current);

    public static string TextFor(State s) => s switch
    {
        State.Checking => L.T("スマホを探しています…", "Looking for your phone…", "正在查找手机…"),
        State.Reconnecting => L.T("スマホとつなぎ直しています…", "Reconnecting to your phone…", "正在重新连接手机…"),
        State.Usb => L.T("スマホとつながっています（USB）", "Connected to your phone (USB)", "已连接手机（USB）"),
        State.Wifi => L.T("スマホとつながっています（Wi-Fi）", "Connected to your phone (Wi-Fi)", "已连接手机（Wi-Fi）"),
        _ => L.T("スマホとつながっていません", "Not connected to your phone", "未连接手机"),
    };

    public static bool Connected => Current is State.Usb or State.Wifi;

    /// つながっていないときのアイコン（元のアイコンを灰色にしたもの）。作れなければ元のアイコン
    /// トレイのスレッドと、通知を出す裏のスレッド（Tray.Balloon）の両方から読むので、作るのは 1 回だけにする（ハンドルを作り捨てない）
    public static nint Icon
    {
        get
        {
            if (Connected) return SmallIcon;
            lock (_lock) return _gray != 0 ? _gray : _gray = MakeGray(SmallIcon);
        }
    }

    static nint MakeGray(nint icon)
    {
        if (!GetIconInfo(icon, out var ii)) return icon;
        try
        {
            if (ii.hbmColor == 0) return icon;
            BITMAP bm;
            if (GetObjectW(ii.hbmColor, sizeof(BITMAP), &bm) == 0) return icon;
            int w = bm.bmWidth, h = bm.bmHeight;
            var px = new uint[w * h];
            var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var dc = GetDC(0);
            try
            {
                fixed (uint* p = px)
                {
                    if (GetDIBits(dc, ii.hbmColor, 0, (uint)h, p, &bi, 0) == 0) return icon;
                    // アルファを持つアイコンの色は透明度を掛けた値なので、灰色も透明度を超えないようにする（縁ににじみが出ないように）。
                    // アルファが全部 0 のアイコンはマスクで描かれるので、色だけ変える
                    bool hasAlpha = px.Any(c => (c >> 24) != 0);
                    for (int i = 0; i < px.Length; i++)
                    {
                        uint c = px[i], a = c >> 24;
                        if (hasAlpha && a == 0) { px[i] = 0; continue; }
                        uint y = (((c >> 16) & 0xFF) * 77 + ((c >> 8) & 0xFF) * 150 + (c & 0xFF) * 29) >> 8;
                        y = y / 2 + 0x40; // 薄く（つながっていないことが分かるように）
                        if (hasAlpha) y = y * a / 255;
                        px[i] = (a << 24) | (y << 16) | (y << 8) | y;
                    }
                    var bmp = CreateBitmap(w, h, 1, 32, p);
                    var info = ii with { hbmColor = bmp };
                    var gray = CreateIconIndirect(in info);
                    DeleteObject(bmp);
                    return gray != 0 ? gray : icon;
                }
            }
            finally { ReleaseDC(0, dc); }
        }
        finally
        {
            if (ii.hbmColor != 0) DeleteObject(ii.hbmColor);
            if (ii.hbmMask != 0) DeleteObject(ii.hbmMask);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    record struct ICONINFO(int fIcon, int xHotspot, int yHotspot, nint hbmMask, nint hbmColor);
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public nint bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetIconInfo(nint icon, out ICONINFO info);
    [LibraryImport("user32.dll")] private static partial nint CreateIconIndirect(in ICONINFO info);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint h);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint h, nint dc);
    [LibraryImport("gdi32.dll")] private static partial int GetObjectW(nint h, int size, void* buf);
    [LibraryImport("gdi32.dll")] private static partial int GetDIBits(nint dc, nint bmp, uint start, uint lines, void* bits, BITMAPINFOHEADER* bi, uint usage);
    [LibraryImport("gdi32.dll")] private static partial nint CreateBitmap(int w, int h, uint planes, uint bpp, void* bits);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint h);
}
