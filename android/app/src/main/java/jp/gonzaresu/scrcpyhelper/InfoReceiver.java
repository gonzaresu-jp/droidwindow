package jp.gonzaresu.scrcpyhelper;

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
 *   STATUS          → 結果データに "version=..;a11y=..;trusted=a|b"
 *   CHANNEL extra notify → 通知の転送のオン・オフを覚え、結果データに PC への通り道の合言葉 "token=<hex>"（Channel）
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
                setResult(0, "version=" + v + ";a11y=" + (InputService.get() != null)
                        + ";trusted=" + String.join("|", Restorer.trusted(c)), null);
            } else if (action.endsWith(".CHANNEL")) {
                Restorer.prefs(c).edit().putBoolean("notify", intent.getBooleanExtra("notify", false)).apply();
                setResult(0, "token=" + Channel.token(c), null);
            }
        } catch (Exception e) {
            setResult(1, "error=" + e.getClass().getSimpleName(), null);
        }
    }
}
