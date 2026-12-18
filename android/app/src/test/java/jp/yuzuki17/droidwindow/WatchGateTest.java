package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

/** 信頼する Wi-Fi の見張り（WifiWatchService）が、いつ常駐し、いつ合わせ直すか */
public class WatchGateTest {
    private static final String HOME = "192.168.1.0/24 · 192.168.1.1";
    private static final String CAFE = "10.0.0.0/24 · 10.0.0.1";

    @Test public void watchesOnlyWhenEverythingIsSet() {
        assertTrue(WatchGate.shouldWatch(true, true, true, 1));
        assertTrue(WatchGate.shouldWatch(true, true, true, 3));
    }

    @Test public void doesNotWatchWhenAutomaticSwitchingIsOff() {
        assertFalse(WatchGate.shouldWatch(false, true, true, 1));
    }

    @Test public void doesNotWatchWithoutPermission() {
        assertFalse(WatchGate.shouldWatch(true, false, true, 1));
    }

    @Test public void doesNotWatchBeforeTrustedWifiIsConfigured() {
        assertFalse(WatchGate.shouldWatch(true, true, false, 0));
    }

    @Test public void doesNotWatchWhenNoWifiIsTrusted() {
        assertFalse(WatchGate.shouldWatch(true, true, true, 0));
    }

    @Test public void appliesOnNewConnectionEvenOnSameNetwork() {
        assertTrue(WatchGate.shouldApply(true, false, HOME, HOME));
    }

    @Test public void appliesWhenLastAttemptWasUndecided() {
        // 経路が載った（onLinkPropertiesChanged）・既定のネットワークになった（default onAvailable）とき
        assertTrue(WatchGate.shouldApply(false, true, null, HOME));
        assertTrue(WatchGate.shouldApply(false, true, null, null));
    }

    @Test public void appliesWhenNetworkChanged() {
        assertTrue(WatchGate.shouldApply(false, false, HOME, CAFE));
        assertTrue(WatchGate.shouldApply(false, false, null, HOME));
        assertTrue(WatchGate.shouldApply(false, false, HOME, null));
    }

    @Test public void leavesManualSwitchAloneOnSameNetwork() {
        // 同じネットワークのまま経路や既定のネットワークが揺れただけなら、手で切り替えた状態を上書きしない
        assertFalse(WatchGate.shouldApply(false, false, HOME, HOME));
        assertFalse(WatchGate.shouldApply(false, false, null, null));
    }
}
