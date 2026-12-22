package jp.yuzuki17.droidwindow;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.net.ConnectivityManager;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.util.Log;

/**
 * 信頼する Wi-Fi の自動切替を、Wi-Fi の変化のイベントで確実に動かす常駐（#53）。
 * Wi-Fi につないだときの見張り（registerNetworkCallback の PendingIntent 版）は、つないだ直後に一度届くだけで、
 * 経路が載ったときや既定のネットワークになったときには届かず、そのあと見張り自体も外れることがある。
 * ここではコールバック（NetworkCallback）をプロセスの中で受け続ける。ポーリングはしない（変化が無ければ何も動かない）。
 *  - 動くのは「自動で切り替える」がオン・権限がある・信頼する Wi-Fi が 1 つ以上あるときだけ（WatchGate.shouldWatch）。
 *    それ以外の人には常駐も通知も無い（今までどおり）
 *  - 常駐の通知（いちばん目立たない重要度）は、動いている間だけ出る
 *  - メーカーの省電力などで止められても、PendingIntent の見張り（Restorer.registerNetworkTrigger）と RestoreReceiver の
 *    見直しは今までどおり残るので、劣化は「自動切替が効かない場面がある」（0.9.18 までと同じ）だけ。手での切り替えには関わらない
 */
public final class WifiWatchService extends Service {
    /** Android 12 まで: 選んだ表示言語にする（Lang） */
    @Override protected void attachBaseContext(android.content.Context base) { super.attachBaseContext(Lang.wrap(base)); }

    private static final String CHANNEL = "wifi_watch";
    /** KeepAwakeService は 1 */
    private static final int NOTIFICATION_ID = 2;
    /** つないだ直後は available・能力・経路のイベントがまとめて届くので、少し待って 1 回だけ見る */
    private static final long SETTLE_MS = 500;

    private static volatile WifiWatchService instance;
    static boolean running() { return instance != null; }

    private final Handler handler = new Handler(Looper.getMainLooper());
    private ConnectivityManager cm;
    private boolean registered;

    /** 前回ワイヤレスデバッグを決めたときのネットワーク（null = Wi-Fi なし・まだ決めていない） */
    private String decidedNet;
    /** 前回決められなかった（経路が載っていない・既定のネットワークになっていない）。次の変化で決め直す */
    private boolean pending;
    /** 前回見たとき Wi-Fi にいたか（Wi-Fi から離れたときだけオフにするため） */
    private boolean sawWifi;
    /** まとめて見るまでに、新しくつながったイベントがあったか */
    private boolean queuedFresh;
    private final Runnable evaluate = () -> {
        boolean fresh = queuedFresh;
        queuedFresh = false;
        evaluate(fresh);
    };

    /** Wi-Fi のネットワーク（VPN ではないもの）の出入りと経路の変化 */
    private final ConnectivityManager.NetworkCallback wifiCallback = new ConnectivityManager.NetworkCallback() {
        @Override public void onAvailable(Network n) { queue(true); }
        @Override public void onLinkPropertiesChanged(Network n, LinkProperties lp) { queue(false); }
        @Override public void onLost(Network n) { queue(false); }
        // onCapabilitiesChanged は受けない（電波の強さが変わるたびに届き、待機中に何度も起きてしまうため）
    };

    /** 既定のネットワークが変わった（モバイル通信から Wi-Fi に移った、など） */
    private final ConnectivityManager.NetworkCallback defaultCallback = new ConnectivityManager.NetworkCallback() {
        @Override public void onAvailable(Network n) { queue(false); }
        @Override public void onLost(Network n) { queue(false); }
    };

    private void queue(boolean fresh) {
        queuedFresh |= fresh;
        handler.removeCallbacks(evaluate);
        handler.postDelayed(evaluate, SETTLE_MS);
    }

    private void evaluate(boolean fresh) {
        if (!Restorer.onWifi(this)) {
            if (sawWifi) Restorer.leftWifi(this, "watch");
            sawWifi = false;
            decidedNet = null;
            pending = false;
            return;
        }
        sawWifi = true;
        String net = Restorer.currentNetwork(this);
        if (!WatchGate.shouldApply(fresh, pending, decidedNet, net)) return;
        pending = Restorer.apply(this, fresh ? "watch: connected" : "watch: changed");
        decidedNet = pending ? null : net;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        instance = this;
        // startForegroundService で始めたら、止めるときも先に startForeground を呼ぶ（呼ばないと落ちる）
        try {
            if (android.os.Build.VERSION.SDK_INT >= 34)
                startForeground(NOTIFICATION_ID, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
            else
                startForeground(NOTIFICATION_ID, notification());
        } catch (RuntimeException e) {
            // バックグラウンドからの開始が許されなかった（システムが止めたあと開き直したときなど）。
            // 次に画面を開いたとき・再起動のときにまた始める。それまでは PendingIntent の見張りだけで動く
            Log.w(Restorer.TAG, "wifi watch: cannot start foreground", e);
            stopSelf();
            return START_NOT_STICKY;
        }
        if (!Restorer.shouldWatch(this)) {
            stopSelf();
            return START_NOT_STICKY;
        }
        if (!registered) {
            cm = getSystemService(ConnectivityManager.class);
            NetworkRequest wifi = new NetworkRequest.Builder()
                    .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                    .build();
            // 片方だけ張れたときも onDestroy で外すように、張る前に立てる（張れていない方を外しても、そこで無視する）
            registered = true;
            try {
                // 張った直後に、いまつながっている Wi-Fi についても onAvailable が届く（ここで一度合わせる）
                cm.registerNetworkCallback(wifi, wifiCallback, handler);
                cm.registerDefaultNetworkCallback(defaultCallback, handler);
            } catch (RuntimeException e) {
                // コールバックの数の上限などで張れなかった。ここで落ちると、画面を開くたびに落ちて手での切り替えもできなくなるので、
                // 常駐だけをやめる。PendingIntent の見張りだけで動く
                Log.w(Restorer.TAG, "wifi watch: cannot register callbacks", e);
                stopSelf();
                return START_NOT_STICKY;
            }
            Log.i(Restorer.TAG, "wifi watch: start");
        }
        // 止められたら、システムが開き直す（開き直せなければ上の catch で止まり、PendingIntent の見張りだけになる）
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        handler.removeCallbacksAndMessages(null);
        if (registered) {
            try { cm.unregisterNetworkCallback(wifiCallback); } catch (RuntimeException ignored) {}
            try { cm.unregisterNetworkCallback(defaultCallback); } catch (RuntimeException ignored) {}
            registered = false;
            Log.i(Restorer.TAG, "wifi watch: stop");
        }
        if (instance == this) instance = null;
        super.onDestroy();
    }

    private Notification notification() {
        NotificationManager nm = getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CHANNEL, getString(R.string.wifi_watch_channel), NotificationManager.IMPORTANCE_MIN));
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class),
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, CHANNEL)
                .setSmallIcon(R.drawable.ic_stat_droidwindow)
                .setContentTitle(getString(R.string.wifi_watch_title))
                .setContentText(getString(R.string.wifi_watch_text))
                .setContentIntent(open)
                .setShowWhen(false)
                .setOngoing(true)
                .build();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
