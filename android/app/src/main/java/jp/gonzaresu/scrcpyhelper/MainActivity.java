package jp.gonzaresu.scrcpyhelper;

import android.app.Activity;
import android.os.Bundle;
import android.text.format.DateFormat;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.Switch;
import android.widget.TextView;

import java.util.Set;

/** 状態表示・ON/OFF・信頼する Wi-Fi の管理だけの画面。レイアウト XML も持たない。 */
public final class MainActivity extends Activity {
    private TextView status;
    private Switch toggle;
    private Button trustButton;
    private LinearLayout trustedList;

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        int pad = (int) (16 * getResources().getDisplayMetrics().density);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(pad, pad * 3, pad, pad);

        toggle = new Switch(this);
        toggle.setText(R.string.main_toggle);
        toggle.setOnCheckedChangeListener((v, on) -> {
            Restorer.prefs(this).edit().putBoolean("enabled", on).apply();
            Restorer.registerNetworkTrigger(this);
            refresh();
        });
        root.addView(toggle);

        trustButton = new Button(this);
        trustButton.setOnClickListener(v -> {
            String ssid = Restorer.currentSsid(this);
            if (ssid == null) return;
            Restorer.setTrusted(this, ssid, !Restorer.trusted(this).contains(ssid));
            Restorer.apply(this, "manual");
            refresh();
        });
        root.addView(trustButton);

        TextView head = new TextView(this);
        head.setText(R.string.main_trusted_head);
        root.addView(head);
        trustedList = new LinearLayout(this);
        trustedList.setOrientation(LinearLayout.VERTICAL);
        root.addView(trustedList);

        status = new TextView(this);
        status.setTextIsSelectable(true);
        status.setPadding(0, pad, 0, 0);
        root.addView(status);

        // PC 側だけ・スマホ側だけ入れた人向けの案内（URL は押すとブラウザで開く）
        TextView guide = new TextView(this);
        guide.setText(getString(R.string.main_guide, "https://github.com/gonzaresu-jp/scrcpy-launcher/releases/latest"));
        guide.setAutoLinkMask(android.text.util.Linkify.WEB_URLS);
        guide.setTextIsSelectable(true);
        root.addView(guide);
        setContentView(root);
    }

    @Override
    protected void onResume() {
        super.onResume();
        Restorer.registerNetworkTrigger(this);
        refresh();
    }

    private void refresh() {
        toggle.setChecked(Restorer.isEnabled(this));
        String ssid = Restorer.currentSsid(this);
        Set<String> trusted = Restorer.trusted(this);

        trustButton.setEnabled(ssid != null);
        trustButton.setText(ssid == null ? getString(R.string.main_ssid_unknown)
                : getString(trusted.contains(ssid) ? R.string.main_untrust : R.string.main_trust, ssid));

        trustedList.removeAllViews();
        if (trusted.isEmpty()) {
            TextView t = new TextView(this);
            t.setText(Restorer.prefs(this).contains("trusted") ? R.string.main_trusted_none : R.string.main_trusted_unset);
            trustedList.addView(t);
        }
        for (String s : trusted) {
            Button rm = new Button(this);
            rm.setText(getString(R.string.main_remove, s));
            rm.setOnClickListener(v -> { Restorer.setTrusted(this, s, false); Restorer.apply(this, "manual"); refresh(); });
            trustedList.addView(rm);
        }

        long last = Restorer.prefs(this).getLong("lastRestore", 0);
        StringBuilder s = new StringBuilder();
        s.append(getString(R.string.main_permission, getString(Restorer.hasPermission(this) ? R.string.yes : R.string.no))).append('\n');
        s.append(getString(R.string.main_wifi_debug, getString(Restorer.isWifiDebugOn(this) ? R.string.on : R.string.off))).append('\n');
        s.append(getString(R.string.main_current_wifi, ssid == null ? getString(Restorer.onWifi(this) ? R.string.ssid_unreadable : R.string.none) : ssid)).append('\n');
        s.append(getString(R.string.main_last_switch, last == 0 ? "-"
                : DateFormat.format("yyyy-MM-dd HH:mm", last) + " " + Restorer.prefs(this).getString("lastAction", ""))).append("\n\n");
        if (!Restorer.hasPermission(this)) {
            s.append(getString(R.string.main_grant));
        } else {
            s.append(getString(R.string.main_note));
        }
        status.setText(s);
    }
}
