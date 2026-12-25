package jp.yuzuki17.droidwindow;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.util.Base64;

import java.io.ByteArrayOutputStream;

/**
 * PC 側ランチャーが状態やアプリのアイコンを読むための窓口（adb shell am broadcast）。
 *   ICON   extra pkg → 結果データにアイコン PNG（96px）の base64
 *   STATUS          → 結果データに "version=..;a11y=none;trusted=a|b;grant=true|false"（0.9.21 以降はユーザー補助を使わないため a11y=none）
 *   CHANNEL extra notify → 通知の転送のオン・オフを覚え、結果データに PC への通り道の合言葉 "token=<hex>"（Channel）
 *           extra ntfid（0.9.3 以降の PC）→ 通知に番号を付けて送ってよい（NotifyService）
 *           extra call（0.9.20 以降の PC）→ 電話の着信を CALL で送ってよい（鳴っている間だけ PC でも知らせる。NotifyService）
 *   OPEN_NOTICE extra id（extra display: 開く仮想ディスプレイ。0.9.17 以降の PC）→ その番号の通知を押したときの画面を scrcpy の仮想ディスプレイで開く。結果データは "ok" か "error=..."
 *   SESSION_END     → PC のウィンドウを閉じたときに呼ぶ（0.9.21 以降）。ほかが開いていれば "busy"、開始直後の猶予中なら "wait:<残りms>"、画面を消すべきなら "sleep"、そのままなら "keep"
 *   BYE extra sock  → PC のトレイが終わる。その PC を忘れる（0.9.17 以降）
 *   TRUST           → 今の Wi-Fi のネットワークを信頼し、"ssid=<ネットワーク>"（読めなければ空）を返す（0.9.9 以降。0.9.15 から Wi-Fi 名ではなくネットワークの範囲とルーター）
 *   PING extra via（usb|wifi）→ 0.9.4〜0.9.5 の PC のトレイが 15 秒ごとに送るつながっている印。時刻と経路を覚える（MainActivity の表示に使う。いまの PC は送らず、ヘルパーの画面から HELLO で聞く）
 * Manifest で android.permission.DUMP を要求しているので adb（shell）からしか呼べない。
 */
public final class InfoReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context c, Intent intent) {
        String action = String.valueOf(intent.getAction());
        try {
            if (action.endsWith(".ICON")) {
                Drawable d = c.getPackageManager().getApplicationIcon(intent.getStringExtra("pkg"));
                Bitmap b = Bitmap.createBitmap(96, 96, Bitmap.Config.ARGB_8888);
                d.setBounds(0, 0, 96, 96);
                d.draw(new Canvas(b));
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                b.compress(Bitmap.CompressFormat.PNG, 100, out);
                setResult(0, Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP), null);
            } else if (action.endsWith(".STATUS")) {
                String v = c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionName;
                setResult(0, "version=" + v + ";a11y=none"
                        + ";trusted=" + String.join("|", Restorer.trusted(c))
                        + ";grant=" + (c.checkSelfPermission(android.Manifest.permission.WRITE_SECURE_SETTINGS)
                                == android.content.pm.PackageManager.PERMISSION_GRANTED), null);
            } else if (action.endsWith(".CHANNEL")) {
                String sock = intent.getStringExtra("sock");
                // 覚えた名前（使えない文字を含む名前は共通の名前に直される）を返す。受け取ったままの名前は返さない
                String saved = Channel.register(c, sock, intent.getBooleanExtra("notify", false), intent.getBooleanExtra("ntfid", false),
                        intent.getBooleanExtra("call", false), intent.getBooleanExtra("imgsha", false), intent.getBooleanExtra("dropLegacy", false));
                // sock: 覚えた入口の名前（PC はこれが自分の名前と同じなら、PC ごとの入口を使う）。anyNotify: どれかの PC が通知を受けるか
                setResult(0, "token=" + Channel.token(c) + (sock != null ? ";sock=" + saved : "")
                        + ";anyNotify=" + Channel.anyNotify(c), null);
            } else if (action.endsWith(".BYE")) {
                Channel.forget(c, intent.getStringExtra("sock"));
                setResult(0, "ok", null);
            } else if (action.endsWith(".PING")) {
                Restorer.prefs(c).edit().putLong("pc_seen", System.currentTimeMillis())
                        .putString("pc_via", "wifi".equals(intent.getStringExtra("via")) ? "wifi" : "usb").apply();
                setResult(0, "ok", null);
            } else if (action.endsWith(".TRUST")) {
                // PC の「Wi-Fi でつなぐ」から: 今の Wi-Fi を信頼する Wi-Fi に入れる（次からワイヤレス デバッグを自動でオンにするため）。
                // ネットワークが読めない（IPv4 がないなど）ときは空で返し、PC がヘルパーの画面で信頼するよう案内する
                String ssid = Restorer.currentNetwork(c);
                if (ssid != null) Restorer.setTrusted(c, ssid, true);
                // PC から入れたばかりでヘルパーの画面を一度も開いていないと、Wi-Fi の見張りがまだ無い（再起動か更新で張られる）。
                // 信頼する Wi-Fi を決めたこのときに張っておく
                Restorer.registerNetworkTrigger(c);
                // 信頼する Wi-Fi ができたので、常駐の見張りも始める（始められなければ、次に画面を開いたとき・再起動のとき）
                Restorer.syncWatch(c);
                setResult(0, "ssid=" + (ssid == null ? "" : ssid), null);
            } else if (action.endsWith(".OPEN_NOTICE")) {
                setResult(0, NotifyService.open(c, intent.getIntExtra("id", 0), intent.getIntExtra("display", -1)), null);
            } else if (action.endsWith(".SESSION_END")) {
                setResult(0, KeepAwakeService.checkEnd(c), null);
            }
        } catch (Exception e) {
            setResult(1, "error=" + e.getClass().getSimpleName(), null);
        }
    }
}
