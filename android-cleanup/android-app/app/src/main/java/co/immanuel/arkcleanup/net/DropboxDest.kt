/* ARK Cleanup for Android: Dropbox as a drive (move-spec/SPEC.md "A cloud, signed in from a phone", "Cloud folders").
 *
 * An "App folder" Dropbox app: ARK Cleanup sees only its own folder (Apps › ARK Cleanup), which stands for the
 * "ARK Cleanup" folder every other drive has at its top.
 *
 *  - A file goes up in an upload session, one of the mover's 4 MiB chunks at a time. The session's id is kept in the
 *    journal before the first chunk, so a cut upload carries on from what Dropbox says it holds.
 *  - The check asks Dropbox for the file's content_hash (the SHA-256 of its 4 MiB blocks' SHA-256s, which the mover
 *    has from its own chunk hashes) instead of reading the file back.
 *  - The file's date is given when the session is finished.
 */
package co.immanuel.arkcleanup.net

import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DestInput
import co.immanuel.arkcleanup.core.DestWriter
import co.immanuel.arkcleanup.core.DriveFull
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.Reasons
import co.immanuel.arkcleanup.core.Refused
import co.immanuel.arkcleanup.core.RemoteHash
import co.immanuel.arkcleanup.core.SessionWriter
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.core.UploadSessions
import org.json.JSONObject
import java.io.InputStream
import java.time.Instant

class DropboxDest(private val app: CloudApp, http: CloudHttp, session: CloudSession) : CloudDest(http, session), Dest, UploadSessions {
    override val kind = "dropbox"
    override val randomWrite = false
    override val measured get() = false
    private val api = app.endpoints.api
    private val content = app.endpoints.content
    private val json = mapOf("Content-Type" to "application/json")

    /** Dropbox's name for a place below the app folder: "" for the folder itself, else "/a/b". */
    private fun path(rel: String): String = below(rel).joinToString("") { "/$it" }

    /** JSON for the Dropbox-API-Arg header: every character outside plain ASCII written as \uXXXX, as Dropbox asks. */
    private fun arg(o: JSONObject): String {
        val sb = StringBuilder()
        for (ch in o.toString()) if (ch.code in 0x20..0x7e) sb.append(ch) else sb.append("\\u%04x".format(ch.code))
        return sb.toString()
    }

    /** The error's name, e.g. "path/not_found" or "incorrect_offset". */
    private fun tag(r: HttpReply): String = r.json().optString("error_summary")

    private fun fail(r: HttpReply): MoveError {
        val t = tag(r)
        return when {
            "insufficient_space" in t || "insufficient_quota" in t || r.code == 507 -> DriveFull()
            r.code == 409 -> Refused()
            else -> CloudHttp.failure(r)
        }
    }

    private fun rpc(what: String, body: JSONObject?): HttpReply =
        authed("POST", "$api/$what", json, (body?.toString() ?: "null").toByteArray(Charsets.UTF_8))   // "null": a call without arguments, as Dropbox asks

    private fun up(what: String, a: JSONObject, body: ByteArray, off: Int = 0, len: Int = body.size): HttpReply =
        authed("POST", "$content/$what", mapOf("Dropbox-API-Arg" to arg(a), "Content-Type" to "application/octet-stream"), body, off, len)

    override fun connect() {
        val r = rpc("users/get_space_usage", null)
        if (!r.ok) throw fail(r).let { if (it is Refused) DriveGone() else it }
    }

    override fun close() {}

    override fun free(): Long = try {
        val r = rpc("users/get_space_usage", null)
        val o = r.json()
        val allocated = o.optJSONObject("allocation")?.let { if (it.has("allocated")) it.optLong("allocated", -1) else -1 } ?: -1
        if (r.ok && allocated >= 0 && o.has("used")) (allocated - o.optLong("used", 0)).coerceAtLeast(0) else -1
    } catch (e: DriveGone) { throw e } catch (e: MoveError) { -1 }

    override fun fs(): String? = null

    private fun meta(rel: String): JSONObject? {
        val p = path(rel)
        if (p.isEmpty()) return JSONObject().put(".tag", "folder")
        val r = rpc("files/get_metadata", JSONObject().put("path", p))
        if (r.code == 409 && "not_found" in tag(r)) return null
        if (!r.ok) throw fail(r)
        return r.json()
    }

    override fun size(rel: String): Long = meta(rel)?.let { if (it.optString(".tag") == "file") it.optLong("size", -1) else -1 } ?: -1

    override fun remoteHash(rel: String): RemoteHash? {
        val m = meta(rel) ?: return null
        val h = m.optString("content_hash").takeIf { it.isNotEmpty() && m.optString(".tag") == "file" } ?: return null
        return RemoteHash("dropbox", h.lowercase(), m.optLong("size", -1))
    }

    /** Dropbox makes the folders above a file by itself when the file arrives. */
    override fun makedirs(rel: String) {}

    override fun listDirs(rel: String): List<String> {
        val out = ArrayList<String>()
        var r = rpc("files/list_folder", JSONObject().put("path", path(rel)).put("recursive", false))
        var pages = 0
        while (true) {
            if (r.code == 409 && "not_found" in tag(r)) break
            if (!r.ok) throw fail(r)
            val o = r.json()
            val a = o.optJSONArray("entries")
            if (a != null) for (i in 0 until a.length()) a.optJSONObject(i)?.let { if (it.optString(".tag") == "folder") out.add(it.optString("name")) }
            if (!o.optBoolean("has_more") || pages++ > 50) break
            r = rpc("files/list_folder/continue", JSONObject().put("cursor", o.optString("cursor")))
        }
        return out
    }

    // -- upload sessions
    /** Dropbox has no "how far is it" call: an empty append at offset 0 is answered with the right offset when there is more. */
    override fun sessionSize(session: String): Long {
        if (session.isEmpty()) return -1
        val r = up("files/upload_session/append_v2", JSONObject().put("cursor", JSONObject().put("session_id", session).put("offset", 0)).put("close", false), ByteArray(0))
        if (r.ok) return 0
        if (r.code == 409) {
            val e = r.json().optJSONObject("error")
            if (e?.optString(".tag") == "incorrect_offset") return e.optLong("correct_offset", -1)
            return -1                                // not_found, closed, …: the upload starts again
        }
        throw fail(r)
    }

    /** Dropbox forgets an unfinished session by itself; there is nothing to call. */
    override fun dropSession(session: String) {}

    override fun openSession(rel: String, session: String, offset: Long, held: Long, size: Long, mtimeMs: Long): SessionWriter {
        var id = session
        if (id.isEmpty()) {
            val r = up("files/upload_session/start", JSONObject().put("close", false), ByteArray(0))
            if (!r.ok) throw fail(r)
            id = r.json().optString("session_id").takeIf { it.isNotEmpty() } ?: throw DriveGone()
        }
        return Writer(rel, id, offset, maxOf(held, offset), mtimeMs)
    }

    private fun commit(rel: String, mtimeMs: Long): JSONObject = JSONObject().put("path", path(rel)).put("mode", "overwrite").put("mute", true)
        .put("client_modified", Instant.ofEpochMilli(mtimeMs / 1000 * 1000).toString())

    private inner class Writer(private val rel: String, override val session: String, from: Long, private var sent: Long, private val mtimeMs: Long) : SessionWriter {
        /** Bytes the mover gives again that Dropbox already holds. */
        private var skip = sent - from

        override fun write(b: ByteArray, off: Int, len: Int) {
            var o = off
            var l = len
            if (skip > 0) { val s = minOf(skip, l.toLong()).toInt(); skip -= s; o += s; l -= s }
            if (l == 0) return
            val r = up("files/upload_session/append_v2", JSONObject().put("cursor", JSONObject().put("session_id", session).put("offset", sent)).put("close", false), b, o, l)
            if (!r.ok) throw if (r.code == 409) DriveGone() else fail(r)   // a wrong offset or a lost session: the next try asks what Dropbox holds
            sent += l
        }

        /** Dropbox answered the append: it has every byte written so far. */
        override fun commit(): Boolean = true

        override fun finish() {
            val r = up("files/upload_session/finish", JSONObject().put("cursor", JSONObject().put("session_id", session).put("offset", sent)).put("commit", commit(rel, mtimeMs)), ByteArray(0))
            if (!r.ok) throw fail(r).let { if (it is Refused && "incorrect_offset" in tag(r)) DriveGone() else it }
        }

        override fun close() {}
    }

    // -- the rest
    override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter = throw Refused()   // files go up in sessions (the mover knows)

    override fun read(rel: String, offset: Long): InputStream {
        val base = mapOf("Dropbox-API-Arg" to arg(JSONObject().put("path", path(rel)))) + (if (offset > 0) mapOf("Range" to "bytes=$offset-") else emptyMap())
        var (r, ins) = http.open("$content/files/download", base + ("Authorization" to "Bearer " + session.token()), method = "POST")
        if (r.code == 401) { val again = http.open("$content/files/download", base + ("Authorization" to "Bearer " + session.token(force = true)), method = "POST"); r = again.first; ins = again.second }
        if (r.code == 401) throw SignIn()
        if (r.code == 416) return DestInput(ByteArray(0).inputStream()) { DriveGone(it) }   // asked to start at the very end
        if (ins == null) throw if (r.code == 409) Refused(Reasons.MISMATCH) else fail(r)
        if (offset > 0 && r.code == 200) skip(ins, offset)
        return DestInput(ins) { DriveGone(it) }
    }

    override fun rename(src: String, dst: String) {
        val r = rpc("files/move_v2", JSONObject().put("from_path", path(src)).put("to_path", path(dst)).put("autorename", false))
        if (!r.ok) throw fail(r)
    }

    override fun delete(rel: String) {
        val r = rpc("files/delete_v2", JSONObject().put("path", path(rel)))
        if (!r.ok && !(r.code == 409 && "not_found" in tag(r))) throw fail(r)
    }

    /** The date was given when the upload was finished. */
    override fun setMtime(rel: String, mtimeMs: Long) {}

    override fun readText(rel: String): String? {
        if (size(rel) < 0) return null
        return try { read(rel, 0).use { it.readBytes().toString(Charsets.UTF_8) } } catch (e: DriveGone) { throw e } catch (e: SignIn) { throw e } catch (e: MoveError) { null }
    }

    /** A small file in one go: a session started with the whole text and finished over the old file. */
    override fun writeText(rel: String, text: String) {
        val b = text.toByteArray(Charsets.UTF_8)
        val start = up("files/upload_session/start", JSONObject().put("close", true), b)
        if (!start.ok) throw fail(start)
        val id = start.json().optString("session_id").takeIf { it.isNotEmpty() } ?: throw DriveGone()
        val r = up("files/upload_session/finish", JSONObject().put("cursor", JSONObject().put("session_id", id).put("offset", b.size)).put("commit", commit(rel, System.currentTimeMillis())), ByteArray(0))
        if (!r.ok) throw fail(r)
    }
}
