using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// 画面に出す文言の言語切り替え（日本語・英語・簡体字中国語）。
/// NativeAOT で軽く保つため、リソースファイルは使わず呼び出し側に 3 言語を並べて書く。
/// 言語は最初に使われたときに 1 回だけ決める（静的コンストラクター。ほかの静的初期化子から呼んでもよい）
internal static partial class L
{
    public enum Lang { Ja, En, Zh }

    public static readonly Lang Current;

    static L()
    {
        // テスト用の上書き: PHONELAUNCH_LANG=ja|en|zh
        switch (Environment.GetEnvironmentVariable("PHONELAUNCH_LANG")?.Trim().ToLowerInvariant())
        {
            case "ja": Current = Lang.Ja; return;
            case "en": Current = Lang.En; return;
            case "zh": Current = Lang.Zh; return;
        }
        // 主言語 ID（LANGID の下位 10 ビット）: 0x11 = 日本語、0x04 = 中国語（繁体字の地域も簡体字で出す）
        Current = (GetUserDefaultUILanguage() & 0x3FF) switch
        {
            0x11 => Lang.Ja,
            0x04 => Lang.Zh,
            _ => Lang.En,
        };
    }

    /// 今の言語の文言を返す
    public static string T(string ja, string en, string zh) => Current switch
    {
        Lang.Ja => ja,
        Lang.Zh => zh,
        _ => en,
    };

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
