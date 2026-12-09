package jp.gonzaresu.scrcpyhelper;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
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
    static final String AUTHORITY = "jp.gonzaresu.scrcpyhelper.images";
    static final String INCOMING = "incoming.png";

    static File dir(android.content.Context c) {
        File d = new File(c.getCacheDir(), "paste");
        //noinspection ResultOfMethodCallIgnored
        d.mkdirs();
        return d;
    }

    static Uri uri(String name) { return Uri.parse("content://" + AUTHORITY + "/" + name); }

    /** 届いた画像を貼らずに捨てる */
    static void discardIncoming(android.content.Context c) {
        //noinspection ResultOfMethodCallIgnored
        new File(dir(c), INCOMING).delete();
    }

    /** incoming.png を新しい名前に移し、その URI を返す（無ければ null）。前に貼った画像は消す */
    static Uri takeIncoming(android.content.Context c) {
        File d = dir(c), in = new File(d, INCOMING);
        if (!in.isFile() || in.length() == 0) return null;
        File[] old = d.listFiles();
        if (old != null) for (File f : old) if (f.getName().startsWith("img-")) //noinspection ResultOfMethodCallIgnored
            f.delete();
        File out = new File(d, "img-" + System.currentTimeMillis() + ".png");
        if (in.renameTo(out)) return uri(out.getName());
        //noinspection ResultOfMethodCallIgnored
        in.delete();
        return null;
    }

    private File file(Uri u) throws FileNotFoundException {
        String name = u.getLastPathSegment();
        if (name == null || !(name.equals(INCOMING) || name.matches("img-\\d+\\.png"))) throw new FileNotFoundException(String.valueOf(u));
        return new File(dir(getContext()), name);
    }

    @Override public boolean onCreate() { return true; }

    @Override public String getType(Uri u) { return "image/png"; }

    @Override public ParcelFileDescriptor openFile(Uri u, String mode) throws FileNotFoundException {
        File f = file(u);
        // 書き込みは incoming.png にだけ（貼り付け用の画像は読み取り専用）
        if (!mode.equals("r") && !f.getName().equals(INCOMING)) throw new FileNotFoundException("read only");
        return ParcelFileDescriptor.open(f, ParcelFileDescriptor.parseMode(mode));
    }

    @Override public Cursor query(Uri u, String[] projection, String selection, String[] args, String sort) {
        File f;
        try { f = file(u); } catch (FileNotFoundException e) { return null; }
        MatrixCursor c = new MatrixCursor(new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE});
        c.addRow(new Object[]{f.getName(), f.length()});
        return c;
    }

    @Override public Uri insert(Uri u, ContentValues v) { return null; }
    @Override public int delete(Uri u, String s, String[] a) { return 0; }
    @Override public int update(Uri u, ContentValues v, String s, String[] a) { return 0; }
}
