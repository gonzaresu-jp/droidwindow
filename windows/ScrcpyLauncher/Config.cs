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
    public List<PinnedApp> PinnedApps { get; set; } = new();
    /// スマホの画面が消えていたら、アプリを開いても本体の画面は消えたままにする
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
    /// スマホの通知を PC の通知にも出す（ヘルパー 0.8.0 以降。通知の内容が PC に表示されるので既定はオフ）
    public bool ForwardNotifications { get; set; } = false;
    /// 画面の言語。"" = Windows の表示言語に合わせる（既定）、"ja" / "en" / "zh"。変えたら DroidWindow の再起動で反映（L.cs）
    public string Language { get; set; } = "";

    public static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "scrcpy-launcher");
    public static string FilePath => Path.Combine(Dir, "config.json");

    public static Config Load()
    {
        if (!File.Exists(FilePath)) return new Config();
        return JsonSerializer.Deserialize(File.ReadAllText(FilePath), ConfigJson.Default.Config) ?? new Config();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        // 一時ファイルに書いてから置き換える（書きかけのファイルを、ほかのプロセスやトレイが読まないように）
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, ConfigJson.Default.Config));
        File.Move(tmp, FilePath, overwrite: true);
    }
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
