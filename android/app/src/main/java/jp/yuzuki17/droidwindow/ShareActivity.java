package jp.yuzuki17.droidwindow;

import android.app.Activity;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ProviderInfo;
import android.graphics.Bitmap;
import android.graphics.ImageDecoder;
import android.net.Uri;
import android.os.Bundle;
import android.util.Log;
import android.widget.Toast;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;

/**
 * 共有メニューの「PC にコピー」。共有された画像（Channel の IMG）またはテキスト（Channel の TXT）を PC のクリップボードに入れる。
 * 画面は出さず、結果だけトーストで知らせる。
 * 画像は PNG と画素（BGRA、上から下）の両方を送る: PNG を受け付けるアプリと、DIB（画素）しか受け付けないアプリがあるため。
 * ImageDecoder で読む（写真の向き（EXIF）を反映する）。大きすぎる画像は、一辺が 4096 以下になるまで縮める（PC のクリップボードとメモリのため）
 */
public final class ShareActivity extends Activity {
    /** Android 12 まで: 選んだ表示言語にする（Lang） */
    @Override protected void attachBaseContext(android.content.Context base) { super.attachBaseContext(Lang.wrap(base)); }

    private static final int MAX_SIDE = 4096;

    private static int ceilDiv(int v, int d) { return (int) (((long) v + d - 1) / d); } // long で足す（v が int の上限近くでも桁あふれしない）

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        // 作り直された（回転などで Manifest の configChanges にない変化があった）ときは、もう送っている最中なので二度は送らない
        if (b != null) { finish(); return; }
        Intent intent = getIntent();
        if (intent == null || !Intent.ACTION_SEND.equals(intent.getAction())) { finish(); return; }
        Context app = getApplicationContext();
        String type = intent.getType();
        if (type != null && type.startsWith("text/")) {
            String text = sharedText(intent);
            if (text == null) { finish(); return; }
            byte[] utf8 = text.getBytes(StandardCharsets.UTF_8);
            if (utf8.length > Channel.MAX_TEXT_BYTES) {
                Toast.makeText(app, getString(R.string.share_text_too_large), Toast.LENGTH_SHORT).show();
                finish();
                return;
            }
            new Thread(() -> {
                String msg;
                try {
                    msg = Channel.sendText(this, utf8) ? getString(R.string.share_ok)
                            : getString(R.string.share_not_connected);
                } catch (IOException | RuntimeException e) {
                    msg = getString(R.string.share_failed, e.getClass().getSimpleName());
                }
                String m = msg;
                runOnUiThread(() -> {
                    Toast.makeText(app, m, Toast.LENGTH_SHORT).show();
                    finish();
                });
            }, "share-text").start();
            return;
        }
        Uri uri = sharedUri(intent);
        if (uri == null) { finish(); return; }
        // 読み取りの許可はこの画面に与えられているので、読み終わるまで閉じない
        new Thread(() -> {
            // 文はこの画面の Context で作る（Android 12 までは、選んだ表示言語になっているのは画面の Context だけ: Lang.wrap）
            String msg;
            try {
                msg = send(this, uri) ? getString(R.string.share_ok)
                        : getString(R.string.share_not_connected);
            } catch (IOException | RuntimeException e) {
                msg = getString(R.string.share_failed, e.getClass().getSimpleName());
            } catch (OutOfMemoryError e) {
                msg = getString(R.string.share_too_large);
            }
            String m = msg;
            runOnUiThread(() -> {
                Toast.makeText(app, m, Toast.LENGTH_SHORT).show();
                finish();
            });
        }, "share").start();
    }

    /** 共有されたテキスト（EXTRA_TEXT）。読めない・空なら null */
    private static String sharedText(Intent i) {
        try {
            CharSequence cs = i.getCharSequenceExtra(Intent.EXTRA_TEXT);
            if (cs == null || cs.length() == 0) return null;
            return cs.toString();
        } catch (RuntimeException e) {
            return null;
        }
    }

    /**
     * 共有された画像の URI。読めない・読んではいけないものは null。
     *  - EXTRA_STREAM に URI 以外が入っていても落ちない（作り込まれた Intent への備え）
     *  - content:// だけを受け付ける（file:// だと、このアプリの中のファイルを、このアプリの権限で読んでしまう）
     *  - このアプリ自身の置き場所（ImageProvider）は受け付けない。共有してきたアプリに読む権利が無くても、
     *    このアプリは自分の権限で読めてしまうため（PC から貼った画像を、ほかのアプリが PC へ送らせることができてしまう）
     */
    private Uri sharedUri(Intent i) {
        Object o;
        try {
            //noinspection deprecation 型を指定する版は Android 13 から
            o = i.getParcelableExtra(Intent.EXTRA_STREAM);
        } catch (RuntimeException e) { // BadParcelableException など
            return refuse("unreadable extra");
        }
        if (!(o instanceof Uri)) return refuse(o == null ? "no stream" : "not a uri");
        Uri uri = (Uri) o;
        if (!ContentResolver.SCHEME_CONTENT.equalsIgnoreCase(uri.getScheme())) return refuse("not content://");
        String auth = uri.getAuthority();
        if (auth == null) return refuse("no authority");
        // "10@authority"（別のユーザー・仕事用プロファイルの URI）の形も、名前の部分で比べる
        String name = auth.substring(auth.lastIndexOf('@') + 1);
        if (name.equalsIgnoreCase(ImageProvider.AUTHORITY)) return refuse("own provider");
        ProviderInfo p = getPackageManager().resolveContentProvider(name, 0);
        if (p != null && getPackageName().equals(p.packageName)) return refuse("own provider");
        return uri;
    }

    /** 受け付けない理由だけをログに出す（URI そのものは出さない） */
    private static Uri refuse(String why) {
        Log.w(Restorer.TAG, "share: refused (" + why + ")");
        return null;
    }

    private static boolean send(Activity a, Uri uri) throws IOException {
        Bitmap bmp = ImageDecoder.decodeBitmap(ImageDecoder.createSource(a.getContentResolver(), uri), (dec, info, src) -> {
            dec.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE); // 画素を読むので、GPU 上の画像にしない
            int w = info.getSize().getWidth(), h = info.getSize().getHeight();
            int sample = 1;
            // 縮めた大きさは切り上げになることがある（8193 を 2 で割ると 4097）。切り上げで比べて、PC の上限（一辺 4096）を超えないようにする
            while (ceilDiv(w, sample) > MAX_SIDE || ceilDiv(h, sample) > MAX_SIDE) sample *= 2;
            dec.setTargetSampleSize(sample);
        });
        if (bmp.getConfig() != Bitmap.Config.ARGB_8888) {
            Bitmap copy = bmp.copy(Bitmap.Config.ARGB_8888, false);
            bmp.recycle();
            if (copy == null) throw new OutOfMemoryError("copy failed"); // メモリが足りない（大きすぎる）
            bmp = copy;
        }
        if (bmp.getWidth() > MAX_SIDE || bmp.getHeight() > MAX_SIDE) {
            // 念のため: それでも上限を超えたら縮める（PC は超えたものを受け取らない）
            float k = Math.min((float) MAX_SIDE / bmp.getWidth(), (float) MAX_SIDE / bmp.getHeight());
            Bitmap scaled = Bitmap.createScaledBitmap(bmp,
                    Math.max(1, Math.min(MAX_SIDE, (int) (bmp.getWidth() * k))),
                    Math.max(1, Math.min(MAX_SIDE, (int) (bmp.getHeight() * k))), true);
            if (scaled != bmp) bmp.recycle();
            bmp = scaled;
        }
        ByteArrayOutputStream png = new ByteArrayOutputStream();
        bmp.compress(Bitmap.CompressFormat.PNG, 100, png);
        final Bitmap img = bmp;
        final int w = img.getWidth(), h = img.getHeight();
        return Channel.sendImage(a, "IMG " + w + " " + h + " " + png.size(), out -> {
            png.writeTo(out);
            // 1 行ずつ BGRA にして流す（画像全体の画素の配列を作らない）
            int[] row = new int[w];
            byte[] bytes = new byte[w * 4];
            for (int y = 0; y < h; y++) {
                img.getPixels(row, 0, w, 0, y, w, 1);
                for (int x = 0; x < w; x++) {
                    int p = row[x];
                    bytes[x * 4] = (byte) p;
                    bytes[x * 4 + 1] = (byte) (p >> 8);
                    bytes[x * 4 + 2] = (byte) (p >> 16);
                    bytes[x * 4 + 3] = (byte) (p >>> 24);
                }
                out.write(bytes);
            }
        });
    }
}
