using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ScrcpyLauncher;

/// スマホのヘルパーから PC へ知らせる通り道（トレイ常駐中だけ）。
///  - IMG: スマホの共有メニュー「PC にコピー」で送られた画像を、PC のクリップボードに入れる
///  - TXT: スマホの共有メニュー「PC にコピー」で送られたテキスト（URL・文章）を、PC のクリップボードに入れる
///  - HELLO: ヘルパーの画面を開いている間（5 秒ごと）の「PC とつながっていますか？」。"OK usb" か "OK wifi" を返す
///  - NTF: スマホの通知を PC の通知に出す（設定でオンにしたときだけ）。アプリのアイコン付き。押すとそのアプリを PC で開き、
///         通知の番号があればヘルパーに通知の開く画面（LINE ならそのトーク）を PC のウィンドウで開いてもらう（Tray.OpenNotice）
///  - CALL: 電話の着信。鳴っている間だけ PC でも知らせる（通知の転送がオンのときだけ。Ringer）。押すと電話のアプリを PC で開く
/// しくみ: トレイが 127.0.0.1 の空いているポートで待ち、アプリを開くたびに
/// adb reverse localabstract:<この PC 用の名前（PcSocket）> tcp:<ポート> でスマホ側の入口を作る（adb がつながっている間残る。PC ごとに名前を変えるので、複数の PC がそれぞれ受け取れる）。
/// ヘルパーは用があるときだけそこへつなぐ（常時接続・ポーリングなし）。
/// スマホの他のアプリも同じ入口につなげ、入口の名前を先に取って PC のふりもできるので、互いに合言葉を知っていることを確かめてから受け取る:
///   ヘルパー → "SH2 <ヘルパーの乱数> <合言葉の ID>"
///   PC      → "HMAC(合言葉, pc:<ヘルパーの乱数>:<PC の乱数>) <PC の乱数>"
///   ヘルパーが確かめてから → 本文の見出し 1 行と HMAC(合言葉, phone:<両方の乱数>:<見出し>)、続けて本文
/// 両方の乱数を入れるので、やりとりを一度見られても使い回せない。画像の本文は HMAC の外を流れるので、本文の SHA-256 を見出しに入れて一緒に確かめる。合言葉はヘルパーが作って持ち、
/// PC は adb（shell だけが呼べる窓口）の出力で受け取る。コマンドの引数には出さない
internal static class Channel
{
    public const string SocketName = "scrcpyhelper_pc";
    /// この PC 用のスマホ側の入口の名前。複数の PC につないでいても、それぞれの PC へ通知などを送れるよう、PC ごとに変える
    /// （同じ名前だと、あとからつないだ PC は入口を作れない）。PC の名前とユーザー名から作り、変わらないようにする
    public static readonly string PcSocket = "droidwindow_pc_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName + "\\" + Environment.UserName)))[..12].ToLowerInvariant();
    const int MaxSide = 4096, MaxLine = 8192, MaxPng = 64 << 20, MaxText = 1 << 20, MaxConnections = 4;
    /// 確かめ合う前の行の長さの上限（"SH2 <32 桁> <16 桁>" と HMAC の行。本文の見出しは通知の中身が入るので MaxLine まで）
    const int MaxHelloLine = 256;
    /// 確かめ合う（合言葉を知っていると分かる）までに使ってよい時間の合計。1 バイトずつゆっくり送って
    /// 受け付けの枠（MaxConnections）を占め続ける相手を、ここで切る（ReceiveTimeout は 1 回の読み取りごとの時間なので、それだけでは切れない）
    static readonly TimeSpan HandshakeLimit = TimeSpan.FromSeconds(5);
    /// 覚えておく端末の数の上限（Wi-Fi の端末名は IP:ポートで、つなぎ直すたびに変わるので、放っておくと増え続ける）
    const int MaxRemembered = 64;
    static TcpListener? _listener;
    static readonly object _gate = new();
    internal static readonly Dictionary<string, (byte[] Token, string Serial)> _tokens = new(); // 合言葉の ID → 合言葉と端末（つないだ端末ごと）
    static int _active;
    static int _warned;
    static readonly Dictionary<string, string> _hardware = new(); // 通り道を作ろうとした端末 → スマホ本体の製造番号（つなぎ直したあと同じスマホを探すため）
    static readonly Dictionary<string, string> _reversed = new(); // 通り道を作れた端末 → スマホ本体の製造番号（USB と Wi-Fi の両方でつながっているとき、同じスマホと分かるように）

    /// Ok: この接続に通り道を作れた。Shared: 同じスマホのもう一方の接続（USB と Wi-Fi）に通り道があるので、こちらには作れなかった
    /// （そちらが切れたら作り直す必要がある）。Failed: 作れない（ヘルパーが古いなど）
    public enum LinkResult { Ok, Shared, Failed }

    /// 端末とのあいだに通り道を作る（アプリを開くたびに呼ぶ。トレイのプロセスだけ）
    public static LinkResult Connect(Config cfg, string serial)
    {
        var r = Helper.ChannelToken(cfg, serial, cfg.ForwardNotifications, PcSocket);
        if (r is not { } got) return LinkResult.Failed;
        var (hex, sock) = got;
        if (hex is not { Length: 64 } || !hex.All(Uri.IsHexDigit)) return LinkResult.Failed;
        var token = Convert.FromHexString(hex);
        int port;
        lock (_gate)
        {
            if (_listener == null)
            {
                var l = new TcpListener(IPAddress.Loopback, 0);
                l.Start();
                _listener = l;
                new Thread(() => AcceptLoop(l)) { IsBackground = true, Name = "channel" }.Start();
            }
            port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            // 同じ端末の古い合言葉は捨てる（作り直すたびに増えないように）
            foreach (var k in _tokens.Where(kv => kv.Value.Serial == serial && kv.Key != Id(token)).Select(kv => kv.Key).ToList()) _tokens.Remove(k);
            // 合言葉はスマホごとに同じ（USB と Wi-Fi で同じスマホなら同じ）。端末の名前は、通り道を作れたときに決める（下）。
            // まだ無ければ仮にこの端末にしておく（作っている途中に届いた分を受け取れるように）
            _tokens.TryAdd(Id(token), (token, serial));
        }
        var (code, _) = Tools.Run(Tools.Adb(cfg), ["-s", serial, "reverse", "localabstract:" + sock, "tcp:" + port]);
        // 古いヘルパーのときに作った共通の名前の入口が残っていると、ヘルパーを更新したあと同じ PC へ二重に届くので消す
        // （この接続で作ったものだけが消える。ほかの PC の入口には触れない）
        if (sock != SocketName) Tools.Run(Tools.Adb(cfg), ["-s", serial, "reverse", "--remove", "localabstract:" + SocketName]);
        var hw = HardwareSerial(cfg, serial);
        if (hw != null) lock (_gate) { _hardware[serial] = hw; Trim(_hardware); }
        if (code == 0)
        {
            lock (_gate)
            {
                if (hw != null) { _reversed[serial] = hw; Trim(_reversed); }
                // 届いた通知を開く先は、通り道を作れたこの端末（USB と Wi-Fi の両方なら、入口がある方）
                _tokens[Id(token)] = (token, serial);
            }
            return LinkResult.Ok;
        }
        // 同じスマホが USB と Wi-Fi の両方でつながっていると、スマホ側の入口はもう一方の接続で作ってあるので、こちらでは作れない。
        // そのときは通り道はあるので、知らせない
        if (hw != null)
        {
            List<string> others;
            lock (_gate) others = _reversed.Where(kv => kv.Key != serial && kv.Value == hw).Select(kv => kv.Key).ToList();
            if (others.Count > 0)
            {
                // adb devices は 1 回だけ。もうつながっていない端末は、覚えている一覧から外す
                var online = Connector.Online(cfg).Select(d => d.Serial).ToHashSet();
                lock (_gate) foreach (var gone in others.Where(o => !online.Contains(o))) _reversed.Remove(gone);
                if (others.Any(online.Contains)) return LinkResult.Shared;
            }
        }
        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            // 入口の名前を他のアプリに取られている等。黙って使えないままにしない（トレイを起動している間に 1 回だけ）
            Tray.Balloon(L.T("スマホとの通り道を作れませんでした", "Couldn’t connect to the phone’s helper app", "无法与手机建立通道"),
                L.T("スマホの画像のコピーと通知の転送は使えません。スマホを再起動すると直ることがあります。", "Copying images from the phone and notification forwarding won’t work. Restarting the phone may fix this.", "无法复制手机图片和转发通知。重启手机可能会解决此问题。"), null);
        }
        return LinkResult.Failed;
    }

    /// 通り道を作ろうとしたときに分かった、その端末のスマホ本体の製造番号（もうつながっていない端末でも。分からなければ null）
    public static string? KnownHardware(string serial) { lock (_gate) return _hardware.GetValueOrDefault(serial); }

    /// 覚えている端末が多すぎたら、一度全部忘れる（今つながっている端末は、次に通り道を作るときにまた覚える）
    static void Trim(Dictionary<string, string> d) { if (d.Count > MaxRemembered) d.Clear(); }

    /// serial と同じスマホで、今つながっている端末（USB を抜いて Wi-Fi だけになった・Wi-Fi のポートが変わったときなど）。
    /// 見つからなければ null。どのスマホか分からない（製造番号を覚えていない）ときは、つながっているのが 1 台だけならそれ
    /// loneFallback: 製造番号を覚えていないとき、1 台だけつながっていればそれを返すか（通知の番号はスマホごとなので、通知を開くときは使わない）
    public static string? OnlineSerialOf(Config cfg, string serial, bool loneFallback = true)
    {
        var online = Connector.Online(cfg);
        if (online.Any(d => d.Serial == serial)) return serial;
        string? hw;
        lock (_gate) hw = _hardware.GetValueOrDefault(serial);
        if (hw == null) return loneFallback && online.Count == 1 ? online[0].Serial : null;
        foreach (var d in online) if (HardwareSerial(cfg, d.Serial) == hw) return d.Serial;
        return null;
    }

    /// トレイを終えるとき: つながっているスマホから、この PC の入口を外し、ヘルパーにこの PC を忘れてもらう
    /// （終わった PC へ通知を送って待たされたり、通知を読み続けたりしないように）
    public static void Goodbye(Config cfg)
    {
        foreach (var d in Connector.Online(cfg))
        {
            try { Unlink(cfg, d.Serial); }
            catch (Exception) { /* 終わるところなので、できなくても構わない（ヘルパーは 15 分で忘れる） */ }
        }
    }

    /// そのスマホから、この PC の入口を外し、ヘルパーにこの PC を忘れてもらう（トレイを終えるとき・スマホを「切る」とき）
    public static void Unlink(Config cfg, string serial)
    {
        Tools.Run(Tools.Adb(cfg), ["-s", serial, "reverse", "--remove", "localabstract:" + PcSocket], 3000);
        Tools.Run(Tools.Adb(cfg), ["-s", serial, "shell", "am", "broadcast", "-n", Helper.Package + "/.InfoReceiver",
            "-a", Helper.Package + ".BYE", "--es", "sock", PcSocket], 3000);
    }

    /// 設定画面で通知の転送を切り替えたとき、つながっているスマホにすぐ伝える（次に開くのを待たない）
    public static void ApplyNotifySetting(Config cfg)
    {
        foreach (var d in Connector.Online(cfg))
        {
            try { Helper.ChannelToken(cfg, d.Serial, cfg.ForwardNotifications, PcSocket); }
            catch (Exception) { /* 伝えられなくても、PC 側で表示しない */ }
        }
    }

    internal static string? HardwareSerial(Config cfg, string serial)
    {
        // 標準出力だけを見る（adb がサーバーを起こしたときの案内などを、製造番号と取り違えないように）
        var (code, output) = Tools.RunOut(Tools.Adb(cfg), ["-s", serial, "shell", "getprop", "ro.serialno"]);
        var s = output.Trim();
        // 製造番号を持たない機種は unknown や決まった値を返す。別のスマホを同じとみなさないよう、使わない
        if (s is "unknown" or "0123456789ABCDEF" or "0000000000000000") return null;
        return code == 0 && s.Length > 0 && s.All(c => char.IsLetterOrDigit(c) || c is '-' or '_') ? s : null;
    }

    static string Id(byte[] token) => Convert.ToHexString(SHA256.HashData(token))[..16].ToLowerInvariant();
    static string Mac(byte[] token, string msg) => Convert.ToHexString(HMACSHA256.HashData(token, Encoding.UTF8.GetBytes(msg))).ToLowerInvariant();

    internal static void AcceptLoop(TcpListener l)
    {
        while (true)
        {
            TcpClient c;
            try { c = l.AcceptTcpClient(); }
            catch (Exception)
            {
                // 待ち受けが止まったら、次に開くときに作り直す（死んだポートに入口を向け続けない）
                lock (_gate) if (_listener == l) _listener = null;
                try { l.Stop(); } catch (Exception) { }
                return;
            }
            // 同時に受けるのは数本まで（認証前の接続を大量に張られても、トレイの他の処理を止めない）
            if (Interlocked.Increment(ref _active) > MaxConnections)
            {
                Interlocked.Decrement(ref _active);
                c.Dispose();
                continue;
            }
            new Thread(() =>
            {
                // ここで例外が漏れるとトレイごと落ちるので、つなぎ直しは相手に任せて捨てる
                try { using (c) Handle(c); }
                catch (Exception) { }
                finally { Interlocked.Decrement(ref _active); }
            }) { IsBackground = true, Name = "channel-client" }.Start();
        }
    }

    static volatile bool _expiredShown;

    static void Handle(TcpClient c)
    {
        c.ReceiveTimeout = 5000; // 確かめ合うまでは短く
        c.SendTimeout = 5000;
        // 確かめ合うまでの合計の時間を区切る。過ぎたら接続を閉じる（読んでいる途中でも、閉じれば読み取りが例外で終わる）
        using var deadline = new CancellationTokenSource(HandshakeLimit);
        using var _ = deadline.Token.Register(() => { try { c.Close(); } catch (Exception) { } });
        var s = new BufferedStream(c.GetStream());
        var hello = ReadLine(s, MaxHelloLine).Split(' ');
        if (hello.Length != 3 || hello[0] != "SH2" || hello[1].Length != 32 || !hello[1].All(Uri.IsHexDigit)) return;
        byte[]? token;
        string serial;
        lock (_gate)
        {
            if (!_tokens.TryGetValue(hello[2], out var t)) return;
            (token, serial) = t;
        }
        var nonce = hello[1] + ":" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        WriteLine(s, Mac(token, "pc:" + nonce) + " " + nonce[33..]);
        var headLine = ReadLine(s, MaxLine);
        var proof = Encoding.ASCII.GetBytes(ReadLine(s, MaxHelloLine));
        if (!CryptographicOperations.FixedTimeEquals(proof, Encoding.ASCII.GetBytes(Mac(token, "phone:" + nonce + ":" + headLine)))) return;
        // 合言葉を知っている相手と分かった。ここからは合計の時間で切らない（画像は大きいことがある。読み取りごとの時間だけで見る）
        deadline.CancelAfter(Timeout.Infinite);
        if (deadline.IsCancellationRequested) return; // ちょうど時間切れで閉じたところ

        c.ReceiveTimeout = 15000; // 本文（画像）は大きいことがある
        var head = headLine.Split(' ');
        if (head[0] == "HELLO")
        {
            WriteLine(s, "OK " + (serial.Contains(':') || serial.Contains("_adb-tls-connect") ? "wifi" : "usb"));
            return;
        }
        // Store 版の体験期間が終わっていたら、通知と画像を受け取らない（つながりの確認 HELLO には答える）
        if (License.Expired)
        {
            if (!_expiredShown)
            {
                _expiredShown = true;
                Tray.Balloon(L.T("体験期間が終わりました", "Your trial has ended", "试用期已结束"),
                    L.T("通知の転送と「PC にコピー」を止めています。購入すると、また使えます。", "Notification forwarding and “Copy to PC” are paused. Buy DroidWindow to use them again.", "已暂停通知转发和“复制到电脑”。购买后即可再次使用。"),
                    License.OpenStore);
            }
            WriteLine(s, "NG");
            return;
        }
        bool ok = head[0] switch
        {
            "IMG" => Image(s, head),
            "TXT" => Text(s, head),
            "NTF" => Notice(head, serial),
            "CALL" => Call(head, serial, hello[2]),
            _ => false,
        };
        WriteLine(s, ok ? "OK" : "NG");
    }

    /// 送られた画像を、本文を確かめてから PC のクリップボードに入れる（本文の形は ReadImage）
    static bool Image(Stream s, string[] head)
    {
        // 本文の SHA-256 を付けないヘルパー（0.9.20 まで）からの画像は、本文を確かめられないので受け取らない。
        // 受け取ると、ヘルパーに「この PC は SHA-256 を確かめられる」と伝わらないようにするだけで、確かめを避けられてしまう
        if (head.Length == 4)
        {
            Tray.Balloon(L.T("スマホの画像をコピーできませんでした", "Couldn’t copy the image from the phone", "无法复制手机上的图片"), L.T("スマホのヘルパーが古いため、画像を受け取れません。ホームでヘルパーを更新してから、もう一度試してください。", "The phone’s helper app is out of date. Update it from Home, then try again.", "手机助手应用版本过旧，无法接收图片。请在主页更新后重试。"), null);
            return false;
        }
        if (!ImageHead(head, out var w, out var h, out _, out _)) return false;
        if (ReadImage(s, head) is not { } image)
        {
            Tray.Balloon(L.T("スマホの画像をコピーできませんでした", "Couldn’t copy the image from the phone", "无法复制手机上的图片"), L.T("届いた画像が、スマホから送ったものと一致しませんでした。もう一度試してください。", "The image received didn’t match the one sent from the phone. Please try again.", "收到的图片与手机发送的不一致。请重试。"), null);
            return false;
        }
        if (!ClipboardImage.Write(image.Dib, image.Png))
        {
            Tray.Balloon(L.T("スマホの画像をコピーできませんでした", "Couldn’t copy the image from the phone", "无法复制手机上的图片"), L.T("PC のクリップボードを使っているアプリがあります。もう一度試してください。", "Another app is using the PC clipboard. Please try again.", "有其他应用正在使用电脑剪贴板。请重试。"), null);
            return false;
        }
        Tray.Balloon(L.T("スマホの画像をコピーしました", "Copied the image from the phone", "已复制手机上的图片"), L.T($"{w}×{h}。PC のアプリに Ctrl+V で貼り付けられます。", $"{w}×{h}. Paste it into a PC app with Ctrl+V.", $"{w}×{h}。可在电脑应用中按 Ctrl+V 粘贴。"), null);
        return true;
    }

    /// 画像の見出し "IMG <幅> <高さ> <PNG のバイト数> <本文の SHA-256（16 進 64 桁）>" を読む。形や大きさがおかしければ false
    static bool ImageHead(string[] head, out int w, out int h, out int len, out byte[] digest)
    {
        w = h = len = 0;
        digest = [];
        if (head.Length != 5 || !int.TryParse(head[1], out w) || !int.TryParse(head[2], out h) || !int.TryParse(head[3], out len)
            || w is < 1 or > MaxSide || h is < 1 or > MaxSide || len is < 1 or > MaxPng
            || head[4].Length != 64 || !head[4].All(char.IsAsciiHexDigit)) return false;
        digest = Convert.FromHexString(head[4]);
        return true;
    }

    /// 見出しの後に続く本文（PNG と、上から下の BGRA の画素）を読み、全体の SHA-256 が見出しのものと同じときだけ返す（違えば null）。
    /// 見出しは HMAC で確かめてあるので、これで PNG と画素の両方が、合言葉を知っている相手の送ったものと分かる
    internal static (byte[] Dib, byte[] Png)? ReadImage(Stream s, string[] head)
    {
        if (!ImageHead(head, out var w, out var h, out var len, out var digest)) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var png = new byte[len];
        s.ReadExactly(png);
        hash.AppendData(png);
        int stride = w * 4;
        var dib = new byte[40 + stride * h];
        // CF_DIB は下から上の向きで置く（上から下を逆さに貼るアプリがあるため）。SHA-256 は届いた順（上から下）に計算する
        for (int y = 0; y < h; y++)
        {
            var row = dib.AsSpan(40 + (h - 1 - y) * stride, stride);
            s.ReadExactly(row);
            hash.AppendData(row);
        }
        if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), digest)) return null;
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), w);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), h);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(14), 32);
        return (dib, png);
    }

    /// 送られたテキスト（UTF-8）を、本文の SHA-256 を確かめてから PC のクリップボードに入れる（中身は報告に残さない）
    static bool Text(Stream s, string[] head)
    {
        if (!TextHead(head, out _, out _)) return false;
        if (ReadText(s, head) is not { } text)
        {
            Tray.Balloon(L.T("スマホのテキストをコピーできませんでした", "Couldn’t copy text from the phone", "无法复制手机上的文字"),
                L.T("届いたテキストが、スマホから送ったものと一致しませんでした。もう一度試してください。", "The text received didn’t match what was sent from the phone. Please try again.", "收到的文字与手机发送的不一致。请重试。"), null, diag: false);
            return false;
        }
        if (!ClipboardImage.WriteText(text))
        {
            Tray.Balloon(L.T("スマホのテキストをコピーできませんでした", "Couldn’t copy text from the phone", "无法复制手机上的文字"),
                L.T("PC のクリップボードを使っているアプリがあります。もう一度試してください。", "Another app is using the PC clipboard. Please try again.", "有其他应用正在使用电脑剪贴板。请重试。"), null, diag: false);
            return false;
        }
        Tray.Balloon(L.T("スマホのテキストをコピーしました", "Copied text from the phone", "已复制手机上的文字"),
            L.T($"{text.Length} 文字。PC のアプリに Ctrl+V で貼り付けられます。", $"{text.Length} characters. Paste it into a PC app with Ctrl+V.", $"{text.Length} 个字符。可在电脑应用中按 Ctrl+V 粘贴。"), null, diag: false);
        return true;
    }

    /// テキストの見出し "TXT <UTF-8 のバイト数> <本文の SHA-256（16 進 64 桁）>" を読む。形や大きさがおかしければ false
    static bool TextHead(string[] head, out int len, out byte[] digest)
    {
        len = 0;
        digest = [];
        if (head.Length != 3 || head[0] != "TXT" || !int.TryParse(head[1], out len)
            || len is < 1 or > MaxText
            || head[2].Length != 64 || !head[2].All(char.IsAsciiHexDigit)) return false;
        digest = Convert.FromHexString(head[2]);
        return true;
    }

    /// 見出しの後に続く UTF-8 バイト列を読み、全体の SHA-256 が見出しのものと同じときだけ文字列を返す（違えば null）
    internal static string? ReadText(Stream s, string[] head)
    {
        if (!TextHead(head, out var len, out var digest)) return null;
        var buf = new byte[len];
        s.ReadExactly(buf);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(buf), digest)) return null;
        return Encoding.UTF8.GetString(buf);
    }

    /// "NTF <パッケージ> <アプリ名> <題名> <本文> [<通知の番号>]"（番号の他は UTF-8 の base64）。
    /// 番号は 0.9.3 以降のヘルパーが、この PC が受け取れると知っているとき（ChannelToken の ntfid）だけ付ける。0 は押して開く画面が無い通知
    static bool Notice(string[] head, string serial)
    {
        if (head.Length is not (5 or 6)) return false;
        int id = 0;
        if (head.Length == 6 && (!int.TryParse(head[5], out id) || id < 0)) return false;
        string[] f;
        try { f = head[1..5].Select(x => Encoding.UTF8.GetString(Convert.FromBase64String(x))).ToArray(); }
        catch (FormatException) { return false; }
        var cfg = Config.Load();
        if (!cfg.ForwardNotifications) return true; // 設定でオフにした後に届いた分は出さない
        var (pkg, label, title, text) = (f[0], f[1], f[2], f[3]);
        if (!Helper.ValidPackage(pkg)) return false;
        if (!NotificationAllowed(cfg, pkg)) return true; // 「PC で開くアプリのみ」の設定。受け取ったが PC には出さない
        Tray.Balloon(title == "" ? label : $"{label}: {title}", text == "" ? " " : text,
            () => Tray.OpenNotice(pkg, label, serial, id), AppIcon(cfg, serial, pkg), diag: false); // 通知の中身は報告に残さない
        return true;
    }

    /// 通知を PC に出すか。ForwardOnlyPinnedApps がオンなら、PC で開くアプリ（PinnedApps）からの通知だけを出す。
    /// ヘルパーではなく PC 側で絞るので、ヘルパーを更新しなくても設定がすぐ効き、アプリを選び直すたびに入口を作り直さなくてよい
    internal static bool NotificationAllowed(Config cfg, string pkg) =>
        !cfg.ForwardOnlyPinnedApps || cfg.PinnedApps.Any(a => a.Package == pkg);

    /// "CALL RING <着信の番号> <パッケージ> <アプリ名> <題名> <本文> <通知の番号>"（着信の番号と通知の番号の他は UTF-8 の base64）か
    /// "CALL END <着信の番号>"。0.9.20 以降のヘルパーが、この PC が受け取れると知っているとき（ChannelToken の call）だけ送る。
    /// phone: どのスマホからか（合言葉の ID。USB と Wi-Fi のどちらで届いても同じ）。着信の番号はスマホごとなので、組にして覚える。
    /// 終わり（END）は、通知の転送をオフにしたあとでも受け取る（鳴っているなら止める）
    static bool Call(string[] head, string serial, string phone)
    {
        if (head.Length == 3 && head[1] == "END" && int.TryParse(head[2], out var end))
        {
            Ringer.End(phone + ":" + end);
            return true;
        }
        if (head.Length != 8 || head[1] != "RING" || !int.TryParse(head[2], out var ring) || !int.TryParse(head[7], out var id) || id < 0) return false;
        string[] f;
        try { f = head[3..7].Select(x => Encoding.UTF8.GetString(Convert.FromBase64String(x))).ToArray(); }
        catch (FormatException) { return false; }
        var cfg = Config.Load();
        if (!cfg.ForwardNotifications) return true; // 設定でオフにした後に届いた分は出さない
        var (pkg, label, title, text) = (f[0], f[1], f[2], f[3]);
        if (!Helper.ValidPackage(pkg)) return false;
        // 通知の中身（かけてきた人）は報告に残さない（Ringer が diag: false で出す）
        Ringer.Ring(phone + ":" + ring, cfg.RingOnIncomingCall, title == "" ? label : $"{label}: {title}",
            text == "" ? L.T("着信中", "Incoming call", "来电") : text,
            () => Tray.OpenNotice(pkg, label, serial, id), AppIcon(cfg, serial, pkg));
        return true;
    }

    /// 通知に出すアプリのアイコン（保存済みの PNG）。無ければスマホから取って保存する（次からも使う）。
    /// 取るのは adb の呼び出しなので、待つのは 2 秒まで（間に合わなければアイコン無しで出し、取れた分は次の通知で使う）
    static string? AppIcon(Config cfg, string serial, string pkg)
    {
        if (Helper.CachedIcon(pkg) is { } p) return p;
        var t = Task.Run(() => { try { return Helper.IconFile(cfg, serial, pkg) == null ? null : Helper.CachedIcon(pkg); } catch (Exception) { return null; } });
        return t.Wait(2000) ? t.Result : null;
    }

    static string ReadLine(Stream s, int max)
    {
        var buf = new List<byte>();
        while (true)
        {
            int b = s.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            if (b == '\n') return Encoding.UTF8.GetString(buf.ToArray());
            if (buf.Count >= max) throw new InvalidDataException("line too long");
            buf.Add((byte)b);
        }
    }

    static void WriteLine(Stream s, string line)
    {
        s.Write(Encoding.ASCII.GetBytes(line + "\n"));
        s.Flush();
    }
}
