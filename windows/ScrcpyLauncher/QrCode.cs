using System.Text;

namespace ScrcpyLauncher;

/// 小さな QR コードの作り手（バイトモード・誤り訂正 M・版 1〜6、最大 106 バイト）。
/// ワイヤレス デバッグの QR ペアリング（"WIFI:T:ADB;S:名前;P:合言葉;;"）を出すためだけに使う。
/// 手順は ISO/IEC 18004 と Project Nayuki の QR Code generator（MIT）の考え方に沿う
internal static class QrCode
{
    // 版ごとの、誤り訂正 M のデータの符号語の数・1 ブロックの誤り訂正の符号語の数・ブロックの数（版 1〜6 は全ブロック同じ長さ）
    static readonly int[] DataCodewords = [0, 16, 28, 44, 64, 86, 108];
    static readonly int[] EccPerBlock = [0, 10, 16, 26, 18, 24, 16];
    static readonly int[] BlockCount = [0, 1, 1, 1, 2, 2, 4];
    // 位置合わせの模様の中心（版 2〜6 は右下に 1 つだけ。ほかの位置は位置検出の模様と重なるので置かない）
    static readonly int[] AlignPos = [0, 0, 18, 22, 26, 30, 34];

    /// text を QR コードにする。[y, x] が true なら黒。入りきらなければ null
    public static bool[,]? Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        int ver = 1;
        while (ver <= 6 && 4 + 8 + data.Length * 8 > DataCodewords[ver] * 8) ver++;
        if (ver > 6) return null;

        // データのビット列: モード（0100 = バイト）・文字数（8 ビット）・データ・終端・埋め草
        var bits = new List<bool>();
        void Put(int v, int n) { for (int i = n - 1; i >= 0; i--) bits.Add(((v >> i) & 1) != 0); }
        Put(0b0100, 4);
        Put(data.Length, 8);
        foreach (var b in data) Put(b, 8);
        int cap = DataCodewords[ver] * 8;
        Put(0, Math.Min(4, cap - bits.Count));
        Put(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xEC; bits.Count < cap; pad ^= 0xEC ^ 0x11) Put(pad, 8);
        var cw = new byte[DataCodewords[ver]];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) cw[i >> 3] |= (byte)(0x80 >> (i & 7));

        // ブロックに分けて誤り訂正を付け、交互に並べる
        int blocks = BlockCount[ver], len = cw.Length / blocks, ecc = EccPerBlock[ver];
        var divisor = RsDivisor(ecc);
        var all = new List<byte>();
        var eccs = new byte[blocks][];
        for (int b = 0; b < blocks; b++) eccs[b] = RsRemainder(cw.AsSpan(b * len, len), divisor);
        for (int i = 0; i < len; i++) for (int b = 0; b < blocks; b++) all.Add(cw[b * len + i]);
        for (int i = 0; i < ecc; i++) for (int b = 0; b < blocks; b++) all.Add(eccs[b][i]);

        int size = 17 + 4 * ver;
        var m = new bool[size, size];
        var fn = new bool[size, size];
        void Set(int x, int y, bool dark) { m[y, x] = dark; fn[y, x] = true; }

        // タイミングの模様、位置検出の模様（分離帯ごと）、位置合わせの模様
        for (int i = 0; i < size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        foreach (var (cx, cy) in new[] { (3, 3), (size - 4, 3), (3, size - 4) })
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy, d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < size && y >= 0 && y < size) Set(x, y, d != 2 && d != 4);
                }
        if (ver >= 2)
        {
            int a = AlignPos[ver];
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++) Set(a + dx, a + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }
        DrawFormat(m, fn, size, 0); // 場所を確保するため（あとで選んだマスクで描き直す）

        // データを右下から 2 列ずつジグザグに置く
        int k = 0, total = all.Count * 8;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool up = ((right + 1) & 2) == 0;
                    int y = up ? size - 1 - vert : vert;
                    if (!fn[y, x] && k < total)
                    {
                        m[y, x] = ((all[k >> 3] >> (7 - (k & 7))) & 1) != 0;
                        k++;
                    }
                }
        }

        // 8 つのマスクのうち、読み取りにくい模様（同じ色の長い並び・2×2 の塊・白黒の偏り）が一番少ないものを使う
        int best = 0, bestScore = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(m, fn, size, mask);
            DrawFormat(m, fn, size, mask);
            int s = Penalty(m, size);
            if (s < bestScore) { bestScore = s; best = mask; }
            ApplyMask(m, fn, size, mask); // 元に戻す（XOR なので 2 回で戻る）
        }
        ApplyMask(m, fn, size, best);
        DrawFormat(m, fn, size, best);
        return m;
    }

    static bool MaskBit(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (x / 3 + y / 2) % 2 == 0,
        5 => x * y % 2 + x * y % 3 == 0,
        6 => (x * y % 2 + x * y % 3) % 2 == 0,
        _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
    };

    static void ApplyMask(bool[,] m, bool[,] fn, int size, int mask)
    {
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (!fn[y, x] && MaskBit(mask, x, y)) m[y, x] = !m[y, x];
    }

    /// 形式情報（誤り訂正 M = 00 とマスクの番号に BCH 符号を付けたもの）を 2 か所に描く
    static void DrawFormat(bool[,] m, bool[,] fn, int size, int mask)
    {
        int data = (0b00 << 3) | mask, rem = data;
        for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;
        bool B(int i) => ((bits >> i) & 1) != 0;
        void Set(int x, int y, bool dark) { m[y, x] = dark; fn[y, x] = true; }
        for (int i = 0; i <= 5; i++) Set(8, i, B(i));
        Set(8, 7, B(6));
        Set(8, 8, B(7));
        Set(7, 8, B(8));
        for (int i = 9; i < 15; i++) Set(14 - i, 8, B(i));
        for (int i = 0; i < 8; i++) Set(size - 1 - i, 8, B(i));
        for (int i = 8; i < 15; i++) Set(8, size - 15 + i, B(i));
        Set(8, size - 8, true); // いつも黒
    }

    /// 読み取りにくさの点数（規格の N1・N2・N4。N3 の位置検出に似た並びは省く）
    static int Penalty(bool[,] m, int size)
    {
        int score = 0, dark = 0;
        for (int pass = 0; pass < 2; pass++)
            for (int a = 0; a < size; a++)
            {
                int run = 1;
                for (int b = 1; b < size; b++)
                {
                    bool cur = pass == 0 ? m[a, b] : m[b, a], prev = pass == 0 ? m[a, b - 1] : m[b - 1, a];
                    if (cur == prev) { run++; if (run == 5) score += 3; else if (run > 5) score++; }
                    else run = 1;
                }
            }
        for (int y = 0; y < size - 1; y++)
            for (int x = 0; x < size - 1; x++)
                if (m[y, x] == m[y, x + 1] && m[y, x] == m[y + 1, x] && m[y, x] == m[y + 1, x + 1]) score += 3;
        foreach (var v in m) if (v) dark++;
        int total = size * size;
        score += (Math.Abs(dark * 20 - total * 10) + total - 1) / total * 10;
        return score;
    }

    static byte[] RsDivisor(int degree)
    {
        var r = new byte[degree];
        r[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                r[j] = Mul(r[j], root);
                if (j + 1 < degree) r[j] ^= r[j + 1];
            }
            root = Mul(root, 0x02);
        }
        return r;
    }

    static byte[] RsRemainder(ReadOnlySpan<byte> data, byte[] divisor)
    {
        var r = new byte[divisor.Length];
        foreach (var b in data)
        {
            int factor = b ^ r[0];
            Array.Copy(r, 1, r, 0, r.Length - 1);
            r[^1] = 0;
            for (int i = 0; i < r.Length; i++) r[i] ^= Mul(divisor[i], factor);
        }
        return r;
    }

    /// GF(2^8)（既約多項式 0x11D）の掛け算
    static byte Mul(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }
}
