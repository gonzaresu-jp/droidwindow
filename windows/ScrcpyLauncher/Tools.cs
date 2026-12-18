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

    /// コンソール窓を出さずに実行し、標準出力と標準エラーをまとめて返す（時間内に終わらなければ (-1, "timeout")）。
    /// adb がサーバーを起こしたときの案内（"* daemon not running; starting now…"）は標準エラーから除く
    public static (int code, string output) Run(string exe, IEnumerable<string> args, int timeoutMs = 15000)
    {
        var r = Exec(exe, args, timeoutMs);
        return r.TimedOut ? (-1, "timeout") : (r.Code, r.Stdout + WithoutAdbNotice(r.Stderr));
    }

    /// 標準出力だけを返す（値を読むとき。adb の案内や、スマホ側のコマンドの警告が値に混ざらないように）。時間内に終わらなければ (-1, "")
    public static (int code, string output) RunOut(string exe, IEnumerable<string> args, int timeoutMs = 15000)
    {
        var r = Exec(exe, args, timeoutMs);
        return r.TimedOut ? (-1, "") : (r.Code, r.Stdout);
    }

    readonly record struct Result(int Code, string Stdout, string Stderr, bool TimedOut);

    /// 終わってから出力を読み切るのを待つ時間。adb が起こしたサーバー（fork-server）が出力の口を受け継ぐと、
    /// 親の adb が終わっても読み終わらないので、いつまでも待たない（Session.Watch と同じ理由）
    const int DrainMs = 1000;

    static Result Exec(string exe, IEnumerable<string> args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var outBuf = new StringBuilder();
        var errBuf = new StringBuilder();
        var pumps = new[] { Pump(p.StandardOutput, outBuf), Pump(p.StandardError, errBuf) };
        if (!p.WaitForExit(timeoutMs))
        {
            // このプロセスだけを止める（子孫ごと止めると、この adb が起こした共有の adb サーバーまで落ち、
            // 開いている scrcpy のウィンドウと adb reverse が全部切れる）
            try { p.Kill(entireProcessTree: false); } catch { }
            Task.WaitAll(pumps, 500);
            return new(-1, Snapshot(outBuf), Snapshot(errBuf), true);
        }
        Task.WaitAll(pumps, DrainMs);
        return new(p.ExitCode, Snapshot(outBuf), Snapshot(errBuf), false);
    }

    static Task Pump(StreamReader r, StringBuilder sb) => Task.Run(async () =>
    {
        var buf = new char[4096];
        try
        {
            int n;
            while ((n = await r.ReadAsync(buf)) > 0) lock (sb) sb.Append(buf, 0, n);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { /* 待つのをやめて閉じた */ }
    });

    static string Snapshot(StringBuilder sb) { lock (sb) return sb.ToString(); }

    /// adb が自分のサーバーを起こしたときの案内の行を除く
    internal static string WithoutAdbNotice(string stderr)
    {
        if (!stderr.Contains("* daemon ")) return stderr;
        static bool Notice(string l) => l.TrimStart().StartsWith("* daemon not running", StringComparison.Ordinal)
                                     || l.TrimStart().StartsWith("* daemon started successfully", StringComparison.Ordinal);
        return string.Join('\n', stderr.Split('\n').Where(l => !Notice(l)));
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint hwnd, string text, string caption, uint type);

    /// 種類（ボタン・アイコン）を指定してメッセージを出す。押したボタンを返す
    public static int Box(string msg, uint type) => MessageBox(0, msg, "DroidWindow", type);

    /// エラーを表示する。トレイのキー処理（Ctrl+V など）からも出るので、前面の scrcpy の裏に隠れないよう
    /// 最前面（MB_TOPMOST）・前面に出す（MB_SETFOREGROUND）
    /// diag: 不具合の報告（Diag）に残すか。利用者が入れた値（接続先など）が入る文は残さない
    public static void Error(string msg, bool diag = true) => Error(0, msg, diag);

    /// 画面の操作から出すエラー。owner（の一番上のウィンドウ）の上に出し、閉じるまでその画面を操作できなくする
    /// （「保存」の連打や、表示中に画面を閉じられるのを防ぐ）。owner が 0 か、もう無ければ持ち主なしで出す
    public static void Error(nint owner, string msg, bool diag = true)
    {
        if (diag) Diag.Note("error: " + msg.Replace('\n', ' '));
        var top = owner != 0 && Win32.IsWindow(owner) ? Win32.GetAncestor(owner, 2 /* GA_ROOT */) : 0;
        MessageBox(top, msg, "DroidWindow", 0x10 | 0x10000 | 0x40000);
    }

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
