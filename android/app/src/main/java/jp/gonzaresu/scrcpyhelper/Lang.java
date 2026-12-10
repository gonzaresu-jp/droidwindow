package jp.gonzaresu.scrcpyhelper;

import android.app.Activity;
import android.app.LocaleManager;
import android.content.Context;
import android.content.res.Configuration;
import android.os.Build;
import android.os.LocaleList;

/**
 * ヘルパーの表示言語（端末の設定に合わせる／日本語／English／简体中文）。
 *  - Android 13 以降: アプリごとの言語（LocaleManager）を使う。端末の設定の「アプリの言語」と同じもの（res/xml/locales_config.xml）。
 *    Android が画面・サービス・通知の文字をすべてその言語にする
 *  - Android 12 まで: 選んだ言語を覚え、画面とサービス（通知の文字）を作るときにその言語にする（wrap）
 */
final class Lang {
    /** 選択肢の言語タグ。"" は端末の設定に合わせる。zh-CN は res/values-zh を使う */
    static final String[] TAGS = { "", "ja", "en", "zh-CN" };

    private Lang() { }

    /** いま選んでいるもの（TAGS の添字） */
    static int current(Context c) {
        String tag;
        if (Build.VERSION.SDK_INT >= 33) {
            LocaleList l = c.getSystemService(LocaleManager.class).getApplicationLocales();
            tag = l.isEmpty() ? "" : l.get(0).toLanguageTag();
        } else {
            tag = Restorer.prefs(c).getString("lang", "");
        }
        if (tag.isEmpty()) return 0;
        for (int i = 1; i < TAGS.length; i++) {
            if (tag.equals(TAGS[i]) || tag.startsWith(TAGS[i].substring(0, 2))) return i;
        }
        return 0;
    }

    static void set(Activity a, int which) {
        String tag = TAGS[which];
        if (Build.VERSION.SDK_INT >= 33) {
            // Android が画面を作り直す
            a.getSystemService(LocaleManager.class).setApplicationLocales(
                    tag.isEmpty() ? LocaleList.getEmptyLocaleList() : LocaleList.forLanguageTags(tag));
        } else {
            Restorer.prefs(a).edit().putString("lang", tag).apply();
            a.recreate();
        }
    }

    /** Android 12 まで: 画面・サービスの attachBaseContext で、選んだ言語の Context にする */
    static Context wrap(Context base) {
        if (Build.VERSION.SDK_INT >= 33) return base;
        String tag = Restorer.prefs(base).getString("lang", "");
        if (tag.isEmpty()) return base;
        Configuration conf = new Configuration(base.getResources().getConfiguration());
        conf.setLocales(LocaleList.forLanguageTags(tag));
        return base.createConfigurationContext(conf);
    }
}
