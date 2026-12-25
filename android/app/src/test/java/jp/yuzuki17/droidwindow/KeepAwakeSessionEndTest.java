package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertEquals;

import org.junit.Test;

/** KeepAwakeService.SESSION_END の判定（開始直後の猶予 graceUntil を含む） */
public class KeepAwakeSessionEndTest {
    @Test public void returnsBusyWhenDisplayExists() {
        assertEquals("busy", KeepAwakeService.decideSessionEnd(true, true, false, true, false, false));
        assertEquals("busy", KeepAwakeService.decideSessionEnd(true, false, false, false, false, true));
    }

    @Test public void returnsWaitDuringStartGracePeriod() {
        assertEquals("wait", KeepAwakeService.decideSessionEnd(false, true, true, true, false, false));
        assertEquals("wait", KeepAwakeService.decideSessionEnd(false, true, true, false, false, false));
    }

    @Test public void returnsSleepOrKeepAfterGracePeriod() {
        assertEquals("sleep", KeepAwakeService.decideSessionEnd(false, true, false, true, false, false));
        assertEquals("keep", KeepAwakeService.decideSessionEnd(false, true, false, true, true, false));
        assertEquals("keep", KeepAwakeService.decideSessionEnd(false, true, false, false, false, false));
    }

    @Test public void usesDeferredSleepWhenServiceAlreadyStopped() {
        assertEquals("sleep", KeepAwakeService.decideSessionEnd(false, false, false, false, false, true));
        assertEquals("keep", KeepAwakeService.decideSessionEnd(false, false, false, false, false, false));
    }
}
