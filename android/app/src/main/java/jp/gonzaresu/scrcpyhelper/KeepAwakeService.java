package jp.gonzaresu.scrcpyhelper;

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
    private static final String CHANNEL = "session";
    private PowerManager.WakeLock lock;
    private DisplayManager dm;
    private final Handler handler = new Handler(Looper.getMainLooper());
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
        startForeground(1, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        if (dm == null) {
            dm = getSystemService(DisplayManager.class);
            dm.registerDisplayListener(this, handler);
            registerReceiver(screenOff, new IntentFilter(Intent.ACTION_SCREEN_OFF));
            InputService a11y = InputService.get();
            if (a11y != null) {
                if (intent != null && intent.getBooleanExtra("blank", false)) a11y.setBlank(true);
            } else {
                // 覆えないときは従来どおり起こしておく（本体パネルは scrcpy の --turn-screen-off が消す）
                PowerManager pm = getSystemService(PowerManager.class);
                //noinspection deprecation
                lock = pm.newWakeLock(PowerManager.SCREEN_DIM_WAKE_LOCK, "scrcpyhelper:session");
                lock.acquire(6 * 60 * 60 * 1000L); // 万一の取りこぼしでも 6 時間で解放
            }
            Log.i(Restorer.TAG, "keep awake: start, a11y=" + (a11y != null));
        }
        // 仮想ディスプレイがまだ作られていない場合に備え、少し待ってから確認する
        handler.postDelayed(this::stopIfUnused, 15000);
        return START_NOT_STICKY;
    }

    private boolean scrcpyDisplayExists() {
        for (Display d : dm.getDisplays()) {
            if ("scrcpy".equals(d.getName())) return true;
        }
        return false;
    }

    private void stopIfUnused() {
        if (!scrcpyDisplayExists()) stopSelf();
    }

    @Override public void onDisplayRemoved(int displayId) { stopIfUnused(); }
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
        if (dm != null) {
            dm.unregisterDisplayListener(this);
            unregisterReceiver(screenOff);
        }
        InputService a11y = InputService.get();
        if (a11y != null) a11y.setBlank(false);
        if (lock != null && lock.isHeld()) lock.release();
        Log.i(Restorer.TAG, "keep awake: stop");
        super.onDestroy();
    }
    private Notification notification() {
        NotificationManager nm = getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CHANNEL, getString(R.string.keep_awake_title), NotificationManager.IMPORTANCE_MIN));
        return new Notification.Builder(this, CHANNEL)
                .setSmallIcon(android.R.drawable.ic_menu_share)
                .setContentTitle(getString(R.string.keep_awake_title))
                .setContentText(getString(R.string.keep_awake_text))
                .build();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
