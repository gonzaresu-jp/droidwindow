package jp.yuzuki17.droidwindow;

/**
 * 電話の着信の通知を見分ける（NotifyService）。Android の API を使わない（JVM の単体テストで確かめる）。
 */
final class CallGate {
    private CallGate() {}

    /** Notification.CATEGORY_CALL の値 */
    static final String CATEGORY_CALL = "call";
    /** Notification.CallStyle.CALL_TYPE_INCOMING の値（Android 12 以降） */
    static final int CALL_TYPE_INCOMING = 1;
    /**
     * 通話の種類が入る extras のキー（Notification.EXTRA_CALL_TYPE）。CallStyle は Android 12 からこのキーで書くが、
     * 定数が公開されたのは Android 14 なので、値をここに持つ
     */
    static final String EXTRA_CALL_TYPE = "android.callType";

    /**
     * 鳴っている着信の通知か。電話アプリ（と、着信を CallStyle で知らせる通話アプリ）は、着信の間
     * 種類が CATEGORY_CALL の続いている通知を出す。
     *  - 通話の種類（Android 12 以降の CallStyle。着信・通話中・確認中）があれば、着信のときだけ
     *  - 種類が無い通知（古い作りの電話アプリ）は、着信のときだけ付く全画面の画面（fullScreenIntent）があるとき
     *    （通話中の通知には付かない。AOSP の電話アプリも同じ）
     * 不在着信の通知は種類も全画面の画面も無いので、ここでは着信とみなさない（ふつうの通知として送る）
     */
    static boolean isIncoming(String category, boolean hasCallType, int callType, boolean fullScreen) {
        if (!CATEGORY_CALL.equals(category)) return false;
        if (hasCallType) return callType == CALL_TYPE_INCOMING;
        return fullScreen;
    }
}
