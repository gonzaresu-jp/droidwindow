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
    /// 作る・消すをまとめて、PowerShell は 1 回だけ起動する
    public static void Sync(IEnumerable<PinnedApp> before, IEnumerable<PinnedApp> after, L.Lang? lang = null, Action? onDone = null)
    {
        var lg = lang ?? L.Current;
        // 形の正しくないパッケージ名（設定ファイルを手で書き換えたなど）のアプリは、ショートカットを作らない
        var apps = after.Where(a => Helper.ValidPackage(a.Package)).ToList();
        var ops = new List<Op>();
        foreach (var gone in before.Where(b => after.All(a => a.Package != b.Package)))
            ops.Add(Op.Delete(PathFor(gone.Name)));
        // アプリと同じアイコンにする（スマホのヘルパーから取得。繋がっていなければ DroidWindow のアイコンのまま）
        var cfg = Config.Load();
        var serial = Connector.Resolve(cfg, useFallback: cfg.AutoConnectWifi, discover: cfg.AutoConnectWifi); // 画面を見ただけではつなぎに行かない（自動でつなぐ設定がオフのとき）
        // 他の言語の固定名を先に消す（アプリを作った後だと、同じ名前のアプリのショートカットを消してしまうため）。
        // 存在の確認はしない（MSIX 版ではアプリ本体から本物の場所が見えないことがある。消すときは無ければ何もしない）
        var appNames = apps.Select(a => PathFor(a.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var names in FixedNames)
            foreach (var other in names.Where(n => n != L.For(lg, names[0], names[1], names[2])).Select(PathFor).Where(p => !appNames.Contains(p))) ops.Add(Op.Delete(other));
        foreach (var app in apps)
        {
            string? icon = null;
            try { if (serial != null) icon = Helper.IconFile(cfg, serial, app.Package); }
            catch (Exception e) { Diag.Note("shortcut icon: " + e.GetType().Name); } // アイコンが取れなくてもショートカットは作る
            ops.Add(Op.Make(PathFor(app.Name), $"app {app.Package}", icon));
        }
        ops.Add(Op.Make(PathFor(L.For(lg, FixedNames[0][0], FixedNames[0][1], FixedNames[0][2])), ""));
        ops.Add(Op.Make(PathFor(L.For(lg, FixedNames[1][0], FixedNames[1][1], FixedNames[1][2])), "tray"));
        Run(ops);
        // アイコンの保存まで終わったら知らせる（ホームのタイルを描き直す。Picker.Save）
        onDone?.Invoke();
    }

    static string PathFor(string name) => PathIn(Folder, name);
    static string PathIn(string folder, string name) => Path.Combine(folder, FileName(name) + ".lnk");

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// アプリの名前を、ショートカットのファイル名にしてよい形にする。使えない文字を除き、末尾の空白・ピリオドを落とす
    /// （Windows が黙って落とすので、作る名前と消す名前がずれないように）。空になったら "_"、
    /// 予約された名前（CON・NUL・COM1 など。"NUL.foo" のように後ろに . が続くものも）なら前に "_" を付ける
    internal static string FileName(string name)
    {
        var s = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        // WScript.Shell の Save は、システムの ANSI コードページで表せない文字（日本語版なら ‚ ‛ や絵文字・é など）を含むパスに
        // 保存できない。そうした文字は "_" に置き換える
        var sb = new System.Text.StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            int n = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
            if (Win32.InAnsiCodePage(s.AsSpan(i, n))) sb.Append(s, i, n); else sb.Append('_');
            i += n - 1;
        }
        s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s == "") return "_";
        return ReservedNames.Contains(s.Split('.')[0].TrimEnd(' ')) ? "_" + s : s;
    }

    /// 旧フォルダー「Phone」が残っていれば、その中の自分のショートカット（リンク先がこの exe・実行エイリアスのもの）だけを
    /// 新しいフォルダーへ移す（旧トレイ名のものは消して、新しい名前で作り直す）。ほかのファイルには触れず、空になったらフォルダーも消す。
    /// スマホにはつながない（アイコンはショートカットに入っているものをそのまま使う）。PowerShell を 1 回起動するだけ
    public static void MigrateOldFolder()
    {
        if (!Directory.Exists(OldFolder)) return;
        RunPs("$o=$env:DW_OLDDIR;$n=$env:DW_NEWDIR;$exe=$env:DW_EXE;$old=@($env:DW_OLDNAMES -split [char]10);"
            + "$sh=New-Object -ComObject WScript.Shell;$tray=$false;"
            + "Get-ChildItem -LiteralPath $o -Filter *.lnk -Force | ForEach-Object {"
            + "  if ($sh.CreateShortcut($_.FullName).TargetPath -ieq $exe) {"
            + "    if ($old -contains $_.BaseName) { Remove-Item -LiteralPath $_.FullName -Force; $tray=$true }"
            + "    else { [void][IO.Directory]::CreateDirectory($n); Move-Item -LiteralPath $_.FullName -Destination (Join-Path $n $_.Name) -Force } } };"
            + "if (-not (Get-ChildItem -LiteralPath $o -Force)) { Remove-Item -LiteralPath $o -Force };"
            + "if ($tray) { exit 3 }",
            new() { ["DW_OLDDIR"] = OldFolder, ["DW_NEWDIR"] = Folder, ["DW_EXE"] = TargetExe, ["DW_OLDNAMES"] = string.Join('\n', OldTrayNames) },
            out var code);
        if (code == 3) Run([Op.Make(PathFor(L.T(FixedNames[1][0], FixedNames[1][1], FixedNames[1][2])), "tray")]);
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
        RunPs("$ErrorActionPreference='Stop';$old=$env:DW_OLDEXE;$new=$env:DW_EXE;$wd=$env:DW_WD;$sh=New-Object -ComObject WScript.Shell;"
            + "foreach ($d in @($env:DW_DIRS -split [char]10)) { if ($d -and (Test-Path -LiteralPath $d)) {"
            + "  Get-ChildItem -LiteralPath $d -Filter *.lnk -Force | ForEach-Object {"
            + "    $l=$sh.CreateShortcut($_.FullName); if ($l.TargetPath -ieq $old) {"
            + "      $l.TargetPath=$new; $l.WorkingDirectory=$wd;"
            + "      if ($l.IconLocation.StartsWith($old + ',', [StringComparison]::OrdinalIgnoreCase)) { $l.IconLocation=$new + ',0' }; $l.Save() } } } };"
            + "$os=$env:DW_OLDLNK;$ns=$env:DW_NEWLNK;"
            + "if ((Test-Path -LiteralPath $os) -and -not (Test-Path -LiteralPath $ns) -and ($sh.CreateShortcut($os).TargetPath -ieq $new)) { Move-Item -LiteralPath $os -Destination $ns }",
            new()
            {
                ["DW_OLDEXE"] = old, ["DW_EXE"] = exe, ["DW_WD"] = Path.GetDirectoryName(exe)!, ["DW_DIRS"] = string.Join('\n', dirs),
                ["DW_OLDLNK"] = OldStartupLnk, ["DW_NEWLNK"] = StartupLnk,
            },
            out var code);
        // 向け直しが失敗したとき（PowerShell が動かないなど）は、ショートカットが切れないよう古い exe を残す（次の起動でもう一度試す）。
        // 古いトレイが動いていると消せない。そのときも次に起動したときにもう一度試す
        if (code != 0) return;
        try { File.Delete(old); } catch { }
    }

    /// ショートカットを作る（Make）か消す（Delete）。Icon: アイコンのファイル（null なら exe のアイコン）
    readonly record struct Op(bool Create, string Lnk, string Arguments = "", string? Icon = null)
    {
        public static Op Make(string lnk, string arguments, string? icon = null) => new(true, lnk, arguments, icon);
        public static Op Delete(string lnk) => new(false, lnk);
    }

    static void Make(string lnk, string arguments) => Run([Op.Make(lnk, arguments)]);

    /// MSIX 版ではアプリ本体からの削除も仮想化されうるので、作成と同じく PowerShell 側で消す
    static void Delete(string lnk) => Run([Op.Delete(lnk)]);

    /// 作る・消すを、PowerShell 1 回でまとめて行う。名前・パス・引数（アプリの名前やパッケージ名、ユーザーのフォルダー名を含む）は
    /// スクリプトの文に埋め込まず、環境変数で渡す（Windows PowerShell 5.1 は ’ などの全角の引用符も ' と同じに扱うので、
    /// 文に埋め込むと、アプリの名前しだいで文が壊れたり、別のコマンドとして動いたりする）。
    /// フォルダーの作成も PowerShell 側で行う。MSIX 版ではアプリ本体が AppData に作ったフォルダーは仮想化され、
    /// 本物の場所に現れないため（パッケージに入っていない powershell.exe は、アプリから起動してもパッケージの外で動き、
    /// 本物の場所に書ける。実測。docs/MSIX.md）。1 つ失敗しても残りは続ける
    static void Run(IReadOnlyList<Op> ops)
    {
        if (ops.Count == 0) return;
        var exe = TargetExe;
        var env = new Dictionary<string, string>
        {
            ["DW_N"] = ops.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["DW_TARGET"] = exe,
            ["DW_WD"] = Path.GetDirectoryName(exe)!,
        };
        for (int i = 0; i < ops.Count; i++)
        {
            env[$"DW_OP_{i}"] = ops[i].Create ? "make" : "del";
            env[$"DW_LNK_{i}"] = ops[i].Lnk;
            // 空の値は環境変数として渡らないことがあるので、印（=）を付けて渡し、PowerShell 側で外す
            env[$"DW_ARGS_{i}"] = "=" + ops[i].Arguments;
            env[$"DW_ICON_{i}"] = "=" + (ops[i].Icon ?? "");
        }
        RunPs("$t=$env:DW_TARGET;$wd=$env:DW_WD;$sh=$null;$fail=0;"
            + "function V($k) { $v=[Environment]::GetEnvironmentVariable($k); if ($v) { $v.Substring(1) } else { '' } };"
            + "for ($i=0; $i -lt [int]$env:DW_N; $i++) { try {"
            + "  $l=[Environment]::GetEnvironmentVariable(\"DW_LNK_$i\");"
            + "  if ([Environment]::GetEnvironmentVariable(\"DW_OP_$i\") -eq 'del') { Remove-Item -Force -ErrorAction SilentlyContinue -LiteralPath $l }"
            + "  else {"
            + "    if ($sh -eq $null) { $sh=New-Object -ComObject WScript.Shell };"
            + "    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($l));"
            + "    $s=$sh.CreateShortcut($l); $s.TargetPath=$t; $s.Arguments=(V \"DW_ARGS_$i\"); $s.WorkingDirectory=$wd;"
            + "    $ic=(V \"DW_ICON_$i\"); if ($ic) { $s.IconLocation=$ic + ',0' }; $s.Save() }"
            + "} catch { $fail++ } };"
            + "exit $fail", env, out _);
    }

    /// PowerShell が固まっても待ち続けない（画面を閉じたあともプロセスが残り続けないように）
    const int PsTimeoutMs = 60000;

    static void RunPs(string script, Dictionary<string, string> env, out int exitCode)
    {
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        if (!p.WaitForExit(PsTimeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            exitCode = -1;
            return;
        }
        exitCode = p.ExitCode;
    }
}
