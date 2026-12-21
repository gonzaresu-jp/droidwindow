package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

/** 電話の着信の通知を見分ける（NotifyService が鳴っている間だけ PC に知らせる） */
public class CallGateTest {
    private static final int ONGOING = 2, SCREENING = 3;

    @Test public void callStyleIncomingIsRinging() {
        assertTrue(CallGate.isIncoming("call", true, CallGate.CALL_TYPE_INCOMING, true));
        assertTrue(CallGate.isIncoming("call", true, CallGate.CALL_TYPE_INCOMING, false));
    }

    @Test public void callStyleOngoingIsNotRinging() {
        // 出たあと、同じ通知が通話中に変わる。全画面の画面が残っていても通話の種類を優先する
        assertFalse(CallGate.isIncoming("call", true, ONGOING, false));
        assertFalse(CallGate.isIncoming("call", true, ONGOING, true));
    }

    @Test public void callStyleScreeningIsNotRinging() {
        assertFalse(CallGate.isIncoming("call", true, SCREENING, false));
    }

    @Test public void legacyIncomingNeedsFullScreenIntent() {
        assertTrue(CallGate.isIncoming("call", false, 0, true));
        assertFalse(CallGate.isIncoming("call", false, 0, false));
    }

    @Test public void otherCategoriesAreNotCalls() {
        assertFalse(CallGate.isIncoming("missed_call", false, 0, false));
        assertFalse(CallGate.isIncoming("alarm", false, 0, true));
        assertFalse(CallGate.isIncoming("msg", true, CallGate.CALL_TYPE_INCOMING, true));
        assertFalse(CallGate.isIncoming(null, false, 0, true));
    }
}
