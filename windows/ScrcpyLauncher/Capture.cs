using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// スクリーンショットと録画。
///  - スクリーンショット: scrcpy のウィンドウが前面のとき Ctrl+Shift+S（KeyHook が呼ぶ）。表示部分をそのまま PNG にして
///    「ピクチャ\DroidWindow」に保存し、PC のクリップボードにも入れる
///  - 録画: トレイの「録画して開く」。scrcpy の --record で「ビデオ\DroidWindow」に MP4 を書く（ウィンドウを閉じると保存される）
internal static unsafe partial class Capture
{
    const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000, DIB_RGB_COLORS = 0;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint h, out RECT r);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint h, ref POINT p);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint h);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint h, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int w, int h);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")] private static partial int GetDIBits(nint dc, nint bmp, uint start, uint lines, void* bits, void* info, uint usage);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("user32.dll")] private static partial nint SetThreadDpiAwarenessContext(nint ctx);
    static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;
    static readonly object _gate = new();

    static string Folder(Environment.SpecialFolder root) =>
        Path.Combine(Environment.GetFolderPath(root), "DroidWindow");

    /// 「アプリ名-日時」のファイル名。アプリ名は題名（スマホのアプリのラベル）なので、
    /// ファイル名に使えない文字・書式制御文字（表示の偽装に使える）・カンマ（explorer の /select, の区切り）を除き、長さも切る。
    /// 日時はローカル時刻（保存した人が見て分かるように）。和暦などのカルチャで年が変わらないよう InvariantCulture で書く
    static string FileName(string name, string ext)
    {
        var bad = Path.GetInvalidFileNameChars();
        var safe = string.Concat(name.Select(c =>
            bad.Contains(c) || c == ',' || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control ? '_' : c)).Trim();
        if (safe.Length > 80) safe = safe[..80];
        if (safe == "") safe = "phone";
        return $"{safe}-{DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.{ext}";
    }

    /// scrcpy のウィンドウの表示部分を保存し、クリップボードにも入れる。トレイのスレッドの外から呼ぶ
    public static void Screenshot(nint hwnd)
    {
        // 続けて押されても 1 枚ずつ撮る（同じファイルへの同時書き込みを防ぐ）。撮影中に来た分は捨てる
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            var (dib, png) = Grab(hwnd);
            if (png == null) { Tools.Error(L.T("スクリーンショットを撮れませんでした。", "Couldn’t take a screenshot.", "无法截图。")); return; }
            var dir = Folder(Environment.SpecialFolder.MyPictures);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, FileName(Win32.GetText(hwnd), "png"));
            File.WriteAllBytes(path, png);
            var copied = ClipboardImage.Write(dib, png);
            Diag.Note("screenshot saved"); // 保存場所（アプリの名前・フォルダー）は残さない
            Tray.Balloon(L.T("スクリーンショットを保存しました", "Screenshot saved", "截图已保存"),
                L.T($"{path}\n{(copied ? "クリップボードにも入れました。" : "クリップボードには入れられませんでした。")}ここをクリックするとフォルダーを開きます。",
                    $"{path}\n{(copied ? "Also copied to the clipboard. " : "Couldn’t copy it to the clipboard. ")}Click here to open the folder.",
                    $"{path}\n{(copied ? "也已复制到剪贴板。" : "无法复制到剪贴板。")}点击此处打开文件夹。"),
                () => ShowInFolder(path), diag: false);
        }
        catch (Exception e) { Tools.Error(L.T("スクリーンショットを撮れませんでした。\n", "Couldn’t take a screenshot.\n", "无法截图。\n") + e.Message); }
        finally { Monitor.Exit(_gate); }
    }

    /// 表示部分を 32 ビットの DIB と PNG にする。画面に見えている内容をそのまま写す（scrcpy は前面にある）。
    /// このアプリはシステムの拡大率にしか対応していない（app.manifest）ので、拡大率の違う画面でも
    /// 座標がずれないよう、写す間だけ「画面ごとの拡大率」に切り替えて物理画素で扱う
    static (byte[] dib, byte[]? png) Grab(nint hwnd)
    {
        var old = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try { return GrabCore(hwnd); }
        finally { if (old != 0) SetThreadDpiAwarenessContext(old); }
    }

    /// DIB は下から上の向き・アルファ 255 にする（上から下の DIB を逆さに貼るアプリや、アルファ 0 を透明として扱うアプリがあるため）
    static (byte[] dib, byte[]? png) GrabCore(nint hwnd)
    {
        if (!GetClientRect(hwnd, out var rc)) return ([], null);
        var pt = new POINT();
        ClientToScreen(hwnd, ref pt);
        int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
        if (w <= 0 || h <= 0) return ([], null);

        var screen = GetDC(0);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(mem, bmp);
        try
        {
            if (!BitBlt(mem, 0, 0, w, h, screen, pt.X, pt.Y, SRCCOPY | CAPTUREBLT)) return ([], null);
            var dib = new byte[40 + w * 4 * h];
            var hdr = new BITMAPINFOHEADER
            {
                biSize = 40, biWidth = w, biHeight = h, biPlanes = 1, biBitCount = 32, biCompression = 0,
            };
            fixed (byte* p = dib)
            {
                *(BITMAPINFOHEADER*)p = hdr;
                SelectObject(mem, old); // GetDIBits は選択中でないビットマップに使う
                old = 0;
                if (GetDIBits(screen, bmp, 0, (uint)h, p + 40, p, DIB_RGB_COLORS) == 0) return ([], null);
                *(BITMAPINFOHEADER*)p = hdr; // GetDIBits が書き換えることがあるので戻す
                for (int i = 40 + 3; i < dib.Length; i += 4) p[i] = 255;
            }
            return (dib, ClipboardImage.DibToPng(dib));
        }
        finally
        {
            if (old != 0) SelectObject(mem, old);
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(0, screen);
        }
    }

    /// Explorer でファイルを選択した状態でフォルダーを開く
    public static void ShowInFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + path }, UseShellExecute = false });

    /// スクリーンショット（MyPictures）・録画（MyVideos）の保存フォルダーを開く（無ければ作る）
    public static void OpenFolder(Environment.SpecialFolder root)
    {
        var dir = Folder(root);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false });
    }

    /// 録画の保存先（scrcpy の --record に渡す）。フォルダーはここで作る
    public static string RecordPath(string name)
    {
        var dir = Folder(Environment.SpecialFolder.MyVideos);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, FileName(name, "mp4"));
    }
}
