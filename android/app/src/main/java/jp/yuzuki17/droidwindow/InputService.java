package jp.yuzuki17.droidwindow;

import android.accessibilityservice.AccessibilityService;
import android.app.AlarmManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.graphics.Color;
import android.net.Uri;
import android.graphics.PixelFormat;
import android.hardware.display.DisplayManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.Log;
import android.util.SparseArray;
import android.view.Display;
import android.view.View;
import android.view.WindowManager;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;
import android.view.accessibility.AccessibilityWindowInfo;

import java.util.List;

/**
 * PC からのテキストを、入力中の欄へ直接書き込むユーザー補助サービス。
 * ロック中は Android がアプリのクリップボード読み取りを止めるため Ctrl+V では貼れない（実測）。
 * クリップボードを経由せず ACTION_SET_TEXT で書き込むので、ロック中でも日本語を含めて貼れる。
 * イベントは購読しない（PasteReceiver から呼ばれたときだけ動く）。
 */
public final class InputService extends AccessibilityService {
    private static volatile InputService instance;

    static InputService get() { return instance; }

    @Override protected void onServiceConnected() {
        instance = this;
        startWatchdog();
        // 同一プロセスなので KeepAwakeService へ直接知らせる（bind された瞬間に覆いを掛け、
        // フォールバックの WakeLock を掴んでいたら解放する）
        KeepAwakeService k = KeepAwakeService.get();
        if (k != null) k.onA11yBound();
    }

    @Override public boolean onUnbind(Intent intent) {
        stopWatchdog();
        setBlank(false);
        instance = null;
        return super.onUnbind(intent);
    }

    @Override public void onDestroy() {
        stopWatchdog();
        setBlank(false);
        instance = null;
        super.onDestroy();
    }

    // ---- フェイルセーフ ----
    // 通常は KeepAwakeService がセッション終了時に A11yToggle でオフにするが、そちらが onDestroy を
    // 経ずに死んだ場合にオンのまま残ると、スマホ単体で決済アプリが使えなくなる。
    // scrcpy の仮想ディスプレイが無い状態が続いたら、自分でもオフにする。
    // 猶予 5 分：仮想ディスプレイは再接続や回転で作り直されることがあり、短いとオン・オフがばたつく
    // （bind の遅れと PayPay 側のチェックに引っかかる）。
    // 不在の記録と判定はイベント駆動にする。Handler.postDelayed は uptimeMillis 基準でディープスリープ中は
    // 時計が止まるため、何時間も寝たあとに起きてから新たな 5 分を待つことになってしまう。
    // DisplayListener で不在の開始時刻（elapsedRealtime）を打ち、判定はディスプレイ変化・画面点灯・
    // ELAPSED_REALTIME のアラームで行う。
    private static final long FAILSAFE_MS = 5 * 60 * 1000;
    private static final String ACTION_FAILSAFE = "jp.yuzuki17.droidwindow.A11Y_FAILSAFE";
    private final Handler watchdog = new Handler(Looper.getMainLooper());
    private DisplayManager displayManager;
    private AlarmManager alarmManager;
    private PendingIntent failsafeIntent;
    private boolean receiverRegistered;
    private long displayAbsentSince;

    private final DisplayManager.DisplayListener displayListener = new DisplayManager.DisplayListener() {
        @Override public void onDisplayAdded(int displayId) { onDisplaySetChanged(); }
        @Override public void onDisplayRemoved(int displayId) { onDisplaySetChanged(); }
        @Override public void onDisplayChanged(int displayId) {}
    };

    private final BroadcastReceiver eventReceiver = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) {
            evaluateFailsafe(); // 画面点灯とフェイルセーフアラームの両方で判定する
        }
    };

    /** セッション開始時に KeepAwakeService から呼ばれる。不在タイマーを数え直す（開始直後の誤発防止）。
     *  watchdog が止まっていたら（turnSelfOff 後の再セッション等）リスナーごと立て直す */
    static void resetWatchdog() {
        InputService s = instance;
        if (s != null) s.startWatchdog();
    }

    private void resetAbsenceTimer() {
        cancelFailsafeAlarm();
        displayAbsentSince = scrcpyDisplayExists() ? 0 : SystemClock.elapsedRealtime();
        if (displayAbsentSince != 0) scheduleFailsafeAlarm();
    }

    private void startWatchdog() {
        if (displayManager == null) {
            displayManager = getSystemService(DisplayManager.class);
            if (displayManager != null) displayManager.registerDisplayListener(displayListener, watchdog);
            alarmManager = getSystemService(AlarmManager.class);
        }
        if (!receiverRegistered) {
            IntentFilter f = new IntentFilter(Intent.ACTION_SCREEN_ON);
            f.addAction(ACTION_FAILSAFE);
            // カスタムアクションを含むフィルターは、targetSdk 34 では公開範囲の明示が必須
            // （2 引数版だと Android 14 以降で SecurityException になる）
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                registerReceiver(eventReceiver, f, Context.RECEIVER_NOT_EXPORTED);
            } else {
                registerReceiver(eventReceiver, f);
            }
            receiverRegistered = true;
        }
        resetAbsenceTimer();
    }

    private void stopWatchdog() {
        cancelFailsafeAlarm();
        if (displayManager != null) {
            displayManager.unregisterDisplayListener(displayListener);
            displayManager = null;
        }
        if (receiverRegistered) {
            receiverRegistered = false;
            try { unregisterReceiver(eventReceiver); } catch (IllegalArgumentException ignored) {}
        }
        displayAbsentSince = 0;
    }

    private void onDisplaySetChanged() {
        if (scrcpyDisplayExists()) {
            displayAbsentSince = 0;
            cancelFailsafeAlarm();
        } else if (displayAbsentSince == 0) {
            displayAbsentSince = SystemClock.elapsedRealtime();
            scheduleFailsafeAlarm();
        } else {
            evaluateFailsafe();
        }
    }

    private void evaluateFailsafe() {
        if (displayAbsentSince == 0) return;
        if (scrcpyDisplayExists()) {
            displayAbsentSince = 0;
            cancelFailsafeAlarm();
            return;
        }
        long absentFor = SystemClock.elapsedRealtime() - displayAbsentSince;
        if (absentFor >= FAILSAFE_MS) {
            turnSelfOff();
        } else {
            // ワンショットのアラームが猶予より早く届いた場合は、残り時間で張り直す
            scheduleFailsafeAlarm(FAILSAFE_MS - absentFor);
        }
    }

    private void turnSelfOff() {
        // 権限が無くてオフにできない場合でも、覆いが残ると画面が見えないので先に外す
        setBlank(false);
        if (A11yToggle.setEnabled(this, false)) {
            Log.i(Restorer.TAG, "a11y watchdog: no scrcpy display, turned self off");
            // リスナーやレシーバーの後片付けは onUnbind/onDestroy に任せる。ここで止めてしまうと、
            // オフが反映される前に resetWatchdog が来ても立て直せず watchdog が死んだままになる
            cancelFailsafeAlarm();
        } else {
            // オフにできなかった（権限なし等）。「オフにした」とは言わず、間隔を空けて再挑戦する
            Log.w(Restorer.TAG, "a11y watchdog: no scrcpy display, but could not turn self off"
                    + " (WRITE_SECURE_SETTINGS=" + Restorer.hasPermission(this) + "), will retry");
            displayAbsentSince = SystemClock.elapsedRealtime();
            scheduleFailsafeAlarm();
        }
    }

    private void scheduleFailsafeAlarm() {
        scheduleFailsafeAlarm(FAILSAFE_MS);
    }

    private void scheduleFailsafeAlarm(long delayMs) {
        if (alarmManager == null) return;
        if (failsafeIntent == null) {
            Intent i = new Intent(ACTION_FAILSAFE).setPackage(getPackageName());
            failsafeIntent = PendingIntent.getBroadcast(this, 0, i,
                    PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        }
        // ELAPSED_REALTIME_WAKEUP で端末を起こしてでも判定する（非 WAKEUP だとディープスリープ中は
        // 届かず、起床後に新たな猶予を待つことになる）。setAndAllowWhileIdle は Doze 中も届き、
        // 不正確なアラームなので SCHEDULE_EXACT_ALARM 権限は要らない
        alarmManager.setAndAllowWhileIdle(AlarmManager.ELAPSED_REALTIME_WAKEUP,
                SystemClock.elapsedRealtime() + delayMs, failsafeIntent);
    }

    private void cancelFailsafeAlarm() {
        if (alarmManager != null && failsafeIntent != null) alarmManager.cancel(failsafeIntent);
    }

    private boolean scrcpyDisplayExists() {
        DisplayManager dm = getSystemService(DisplayManager.class);
        if (dm == null) return false;
        for (Display d : dm.getDisplays()) {
            if ("scrcpy".equals(d.getName())) return true;
        }
        return false;
    }

    private View blank;

    boolean isBlank() { return blank != null; }

    /**
     * スマホ本体の画面に真っ黒な覆いを掛ける / 外す（「消えて見える」状態）。
     * PC で使っている間に本当にスリープすると仮想ディスプレイも止まる（電源グループが 1 つしかない。Android 17 で実測）ので、
     * スマホは起こしたまま黒で覆う。ユーザー補助の重ね表示はロック画面より上に出せ、追加の権限も要らない。
     * KEEP_SCREEN_ON で覆っている間はタイムアウトしない。輝度は最低にし、タッチは覆いが受け止める。
     */
    void setBlank(boolean on) {
        WindowManager wm = getSystemService(WindowManager.class);
        if (wm == null) return;
        if (on && blank == null) {
            View v = new View(this);
            v.setBackgroundColor(Color.BLACK);
            WindowManager.LayoutParams lp = new WindowManager.LayoutParams(
                    WindowManager.LayoutParams.MATCH_PARENT, WindowManager.LayoutParams.MATCH_PARENT,
                    WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
                    WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON
                            | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN
                            | WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
                    PixelFormat.OPAQUE);
            lp.screenBrightness = 0f;
            lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS;
            v.setSystemUiVisibility(View.SYSTEM_UI_FLAG_FULLSCREEN | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                    | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY);
            wm.addView(v, lp);
            blank = v;
            Log.i(Restorer.TAG, "blank: on");
        } else if (!on && blank != null) {
            View v = blank;
            blank = null;
            try {
                wm.removeView(v);
            } catch (IllegalArgumentException e) {
                // 既に外れていた（サービス終了と競合した）場合はそのままにする
                Log.w(Restorer.TAG, "blank: removeView failed", e);
            }
            Log.i(Restorer.TAG, "blank: off");
        }
    }
    @Override public void onAccessibilityEvent(AccessibilityEvent e) {}
    @Override public void onInterrupt() {}

    /** 入力フォーカスのある欄のカーソル位置に text を挿入する。PC の仮想ディスプレイ側を優先 */
    boolean insert(String text, int display) {
        AccessibilityNodeInfo node = focusedInput(display);
        if (node == null) { Log.w(Restorer.TAG, "paste: no focused input"); return false; }
        CharSequence cur = node.isShowingHintText() || node.getText() == null ? "" : node.getText();
        int s = node.getTextSelectionStart(), e = node.getTextSelectionEnd();
        if (s < 0 || s > cur.length()) s = cur.length();
        if (e < s || e > cur.length()) e = s;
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
        Log.i(Restorer.TAG, "paste: " + (ok ? "ok" : "failed") + " (" + text.length() + " chars)");
        return ok;
    }

    /**
     * 画像を貼る。入力欄に「画像」は書き込めないので、画像の URI をクリップボードに入れてから
     * 入力欄に貼り付け（ACTION_PASTE）をさせる。画像を受け付けるかどうかは貼り付け先のアプリしだい
     */
    boolean pasteImage(Uri uri, int display) {
        AccessibilityNodeInfo node = focusedInput(display);
        if (node == null) { Log.w(Restorer.TAG, "paste image: no focused input"); return false; }
        getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newUri(getContentResolver(), "image", uri));
        boolean ok = node.performAction(AccessibilityNodeInfo.ACTION_PASTE);
        Log.i(Restorer.TAG, "paste image: " + (ok ? "ok" : "failed"));
        return ok;
    }

    /**
     * 入力欄を探す。display（PC が今使っているウィンドウの仮想ディスプレイ。0.9.17 以降の PC が渡す）があればそこを優先する。
     * 渡されなければ（古い PC）仮想ディスプレイのどれか、無ければ本体の画面
     */
    private AccessibilityNodeInfo focusedInput(int display) {
        if (display > 0) {
            List<AccessibilityWindowInfo> ws = getWindowsOnAllDisplays().get(display);
            if (ws != null) for (AccessibilityWindowInfo w : ws) {
                AccessibilityNodeInfo root = w.getRoot();
                AccessibilityNodeInfo f = root == null ? null : root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
                if (f != null && f.isEditable()) return f;
            }
            // 指定した画面に入力欄が無ければ、ほかの PC・ほかのウィンドウに貼らない
            return null;
        }
        AccessibilityNodeInfo fallback = null;
        SparseArray<List<AccessibilityWindowInfo>> all = getWindowsOnAllDisplays();
        for (int i = 0; i < all.size(); i++) {
            int displayId = all.keyAt(i);
            for (AccessibilityWindowInfo w : all.valueAt(i)) {
                AccessibilityNodeInfo root = w.getRoot();
                AccessibilityNodeInfo f = root == null ? null : root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
                if (f == null || !f.isEditable()) continue;
                if (displayId != Display.DEFAULT_DISPLAY) return f;
                if (fallback == null) fallback = f;
            }
        }
        return fallback;
    }
}
