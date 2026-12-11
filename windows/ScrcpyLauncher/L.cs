using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// 画面に出す文言の言語切り替え（日本語・英語・簡体字中国語）。
/// NativeAOT で軽く保つため、リソースファイルは使わず呼び出し側に 3 言語を並べて書く。
/// 言語は最初に使われたときに 1 回だけ決める（静的コンストラクター。ほかの静的初期化子から呼んでもよい）。
/// 設定で変えた言語は、DroidWindow を起動し直すと使われる
internal static partial class L
{
    public enum Lang { Ja, En, Zh }

    public static readonly Lang Current;

    static L()
    {
        // 設定ファイルの "language" を読む。Config.Load は L を使わないので、ここから呼んでも循環しない。
        // 壊れたファイルなどで読めなくても画面は出せるよう、失敗したら Windows に合わせる
        string? setting = null;
        try { setting = Config.Load().Language; } catch { }
        Current = Resolve(setting);
    }

    /// 使う言語を決める: 環境変数 DROIDWINDOW_LANG（テスト用）> 設定の language（"" は自動）> Windows の表示言語
    public static Lang Resolve(string? setting) =>
        Parse(Environment.GetEnvironmentVariable("DROIDWINDOW_LANG")) ?? Parse(setting) ?? WindowsLang();

    static Lang? Parse(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "ja" => Lang.Ja,
        "en" => Lang.En,
        "zh" => Lang.Zh,
        _ => null,
    };

    // 主言語 ID（LANGID の下位 10 ビット）: 0x11 = 日本語、0x04 = 中国語（繁体字の地域も簡体字で出す）
    static Lang WindowsLang() => (GetUserDefaultUILanguage() & 0x3FF) switch
    {
        0x11 => Lang.Ja,
        0x04 => Lang.Zh,
        _ => Lang.En,
    };

    /// 今の言語の文言を返す
    public static string T(string ja, string en, string zh) => For(Current, ja, en, zh);

    /// 指定の言語の文言を返す（言語を変えたとき、再起動前に新しい言語で出す・ショートカット名を決めるため）
    public static string For(Lang lang, string ja, string en, string zh) => lang switch
    {
        Lang.Ja => ja,
        Lang.Zh => zh,
        _ => en,
    };

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
