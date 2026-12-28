package jp.yuzuki17.droidwindow;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

import java.io.IOException;
import java.nio.charset.StandardCharsets;

/** 画像・テキストの本文の SHA-256 と、それを付ける PC の見分け（受け取る側は windows/ScrcpyLauncher.Tests） */
public class ChannelTest {
    /** 2×2 の画像の本文（PNG の代わりの 4 バイトと、画素 16 バイト）。PC 側のテスト（Tests.cs）と同じ値 */
    private static final String BODY_SHA = "8f3196e068a6d935c3b8992d3fa3db3cc154661d998f4ccefb9f4d22443e898f";
    /** "hello" の UTF-8 バイト列の SHA-256。PC 側のテスト（Tests.cs）と同じ値 */
    private static final String HELLO_SHA = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";

    @Test public void textHeadCoversLengthAndSha256() throws IOException {
        assertEquals("TXT 5 " + HELLO_SHA, Channel.textHead("hello".getBytes(StandardCharsets.UTF_8)));
    }

    @Test public void digestCoversPngAndPixels() throws IOException {
        assertEquals(BODY_SHA, Channel.digest(out -> {
            out.write(new byte[] {'P', 'N', 'G', '!'});
            byte[] row = new byte[8];
            for (int y = 0; y < 2; y++) {
                for (int i = 0; i < 8; i++) row[i] = (byte) (y * 8 + i);
                out.write(row);
            }
        }));
    }

    @Test public void digestDoesNotDependOnHowItIsWritten() throws IOException {
        assertEquals(BODY_SHA, Channel.digest(out -> {
            byte[] b = {0, 'P', 'N', 'G', '!', 0};
            out.write(b, 1, 4);
            for (int i = 0; i < 16; i++) out.write(i);
        }));
    }

    @Test public void digestIsAddedOnlyForPcsThatCheckIt() {
        assertEquals("IMG 2 2 4 " + BODY_SHA, pc(true).imageHead("IMG 2 2 4", BODY_SHA));
        assertEquals("IMG 2 2 4", pc(false).imageHead("IMG 2 2 4", BODY_SHA));
    }

    @Test public void registrationRoundTrips() {
        for (boolean v : new boolean[] {true, false}) {
            Channel.Pc p = Channel.Pc.parse(new Channel.Pc("pc_a", v, !v, v, !v, 123).encode());
            assertEquals("pc_a", p.sock);
            assertEquals(v, p.notify);
            assertEquals(!v, p.ntfid);
            assertEquals(v, p.call);
            assertEquals(!v, p.imgsha);
            assertEquals(123, p.seen);
        }
    }

    @Test public void olderRegistrationsAreStillRead() {
        Channel.Pc four = Channel.Pc.parse("pc_a|true|true|123");
        assertTrue(four.notify && four.ntfid);
        assertFalse(four.call || four.imgsha);
        Channel.Pc five = Channel.Pc.parse("pc_a|true|true|123|true");
        assertTrue(five.call);
        assertFalse(five.imgsha);
    }

    @Test public void brokenRegistrationsAreIgnored() {
        assertNull(Channel.Pc.parse("pc_a|true|true"));
        assertNull(Channel.Pc.parse("pc_a|true|true|x|true|true"));
        assertNull(Channel.Pc.parse("pc_a|true|true|123|true|true|true"));
    }

    private static Channel.Pc pc(boolean imgsha) { return new Channel.Pc("pc_a", false, false, false, imgsha, 0); }
}
