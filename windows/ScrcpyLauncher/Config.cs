using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScrcpyLauncher;

/// 設定ファイル形式の正本は shared/config.schema.json。
public sealed class Config
{
    /// scrcpy.exe と adb.exe があるフォルダ。空なら、このアプリに同梱の scrcpy（exe の隣の scrcpy フォルダー）を使う。
    /// 同梱の場所は絶対パスで保存しない（Store 版は更新のたびにインストール先が変わるため）
    public string ScrcpyDir { get; set; } = "";
    /// mDNS で見つからないときに試す接続先（例: Tailscale の "100.x.y.z:5555"）。tailnet 内のアドレスだけを書くこと
    public List<string> FallbackHosts { get; set; } = new();
    /// すべての起動に付ける追加の scrcpy 引数
    public List<string> ScrcpyArgs { get; set; } = new();
    /// アプリ起動時（--new-display）にだけ付ける追加引数
    public List<string> AppArgs { get; set; } = new();
    /// PC で開くアプリ。使うスマホを選んでいれば、そのスマホの一覧（Phones から読み替える。Load・Save を見る）
    public List<PinnedApp> PinnedApps { get; set; } = new();
    /// 使うスマホ（製造番号 ro.serialno）。"" なら見つかったスマホ（USB を優先）。選ぶと、ほかのスマホにはつながず、アプリの一覧もそのスマホのもの
    public string CurrentPhone { get; set; } = "";
    /// つないだことのあるスマホ（製造番号 → 名前と、そのスマホのアプリの一覧）。2 台以上あれば、ホームで使うスマホを選べる
    public Dictionary<string, PhoneInfo> Phones { get; set; } = new();
    /// 自動でつながないスマホ（製造番号）。「切る」「一覧から外す」で入り、USB でつなぐ・「つなぐ」・使うスマホに選ぶ・ペアリングで外れる
    public List<string> PausedPhones { get; set; } = new();

    // PinnedApps に今入っている一覧がどのスマホのものか（"" なら共通の一覧）と、共通の一覧（ファイルの pinnedApps）
    string _listFor = "";
    List<PinnedApp>? _shared;

    /// 使うスマホを選んでいれば、PinnedApps をそのスマホの一覧にする。まだ無ければ、共通の一覧を写して始める
    void SelectPhone()
    {
        if (CurrentPhone == "") return;
        _shared = PinnedApps;
        _listFor = CurrentPhone;
        PinnedApps = Phones.TryGetValue(CurrentPhone, out var p) && p.PinnedApps != null
            ? p.PinnedApps
            : _shared.Select(a => new PinnedApp { Name = a.Name, Package = a.Package, Size = a.Size, Window = a.Window }).ToList();
    }
    /// PC でアプリを開いている間は、スマホ本体の画面を消す（ヘルパー 0.9.17 以前は、消えていたときだけ）
    public bool KeepPhoneScreenOff { get; set; } = true;
    /// scrcpy 使用中に延長する画面タイムアウト（秒）。終了時に元の値へ戻る
    public int ScreenOffTimeoutSeconds { get; set; } = 3600;
    /// アプリのウィンドウ下部に Android のナビゲーションバーを出す
    public bool ShowNavigationBar { get; set; } = false;
    /// キーボードの送り方。"" / "uhid" = 物理キーボードとして送り、スマホ側の IME で変換する（既定）、
    /// "sdk" = PC の IME で確定した文字をテキストで送る（英数字のみ確実）
    public string Keyboard { get; set; } = "";
    /// 半角/全角キーで、スマホ側 IME の切り替えとして送る Android キーコード（211 = ZENKAKU_HANKAKU）
    public int ImeToggleKeycode { get; set; } = 211;
    /// アプリのウィンドウの位置と大きさを覚えて、次も同じ場所に開く
    public bool RememberWindow { get; set; } = true;
    /// スマホとの接続が切れて PC のウィンドウが閉じたら、つなぎ直して開き直す（トレイ常駐中）
    public bool AutoReconnect { get; set; } = true;
    /// トレイが Wi-Fi（mDNS）でスマホを見つけたら自分でつなぐか。オフでも、アプリを開くときはつなぐ
    public bool AutoConnectWifi { get; set; } = true;
    /// スマホの通知を PC の通知にも出す（ヘルパー 0.8.0 以降。通知の内容が PC に表示されるので既定はオフ）
    public bool ForwardNotifications { get; set; } = false;
    /// 通知の転送を、PC で開くアプリ（PinnedApps）だけにする。false はすべてのアプリ。
    /// 電話の着信（CALL）は着信専用の別の知らせなので、このフィルタの対象外（ForwardNotifications だけで決まる）
    public bool ForwardOnlyPinnedApps { get; set; } = false;
    /// 通知の転送がオンのとき、スマホに電話がかかってきて鳴っている間は、PC でも着信音を繰り返し鳴らす（ヘルパー 0.9.20 以降。Ringer）。
    /// オフなら、着信の通知を 1 回出すだけ。気づけることを優先して既定はオン
    public bool RingOnIncomingCall { get; set; } = true;
    /// 画面の言語。"" = Windows の表示言語に合わせる（既定）、"ja" / "en" / "zh"。変えたら DroidWindow の再起動で反映（L.cs）
    public string Language { get; set; } = "";

    /// 個人版（Store を通さない版）の設定のフォルダー
    static string PersonalDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "scrcpy-launcher");
    /// 設定のフォルダー。Store（MSIX）版では %APPDATA% への書き込みが仮想化され、「設定ファイルを開く」の場所に実体が無くなるので、
    /// 仮想化されない LocalState に置く（docs/MSIX.md）
    public static string Dir => DirFor(AppPackage.FamilyName);
    internal static string DirFor(string? familyName) => AppPackage.LocalStateOf(familyName) ?? PersonalDir;
    public static string FilePath => Path.Combine(Dir, "config.json");

    /// Store 版の初めての起動で、個人版の設定があれば 1 回だけ写す（個人版のファイルには触れない。写したあとは別々の設定になる）。
    /// 設定ファイルの有無で初めての起動かを見るので、それより前・Load より前に呼ぶ
    public static void ImportPersonal()
    {
        if (AppPackage.FamilyName != null) ImportOnce(PersonalDir, Dir);
    }

    /// from の config.json を to に写す。写したら true。to にもう設定があるか、前に写したことがあれば何もしない
    /// （印のファイルが無いと、Store 版の設定を消した・壊れて退避したあとの起動で、個人版の古い設定が黙って戻ってしまう）
    internal static bool ImportOnce(string from, string to)
    {
        var src = Path.Combine(from, "config.json");
        var dst = Path.Combine(to, "config.json");
        var mark = Path.Combine(to, "config.imported");
        if (File.Exists(dst) || File.Exists(mark) || !File.Exists(src)) return false;
        var tmp = dst + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            Directory.CreateDirectory(to);
            // 個人版が書き換えている最中だと読めないことがあるので、少し待って読み直す
            for (int i = 0; ; i++)
            {
                try { File.WriteAllBytes(tmp, File.ReadAllBytes(src)); break; }
                catch (Exception e) when (i < 5 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
            }
            // 上書きはしない（同時に起動したほかのプロセスが先に写した・保存した設定を消さない）
            File.Move(tmp, dst, overwrite: false);
            File.WriteAllBytes(mark, []);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 写せなくても、既定の設定で始められる
            Diag.Note("config import: " + e.GetType().Name);
            return false;
        }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// 設定ファイルが壊れていて読めなかったとき、その理由（Program が一度だけ知らせる）
    public static string? LoadError { get; private set; }

    public static Config Load()
    {
        if (!File.Exists(FilePath)) return new Config();
        string text = "";
        // ほかのプロセスが書き換えている最中だと読めないことがあるので、少し待って読み直す
        for (int i = 0; ; i++)
        {
            try { text = File.ReadAllText(FilePath); break; }
            catch (Exception e) when (i < 5 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        try
        {
            var c = JsonSerializer.Deserialize(text, ConfigJson.Default.Config) ?? new Config();
            c.Normalize();
            c.SelectPhone();
            return c;
        }
        catch (JsonException e)
        {
            // 手で書き換えて壊れたなど。壊れたファイルは config.json.broken として残し、既定の設定で動く
            // 移すのは 1 回だけ（別のプロセスが先に移していたら何もしない。写してから消すと、その間に保存された正しい設定を消しかねない）
            try { File.Move(FilePath, FilePath + ".broken", overwrite: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            LoadError = e.Message; // 文は Program が作る（Config.Load は L を使わない。L が言語を読むのに Config.Load を呼ぶため）
            return new Config();
        }
    }

    /// ファイルに "phones": null や "pinnedApps": [null] のように null が書いてあっても落ちないよう、既定の値に直す
    /// （System.Text.Json は null をそのまま入れるので、読んだあとで直す。直さないと起動のたびに落ちる）
    void Normalize()
    {
        ScrcpyDir ??= "";
        CurrentPhone ??= "";
        Keyboard ??= "";
        Language ??= "";
        FallbackHosts = Strings(FallbackHosts);
        ScrcpyArgs = Strings(ScrcpyArgs);
        AppArgs = Strings(AppArgs);
        PausedPhones = Strings(PausedPhones);
        PinnedApps = Apps(PinnedApps) ?? new();
        var phones = new Dictionary<string, PhoneInfo>();
        foreach (var (hw, p) in Phones ?? new())
            if (hw != null) phones[hw] = new PhoneInfo { Name = p?.Name ?? "", PinnedApps = Apps(p?.PinnedApps) };
        Phones = phones;

        static List<string> Strings(List<string>? l) => l?.Where(s => s != null).ToList() ?? new();
        static List<PinnedApp>? Apps(List<PinnedApp>? l) => l?.Where(a => a != null).Select(a =>
        {
            a.Name ??= ""; a.Package ??= ""; a.Size ??= ""; a.Window ??= "";
            return a;
        }).ToList();
    }

    /// 設定を読み、change で直して（直したら true を返す）保存する。ほかのスレッド・プロセスの Update と重ならないよう、
    /// 読んでから保存するまでの間は名前付きのミューテックスで守る（読み直す前に書かれた変更を、古い設定で上書きしないように）。
    /// change の中では時間のかかること（adb など）をしない
    public static void Update(Func<Config, bool> change)
    {
        using var m = new Mutex(false, @"Local\DroidWindowConfig");
        bool owned;
        // 持ち主が固まっていても、設定を保存できないままにはしない（5 秒待ったら守らずに進める）
        try { owned = m.WaitOne(5000); } catch (AbandonedMutexException) { owned = true; }
        try
        {
            var c = Load();
            if (change(c)) c.Save();
        }
        finally { if (owned) m.ReleaseMutex(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        // 一時ファイルに書いてから置き換える（書きかけのファイルを、ほかのプロセスやトレイが読まないように）
        // 一時ファイルの名前は毎回変える（トレイと画面が同時に保存しても、互いの書きかけを上書きしない）
        var tmp = FilePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            // 読み替えたスマホの一覧はそのスマホへ戻し、ファイルの pinnedApps は共通の一覧のままにする
            // （使うスマホを変えてから保存しても、前のスマホの一覧を新しいスマホに書かない）
            var mine = PinnedApps;
            if (_listFor != "")
            {
                if (!Phones.TryGetValue(_listFor, out var p)) Phones[_listFor] = p = new PhoneInfo();
                p.PinnedApps = mine;
                PinnedApps = _shared ?? new();
            }
            string json;
            try { json = JsonSerializer.Serialize(this, ConfigJson.Default.Config); }
            finally { PinnedApps = mine; }
            File.WriteAllText(tmp, json);
            // ほかのプロセスが読んでいる最中だと置き換えられないことがあるので、少し待って試し直す
            for (int i = 0; ; i++)
            {
                try { File.Move(tmp, FilePath, overwrite: true); return; }
                catch (Exception e) when (i < 10 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
            }
        }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}

public sealed class PhoneInfo
{
    /// 機種名（ro.product.model）。選ぶときに出す
    public string Name { get; set; } = "";
    /// このスマホで PC で開くアプリ。null なら共通の一覧（まだこのスマホを選んだことがない）
    public List<PinnedApp>? PinnedApps { get; set; }
}

public sealed class PinnedApp
{
    public string Name { get; set; } = "";
    public string Package { get; set; } = "";
    /// アプリの画面の大きさ（例 "1920x1080"）。空ならスマホと同じ。scrcpy の仮想ディスプレイは開いた後に大きさを変えられないため、アプリごとに決めておく
    public string Size { get; set; } = "";
    /// 最後に動かした・大きさを変えたときのウィンドウの位置と大きさ（"x,y,幅,高さ"、画面上の物理画素。中身の表示部分）。空なら scrcpy に任せる
    public string Window { get; set; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Config))]
internal partial class ConfigJson : JsonSerializerContext { }
