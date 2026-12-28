using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace ScrcpyLauncher;

/// PC のクリップボードの画像を PNG のバイト列にする。
///  - "PNG" 形式（ブラウザーや Office が入れる）があればそのまま使う
///  - 無ければ CF_DIB（スクリーンショットなど、ほぼすべての画像で Windows が用意する）を PNG に変換する
/// NativeAOT なので System.Drawing は使わず、PNG は自前で書く（無圧縮の 24/32 ビットだけ対応。それ以外は null）
internal static unsafe partial class ClipboardImage
{
    const uint CF_DIB = 8, CF_UNICODETEXT = 13, BI_RGB = 0, BI_BITFIELDS = 3;

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint fmt);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint fmt);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterClipboardFormatW(string name);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint h);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint h);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint h);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] private static partial nint SetClipboardData(uint fmt, nint h);

    static readonly uint CF_PNG = RegisterClipboardFormatW("PNG");

    /// クリップボードに画像があるか（開かずに調べられるので、キーフック内で呼んでよい）
    public static bool Available() => IsClipboardFormatAvailable(CF_PNG) || IsClipboardFormatAvailable(CF_DIB);

    /// 画像を PC のクリップボードに入れる（CF_DIB と "PNG" の両方。古いアプリは DIB、ブラウザーなどは PNG を使う）。
    /// 持ち主のウィンドウが無いと SetClipboardData が失敗するので、トレイのウィンドウを持ち主にする
    public static bool Write(byte[] dib, byte[] png)
    {
        var owner = Win32.FindWindowW("ScrcpyLauncherTray", null);
        for (int i = 0; i < 5; i++)
        {
            if (!OpenClipboard(owner)) { Thread.Sleep(10); continue; }
            try
            {
                EmptyClipboard();
                return Put(CF_DIB, dib) & Put(CF_PNG, png);
            }
            finally { CloseClipboard(); }
        }
        return false;
    }

    /// テキストを PC のクリップボードに入れる（CF_UNICODETEXT）。
    /// 持ち主のウィンドウが無いと SetClipboardData が失敗するので、トレイのウィンドウを持ち主にする
    public static bool WriteText(string text)
    {
        var owner = Win32.FindWindowW("ScrcpyLauncherTray", null);
        var normalized = text.Replace("\0", "").Replace("\r\n", "\n").Replace("\n", "\r\n");
        var bytes = System.Text.Encoding.Unicode.GetBytes(normalized + "\0");
        for (int i = 0; i < 5; i++)
        {
            if (!OpenClipboard(owner)) { Thread.Sleep(10); continue; }
            try
            {
                EmptyClipboard();
                return Put(CF_UNICODETEXT, bytes);
            }
            finally { CloseClipboard(); }
        }
        return false;
    }

    static bool Put(uint fmt, byte[] data)
    {
        var h = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, (nuint)data.Length);
        if (h == 0) return false;
        var p = GlobalLock(h);
        if (p == 0) { GlobalFree(h); return false; }
        data.CopyTo(new Span<byte>((void*)p, data.Length));
        GlobalUnlock(h);
        if (SetClipboardData(fmt, h) != 0) return true; // 成功したら h はクリップボードのもの
        GlobalFree(h);
        return false;
    }

    public static byte[]? Read()
    {
        for (int i = 0; i < 5; i++)
        {
            if (!OpenClipboard(0)) { Thread.Sleep(10); continue; }
            byte[]? png, dib = null;
            try
            {
                // コピーだけしてすぐ閉じる（変換中に開いたままだと、ほかのアプリのコピー・貼り付けを止める）
                png = Copy(CF_PNG);
                if (png == null) dib = Copy(CF_DIB);
            }
            finally { CloseClipboard(); }
            return png ?? (dib != null ? DibToPng(dib) : null);
        }
        return null;
    }

    /// 貼れる画像の上限（これより大きいものは扱わない。Wi-Fi で送る時間とメモリのため）
    const long MaxBytes = 64L * 1024 * 1024;
    const int MaxSide = 16384;

    static byte[]? Copy(uint fmt)
    {
        var h = GetClipboardData(fmt);
        if (h == 0) return null;
        var size = GlobalSize(h);
        if (size == 0 || size > MaxBytes) return null;
        var p = GlobalLock(h);
        if (p == 0) return null;
        try { return new ReadOnlySpan<byte>((void*)p, (int)size).ToArray(); }
        finally { GlobalUnlock(h); }
    }

    /// BITMAPINFOHEADER + 画素 を RGBA の PNG にする。
    /// クリップボードの DIB はどのアプリでも置けるので、ヘッダーは信用せず、範囲外を読む前に null を返す
    internal static byte[]? DibToPng(byte[] d)
    {
        if (d.Length < 40) return null;
        int hs = BinaryPrimitives.ReadInt32LittleEndian(d);
        int w = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(4));
        int h = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(8));
        int bpp = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(14));
        uint comp = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(16));
        uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(32));
        if (hs < 40 || hs > d.Length || h == int.MinValue) return null;
        bool topDown = h < 0;
        h = Math.Abs(h);
        if (w <= 0 || h <= 0 || w > MaxSide || h > MaxSide) return null;
        // 対応するのは BGR(A) の並びの 24/32 ビットだけ。色表付きや、BGRA 以外のマスクは扱わない
        if ((bpp != 24 && bpp != 32) || clrUsed != 0) return null;
        long off = hs;
        if (comp == BI_BITFIELDS)
        {
            if (bpp != 32) return null;
            // 40 バイトのヘッダーでは、色マスク 3 つがヘッダーの後ろに付く（V4/V5 ではヘッダーの中の同じ位置）
            if (hs == 40) off += 12;
            if (d.Length < 52) return null;
            if (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(40)) != 0x00FF0000 ||
                BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(44)) != 0x0000FF00 ||
                BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(48)) != 0x000000FF) return null;
        }
        else if (comp != BI_RGB) return null;
        int stride = (w * bpp + 31) / 32 * 4; // w ≤ 16384 なので int に収まる
        if (off + (long)stride * h > d.Length) return null;
        int bytes = bpp / 8, start = (int)off; // off ≤ d.Length なので int に収まる

        // 32 ビットでもアルファがすべて 0 のもの（多くのアプリ）は不透明として扱う
        bool useAlpha = false;
        if (bpp == 32)
            for (int y = 0; y < h && !useAlpha; y++)
                for (int x = 0; x < w; x++)
                    if (d[start + y * stride + x * 4 + 3] != 0) { useAlpha = true; break; }

        var raw = new byte[(w * 4 + 1) * h];
        for (int y = 0; y < h; y++)
        {
            int src = start + (topDown ? y : h - 1 - y) * stride, dst = y * (w * 4 + 1);
            raw[dst++] = 0; // フィルターなし
            for (int x = 0; x < w; x++, src += bytes)
            {
                raw[dst++] = d[src + 2];
                raw[dst++] = d[src + 1];
                raw[dst++] = d[src];
                raw[dst++] = useAlpha ? d[src + 3] : (byte)255;
            }
        }

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = 6; // 8 ビット RGBA
        Chunk(ms, "IHDR", ihdr);
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true)) zs.Write(raw);
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, data.Length);
        s.Write(b);
        var t = new byte[4 + data.Length];
        for (int i = 0; i < 4; i++) t[i] = (byte)type[i];
        data.CopyTo(t, 4);
        s.Write(t);
        BinaryPrimitives.WriteUInt32BigEndian(b, Crc(t));
        s.Write(b);
    }

    static readonly uint[] CrcTable = MakeCrcTable();

    static uint[] MakeCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var x in data) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
