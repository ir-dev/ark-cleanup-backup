package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.NotHome
import co.immanuel.arkcleanup.net.FtpDest
import co.immanuel.arkcleanup.net.LanGuard
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.BufferedReader
import java.io.InputStreamReader
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread

/** The home-network guard: nothing leaves for an address outside the home network, not even one packet. */
class LanGuardTest {
    private val binds = AtomicInteger()
    private val asked = ArrayList<String>()

    private fun guard(names: Map<String, List<String>> = emptyMap()) = LanGuard(
        resolve = { name -> asked.add(name); (names[name] ?: throw java.net.UnknownHostException(name)).map { InetAddress.getByName(it) } },
        bind = { binds.incrementAndGet() },
    )

    private fun refused(g: LanGuard, host: String) {
        try { g.check(host); fail("$host should be refused") } catch (e: NotHome) { assertEquals(host, e.address) }
    }

    @Test fun `public numbers are refused`() {
        val g = guard()
        for (h in listOf("8.8.8.8", "1.1.1.1", "100.64.0.1", "172.32.0.1", "192.169.0.1", "0.0.0.0", "255.255.255.255", "224.0.0.251",
                "2001:4860:4860::8888", "[2001:db8::1]", "::ffff:8.8.8.8", "::", "fec0::1", "ff02::fb")) refused(g, h)
        assertTrue("a number is never sent to a resolver", asked.isEmpty())
    }

    @Test fun `home numbers pass without asking any resolver`() {
        val g = guard()
        for (h in listOf("192.168.1.1", "10.0.0.2", "172.16.5.4", "172.31.255.254", "169.254.1.1", "127.0.0.1", "fe80::1",
                "fe80::1%wlan0", "[fd00::1]", "::1", "::ffff:192.168.0.1")) assertEquals(h, 1, g.check(h).size)
        assertTrue(asked.isEmpty())
    }

    @Test fun `a name passes only when every address it gives is at home`() {
        val g = guard(mapOf(
            "nas.local" to listOf("192.168.1.20"),
            "router.lan" to listOf("192.168.1.1", "fd00::1"),
            "sneaky.example" to listOf("192.168.1.5", "8.8.8.8"),
            "drive.example.com" to listOf("93.184.216.34"),
            "nothing" to emptyList(),
        ))
        assertEquals(1, g.check("nas.local").size)
        assertEquals(2, g.check("router.lan").size)
        refused(g, "sneaky.example")
        refused(g, "drive.example.com")
        refused(g, "nothing")
        refused(g, "unknown.name")
        refused(g, "")
        refused(g, "   ")
    }

    @Test fun `odd ways of writing a number are not read as numbers`() {
        // The system's own parser takes these as 127.0.0.1 or 10.0.0.1; ARK Cleanup's does not, so they go to the
        // resolver as names, and whatever they resolve to must still be at home.
        val g = guard(mapOf("0x7f.1" to listOf("8.8.8.8"), "010.0.0.1" to listOf("8.0.0.1"), "192.168.1" to listOf("192.168.0.1"), "3232235777" to listOf("1.2.3.4")))
        refused(g, "0x7f.1")
        refused(g, "010.0.0.1")
        refused(g, "3232235777")
        assertEquals(listOf("0x7f.1", "010.0.0.1", "3232235777"), asked)
        assertEquals(1, g.check("192.168.1").size)
    }

    @Test fun `a refused address never gets a socket connected or bound`() {
        val g = guard(mapOf("evil.example" to listOf("8.8.8.8")))
        for (attempt in listOf<() -> Any>(
            { g.factory.createSocket("8.8.8.8", 445) },
            { g.factory.createSocket(InetAddress.getByName("8.8.8.8"), 21) },
            { g.factory.createSocket("evil.example", 21) },
            { g.factory.createSocket().connect(InetSocketAddress(InetAddress.getByName("1.1.1.1"), 445), 1000) },
            { g.factory.createSocket().connect(InetSocketAddress.createUnresolved("evil.example", 445), 1000) },
            { g.connect("2001:4860:4860::8888", 445, 1000) },
        )) {
            try { attempt(); fail("should be refused") } catch (e: NotHome) { /* refused */ }
        }
        assertEquals("bound to the Wi-Fi (the step just before connecting)", 0, binds.get())
        assertFalse(g.open("8.8.8.8", 445))
    }

    @Test fun `a home address connects, bound to the network first`() {
        ServerSocket(0, 5, InetAddress.getByName("127.0.0.1")).use { server ->
            thread(isDaemon = true) { try { server.accept().close() } catch (e: Exception) { } }
            val g = guard()
            g.factory.createSocket("127.0.0.1", server.localPort).close()
            assertEquals(1, binds.get())
        }
    }

    /**
     * A tiny FTP server that refuses AUTH TLS and EPSV, and answers PASV with a public address. The client must fall
     * back to plain FTP, never use the PASV address, and still put the file (through the control connection's host).
     */
    @Test fun `FTP falls back to plain and ignores the address in a PASV reply`() {
        ServerSocket(0, 5, InetAddress.getByName("127.0.0.1")).use { control ->
            ServerSocket(0, 5, InetAddress.getByName("127.0.0.1")).use { data ->
                val received = java.io.ByteArrayOutputStream()
                val commands = java.util.Collections.synchronizedList(ArrayList<String>())
                thread(isDaemon = true) { serve(control, data, received, commands) }
                val g = guard()
                val d = FtpDest(g, "127.0.0.1", control.localPort, "ark", "pw", "/drive")
                d.connect()
                assertEquals(false, d.tls)
                d.openWriter("x.bin", 0).use { w -> val b = "hello".toByteArray(); w.write(b, 0, b.size) }
                d.close()
                assertEquals("hello", received.toString())
                assertTrue(commands.toString(), commands.any { it.startsWith("AUTH") })
                assertTrue(commands.toString(), commands.any { it.startsWith("EPSV") })
                assertTrue(commands.toString(), commands.any { it.startsWith("PASV") })
                assertTrue(commands.toString(), commands.any { it == "STOR /drive/x.bin" })
            }
        }
    }

    private fun serve(control: ServerSocket, data: ServerSocket, received: java.io.ByteArrayOutputStream, commands: MutableList<String>) {
        try {
          while (true) control.accept().use { s ->   // the first connection tries TLS, the second is plain
                val r = BufferedReader(InputStreamReader(s.getInputStream(), Charsets.US_ASCII))
                val w = s.getOutputStream()
                fun say(line: String) { w.write("$line\r\n".toByteArray(Charsets.US_ASCII)); w.flush() }
                say("220 fake router")
                while (true) {
                    val line = r.readLine() ?: break
                    commands.add(line)
                    val cmd = line.substringBefore(' ').uppercase()
                    when (cmd) {
                        "AUTH" -> say("502 not here")
                        "USER" -> say("331 password")
                        "PASS" -> say("230 in")
                        "TYPE" -> say("200 ok")
                        "FEAT" -> say("211 no features")
                        "EPSV" -> say("500 no EPSV")
                        "PASV" -> { val p = data.localPort; say("227 Entering Passive Mode (8,8,8,8,${p / 256},${p % 256})") }
                        "STOR" -> {
                            say("150 go")
                            data.accept().use { ds: Socket -> received.write(ds.getInputStream().readBytes()) }
                            say("226 done")
                        }
                        "QUIT" -> { say("221 bye"); break }
                        else -> say("502 no")
                    }
                }
            }
        } catch (e: Exception) { /* the test ends */ }
    }
}
