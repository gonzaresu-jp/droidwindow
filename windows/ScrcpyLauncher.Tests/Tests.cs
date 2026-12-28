using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ScrcpyLauncher;

/// トレイへの依頼（WM_COPYDATA）と、スマホとの通り道（Channel）の受け取り側のテスト。
/// クリップボードには触れない（受け取りに成功する画像は ReadImage だけで確かめ、つないで送るのは断られる画像だけ）
static unsafe class Tests
{
    const string Serial = "TEST";
    static readonly byte[] Token = RandomNumberGenerator.GetBytes(32);
    static int _failed, _port;

    static int Main()
    {
        Channel._tokens[Hex(SHA256.HashData(Token))[..16]] = (Token, Serial);
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _port = ((IPEndPoint)l.LocalEndpoint).Port;
        new Thread(() => Channel.AcceptLoop(l)) { IsBackground = true }.Start();

        Run("設定の場所: 個人版は %APPDATA%、Store 版は LocalState", ConfigDir);
        Run("設定の引き継ぎ: 個人版の設定を 1 回だけ写し、元には触れない", ConfigImport);
        Run("設定の引き継ぎ: 個人版の設定が無い・Store 版の設定がもうあるなら写さない", ConfigImportSkipped);
        Run("設定の引き継ぎ: 個人版が書き換え中でも、読めるようになるまで待つ", ConfigImportBusy);
        Run("トレイへの依頼: おかしいものは読まない", CopyData);
        Run("画像: 本文が見出しの SHA-256 と同じなら受け取る", ImageAccepted);
        Run("画像: PNG・画素・SHA-256 のどれが違っても受け取らない", ImageTampered);
        Run("画像: 見出しの形がおかしければ受け取らない", ImageBadHead);
        Run("通り道: 正しい相手には答える", Hello);
        Run("通り道: 合言葉を知らない相手には答えない", BadProof);
        Run("通り道: 確かめ合う前の長い行はすぐ切る", LongLine);
        Run("通り道: 本文の違う画像・SHA-256 の無い画像は断る", ImageRefused);
        Run("通り道: 確かめ合いは合計の時間で切り、本文は切らない", Deadline);
        Run("ShellTool 出力: 正常・既知の応答・旧ヘルパー・無応答を区別する", ShellToolOutput);
        Run("通知から開く: 成功・想定内失敗・フォールバック・エラー報告", OpenNoticeDecision);
        Run("ヘルパー判定: 旧版ユーザー補助の版判定と a11y=none の解釈", HelperA11yStatus);
        Run("SESSION_END 判定: 猶予中の wait 応答と 1 回限りの再試行", SessionEndDecision);
        Run("アプリ保存: 形を変えたアプリだけ新しい形にし、ほかは今の設定の形とウィンドウを残す", PickerMerge);
        Run("アプリ一覧のキー操作: WM_SYSKEYDOWN の Alt+↑/↓ 並び替えと Space/Delete", PickerListKey);
        Run("録画完了通知: 0 バイト・未存在ファイルを除外する", RecordedFileCheck);
        Run("通知フィルタ: すべてのアプリ / PC で開くアプリのみ", NotifyFilter);
        Run("テキスト共有: 本文の SHA-256 が一致する UTF-8 のみ受け取る", TextShare);
        Run("通り道: 本文の違うテキスト・不正な見出しは断る", TextRefused);
        Run("貼り付け失敗の分類: 一時的失敗はトレイ通知、要対処はモーダル", PasteErrorClassification);
        Console.WriteLine(_failed == 0 ? "OK" : $"失敗: {_failed} 件");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action test)
    {
        var t = Stopwatch.StartNew();
        try { test(); Console.WriteLine($"  ok  {name}（{t.ElapsedMilliseconds} ms）"); }
        catch (Exception e) { _failed++; Console.WriteLine($"  NG  {name}: {e}"); }
    }

    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

    // ---- 設定の場所と引き継ぎ ----

    static void ConfigDir()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Check(Config.DirFor(null) == Path.Combine(roaming, "scrcpy-launcher"), "個人版");
        Check(Config.DirFor("Yuzuki17.DroidWindow_abc") == Path.Combine(local, "Packages", "Yuzuki17.DroidWindow_abc", "LocalState"), "Store 版");
        Check(AppPackage.LocalStateOf(null) == null, "パッケージ外に LocalState は無い");
    }

    /// 一時フォルダーに、個人版（from）と Store 版（to。まだ作らない）の設定のフォルダーを用意して試す
    static void WithDirs(Action<string, string> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "droidwindow-test-" + Guid.NewGuid().ToString("N"));
        var from = Path.Combine(root, "personal");
        Directory.CreateDirectory(from);
        try { test(from, Path.Combine(root, "store")); }
        finally { Directory.Delete(root, recursive: true); }
    }

    static string Json(string dir) => Path.Combine(dir, "config.json");

    static void ConfigImport() => WithDirs((from, to) =>
    {
        // メモ帳などで BOM 付きになっていても、scrcpyDir が入っていても、そのまま（1 バイトも変えずに）写す
        byte[] mine = [0xEF, 0xBB, 0xBF, .. "{\"scrcpyDir\":\"D:\\\\tools\\\\scrcpy\",\"language\":\"ja\"}"u8];
        File.WriteAllBytes(Json(from), mine);
        Check(Config.ImportOnce(from, to), "写した");
        Check(File.ReadAllBytes(Json(to)).AsSpan().SequenceEqual(mine), "写した中身が同じ");
        Check(File.ReadAllBytes(Json(from)).AsSpan().SequenceEqual(mine), "元が変わっていない");
        Check(Directory.GetFiles(to, "*.tmp").Length == 0, "一時ファイルが残っていない");
        // 消した・壊れて退避したあとに、個人版の設定が戻ってこない
        File.Delete(Json(to));
        Check(!Config.ImportOnce(from, to) && !File.Exists(Json(to)), "2 回目は写さない");
    });

    static void ConfigImportSkipped() => WithDirs((from, to) =>
    {
        Check(!Config.ImportOnce(from, to) && !Directory.Exists(to), "個人版の設定が無ければ何も作らない");
        File.WriteAllText(Json(from), "personal");
        Directory.CreateDirectory(to);
        File.WriteAllText(Json(to), "store");
        Check(!Config.ImportOnce(from, to) && File.ReadAllText(Json(to)) == "store", "Store 版の設定を上書きしない");
    });

    static void ConfigImportBusy() => WithDirs((from, to) =>
    {
        File.WriteAllText(Json(from), "{}");
        var busy = new FileStream(Json(from), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var t = new Thread(() => { Thread.Sleep(200); busy.Dispose(); });
        t.Start();
        Check(Config.ImportOnce(from, to) && File.ReadAllText(Json(to)) == "{}", "待ってから写す");
        t.Join();
    });

    // ---- トレイへの依頼 ----

    static void CopyData()
    {
        const nint Magic = 0x53434C31;
        var buf = new char[600];
        "home\t".CopyTo(buf);
        fixed (char* p = buf)
        {
            string? Read(nint magic, uint bytes, nint data)
            {
                var c = new Tray.COPYDATASTRUCT { dwData = magic, cbData = bytes, lpData = data };
                return Tray.RequestText(&c);
            }
            Check(Tray.RequestText(null) == null, "構造体が無い");
            Check(Read(Magic, 0, 0) == null, "空");
            Check(Read(Magic, 0, (nint)p) == null, "長さ 0");
            Check(Read(Magic, 10, 0) == null, "中身のポインタが無い");
            Check(Read(Magic, 9, (nint)p) == null, "長さが奇数");
            Check(Read(Magic, 1026, (nint)p) == null, "長すぎる");
            Check(Read(1, 10, (nint)p) == null, "ほかのアプリの依頼");
            Check(Read(Magic, 10, (nint)p) == "home\t", "正しい依頼");
        }
    }

    // ---- 画像 ----

    /// 2×2 の画像の本文（PNG の代わりの 4 バイトと、画素 16 バイト）。SHA-256 はヘルパー側のテスト（ChannelTest.java）と同じ値
    static byte[] Body() => [.. "PNG!"u8, .. Enumerable.Range(0, 16).Select(i => (byte)i)];
    const string BodySha = "8f3196e068a6d935c3b8992d3fa3db3cc154661d998f4ccefb9f4d22443e898f";

    static (byte[] Dib, byte[] Png)? Read(byte[] body, string head) => Channel.ReadImage(new MemoryStream(body), head.Split(' '));

    static void ImageAccepted()
    {
        var r = Read(Body(), "IMG 2 2 4 " + BodySha);
        Check(r != null, "受け取れない");
        Check(r!.Value.Png.AsSpan().SequenceEqual("PNG!"u8), "PNG");
        byte[] bottomUp = [8, 9, 10, 11, 12, 13, 14, 15, 0, 1, 2, 3, 4, 5, 6, 7];
        Check(r.Value.Dib.AsSpan(40).SequenceEqual(bottomUp), "画素（下から上）");
        Check(BitConverter.ToInt32(r.Value.Dib, 0) == 40 && BitConverter.ToInt32(r.Value.Dib, 4) == 2 && BitConverter.ToInt32(r.Value.Dib, 8) == 2, "DIB の見出し");
    }

    static void ImageTampered()
    {
        for (int i = 0; i < Body().Length; i++)
        {
            var b = Body();
            b[i] ^= 1;
            Check(Read(b, "IMG 2 2 4 " + BodySha) == null, $"{i} バイト目が違う");
        }
        Check(Read(Body(), "IMG 2 2 4 " + new string('0', 64)) == null, "SHA-256 が違う");
        try { Read(Body()[..^1], "IMG 2 2 4 " + BodySha); }
        catch (EndOfStreamException) { return; }
        throw new Exception("途中で切れた本文を受け取った");
    }

    static void ImageBadHead()
    {
        foreach (var h in new[]
        {
            "IMG 2 2 4", "IMG 2 2 4 ", "IMG 2 2 4 " + BodySha[1..], "IMG 2 2 4 g" + BodySha[1..], "IMG 2 2 4 " + BodySha + " x",
            "IMG 0 2 4 " + BodySha, "IMG 2 4097 4 " + BodySha, "IMG 2 2 0 " + BodySha, "IMG 2 2 67108865 " + BodySha,
        }) Check(Read(Body(), h) == null, h);
    }

    // ---- 通り道（ヘルパーの役をして、実際につなぐ） ----

    static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
    static string Mac(string msg) => Hex(HMACSHA256.HashData(Token, Encoding.UTF8.GetBytes(msg)));
    static readonly string Nonce = new('a', 32);
    static string Sh2 => "SH2 " + Nonce + " " + Hex(SHA256.HashData(Token))[..16] + "\n";

    static TcpClient Dial() => new("127.0.0.1", _port) { ReceiveTimeout = 10000, SendTimeout = 10000 };
    static void Send(TcpClient c, string s) => c.GetStream().Write(Encoding.ASCII.GetBytes(s));

    /// 1 行読む。相手が閉じたら null
    static string? Line(TcpClient c)
    {
        var b = new StringBuilder();
        var s = c.GetStream();
        try
        {
            for (int x; (x = s.ReadByte()) != '\n'; b.Append((char)x)) if (x < 0) return null;
        }
        catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: not SocketError.TimedOut }) { return null; }
        return b.ToString();
    }

    /// 確かめ合って見出しを送る
    static void Open(TcpClient c, string head)
    {
        Send(c, Sh2);
        var r = Line(c)!.Split(' ');
        var nonces = Nonce + ":" + r[1];
        Check(r[0] == Mac("pc:" + nonces), "PC の HMAC");
        Send(c, head + "\n" + Mac("phone:" + nonces + ":" + head) + "\n");
    }

    static string? SayHello()
    {
        using var c = Dial();
        Open(c, "HELLO");
        return Line(c);
    }

    static void Hello() => Check(SayHello() == "OK usb", "HELLO の返事");

    static void BadProof()
    {
        using var c = Dial();
        Send(c, Sh2);
        Check(Line(c) != null, "PC の返事");
        Send(c, "HELLO\n" + new string('0', 64) + "\n");
        Check(Line(c) == null, "答えてしまった");
    }

    static void LongLine()
    {
        var t = Stopwatch.StartNew();
        using var c = Dial();
        Send(c, new string('A', 257));
        Check(Line(c) == null && t.ElapsedMilliseconds < 2000, "すぐ切れない");
    }

    static void ImageRefused()
    {
        foreach (var head in new[] { "IMG 2 2 4 " + new string('0', 64), "IMG 2 2 4" })
        {
            using var c = Dial();
            Open(c, head);
            if (head.Length > 10) c.GetStream().Write(Body());
            Check(Line(c) == "NG", head);
        }
    }

    /// 少しずつ送り続けて受け付けの枠（4 本）を占める相手 3 本と、確かめ合ったあと本文をゆっくり送る相手 1 本
    static void Deadline()
    {
        var t = Stopwatch.StartNew();
        var drips = Enumerable.Range(0, 3).Select(_ => Dial()).ToArray();
        using var slow = Dial();
        Open(slow, "IMG 2 2 4 " + new string('0', 64));
        var streams = drips.Select(c => c.GetStream()).ToArray(); // 切られたあとの TcpClient からは取れないので、先に取っておく
        var closed = drips.Select(c => Task.Factory.StartNew(() => { Line(c); return t.ElapsedMilliseconds; }, TaskCreationOptions.LongRunning)).ToArray();
        using (var fifth = Dial()) Check(Line(fifth) == null && t.ElapsedMilliseconds < 3000, "5 本目を受けた");
        foreach (var b in Body())
        {
            // 1 バイトずつ 0.35 秒おき（合計 7 秒）。読み取りごとの時間切れにはならない
            Thread.Sleep(350);
            slow.GetStream().WriteByte(b);
            foreach (var s in streams) try { s.WriteByte((byte)'S'); } catch (IOException) { }
        }
        Check(Task.WaitAll(closed, 1000), "枠を占めたまま");
        foreach (var x in closed) Check(x.Result is > 4000 and < 6500, $"切れたのが {x.Result} ms");
        Check(Line(slow) == "NG", "確かめ合ったあとの本文まで、合計の時間で切った");
        Check(SayHello() == "OK usb", "枠が空いたのに答えない");
        foreach (var c in drips) c.Dispose();
    }

    // ---- ShellTool / 通知オープン / 旧ヘルパー判定 ----

    static void ShellToolOutput()
    {
        bool probed = false;
        Func<string?> neverProbe = () => { probed = true; return "0.9.20"; };

        Check(Helper.ParseShellToolOutput(0, "ok\n", neverProbe) == (0, "ok") && !probed, "ok");
        Check(Helper.ParseShellToolOutput(0, "WARNING: test\nok\n", neverProbe) == (0, "ok") && !probed, "警告つき ok");
        Check(Helper.ParseShellToolOutput(1, "no_focus\n", neverProbe) == (1, "no_focus") && !probed, "no_focus");
        Check(Helper.ParseShellToolOutput(3, "locked\n", neverProbe) == (3, "locked") && !probed, "locked");
        Check(Helper.ParseShellToolOutput(1, "failed\n", neverProbe) == (1, "failed") && !probed, "failed");
        Check(Helper.ParseShellToolOutput(1, "no_helper\n", neverProbe) == (1, "no_helper") && !probed, "no_helper");
        Check(Helper.ParseShellToolOutput(1, "error=canceled\n", neverProbe) == (1, "error=canceled") && !probed, "error=");
        Check(Helper.ParseShellToolOutput(1, "error=start_failed:102\n", neverProbe) == (1, "error=start_failed:102") && !probed, "error=start_failed");
        Check(Helper.ParseShellToolOutput(1, "error=ClassNotFoundException:foo\n", neverProbe) == (1, "error=ClassNotFoundException:foo") && !probed, "ShellTool 内部の ClassNotFoundException");
        // 時間切れは STATUS を問い合わせず、no_shell_tool にしない
        Check(Helper.ParseShellToolOutput(-1, "timeout", neverProbe) == (1, "error=timeout") && !probed, "timeout");

        // 実機 Android で旧ヘルパー（0.9.20 以下）に ShellTool が無いときの出力は exit 134 / "Aborted"。
        // STATUS で版を確かめ、UsesLegacyA11y が真のときだけ no_shell_tool にする
        Check(Helper.ParseShellToolOutput(134, "Aborted\n", () => "0.9.20") == (1, "no_shell_tool"), "旧ヘルパー (0.9.20) の Aborted は no_shell_tool");
        Check(Helper.ParseShellToolOutput(134, "Aborted\n", () => "0.9.21") == (1, "error=Aborted"), "新ヘルパー (0.9.21) の Aborted はエラー");
        Check(Helper.ParseShellToolOutput(134, "Aborted\n", () => null) == (1, "error=Aborted"), "版が取れない Aborted はエラー");
        Check(Helper.ParseShellToolOutput(134, "Aborted\n") == (1, "error=Aborted"), "版照会なしの Aborted はエラー");
        // 無応答・adb エラーは版が取れないためエラー（旧方式フォールバックで result=0 成功扱いになるのを防ぐ）
        Check(Helper.ParseShellToolOutput(1, "", () => null) == (1, "error=no_response"), "空出力");
        Check(Helper.ParseShellToolOutput(1, "error: device offline\n", () => null) == (1, "error=error: device offline"), "adb エラー");
    }

    static void OpenNoticeDecision()
    {
        bool called = false;
        var ok = Helper.ResolveOpenNotice((0, "ok"), () => { called = true; return "ok"; });
        Check(ok == (true, null) && !called, "ShellTool 成功時はフォールバックしない");

        foreach (var benign in new[] { "error=gone", "error=nodisplay", "error=canceled" })
        {
            called = false;
            var r = Helper.ResolveOpenNotice((1, benign), () => { called = true; return "ok"; });
            Check(r == (false, null) && !called, benign + " は想定内失敗");
        }

        // 結果コード 100 以上（START_SWITCHES_CANCELED / START_ABORTED 等）が返った起動失敗は OPEN_NOTICE へ回さない
        // （Android 11〜16 では BAL ブロック時の 102 が 0 に置き換えられるが、100 以上が返る場合はフォールバックしない）
        called = false;
        Check(Helper.ResolveOpenNotice((1, "error=start_failed:102"), () => { called = true; return "ok"; }) == (false, "error=start_failed:102") && !called,
            "start_failed はフォールバックせず失敗を返す");

        // 旧ヘルパー（no_shell_tool）は OPEN_NOTICE へフォールバック
        called = false;
        Check(Helper.ResolveOpenNotice((1, "no_shell_tool"), () => { called = true; return "ok"; }) == (true, null) && called, "旧ヘルパーフォールバック成功");
        Check(Helper.ResolveOpenNotice((1, "no_shell_tool"), () => "error=gone") == (false, null), "旧ヘルパー gone はエラーなし");

        // ShellTool が想定外エラー（NPE 等）のとき: 旧方式へフォールバックし、それも駄目なら理由を返す（無言にしない）
        called = false;
        Check(Helper.ResolveOpenNotice((1, "error=NullPointerException:boom"), () => { called = true; return "ok"; }) == (true, null) && called, "想定外エラー→フォールバック成功");
        Check(Helper.ResolveOpenNotice((1, "error=NullPointerException:boom"), () => "error=canceled") == (false, "error=NullPointerException:boom"), "想定外エラー→フォールバック失敗は理由を返す");
    }

    static void HelperA11yStatus()
    {
        Check(Helper.UsesLegacyA11y("0.9.20"), "0.9.20 は旧方式");
        Check(Helper.UsesLegacyA11y("0.9.0"), "0.9.0 は旧方式");
        Check(!Helper.UsesLegacyA11y("0.9.21"), "0.9.21 は新方式");
        Check(!Helper.UsesLegacyA11y("0.9.22"), "0.9.22 は新方式");
        Check(!Helper.UsesLegacyA11y("1.0.0"), "1.0.0 は新方式");
        Check(!Helper.UsesLegacyA11y(null), "null");
        Check(!Helper.UsesLegacyA11y("0.4.0 以前"), "読めない版");

        Check(Helper.ParseA11yStatus("true") == true, "a11y=true");
        Check(Helper.ParseA11yStatus("false") == false, "a11y=false");
        Check(Helper.ParseA11yStatus("none") == null, "a11y=none");
        Check(Helper.ParseA11yStatus(null) == null, "a11y=null");
    }

    static void SessionEndDecision()
    {
        Check(Helper.ParseSessionEndWaitMs("wait") == Helper.DefaultSessionEndWaitMs, "wait 既定時間");
        Check(Helper.ParseSessionEndWaitMs("wait:0") == Helper.SessionEndWaitMarginMs, "wait:0");
        Check(Helper.ParseSessionEndWaitMs("wait:12000") == 12000 + Helper.SessionEndWaitMarginMs, "wait:12000");
        Check(Helper.ParseSessionEndWaitMs("wait:99999") == Helper.MaxSessionEndWaitMs + Helper.SessionEndWaitMarginMs, "wait 上限クランプ");
        Check(Helper.ParseSessionEndWaitMs("wait:-1") == null, "負の wait");
        Check(Helper.ParseSessionEndWaitMs("wait:abc") == null, "不正な wait");
        Check(Helper.ParseSessionEndWaitMs("busy") == null, "busy は待機しない");
        Check(Helper.ParseSessionEndWaitMs("sleep") == null, "sleep は待機しない");
        Check(Helper.ParseSessionEndWaitMs(null) == null, "null");

        int slept = -1, calls = 0;
        Check(Helper.ResolveSessionEnd(() => { calls++; return "sleep"; }, ms => slept = ms) && calls == 1 && slept == -1, "即 sleep");
        calls = 0; slept = -1;
        Check(!Helper.ResolveSessionEnd(() => { calls++; return "busy"; }, ms => slept = ms) && calls == 1 && slept == -1, "busy は再試行しない");
        calls = 0; slept = -1;
        Check(!Helper.ResolveSessionEnd(() => { calls++; return "keep"; }, ms => slept = ms) && calls == 1 && slept == -1, "keep は再試行しない");

        // 猶予中（wait:<残りms>）→ 猶予 + マージン待機して 1 回だけ再試行 → sleep
        calls = 0; slept = -1;
        Check(Helper.ResolveSessionEnd(() => ++calls == 1 ? "wait:12000" : "sleep", ms => slept = ms)
            && calls == 2 && slept == 12500, "wait 後の再試行で sleep");

        // 猶予後に他 PC が開いていた（busy）または再び猶予中（wait）→ 2 回目以降は再試行せず false
        calls = 0; slept = -1;
        Check(!Helper.ResolveSessionEnd(() => ++calls == 1 ? "wait:3000" : "busy", ms => slept = ms)
            && calls == 2 && slept == 3500, "wait 後の再試行で busy");
        calls = 0; slept = -1;
        Check(!Helper.ResolveSessionEnd(() => { calls++; return "wait:4000"; }, ms => slept = ms)
            && calls == 2 && slept == 4500, "連続 wait でも再試行は 1 回だけ");
    }

    static void PickerMerge()
    {
        var before = new List<PinnedApp>
        {
            new() { Name = "A", Package = "com.example.a", Size = "1920x1080/240", Window = "10,20,800,600" },
            new() { Name = "B", Package = "com.example.b", Size = "", Window = "1,2,3,4" },
            new() { Name = "C", Package = "com.example.c", Size = "1440x1440/240", Window = "" },
        };
        // 画面側は古い値を持っている（開いている間にトレイがウィンドウ位置を書き換えた場合も含む）
        var pinned = new List<PinnedApp>
        {
            new() { Name = "A", Package = "com.example.a", Size = "", Window = "" },
            new() { Name = "B", Package = "com.example.b", Size = "1440x1440/240", Window = "" },
            new() { Name = "D", Package = "com.example.d", Size = "", Window = "" },
        };
        var edits = new Dictionary<string, string> { ["com.example.b"] = "1440x1440/240" };
        var merged = Picker.MergeForSave(before, pinned, edits);
        Check(merged.Count == 3, "件数");
        Check(merged[0].Name == "A" && merged[0].Size == "1920x1080/240" && merged[0].Window == "10,20,800,600", "形を変えていないアプリは今の設定を引き継ぐ");
        Check(merged[1].Name == "B" && merged[1].Size == "1440x1440/240" && merged[1].Window == "", "形を変えたアプリは新しい形・ウィンドウ記憶クリア");
        Check(merged[2].Name == "D" && merged[2].Size == "" && merged[2].Window == "", "新しく追加したアプリ");
        Check(before[0].Size == "1920x1080/240" && before[1].Window == "1,2,3,4", "元の設定の一覧を書き換えない");
    }

    static void NotifyFilter()
    {
        var cfg = new Config { PinnedApps = [new() { Name = "A", Package = "com.example.a" }] };
        Check(Channel.NotificationAllowed(cfg, "com.example.a") && Channel.NotificationAllowed(cfg, "com.example.b"), "すべてのアプリ（既定）");
        cfg.ForwardOnlyPinnedApps = true;
        Check(Channel.NotificationAllowed(cfg, "com.example.a"), "PC で開くアプリは通す");
        Check(!Channel.NotificationAllowed(cfg, "com.example.b"), "PC で開かないアプリは出さない");
        cfg.PinnedApps.Clear();
        Check(!Channel.NotificationAllowed(cfg, "com.example.a"), "ピン留めが無ければ何も出さない");
    }

    static void TextShare()
    {
        // "hello" の UTF-8 と SHA-256（Android 側の ChannelTest.java と同じ値）
        const string helloSha = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
        byte[] hello = "hello"u8.ToArray();
        Check(Channel.ReadText(new MemoryStream(hello), ["TXT", "5", helloSha]) == "hello", "ASCII テキスト");

        var jp = "https://droidwindow.app/\nこんにちは";
        var jpBytes = Encoding.UTF8.GetBytes(jp);
        var jpSha = Hex(SHA256.HashData(jpBytes));
        Check(Channel.ReadText(new MemoryStream(jpBytes), ["TXT", jpBytes.Length.ToString(), jpSha]) == jp, "UTF-8 複数行テキスト");

        // 改ざん・見出し不正は null
        var tampered = (byte[])hello.Clone();
        tampered[0] ^= 1;
        Check(Channel.ReadText(new MemoryStream(tampered), ["TXT", "5", helloSha]) == null, "本文改ざん");
        Check(Channel.ReadText(new MemoryStream(hello), ["TXT", "5", new string('0', 64)]) == null, "SHA-256 不一致");
        foreach (var h in new[] { "TXT 5", "TXT 0 " + helloSha, "TXT 1048577 " + helloSha, "TXT 5 " + helloSha[1..], "TXT 5 z" + helloSha[1..] })
            Check(Channel.ReadText(new MemoryStream(hello), h.Split(' ')) == null, h);
    }

    static void TextRefused()
    {
        foreach (var head in new[] { "TXT 5 " + new string('0', 64), "TXT 5", "TXT 0 " + new string('0', 64) })
        {
            using var c = Dial();
            Open(c, head);
            if (head.StartsWith("TXT 5 ", StringComparison.Ordinal)) c.GetStream().Write("hello"u8);
            Check(Line(c) == "NG", head);
        }
    }

    static void PasteErrorClassification()
    {
        Check(KeyHook.ClassifyPasteShellResult(0, "ok").Message == null, "paste ok");
        Check(KeyHook.ClassifyPasteShellResult(1, "no_focus") is { Message: not null, Modal: false }, "paste no_focus -> balloon");
        Check(KeyHook.ClassifyPasteShellResult(1, "failed") is { Message: not null, Modal: false }, "paste failed -> balloon");
        Check(KeyHook.ClassifyPasteShellResult(1, "no_helper") is { Message: not null, Modal: true }, "paste no_helper -> modal");
        Check(KeyHook.ClassifyPasteShellResult(1, "error=boom") is { Message: not null, Modal: true }, "paste error -> modal");

        Check(KeyHook.ClassifyPasteImageShellResult(0, "ok").Message == null, "image ok");
        Check(KeyHook.ClassifyPasteImageShellResult(3, "locked") is { Message: not null, Modal: false }, "image locked -> balloon");
        Check(KeyHook.ClassifyPasteImageShellResult(1, "no_focus") is { Message: not null, Modal: false }, "image no_focus -> balloon");
        Check(KeyHook.ClassifyPasteImageShellResult(1, "failed") is { Message: not null, Modal: false }, "image failed -> balloon");
        Check(KeyHook.ClassifyPasteImageShellResult(1, "no_helper") is { Message: not null, Modal: true }, "image no_helper -> modal");
        Check(KeyHook.ClassifyPasteImageShellResult(1, "error=boom") is { Message: not null, Modal: true }, "image error -> modal");
    }

    static void PickerListKey()
    {
        const uint WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
        const int VK_SPACE = 0x20, VK_DELETE = 0x2E, VK_UP = 0x26, VK_DOWN = 0x28;
        Check(Picker.ResolveListKey(false, true, WM_SYSKEYDOWN, VK_UP, alt: true, ctrl: false) == Picker.ListAction.MoveUp, "Alt+Up (WM_SYSKEYDOWN)");
        Check(Picker.ResolveListKey(false, true, WM_SYSKEYDOWN, VK_DOWN, alt: true, ctrl: false) == Picker.ListAction.MoveDown, "Alt+Down (WM_SYSKEYDOWN)");
        Check(Picker.ResolveListKey(false, true, WM_KEYDOWN, VK_UP, alt: false, ctrl: false) == Picker.ListAction.None, "Up without Alt");
        Check(Picker.ResolveListKey(false, true, WM_SYSKEYDOWN, VK_UP, alt: true, ctrl: true) == Picker.ListAction.None, "Ctrl+Alt+Up ignored");
        Check(Picker.ResolveListKey(true, false, WM_SYSKEYDOWN, VK_UP, alt: true, ctrl: false) == Picker.ListAction.None, "Alt+Up on left list ignored");
        Check(Picker.ResolveListKey(true, false, WM_KEYDOWN, VK_SPACE, alt: false, ctrl: false) == Picker.ListAction.Add, "Space on left list");
        Check(Picker.ResolveListKey(true, false, WM_SYSKEYDOWN, VK_SPACE, alt: true, ctrl: false) == Picker.ListAction.None, "Alt+Space ignored");
        Check(Picker.ResolveListKey(false, true, WM_KEYDOWN, VK_DELETE, alt: false, ctrl: false) == Picker.ListAction.Remove, "Delete on right list");
    }

    static void RecordedFileCheck()
    {
        var dir = Path.Combine(Path.GetTempPath(), "droidwindow-rec-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var missing = Path.Combine(dir, "missing.mp4");
            var empty = Path.Combine(dir, "empty.mp4");
            var ok = Path.Combine(dir, "ok.mp4");
            File.WriteAllBytes(empty, []);
            File.WriteAllBytes(ok, [1, 2, 3, 4]);
            Check(!Session.IsRecordedFile(null), "null");
            Check(!Session.IsRecordedFile(""), "empty path");
            Check(!Session.IsRecordedFile(missing), "missing file");
            Check(!Session.IsRecordedFile(empty), "0-byte file");
            Check(Session.IsRecordedFile(ok), "non-empty file");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
