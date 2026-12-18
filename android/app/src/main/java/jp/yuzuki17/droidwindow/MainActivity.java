package jp.yuzuki17.droidwindow;

import android.app.Activity;
import android.app.NotificationManager;
import android.content.ActivityNotFoundException;
import android.content.ComponentName;
import android.content.Intent;
import android.content.res.ColorStateList;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.RippleDrawable;
import android.view.Gravity;
import android.view.View;
import android.widget.ImageView;
import android.graphics.drawable.GradientDrawable;
import android.hardware.display.DisplayManager;
import android.os.Bundle;
import android.provider.Settings;
import android.text.format.DateFormat;
import android.view.Display;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;

import java.util.Set;

/**
 * 状態表示・ON/OFF・信頼する Wi-Fi の管理だけの画面。レイアウト XML も持たない。
 * 上から「PC で使用中か」のカード → チェックリスト → つなぎかた → 設定を開くボタン → 既存の Wi-Fi 設定 → 詳細。
 * 「使用中」は KeepAwakeService が動いている（同一プロセスの instance）か、scrcpy の仮想ディスプレイがあるかで判定する。
 * どちらも PC で窓を開いている間だけ成り立つ。窓が無くても、この画面を開いている間は 5 秒ごとに PC のトレイへ
 * 通り道（Channel）で HELLO を送り、返事があれば「PC とつながっています」と出す（待機中は何も送らない）。
 * 0.9.4〜0.9.5 の PC が 15 秒ごとに送ってくる PING（InfoReceiver）が 60 秒以内のときも、つながっているとみなす。
 */
public final class MainActivity extends Activity {
    /** Android 12 まで: 選んだ表示言語にする（Lang） */
    @Override protected void attachBaseContext(android.content.Context base) { super.attachBaseContext(Lang.wrap(base)); }

    private LinearLayout card;
    private View cardDot;
    private TextView cardTitle;
    private TextView cardSub;
    private LinearLayout checklist;
    private TextView status;
    private Switch toggle;
    private Button trustButton;
    private LinearLayout trustedList;
    private float dp;

    private int dp(float v) { return (int) (v * dp + 0.5f); }

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        dp = getResources().getDisplayMetrics().density;
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(dp(16), dp(8), dp(16), dp(24));

        String vn = "?";
        try { vn = getPackageManager().getPackageInfo(getPackageName(), 0).versionName; } catch (Exception ignored) { }

        // ヘッダー（ActionBar の代わり）
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.setPadding(dp(4), dp(12), dp(4), dp(16));
        ImageView icon = new ImageView(this);
        icon.setImageResource(R.mipmap.ic_launcher);
        icon.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        header.addView(icon, new LinearLayout.LayoutParams(dp(40), dp(40)));
        TextView title = new TextView(this);
        title.setText(R.string.app_name);
        title.setTextSize(22);
        title.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        title.setTextColor(getColor(R.color.text));
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(0, -2, 1);
        tlp.leftMargin = dp(12);
        header.addView(title, tlp);
        TextView verChip = new TextView(this);
        verChip.setText(getString(R.string.version_chip, vn));
        verChip.setTextSize(12);
        verChip.setTextColor(getColor(R.color.muted));
        verChip.setPadding(dp(10), dp(4), dp(10), dp(4));
        verChip.setBackground(rounded(getColor(R.color.raised), 999, 0));
        header.addView(verChip);
        root.addView(header);

        // 状態カード
        card = new LinearLayout(this);
        card.setOrientation(LinearLayout.HORIZONTAL);
        card.setGravity(Gravity.CENTER_VERTICAL);
        card.setPadding(dp(20), dp(20), dp(20), dp(20));
        cardDot = new View(this);
        card.addView(cardDot, new LinearLayout.LayoutParams(dp(12), dp(12)));
        LinearLayout cardText = new LinearLayout(this);
        cardText.setOrientation(LinearLayout.VERTICAL);
        cardTitle = new TextView(this);
        cardTitle.setTextSize(20);
        cardTitle.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        cardSub = new TextView(this);
        cardSub.setTextSize(14);
        cardSub.setPadding(0, dp(4), 0, 0);
        cardText.addView(cardTitle);
        cardText.addView(cardSub);
        LinearLayout.LayoutParams ctl = new LinearLayout.LayoutParams(0, -2, 1);
        ctl.leftMargin = dp(16);
        card.addView(cardText, ctl);
        root.addView(card);

        root.addView(heading(R.string.check_head));
        checklist = surfaceCard();
        root.addView(checklist);

        root.addView(heading(R.string.steps_head));
        LinearLayout steps = surfaceCard();
        steps.setPadding(dp(16), dp(8), dp(16), dp(16));
        int n = 0;
        for (String line : getString(R.string.steps).split("\n")) {
            line = line.trim();
            if (line.isEmpty()) continue;
            n++;
            String t = line.replaceFirst("^\\d+\\.\\s*", "");
            steps.addView(stepRow(n, t));
        }
        LinearLayout btns = new LinearLayout(this);
        btns.setOrientation(LinearLayout.VERTICAL);
        btns.setPadding(0, dp(8), 0, 0);
        Button dev = button(R.string.btn_dev_settings, true);
        dev.setOnClickListener(v -> open(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS));
        btns.addView(dev, fullWidth(dp(8)));
        // PC の QR コードを読み取る画面（ワイヤレス デバッグ）へ。その画面は外から直接は開けないので、
        // 開発者向けオプションをワイヤレス デバッグの項目を目立たせて開く
        Button adbWifi = button(R.string.btn_wireless_debugging, false);
        adbWifi.setOnClickListener(v -> {
            try {
                startActivity(new Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS)
                        .putExtra(":settings:fragment_args_key", "toggle_adb_wireless"));
            } catch (ActivityNotFoundException e) {
                open(Settings.ACTION_SETTINGS);
            }
        });
        btns.addView(adbWifi, fullWidth(dp(8)));
        Button wifi = button(R.string.btn_wifi_settings, false);
        wifi.setOnClickListener(v -> open(Settings.ACTION_WIFI_SETTINGS));
        btns.addView(wifi, fullWidth(dp(8)));
        steps.addView(btns);
        root.addView(steps);

        root.addView(heading(R.string.settings_head));
        LinearLayout wcard = surfaceCard();
        wcard.setPadding(dp(16), dp(8), dp(16), dp(16));
        toggle = new Switch(this);
        toggle.setText(R.string.main_toggle);
        toggle.setTextSize(15);
        toggle.setTextColor(getColor(R.color.text));
        toggle.setPadding(0, dp(8), 0, dp(8));
        toggle.setSwitchPadding(dp(16));
        int[][] st = { { android.R.attr.state_checked }, { } };
        toggle.setThumbTintList(new ColorStateList(st, new int[] { getColor(R.color.primary), 0xFFB8BBC0 }));
        toggle.setTrackTintList(new ColorStateList(st, new int[] { 0x993DDA81, 0xFF3A3B40 }));
        toggle.setOnCheckedChangeListener((v, on) -> {
            if (syncingToggle) return; // refresh が表示を合わせただけ（利用者の操作ではない）
            Restorer.prefs(this).edit().putBoolean("enabled", on).apply();
            Restorer.registerNetworkTrigger(this);
            Restorer.syncWatch(this); // オフにしたら常駐も通知も止める
            refresh();
        });
        wcard.addView(toggle);

        trustButton = button(0, true);
        trustButton.setOnClickListener(v -> {
            String ssid = Restorer.currentNetwork(this);
            if (ssid == null) return;
            Restorer.setTrusted(this, ssid, !Restorer.trusted(this).contains(ssid));
            Restorer.apply(this, "manual");
            Restorer.syncWatch(this); // 信頼する Wi-Fi が無くなったら止め、できたら始める
            refresh();
        });
        wcard.addView(trustButton, fullWidth(dp(8)));

        TextView head = new TextView(this);
        head.setText(getString(R.string.main_trusted_head).trim());
        head.setTextSize(13);
        head.setTextColor(getColor(R.color.muted));
        head.setPadding(0, dp(16), 0, dp(4));
        wcard.addView(head);
        trustedList = new LinearLayout(this);
        trustedList.setOrientation(LinearLayout.VERTICAL);
        wcard.addView(trustedList);

        // 表示言語（見出しは、読めない言語になっていても探せるよう 3 つの言語で書く）
        TextView langHead = new TextView(this);
        langHead.setText(R.string.lang_head);
        langHead.setTextSize(13);
        langHead.setTextColor(getColor(R.color.muted));
        langHead.setPadding(0, dp(16), 0, dp(4));
        wcard.addView(langHead);
        String[] langs = { getString(R.string.lang_system), "日本語", "English", "简体中文" };
        Button lang = button(0, false);
        lang.setText(langs[Lang.current(this)]);
        lang.setOnClickListener(v -> new android.app.AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
                .setTitle(R.string.lang_head)
                .setSingleChoiceItems(langs, Lang.current(this), (d, which) -> {
                    d.dismiss();
                    if (which != Lang.current(this)) Lang.set(this, which);
                })
                .show());
        wcard.addView(lang, fullWidth(dp(4)));
        root.addView(wcard);

        root.addView(heading(R.string.details_head));
        LinearLayout dcard = surfaceCard();
        dcard.setPadding(dp(16), dp(16), dp(16), dp(16));
        TextView ver = body();
        ver.setText(getString(R.string.main_version, vn));
        dcard.addView(ver);
        status = body();
        status.setTextIsSelectable(true);
        status.setPadding(0, dp(12), 0, 0);
        dcard.addView(status);

        // PC 側だけ・スマホ側だけ入れた人向けの案内（URL は押すとブラウザで開く）
        TextView guide = body();
        // リンクは文を入れたあとで付ける（先に setText すると setAutoLinkMask が効かない）。
        // 文字の選択はできるようにしない（setTextIsSelectable がリンクを押す動きを上書きして、押しても開かなくなるため）
        guide.setText(getString(R.string.main_guide, "https://droidwindow.app/").trim());
        guide.setLinkTextColor(getColor(R.color.secondary));
        android.text.util.Linkify.addLinks(guide, android.text.util.Linkify.WEB_URLS);
        guide.setMovementMethod(android.text.method.LinkMovementMethod.getInstance());
        guide.setPadding(0, dp(12), 0, 0);
        dcard.addView(guide);
        root.addView(dcard);

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setClipToPadding(false);
        scroll.setBackgroundColor(getColor(R.color.bg));
        scroll.addView(root);
        // edge-to-edge（targetSdk 35 以上）でもバーと画面の切り欠き（横向きのカメラの穴など）に隠れないように
        scroll.setOnApplyWindowInsetsListener((v, ins) -> {
            android.graphics.Insets i = ins.getInsets(android.view.WindowInsets.Type.systemBars()
                    | android.view.WindowInsets.Type.displayCutout());
            v.setPadding(i.left, i.top, i.right, i.bottom);
            return ins;
        });
        setContentView(scroll);
    }

    private GradientDrawable rounded(int color, float radiusDp, int strokeColor) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(color);
        g.setCornerRadius(radiusDp * dp);
        if (strokeColor != 0) g.setStroke(dp(1), strokeColor);
        return g;
    }

    private LinearLayout surfaceCard() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setBackground(rounded(getColor(R.color.surface), 16, getColor(R.color.border)));
        return l;
    }

    private TextView body() {
        TextView t = new TextView(this);
        t.setTextSize(14);
        t.setTextColor(getColor(R.color.muted));
        t.setLineSpacing(dp(4), 1f);
        t.setIncludeFontPadding(true);
        return t;
    }

    private LinearLayout.LayoutParams fullWidth(int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(-1, dp(48));
        p.topMargin = top;
        return p;
    }

    private Button button(int text, boolean primary) {
        Button b = new Button(this);
        if (text != 0) b.setText(text);
        b.setAllCaps(false);
        b.setTextSize(15);
        b.setStateListAnimator(null);
        b.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        int[][] st = { { -android.R.attr.state_enabled }, { } };
        if (primary) {
            b.setTextColor(new ColorStateList(st, new int[] { getColor(R.color.muted), getColor(R.color.on_primary) }));
            GradientDrawable g = rounded(getColor(R.color.primary), 12, 0);
            g.setColor(new ColorStateList(st, new int[] { getColor(R.color.raised), getColor(R.color.primary) }));
            b.setBackground(new RippleDrawable(ColorStateList.valueOf(0x33000000), g, null));
        } else {
            b.setTextColor(getColor(R.color.text));
            b.setBackground(new RippleDrawable(ColorStateList.valueOf(0x22FFFFFF),
                    rounded(getColor(R.color.raised), 12, getColor(R.color.border)), null));
        }
        b.setPadding(dp(16), 0, dp(16), 0);
        return b;
    }

    private TextView heading(int text) {
        TextView h = new TextView(this);
        h.setText(text);
        h.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        h.setTextSize(13);
        h.setLetterSpacing(0.06f);
        h.setTextColor(getColor(R.color.muted));
        h.setPadding(dp(4), dp(24), dp(4), dp(8));
        return h;
    }

    private TextView circle(String s, int fill, int fg) {
        TextView c = new TextView(this);
        c.setText(s);
        c.setGravity(Gravity.CENTER);
        c.setTextSize(13);
        c.setTypeface(Typeface.DEFAULT_BOLD);
        c.setTextColor(fg);
        GradientDrawable g = new GradientDrawable();
        g.setShape(GradientDrawable.OVAL);
        g.setColor(fill);
        c.setBackground(g);
        return c;
    }

    private View stepRow(int n, String text) {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.HORIZONTAL);
        r.setPadding(0, dp(10), 0, dp(4));
        LinearLayout.LayoutParams cp = new LinearLayout.LayoutParams(dp(26), dp(26));
        r.addView(circle(String.valueOf(n), 0x2E7AA7FF, getColor(R.color.secondary)), cp);
        TextView t = body();
        t.setTextColor(getColor(R.color.text));
        t.setText(text);
        t.setPadding(0, 0, 0, dp(6));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, -2, 1);
        lp.leftMargin = dp(12);
        lp.topMargin = dp(2);
        r.addView(t, lp);
        return r;
    }

    private void open(String action) {
        try {
            startActivity(new Intent(action));
        } catch (ActivityNotFoundException e) {
            try {
                startActivity(new Intent(Settings.ACTION_SETTINGS));
            } catch (ActivityNotFoundException ignored) {
            }
        }
    }

    /** PC で窓を開いている間か。KeepAwakeService（PC が開始時に起動する）か scrcpy の仮想ディスプレイがあれば使用中 */
    private boolean inUse() {
        if (KeepAwakeService.get() != null) return true;
        for (Display d : getSystemService(DisplayManager.class).getDisplays()) {
            if ("scrcpy".equals(d.getName())) return true;
        }
        return false;
    }

    /** チェックリストの 1 行。ok なら緑の ✓、そうでなければ赤の ✗ */
    private void line(boolean ok, int label, String extra) {
        if (checklist.getChildCount() > 0) {
            View div = new View(this);
            div.setBackgroundColor(getColor(R.color.border));
            LinearLayout.LayoutParams dl = new LinearLayout.LayoutParams(-1, Math.max(1, dp(1)));
            dl.leftMargin = dp(56);
            checklist.addView(div, dl);
        }
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.HORIZONTAL);
        r.setGravity(Gravity.CENTER_VERTICAL);
        r.setPadding(dp(16), dp(12), dp(16), dp(12));
        // TalkBack では 1 行をまとめて「✓ ラベル 補足」と読む
        r.setFocusable(true);
        r.setContentDescription((ok ? "✓ " : "✗ ") + getString(label) + (extra != null ? "、" + extra : ""));
        int c = getColor(ok ? R.color.primary : R.color.error);
        r.addView(circle(ok ? "✓" : "✗", (c & 0x00FFFFFF) | 0x2E000000, c), new LinearLayout.LayoutParams(dp(26), dp(26)));
        LinearLayout tx = new LinearLayout(this);
        tx.setOrientation(LinearLayout.VERTICAL);
        TextView t = new TextView(this);
        t.setText(label);
        t.setTextSize(15);
        t.setTextColor(getColor(R.color.text));
        tx.addView(t);
        if (extra != null) {
            TextView e = new TextView(this);
            e.setText(extra);
            e.setTextSize(13);
            e.setTextColor(getColor(R.color.muted));
            tx.addView(e);
        }
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, -2, 1);
        lp.leftMargin = dp(14);
        r.addView(tx, lp);
        checklist.addView(r);
    }

    private final android.os.Handler ticker = new android.os.Handler(android.os.Looper.getMainLooper());
    private final Runnable tick = new Runnable() {
        @Override public void run() { refresh(); ask(); ticker.postDelayed(this, 5000); }
    };

    /** PC の返事（"usb" か "wifi"。返事が無ければ null）。HELLO は別のスレッドで送り、返ってきたら表示し直す */
    private volatile String helloVia;
    private volatile boolean asking;
    /** 画面を離れる（onPause）たびに増やす。離れる前に送った HELLO の返事は使わない */
    private int askGeneration;
    /** refresh がスイッチの表示を合わせている間（リスナーを動かさない） */
    private boolean syncingToggle;

    private void ask() {
        if (asking) return;
        asking = true;
        final int gen = askGeneration;
        android.content.Context app = getApplicationContext();
        new Thread(() -> {
            String r = Channel.request(app, "HELLO", null);
            String via = r != null && r.startsWith("OK ") ? ("wifi".equals(r.substring(3)) ? "wifi" : "usb") : null;
            runOnUiThread(() -> {
                asking = false;
                // 待っている間に画面を離れていたら、古い返事なので捨てる（開き直したとき「つながっています」と出さない）
                if (gen != askGeneration) return;
                boolean changed = via == null ? helloVia != null : !via.equals(helloVia);
                helloVia = via;
                if (changed && !isFinishing() && !isDestroyed()) refresh();
            });
        }, "hello").start();
    }

    @Override
    protected void onResume() {
        super.onResume();
        Restorer.registerNetworkTrigger(this);
        // 省電力などで常駐の見張りが止められていたら、画面を開いたこのとき（前面なので始められる）に始め直す
        Restorer.syncWatch(this);
        ticker.removeCallbacks(tick);
        tick.run();
    }

    @Override
    protected void onPause() {
        super.onPause();
        ticker.removeCallbacks(tick);
        askGeneration++; // 送ったままの HELLO の返事も使わない
        helloVia = null; // 開き直したとき、前の返事で「つながっています」と出さない
    }

    /** PC のトレイが最近（60 秒以内。見張りは 15 秒ごとだが、adb が遅いと 1 周が延びるので余裕を持たせる）PING を送ってきたか */
    private boolean pcSeen() {
        long t = Restorer.prefs(this).getLong("pc_seen", 0);
        long d = System.currentTimeMillis() - t;
        return t > 0 && d >= 0 && d < 60000;
    }

    private void refresh() {
        // 表示を合わせるだけ。リスナーが動くと、見張りの張り直しと refresh をもう一度してしまう
        syncingToggle = true;
        try { toggle.setChecked(Restorer.isEnabled(this)); } finally { syncingToggle = false; }
        String ssid = Restorer.currentNetwork(this);
        Set<String> trusted = Restorer.trusted(this);
        boolean perm = Restorer.hasPermission(this);

        boolean using = inUse();
        boolean seen = !using && (helloVia != null || pcSeen());
        if (using) {
            cardTitle.setText(R.string.status_in_use);
            cardSub.setText(R.string.status_in_use_sub);
        } else if (seen) {
            boolean wifi = "wifi".equals(helloVia != null ? helloVia : Restorer.prefs(this).getString("pc_via", "usb"));
            cardTitle.setText(getString(R.string.status_linked, getString(wifi ? R.string.via_wifi : R.string.via_usb)));
            cardSub.setText(R.string.status_linked_sub);
        } else {
            cardTitle.setText(R.string.status_idle);
            cardSub.setText(R.string.status_idle_sub);
        }
        cardTitle.setTextColor(getColor(R.color.text));
        cardSub.setTextColor(getColor(R.color.muted));
        GradientDrawable dot = new GradientDrawable();
        dot.setShape(GradientDrawable.OVAL);
        dot.setColor(using || seen ? getColor(R.color.primary) : getColor(R.color.muted));
        if (using) dot.setStroke(dp(3), 0x553DDA81);
        cardDot.setBackground(dot);
        card.setBackground(using ? rounded(0xFF17291F, 16, 0x803DDA81)
                : rounded(getColor(R.color.surface), 16, getColor(R.color.border)));

        // 5 秒ごとに呼ばれる。中身が変わったときだけ作り直す（作り直すと、押している途中のボタンや選んでいる文字が切れるため）
        boolean usbDebug = Settings.Global.getInt(getContentResolver(), Settings.Global.ADB_ENABLED, 0) == 1;
        boolean wifiDebug = Restorer.isWifiDebugOn(this);
        // 権限があれば PC 使用中だけ自動でオンにする（A11yToggle）ので、オフでも問題ではない
        boolean a11y = A11yToggle.isEnabled(this);
        boolean notify = getSystemService(NotificationManager.class).isNotificationListenerAccessGranted(
                new ComponentName(this, NotifyService.class));
        String checkKey = usbDebug + "|" + wifiDebug + "|" + ssid + "|" + trusted + "|" + perm + "|" + a11y + "|" + notify;
        if (!checkKey.equals(lastCheckKey)) {
            lastCheckKey = checkKey;
            checklist.removeAllViews();
            line(usbDebug, R.string.check_usb_debug, null);
            line(wifiDebug, R.string.check_wifi_debug, null);
            line(ssid != null && trusted.contains(ssid), R.string.check_trusted_wifi, ssid);
            line(perm, R.string.check_permission, null);
            line(a11y || perm, R.string.check_a11y,
                    a11y ? getString(R.string.on) : perm ? getString(R.string.check_a11y_auto) : getString(R.string.off));
            line(notify, R.string.check_notify, null);
        }

        trustButton.setEnabled(ssid != null);
        // 「信頼する」は主ボタン（緑）、「信頼しない」は控えめなボタンにする
        boolean trustedNow = ssid != null && trusted.contains(ssid);
        Button style = button(0, !trustedNow);
        trustButton.setBackground(style.getBackground());
        trustButton.setTextColor(style.getTextColors());
        trustButton.setText(ssid == null ? getString(R.string.main_ssid_unknown)
                : getString(trusted.contains(ssid) ? R.string.main_untrust : R.string.main_trust, ssid));

        String trustKey = trusted + "|" + Restorer.configured(this);
        if (!trustKey.equals(lastTrustKey)) {
            lastTrustKey = trustKey;
            trustedList.removeAllViews();
            if (trusted.isEmpty()) {
                TextView t = body();
                t.setText(Restorer.configured(this) ? R.string.main_trusted_none : R.string.main_trusted_unset);
                trustedList.addView(t);
            }
            for (String s : trusted) {
                Button rm = button(0, false);
                rm.setText(getString(R.string.main_remove, s));
                rm.setOnClickListener(v -> { Restorer.setTrusted(this, s, false); Restorer.apply(this, "manual"); Restorer.syncWatch(this); refresh(); });
                trustedList.addView(rm, fullWidth(dp(8)));
            }
        }

        long last = Restorer.prefs(this).getLong("lastRestore", 0);
        StringBuilder s = new StringBuilder();
        s.append(getString(R.string.main_current_wifi, ssid == null ? getString(Restorer.onWifi(this) ? R.string.ssid_unreadable : R.string.none) : ssid)).append('\n');
        s.append(getString(R.string.main_last_switch, last == 0 ? "-"
                : DateFormat.format("yyyy-MM-dd HH:mm", last) + " " + Restorer.prefs(this).getString("lastAction", ""))).append("\n\n");
        if (!perm) {
            s.append(getString(R.string.main_grant));
        } else {
            s.append(getString(R.string.main_note));
        }
        // 同じ文なら入れ直さない（入れ直すと、選んでいる文字の範囲が消える）
        if (!s.toString().contentEquals(status.getText())) status.setText(s);
    }

    private String lastCheckKey, lastTrustKey;
}
