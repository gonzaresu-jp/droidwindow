package jp.yuzuki17.droidwindow;

import android.Manifest;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.wifi.WifiInfo;
import android.net.wifi.WifiManager;
import android.provider.Settings;
import android.util.Log;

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

    static boolean defaultIsWifi(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        Network n = cm.getActiveNetwork();
        NetworkCapabilities caps = n == null ? null : cm.getNetworkCapabilities(n);
        return caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI);
    }

    static boolean onWifi(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        Network n = cm.getActiveNetwork();
        NetworkCapabilities caps = n == null ? null : cm.getNetworkCapabilities(n);
        if (caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) return true;
        // モバイル通信から Wi-Fi に切り替えた直後は、Wi-Fi につながっていても、まだ既定のネットワークになっていない
        // （インターネットの確認が済むまで）。Wi-Fi のネットワークがあれば、つながっているとみなす
        //noinspection deprecation getAllNetworks は API 31 で非推奨だが、代わりの方法はコールバックしかない
        for (Network w : cm.getAllNetworks()) {
            NetworkCapabilities wc = cm.getNetworkCapabilities(w);
            if (wc != null && wc.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) return true;
        }
        return false;
    }

    /** 接続中の Wi-Fi 名。読めない（位置情報がオフ・権限なし）ときは null */
    static String currentSsid(Context c) {
        //noinspection deprecation 受信側（バックグラウンド）から SSID を読む手段はこれが簡単
        WifiInfo info = c.getSystemService(WifiManager.class).getConnectionInfo();
        String s = info == null ? null : info.getSSID();
        if (s == null || s.equals(WifiManager.UNKNOWN_SSID) || s.isEmpty()) return null;
        if (s.length() >= 2 && s.startsWith("\"") && s.endsWith("\"")) s = s.substring(1, s.length() - 1);
        return s;
    }

    static Set<String> trusted(Context c) {
        return new TreeSet<>(prefs(c).getStringSet("trusted", new HashSet<>()));
    }

    static void setTrusted(Context c, String ssid, boolean trust) {
        Set<String> t = trusted(c);
        if (trust) t.add(ssid); else t.remove(ssid);
        prefs(c).edit().putStringSet("trusted", t).apply();
    }

    /**
     * 信頼する Wi-Fi ではワイヤレスデバッグをオンに、それ以外ではオフにする。
     * Wi-Fi 名が読めないときは「信頼しない」扱い（安全側に倒す）。
     */
    static void apply(Context c, String why) {
        if (!isEnabled(c) || !hasPermission(c) || !onWifi(c)) return;
        // 信頼する Wi-Fi を一度も設定していない間は何も変えない（更新直後に勝手にオフにして接続を切らないため）
        if (!prefs(c).contains("trusted")) return;
        String ssid = currentSsid(c);
        // Wi-Fi が既定のネットワークでない（切り替え直後や、IoT 機器の設定用の Wi-Fi だけにつながっている）ときに名前が読めなければ、
        // 何も変えない（オフにすると、USB や信頼する Wi-Fi で使っている最中の接続を切ってしまうため）
        if (ssid == null && !defaultIsWifi(c)) return;
        boolean want = ssid != null && trusted(c).contains(ssid);
        if (isWifiDebugOn(c) == want) return;
        try {
            Settings.Global.putInt(c.getContentResolver(), KEY, want ? 1 : 0);
            Log.i(TAG, "wireless debugging " + (want ? "on" : "off") + " on " + (ssid == null ? "unknown Wi-Fi" : ssid) + " (" + why + ")");
            prefs(c).edit().putLong("lastRestore", System.currentTimeMillis())
                    .putString("lastAction", c.getString(R.string.last_action, c.getString(want ? R.string.on : R.string.off), ssid == null ? c.getString(R.string.ssid_unknown_short) : ssid)).apply();
        } catch (SecurityException e) {
            Log.w(TAG, "apply failed", e);
        }
    }

    /**
     * Wi-Fi に繋がったら PendingIntent 経由で RestoreReceiver を起こすよう OS に登録する。
     * プロセスを常駐させずに済む（コールバック方式と違い、プロセスが死んでも OS が配送する）。
     * 登録は再起動で消えるので BOOT_COMPLETED のたびに張り直す。
     */
    static void registerNetworkTrigger(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        PendingIntent pi = networkIntent(c);
        try { cm.unregisterNetworkCallback(pi); } catch (Exception ignored) {}
        if (!isEnabled(c)) return;
        NetworkRequest req = new NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                .build();
        cm.registerNetworkCallback(req, pi);
    }

    private static PendingIntent networkIntent(Context c) {
        Intent i = new Intent(c, RestoreReceiver.class).setAction(ACTION_NETWORK);
        // registerNetworkCallback は extras を書き込むので MUTABLE が必要
        return PendingIntent.getBroadcast(c, 0, i,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_MUTABLE);
    }
}
