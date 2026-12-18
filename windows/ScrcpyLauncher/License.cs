using System.Diagnostics;
using Windows.Services.Store;

namespace ScrcpyLauncher;

/// Microsoft Store 版のライセンス（7 日の体験版と、買った版）。
/// Store の体験版は、期限が来ても Windows はアプリを止めないので、アプリが自分で Store のライセンスを読んで止める。
/// 期限が来たら、アプリのウィンドウ・スマホの画面・録画を開かず、通知の転送と「PC にコピー」も受け取らない（ホーム・設定・トレイは使える）。
/// Store を通さない版（個人版のインストーラー・ソースからのビルド）は、いつも制限なし。
///
/// 試すとき: 環境変数 DROIDWINDOW_LICENSE_SIM に「trial:3」（体験版・残り 3 日。1〜30）か「expired」（体験期間が終わった）を入れる。
/// Store 版では「expired」だけが効く（制限を外す向きには使えない）。
static class License
{
    public enum Kind { Full, Trial, Expired }

    public readonly record struct Info(Kind Kind, DateTimeOffset Expires)
    {
        /// 体験版の残りの日数（切り上げ。最後の日は 1）
        public int DaysLeft => Math.Max(1, (int)Math.Ceiling((Expires - DateTimeOffset.Now).TotalDays));
    }

    const string StoreId = "9NC0GJDDTRMT";
    static readonly Info Full = new(Kind.Full, DateTimeOffset.MaxValue);
    static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    static readonly object _gate = new();
    static Info? _cache;
    static DateTime _cachedAt;

    /// 今のライセンス。Store に聞くのは 10 分に 1 回まで（fresh なら聞き直す。最大 5 秒待つ）。
    /// 画面のスレッドから呼ぶときは Cached を使う（Store の応答を待たせない）
    public static Info Current(bool fresh = false)
    {
        if (Simulated() is { } sim) return sim;
        if (!Shortcut.Packaged) return Full;
        lock (_gate)
        {
            // 覚えている体験版の期限を過ぎたら、10 分たっていなくても Store に聞き直す（Cached は期限切れを Expired に読み替えて返すので、
            // ここでは読み替える前の値を見る）
            if (!fresh && _cache is { } c && !PastTrial(c) && DateTime.UtcNow - _cachedAt < CacheFor) return c;
        }
        var info = Query();
        lock (_gate) { _cache = info; _cachedAt = DateTime.UtcNow; }
        // Store が答えず、前に覚えた体験版のままのときも、期限を過ぎていれば「終わった」（画面の表示と同じにする）
        return PastTrial(info) ? info with { Kind = Kind.Expired } : info;
    }

    static bool PastTrial(Info i) => i.Kind == Kind.Trial && DateTimeOffset.Now >= i.Expires;

    /// Store に聞かずに分かる分だけ（まだ聞いていなければ「制限なし」として扱う。トレイが起動時に聞きに行く）。
    /// 覚えている体験版の期限を過ぎていたら、聞き直すまでもなく「終わった」
    public static Info Cached()
    {
        if (Simulated() is { } sim) return sim;
        if (!Shortcut.Packaged) return Full;
        Info i;
        lock (_gate) i = _cache ?? Full;
        return PastTrial(i) ? i with { Kind = Kind.Expired } : i;
    }

    public static bool Expired => Current().Kind == Kind.Expired;

    /// トレイの起動時: 裏で Store に聞き、分かったら知らせる（ホームの「購入…」の表示を合わせる）
    public static void RefreshInBackground(Action changed)
    {
        if (!Shortcut.Packaged && Simulated() == null) return;
        new Thread(() =>
        {
            var before = Cached();
            var now = Current(fresh: true);
            if (now != before) changed();
        }) { IsBackground = true, Name = "license" }.Start();
    }

    static Info Query()
    {
        try
        {
            var t = StoreContext.GetDefault().GetAppLicenseAsync().AsTask();
            // Store が応答しないとき（サービスが止まっているなど）は、前に分かった状態か「制限なし」にする（買った人を止めないため）
            if (!t.Wait(TimeSpan.FromSeconds(5))) lock (_gate) return _cache ?? Full;
            var lic = t.Result;
            // Store から入れていない（開発中に手で入れた MSIX など）ときは、Store のライセンスが無い。制限しない
            if (string.IsNullOrEmpty(lic.SkuStoreId)) return Full;
            if (!lic.IsTrial) return lic.IsActive ? Full : new Info(Kind.Expired, DateTimeOffset.MinValue); // 払い戻しなどで無効になった
            // 体験版。期限を過ぎてから IsActive が false になるまで数時間かかることがあるので、期限の日時でも見る
            return !lic.IsActive || DateTimeOffset.Now >= lic.ExpirationDate
                ? new Info(Kind.Expired, lic.ExpirationDate)
                : new Info(Kind.Trial, lic.ExpirationDate);
        }
        catch (Exception)
        {
            // ライセンスを読めない（Store が無い環境など）。買った人を止めないよう、制限しない
            lock (_gate) return _cache ?? Full;
        }
    }

    static Info? Simulated()
    {
        var v = Environment.GetEnvironmentVariable("DROIDWINDOW_LICENSE_SIM");
        if (string.IsNullOrEmpty(v)) return null;
        if (v == "expired") return new Info(Kind.Expired, DateTimeOffset.Now.AddDays(-1));
        // Store 版では体験中のふりはさせない（期限が過ぎた人が制限を外せてしまう）
        if (!Shortcut.Packaged && v.StartsWith("trial:") && int.TryParse(v[6..], out var days) && days is > 0 and <= 30)
            return new Info(Kind.Trial, DateTimeOffset.Now.AddDays(days).AddMinutes(-1));
        return null;
    }

    /// 購入の画面（Store のアプリのこのアプリのページ）を開く。買うとライセンスが変わり、次に開くときから使える
    public static void OpenStore()
    {
        lock (_gate) _cachedAt = DateTime.MinValue; // 戻ってきたら聞き直す
        // Store の製品 ID（Partner Center で予約した DroidWindow。windows/msix/AppxManifest.xml）
        var url = Shortcut.Packaged
            ? "ms-windows-store://pdp/?ProductId=" + StoreId
            : "https://apps.microsoft.com/detail/" + StoreId; // Store 版でない（試しに DROIDWINDOW_LICENSE_SIM を入れたとき）
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Tools.Error(e.Message); }
    }

    /// 開こうとしたら体験期間が終わっていたとき。「はい」で Store を開く
    public static void ShowExpired()
    {
        const uint MB_YESNO = 0x4, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000, IDYES = 6;
        var r = Tools.Box(
            L.T("7 日間の体験期間が終わりました。\nDroidWindow を購入すると、また PC でスマホのアプリを開けます（通知の転送・「PC にコピー」も使えます）。\n\nMicrosoft Store で購入しますか？",
                "Your 7-day trial has ended.\nBuy DroidWindow to keep opening your phone’s apps on the PC (notification forwarding and “Copy to PC” too).\n\nOpen the Microsoft Store to buy it?",
                "7 天试用期已结束。\n购买 DroidWindow 后，即可继续在电脑上打开手机应用（也可使用通知转发和“复制到电脑”）。\n\n要在 Microsoft Store 中购买吗？"),
            MB_YESNO | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST);
        if (r == IDYES) OpenStore();
    }

    /// ホームの「購入…」ボタンとトレイのメニューの文字
    public static string BuyLabel(Info i) => i.Kind == Kind.Expired
        ? L.T("購入…（体験期間終了）", "Buy… (trial ended)", "购买…（试用已结束）")
        : L.T($"購入…（体験版・残り {i.DaysLeft} 日）", $"Buy… (trial, {i.DaysLeft} day{(i.DaysLeft == 1 ? "" : "s")} left)", $"购买…（试用版，剩余 {i.DaysLeft} 天）");
}
