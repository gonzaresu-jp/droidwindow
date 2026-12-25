package jp.yuzuki17.droidwindow;

import android.app.ActivityOptions;
import android.app.Notification;
import android.app.PendingIntent;
import android.content.Context;
import android.hardware.display.DisplayManager;
import android.os.Bundle;
import android.view.Display;
import android.content.pm.PackageManager;
import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;
import android.util.Log;

import java.util.LinkedHashMap;
import java.util.Map;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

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
 *  - 電話の着信（0.9.20 以降）: 鳴っている間の着信の通知は「続いている通知」なので、上の決まりでは送られず、
 *    通話が終わってから「不在着信」の通知で初めて PC に出ていた。着信の通知（isIncomingCall）だけは続いている通知でも拾い、
 *    鳴り始めたら CALL RING、通知が消えた・通話中の通知に変わったら CALL END を送る（PC は鳴っている間だけ知らせる）。
 *    0.9.19 までの PC には、ふつうの通知として 1 回だけ送る。新しい権限は使わない（通知へのアクセスの範囲だけ）。
 *    内容の扱い（ロック画面で隠す通知はアプリ名だけ）はふつうの通知と同じ。ログには内容も番号も出さない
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
    private static volatile NotifyService current;
    /** 鳴っている着信の通知（通知のキー → 着信の番号）。PC へ「終わった」を送るため。通知のコールバック（メインスレッド）だけが触る */
    private final Map<String, Integer> ringing = new java.util.HashMap<>();
    private static int nextRing = (int) ((System.currentTimeMillis() / 1000) & 0x3FFFFFFF) + 1;

    @Override public void onListenerConnected() { current = this; }
    @Override public void onListenerDisconnected() { if (current == this) current = null; }

    /**
     * 送るのは 1 件ずつ。応答しない PC があると 1 件ごとに待たされるので、待っている通知は最近の 20 件までにし、
     * あふれたら古いものから捨てる（ためておいて後で送ることはしない、と同じ考え）
     */
    private final ThreadPoolExecutor pool = new ThreadPoolExecutor(1, 1, 0, TimeUnit.MILLISECONDS,
            new ArrayBlockingQueue<>(20), new ThreadPoolExecutor.DiscardOldestPolicy());
    /** 最後に送った内容（通知のキー → 題名と本文のハッシュ）。古いものから捨てる */
    private final Map<String, Integer> sent = new LinkedHashMap<String, Integer>(64, 0.75f, true) {
        @Override protected boolean removeEldestEntry(Map.Entry<String, Integer> e) { return size() > 200; }
    };

    @Override
    public void onNotificationPosted(StatusBarNotification sbn) {
        Notification n = sbn.getNotification();
        String pkg = sbn.getPackageName();
        boolean call = !pkg.equals(getPackageName()) && isIncomingCall(n);
        // 着信の通知が通話中の通知に変わった（出た）ら、鳴り終わり（同じキーのまま出し直される）
        if (!call) endCall(sbn.getKey());
        if (!Channel.anyNotify(this)) return;
        if (call) { ringCall(sbn, n, pkg); return; }
        if (pkg.equals(getPackageName()) || sbn.isOngoing() || (n.flags & Notification.FLAG_GROUP_SUMMARY) != 0) return;
        CharSequence t = n.extras.getCharSequence(Notification.EXTRA_TITLE);
        CharSequence x = n.extras.getCharSequence(Notification.EXTRA_TEXT);
        if (t == null && x == null) return;
        boolean hidden = hidden(sbn);
        // 同じ内容かどうかは、隠す前の内容で見る（隠したあとの文は毎回同じなので、同じ通知の 2 通目以降が送られなくなる）。
        // ハッシュはこのプロセスの中だけに持ち、PC へは送らない
        Integer h = (hidden + "\n" + limit(t, 100) + "\n" + limit(x, 300)).hashCode();
        if (h.equals(sent.put(sbn.getKey(), h))) return;
        String title = hidden ? "" : limit(t, 100);
        String text = hidden ? getString(R.string.notify_hidden) : limit(x, 300);
        String line = "NTF " + Channel.b64(pkg) + " " + Channel.b64(label(pkg)) + " " + Channel.b64(title) + " " + Channel.b64(text);
        final String head = line;
        final Integer fid = noticeId(sbn, n);
        // 内容はログに出さない
        pool.execute(() -> Log.i(Restorer.TAG, "notify: forwarded=" + Channel.sendNotice(getApplicationContext(), head, fid)));
    }

    /**
     * 通知の番号（PC で押したときに開く画面）。番号を受け取れる PC があるときだけ作る（受け取れない PC には付けない: Channel.sendNotice）。
     * 0 = 開く画面が無い（PC はアプリだけ開く）
     */
    private Integer noticeId(StatusBarNotification sbn, Notification n) {
        if (!Channel.anyNoticeId(this)) return null;
        if (n.contentIntent == null) return 0;
        synchronized (intents) {
            int id = nextId++;
            if (nextId <= 0) nextId = 1;
            intents.put(id, new Object[]{sbn.getKey(), n.contentIntent, (n.flags & Notification.FLAG_AUTO_CANCEL) != 0});
            return id;
        }
    }

    /** 鳴っている電話の着信の通知か（見分け方は CallGate）。機種ごとの電話アプリの作りは実機で確かめる */
    static boolean isIncomingCall(Notification n) {
        boolean typed = android.os.Build.VERSION.SDK_INT >= 31 && n.extras.containsKey(CallGate.EXTRA_CALL_TYPE);
        return CallGate.isIncoming(n.category, typed, typed ? n.extras.getInt(CallGate.EXTRA_CALL_TYPE) : 0, n.fullScreenIntent != null);
    }

    /** 着信が鳴り始めた: PC へ CALL RING を送る。同じ着信の通知が出し直されたとき（連絡先の名前が読めたなど）は送り直さない */
    private void ringCall(StatusBarNotification sbn, Notification n, String pkg) {
        String key = sbn.getKey();
        if (ringing.containsKey(key)) return;
        int ring = nextRing++;
        if (nextRing <= 0) nextRing = 1;
        ringing.put(key, ring);
        CharSequence t = n.extras.getCharSequence(Notification.EXTRA_TITLE);
        CharSequence x = n.extras.getCharSequence(Notification.EXTRA_TEXT);
        // ロック画面で内容を隠す通知は、ふつうの通知と同じくアプリ名だけ（かけてきた人の名前・番号を出さない）
        boolean hidden = hidden(sbn);
        String title = hidden ? "" : limit(t, 100);
        String text = hidden ? getString(R.string.notify_hidden) : limit(x, 300);
        String label = label(pkg);
        Integer id = noticeId(sbn, n);
        // CALL RING <着信の番号> <パッケージ> <アプリ名> <題名> <本文> <通知の番号>（番号の他は UTF-8 の base64）
        final String callLine = "CALL RING " + ring + " " + Channel.b64(pkg) + " " + Channel.b64(label) + " " + Channel.b64(title) + " " + Channel.b64(text) + " " + (id == null ? 0 : id);
        final String ntfLine = "NTF " + Channel.b64(pkg) + " " + Channel.b64(label) + " " + Channel.b64(title) + " " + Channel.b64(text);
        // 内容はログに出さない。同じ 1 本の送り出しに並べるので、鳴り始めと終わりの順は入れ替わらない
        pool.execute(() -> Log.i(Restorer.TAG, "notify: call ring forwarded=" + Channel.sendCall(getApplicationContext(), callLine, ntfLine, id)));
    }

    /** 鳴っていた着信が終わった（出た・切れた・拒否した）: PC へ CALL END を送る。鳴っていなければ何もしない */
    private void endCall(String key) {
        Integer ring = ringing.remove(key);
        if (ring == null) return;
        final String line = "CALL END " + ring;
        pool.execute(() -> Log.i(Restorer.TAG, "notify: call end forwarded=" + Channel.sendCallEnd(getApplicationContext(), line)));
    }

    @Override
    public void onNotificationRemoved(StatusBarNotification sbn) {
        sent.remove(sbn.getKey());
        endCall(sbn.getKey());
        synchronized (intents) { intents.values().removeIf(e -> e[0].equals(sbn.getKey())); }
    }

    /**
     * ShellTool（com.android.shell）が PendingIntent を送信するために、通知の PendingIntent と対象ディスプレイを返す。
     * 0.9.21 以降はヘルパーがユーザー補助を持たないため、START_ACTIVITIES_FROM_BACKGROUND を持つ shell 側から送信する。
     */
    static Bundle takeForShell(Context c, int id, int display) {
        Bundle out = new Bundle();
        Object[] e;
        synchronized (intents) { e = intents.get(id); }
        if (e == null) { out.putString("status", "error=gone"); return out; }
        Display target = findScrcpyDisplay(c, display);
        if (target == null) { out.putString("status", "error=nodisplay"); return out; }
        out.putString("status", "ok");
        out.putParcelable("pi", (PendingIntent) e[1]);
        out.putInt("display", target.getDisplayId());
        out.putBoolean("autoCancel", (Boolean) e[2]);
        out.putString("key", (String) e[0]);
        return out;
    }

    /** autoCancel な通知をスマホ側からも消す（ShellTool が送信に成功したあとに呼ぶ） */
    static void cancelByKey(String key) {
        NotifyService s = current;
        if (key != null && s != null) {
            try { s.cancelNotification(key); } catch (RuntimeException ignored) { }
        }
    }

    private static Display findScrcpyDisplay(Context c, int display) {
        Display target = null;
        for (Display d : c.getSystemService(DisplayManager.class).getDisplays()) {
            if (!"scrcpy".equals(d.getName())) continue;
            if (display > 0) {
                if (d.getDisplayId() == display) return d;
                continue;
            }
            if (target == null || d.getDisplayId() > target.getDisplayId()) target = d;
        }
        return target;
    }

    /**
     * 通知の番号 id の contentIntent を、scrcpy の仮想ディスプレイで開く（古い PC 向けフォールバック）。
     * 0.9.21 以降の PC は ShellTool.open-notice を使う。
     */
    static String open(Context c, int id, int display) {
        Object[] e;
        synchronized (intents) { e = intents.get(id); }
        if (e == null) return "error=gone";
        Display target = findScrcpyDisplay(c, display);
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
        if ((Boolean) e[2]) cancelByKey((String) e[0]);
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
        if (current == this) current = null;
        pool.shutdownNow();
        super.onDestroy();
    }
}
