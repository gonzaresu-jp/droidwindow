package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

/** ShellTool.open-notice の BAL 設定・結果コード判定の単体テスト */
public class ShellToolOpenNoticeTest {
    @Test public void selectsBalOptionsBySdkLevel() {
        assertEquals(-1, ShellTool.balStartModeForSdk(30));
        assertEquals(-1, ShellTool.balStartModeForSdk(33));
        assertFalse(ShellTool.needsBalAllowedByPermission(33));

        assertEquals(ShellTool.MODE_BACKGROUND_ACTIVITY_START_ALLOWED, ShellTool.balStartModeForSdk(34));
        assertEquals(ShellTool.MODE_BACKGROUND_ACTIVITY_START_ALLOWED, ShellTool.balStartModeForSdk(35));
        assertEquals(1, ShellTool.balStartModeForSdk(34));
        assertTrue(ShellTool.needsBalAllowedByPermission(34));
        assertTrue(ShellTool.needsBalAllowedByPermission(35));

        assertEquals(ShellTool.MODE_BACKGROUND_ACTIVITY_START_ALLOW_ALWAYS, ShellTool.balStartModeForSdk(36));
        assertEquals(3, ShellTool.balStartModeForSdk(36));
        assertEquals(3, ShellTool.balStartModeForSdk(37));
        assertFalse(ShellTool.needsBalAllowedByPermission(36));
        assertFalse(ShellTool.needsBalAllowedByPermission(37));
    }

    @Test public void treatsResultCodesAboveOrEqualTo100AsFailure() {
        // START_SUCCESS(0), START_RETURN_INTENT_TO_CALLER(1), START_TASK_TO_FRONT(2), START_DELIVERED_TO_TOP(3)
        assertTrue(ShellTool.isSendIntentSuccess(0));
        assertTrue(ShellTool.isSendIntentSuccess(1));
        assertTrue(ShellTool.isSendIntentSuccess(2));
        assertTrue(ShellTool.isSendIntentSuccess(3));
        assertTrue(ShellTool.isSendIntentSuccess(99));

        // 負数・START_SWITCHES_CANCELED(100)・START_VOICE_NOT_ACTIVE_SESSION(101)・START_ABORTED(102)
        // ※ Android 11〜16 では BAL ブロック時の 102 が 0 に置き換えられて返るが、100 以上が返ってきた場合は失敗扱いとする
        assertFalse(ShellTool.isSendIntentSuccess(-1));
        assertFalse(ShellTool.isSendIntentSuccess(-96));
        assertFalse(ShellTool.isSendIntentSuccess(100));
        assertFalse(ShellTool.isSendIntentSuccess(101));
        assertFalse(ShellTool.isSendIntentSuccess(102));
    }
}
