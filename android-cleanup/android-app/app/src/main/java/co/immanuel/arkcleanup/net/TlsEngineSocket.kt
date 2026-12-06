/* ARK Cleanup for Android: TLS over a socket that is already connected, driven by an SSLEngine.
 *
 * Why not an SSLSocket: an FTPS data connection has to offer the control connection's TLS session again (many servers
 * refuse it otherwise; move-spec/SPEC.md "Servers beyond home"). The platform finds a session to offer by host and
 * port. An SSLSocket laid over a connected socket always uses that socket's real port, which for a data connection is
 * never the control connection's. An SSLEngine is told its host and port by its caller, so here it is told the control
 * connection's, and the platform's own session cache does the rest. No hidden API, no reflection.
 *
 * Blocking, one reader and one writer, as Commons Net uses a data connection.
 */
package co.immanuel.arkcleanup.net

import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.Socket
import java.nio.ByteBuffer
import javax.net.ssl.SSLEngine
import javax.net.ssl.SSLEngineResult.HandshakeStatus
import javax.net.ssl.SSLEngineResult.Status
import javax.net.ssl.SSLException

internal class TlsEngineSocket(private val raw: Socket, private val engine: SSLEngine) : Socket() {
    private val rin = raw.getInputStream()
    private val rout = raw.getOutputStream()
    private var netIn: ByteBuffer = ByteBuffer.allocate(engine.session.packetBufferSize + 1024).apply { flip() }     // read mode
    private var netOut: ByteBuffer = ByteBuffer.allocate(engine.session.packetBufferSize + 1024)
    private var appIn: ByteBuffer = ByteBuffer.allocate(engine.session.applicationBufferSize + 1024).apply { flip() } // read mode
    private val empty = ByteBuffer.allocate(0)
    private val lock = Any()
    @Volatile private var closed = false
    private var eof = false
    /** This side sent data: closing waits for the server to have all of it. */
    private var wrote = false

    /** The id of the session this connection ended up with (the control connection's, when it was taken up again). */
    val sessionId: ByteArray get() = engine.session.id

    fun handshake() = synchronized(lock) {
        engine.beginHandshake()
        drive()
    }

    private fun send() {
        netOut.flip()
        if (netOut.hasRemaining()) { rout.write(netOut.array(), netOut.arrayOffset() + netOut.position(), netOut.remaining()); rout.flush() }
        netOut.clear()
    }

    /** Reads more of the server's bytes; false at the end of the stream. */
    private fun fill(): Boolean {
        netIn.compact()
        try {
            if (!netIn.hasRemaining()) netIn = ByteBuffer.allocate(netIn.capacity() * 2).also { b -> netIn.flip(); b.put(netIn) }
            val n = rin.read(netIn.array(), netIn.arrayOffset() + netIn.position(), netIn.remaining())
            if (n < 0) return false
            netIn.position(netIn.position() + n)
            return true
        } finally { netIn.flip() }
    }

    private fun wrapOnce(src: ByteBuffer): Status {
        while (true) {
            val r = engine.wrap(src, netOut)
            if (r.status == Status.BUFFER_OVERFLOW) {
                if (netOut.position() > 0) send() else netOut = ByteBuffer.allocate(netOut.capacity() * 2)
                continue
            }
            send()
            return r.status
        }
    }

    /** One unwrap into appIn (kept in read mode). Returns its status; BUFFER_UNDERFLOW has already read more. */
    private fun unwrapOnce(): Status {
        while (true) {
            appIn.compact()
            val r = try { engine.unwrap(netIn, appIn) } finally { appIn.flip() }
            when (r.status) {
                Status.BUFFER_OVERFLOW -> {
                    if (appIn.hasRemaining()) return Status.OK          // the reader empties it first
                    appIn = ByteBuffer.allocate(appIn.capacity() * 2).apply { flip() }
                }
                Status.BUFFER_UNDERFLOW -> { if (!fill()) { eof = true; return Status.CLOSED }; }
                else -> return r.status
            }
        }
    }

    /** Does whatever the handshake needs next, until it needs nothing. */
    private fun drive() {
        while (true) {
            when (engine.handshakeStatus) {
                HandshakeStatus.NEED_WRAP -> if (wrapOnce(empty) == Status.CLOSED) return
                HandshakeStatus.NEED_UNWRAP -> if (unwrapOnce() == Status.CLOSED) { if (eof) throw SSLException("the server closed the connection during the TLS handshake"); return }
                HandshakeStatus.NEED_TASK -> while (true) { (engine.delegatedTask ?: break).run() }
                else -> return   // FINISHED, NOT_HANDSHAKING (and NEED_UNWRAP_AGAIN, which only DTLS uses)
            }
        }
    }

    private val input = object : InputStream() {
        override fun read(): Int { val one = ByteArray(1); return if (read(one, 0, 1) <= 0) -1 else one[0].toInt() and 0xff }
        override fun read(b: ByteArray, off: Int, len: Int): Int = synchronized(lock) {
            if (len == 0) return 0
            while (!appIn.hasRemaining()) {
                if (eof || closed || engine.isInboundDone) return -1
                if (unwrapOnce() == Status.CLOSED && !appIn.hasRemaining()) return -1
                drive()
            }
            val n = minOf(len, appIn.remaining())
            appIn.get(b, off, n)
            n
        }
        override fun close() = this@TlsEngineSocket.close()
    }

    private val output = object : OutputStream() {
        override fun write(b: Int) = write(byteArrayOf(b.toByte()), 0, 1)
        override fun write(b: ByteArray, off: Int, len: Int) = synchronized(lock) {
            if (closed) throw IOException("closed")
            if (len > 0) wrote = true
            val src = ByteBuffer.wrap(b, off, len)
            while (src.hasRemaining()) {
                if (wrapOnce(src) == Status.CLOSED) throw IOException("the connection was closed")
                drive()
            }
        }
        override fun flush() = rout.flush()
        override fun close() = this@TlsEngineSocket.close()
    }

    override fun getInputStream(): InputStream = input
    override fun getOutputStream(): OutputStream = output

    /**
     * Says goodbye properly (close_notify), so the server knows the file is whole, waits for the server to close its
     * side (see [drain]), then closes the connection.
     */
    override fun close() {
        synchronized(lock) {
            if (closed) return
            closed = true
            try {
                engine.closeOutbound()
                var turns = 0
                while (!engine.isOutboundDone && turns++ < 8) if (wrapOnce(empty) == Status.CLOSED) break
            } catch (e: IOException) { /* the other side is gone already */ }
            try { raw.shutdownOutput() } catch (e: IOException) { }
            drain()
            try { raw.close() } catch (e: IOException) { }
        }
    }

    /**
     * Reads, and drops, whatever the server still sends, until it closes its side too. A connection closed with unread
     * bytes in it is reset, and a reset throws away what this side had not sent yet: the end of the file. A TLS 1.3
     * server sends session tickets after the handshake, which an upload never reads, so big uploads lost their end and
     * the server answered 426. The server closes only after it has read the goodbye, so this also waits until the file
     * has reached it. A download closed early reads at most [EARLY_CAP] more bytes and is then reset, as before.
     */
    private fun drain() {
        if (eof) return
        val cap = if (wrote) Long.MAX_VALUE else EARLY_CAP
        val until = System.nanoTime() + DRAIN_MS * 1_000_000L
        val buf = ByteArray(16 * 1024)
        var got = 0L
        try {
            while (got <= cap) {
                val left = (until - System.nanoTime()) / 1_000_000L
                if (left <= 0) break
                raw.soTimeout = left.toInt()
                val n = rin.read(buf)
                if (n < 0) break
                got += n
            }
        } catch (e: IOException) { /* timed out or reset: there is nothing more to wait for */ }
    }

    override fun isClosed(): Boolean = closed
    override fun isConnected(): Boolean = raw.isConnected
    override fun getInetAddress(): InetAddress? = raw.inetAddress
    override fun getPort(): Int = raw.port
    override fun getLocalAddress(): InetAddress? = raw.localAddress
    override fun getLocalPort(): Int = raw.localPort
    override fun setSoTimeout(timeout: Int) { raw.soTimeout = timeout }
    override fun getSoTimeout(): Int = raw.soTimeout
    override fun setSendBufferSize(size: Int) { raw.sendBufferSize = size }
    override fun setReceiveBufferSize(size: Int) { raw.receiveBufferSize = size }
    override fun shutdownOutput() { /* close() sends the goodbye */ }
    override fun shutdownInput() { }

    private companion object {
        /** The longest the goodbye waits for the server to read what is still on its way and close its side. */
        const val DRAIN_MS = 60_000L
        const val EARLY_CAP = 256 * 1024L
    }
}
