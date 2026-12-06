/* ARK Cleanup for Android: OneDrive as a drive (move-spec/SPEC.md "A cloud, signed in from a phone", "Cloud folders").
 *
 * Microsoft Graph, scope Files.ReadWrite.AppFolder: ARK Cleanup sees only its own folder (Apps › ARK Cleanup), which
 * stands for the "ARK Cleanup" folder every other drive has at its top.
 *
 *  - A file goes up in an upload session, in pieces that are multiples of 320 KiB. The session's address is kept in
 *    the journal before the first piece, so a cut upload carries on from what OneDrive says it holds.
 *  - The check asks OneDrive for the file's hash (sha256Hash, or quickXorHash where that is all it gives) instead of
 *    reading the file back.
 *  - The file's date is set when the session is made, so nothing needs changing afterwards.
 *  - Renaming is a PATCH, which the platform's HttpURLConnection cannot send on every Android version this app
 *    supports; it goes inside Graph's own JSON batch call instead.
 *  - A download is answered with an address on another Microsoft host: that address is followed by hand, without
 *    the sign-in (it carries its own short-lived permission).
 */
package co.immanuel.arkcleanup.net

import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DestInput
import co.immanuel.arkcleanup.core.DestWriter
import co.immanuel.arkcleanup.core.DriveFull
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.Refused
import co.immanuel.arkcleanup.core.RemoteHash
import co.immanuel.arkcleanup.core.SessionWriter
import co.immanuel.arkcleanup.core.UploadSessions
import org.json.JSONArray
import org.json.JSONObject
import java.io.InputStream
import java.time.Instant

class OneDriveDest(private val app: CloudApp, http: CloudHttp, session: CloudSession) : CloudDest(http, session), Dest, UploadSessions {
    override val kind = "onedrive"
    override val randomWrite = false
    override val measured get() = false
    override val wantsQuickXor get() = true
    private val api = app.endpoints.api
    private val json = mapOf("Content-Type" to "application/json")

    /** The address of a file or folder below the app folder, with what to do with it (":/content", "/children", …). */
    private fun item(rel: String, what: String = ""): String {
        val parts = below(rel)
        val root = "$api/me/drive/special/approot"
        if (parts.isEmpty()) return root + what.removePrefix(":")
        return root + ":/" + parts.joinToString("/") { CloudHttp.enc(it) } + (if (what.isEmpty()) "" else if (what.startsWith(":")) what else ":$what")
    }

    private fun fail(r: HttpReply): MoveError {
        val code = r.json().optJSONObject("error")?.optString("code") ?: ""
        return if (r.code == 507 || code == "quotaLimitReached" || code == "insufficientStorage") DriveFull() else CloudHttp.failure(r)
    }

    override fun connect() {
        val r = authed("GET", item("") + "?\$select=id")
        if (!r.ok) throw fail(r).let { if (it is Refused) DriveGone() else it }
    }

    override fun close() {}

    override fun free(): Long = try {
        val r = authed("GET", "$api/me/drive?\$select=quota")
        if (r.ok) r.json().optJSONObject("quota")?.let { if (it.has("remaining")) it.optLong("remaining", -1) else -1 } ?: -1 else -1
    } catch (e: DriveGone) { throw e } catch (e: MoveError) { -1 }

    override fun fs(): String? = null

    private fun meta(rel: String): JSONObject? {
        val r = authed("GET", item(rel) + "?\$select=name,size,file,folder")
        if (r.code == 404) return null
        if (!r.ok) throw fail(r)
        return r.json()
    }

    override fun size(rel: String): Long = meta(rel)?.let { if (it.has("folder")) -1 else it.optLong("size", -1) } ?: -1

    override fun remoteHash(rel: String): RemoteHash? {
        val m = meta(rel) ?: return null
        val h = m.optJSONObject("file")?.optJSONObject("hashes") ?: return null
        val size = m.optLong("size", -1)
        h.optString("sha256Hash").takeIf { it.isNotEmpty() }?.let { return RemoteHash("sha256", it.lowercase(), size) }
        h.optString("quickXorHash").takeIf { it.isNotEmpty() }?.let { return RemoteHash("quickxor", it, size) }
        return null
    }

    /** OneDrive makes the folders above a file by itself when the file arrives. */
    override fun makedirs(rel: String) {}

    override fun listDirs(rel: String): List<String> {
        val out = ArrayList<String>()
        var url: String? = item(rel, "/children") + "?\$select=name,folder&\$top=200"
        var pages = 0
        while (url != null && pages++ < 50) {
            if (!http.isOwn(url)) break
            val r = authed("GET", url)
            if (r.code == 404) break
            if (!r.ok) throw fail(r)
            val o = r.json()
            val a = o.optJSONArray("value") ?: JSONArray()
            for (i in 0 until a.length()) a.optJSONObject(i)?.let { if (it.has("folder")) out.add(it.optString("name")) }
            url = o.optString("@odata.nextLink").takeIf { it.isNotEmpty() }
        }
        return out
    }

    // -- upload sessions
    override fun sessionSize(session: String): Long {
        if (session.isEmpty() || session == EMPTY) return -1
        val r = http.call("GET", session, handedOut = true)
        if (!r.ok) { if (r.code == 404 || r.code == 410 || r.code == 400) return -1 else throw fail(r) }
        val next = r.json().optJSONArray("nextExpectedRanges")?.optString(0) ?: return -1
        return next.substringBefore('-').toLongOrNull() ?: -1
    }

    override fun dropSession(session: String) {
        if (session.isEmpty() || session == EMPTY) return
        try { http.call("DELETE", session, handedOut = true) } catch (e: MoveError) { /* it runs out by itself */ }
    }

    override fun openSession(rel: String, session: String, offset: Long, held: Long, size: Long, mtimeMs: Long): SessionWriter {
        var address = session
        if (address.isEmpty()) {
            if (size == 0L) address = EMPTY   // an upload session cannot make an empty file: finish() puts it in one call
            else {
                val body = JSONObject().put("item", JSONObject().put("@microsoft.graph.conflictBehavior", "replace")
                    .put("fileSystemInfo", JSONObject().put("lastModifiedDateTime", Instant.ofEpochMilli(mtimeMs).toString())))
                val r = authed("POST", item(rel, ":/createUploadSession"), json, body.toString().toByteArray(Charsets.UTF_8))
                if (!r.ok) throw fail(r)
                address = r.json().optString("uploadUrl").takeIf { it.isNotEmpty() } ?: throw DriveGone()
            }
        }
        return Writer(rel, address, offset, maxOf(held, offset), size)
    }

    private inner class Writer(private val rel: String, override val session: String, from: Long, private var sent: Long, private val size: Long) : SessionWriter {
        /** Bytes the mover gives again that OneDrive already holds. */
        private var skip = sent - from
        private val buf = ByteArray(PIECE + 4 * 1024 * 1024 + 16)
        private var n = 0
        private var finished = false

        private fun put(len: Int) {
            val r = http.call("PUT", session, mapOf("Content-Range" to "bytes $sent-${sent + len - 1}/$size"), buf, 0, len, handedOut = true)
            when {
                r.code == 202 -> {}
                r.code == 200 || r.code == 201 -> finished = true
                r.code == 404 || r.code == 410 || r.code == 416 || r.code == 409 -> throw DriveGone()   // the next try asks what OneDrive holds
                else -> throw fail(r).let { if (it is Refused) DriveGone() else it }
            }
            sent += len
            System.arraycopy(buf, len, buf, 0, n - len)
            n -= len
        }

        override fun write(b: ByteArray, off: Int, len: Int) {
            var o = off
            var l = len
            if (skip > 0) { val s = minOf(skip, l.toLong()).toInt(); skip -= s; o += s; l -= s }
            while (l > 0) {
                val k = minOf(l, buf.size - n)
                System.arraycopy(b, o, buf, n, k)
                n += k; o += k; l -= k
                while (n >= PIECE && sent + n < size) put(PIECE)            // never the last piece here: finish() sends it
                if (n == buf.size) put(PIECE)
            }
        }

        /** Pieces are sent whole, so not every byte is with OneDrive yet: resuming asks it what it holds. */
        override fun commit(): Boolean = false

        override fun finish() {
            if (session == EMPTY) {
                val r = authed("PUT", item(rel, ":/content"), mapOf("Content-Type" to "application/octet-stream"), ByteArray(0))
                if (!r.ok) throw fail(r)
                return
            }
            while (n > PIECE && sent + PIECE < size) put(PIECE)
            if (n > 0) put(n)
            if (!finished) throw DriveGone()
        }

        override fun close() {}
    }

    // -- the rest
    override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter = throw Refused()   // files go up in sessions (the mover knows)

    override fun read(rel: String, offset: Long): InputStream {
        val range = if (offset > 0) mapOf("Range" to "bytes=$offset-") else emptyMap()
        var (r, ins) = http.open(item(rel, ":/content"), range + ("Authorization" to "Bearer " + session.token()))
        if (r.code == 401) { val again = http.open(item(rel, ":/content"), range + ("Authorization" to "Bearer " + session.token(force = true))); r = again.first; ins = again.second }
        var hops = 0
        while (ins == null && r.code in setOf(301, 302, 303, 307, 308) && hops++ < 3) {
            val to = r.header("Location") ?: throw DriveGone()
            val next = http.open(to, range, handedOut = true)     // Microsoft's download host: no sign-in is sent there
            r = next.first; ins = next.second
        }
        if (ins == null) throw if (r.code == 404) Refused(co.immanuel.arkcleanup.core.Reasons.MISMATCH) else fail(r)
        if (offset > 0 && r.code == 200) skip(ins, offset)        // the host ignored the range
        return DestInput(ins) { DriveGone(it) }
    }

    override fun rename(src: String, dst: String) {
        val from = below(src)
        val to = below(dst)
        if (from.isEmpty() || to.isEmpty() || from.dropLast(1) != to.dropLast(1)) throw Refused()
        val req = JSONObject().put("id", "1").put("method", "PATCH").put("url", item(src).removePrefix(api)).put("headers", JSONObject().put("Content-Type", "application/json"))
            .put("body", JSONObject().put("name", to.last()))
        val r = authed("POST", "$api/\$batch", json, JSONObject().put("requests", JSONArray().put(req)).toString().toByteArray(Charsets.UTF_8))
        if (!r.ok) throw fail(r)
        val one = r.json().optJSONArray("responses")?.optJSONObject(0) ?: throw DriveGone()
        val status = one.optInt("status", 0)
        if (status !in 200..299) throw if (status == 429 || status >= 500) DriveGone() else Refused()
    }

    override fun delete(rel: String) {
        val r = authed("DELETE", item(rel))
        if (!r.ok && r.code != 404) throw fail(r)
    }

    /** The date was given when the upload session was made. */
    override fun setMtime(rel: String, mtimeMs: Long) {}

    override fun readText(rel: String): String? {
        if (size(rel) < 0) return null
        return try { read(rel, 0).use { it.readBytes().toString(Charsets.UTF_8) } } catch (e: DriveGone) { throw e } catch (e: co.immanuel.arkcleanup.core.SignIn) { throw e } catch (e: MoveError) { null }
    }

    override fun writeText(rel: String, text: String) {
        val r = authed("PUT", item(rel, ":/content"), mapOf("Content-Type" to "text/plain"), text.toByteArray(Charsets.UTF_8))
        if (!r.ok) throw fail(r)
    }

    companion object {
        /** Ten times 320 KiB: every piece but a file's last must be a multiple of 320 KiB. */
        const val PIECE = 10 * 320 * 1024
        private const val EMPTY = "empty"
    }
}
