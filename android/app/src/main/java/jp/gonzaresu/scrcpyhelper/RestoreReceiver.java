package jp.gonzaresu.scrcpyhelper;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

public final class RestoreReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context c, Intent intent) {
        String action = intent.getAction() == null ? "" : intent.getAction();
        if (Intent.ACTION_BOOT_COMPLETED.equals(action) || Intent.ACTION_MY_PACKAGE_REPLACED.equals(action)) {
            Restorer.registerNetworkTrigger(c);
        }
        if (Intent.ACTION_BOOT_COMPLETED.equals(action)) {
            // ユーザー補助はセッション中しかオンにしない設計。クラッシュ・再起動でオンのまま
            // 残っていることがあれば、ここで掃除する（権限が無ければ A11yToggle 側で何もしない）
            A11yToggle.setEnabled(c, false);
        }
        Restorer.apply(c, action);
    }
}
