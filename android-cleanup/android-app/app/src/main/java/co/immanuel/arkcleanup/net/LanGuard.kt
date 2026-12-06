/* ARK Cleanup for Android: the home-network guard (NETWORK-STORAGE.md "Limits built in"; move-spec/SPEC.md
 * "Reaching the drive").
 *
 * ARK Cleanup holds the INTERNET permission only so it can reach a drive in the same house. Every connection it opens
 * (SMB, FTP, the router probe, share listing) goes through this one gate, which refuses any address that is not on the
 * home network (MoveCore.isHomeAddress: 10/8, 172.16/12, 192.168/16, 169.254/16, 127/8, fe80::/10, fc00::/7, ::1):
 *  - a typed number is read by MoveCore's own strict parser, never by the system's (which accepts octal and hex forms);
 *  - a typed name is resolved first, and EVERY address it gives must pass;
 *  - the check runs before a socket connects, so a refused address never sees a packet;
 *  - each socket is bound to the Wi-Fi network (`bind`), so nothing ever goes over mobile data.
 *
 * Second round (SPEC.md decision 5, "Servers beyond home"): one kind of drive may leave the home network through this
 * class, an FTP server the person typed and accepted, marked `beyond`. Its own gate (`beyond(host)`) lets a socket go
 * to that server's addresses and nowhere else. SMB never gets one. The two clouds do not come through here at all:
 * net/Cloud.kt talks HTTPS to their own named hosts only.
 *
 * All network code lives in this package (net/). There is no HTTP library, analytics, update check or ads.
 */
package co.immanuel.arkcleanup.net

import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.NotHome
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketAddress
import javax.net.SocketFactory

class LanGuard(
    /** Resolves a name. On the phone: through the Wi-Fi network's own DNS (Network.getAllByName). */
    private val resolve: (String) -> List<InetAddress> = { InetAddress.getAllByName(it).toList() },
    /** Ties a socket to the Wi-Fi network before it connects (Network.bindSocket). Throws when there is no Wi-Fi. */
    private val bind: (Socket) -> Unit = {},
    /** Resolves the name of a server beyond home, on whatever network the phone uses for the internet. */
    private val resolveAny: (String) -> List<InetAddress> = { InetAddress.getAllByName(it).toList() },
    /** Only the tests change this (so a server on this computer can stand in for one beyond home). */
    private val isHome: (String) -> Boolean = MoveCore::isHomeAddress,
) {
    /** A typed number as an address, without asking any resolver. Null when it is not a number. */
    fun literal(host: String): InetAddress? {
        val h = host.trim().removePrefix("[").removeSuffix("]").substringBefore('%')
        MoveCore.parseV4(h)?.let { a -> return InetAddress.getByAddress(h, ByteArray(4) { a[it].toByte() }) }
        if (':' in h) MoveCore.parseV6(h)?.let { g ->
            val b = ByteArray(16)
            for (i in 0 until 8) { b[2 * i] = (g[i] shr 8).toByte(); b[2 * i + 1] = (g[i] and 0xff).toByte() }
            return InetAddress.getByAddress(h, b)
        }
        return null
    }

    private fun home(a: InetAddress): Boolean = isHome(a.hostAddress ?: "")

    /**
     * Is a typed address at home (SPEC.md "Servers beyond home")? True when every address it stands for is on the home
     * network; false when it is "beyond home"; null when the name cannot be resolved at all. Sends nothing to the server.
     */
    fun atHome(host: String): Boolean? {
        val h = host.trim().removePrefix("[").removeSuffix("]")
        if (h.isEmpty()) return null
        literal(h)?.let { return home(it) }
        val all = (try { resolve(h) } catch (e: Exception) { emptyList() }).ifEmpty { try { resolveAny(h) } catch (e: Exception) { emptyList() } }
        if (all.isEmpty()) return null
        return all.all(::home)
    }

    /**
     * The gate for one server beyond home that the person typed and accepted. A socket from it goes to that server's own
     * addresses, as resolved here, and to nothing else. It is not tied to the Wi-Fi: the server is on the internet.
     */
    inner class Beyond(val host: String) {
        private val allowed = HashSet<InetAddress>()

        /** The server's addresses. Sends nothing to the server. */
        fun addresses(): List<InetAddress> {
            val h = host.trim().removePrefix("[").removeSuffix("]")
            val all = literal(h)?.let { listOf(it) } ?: try { resolveAny(h) } catch (e: Exception) { throw co.immanuel.arkcleanup.core.DriveGone(e) }
            if (all.isEmpty()) throw co.immanuel.arkcleanup.core.DriveGone()
            synchronized(allowed) { allowed.addAll(all) }
            return all
        }

        private fun mayGo(a: InetAddress?): Boolean = a != null && synchronized(allowed) { allowed.any { it.address.contentEquals(a.address) } }

        inner class OneServerSocket : Socket() {
            override fun connect(endpoint: SocketAddress?, timeout: Int) {
                val ep = endpoint as? InetSocketAddress ?: throw NotHome(endpoint.toString())
                if (ep.isUnresolved || !mayGo(ep.address)) throw NotHome(ep.hostString)
                super.connect(ep, timeout)
            }
            override fun connect(endpoint: SocketAddress?) = connect(endpoint, 0)
        }

        private fun open(a: InetAddress, port: Int): Socket {
            if (!mayGo(a)) throw NotHome(a.hostAddress ?: host)
            return OneServerSocket().also { s -> try { s.connect(InetSocketAddress(a, port), CONNECT_MS) } catch (e: IOException) { try { s.close() } catch (x: IOException) { }; throw e } }
        }

        val factory: SocketFactory = object : SocketFactory() {
            override fun createSocket(): Socket = OneServerSocket()
            override fun createSocket(host: String, port: Int): Socket = throw NotHome(host)   // never by name: only the addresses checked above
            override fun createSocket(host: String, port: Int, localHost: InetAddress?, localPort: Int): Socket = throw NotHome(host)
            override fun createSocket(host: InetAddress, port: Int): Socket = open(host, port)
            override fun createSocket(address: InetAddress, port: Int, localAddress: InetAddress?, localPort: Int): Socket = open(address, port)
        }
    }

    fun beyond(host: String) = Beyond(host)

    /** Every address `host` stands for, all of them on the home network; NotHome otherwise. Sends nothing anywhere. */
    fun check(host: String): List<InetAddress> {
        val h = host.trim()
        if (h.isEmpty()) throw NotHome(host)
        literal(h)?.let { return if (home(it)) listOf(it) else throw NotHome(host) }
        val all = try { resolve(h.removePrefix("[").removeSuffix("]")) } catch (e: MoveError) { throw e } catch (e: Exception) { throw NotHome(host) }
        if (all.isEmpty() || !all.all(::home)) throw NotHome(host)
        return all
    }

    /** A connected socket to `host`, after the check. */
    fun connect(host: String, port: Int, timeoutMs: Int): Socket {
        var last: IOException? = null
        for (a in check(host)) {
            val s = GuardedSocket()
            try { s.connect(InetSocketAddress(a, port), timeoutMs); return s } catch (e: IOException) { try { s.close() } catch (x: IOException) { }; last = e }
        }
        throw last ?: NotHome(host)
    }

    /** True when something answers on that port within the time. Never throws. */
    fun open(host: String, port: Int, timeoutMs: Int = 1500): Boolean = try { connect(host, port, timeoutMs).close(); true } catch (e: Exception) { false }

    /** A socket that checks where it is going, and binds itself to the Wi-Fi network, before it connects. */
    inner class GuardedSocket : Socket() {
        override fun connect(endpoint: SocketAddress?, timeout: Int) {
            val ep = endpoint as? InetSocketAddress ?: throw NotHome(endpoint.toString())
            val target = if (ep.isUnresolved) InetSocketAddress(check(ep.hostString).first(), ep.port)
            else if (home(ep.address)) ep else throw NotHome(ep.address.hostAddress ?: ep.hostString)
            bind(this)
            super.connect(target, timeout)
        }
        override fun connect(endpoint: SocketAddress?) = connect(endpoint, 0)
    }

    /** For the libraries (smbj, Commons Net): every socket they make goes through the guard. */
    val factory: SocketFactory = object : SocketFactory() {
        override fun createSocket(): Socket = GuardedSocket()
        override fun createSocket(host: String, port: Int): Socket = connect(host, port, CONNECT_MS)
        override fun createSocket(host: String, port: Int, localHost: InetAddress?, localPort: Int): Socket = connect(host, port, CONNECT_MS)
        override fun createSocket(host: InetAddress, port: Int): Socket = connect(host.hostAddress ?: throw NotHome(host.toString()), port, CONNECT_MS)
        override fun createSocket(address: InetAddress, port: Int, localAddress: InetAddress?, localPort: Int): Socket = createSocket(address, port)
    }

    companion object {
        const val CONNECT_MS = 10_000
    }
}
