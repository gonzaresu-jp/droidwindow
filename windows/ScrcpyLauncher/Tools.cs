using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ScrcpyLauncher;

internal static partial class Tools
{
    /// 同梱の scrcpy の場所（dotnet publish -p:ScrcpyBundleDir=... で exe の隣に scrcpy フォルダーとして入れる）
    public static string BundledScrcpyDir => Path.Combine(AppContext.BaseDirectory, "scrcpy");
    /// 使う scrcpy のフォルダー（設定が空なら同梱のもの）
    public static string ScrcpyDir(Config c) => string.IsNullOrWhiteSpace(c.ScrcpyDir) ? BundledScrcpyDir : c.ScrcpyDir;
    public static string Adb(Config c) => Path.Combine(ScrcpyDir(c), "adb.exe");
    public static string Scrcpy(Config c) => Path.Combine(ScrcpyDir(c), "scrcpy.exe");

    /// コンソール窓を出さずに実行し、標準出力と標準エラーをまとめて返す
    public static (int code, string output) Run(string exe, IEnumerable<string> args, int timeoutMs = 15000)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "timeout"); }
        return (p.ExitCode, outTask.Result + errTask.Result);
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint hwnd, string text, string caption, uint type);

    /// 種類（ボタン・アイコン）を指定してメッセージを出す。押したボタンを返す
    public static int Box(string msg, uint type) => MessageBox(0, msg, "DroidWindow", type);

    /// エラーを表示する。トレイのキー処理（Ctrl+V など）からも出るので、前面の scrcpy の裏に隠れないよう
    /// 最前面（MB_TOPMOST）・前面に出す（MB_SETFOREGROUND）
    /// diag: 不具合の報告（Diag）に残すか。利用者が入れた値（接続先など）が入る文は残さない
    public static void Error(string msg, bool diag = true) { if (diag) Diag.Note("error: " + msg.Replace('\n', ' ')); MessageBox(0, msg, "DroidWindow", 0x10 | 0x10000 | 0x40000); }

    /// はい・いいえで聞く（MB_YESNO | MB_ICONQUESTION）。owner の上に出す。「はい」なら true
    public static bool Ask(nint owner, string msg) => MessageBox(owner, msg, "DroidWindow", 0x4 | 0x20) == 6;

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllocConsole();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int pid);

    /// WinExe なので、対話コマンドのときだけコンソールを持つ
    public static void EnsureConsole()
    {
        if (!AttachConsole(-1)) AllocConsole();
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(stdout);
        Console.SetError(stdout);
    }
}
