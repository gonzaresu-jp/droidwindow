package jp.gonzaresu.scrcpyhelper;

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

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

/**
 * PC（トレイ常駐中の phonelaunch）へ知らせる通り道。用があるときだけつなぎ、1 件送って閉じる（常時接続・ポーリングなし）。
 * PC がアプリを開くときに adb reverse で作る入口（抽象名前空間のソケット scrcpyhelper_pc）につなぐ。
 * 他のアプリも同じ入口につなげ、入口の名前を先に取って PC のふりもできるので、
 * PC が合言葉を知っていることを確かめてから本文を送る（手順は PC 側の Channel.cs に書いてある）。
 * 両方の乱数と見出しに HMAC をかけるので、やりとりを一度見られても使い回せない。
 * 合言葉はここで作ってこのアプリの中だけに持ち、PC には adb（shell だけが呼べる InfoReceiver）で渡す。
 * INTERNET 権限は使わない（adb の中を通る）。
 */
final class Channel {
    static final String SOCKET = "scrcpyhelper_pc";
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

    /** head（1 行）と body を送る。PC が受け取って OK を返したら true。PC につながっていないときなどは false */
    static boolean send(Context c, String head, Body body) {
        return "OK".equals(request(c, head, body));
    }

    /** head と body を送り、PC の返事（1 行）を返す。つながっていない・確かめ合えないときは null */
    static String request(Context c, String head, Body body) {
        byte[] token = unhex(token(c));
        try (LocalSocket s = new LocalSocket()) {
            s.connect(new LocalSocketAddress(SOCKET)); // 抽象名前空間
            s.setSoTimeout(15000);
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
