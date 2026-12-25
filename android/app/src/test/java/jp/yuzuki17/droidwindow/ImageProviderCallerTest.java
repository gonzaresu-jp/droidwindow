package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

/** ImageProvider.call() の呼び出し元 UID 検査（B2 回帰テスト） */
public class ImageProviderCallerTest {
    @Test public void allowsShellAndRootUids() {
        assertTrue(ImageProvider.isAllowedCallerUid(0));
        assertTrue(ImageProvider.isAllowedCallerUid(2000));
        // マルチユーザー環境（userId * 100000 + appId）
        assertTrue(ImageProvider.isAllowedCallerUid(100000));
        assertTrue(ImageProvider.isAllowedCallerUid(102000));
    }

    @Test public void rejectsNormalAndSystemAppUids() {
        assertFalse(ImageProvider.isAllowedCallerUid(1000));
        assertFalse(ImageProvider.isAllowedCallerUid(10000));
        assertFalse(ImageProvider.isAllowedCallerUid(10234));
        assertFalse(ImageProvider.isAllowedCallerUid(110234));
        assertFalse(ImageProvider.isAllowedCallerUid(-1));
    }
}
