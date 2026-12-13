using System.Diagnostics;

namespace ScrcpyLauncher;

/// スタートメニュー「DroidWindow」とスタートアップのショートカット管理。
/// 作成時だけの処理なので、COM を AOT で抱えず PowerShell に任せる
internal static partial class Shortcut
{
    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DroidWindow");
    // 名前を phonelaunch から DroidWindow に変える前のフォルダー。中のショートカットを新しいフォルダーへ移す
    static string OldFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Phone");
    static string StartupLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "DroidWindow.lnk");
    // exe の名前を DroidWindow.exe に変える前のもの（個人版）。MigrateOldExe で移す
    const string OldExeName = "phonelaunch.exe";
    static string OldStartupLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "phonelaunch.lnk");
    // ショートカット名は表示言語に合わせる。言語が変わったときに古い名前のものが残らないよう、Sync で他の言語の名前は消す
    static readonly string[][] FixedNames = [["スマホの画面", "Phone screen", "手机屏幕"], ["DroidWindow（トレイ）", "DroidWindow (tray)", "DroidWindow（托盘）"]];
    static readonly string[] OldTrayNames = ["phonelaunch（トレイ）", "phonelaunch (tray)", "phonelaunch（托盘）"];

    /// MSIX 版は exe の場所がバージョンごとに変わるので、ショートカットは実行エイリアスを指す
    public static bool Packaged => AppPackage.FamilyName != null;
    static string TargetExe => Packaged
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\DroidWindow.exe")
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

    /// ピン留めの増減に合わせてスタートメニューのショートカットを作成・削除する。
    /// lang: 固定の名前（「スマホの画面」など）に使う言語。省略すると今の画面の言語（設定で言語を変えた直後は、新しい言語を渡す）
    public static void Sync(IEnumerable<PinnedApp> before, IEnumerable<PinnedApp> after, L.Lang? lang = null)
    {
        var lg = lang ?? L.Current;
        foreach (var gone in before.Where(b => after.All(a => a.Package != b.Package)))
            Delete(PathFor(gone.Name));
        // アプリと同じアイコンにする（スマホのヘルパーから取得。繋がっていなければ DroidWindow のアイコンのまま）
        var cfg = Config.Load();
        var serial = Connector.Resolve(cfg, useFallback: cfg.AutoConnectWifi, discover: cfg.AutoConnectWifi); // 画面を見ただけではつなぎに行かない（自動でつなぐ設定がオフのとき）
        // 他の言語の固定名を先に消す（アプリを作った後だと、同じ名前のアプリのショートカットを消してしまうため）。
        // 存在の確認はしない（MSIX 版ではアプリ本体から本物の場所が見えないことがある。Delete は無ければ何もしない）
        var appNames = after.Select(a => PathFor(a.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var names in FixedNames)
            foreach (var other in names.Where(n => n != L.For(lg, names[0], names[1], names[2])).Select(PathFor).Where(p => !appNames.Contains(p))) Delete(other);
        foreach (var app in after)
            Make(PathFor(app.Name), $"app {app.Package}", serial == null ? null : Helper.IconFile(cfg, serial, app.Package));
        Make(PathFor(L.For(lg, FixedNames[0][0], FixedNames[0][1], FixedNames[0][2])), "");
        Make(PathFor(L.For(lg, FixedNames[1][0], FixedNames[1][1], FixedNames[1][2])), "tray");
    }

    static string PathFor(string name) => PathIn(Folder, name);
    static string PathIn(string folder, string name) =>
        Path.Combine(folder, string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".lnk");

    /// 旧フォルダー「Phone」が残っていれば、その中の自分のショートカット（リンク先がこの exe・実行エイリアスのもの）だけを
    /// 新しいフォルダーへ移す（旧トレイ名のものは消して、新しい名前で作り直す）。ほかのファイルには触れず、空になったらフォルダーも消す。
    /// スマホにはつながない（アイコンはショートカットに入っているものをそのまま使う）。PowerShell を 1 回起動するだけ
    public static void MigrateOldFolder()
    {
        if (!Directory.Exists(OldFolder)) return;
        var oldTray = string.Join(",", OldTrayNames.Select(Q));
        RunPs("$o=" + Q(OldFolder) + ";$n=" + Q(Folder) + ";$exe=" + Q(TargetExe) + ";$old=@(" + oldTray + ");"
            + "$sh=New-Object -ComObject WScript.Shell;$tray=$false;"
            + "Get-ChildItem -LiteralPath $o -Filter *.lnk -Force | ForEach-Object {"
            + "  if ($sh.CreateShortcut($_.FullName).TargetPath -ieq $exe) {"
            + "    if ($old -contains $_.BaseName) { Remove-Item -LiteralPath $_.FullName -Force; $tray=$true }"
            + "    else { New-Item -ItemType Directory -Force -Path $n | Out-Null; Move-Item -LiteralPath $_.FullName -Destination (Join-Path $n $_.Name) -Force } } };"
            + "if (-not (Get-ChildItem -LiteralPath $o -Force)) { Remove-Item -LiteralPath $o -Force };"
            + "if ($tray) { exit 3 }", out var code);
        if (code == 3) Make(PathFor(L.T(FixedNames[1][0], FixedNames[1][1], FixedNames[1][2])), "tray");
    }

    /// 個人版で、exe の名前を変える前の phonelaunch.exe が同じフォルダーに残っていれば（新しい版を上書きで入れたとき）、
    /// それを指すショートカットを DroidWindow.exe に向け直し、古い exe を消す。見るのはスタートメニューの DroidWindow・スタートアップ・
    /// デスクトップ・タスクバーのピン留めだけ。スタートアップの phonelaunch.lnk は DroidWindow.lnk に名前も変える
    public static void MigrateOldExe()
    {
        if (Packaged) return;
        var exe = Environment.ProcessPath!;
        var old = Path.Combine(Path.GetDirectoryName(exe)!, OldExeName);
        if (string.Equals(old, exe, StringComparison.OrdinalIgnoreCase) || !File.Exists(old)) return;
        // 名前を変える前のスタートメニューのフォルダー「Phone」も見る（そこのショートカットは phonelaunch.exe を指している。
        // 向け直したあとで MigrateOldFolder が新しいフォルダーへ移す）
        var dirs = new[]
        {
            Folder,
            OldFolder,
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
        };
        RunPs("$ErrorActionPreference='Stop';$old=" + Q(old) + ";$new=" + Q(exe) + ";$wd=" + Q(Path.GetDirectoryName(exe)!) + ";$sh=New-Object -ComObject WScript.Shell;"
            + "foreach ($d in @(" + string.Join(",", dirs.Select(Q)) + ")) { if (Test-Path -LiteralPath $d) {"
            + "  Get-ChildItem -LiteralPath $d -Filter *.lnk -Force | ForEach-Object {"
            + "    $l=$sh.CreateShortcut($_.FullName); if ($l.TargetPath -ieq $old) {"
            + "      $l.TargetPath=$new; $l.WorkingDirectory=$wd;"
            + "      if ($l.IconLocation.StartsWith($old + ',', [StringComparison]::OrdinalIgnoreCase)) { $l.IconLocation=$new + ',0' }; $l.Save() } } } };"
            + "$os=" + Q(OldStartupLnk) + ";$ns=" + Q(StartupLnk) + ";"
            + "if ((Test-Path -LiteralPath $os) -and -not (Test-Path -LiteralPath $ns) -and ($sh.CreateShortcut($os).TargetPath -ieq $new)) { Move-Item -LiteralPath $os -Destination $ns }", out var code);
        // 向け直しが失敗したとき（PowerShell が動かないなど）は、ショートカットが切れないよう古い exe を残す（次の起動でもう一度試す）。
        // 古いトレイが動いていると消せない。そのときも次に起動したときにもう一度試す
        if (code != 0) return;
        try { File.Delete(old); } catch { }
    }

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

    static void RunPs(string script) => RunPs(script, out _);

    static void RunPs(string script, out int exitCode)
    {
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        exitCode = p.ExitCode;
    }
}
