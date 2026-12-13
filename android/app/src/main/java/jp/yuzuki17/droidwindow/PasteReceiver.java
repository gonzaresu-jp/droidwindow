package jp.yuzuki17.droidwindow;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.util.Base64;
import android.util.Log;

import java.nio.charset.StandardCharsets;

/**
 * PC 側ランチャーから adb shell am broadcast で呼ばれる。
 * PASTE はテキスト、PASTE_IMAGE は画像（ImageProvider に置いたもの）を貼る。
 * text は base64（UTF-8）で受け取る（シェルの引数で日本語や記号を壊さないため）。
 * Manifest で android.permission.DUMP を要求しているので、adb（shell）以外のアプリからは送れない。
 */
public final class PasteReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context c, Intent intent) {
        InputService s = InputService.get();
        if ("jp.yuzuki17.droidwindow.PASTE_IMAGE".equals(intent.getAction())) {
            // 画像は先に PC が ImageProvider の incoming.png に書いてある
            // 貼れないときは届いた画像を残さない（次の貼り付けで古い画像を貼らないため）
            if (s == null) { Log.w(Restorer.TAG, "paste image: accessibility service is off"); ImageProvider.discardIncoming(c, intent.getStringExtra("name")); setResultCode(2); return; }
            // ロック中は Android がどのアプリにもクリップボードを読ませないので、画像は貼れない（実測）。PC に理由を出してもらう
            if (c.getSystemService(android.app.KeyguardManager.class).isDeviceLocked()) {
                Log.w(Restorer.TAG, "paste image: device is locked");
                ImageProvider.discardIncoming(c, intent.getStringExtra("name"));
                setResultCode(3);
                return;
            }
            android.net.Uri uri = ImageProvider.takeIncoming(c, intent.getStringExtra("name"));
            setResultCode(uri != null && s.pasteImage(uri, intent.getIntExtra("display", -1)) ? 0 : 1);
            return;
        }
        String b64 = intent.getStringExtra("b64");
        if (b64 == null || s == null) {
            Log.w(Restorer.TAG, "paste: " + (s == null ? "accessibility service is off" : "no text"));
            setResultCode(2);
            return;
        }
        String text;
        try { text = new String(Base64.decode(b64, Base64.DEFAULT), StandardCharsets.UTF_8); }
        catch (IllegalArgumentException e) { Log.w(Restorer.TAG, "paste: bad base64"); setResultCode(1); return; }
        setResultCode(s.insert(text, intent.getIntExtra("display", -1)) ? 0 : 1);
    }
}
