package jp.yuzuki17.droidwindow;

import android.app.ActivityOptions;
import android.app.Notification;
import android.app.PendingIntent;
import android.content.Context;
import android.hardware.display.DisplayManager;
import android.view.Display;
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
 *  - PC が対応していると伝えてきたとき（CHANNEL の ntfid）だけ、6 つ目に通知の番号を付ける（古い PC は 5 つでないと捨てるため）。
 *    PC で通知を押すと、PC はアプリを scrcpy の仮想ディスプレイで開いてから InfoReceiver の OPEN_NOTICE でこの番号を送る。
 *    ヘルパーは覚えておいた通知の contentIntent（スマホで通知を押したときに開く画面）をその仮想ディスプレイで開く（open）
 */
public final class NotifyService extends NotificationListenerService {
    /** Android 12 まで: 選んだ表示言語にする（Lang） */
    @Override protected void attachBaseContext(android.content.Context base) { super.attachBaseContext(Lang.wrap(base)); }

    /** 押したときに開く画面（通知の番号 → 通知のキーと contentIntent）。最近の 50 件だけ。スマホで消された通知は外す */
    private static final Map<Integer, Object[]> intents = new LinkedHashMap<Integer, Object[]>(64, 0.75f, false) {
        @Override protected boolean removeEldestEntry(Map.Entry<Integer, Object[]> e) { return size() > 50; }
    };
    // プロセスが作り直されても前の番号と重ならないよう、起動時刻から始める（PC に残った古い通知を押して、別の通知を開かないように）
    private static int nextId = (int) ((System.currentTimeMillis() / 1000) & 0x3FFFFFFF) + 1;
    private static NotifyService current;

    @Override public void onListenerConnected() { current = this; }
    @Override public void onListenerDisconnected() { if (current == this) current = null; }

    private final ExecutorService pool = Executors.newSingleThreadExecutor();
    /** 最後に送った内容（通知のキー → 題名と本文のハッシュ）。古いものから捨てる */
    private final Map<String, Integer> sent = new LinkedHashMap<String, Integer>(64, 0.75f, true) {
        @Override protected boolean removeEldestEntry(Map.Entry<String, Integer> e) { return size() > 200; }
    };

    @Override
    public void onNotificationPosted(StatusBarNotification sbn) {
        if (!Channel.anyNotify(this)) return;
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
        String line = "NTF " + Channel.b64(pkg) + " " + Channel.b64(label(pkg)) + " " + Channel.b64(title) + " " + Channel.b64(text);
        Integer id = null; // 番号を受け取れる PC があるときだけ作る（受け取れない PC には付けない: Channel.sendNotice）
        if (Channel.anyNoticeId(this)) {
            id = 0; // 0 = 開く画面が無い（PC はアプリだけ開く）
            if (n.contentIntent != null) {
                synchronized (intents) {
                    id = nextId++;
                    if (nextId <= 0) nextId = 1;
                    intents.put(id, new Object[]{sbn.getKey(), n.contentIntent, (n.flags & Notification.FLAG_AUTO_CANCEL) != 0});
                }
            }
        }
        final String head = line;
        final Integer fid = id;
        // 内容はログに出さない
        pool.execute(() -> Log.i(Restorer.TAG, "notify: forwarded=" + Channel.sendNotice(getApplicationContext(), head, fid)));
    }

    @Override
    public void onNotificationRemoved(StatusBarNotification sbn) {
        sent.remove(sbn.getKey());
        synchronized (intents) { intents.values().removeIf(e -> e[0].equals(sbn.getKey())); }
    }

    /**
     * 通知の番号 id の contentIntent を、scrcpy の仮想ディスプレイ（display。無ければいちばん新しいもの）で開く。結果は "ok" か "error=..."。
     * 開くのはヘルパー（裏で動いている）なので、Android 14 以降は送る側として裏からの起動を許すと明示する。
     * それでも Android が許すのは、ヘルパーに裏から開く権利があるとき（PC でアプリを使っている間はユーザー補助がオンで、その権利がある）
     */
    static String open(Context c, int id, int display) {
        Object[] e;
        synchronized (intents) { e = intents.get(id); }
        if (e == null) return "error=gone";
        Display target = null;
        for (Display d : c.getSystemService(DisplayManager.class).getDisplays()) {
            if (!"scrcpy".equals(d.getName())) continue;
            // PC が開いた仮想ディスプレイを指定してきたら、それに開く（ほかの PC・ほかのウィンドウに割り込まないように）
            if (d.getDisplayId() == display) { target = d; break; }
            if (target == null || d.getDisplayId() > target.getDisplayId()) target = d;
        }
        if (target == null) return "error=nodisplay";
        ActivityOptions o = ActivityOptions.makeBasic().setLaunchDisplayId(target.getDisplayId());
        if (android.os.Build.VERSION.SDK_INT >= 34) {
            o.setPendingIntentBackgroundActivityStartMode(ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED);
        }
        try {
            ((PendingIntent) e[1]).send(c, 0, null, null, null, null, o.toBundle());
        } catch (PendingIntent.CanceledException x) {
            return "error=canceled";
        }
        // スマホで押したときと同じく、押したら消える通知は消す
        NotifyService s = current;
        if ((Boolean) e[2] && s != null) {
            try { s.cancelNotification((String) e[0]); } catch (RuntimeException ignored) { }
        }
        return "ok";
    }

    /** ロック画面で内容を隠す通知か */
    private boolean hidden(StatusBarNotification sbn) {
        if (sbn.getNotification().visibility == Notification.VISIBILITY_SECRET) return true;
        if (android.os.Build.VERSION.SDK_INT < 31) return false; // 利用者の設定を読む API は Android 12 から
        Ranking r = new Ranking();
        RankingMap map = getCurrentRanking(); // サービスがまだつながっていないときは null
        if (map == null || !map.getRanking(sbn.getKey(), r)) return false;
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
