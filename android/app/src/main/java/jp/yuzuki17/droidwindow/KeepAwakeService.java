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
 * スリープすると仮想ディスプレイの描画も止まる（電源グループが 1 つしかない。Xperia / Android 17 で実測）ため、
 * スマホの「画面オフ」は InputService の黒い覆いで見せかける。
 *  - 起動時 extra blank=true（スマホが消えていた）なら覆って始める
 *  - 画面が消えたら（電源ボタン・タイムアウト・ロック画面の約 10 秒）すぐ起こし直し、覆いを切り替える
 *    覆っていた → 外す（電源ボタン 1 回で普通に使える）／覆っていない → 覆う
 * これで PC 側は常に動き、スマホは PC に関係なく普段どおり点けたり消したりできる。
 * scrcpy の仮想ディスプレイが無くなったら覆いを外して止まる（ポーリングせず DisplayListener で待つ）。
 * ユーザー補助（InputService）が無効なら覆えないので、従来どおり画面を起こしておくだけにする。
 * PC 側ランチャーが adb shell am start-foreground-service で起動する。
 */
public final class KeepAwakeService extends Service implements DisplayManager.DisplayListener {
    /** Android 12 まで: 選んだ表示言語にする（Lang） */
    @Override protected void attachBaseContext(android.content.Context base) { super.attachBaseContext(Lang.wrap(base)); }

    private static final String CHANNEL = "session";
    private static volatile KeepAwakeService instance;
    private PowerManager.WakeLock lock;
    private DisplayManager dm;
    private int lastStartId;
    private boolean wantBlank;
    /** 画面が消えていたスマホを PC で使い始めたセッションがあったか。最後の仮想ディスプレイが消えたら、画面を消して元に戻す
     * （PC の scrcpy の --power-off-on-close の代わり。あれは 1 台の PC が閉じただけで、ほかの PC が使っている最中でも画面を消す・覆いを反転させる） */
    private boolean sleepOnEnd;
    /** 始めてからこの時刻までは、仮想ディスプレイが無くても止めない（作られるのを待つ） */
    private long graceUntil;
    private final Handler handler = new Handler(Looper.getMainLooper());

    static KeepAwakeService get() { return instance; }

    /** InputService が bind されたら呼ばれる（同一プロセス）。その時点で覆いを掛け、フォールバックを解放する */
    void onA11yBound() {
        handler.post(() -> {
            handler.removeCallbacks(bindCheck);
            InputService a11y = InputService.get();
            if (a11y == null) return;
            if (wantBlank) {
                a11y.setBlank(true);
                wantBlank = false; // 掛けたら消費する（次回セッションへ持ち越さない）
            }
            releaseFallbackLock();
        });
    }

    private final Runnable stopCheck = this::stopIfUnused;

    /** bind 待ちの保険。bind 済みなら覆いを掛け（ディスプレイの有無では落とさない）、まだならフォールバックへ */
    private final Runnable bindCheck = () -> {
        InputService s = InputService.get();
        if (s != null) {
            if (wantBlank) {
                s.setBlank(true);
                wantBlank = false; // 掛けたら消費する（次回セッションへ持ち越さない）
            }
            releaseFallbackLock();
        } else {
            acquireFallbackLock();
        }
    };
    private final BroadcastReceiver screenOff = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            rewake(); // 普通は onDisplayChanged で先に起こし直し済み（その場合は何もしない）
        }
    };

    private void rewake() {
        InputService a11y = InputService.get();
        PowerManager pm = getSystemService(PowerManager.class);
        if (a11y == null || pm.isInteractive() || !scrcpyDisplayExists()) return;
        //noinspection deprecation 画面を点けるにはこれしかない
        PowerManager.WakeLock w = pm.newWakeLock(PowerManager.SCREEN_BRIGHT_WAKE_LOCK
                | PowerManager.ACQUIRE_CAUSES_WAKEUP, "scrcpyhelper:rewake");
        w.acquire(1000);
        a11y.setBlank(!a11y.isBlank());
        Log.i(Restorer.TAG, "keep awake: rewake, blank=" + a11y.isBlank());
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        lastStartId = startId;
        instance = this;
        // 種類 SPECIAL_USE は Android 14 から。13 以前で渡すと IllegalArgumentException で落ちるので、種類なしで始める
        if (android.os.Build.VERSION.SDK_INT >= 34)
            startForeground(1, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        else
            startForeground(1, notification());
        // セッションの間だけユーザー補助をオンにする（終わったら onDestroy でオフに戻す。
        // スマホ単体ではオフでないと PayPay 等の決済アプリが利用を制限する）
        boolean a11yOn = A11yToggle.setEnabled(this, true);
        // 既存の InputService が居る場合、そのフェイルセーフの不在タイマーを数え直す
        // （セッション開始直後、仮想ディスプレイがまだ無い間に自分をオフにしてしまわないように）
        InputService.resetWatchdog();
        if (intent != null && intent.getBooleanExtra("blank", false)) wantBlank = true;
        if (intent != null && intent.getBooleanExtra("sleepOnEnd", false)) sleepOnEnd = true;
        graceUntil = android.os.SystemClock.uptimeMillis() + 15000;
        if (dm == null) {
            dm = getSystemService(DisplayManager.class);
            dm.registerDisplayListener(this, handler);
            registerReceiver(screenOff, new IntentFilter(Intent.ACTION_SCREEN_OFF));
        }
        InputService a11y = InputService.get();
        if (a11y != null) {
            // 覆うかどうかは今回の intent の blank で決める（過去のセッションの wantBlank を持ち越さない）
            wantBlank = intent != null && intent.getBooleanExtra("blank", false);
            if (wantBlank) {
                a11y.setBlank(true);
                wantBlank = false;
            }
            releaseFallbackLock();
        } else if (!a11yOn && !Restorer.hasPermission(this)) {
            // 権限が無くて有効化できなかった＝bind されることは無い。待たずに従来の wakelock に倒す
            acquireFallbackLock();
        } else {
            // 有効化しても bind されるまで少し掛かる。bind されたら onA11yBound が来るが、保険で 2 秒後にも見る
            handler.removeCallbacks(bindCheck);
            handler.postDelayed(bindCheck, 2000);
        }
        Log.i(Restorer.TAG, "keep awake: start, a11y=" + (a11y != null));
        // 仮想ディスプレイがまだ作られていない場合に備え、少し待ってから確認する（再起動では張り直す）
        handler.removeCallbacks(stopCheck);
        handler.postDelayed(stopCheck, 15000);
        return START_NOT_STICKY;
    }

    /** ユーザー補助で覆えないときは従来どおり起こしておく（本体パネルは scrcpy の --turn-screen-off が消す） */
    private void acquireFallbackLock() {
        if (lock != null) return;
        PowerManager pm = getSystemService(PowerManager.class);
        //noinspection deprecation
        lock = pm.newWakeLock(PowerManager.SCREEN_DIM_WAKE_LOCK, "scrcpyhelper:session");
        lock.acquire(6 * 60 * 60 * 1000L); // 万一の取りこぼしでも 6 時間で解放
    }

    private void releaseFallbackLock() {
        if (lock == null) return;
        if (lock.isHeld()) lock.release();
        lock = null;
    }

    private boolean scrcpyDisplayExists() {
        for (Display d : dm.getDisplays()) {
            if ("scrcpy".equals(d.getName())) return true;
        }
        return false;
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
        if (instance == this) instance = null;
        if (dm != null) {
            dm.unregisterDisplayListener(this);
            unregisterReceiver(screenOff);
        }
        InputService a11y = InputService.get();
        // 黒い覆いが掛かったまま（= 誰もスマホ本体を手に取っていない）なら、どの PC も使い終わったここで画面を消す（ロックする）。
        // 本体で使い始めていた（覆いが外れている）なら消さない
        boolean lockAtEnd = sleepOnEnd && a11y != null && a11y.isBlank();
        if (a11y != null) a11y.setBlank(false);
        if (lockAtEnd) {
            a11y.performGlobalAction(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_LOCK_SCREEN);
            Log.i(Restorer.TAG, "keep awake: lock screen at end");
        }
        // WakeLock は先に解放する（setEnabled が例外で落ちても掴んだまま残らないように）
        releaseFallbackLock();
        // セッション終了。ユーザー補助はスマホ単体ではオフに戻す（決済アプリの制限を避ける）
        A11yToggle.setEnabled(this, false);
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
