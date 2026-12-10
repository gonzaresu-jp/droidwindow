package jp.gonzaresu.scrcpyhelper;

import android.content.ComponentName;
import android.content.ContentResolver;
import android.content.Context;
import android.provider.Settings;
import android.text.TextUtils;
import android.util.Log;

import java.util.ArrayList;
import java.util.List;

/**
 * 自分のユーザー補助（InputService）を、PC セッションの間だけオンにする。
 * ユーザー補助を使うアプリがオンのままだと、一部の決済アプリ（PayPay 等）が安全のため利用を制限する（実測）。
 * 常時オンをやめ、セッション開始で有効化・終了で無効化すれば、スマホ単体では常にオフになる。
 * 有効リスト（Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES）の書き換えには WRITE_SECURE_SETTINGS が要る
 * （セットアップ時に adb で付与済み。Restorer.hasPermission で確認する）。
 * 権限が無いときは何も変えない（手動でオンにした人の状態を壊さない。案内は PC 側・画面側に任せる）。
 */
final class A11yToggle {
    private A11yToggle() {}

    private static ComponentName component(Context c) {
        return new ComponentName(c, InputService.class);
    }

    /** 自分のユーザー補助が有効リストに入っているか（bind 済みかどうかとは別） */
    static boolean isEnabled(Context c) {
        String s = Settings.Secure.getString(c.getContentResolver(), Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES);
        if (TextUtils.isEmpty(s)) return false;
        ComponentName me = component(c);
        TextUtils.SimpleStringSplitter splitter = new TextUtils.SimpleStringSplitter(':');
        splitter.setString(s);
        for (String token : splitter) {
            ComponentName cn = ComponentName.unflattenFromString(token);
            if (cn != null && cn.equals(me)) return true;
        }
        return false;
    }

    /**
     * 自分のユーザー補助をオン／オフにする。他のアプリの項目はそのまま残す。
     * 権限が無い・書き込みに失敗したときは false を返し、成功したときだけ true を返す。
     * リストは 1 回だけ読んで判定と書き換えの両方に使う（読む→書くの間に他者が変える余地を減らす）。
     * 空・壊れた項目（unflatten できないもの）は保持せず落とす（残すと有効なサービスとして数えられてしまう）。
     */
    static boolean setEnabled(Context c, boolean on) {
        if (!Restorer.hasPermission(c)) {
            Log.w(Restorer.TAG, "a11y auto-toggle: no WRITE_SECURE_SETTINGS, leaving as-is");
            return false;
        }
        ContentResolver cr = c.getContentResolver();
        ComponentName me = component(c);
        String cur = Settings.Secure.getString(cr, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES);
        int a11yEnabled = Settings.Secure.getInt(cr, Settings.Secure.ACCESSIBILITY_ENABLED, 0);
        List<String> kept = new ArrayList<>();
        boolean present = false;
        if (!TextUtils.isEmpty(cur)) {
            TextUtils.SimpleStringSplitter splitter = new TextUtils.SimpleStringSplitter(':');
            splitter.setString(cur);
            for (String token : splitter) {
                ComponentName cn = ComponentName.unflattenFromString(token);
                if (cn == null) continue;
                if (cn.equals(me)) { present = true; continue; }
                kept.add(token);
            }
        }
        if (on) {
            // リストに入っていても ACCESSIBILITY_ENABLED が立っていなければ有効ではないので書き直す
            if (present && a11yEnabled == 1) return true;
            // PC 側 Helper.cs の所属判定が短縮形（pkg/.Class）を見るので、書くときも短縮形にそろえる
            kept.add(me.flattenToShortString());
        } else {
            if (!present) return true;
        }
        try {
            if (!Settings.Secure.putString(cr, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES, TextUtils.join(":", kept))) {
                Log.w(Restorer.TAG, "a11y auto-toggle: putString(ENABLED_ACCESSIBILITY_SERVICES) failed");
                return false;
            }
            // 実サービスが 1 つも残らなければ全体の有効フラグも落とす。
            // オフ操作では、元々 0 だったフラグを 1 に反転させない（読んだ値をそのまま返す）
            if (!Settings.Secure.putInt(cr, Settings.Secure.ACCESSIBILITY_ENABLED,
                    kept.isEmpty() ? 0 : (on ? 1 : a11yEnabled))) {
                Log.w(Restorer.TAG, "a11y auto-toggle: putInt(ACCESSIBILITY_ENABLED) failed");
                return false;
            }
        } catch (SecurityException e) {
            Log.w(Restorer.TAG, "a11y auto-toggle failed", e);
            return false;
        }
        Log.i(Restorer.TAG, "a11y auto-toggle: " + (on ? "on" : "off"));
        return true;
    }
}
