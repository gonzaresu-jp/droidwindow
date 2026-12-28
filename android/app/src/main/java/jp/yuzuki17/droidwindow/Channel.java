package jp.yuzuki17.droidwindow;

import android.content.Context;
import android.content.SharedPreferences;
import android.net.LocalSocket;
import android.net.LocalSocketAddress;

import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

/**
 * PC（トレイ常駐中の DroidWindow）へ知らせる通り道。用があるときだけつなぎ、1 件送って閉じる（常時接続・ポーリングなし）。
 * PC がアプリを開くときに adb reverse で作る入口（抽象名前空間のソケット scrcpyhelper_pc）につなぐ。
 * 他のアプリも同じ入口につなげ、入口の名前を先に取って PC のふりもできるので、
 * PC が合言葉を知っていることを確かめてから本文を送る（手順は PC 側の Channel.cs に書いてある）。
 * 両方の乱数と見出しに HMAC をかけるので、やりとりを一度見られても使い回せない。画像の本文は、SHA-256 を見出しに入れて一緒に確かめてもらう。
 * 合言葉はここで作ってこのアプリの中だけに持ち、PC には adb（shell だけが呼べる InfoReceiver）で渡す。
 * INTERNET 権限は使わない（adb の中を通る）。
 * 0.9.16 から、PC ごとに入口の名前を変える（同じ名前だと、あとからつないだ PC は入口を作れず、1 台にしか届かなかった）。
 * PC が CHANNEL で名前を伝え、ここで覚えておき、送るときは覚えている PC のそれぞれへ送る。古い PC は共通の名前（SOCKET）を使う。
 */
final class Channel {
    static final String SOCKET = "scrcpyhelper_pc";
    /** PC へ送るテキスト（UTF-8）の最大バイト数（PC 側の Channel.MaxText と同じ） */
    static final int MAX_TEXT_BYTES = 1 << 20;
    private static final SecureRandom RANDOM = new SecureRandom();

    /** 本文の続き（画像の画素など、大きいものを流し込む） */
    interface Body { void write(OutputStream out) throws IOException; }

    static synchronized String token(Context c) {
        SharedPreferences p = Restorer.prefs(c);
        String t = p.getString("channel_token", null);
        if (t == null) {
            byte[] b = new byte[32];
            RANDOM.nextBytes(b);
            t = hex(b);
            p.edit().putString("channel_token", t).apply();
        }
        return t;
    }

    /**
     * 覚えている PC 1 台分。call: 着信を「鳴っている間だけ」知らせる CALL を受け取れる PC（0.9.20 以降。CHANNEL の call）。
     * imgsha: 画像の本文の SHA-256 を確かめる PC（CHANNEL の imgsha）。付けないと受け取らない。知らない古い PC は、付けると受け取らない。
     * 前のヘルパーが書いた、項目の少ない登録（4 つ・5 つ）も読む（無い項目は false）
     */
    static final class Pc {
        final String sock; final boolean notify, ntfid, call, imgsha; final long seen;
        Pc(String sock, boolean notify, boolean ntfid, boolean call, boolean imgsha, long seen) {
            this.sock = sock; this.notify = notify; this.ntfid = ntfid; this.call = call; this.imgsha = imgsha; this.seen = seen;
        }
        String encode() { return sock + "|" + notify + "|" + ntfid + "|" + seen + "|" + call + "|" + imgsha; }
        /** encode の逆。形がおかしければ null */
        static Pc parse(String e) {
            String[] f = e.split("\\|");
            if (f.length < 4 || f.length > 6) return null;
            try {
                return new Pc(f[0], Boolean.parseBoolean(f[1]), Boolean.parseBoolean(f[2]), f.length > 4 && Boolean.parseBoolean(f[4]),
                        f.length > 5 && Boolean.parseBoolean(f[5]), Long.parseLong(f[3]));
            } catch (NumberFormatException x) { return null; }
        }
        /** この PC へ送る画像の見出し。digest: 本文の SHA-256（確かめる PC にだけ付ける） */
        String imageHead(String head, String digest) { return imgsha ? head + " " + digest : head; }
    }

    /**
     * しばらく登録し直してこない PC は忘れる。PC のトレイはつながっている間 5 分ごとに登録し直す（TrayStatus.Link）ので、
     * 15 分来なければ、その PC は切れている・スリープ・終了したとみなす（切れた PC へ送って待たされたり、通知を出し続けたりしないように）
     */
    private static final long FORGET_MS = 15L * 60 * 1000;

    /** 覚えている PC のうち、忘れていないもの */
    static synchronized List<Pc> pcs(Context c) {
        SharedPreferences p = Restorer.prefs(c);
        List<Pc> list = new ArrayList<>();
        long now = System.currentTimeMillis();
        if (!p.contains("pcs")) {
            // 0.9.15 までは 1 台分（共通の名前）だけ覚えていた
            if (p.contains("notify")) list.add(new Pc(SOCKET, p.getBoolean("notify", false), p.getBoolean("ntfid", false), false, false, now));
            return list;
        }
        for (String e : p.getStringSet("pcs", new HashSet<>())) {
            Pc pc = Pc.parse(e);
            if (pc != null && now - pc.seen <= FORGET_MS && pc.seen <= now + 60000) list.add(pc);
        }
        return list;
    }

    /** どれかの PC が通知を受け取るか（通知を読むサービスが、送る必要があるかを見る） */
    static boolean anyNotify(Context c) {
        for (Pc pc : pcs(c)) if (pc.notify) return true;
        return false;
    }

    /** 通知の番号を受け取れる PC があるか */
    static boolean anyNoticeId(Context c) {
        for (Pc pc : pcs(c)) if (pc.notify && pc.ntfid) return true;
        return false;
    }

    /**
     * PC の CHANNEL から: その PC の入口の名前と設定を覚える。名前が無い（古い PC）・使えない文字を含むときは共通の名前。
     * dropLegacy: この PC が更新前に共通の名前を使っていた（PC が自分の接続にその入口を見つけた）。共通の名前の登録を消す。
     * 覚えた名前を返す（PC への返事にはこちらを使う。受け取ったままの名前を返すと、使っていない名前を伝えてしまう）
     */
    static synchronized String register(Context c, String sock, boolean notify, boolean ntfid, boolean call, boolean imgsha, boolean dropLegacy) {
        if (sock == null || !sock.matches("[a-z0-9_]{1,64}")) sock = SOCKET;
        Set<String> out = new HashSet<>();
        out.add(new Pc(sock, notify, ntfid, call, imgsha, System.currentTimeMillis()).encode());
        for (Pc pc : pcs(c)) {
            if (pc.sock.equals(sock)) continue;
            // 更新前の同じ PC が共通の名前で登録していたら消す（同じ PC へ二重に送らないため。ほかの古い PC の登録は残す）
            if (pc.sock.equals(SOCKET) && !sock.equals(SOCKET) && dropLegacy) continue;
            out.add(pc.encode());
        }
        Restorer.prefs(c).edit().putStringSet("pcs", out).apply();
        return sock;
    }

    /** PC のトレイが終わるとき（BYE）: その PC を忘れる（通知を出し続けたり、待たされたりしないように） */
    static synchronized void forget(Context c, String sock) {
        if (sock == null) return;
        Set<String> out = new HashSet<>();
        for (Pc pc : pcs(c)) if (!pc.sock.equals(sock)) out.add(pc.encode());
        Restorer.prefs(c).edit().putStringSet("pcs", out).apply();
    }

    /** 全部の PC へ同時に送る（1 台が応答しなくても、ほかの PC が待たされないように）。返事を PC の順に返す */
    private static List<String> requestAll(Context c, List<Pc> to, java.util.function.Function<Pc, String> head, Body body) {
        List<String> replies = new ArrayList<>();
        if (to.isEmpty()) return replies;
        if (to.size() == 1) { replies.add(requestTo(c, to.get(0).sock, head.apply(to.get(0)), body)); return replies; }
        String[] r = new String[to.size()];
        List<Thread> threads = new ArrayList<>();
        for (int i = 0; i < to.size(); i++) {
            final int k = i;
            Thread t = new Thread(() -> {
                String x = requestTo(c, to.get(k).sock, head.apply(to.get(k)), body);
                synchronized (r) { r[k] = x; }
            }, "channel-send");
            t.start();
            threads.add(t);
        }
        try {
            for (Thread t : threads) t.join();
        } catch (InterruptedException e) {
            // 待っている側が止められた（通知を送るサービスが終わるなど）。送っている途中のものにも伝えて、待たずに戻る
            // （ソケットの読み書きは割り込みでは止まらないが、それぞれの待ち時間で終わる）
            for (Thread t : threads) t.interrupt();
            Thread.currentThread().interrupt();
        }
        synchronized (r) { for (String x : r) replies.add(x); }
        return replies;
    }

    /**
     * 画像の見出し head（1 行）と本文 body を、覚えている PC のそれぞれへ送る。どれかが受け取って OK を返したら true。
     * 見出しは本文より先に送るので、本文の SHA-256 はつなぐ前に一度 body を流して計算しておく（body は何度呼んでも同じものを書くこと）
     */
    static boolean sendImage(Context c, String head, Body body) throws IOException {
        List<Pc> to = pcs(c);
        boolean need = false;
        for (Pc pc : to) need |= pc.imgsha;
        String digest = need ? digest(body) : null;
        return requestAll(c, to, pc -> pc.imageHead(head, digest), body).contains("OK");
    }

    /** テキスト送信の見出し "TXT <UTF-8 のバイト数> <本文の SHA-256（16 進 64 桁）>" */
    static String textHead(byte[] utf8) throws IOException {
        return "TXT " + utf8.length + " " + digest(out -> out.write(utf8));
    }

    /** 共有されたテキスト（UTF-8 バイト列）を、覚えている PC のそれぞれへ送る。どれかが OK を返したら true */
    static boolean sendText(Context c, byte[] utf8) throws IOException {
        if (utf8 == null || utf8.length == 0 || utf8.length > MAX_TEXT_BYTES) return false;
        List<Pc> to = pcs(c);
        if (to.isEmpty()) return false;
        String head = textHead(utf8);
        return requestAll(c, to, pc -> head, out -> out.write(utf8)).contains("OK");
    }

    /** body が書くもの全体の SHA-256（16 進 64 桁）。ためずに計算する（画素は最大 64 MB ある） */
    static String digest(Body body) throws IOException {
        MessageDigest md;
        try {
            md = MessageDigest.getInstance("SHA-256");
        } catch (GeneralSecurityException e) {
            throw new IOException(e);
        }
        body.write(new OutputStream() {
            @Override public void write(int b) { md.update((byte) b); }
            @Override public void write(byte[] b, int off, int len) { md.update(b, off, len); }
        });
        return hex(md.digest());
    }

    /** 通知を、受け取る設定の PC のそれぞれへ送る。id: 通知の番号（受け取れる PC にだけ付ける。null なら付けない） */
    static boolean sendNotice(Context c, String line, Integer id) {
        List<Pc> to = new ArrayList<>();
        for (Pc pc : pcs(c)) if (pc.notify) to.add(pc);
        return requestAll(c, to, pc -> pc.ntfid && id != null ? line + " " + id : line, null).contains("OK");
    }

    /**
     * 電話の着信が鳴り始めたことを、通知を受け取る設定の PC のそれぞれへ送る。
     * CALL を受け取れる PC には callLine（鳴っている間だけ PC でも知らせる）、受け取れない PC（0.9.19 まで）には
     * ふつうの通知の行 ntfLine を 1 回だけ送る（id は sendNotice と同じ通知の番号）
     */
    static boolean sendCall(Context c, String callLine, String ntfLine, Integer id) {
        List<Pc> to = new ArrayList<>();
        for (Pc pc : pcs(c)) if (pc.notify) to.add(pc);
        return requestAll(c, to, pc -> pc.call ? callLine : pc.ntfid && id != null ? ntfLine + " " + id : ntfLine, null).contains("OK");
    }

    /**
     * 着信が終わった（出た・切れた・拒否した）ことを、CALL を受け取れる PC のそれぞれへ送る。
     * 鳴っている間に PC が通知の転送をオフにしても止められるよう、転送の設定は見ない（PC は鳴らしていなければ何もしない）
     */
    static boolean sendCallEnd(Context c, String line) {
        List<Pc> to = new ArrayList<>();
        for (Pc pc : pcs(c)) if (pc.call) to.add(pc);
        return requestAll(c, to, pc -> line, null).contains("OK");
    }

    /** head と body を、覚えている PC へ送り、最初に返ってきた返事（1 行）を返す。どこにもつながらないときは null */
    static String request(Context c, String head, Body body) {
        for (String r : requestAll(c, pcs(c), pc -> head, body)) if (r != null) return r;
        return null;
    }

    private static String requestTo(Context c, String sock, String head, Body body) {
        byte[] token = unhex(token(c));
        try (LocalSocket s = new LocalSocket()) {
            s.connect(new LocalSocketAddress(sock)); // 抽象名前空間
            // 確かめ合うまでは短く待つ（スリープした PC へは adb の中で止まることがある）。本文を送ったあとの返事は長めに待つ
            s.setSoTimeout(5000);
            InputStream in = s.getInputStream();
            OutputStream out = new BufferedOutputStream(s.getOutputStream(), 1 << 16);
            byte[] n = new byte[16];
            RANDOM.nextBytes(n);
            String mine = hex(n);
            line(out, "SH2 " + mine + " " + hex(sha256(token)).substring(0, 16));
            out.flush();
            String[] reply = readLine(in).split(" ");
            if (reply.length != 2 || !reply[1].matches("[0-9a-f]{32}")) return null;
            String nonce = mine + ":" + reply[1];
            byte[] pc = reply[0].getBytes(StandardCharsets.US_ASCII);
            if (!MessageDigest.isEqual(pc, mac(token, "pc:" + nonce).getBytes(StandardCharsets.US_ASCII))) return null;
            // 確かめ合えたら、本文を送る前に待ち時間を延ばす。この待ち時間は受け取りだけでなく送り出しにも効くので、
            // 送ったあとで延ばしたのでは、Wi-Fi 越しの大きな画像の送り出しが 5 秒で切れてしまう
            s.setSoTimeout(15000);
            line(out, head);
            line(out, mac(token, "phone:" + nonce + ":" + head));
            if (body != null) body.write(out);
            out.flush();
            return readLine(in);
        } catch (IOException | GeneralSecurityException e) {
            return null;
        }
    }

    static String b64(String s) {
        return android.util.Base64.encodeToString((s == null ? "" : s).getBytes(StandardCharsets.UTF_8), android.util.Base64.NO_WRAP);
    }

    private static void line(OutputStream out, String s) throws IOException {
        out.write((s + "\n").getBytes(StandardCharsets.UTF_8));
    }

    private static String readLine(InputStream in) throws IOException {
        ByteArrayOutputStream b = new ByteArrayOutputStream();
        for (int x; (x = in.read()) != '\n'; ) {
            if (x < 0 || b.size() > 256) throw new IOException("bad reply");
            b.write(x);
        }
        return b.toString("US-ASCII");
    }

    private static String mac(byte[] key, String msg) throws GeneralSecurityException {
        Mac m = Mac.getInstance("HmacSHA256");
        m.init(new SecretKeySpec(key, "HmacSHA256"));
        return hex(m.doFinal(msg.getBytes(StandardCharsets.UTF_8)));
    }

    private static byte[] sha256(byte[] b) throws GeneralSecurityException {
        return MessageDigest.getInstance("SHA-256").digest(b);
    }

    private static String hex(byte[] b) {
        StringBuilder s = new StringBuilder(b.length * 2);
        for (byte x : b) s.append(String.format("%02x", x));
        return s.toString();
    }

    private static byte[] unhex(String s) {
        byte[] b = new byte[s.length() / 2];
        for (int i = 0; i < b.length; i++) b[i] = (byte) Integer.parseInt(s.substring(i * 2, i * 2 + 2), 16);
        return b;
    }
}
