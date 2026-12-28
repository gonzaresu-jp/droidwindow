package jp.yuzuki17.droidwindow;

import android.accessibilityservice.AccessibilityServiceInfo;
import android.app.ActivityOptions;
import android.app.PendingIntent;
import android.app.UiAutomation;
import android.content.AttributionSource;
import android.content.ClipData;
import android.content.ClipDescription;
import android.net.Uri;
import android.os.Binder;
import android.os.Build;
import android.os.Bundle;
import android.os.HandlerThread;
import android.os.IBinder;
import android.os.Looper;
import android.os.SystemClock;
import android.util.Base64;
import android.util.SparseArray;
import android.view.Display;
import android.view.accessibility.AccessibilityNodeInfo;
import android.view.accessibility.AccessibilityWindowInfo;

import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.function.LongConsumer;
import java.util.function.LongSupplier;
import java.util.function.Supplier;

/**
 * PC 側ランチャーから adb shell の app_process（com.android.shell / UID 2000）で呼ぶ補助ツール。
 * アプリ自身にユーザー補助サービス（AccessibilityService）を持たせずに、以下の操作を行う:
 *  - paste <display> <base64>       : ロック中でも動くテキスト貼り付け（UiAutomation + ACTION_SET_TEXT）
 *  - paste-image <display> <name>   : 画像貼り付け（ImageProvider で取得 → IClipboard → UiAutomation + ACTION_PASTE）
 *  - open-notice <id> <display>     : 通知の PendingIntent を com.android.shell（START_ACTIVITIES_FROM_BACKGROUND）から仮想ディスプレイで開く
 *
 * UiAutomation は FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES 付きで接続するため、
 * 他のアプリのユーザー補助サービス（パスワード管理・ランチャー等）を切断しない。
 * また、このアプリ自身の APK にユーザー補助サービスを宣言しないため、Google Play プロテクトの
 * ユーザー補助系誤検知や決済アプリ（PayPay 等）の制限を受けない。
 */
public final class ShellTool {
    private static final String SHELL_PKG = "com.android.shell";
    private static final int SHELL_UID = 2000;
    /** UiAutomation 接続直後はウィンドウ一覧が空のことがあるため、入力欄が見つかるまで短い間隔で再試行する */
    private static final long FOCUS_RETRY_TIMEOUT_MS = 1500;
    private static final long FOCUS_RETRY_INTERVAL_MS = 50;
    /** ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED (API 34) / MODE_BACKGROUND_ACTIVITY_START_ALLOW_ALWAYS (API 36) */
    static final int MODE_BACKGROUND_ACTIVITY_START_ALLOWED = 1;
    static final int MODE_BACKGROUND_ACTIVITY_START_ALLOW_ALWAYS = 3;
    /**
     * ActivityManager.START_SWITCHES_CANCELED (100) / START_ABORTED (102) 以上の非成功結果コードのしきい値。
     * なお Android 11〜16 では BAL ブロック時の START_ABORTED (102) が ActivityStarter.getExternalResult で
     * START_SUCCESS (0) に置き換えられて返る（Android 17 は設定により 102 をそのまま返す）。
     */
    static final int START_FAILURE_THRESHOLD = 100;

    private ShellTool() {}

    public static void main(String[] args) {
        int code = 1;
        try {
            if (args.length < 1) {
                System.out.println("error=usage");
                System.exit(1);
                return;
            }
            switch (args[0]) {
                case "paste":
                    code = cmdPaste(args);
                    break;
                case "paste-image":
                    code = cmdPasteImage(args);
                    break;
                case "open-notice":
                    code = cmdOpenNotice(args);
                    break;
                default:
                    System.out.println("error=unknown");
                    code = 1;
                    break;
            }
        } catch (Throwable t) {
            Throwable c = t.getCause() != null ? t.getCause() : t;
            System.out.println("error=" + c.getClass().getSimpleName() + ":" + c.getMessage());
            code = 1;
        }
        System.exit(code);
    }

    /** paste <display> <base64> */
    private static int cmdPaste(String[] args) throws Exception {
        if (args.length < 3) { System.out.println("error=usage"); return 1; }
        int display = parseInt(args[1], -1);
        String text;
        try {
            text = new String(Base64.decode(args[2], Base64.DEFAULT), StandardCharsets.UTF_8);
        } catch (IllegalArgumentException e) {
            System.out.println("error=bad_base64");
            return 1;
        }
        return withUiAutomation(ua -> {
            AccessibilityNodeInfo node = waitFocusedInput(ua, display);
            if (node == null) { System.out.println("no_focus"); return 1; }
            CharSequence cur = node.isShowingHintText() || node.getText() == null ? "" : node.getText();
            int s = node.getTextSelectionStart(), e = node.getTextSelectionEnd();
            if (s < 0 || s > cur.length()) {
                s = e = cur.length();
            } else if (e < 0 || e > cur.length()) {
                e = s;
            } else if (s > e) {
                int t = s; s = e; e = t;
            }
            String next = cur.subSequence(0, s) + text + cur.subSequence(e, cur.length());
            Bundle a = new Bundle();
            a.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, next);
            boolean ok = node.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, a);
            if (ok) {
                Bundle sel = new Bundle();
                int caret = s + text.length();
                sel.putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, caret);
                sel.putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, caret);
                node.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, sel);
            }
            System.out.println(ok ? "ok" : "failed");
            return ok ? 0 : 1;
        });
    }

    /** paste-image <display> <name> */
    private static int cmdPasteImage(String[] args) throws Exception {
        if (args.length < 3) { System.out.println("error=usage"); return 1; }
        int display = parseInt(args[1], -1);
        String name = args[2];
        Bundle res = callProvider("take_image", name, null);
        String st = res == null ? null : res.getString("status");
        if ("locked".equals(st)) { System.out.println("locked"); return 3; }
        if (!"ok".equals(st)) { System.out.println("failed"); return 1; }
        String uriStr = res.getString("uri");
        if (uriStr == null) { System.out.println("failed"); return 1; }

        return withUiAutomation(ua -> {
            AccessibilityNodeInfo node = waitFocusedInput(ua, display);
            if (node == null) { System.out.println("no_focus"); return 1; }
            ClipData clip = new ClipData(
                    new ClipDescription("image", new String[]{"image/png"}),
                    new ClipData.Item(Uri.parse(uriStr)));
            setPrimaryClip(clip);
            boolean ok = node.performAction(AccessibilityNodeInfo.ACTION_PASTE);
            System.out.println(ok ? "ok" : "failed");
            return ok ? 0 : 1;
        });
    }

    /** open-notice <id> <display> */
    private static int cmdOpenNotice(String[] args) throws Exception {
        if (args.length < 3) { System.out.println("error=usage"); return 1; }
        int id = parseInt(args[1], 0);
        int display = parseInt(args[2], -1);
        Bundle req = new Bundle();
        req.putInt("id", id);
        req.putInt("display", display);
        Bundle res = callProvider("take_notice", null, req);
        String st = res == null ? "error=provider" : res.getString("status");
        if (!"ok".equals(st)) {
            System.out.println(st != null ? st : "error=unknown");
            return 1;
        }
        //noinspection deprecation Android 13 未満でも動く汎用版
        PendingIntent pi = res.getParcelable("pi");
        int targetDisplay = res.getInt("display", -1);
        boolean autoCancel = res.getBoolean("autoCancel", false);
        String key = res.getString("key");
        if (pi == null || targetDisplay < 0) {
            System.out.println("error=bad_bundle");
            return 1;
        }
        ActivityOptions o = buildNoticeActivityOptions(targetDisplay);
        int sendRes;
        try {
            sendRes = sendPendingIntent(pi, o.toBundle());
        } catch (PendingIntent.CanceledException e) {
            System.out.println("error=canceled");
            return 1;
        }
        if (!isSendIntentSuccess(sendRes)) {
            System.out.println("error=start_failed:" + sendRes);
            return 1;
        }
        if (autoCancel && key != null) {
            try { callProvider("cancel_notice", key, null); } catch (Throwable ignored) {}
        }
        System.out.println("ok");
        return 0;
    }

    /** SDK 版に応じた PendingIntent の BAL（背景起動）モード。Android 13 以下は指定不要（-1） */
    static int balStartModeForSdk(int sdkInt) {
        if (sdkInt >= 36) return MODE_BACKGROUND_ACTIVITY_START_ALLOW_ALWAYS;
        if (sdkInt >= 34) return MODE_BACKGROUND_ACTIVITY_START_ALLOWED;
        return -1;
    }

    /** Android 14・15（API 34・35）は com.android.shell の権限で背景起動を許可する @hide 指定が必要 */
    static boolean needsBalAllowedByPermission(int sdkInt) {
        return sdkInt >= 34 && sdkInt < 36;
    }

    /**
     * IActivityManager.sendIntentSender の結果コードが成功か。
     * 負数は CanceledException 等、100 以上は START_SWITCHES_CANCELED (100) や START_ABORTED (102) などの起動失敗。
     * ただし Android 11〜16 では BAL ブロック時の 102 が 0（START_SUCCESS）に置き換えられて返るため、
     * この判定だけでは BAL ブロックを検出できない場合がある（Android 17 は設定により 102 を返す）。
     */
    static boolean isSendIntentSuccess(int resultCode) {
        return resultCode >= 0 && resultCode < START_FAILURE_THRESHOLD;
    }

    @android.annotation.SuppressLint("WrongConstant")
    private static ActivityOptions buildNoticeActivityOptions(int targetDisplay) {
        ActivityOptions o = ActivityOptions.makeBasic().setLaunchDisplayId(targetDisplay);
        if (Build.VERSION.SDK_INT >= 34) {
            int mode = balStartModeForSdk(Build.VERSION.SDK_INT);
            if (mode >= 0) {
                o.setPendingIntentBackgroundActivityStartMode(mode);
            }
            if (needsBalAllowedByPermission(Build.VERSION.SDK_INT)) {
                enableBalAllowedByPermission(o);
            }
        }
        return o;
    }

    /**
     * Android 14・15 では ActivityOptions/ComponentOptions の @hide API である
     * setPendingIntentBackgroundActivityLaunchAllowedByPermission(true) を呼ばないと、
     * 通知元アプリが隠れているときに com.android.shell でも BAL でブロックされる。
     */
    private static void enableBalAllowedByPermission(ActivityOptions o) {
        try {
            Method m = findMethod(o.getClass(), "setPendingIntentBackgroundActivityLaunchAllowedByPermission", boolean.class);
            if (m != null) {
                m.setAccessible(true);
                m.invoke(o, true);
            }
        } catch (Throwable ignored) {
            // メソッドが無い端末でも続行する（結果コード 100 以上が返れば失敗扱い）
        }
    }

    private static Method findMethod(Class<?> cls, String name, Class<?>... params) {
        try {
            return cls.getMethod(name, params);
        } catch (NoSuchMethodException e) {
            for (Class<?> c = cls; c != null; c = c.getSuperclass()) {
                try {
                    return c.getDeclaredMethod(name, params);
                } catch (NoSuchMethodException ignored) { }
            }
            return null;
        }
    }

    /**
     * PendingIntent を IActivityManager.sendIntentSender で直接送信し、結果コードを返す。
     * Android 14 以降の PendingIntent.send() は ActivityThread.currentActivityThread().getApplicationThread() を
     * null チェックなしで呼ぶため、app_process（ActivityThread なし）では必ず NullPointerException になる。
     * IActivityManager.sendIntentSender を直接呼ぶことで、Android 11〜13（8 引数）と 14 以降（9 引数、先頭に
     * IApplicationThread）の両方で ActivityThread なしのまま送信でき、100 以上の結果コードが返った場合も取得できる
     * （なお Android 11〜16 では BAL ブロック時の 102 はシステム側で 0 に置き換えられて返る）。
     */
    private static int sendPendingIntent(PendingIntent pi, Bundle options) throws Exception {
        Object target = invokeHiddenNoArg(pi, "getTarget");
        Object allowlistToken = null;
        try {
            allowlistToken = invokeHiddenNoArg(pi, "getWhitelistToken");
        } catch (NoSuchMethodException ignored) {
            // 将来の Android でメソッド名が変わった場合もトークンなしで続行する
        }
        Object iam = Class.forName("android.app.IActivityManager$Stub")
                .getDeclaredMethod("asInterface", IBinder.class)
                .invoke(null, getService("activity"));
        for (Method m : iam.getClass().getMethods()) {
            if (!"sendIntentSender".equals(m.getName())) continue;
            Class<?>[] p = m.getParameterTypes();
            if (p.length == 9
                    && "android.app.IApplicationThread".equals(p[0].getName())
                    && "android.content.IIntentSender".equals(p[1].getName())) {
                // Android 14+ (API 34+): (IApplicationThread caller, IIntentSender target, IBinder allowlistToken,
                //   int code, Intent intent, String resolvedType, IIntentReceiver finishedReceiver,
                //   String requiredPermission, Bundle options)
                int res = (Integer) m.invoke(iam, null, target, allowlistToken, 0, null, null, null, null, options);
                if (res < 0) throw new PendingIntent.CanceledException();
                return res;
            }
            if (p.length == 8
                    && "android.content.IIntentSender".equals(p[0].getName())) {
                // Android 11-13 (API 30-33): (IIntentSender target, IBinder whitelistToken,
                //   int code, Intent intent, String resolvedType, IIntentReceiver finishedReceiver,
                //   String requiredPermission, Bundle options)
                int res = (Integer) m.invoke(iam, target, allowlistToken, 0, null, null, null, null, options);
                if (res < 0) throw new PendingIntent.CanceledException();
                return res;
            }
        }
        // 未知のシグネチャだった場合（Android 13 以前など）は従来の PendingIntent.send へフォールバック
        pi.send(null, 0, null, null, null, null, options);
        return 0;
    }

    private static Object invokeHiddenNoArg(Object obj, String methodName) throws Exception {
        try {
            return obj.getClass().getMethod(methodName).invoke(obj);
        } catch (NoSuchMethodException e) {
            Method m = obj.getClass().getDeclaredMethod(methodName);
            m.setAccessible(true);
            return m.invoke(obj);
        }
    }

    private interface UiAction {
        int run(UiAutomation ua) throws Exception;
    }

    private static int withUiAutomation(UiAction action) throws Exception {
        if (Looper.getMainLooper() == null) Looper.prepareMainLooper();
        HandlerThread ht = new HandlerThread("dw-uiauto");
        ht.start();
        UiAutomation ua = null;
        try {
            Class<?> connCls = Class.forName("android.app.UiAutomationConnection");
            Object conn = connCls.getDeclaredConstructor().newInstance();
            Class<?> iConnCls = Class.forName("android.app.IUiAutomationConnection");
            Constructor<UiAutomation> ctor = UiAutomation.class.getDeclaredConstructor(Looper.class, iConnCls);
            ctor.setAccessible(true);
            ua = ctor.newInstance(ht.getLooper(), conn);

            Method connect = UiAutomation.class.getDeclaredMethod("connect", int.class);
            connect.setAccessible(true);
            connect.invoke(ua, UiAutomation.FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES);

            AccessibilityServiceInfo info = ua.getServiceInfo();
            if (info != null) {
                info.flags |= AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS;
                ua.setServiceInfo(info);
            }
            return action.run(ua);
        } finally {
            if (ua != null) {
                try {
                    Method disconnect = UiAutomation.class.getDeclaredMethod("disconnect");
                    disconnect.setAccessible(true);
                    disconnect.invoke(ua);
                } catch (Throwable ignored) {}
            }
            ht.quitSafely();
        }
    }

    private static AccessibilityNodeInfo waitFocusedInput(UiAutomation ua, int display) {
        return retryUntil(() -> focusedInput(ua, display),
                FOCUS_RETRY_TIMEOUT_MS, FOCUS_RETRY_INTERVAL_MS,
                SystemClock::uptimeMillis, SystemClock::sleep);
    }

    /** probe が非 null を返すまで、最大 timeoutMs のあいだ intervalMs 間隔で再試行する */
    static <T> T retryUntil(Supplier<T> probe, long timeoutMs, long intervalMs,
                            LongSupplier nowMs, LongConsumer sleepMs) {
        long deadline = nowMs.getAsLong() + timeoutMs;
        while (true) {
            T hit = probe.get();
            if (hit != null) return hit;
            long remaining = deadline - nowMs.getAsLong();
            if (remaining <= 0) return null;
            sleepMs.accept(Math.min(intervalMs, remaining));
        }
    }

    /** InputService.focusedInput と同じ優先順位で入力欄を探す。display >= 0 なら指定ディスプレイ（0 = 本体ミラーリング）のみを見る */
    private static AccessibilityNodeInfo focusedInput(UiAutomation ua, int display) {
        SparseArray<List<AccessibilityWindowInfo>> all = ua.getWindowsOnAllDisplays();
        if (all == null) return null;
        if (display >= 0) {
            List<AccessibilityWindowInfo> ws = all.get(display);
            if (ws != null) for (AccessibilityWindowInfo w : ws) {
                if (w == null) continue;
                AccessibilityNodeInfo root = w.getRoot();
                AccessibilityNodeInfo f = root == null ? null : root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
                if (f != null && f.isEditable()) return f;
            }
            return null;
        }
        AccessibilityNodeInfo fallback = null;
        for (int i = 0; i < all.size(); i++) {
            int displayId = all.keyAt(i);
            List<AccessibilityWindowInfo> ws = all.valueAt(i);
            if (ws == null) continue;
            for (AccessibilityWindowInfo w : ws) {
                if (w == null) continue;
                AccessibilityNodeInfo root = w.getRoot();
                AccessibilityNodeInfo f = root == null ? null : root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
                if (f == null || !f.isEditable()) continue;
                if (displayId != Display.DEFAULT_DISPLAY) return f;
                if (fallback == null) fallback = f;
            }
        }
        return fallback;
    }

    private static IBinder getService(String name) throws Exception {
        Class<?> sm = Class.forName("android.os.ServiceManager");
        return (IBinder) sm.getDeclaredMethod("getService", String.class).invoke(null, name);
    }

    /** ImageProvider.call(...) を Binder 経由で呼ぶ（Android 11〜17 対応） */
    private static Bundle callProvider(String method, String arg, Bundle extras) throws Exception {
        Object iam = Class.forName("android.app.IActivityManager$Stub")
                .getDeclaredMethod("asInterface", IBinder.class)
                .invoke(null, getService("activity"));
        IBinder token = new Binder();
        Object holder = iam.getClass()
                .getMethod("getContentProviderExternal", String.class, int.class, IBinder.class, String.class)
                .invoke(iam, ImageProvider.AUTHORITY, 0, token, "*cmd*");
        if (holder == null) return null;
        try {
            Object provider = holder.getClass().getField("provider").get(holder);
            if (provider == null) return null;
            if (Build.VERSION.SDK_INT >= 31) {
                AttributionSource src = new AttributionSource.Builder(SHELL_UID).setPackageName(SHELL_PKG).build();
                Method call = provider.getClass().getMethod("call",
                        AttributionSource.class, String.class, String.class, String.class, Bundle.class);
                return (Bundle) call.invoke(provider, src, ImageProvider.AUTHORITY, method, arg, extras);
            }
            // Android 11 (API 30)
            try {
                Method call = provider.getClass().getMethod("call",
                        String.class, String.class, String.class, String.class, String.class, Bundle.class);
                return (Bundle) call.invoke(provider, SHELL_PKG, null, ImageProvider.AUTHORITY, method, arg, extras);
            } catch (NoSuchMethodException e) {
                Method call = provider.getClass().getMethod("call",
                        String.class, String.class, String.class, String.class, Bundle.class);
                return (Bundle) call.invoke(provider, SHELL_PKG, ImageProvider.AUTHORITY, method, arg, extras);
            }
        } finally {
            try {
                iam.getClass().getMethod("removeContentProviderExternalAsUser", String.class, IBinder.class, int.class)
                        .invoke(iam, ImageProvider.AUTHORITY, token, 0);
            } catch (Throwable ignored) {
                try {
                    iam.getClass().getMethod("removeContentProviderExternal", String.class, IBinder.class)
                            .invoke(iam, ImageProvider.AUTHORITY, token);
                } catch (Throwable ignored2) {}
            }
        }
    }

    /** IClipboard.setPrimaryClip を呼ぶ（Android 11〜17 の引数差異を吸収） */
    private static void setPrimaryClip(ClipData clip) throws Exception {
        Object icb = Class.forName("android.content.IClipboard$Stub")
                .getDeclaredMethod("asInterface", IBinder.class)
                .invoke(null, getService("clipboard"));
        for (Method m : icb.getClass().getMethods()) {
            if (!"setPrimaryClip".equals(m.getName())) continue;
            Class<?>[] p = m.getParameterTypes();
            if (p.length == 5 && p[0] == ClipData.class) {
                // Android 14+ (API 34+): (ClipData, callingPkg, attributionTag, userId, deviceId)
                m.invoke(icb, clip, SHELL_PKG, null, 0, 0);
                return;
            }
            if (p.length == 4 && p[0] == ClipData.class) {
                // 一部の Android 12-13 / メーカー独自版: (ClipData, callingPkg, attributionTag, userId)
                m.invoke(icb, clip, SHELL_PKG, null, 0);
                return;
            }
            if (p.length == 3 && p[0] == ClipData.class) {
                // Android 11-13 (API 30-33, AOSP): (ClipData, callingPkg, userId)
                m.invoke(icb, clip, SHELL_PKG, 0);
                return;
            }
        }
        throw new NoSuchMethodException("IClipboard.setPrimaryClip");
    }

    private static int parseInt(String s, int fallback) {
        try { return Integer.parseInt(s); } catch (NumberFormatException e) { return fallback; }
    }
}
