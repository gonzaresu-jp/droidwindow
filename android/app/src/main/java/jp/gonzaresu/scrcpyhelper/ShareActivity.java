package jp.gonzaresu.scrcpyhelper;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.ImageDecoder;
import android.net.Uri;
import android.os.Bundle;
import android.widget.Toast;

import java.io.ByteArrayOutputStream;
import java.io.IOException;

/**
 * 共有メニューの「PC にコピー」。共有された画像を PC のクリップボードに入れる（Channel の IMG）。
 * 画面は出さず、結果だけトーストで知らせる。
 * PC へは PNG と画素（BGRA、上から下）の両方を送る: PNG を受け付けるアプリと、DIB（画素）しか受け付けないアプリがあるため。
 * ImageDecoder で読む（写真の向き（EXIF）を反映する）。大きすぎる画像は、一辺が 4096 以下になるまで縮める（PC のクリップボードとメモリのため）
 */
public final class ShareActivity extends Activity {
    /** Android 12 まで: 選んだ表示言語にする（Lang） */
    @Override protected void attachBaseContext(android.content.Context base) { super.attachBaseContext(Lang.wrap(base)); }

    private static final int MAX_SIDE = 4096;

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        @SuppressWarnings("deprecation") Uri uri = getIntent().getParcelableExtra(Intent.EXTRA_STREAM); // 型を指定する版は Android 13 から
        if (uri == null) { finish(); return; }
        Context app = getApplicationContext();
        // 読み取りの許可はこの画面に与えられているので、読み終わるまで閉じない
        new Thread(() -> {
            String msg;
            try {
                msg = send(this, uri) ? app.getString(R.string.share_ok)
                        : app.getString(R.string.share_not_connected);
            } catch (IOException | RuntimeException e) {
                msg = app.getString(R.string.share_failed, e.getClass().getSimpleName());
            } catch (OutOfMemoryError e) {
                msg = app.getString(R.string.share_too_large);
            }
            String m = msg;
            runOnUiThread(() -> {
                Toast.makeText(app, m, Toast.LENGTH_SHORT).show();
                finish();
            });
        }, "share").start();
    }

    private static boolean send(Activity a, Uri uri) throws IOException {
        Bitmap bmp = ImageDecoder.decodeBitmap(ImageDecoder.createSource(a.getContentResolver(), uri), (dec, info, src) -> {
            dec.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE); // 画素を読むので、GPU 上の画像にしない
            int sample = 1;
            while (info.getSize().getWidth() / sample > MAX_SIDE || info.getSize().getHeight() / sample > MAX_SIDE) sample *= 2;
            dec.setTargetSampleSize(sample);
        });
        if (bmp.getConfig() != Bitmap.Config.ARGB_8888) bmp = bmp.copy(Bitmap.Config.ARGB_8888, false);
        ByteArrayOutputStream png = new ByteArrayOutputStream();
        bmp.compress(Bitmap.CompressFormat.PNG, 100, png);
        final Bitmap img = bmp;
        final int w = img.getWidth(), h = img.getHeight();
        return Channel.send(a, "IMG " + w + " " + h + " " + png.size(), out -> {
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
