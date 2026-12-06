package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.net.FtpDest
import co.immanuel.arkcleanup.net.LanGuard
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Choose a folder on an FTP server (SPEC.md "The person chooses the folder"), against FakeFtp: the parts the test drive
 * cannot show. Its vsftpd offers no MLSD and signs everyone in at "/", so TestDriveTest covers LIST and the rest; here a
 * server that lists with MLSD, one that refuses MLSD although FEAT did not say, a sign-in that lands in a folder of its
 * own, and names outside plain English.
 */
class FtpFolderTest {
    private val guard = LanGuard()

    private fun fake(mlsd: Boolean, home: String = "/") = FakeFtp().apply {
        this.mlsd = mlsd
        this.home = home
        dirs.addAll(listOf("/top", "/top/Photos", "/top/.hidden", "/top/ARK Cleanup", "/top/b-second", "/top/Älbum"))
        links.add("/top/link")
        files["/top/a.txt"] = "not a folder".toByteArray()
    }

    /** At home (127.0.0.1), plain FTP: FakeFtp without a certificate refuses AUTH TLS. */
    private fun <T> signedIn(f: FakeFtp, block: (FtpDest) -> T): T {
        val d = FtpDest(guard, "127.0.0.1", f.port, "ark", "pw", "/")
        try { d.connect(); return block(d) } finally { d.close() }
    }

    private val shown = listOf("b-second", "Photos", "Älbum")

    @Test fun `a server with MLSD is listed with it, folders inside only`() = fake(mlsd = true).use { f ->
        val l = signedIn(f) { it.folders("/top") }
        assertEquals(shown, l.names)                // not ".", "..", the folder itself ("top", type=cdir), a link, a file
        assertTrue(l.here)
        assertTrue(f.commands.toString(), "MLSD" in f.commands)                // no argument: the folder just entered
        assertFalse(f.commands.toString(), f.commands.any { it.startsWith("LIST") })
    }

    @Test fun `a server that refuses MLSD is listed with a plain LIST, links and files left out`() = fake(mlsd = false).use { f ->
        val l = signedIn(f) { it.folders("/top") }
        assertEquals(shown, l.names)
        assertTrue(l.here)
        val i = f.commands.indexOf("CWD /top")
        assertTrue(f.commands.toString(), i >= 0 && f.commands.indexOf("LIST") > i)   // LIST with no argument, after CWD
        assertTrue(f.commands.toString(), "MLSD" in f.commands)                      // FEAT said nothing, so MLSD was tried first
    }

    @Test fun `the folder the server signs the person in at is remembered, and Choose a folder opens there`() = fake(mlsd = false, home = "/top/Photos").use { f ->
        signedIn(f) { d ->
            assertEquals("/top/Photos", d.where())
            assertEquals("/top", d.startAt("/top"))                    // the typed folder, when it is there
            assertEquals("/top/Photos", d.startAt("/not/there"))       // else where the server put the person
            assertEquals("/top/Photos", d.startAt("/"))
        }
    }

    @Test fun `names travel in UTF-8, as the Mac's do`() = fake(mlsd = true).use { f ->
        signedIn(f) { d ->
            assertEquals("/top/日本語 é", d.makeFolder("/top", "日本語 é"))
            assertTrue(f.dirs.toString(), "/top/日本語 é" in f.dirs)
            assertEquals(listOf("b-second", "Photos", "Älbum", "日本語 é"), d.folders("/top").names)
            assertEquals("/top/Älbum", d.useFolder("/top/Älbum"))
            assertTrue(f.dirs.toString(), "/top/Älbum/ARK Cleanup" in f.dirs)
        }
    }
}
