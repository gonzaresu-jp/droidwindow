package jp.gonzaresu.scrcpyhelper;

import android.app.Notification;
import android.content.pm.PackageManager;
import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;
import android.util.Log;

import java.util.LinkedHashMap;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * スマホの通知を PC の通知にも出す（Channel の NTF）。PC の設定で「スマホの通知を PC にも出す」をオンにしたときだけ。
 *  - 通知へのアクセスの許可は、PC が adb の cmd notification allow_listener / disallow_listener で合わせる
 *  - PC につながっていなければ送れずに捨てる（ためておいて後で送ることはしない）
 *  - 続いている通知（再生中・ダウンロード中など）と、まとめ用の通知は送らない
 *  - 同じ通知が同じ内容のまま出し直されたときは、もう一度は送らない
 *  - ロック画面で内容を隠す通知（アプリが VISIBILITY_SECRET を指定したもの、
 *    利用者がアプリやチャネルごとにロック画面の表示を「内容を隠す」「表示しない」にしたもの）は、アプリ名だけ送る。
 *    （利用者の設定は Android 12 以降だけ）。端末全体の「機密性の高い内容を隠す」は、アプリからは読めないので反映できない
 */
public final class NotifyService extends NotificationListenerService {
    private final ExecutorService pool = Executors.newSingleThreadExecutor();
    /** 最後に送った内容（通知のキー → 題名と本文のハッシュ）。古いものから捨てる */
    private final Map<String, Integer> sent = new LinkedHashMap<String, Integer>(64, 0.75f, true) {
        @Override protected boolean removeEldestEntry(Map.Entry<String, Integer> e) { return size() > 200; }
    };

    @Override
    public void onNotificationPosted(StatusBarNotification sbn) {
        if (!Restorer.prefs(this).getBoolean("notify", false)) return;
        Notification n = sbn.getNotification();
        String pkg = sbn.getPackageName();
        if (pkg.equals(getPackageName()) || sbn.isOngoing() || (n.flags & Notification.FLAG_GROUP_SUMMARY) != 0) return;
        CharSequence t = n.extras.getCharSequence(Notification.EXTRA_TITLE);
        CharSequence x = n.extras.getCharSequence(Notification.EXTRA_TEXT);
        if (t == null && x == null) return;
        boolean hidden = hidden(sbn);
        String title = hidden ? "" : limit(t, 100);
        String text = hidden ? getString(R.string.notify_hidden) : limit(x, 300);
        Integer h = (title + "\n" + text).hashCode();
        if (h.equals(sent.put(sbn.getKey(), h))) return;
        String head = "NTF " + Channel.b64(pkg) + " " + Channel.b64(label(pkg)) + " " + Channel.b64(title) + " " + Channel.b64(text);
        // 内容はログに出さない
        pool.execute(() -> Log.i(Restorer.TAG, "notify: forwarded=" + Channel.send(getApplicationContext(), head, null)));
    }

    @Override
    public void onNotificationRemoved(StatusBarNotification sbn) {
        sent.remove(sbn.getKey());
    }

    /** ロック画面で内容を隠す通知か */
    private boolean hidden(StatusBarNotification sbn) {
        if (sbn.getNotification().visibility == Notification.VISIBILITY_SECRET) return true;
        if (android.os.Build.VERSION.SDK_INT < 31) return false; // 利用者の設定を読む API は Android 12 から
        Ranking r = new Ranking();
        if (!getCurrentRanking().getRanking(sbn.getKey(), r)) return false;
        int o = r.getLockscreenVisibilityOverride();
        return o == Notification.VISIBILITY_PRIVATE || o == Notification.VISIBILITY_SECRET;
    }

    private String label(String pkg) {
        try {
            PackageManager pm = getPackageManager();
            return pm.getApplicationLabel(pm.getApplicationInfo(pkg, 0)).toString();
        } catch (PackageManager.NameNotFoundException e) {
            return pkg; // ランチャーに出ないアプリは見えないことがある（<queries>）。そのときはパッケージ名
        }
    }

    private static String limit(CharSequence s, int max) {
        if (s == null) return "";
        String v = s.toString();
        return v.length() > max ? v.substring(0, max) : v;
    }

    @Override
    public void onDestroy() {
        pool.shutdownNow();
        super.onDestroy();
    }
}
