package jp.yuzuki17.droidwindow;

import java.util.Objects;

/**
 * 信頼する Wi-Fi の見張り（WifiWatchService）で、いつ動くかを決める。Android の API を使わない（JVM の単体テストで確かめる）。
 */
final class WatchGate {
    private WatchGate() {}

    /**
     * 常駐して見張るか。自動切替がオン・権限がある・信頼する Wi-Fi を 1 つ以上決めている、のすべてを満たすときだけ。
     * 信頼する Wi-Fi が 1 つもないときは常駐しない（オンにする先がない。オフにするのは Wi-Fi につないだときの
     * 見張り（PendingIntent）と、Android 自身が Wi-Fi が変わったときにオフにするので足りる）
     */
    static boolean shouldWatch(boolean enabled, boolean permission, boolean configured, int trustedCount) {
        return enabled && permission && configured && trustedCount > 0;
    }

    /**
     * ネットワークの変化を受けたとき、ワイヤレスデバッグを合わせ直すか。
     * Wi-Fi に新しくつながった（fresh）ときは必ず合わせる（今までの PendingIntent の見張りと同じ）。
     * それ以外（経路が載った・既定のネットワークが変わった）は、前回決められなかった（pending）か、
     * 前回決めたネットワークと違うときだけ。同じネットワークのままなら、手で切り替えたワイヤレスデバッグを上書きしない
     */
    static boolean shouldApply(boolean fresh, boolean pending, String decidedNet, String currentNet) {
        return fresh || pending || !Objects.equals(decidedNet, currentNet);
    }
}
