package jp.yuzuki17.droidwindow;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.os.SystemClock;
import android.util.Log;

/**
 * 起動完了・更新・Wi-Fi の見張り（Restorer の PendingIntent）・見直しの予約で起きて、ワイヤレスデバッグを合わせる。
 * Manifest で公開しない（exported=false）。起動完了と更新はシステムが送り、見張りと見直しはこのアプリが作った PendingIntent なので届く。
 * ほかのアプリからは呼べない（呼べると、手でオフにしたワイヤレスデバッグを勝手にオンにさせられる）。
 */
public final class RestoreReceiver extends BroadcastReceiver {
    /** つないだ直後で決められないとき、この受信の中で見直す間隔と時間の上限（受信は 10 秒以内に終える。受け取ってから数え、余裕を残す） */
    private static final long POLL_MS = 1000;
    private static final long POLL_BUDGET_MS = 6000;
    /** それでも決められないときは、間を空けて見直す（インターネットの確認に時間がかかる Wi-Fi もある）。回数には上限を付ける */
    private static final long RECHECK_MS = 60 * 1000;
    private static final int RECHECKS = 5;

    @Override
    public void onReceive(Context c, Intent intent) {
        long deadline = SystemClock.elapsedRealtime() + POLL_BUDGET_MS;
        String action = intent.getAction() == null ? "" : intent.getAction();
        boolean boot = Intent.ACTION_BOOT_COMPLETED.equals(action);
        boolean replaced = Intent.ACTION_MY_PACKAGE_REPLACED.equals(action);
        boolean recheck = Restorer.ACTION_RECHECK.equals(action);
        if (!boot && !replaced && !recheck && !Restorer.ACTION_NETWORK.equals(action)) {
            Log.w(Restorer.TAG, "restore: ignored action " + action);
            return;
        }
        if (boot || replaced) {
            Restorer.registerNetworkTrigger(c);
        }
        // 信頼する Wi-Fi があれば、常駐の見張りを始める（省電力などで止められていたら、ここで始め直す。
        // バックグラウンドから始められないときは何もしない。この受信だけでも今までどおり合わせる）
        Restorer.syncWatch(c);
        if (boot) {
            // ユーザー補助はセッション中しかオンにしない設計。クラッシュ・再起動でオンのまま
            // 残っていることがあれば、ここで掃除する（権限が無ければ A11yToggle 側で何もしない）
            A11yToggle.setEnabled(c, false);
        }
        if (!Restorer.apply(c, action)) return;

        // まだ決められない（経路が載っていない・既定のネットワークになっていない）。
        // Wi-Fi の見張りはつながったときの 1 回しか届かないので、自分で見直す
        int attempt = recheck ? Math.max(0, intent.getIntExtra(Restorer.EXTRA_ATTEMPT, 0)) : 0;
        Context app = c.getApplicationContext();
        PendingResult result = goAsync();
        new Thread(() -> {
            try {
                boolean pending = true;
                while (pending && SystemClock.elapsedRealtime() + POLL_MS <= deadline) {
                    SystemClock.sleep(POLL_MS);
                    pending = Restorer.apply(app, action + " (retry)");
                }
                if (pending && attempt < RECHECKS) Restorer.scheduleRecheck(app, attempt + 1, RECHECK_MS);
                else if (pending) Log.w(Restorer.TAG, "restore: network still undetermined, giving up");
            } finally {
                result.finish();
            }
        }, "restore-retry").start();
    }
}
