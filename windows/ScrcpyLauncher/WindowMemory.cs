using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// PC で開いたアプリのウィンドウの位置と大きさを、アプリごとに覚える。
/// トレイ常駐中に、scrcpy のウィンドウの移動・大きさの変更が終わったとき（EVENT_SYSTEM_MOVESIZEEND）だけ記録する（ポーリングしない）。
/// 次に開くとき、Launcher が --window-x/-y/-width/-height で同じ場所に開く
internal static unsafe partial class WindowMemory
{
    const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B, WINEVENT_OUTOFCONTEXT = 0, MONITOR_DEFAULTTONULL = 0;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [LibraryImport("user32.dll")] private static partial nint SetWinEventHook(uint min, uint max, nint mod, delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> fn, uint pid, uint tid, uint flags);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint h, out uint pid);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint h, out RECT r);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint h, ref POINT p);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsZoomed(nint h);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(POINT p, uint flags);
    [LibraryImport("user32.dll")] private static partial nint SetThreadDpiAwarenessContext(nint ctx);
    static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWinEvent(nint hook);

    static nint _hook;

    public static void Install() =>
        _hook = SetWinEventHook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND, 0, &OnMoveSizeEnd, 0, 0, WINEVENT_OUTOFCONTEXT);

    /// トレイを終えるとき（メッセージを回さなくなるスレッドにイベントのフックを残さない）
    public static void Uninstall()
    {
        if (_hook != 0) UnhookWinEvent(_hook);
        _hook = 0;
    }

    [UnmanagedCallersOnly]
    static void OnMoveSizeEnd(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time)
    {
        try { Remember(hwnd); } catch { /* 記録できなくても、使うのに支障はない */ }
    }

    /// scrcpy は画面ごとの拡大率に対応しているが、このアプリはシステムの拡大率にしか対応していない（app.manifest）。
    /// そのままだと拡大率の違う画面では座標が換算されてずれるので、調べる間だけ「画面ごとの拡大率」に切り替えて物理画素で扱う
    static T PerMonitor<T>(Func<T> f)
    {
        var old = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try { return f(); }
        finally { if (old != 0) SetThreadDpiAwarenessContext(old); }
    }

    static void Remember(nint hwnd)
    {
        if (hwnd == 0 || IsIconic(hwnd) || IsZoomed(hwnd)) return;
        GetWindowThreadProcessId(hwnd, out var pid);
        using (var p = Process.GetProcessById((int)pid))
            if (!p.ProcessName.Equals("scrcpy", StringComparison.OrdinalIgnoreCase)) return;
        // scrcpy のウィンドウの題名はアプリの名前（Launcher が --window-title で付ける）
        var title = Win32.GetText(hwnd);
        var value = PerMonitor(() =>
        {
            if (!GetClientRect(hwnd, out var rc)) return null;
            var pt = new POINT();
            if (!ClientToScreen(hwnd, ref pt)) return null;
            int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            return Valid(pt.X, pt.Y, w, h) ? $"{pt.X},{pt.Y},{w},{h}" : null;
        });
        if (value == null) return;

        Config.Update(cfg =>
        {
            if (!cfg.RememberWindow) return false;
            // 同じ名前のアプリが複数あると（デュアルアプリ等）どれのウィンドウか分からないので、記録しない
            var apps = cfg.PinnedApps.Where(a => a.Name == title).ToList();
            if (apps.Count != 1 || apps[0].Window == value) return false;
            apps[0].Window = value;
            return true;
        });
    }

    /// scrcpy が受け付け、画面として意味のある範囲か
    static bool Valid(int x, int y, int w, int h) =>
        x is >= -32768 and <= 32767 && y is >= -32768 and <= 32767 && w is >= 50 and <= 16384 && h is >= 50 and <= 16384;

    /// 覚えた位置と大きさを scrcpy の引数にする。上端の中央（タイトルバーのあたり）がどの画面にも入らないとき
    /// （モニターを外した等で、つかんで動かせなくなる）は使わない。
    /// 大きさは物理画素で覚えて渡す。scrcpy 5.1 から --window-width/-height は物理画素になったが（#7122）、
    /// Windows の SDL3 はもともと窓の大きさ＝画素数（pixel density 1.0）なので、5.0.1 でも 5.1 でも同じ意味になる
    public static List<string> Args(Config cfg, PinnedApp? app)
    {
        if (!cfg.RememberWindow || app == null || app.Window == "") return [];
        var p = app.Window.Split(',');
        if (p.Length != 4 || !int.TryParse(p[0], out var x) || !int.TryParse(p[1], out var y)
            || !int.TryParse(p[2], out var w) || !int.TryParse(p[3], out var h) || !Valid(x, y, w, h)) return [];
        var top = new POINT { X = x + w / 2, Y = y };
        if (PerMonitor(() => MonitorFromPoint(top, MONITOR_DEFAULTTONULL)) == 0) return [];
        return ["--window-x=" + x, "--window-y=" + y, "--window-width=" + w, "--window-height=" + h];
    }
}
