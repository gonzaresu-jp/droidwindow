using System.Diagnostics;

namespace ScrcpyLauncher;

/// スタートメニュー「Phone」とスタートアップのショートカット管理。
/// 作成時だけの処理なので、COM を AOT で抱えず PowerShell に任せる
internal static partial class Shortcut
{
    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Phone");
    static string StartupLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "phonelaunch.lnk");
    // ショートカット名は表示言語に合わせる。言語が変わったときに古い名前のものが残らないよう、Sync で他の言語の名前は消す
    static readonly string[][] FixedNames = [["スマホの画面", "Phone screen", "手机屏幕"], ["phonelaunch（トレイ）", "phonelaunch (tray)", "phonelaunch（托盘）"]];

    /// MSIX 版は exe の場所がバージョンごとに変わるので、ショートカットは実行エイリアスを指す
    public static bool Packaged => AppPackage.FamilyName != null;
    static string TargetExe => Packaged
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\phonelaunch.exe")
        : Environment.ProcessPath!;

    /// Store（MSIX）版はスタートアップフォルダーを使わず、マニフェストの StartupTask（引数 tray）で起動する。
    /// 既定はオフ（利用者が選ばないうちに常駐させない）。オン・オフは Windows の設定（アプリ → スタートアップ）で切り替える
    /// （スタートアップフォルダーのショートカットは、アプリを消しても残ってしまうため）
    public static bool StartupEnabled => !Packaged && File.Exists(StartupLnk);

    public static void OpenStartupSettings() =>
        Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });

    public static void SetStartup(bool on)
    {
        if (Packaged) { OpenStartupSettings(); return; }
        if (on) Make(StartupLnk, "tray");
        else Delete(StartupLnk);
    }

    /// ピン留めの増減に合わせてスタートメニューのショートカットを作成・削除する
    public static void Sync(IEnumerable<PinnedApp> before, IEnumerable<PinnedApp> after)
    {
        foreach (var gone in before.Where(b => after.All(a => a.Package != b.Package)))
            Delete(PathFor(gone.Name));
        // アプリと同じアイコンにする（スマホのヘルパーから取得。繋がっていなければ phonelaunch のアイコンのまま）
        var cfg = Config.Load();
        var serial = Connector.Resolve(cfg);
        // 他の言語の固定名を先に消す（アプリを作った後だと、同じ名前のアプリのショートカットを消してしまうため）。
        // 存在の確認はしない（MSIX 版ではアプリ本体から本物の場所が見えないことがある。Delete は無ければ何もしない）
        var appNames = after.Select(a => PathFor(a.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var names in FixedNames)
            foreach (var other in names.Where(n => n != L.T(names[0], names[1], names[2])).Select(PathFor).Where(p => !appNames.Contains(p))) Delete(other);
        foreach (var app in after)
            Make(PathFor(app.Name), $"app {app.Package}", serial == null ? null : Helper.IconFile(cfg, serial, app.Package));
        Make(PathFor(L.T(FixedNames[0][0], FixedNames[0][1], FixedNames[0][2])), "");
        Make(PathFor(L.T(FixedNames[1][0], FixedNames[1][1], FixedNames[1][2])), "tray");
    }

    static string PathFor(string name) =>
        Path.Combine(Folder, string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".lnk");

    static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    static void Make(string lnk, string arguments, string? icon = null)
    {
        var exe = TargetExe;
        // フォルダー作成も PowerShell 側で行う。MSIX 版ではアプリ本体が AppData に作ったフォルダーは仮想化され、
        // 本物の場所に現れないため（子プロセスの PowerShell は本物の場所に書ける。実測）
        var script = "New-Item -ItemType Directory -Force -Path " + Q(Path.GetDirectoryName(lnk)!) + " | Out-Null;"
                   + "$s=(New-Object -ComObject WScript.Shell).CreateShortcut(" + Q(lnk) + ");"
                   + "$s.TargetPath=" + Q(exe) + ";$s.Arguments=" + Q(arguments) + ";"
                   + "$s.WorkingDirectory=" + Q(Path.GetDirectoryName(exe)!) + ";"
                   + (icon != null ? "$s.IconLocation=" + Q(icon + ",0") + ";" : "") + "$s.Save()";
        RunPs(script);
    }

    /// MSIX 版ではアプリ本体からの削除も仮想化されうるので、作成と同じく PowerShell 側で消す
    static void Delete(string lnk) => RunPs("Remove-Item -Force -ErrorAction SilentlyContinue -LiteralPath " + Q(lnk));

    static void RunPs(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) psi.ArgumentList.Add(a);
        Process.Start(psi)!.WaitForExit();
    }
}
