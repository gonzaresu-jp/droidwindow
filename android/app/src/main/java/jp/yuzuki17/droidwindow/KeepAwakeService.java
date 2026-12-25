package jp.yuzuki17.droidwindow;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.ServiceInfo;
import android.hardware.display.DisplayManager;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.util.Log;
import android.view.Display;

/**
 * PC で scrcpy の仮想ディスプレイを使っている間、スマホを本当にはスリープさせない。
 * スリープすると仮想ディスプレイの描画も止まる（電源グループが 1 つしかない。Xperia / Android 17 で実測）。
 *  - 使っている間は WakeLock（SCREEN_DIM）でスリープを防ぐ。本体の画面は PC の scrcpy の --turn-screen-off が消す
 *    （パネルだけを消し、仮想ディスプレイの描画は続く。タイムアウトを過ぎても消えたまま。Xperia / Android 17 で実測）
 *  - 電源ボタンなどで画面が消えたら、すぐ起こし直す（PC 側を止めないため）。起こすと本体の画面は点く。
 *    「スマホを手に取った」とみなし、使い終わっても画面を消さない
 *  - 以前は画面全体を黒い覆い（ユーザー補助の重ね表示）で隠していたが、Google Play プロテクトに
 *    「ほかのアプリの上にコンテンツを表示している」と疑われたのでやめた（0.9.18）
 * scrcpy の仮想ディスプレイが無くなったら止まる（ポーリングせず DisplayListener で待つ）。
 * PC 側ランチャーが adb shell am start-foreground-service で起動する。
 */
public final class KeepAwakeService extends Service implements DisplayManager.DisplayListener {
    /** Android 12 まで: 選んだ表示言語にする（Lang） */
    @Override protected void attachBaseContext(android.content.Context base) { super.attachBaseContext(Lang.wrap(base)); }

    private static final String CHANNEL = "session";
    private static volatile KeepAwakeService instance;
    /**
     * onDisplayRemoved で KeepAwakeService が先に止まった直後に PC から SESSION_END が届いても、
     * 画面を消すべきだったことを拾えるように覚えておく期限（elapsedRealtime、15 秒以内）。
     * 新しいセッションが始まったら 0 に戻す
     */
    private static long pendingSleepUntil;
    private PowerManager.WakeLock lock;
    private DisplayManager dm;
    private int lastStartId;
    /** 使っている間に、電源ボタンなどで画面が消えて起こし直したか（＝スマホを手に取った）。そうなら使い終わっても画面を消さない */
    private boolean userWoke;
    /** 画面が消えていたスマホを PC で使い始めたセッションがあったか。最後の仮想ディスプレイが消えたら、画面を消して元に戻す
     * （PC の scrcpy の --power-off-on-close の代わり。あれは 1 台の PC が閉じただけで、ほかの PC が使っている最中でも画面を消す） */
    private boolean sleepOnEnd;
    /** 始めてからこの時刻までは、仮想ディスプレイが無くても止めない（作られるのを待つ） */
    private long graceUntil;
    private final Handler handler = new Handler(Looper.getMainLooper());

    static KeepAwakeService get() { return instance; }

    private final Runnable stopCheck = this::stopIfUnused;

    /** WakeLock の期限（万一の取りこぼしでも、この時間で解放される） */
    private static final long LOCK_MS = 6 * 60 * 60 * 1000L;
    /**
     * 期限が来る前に掴み直す間隔。仮想ディスプレイがある間は掴み直し続ける。
     * 期限で切れると、本体の画面が消えるたびに rewake で点け直す点滅が続き、「手に取った」と誤って覚えてしまう。
     * Handler の時計はスリープ中は止まるが、WakeLock を掴んでいる間はスリープしないので、期限より前に届く
     */
    private static final long RENEW_MS = 5 * 60 * 60 * 1000L;
    private final Runnable renew = this::renewLock;

    private final BroadcastReceiver screenOff = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            rewake(); // 普通は onDisplayChanged で先に起こし直し済み（その場合は何もしない）
        }
    };

    private void rewake() {
        PowerManager pm = getSystemService(PowerManager.class);
        if (pm.isInteractive() || !scrcpyDisplayExists()) return;
        //noinspection deprecation 画面を点けるにはこれしかない
        PowerManager.WakeLock w = pm.newWakeLock(PowerManager.SCREEN_BRIGHT_WAKE_LOCK
                | PowerManager.ACQUIRE_CAUSES_WAKEUP, "scrcpyhelper:rewake");
        w.acquire(1000);
        // 使っている間の WakeLock が何かの理由で切れていたら掴み直す（切れたままだと、消えては点ける点滅が続く）
        if (lock == null || !lock.isHeld()) grabLock();
        userWoke = true;
        Log.i(Restorer.TAG, "keep awake: rewake");
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        lastStartId = startId;
        instance = this;
        pendingSleepUntil = 0;
        // 種類 SPECIAL_USE は Android 14 から。13 以前で渡すと IllegalArgumentException で落ちるので、種類なしで始める
        if (android.os.Build.VERSION.SDK_INT >= 34)
            startForeground(1, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        else
            startForeground(1, notification());
        // extra blank（黒い覆い）は 0.9.17 以前のヘルパーのためのもの。もう覆わないので読まない
        if (intent != null && intent.getBooleanExtra("sleepOnEnd", false)) sleepOnEnd = true;
        graceUntil = android.os.SystemClock.uptimeMillis() + 15000;
        if (dm == null) {
            dm = getSystemService(DisplayManager.class);
            dm.registerDisplayListener(this, handler);
            registerReceiver(screenOff, new IntentFilter(Intent.ACTION_SCREEN_OFF));
        }
        // 既に掴んでいても必ず掴み直す（期限と更新タイマーを、この開始時刻から数え直すため）
        grabLock();
        Log.i(Restorer.TAG, "keep awake: start");
        // 仮想ディスプレイがまだ作られていない場合に備え、少し待ってから確認する（再起動では張り直す）
        handler.removeCallbacks(stopCheck);
        handler.postDelayed(stopCheck, 15000);
        return START_NOT_STICKY;
    }

    /**
     * 使っている間スリープさせない（本体パネルは scrcpy の --turn-screen-off が消す）。
     * 保持中でも必ず新しい WakeLock を掴み直し（新しいものを掴んでから古いものを放すので、途切れない）、
     * 期限の更新タイマーも張り直す。こうしないと、保持中の再呼出しで WakeLock の期限は古いままなのに
     * 更新タイマーだけ先送りされ、6 時間で失効する。
     */
    private void grabLock() {
        PowerManager.WakeLock old = lock;
        PowerManager pm = getSystemService(PowerManager.class);
        //noinspection deprecation
        lock = pm.newWakeLock(PowerManager.SCREEN_DIM_WAKE_LOCK, "scrcpyhelper:session");
        lock.acquire(LOCK_MS); // 万一の取りこぼしでも 6 時間で解放
        if (old != null && old.isHeld()) old.release();
        handler.removeCallbacks(renew);
        handler.postDelayed(renew, RENEW_MS);
    }

    /** 期限が来る前に掴み直す。仮想ディスプレイが無ければ止まる */
    private void renewLock() {
        if (!scrcpyDisplayExists()) { stopIfUnused(); return; }
        grabLock();
        Log.i(Restorer.TAG, "keep awake: renewed wake lock");
    }

    private void releaseLock() {
        if (lock == null) return;
        if (lock.isHeld()) lock.release();
        lock = null;
    }

    private static boolean scrcpyDisplayExists(DisplayManager d) {
        if (d == null) return false;
        for (Display disp : d.getDisplays()) {
            if ("scrcpy".equals(disp.getName())) return true;
        }
        return false;
    }

    private boolean scrcpyDisplayExists() {
        return scrcpyDisplayExists(dm);
    }

    /** SESSION_END の判定（単体テスト用に純粋関数として切り出し） */
    static String decideSessionEnd(boolean displayExists, boolean serviceRunning, boolean inGrace,
                                   boolean sleepOnEnd, boolean userWoke, boolean deferredSleep) {
        if (displayExists) return "busy";
        if (serviceRunning) {
            // onDisplayRemoved と同じ開始直後の猶予（graceUntil）: 別の PC が仮想ディスプレイを作っている途中の可能性があるため止めない。
            // "busy" と区別して "wait" を返し、PC が猶予後にもう一度だけ問い合わせ直せるようにする
            if (inGrace) return "wait";
            return (sleepOnEnd && !userWoke) ? "sleep" : "keep";
        }
        return deferredSleep ? "sleep" : "keep";
    }

    /**
     * PC のウィンドウが閉じたときに InfoReceiver（SESSION_END）から呼ばれる。
     * ほかの仮想ディスプレイがまだ動いていれば "busy"、サービス開始直後の猶予（graceUntil）内なら "wait:<残りms>" を返す
     * （PC は猶予後にもう一度だけ問い合わせ直す）。
     * どれも残っていなければサービスを止め、「画面が消えていたスマホを使い始め、誰も本体を起こさなかった」なら "sleep" を返す
     * （PC が adb shell input keyevent KEYCODE_SLEEP で画面を消す）。そうでなければ "keep"
     */
    static String checkEnd(Context c) {
        boolean displayExists = scrcpyDisplayExists(c.getSystemService(DisplayManager.class));
        KeepAwakeService k = instance;
        long now = android.os.SystemClock.uptimeMillis();
        boolean inGrace = k != null && now < k.graceUntil;
        boolean deferredSleep = pendingSleepUntil > android.os.SystemClock.elapsedRealtime();
        String decision = decideSessionEnd(displayExists, k != null, inGrace,
                k != null && k.sleepOnEnd, k != null && k.userWoke, deferredSleep);
        if ("busy".equals(decision)) {
            pendingSleepUntil = 0;
            return "busy";
        }
        if ("wait".equals(decision)) {
            pendingSleepUntil = 0;
            long rem = k != null ? Math.max(0L, k.graceUntil - now) : 0L;
            Log.i(Restorer.TAG, "keep awake: session end deferred during grace period (" + rem + "ms left)");
            return "wait:" + rem;
        }
        if (k != null) {
            boolean sleep = "sleep".equals(decision);
            k.sleepOnEnd = false;
            pendingSleepUntil = 0;
            k.stopSelf(k.lastStartId);
            Log.i(Restorer.TAG, "keep awake: session end, sleep=" + sleep);
            return decision;
        }
        if ("sleep".equals(decision)) {
            pendingSleepUntil = 0;
            Log.i(Restorer.TAG, "keep awake: session end (deferred), sleep=true");
            return "sleep";
        }
        return "keep";
    }

    private void stopIfUnused() {
        // 最後の startId で止める（繰り返し起動された場合、古い確認で新しいセッションを止めない）
        if (!scrcpyDisplayExists()) stopSelf(lastStartId);
    }

    // 始めた直後（ほかの PC がちょうど仮想ディスプレイを作っている途中かもしれない）は、15 秒後の確認に任せる
    @Override public void onDisplayRemoved(int displayId) { if (android.os.SystemClock.uptimeMillis() >= graceUntil) stopIfUnused(); }
    @Override public void onDisplayAdded(int displayId) {}
    /**
     * 本体ディスプレイの状態が変わった。SCREEN_OFF のブロードキャストより早く届くので、すぐ起こし直す。
     * 電源ボタンから画面が点くまで約 0.6 秒（SCREEN_OFF＋待ちでは約 1.2 秒。実測）。
     * 残りは Android の消灯処理の時間で、ロック画面の出現（ウィンドウ変化）を拾っても早くならなかった（実測）
     */
    @Override public void onDisplayChanged(int displayId) {
        if (displayId == Display.DEFAULT_DISPLAY) {
            rewake();
        }
    }

    @Override
    public void onDestroy() {
        handler.removeCallbacksAndMessages(null);
        boolean shouldSleep = sleepOnEnd && !userWoke && !scrcpyDisplayExists();
        sleepOnEnd = false;
        if (shouldSleep) {
            // 0.9.21 からはユーザー補助を持たないため、画面を消すのは PC 側（SESSION_END → KEYCODE_SLEEP）が行う。
            // onDisplayRemoved が SESSION_END より先に届いてここで止まっても拾えるよう、15 秒だけ覚えておく
            pendingSleepUntil = android.os.SystemClock.elapsedRealtime() + 15000;
        }
        if (instance == this) instance = null;
        if (dm != null) {
            dm.unregisterDisplayListener(this);
            unregisterReceiver(screenOff);
        }
        releaseLock();
        Log.i(Restorer.TAG, "keep awake: stop");
        super.onDestroy();
    }
    private Notification notification() {
        NotificationManager nm = getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CHANNEL, getString(R.string.keep_awake_title), NotificationManager.IMPORTANCE_MIN));
        return new Notification.Builder(this, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_droidwindow)
                .setContentTitle(getString(R.string.keep_awake_title))
                .setContentText(getString(R.string.keep_awake_text))
                .build();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
