package jp.gonzaresu.scrcpyhelper;

import android.accessibilityservice.AccessibilityService;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.graphics.Color;
import android.net.Uri;
import android.graphics.PixelFormat;
import android.os.Bundle;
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

    @Override protected void onServiceConnected() { instance = this; }
    @Override public void onDestroy() { setBlank(false); instance = null; super.onDestroy(); }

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
            wm.removeView(blank);
            blank = null;
            Log.i(Restorer.TAG, "blank: off");
        }
    }
    @Override public void onAccessibilityEvent(AccessibilityEvent e) {}
    @Override public void onInterrupt() {}

    /** 入力フォーカスのある欄のカーソル位置に text を挿入する。PC の仮想ディスプレイ側を優先 */
    boolean insert(String text) {
        AccessibilityNodeInfo node = focusedInput();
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
    boolean pasteImage(Uri uri) {
        AccessibilityNodeInfo node = focusedInput();
        if (node == null) { Log.w(Restorer.TAG, "paste image: no focused input"); return false; }
        getSystemService(ClipboardManager.class).setPrimaryClip(ClipData.newUri(getContentResolver(), "image", uri));
        boolean ok = node.performAction(AccessibilityNodeInfo.ACTION_PASTE);
        Log.i(Restorer.TAG, "paste image: " + (ok ? "ok" : "failed"));
        return ok;
    }

    private AccessibilityNodeInfo focusedInput() {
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
