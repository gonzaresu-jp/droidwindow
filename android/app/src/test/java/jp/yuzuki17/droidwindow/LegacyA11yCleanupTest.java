package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertNull;

import org.junit.Test;

/** 旧ヘルパー（0.9.20 以下）の enabled_accessibility_services 残留掃除のテスト */
public class LegacyA11yCleanupTest {
    private static final String PKG = "jp.yuzuki17.droidwindow";

    @Test public void removesOnlyOwnShortAndFullEntries() {
        String cur = "com.example.other/.Svc:" + PKG + "/.InputService:com.another/com.another.Tool";
        assertEquals("com.example.other/.Svc:com.another/com.another.Tool",
                Restorer.removeOwnAccessibilityEntries(cur, PKG));

        String full = PKG + "/" + PKG + ".InputService:com.example.other/.Svc";
        assertEquals("com.example.other/.Svc",
                Restorer.removeOwnAccessibilityEntries(full, PKG));
    }

    @Test public void returnsEmptyStringWhenOnlyOwnEntryPresent() {
        assertEquals("", Restorer.removeOwnAccessibilityEntries(PKG + "/.InputService", PKG));
    }

    @Test public void returnsNullWhenNoChangeNeeded() {
        assertNull(Restorer.removeOwnAccessibilityEntries(null, PKG));
        assertNull(Restorer.removeOwnAccessibilityEntries("", PKG));
        assertNull(Restorer.removeOwnAccessibilityEntries("com.example.other/.Svc", PKG));
    }
}
