package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertNull;

import org.junit.Test;

import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;

/** ShellTool のフォーカス入力欄探索のリトライ制御（B3 回帰テスト） */
public class ShellToolRetryTest {
    @Test public void returnsImmediatelyWhenFoundOnFirstAttempt() {
        AtomicLong now = new AtomicLong(1000);
        AtomicInteger sleeps = new AtomicInteger();
        String result = ShellTool.retryUntil(() -> "input", 1500, 50, now::get, ms -> {
            sleeps.incrementAndGet();
            now.addAndGet(ms);
        });
        assertEquals("input", result);
        assertEquals(0, sleeps.get());
    }

    @Test public void retriesUntilFocusAppears() {
        AtomicLong now = new AtomicLong(1000);
        AtomicInteger attempts = new AtomicInteger();
        AtomicInteger sleeps = new AtomicInteger();
        String result = ShellTool.retryUntil(() -> attempts.incrementAndGet() >= 3 ? "input" : null,
                1500, 50, now::get, ms -> {
                    sleeps.incrementAndGet();
                    now.addAndGet(ms);
                });
        assertEquals("input", result);
        assertEquals(3, attempts.get());
        assertEquals(2, sleeps.get());
        assertEquals(1100, now.get());
    }

    @Test public void returnsNullAfterTimeout() {
        AtomicLong now = new AtomicLong(1000);
        AtomicInteger attempts = new AtomicInteger();
        String result = ShellTool.retryUntil(() -> {
            attempts.incrementAndGet();
            return null;
        }, 120, 50, now::get, now::addAndGet);
        assertNull(result);
        assertEquals(1120, now.get());
        // t=1000, 1050, 1100, 1120 の 4 回試行して終了
        assertEquals(4, attempts.get());
    }
}
