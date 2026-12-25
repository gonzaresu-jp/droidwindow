package jp.yuzuki17.droidwindow;

import android.app.KeyguardManager;
import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.Binder;
import android.os.Bundle;
import android.os.ParcelFileDescriptor;
import android.os.Process;
import android.provider.OpenableColumns;

import java.io.File;
import java.io.FileNotFoundException;

/**
 * PC から貼り付ける画像の置き場所。
 *  - PC は adb shell content write で incoming.png に書く（Manifest で書き込みは DUMP を持つ adb（shell）だけに限る）
 *  - 貼り付けのとき img-<時刻>.png に名前を変えてクリップボードに入れる。貼り付け先のアプリには
 *    クリップボードが読み取り権限を一時的に与える（grantUriPermissions。クリップボードを読んだアプリには与えられる）。
 *    それ以外からの直接の読み取りは許さない
 * 名前を毎回変えるのは、同じ URI だと前の画像をキャッシュしているアプリがあるため。古いものは次の貼り付けで消す
 */
public final class ImageProvider extends ContentProvider {
    static final String AUTHORITY = "jp.yuzuki17.droidwindow.images";
    static final String INCOMING = "incoming.png";

    static File dir(android.content.Context c) {
        File d = new File(c.getCacheDir(), "paste");
        //noinspection ResultOfMethodCallIgnored
        d.mkdirs();
        return d;
    }

    static Uri uri(String name) { return Uri.parse("content://" + AUTHORITY + "/" + name); }

    /**
     * PC が書く名前。0.9.17 以降の PC は incoming-<乱数>.png に書いて、その名前を PASTE_IMAGE の extra name で渡す
     * （複数の PC が同時に貼っても取り違えないように）。古い PC は incoming.png
     */
    static String incomingName(String name) {
        return name != null && name.matches("incoming-[0-9a-f]{8,32}\\.png") ? name : INCOMING;
    }

    /** 届いた画像を貼らずに捨てる */
    static void discardIncoming(android.content.Context c, String name) {
        //noinspection ResultOfMethodCallIgnored
        new File(dir(c), incomingName(name)).delete();
    }

    /** 届いた画像を新しい名前に移し、その URI を返す（無ければ null）。前に貼った画像は、1 分たったものだけ消す（別の PC から今貼った画像を消さないように） */
    static Uri takeIncoming(android.content.Context c, String name) {
        File d = dir(c), in = new File(d, incomingName(name));
        if (!in.isFile() || in.length() == 0) return null;
        File[] old = d.listFiles();
        long now = System.currentTimeMillis();
        if (old != null) for (File f : old) {
            String n = f.getName();
            // 古い届き物（貼られずに残ったもの）も、1 分たったら消す
            // いま貼る画像（in）は消さない（書いてから 1 分たっていたり、時計が進んだりしても）
            if ((n.startsWith("img-") || n.startsWith("incoming-")) && !f.equals(in) && now - f.lastModified() > 60000) //noinspection ResultOfMethodCallIgnored
                f.delete();
        }
        File out = new File(d, "img-" + now + "-" + Long.toHexString(Double.doubleToLongBits(Math.random())) + ".png");
        if (in.renameTo(out)) return uri(out.getName());
        //noinspection ResultOfMethodCallIgnored
        in.delete();
        return null;
    }

    private File file(Uri u) throws FileNotFoundException {
        String name = u.getLastPathSegment();
        if (name == null || !(name.equals(INCOMING) || name.matches("incoming-[0-9a-f]{8,32}\\.png") || name.matches("img-\\d+(-[0-9a-f]+)?\\.png"))) throw new FileNotFoundException(String.valueOf(u));
        return new File(dir(getContext()), name);
    }

    @Override public boolean onCreate() { return true; }

    @Override public String getType(Uri u) { return "image/png"; }

    @Override public ParcelFileDescriptor openFile(Uri u, String mode) throws FileNotFoundException {
        File f = file(u);
        // 書き込みは incoming.png にだけ（貼り付け用の画像は読み取り専用）
        if (!mode.equals("r") && !f.getName().startsWith("incoming")) throw new FileNotFoundException("read only");
        int m = ParcelFileDescriptor.parseMode(mode);
        // Android 10 以降、"w" は中身を消さない。同じ名前（incoming.png）に前より小さい画像を書くと、前の画像の後ろが残るので消す
        // （書き込みだけのときに限る。"rw" と追記 "wa" は、ふつうどおり消さない）
        if ((m & ParcelFileDescriptor.MODE_READ_WRITE) == ParcelFileDescriptor.MODE_WRITE_ONLY
                && (m & ParcelFileDescriptor.MODE_APPEND) == 0) m |= ParcelFileDescriptor.MODE_TRUNCATE;
        return ParcelFileDescriptor.open(f, m);
    }

    @Override public Cursor query(Uri u, String[] projection, String selection, String[] args, String sort) {
        File f;
        try { f = file(u); } catch (FileNotFoundException e) { return null; }
        // 頼まれた列だけを、頼まれた順に返す（SIZE だけを頼んで 0 列目を読むアプリがある）。知らない列は返さない
        if (projection == null) projection = new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE};
        java.util.List<String> cols = new java.util.ArrayList<>();
        java.util.List<Object> row = new java.util.ArrayList<>();
        for (String col : projection) {
            if (OpenableColumns.DISPLAY_NAME.equals(col)) { cols.add(col); row.add(f.getName()); }
            else if (OpenableColumns.SIZE.equals(col)) { cols.add(col); row.add(f.length()); }
        }
        MatrixCursor c = new MatrixCursor(cols.toArray(new String[0]), 1);
        c.addRow(row.toArray());
        return c;
    }

    /** app_process（com.android.shell / root）からの呼び出しか（マルチユーザー環境でも appId で判定） */
    static boolean isAllowedCallerUid(int uid) {
        if (uid < 0) return false;
        int appId = uid % 100000;
        return appId == Process.SHELL_UID || appId == Process.ROOT_UID;
    }

    /**
     * app_process（ShellTool。DUMP 権限を持つ com.android.shell / root のみ）からの IPC 窓口:
     *  - take_image (arg=name)    : ロック確認＋届いた画像を rename して URI を返す
     *  - take_notice (extras=id, display) : NotifyService が保持する PendingIntent と送信先ディスプレイを返す
     *  - cancel_notice (arg=key)  : autoCancel 通知を消す
     */
    @Override public Bundle call(String method, String arg, Bundle extras) {
        android.content.Context c = getContext();
        if (c == null) return null;
        // ContentProvider.call() は URI 権限を 1 つでも持つアプリにマニフェストの read/writePermission を通過させる。
        // クリップボード経由で画像の URI 権限を得た無関係アプリを拒否するため、UID（shell/root）と DUMP 権限を両方検査する
        int uid = Binder.getCallingUid();
        if (!isAllowedCallerUid(uid)) {
            throw new SecurityException("Unauthorized caller uid=" + uid);
        }
        c.enforceCallingPermission(android.Manifest.permission.DUMP, "android.permission.DUMP is required");
        if ("take_image".equals(method)) {
            Bundle out = new Bundle();
            KeyguardManager km = c.getSystemService(KeyguardManager.class);
            if (km != null && km.isDeviceLocked()) {
                discardIncoming(c, arg);
                out.putString("status", "locked");
                return out;
            }
            Uri u = takeIncoming(c, arg);
            if (u == null) {
                out.putString("status", "empty");
                return out;
            }
            out.putString("status", "ok");
            out.putString("uri", u.toString());
            return out;
        }
        if ("take_notice".equals(method)) {
            int id = extras != null ? extras.getInt("id", 0) : 0;
            int display = extras != null ? extras.getInt("display", -1) : -1;
            return NotifyService.takeForShell(c, id, display);
        }
        if ("cancel_notice".equals(method)) {
            NotifyService.cancelByKey(arg);
            return new Bundle();
        }
        return null;
    }

    @Override public Uri insert(Uri u, ContentValues v) { return null; }
    @Override public int delete(Uri u, String s, String[] a) { return 0; }
    @Override public int update(Uri u, ContentValues v, String s, String[] a) { return 0; }
}
