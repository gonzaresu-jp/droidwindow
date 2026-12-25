package jp.yuzuki17.droidwindow;

import android.Manifest;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.RouteInfo;
import android.provider.Settings;
import android.util.Log;

import java.net.Inet4Address;
import java.net.InetAddress;
import java.util.HashSet;
import java.util.Set;
import java.util.TreeSet;

/** ワイヤレスデバッグの「有効フラグ」を、信頼する Wi-Fi でだけオンにする（design.md §4 の段階 3）。 */
final class Restorer {
    static final String TAG = "scrcpyhelper";
    static final String ACTION_NETWORK = "jp.yuzuki17.droidwindow.NETWORK";
    static final String KEY = "adb_wifi_enabled";

    private Restorer() {}

    static SharedPreferences prefs(Context c) {
        return c.getSharedPreferences("helper", Context.MODE_PRIVATE);
    }

    static boolean isEnabled(Context c) {
        return prefs(c).getBoolean("enabled", true);
    }

    static boolean hasPermission(Context c) {
        return c.checkSelfPermission(Manifest.permission.WRITE_SECURE_SETTINGS) == PackageManager.PERMISSION_GRANTED;
    }

    static boolean isWifiDebugOn(Context c) {
        return Settings.Global.getInt(c.getContentResolver(), KEY, 0) == 1;
    }

    /**
     * 既定のネットワークが Wi-Fi か。VPN を使っているときは既定のネットワークが VPN になるが、
     * VPN は下にあるネットワークの種類（Wi-Fi など）も持つので、Wi-Fi の上の VPN なら true になる（それでよい）
     */
    static boolean defaultIsWifi(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        Network n = cm.getActiveNetwork();
        NetworkCapabilities caps = n == null ? null : cm.getNetworkCapabilities(n);
        return caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI);
    }

    /** VPN ではない、本物の Wi-Fi のネットワークか（VPN も下にある Wi-Fi の種類を持つので、VPN を除く） */
    private static boolean isPhysicalWifi(NetworkCapabilities caps) {
        return caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                && !caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
                && caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN);
    }

    /**
     * つながっている Wi-Fi のネットワーク。既定のネットワークが Wi-Fi ならそれ、でなければ Wi-Fi のネットワークのどれか。
     * VPN は選ばない（VPN の範囲やルーターを読むと、どの Wi-Fi でも同じに見えて、信頼しない Wi-Fi を信頼してしまう）
     */
    static Network wifiNetwork(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        Network n = cm.getActiveNetwork();
        NetworkCapabilities caps = n == null ? null : cm.getNetworkCapabilities(n);
        if (isPhysicalWifi(caps)) return n;
        // モバイル通信から Wi-Fi に切り替えた直後は、Wi-Fi につながっていても、まだ既定のネットワークになっていない
        // （インターネットの確認が済むまで）。VPN を使っているときは既定のネットワークが VPN になる。
        // どちらも、本物の Wi-Fi のネットワークがあれば、それを使う
        //noinspection deprecation getAllNetworks は API 31 で非推奨だが、代わりの方法はコールバックしかない
        for (Network w : cm.getAllNetworks()) {
            if (isPhysicalWifi(cm.getNetworkCapabilities(w))) return w;
        }
        return null;
    }

    static boolean onWifi(Context c) {
        return wifiNetwork(c) != null;
    }

    /**
     * 接続中の Wi-Fi のネットワークを表す文字列（例: "192.168.1.0/24 · 192.168.1.1" = ネットワークの範囲とルーター）。
     * Wi-Fi の名前（SSID）は読まない。名前を読むには位置情報の権限が要るため（0.9.15 で権限ごと外した）。
     * 範囲とルーターは ACCESS_NETWORK_STATE だけで読める。読めない（IPv4 がない）ときは null
     */
    static String currentNetwork(Context c) {
        Network n = wifiNetwork(c);
        if (n == null) return null;
        LinkProperties lp = c.getSystemService(ConnectivityManager.class).getLinkProperties(n);
        if (lp == null) return null;
        String range = null, gw = null;
        for (LinkAddress la : lp.getLinkAddresses()) {
            if (la.getAddress() instanceof Inet4Address) { range = rangeOf((Inet4Address) la.getAddress(), la.getPrefixLength()); break; }
        }
        for (RouteInfo r : lp.getRoutes()) {
            InetAddress g = r.getGateway();
            if (r.isDefaultRoute() && g instanceof Inet4Address && !g.isAnyLocalAddress()) { gw = g.getHostAddress(); break; }
        }
        if (range == null || gw == null) return null;
        return range + " · " + gw;
    }

    /** Wi-Fi に IPv4 のアドレスが付いているか */
    static boolean hasIpv4(Context c) {
        Network n = wifiNetwork(c);
        LinkProperties lp = n == null ? null : c.getSystemService(ConnectivityManager.class).getLinkProperties(n);
        if (lp == null) return false;
        for (LinkAddress la : lp.getLinkAddresses()) if (la.getAddress() instanceof Inet4Address) return true;
        return false;
    }

    private static String rangeOf(Inet4Address a, int prefix) {
        byte[] b = a.getAddress();
        int v = ((b[0] & 0xff) << 24) | ((b[1] & 0xff) << 16) | ((b[2] & 0xff) << 8) | (b[3] & 0xff);
        int mask = prefix <= 0 ? 0 : prefix >= 32 ? -1 : -1 << (32 - prefix);
        v &= mask;
        return ((v >>> 24) & 0xff) + "." + ((v >>> 16) & 0xff) + "." + ((v >>> 8) & 0xff) + "." + (v & 0xff) + "/" + prefix;
    }

    /** 信頼するネットワーク（0.9.15 から）。0.9.14 までは Wi-Fi 名で "trusted" に入れていた */
    static final String TRUSTED = "trustedNets";

    static Set<String> trusted(Context c) {
        migrate(c);
        return new TreeSet<>(prefs(c).getStringSet(TRUSTED, new HashSet<>()));
    }

    /** 信頼するネットワークを一度でも決めたか（決めるまでは何も切り替えない） */
    static boolean configured(Context c) {
        migrate(c);
        return prefs(c).contains(TRUSTED);
    }

    static void setTrusted(Context c, String net, boolean trust) {
        Set<String> t = trusted(c);
        if (trust) t.add(net); else t.remove(net);
        prefs(c).edit().putStringSet(TRUSTED, t).apply();
    }

    /**
     * 0.9.14 までの「Wi-Fi 名で信頼」を引き継ぐ。名前はもう読めないので、
     * 信頼していた Wi-Fi があって、いま Wi-Fi でワイヤレスデバッグがオン（= 信頼する Wi-Fi にいる）なら、いまのネットワークを信頼する。
     * そうでなければ未設定に戻す（勝手にオフにして接続を切らないため。PC から Wi-Fi でつなぐと、また信頼される）
     */
    private static void migrate(Context c) {
        SharedPreferences p = prefs(c);
        if (!p.contains("trusted")) return;
        Set<String> old = p.getStringSet("trusted", new HashSet<>());
        SharedPreferences.Editor e = p.edit().remove("trusted");
        if (!p.contains(TRUSTED)) {
            if (old.isEmpty()) {
                e.putStringSet(TRUSTED, new HashSet<>());
            } else if (isWifiDebugOn(c)) {
                String net = currentNetwork(c);
                if (net != null) { Set<String> t = new HashSet<>(); t.add(net); e.putStringSet(TRUSTED, t); }
            }
        }
        e.apply();
    }

    /**
     * 信頼するネットワークではワイヤレスデバッグをオンに、それ以外ではオフにする。
     * ネットワークが読めないときは「信頼しない」扱い（安全側に倒す）。
     * つないだ直後でまだ決められない（経路が載っていない・既定のネットワークになっていない）ときは何も変えずに true を返す。
     * 呼んだ側が少し待って呼び直す（RestoreReceiver）。Wi-Fi の見張り（PendingIntent）は、つながったときの 1 回しか届かず、
     * 経路が載ったときや既定のネットワークになったときには届かないため
     */
    static boolean apply(Context c, String why) {
        if (!isEnabled(c) || !hasPermission(c) || !onWifi(c)) return false;
        // 信頼する Wi-Fi を一度も設定していない間は何も変えない（更新直後に勝手にオフにして接続を切らないため）
        if (!configured(c)) return false;
        String ssid = currentNetwork(c);
        // Wi-Fi が既定のネットワークでない（切り替え直後や、IoT 機器の設定用の Wi-Fi だけにつながっている）ときに名前が読めなければ、
        // 今は何も変えない（オフにすると、USB や信頼する Wi-Fi で使っている最中の接続を切ってしまうため）
        if (ssid == null && !defaultIsWifi(c)) return true;
        // つないだ直後は、IPv4 のアドレスが付いても既定の経路（ルーター）がまだ載っていないことがある。
        // そのときにオフにすると、信頼する Wi-Fi でも接続を切ってしまうので、今は何も変えない
        if (ssid == null && hasIpv4(c)) return true;
        boolean want = ssid != null && trusted(c).contains(ssid);
        if (isWifiDebugOn(c) == want) return false;
        write(c, want, ssid == null ? "unknown Wi-Fi" : ssid, ssid, R.string.ssid_unknown_short, why);
        return false;
    }

    /**
     * Wi-Fi から離れた（どの Wi-Fi にもつながっていない）ので、ワイヤレスデバッグをオフにする（WifiWatchService が呼ぶ）。
     * Wi-Fi がなければワイヤレスデバッグは使えない。Android 自身もふつうはオフにするが、念のため合わせる。
     * 信頼する Wi-Fi を一度も設定していない間は、apply と同じく何も変えない
     */
    static void leftWifi(Context c, String why) {
        if (!isEnabled(c) || !hasPermission(c) || onWifi(c) || !configured(c) || !isWifiDebugOn(c)) return;
        write(c, false, "no Wi-Fi", null, R.string.none, why);
    }

    /** ワイヤレスデバッグを切り替えて、画面に出す「最後の切り替え」を覚える。where はログ用、label は画面用（null なら labelRes） */
    private static void write(Context c, boolean want, String where, String label, int labelRes, String why) {
        try {
            Settings.Global.putInt(c.getContentResolver(), KEY, want ? 1 : 0);
            Log.i(TAG, "wireless debugging " + (want ? "on" : "off") + " on " + where + " (" + why + ")");
            // 受信側の Context は選んだ表示言語になっていない（Android 12 まで）ので、ここで合わせる
            Context l = Lang.wrap(c);
            prefs(c).edit().putLong("lastRestore", System.currentTimeMillis())
                    .putString("lastAction", l.getString(R.string.last_action, l.getString(want ? R.string.on : R.string.off), label != null ? label : l.getString(labelRes))).apply();
        } catch (SecurityException e) {
            Log.w(TAG, "apply failed", e);
        }
    }

    /** 信頼する Wi-Fi を常駐して見張るか（WatchGate.shouldWatch） */
    static boolean shouldWatch(Context c) {
        return WatchGate.shouldWatch(isEnabled(c), hasPermission(c), configured(c), trusted(c).size());
    }

    /**
     * 常駐の見張り（WifiWatchService）を、今の設定に合わせて始める・止める。設定が変わったとき・起動完了・更新・
     * Wi-Fi の見張りで起きたとき・画面を開いたときに呼ぶ。始めるのがバックグラウンドから許されないときは何もしない
     * （次に画面を開いたときや再起動のときに始める。それまでは PendingIntent の見張りだけで、今までどおり動く）
     */
    static void syncWatch(Context c) {
        Intent i = new Intent(c, WifiWatchService.class);
        if (shouldWatch(c)) {
            if (WifiWatchService.running()) return;
            try {
                c.startForegroundService(i);
            } catch (RuntimeException e) { // Android 12 から: ForegroundServiceStartNotAllowedException
                Log.w(TAG, "wifi watch: start not allowed now (" + e.getClass().getSimpleName() + ")");
            }
        } else {
            c.stopService(i);
        }
    }

    /**
     * Wi-Fi に繋がったら PendingIntent 経由で RestoreReceiver を起こすよう OS に登録する。
     * プロセスを常駐させずに済む（コールバック方式と違い、プロセスが死んでも OS が配送する）。
     * 登録は再起動で消えるので BOOT_COMPLETED のたびに張り直す。
     * ただし、つないだ直後に一度届くだけで、経路が決まると数秒で外れることがある（#53）。信頼する Wi-Fi があるときは
     * WifiWatchService がコールバックで見張る。これは、その常駐が省電力などで止められたときの控えとして残す
     */
    static void registerNetworkTrigger(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        PendingIntent pi = networkIntent(c);
        try { cm.unregisterNetworkCallback(pi); } catch (Exception ignored) {}
        if (!isEnabled(c)) return;
        NetworkRequest req = new NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                .build();
        try {
            cm.registerNetworkCallback(req, pi);
        } catch (RuntimeException e) {
            // コールバックの数の上限などで張れなかった。ここで落ちると画面も開けなくなるので、控えの見張りなしで続ける
            // （次に画面を開いたとき・再起動のときにまた張る）。cm が取れないときの NullPointerException もここで受ける
            Log.w(TAG, "network trigger: cannot register", e);
        }
    }

    /** 決められなかったときの、少し間を空けた見直し（RestoreReceiver が受ける）。何回目かを extra で持つ */
    static final String ACTION_RECHECK = "jp.yuzuki17.droidwindow.RECHECK";
    static final String EXTRA_ATTEMPT = "attempt";

    /** 見直しを delayMs 後に予約する（同じものは 1 つだけ。前の予約は置き換える） */
    static void scheduleRecheck(Context c, int attempt, long delayMs) {
        android.app.AlarmManager am = c.getSystemService(android.app.AlarmManager.class);
        if (am == null) return;
        Intent i = new Intent(c, RestoreReceiver.class).setAction(ACTION_RECHECK).putExtra(EXTRA_ATTEMPT, attempt);
        PendingIntent pi = PendingIntent.getBroadcast(c, 1, i,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        // 正確な時刻は要らない（SCHEDULE_EXACT_ALARM を使わない）。スリープ中でも、Wi-Fi が変わったあとは起きて見直す
        am.set(android.app.AlarmManager.ELAPSED_REALTIME_WAKEUP, android.os.SystemClock.elapsedRealtime() + delayMs, pi);
    }

    /**
     * enabled_accessibility_services の値から、このアプリ（旧 0.9.20 以下の InputService）の項目だけを除く。
     * 変更が不要なとき（自分の項目が無いとき）は null を返す。他のアプリの項目はそのまま残す。
     */
    static String removeOwnAccessibilityEntries(String cur, String pkg) {
        if (cur == null || cur.isEmpty() || pkg == null || pkg.isEmpty()) return null;
        String shortName = pkg + "/.InputService";
        String fullName = pkg + "/" + pkg + ".InputService";
        String[] parts = cur.split(":", -1);
        java.util.List<String> kept = new java.util.ArrayList<>(parts.length);
        boolean removed = false;
        for (String raw : parts) {
            String token = raw.trim();
            if (token.isEmpty()) continue;
            if (token.equals(shortName) || token.equals(fullName)) {
                removed = true;
                continue;
            }
            kept.add(token);
        }
        if (!removed) return null;
        return String.join(":", kept);
    }

    /**
     * 旧ヘルパー（0.9.20 以下）で登録された .InputService が enabled_accessibility_services に残っていれば消す。
     * 権限が無いときは何もしない。他のアプリの項目はそのまま残し、項目が空になったときだけ accessibility_enabled を 0 にする。
     */
    static void cleanupLegacyAccessibility(Context c) {
        if (!hasPermission(c)) return;
        android.content.ContentResolver cr = c.getContentResolver();
        String cur = Settings.Secure.getString(cr, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES);
        String next = removeOwnAccessibilityEntries(cur, c.getPackageName());
        if (next == null) return;
        try {
            if (!Settings.Secure.putString(cr, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES, next)) {
                Log.w(TAG, "legacy a11y cleanup: putString failed");
                return;
            }
            if (next.isEmpty()) {
                Settings.Secure.putInt(cr, Settings.Secure.ACCESSIBILITY_ENABLED, 0);
            }
            Log.i(TAG, "legacy a11y cleanup: removed old InputService entry");
        } catch (SecurityException e) {
            Log.w(TAG, "legacy a11y cleanup failed", e);
        }
    }

    private static PendingIntent networkIntent(Context c) {
        Intent i = new Intent(c, RestoreReceiver.class).setAction(ACTION_NETWORK);
        // registerNetworkCallback は extras を書き込むので MUTABLE が必要
        return PendingIntent.getBroadcast(c, 0, i,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_MUTABLE);
    }
}
