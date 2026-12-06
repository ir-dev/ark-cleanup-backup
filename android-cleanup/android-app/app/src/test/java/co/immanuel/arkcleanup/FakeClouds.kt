package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.sha256
import co.immanuel.arkcleanup.net.CloudApp
import co.immanuel.arkcleanup.net.CloudEndpoints
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.Closeable
import java.io.InputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder
import java.security.MessageDigest
import java.util.Base64
import java.util.Collections
import java.util.concurrent.ConcurrentHashMap
import kotlin.concurrent.thread

class Req(val method: String, val target: String, val headers: Map<String, String>, val body: ByteArray) {
    val path: String get() = URLDecoder.decode(target.substringBefore('?').replace("+", "%2B"), "UTF-8")
    val bearer: String? get() = headers["authorization"]?.removePrefix("Bearer ")
    fun form(): Map<String, String> = body.toString(Charsets.UTF_8).split('&').filter { '=' in it }.associate { URLDecoder.decode(it.substringBefore('='), "UTF-8") to URLDecoder.decode(it.substringAfter('='), "UTF-8") }
    fun json(): JSONObject = JSONObject(body.toString(Charsets.UTF_8))
}

class Res(val code: Int, val body: ByteArray = ByteArray(0), val headers: Map<String, String> = emptyMap()) {
    constructor(code: Int, o: JSONObject) : this(code, o.toString().toByteArray(Charsets.UTF_8), mapOf("Content-Type" to "application/json"))
}

/**
 * A very small HTTP/1.1 server on this computer (the JDK's own is not on Android's class path): one request per
 * connection. `cut` may tell it to stop reading a request's body after so many bytes and drop the connection, as a
 * network that went away would.
 */
open class MiniHttp : Closeable {
    private val server = ServerSocket(0, 50, InetAddress.getByName("127.0.0.1"))
    val base: String get() = "http://127.0.0.1:${server.localPort}"
    val seen: MutableList<String> = Collections.synchronizedList(ArrayList<String>())
    /** Called with the request line and headers before the body is read: bytes of body to take before dropping the connection, or null. */
    @Volatile var cut: ((method: String, target: String, headers: Map<String, String>) -> Long?)? = null
    /** What arrived of a body that was cut. */
    @Volatile var onCut: ((target: String, got: ByteArray) -> Unit)? = null

    init {
        thread(isDaemon = true) {
            while (true) {
                val s = try { server.accept() } catch (e: Exception) { break }
                thread(isDaemon = true) { try { s.use { one(it) } } catch (e: Exception) { /* the client went away */ } }
            }
        }
    }

    override fun close() { try { server.close() } catch (e: Exception) { } }

    open fun handle(r: Req): Res = Res(404)

    private fun line(ins: InputStream): String? {
        val b = ByteArrayOutputStream()
        while (true) {
            val c = ins.read()
            if (c < 0) return if (b.size() == 0) null else b.toString("UTF-8")
            if (c == '\n'.code) return b.toString("UTF-8").trimEnd('\r')
            b.write(c)
        }
    }

    private fun one(s: Socket) {
        val ins = s.getInputStream().buffered()
        val first = line(ins) ?: return
        val (method, target) = first.split(' ').let { it[0] to it[1] }
        val headers = HashMap<String, String>()
        while (true) { val l = line(ins) ?: break; if (l.isEmpty()) break; headers[l.substringBefore(':').trim().lowercase()] = l.substringAfter(':').trim() }
        val len = headers["content-length"]?.toIntOrNull() ?: 0
        val stopAt = cut?.invoke(method, target, headers)
        val body = ByteArray(len)
        var got = 0
        val want = if (stopAt != null) minOf(stopAt, len.toLong()).toInt() else len
        while (got < want) { val n = ins.read(body, got, want - got); if (n < 0) break; got += n }
        seen.add("$method ${target.substringBefore('?')}")
        if (stopAt != null) { onCut?.invoke(target, body.copyOf(got)); s.setSoLinger(true, 0); return }   // dropped: no answer
        val res = try { handle(Req(method, target, headers, body)) } catch (e: Exception) { Res(500, (e.toString()).toByteArray()) }
        val out = s.getOutputStream()
        val head = StringBuilder("HTTP/1.1 ${res.code} X\r\nConnection: close\r\nContent-Length: ${res.body.size}\r\n")
        for ((k, v) in res.headers) head.append("$k: $v\r\n")
        out.write(head.append("\r\n").toString().toByteArray(Charsets.UTF_8)); out.write(res.body); out.flush()
    }
}

/** What both fake clouds share: the sign-in, the files, and a way to spoil things. */
abstract class FakeCloud : MiniHttp() {
    class Stored(val bytes: ByteArray, val mtime: String)
    val files = ConcurrentHashMap<String, Stored>()          // "/DCIM/a.jpg" below the app folder
    val problems: MutableList<String> = Collections.synchronizedList(ArrayList<String>())
    val clientId = "test-client-id"
    val redirect = "co.immanuel.arkcleanup://oauth/test"
    private var codes = HashMap<String, String>()            // code -> challenge
    @Volatile var access = ""
    @Volatile var refresh = ""
    private var n = 0
    /** Microsoft replaces the refresh token every time; Dropbox keeps it. */
    abstract val rotates: Boolean
    /** Free bytes the cloud says it has. */
    @Volatile var quota = 5_000_000_000L
    /** Refuse the next finished upload: the cloud is full. */
    @Volatile var full = false
    /** Spoil this many finished uploads of files (not the small text files): one byte differs from what was sent. */
    @Volatile var spoil = 0
    @Volatile var sessionsMade = 0
    @Volatile var bytesTaken = 0L

    abstract val app: CloudApp

    /** What the browser does: the person signs in, and the cloud sends the browser back with a code. */
    fun browser(url: String): Map<String, String> {
        val q = url.substringAfter('?').split('&').associate { URLDecoder.decode(it.substringBefore('='), "UTF-8") to URLDecoder.decode(it.substringAfter('='), "UTF-8") }
        check(q["client_id"] == clientId && q["response_type"] == "code" && q["redirect_uri"] == redirect && q["code_challenge_method"] == "S256") { "bad sign-in address: $q" }
        check("client_secret" !in q)
        val code = "code-" + (++n)
        synchronized(this) { codes[code] = q.getValue("code_challenge") }
        return mapOf("code" to code, "state" to q.getValue("state")) + q.filterKeys { it == "scope" || it == "token_access_type" }
    }

    protected fun token(r: Req): Res {
        val f = r.form()
        if ("client_secret" in f) problems.add("a client secret was sent")
        if (f["client_id"] != clientId) return Res(400, JSONObject().put("error", "invalid_client"))
        when (f["grant_type"]) {
            "authorization_code" -> {
                val challenge = synchronized(this) { codes.remove(f["code"]) } ?: return Res(400, JSONObject().put("error", "invalid_grant"))
                val made = Base64.getUrlEncoder().withoutPadding().encodeToString(MessageDigest.getInstance("SHA-256").digest((f["code_verifier"] ?: "").toByteArray()))
                if (made != challenge || f["redirect_uri"] != redirect) return Res(400, JSONObject().put("error", "invalid_grant"))
                refresh = "rt-" + (++n)
            }
            "refresh_token" -> {
                if (refresh.isEmpty() || f["refresh_token"] != refresh) return Res(400, JSONObject().put("error", "invalid_grant"))
                if (rotates) refresh = "rt-" + (++n)
            }
            else -> return Res(400, JSONObject().put("error", "unsupported_grant_type"))
        }
        access = "at-" + (++n)
        val o = JSONObject().put("access_token", access).put("expires_in", 3600).put("token_type", "bearer")
        if (rotates || f["grant_type"] == "authorization_code") o.put("refresh_token", refresh)
        return Res(200, o)
    }

    protected fun signedIn(r: Req): Boolean = access.isNotEmpty() && r.bearer == access

    protected fun store(path: String, bytes: ByteArray, mtime: String, small: Boolean = false) {
        var b = bytes
        if (!small && spoil > 0 && b.isNotEmpty()) { spoil--; b = b.copyOf(); b[b.size / 2] = (b[b.size / 2] + 1).toByte() }
        files[path] = Stored(b, mtime)
    }

    protected fun children(dir: String): Pair<Set<String>, Set<String>> {   // folders, files
        val pre = if (dir.isEmpty() || dir == "/") "/" else dir.trimEnd('/') + "/"
        val folders = HashSet<String>(); val here = HashSet<String>()
        for (p in files.keys) if (p.startsWith(pre)) { val rest = p.substring(pre.length); if ('/' in rest) folders.add(rest.substringBefore('/')) else here.add(rest) }
        return folders to here
    }

    protected fun isFolder(path: String) = path.isEmpty() || path == "/" || files.keys.any { it.startsWith(path.trimEnd('/') + "/") }

    protected fun range(r: Req, b: ByteArray): Res {
        val from = r.headers["range"]?.removePrefix("bytes=")?.substringBefore('-')?.toIntOrNull()
        if (from == null) return Res(200, b)
        if (from >= b.size) return Res(416)
        return Res(206, b.copyOfRange(from, b.size), mapOf("Content-Range" to "bytes $from-${b.size - 1}/${b.size}"))
    }
}

/** Microsoft Graph, as far as ARK Cleanup uses it. */
class FakeOneDrive : FakeCloud() {
    override val rotates = true
    /** "sha256", "quickxor" or "none": which hash OneDrive gives for a file. */
    @Volatile var hashes = "sha256"
    private class Up(val path: String, val mtime: String) { val got = ByteArrayOutputStream(); var size = -1L }
    private val ups = ConcurrentHashMap<String, Up>()
    private val downloads = ConcurrentHashMap<String, String>()
    private var n = 0
    private val root = "/v1.0/me/drive/special/approot"
    override val app: CloudApp get() = CloudApp.oneDrive(clientId, redirect, CloudEndpoints("$base/authorize", "$base/token", "$base/v1.0"))

    private fun item(path: String): JSONObject? {
        val f = files[path]
        if (f == null) return if (isFolder(path)) JSONObject().put("name", path.substringAfterLast('/')).put("folder", JSONObject()) else null
        val h = JSONObject()
        if (hashes == "sha256") h.put("sha256Hash", sha256(f.bytes).uppercase())
        if (hashes != "none") h.put("quickXorHash", MoveCore.quickXorHash(f.bytes))
        return JSONObject().put("name", path.substringAfterLast('/')).put("size", f.bytes.size).put("file", JSONObject().put("hashes", h))
            .put("fileSystemInfo", JSONObject().put("lastModifiedDateTime", f.mtime))
    }

    override fun handle(r: Req): Res {
        val p = r.path
        if (p == "/token") return token(r)
        if (p.startsWith("/up/")) {
            if (r.headers.containsKey("authorization")) problems.add("the sign-in was sent to an upload address")
            val id = p.removePrefix("/up/")
            val u = ups[id] ?: return Res(404)
            when (r.method) {
                "GET" -> return Res(200, JSONObject().put("nextExpectedRanges", JSONArray().put("${u.got.size()}-")))
                "DELETE" -> { ups.remove(id); return Res(204) }
                "PUT" -> {
                    val cr = r.headers["content-range"] ?: return Res(400)
                    val from = cr.removePrefix("bytes ").substringBefore('-').toLong()
                    val to = cr.substringAfter('-').substringBefore('/').toLong()
                    val total = cr.substringAfter('/').toLong()
                    if (from != u.got.size().toLong()) return Res(416, JSONObject().put("nextExpectedRanges", JSONArray().put("${u.got.size()}-")))
                    if (u.size < 0) u.size = total
                    if (to - from + 1 != r.body.size.toLong() || total != u.size) return Res(400)
                    val last = to + 1 == total
                    if (!last && r.body.size % (320 * 1024) != 0) { problems.add("a piece of ${r.body.size} bytes is not a multiple of 320 KiB"); return Res(400) }
                    if (last && full) return Res(507, JSONObject().put("error", JSONObject().put("code", "quotaLimitReached")))
                    u.got.write(r.body); bytesTaken += r.body.size
                    if (!last) return Res(202, JSONObject().put("nextExpectedRanges", JSONArray().put("${u.got.size()}-")))
                    ups.remove(id)
                    store(u.path, u.got.toByteArray(), u.mtime)
                    return Res(201, item(u.path)!!)
                }
            }
            return Res(405)
        }
        if (p.startsWith("/dl/")) {
            if (r.headers.containsKey("authorization")) problems.add("the sign-in was sent to a download address")
            val f = files[downloads[p.removePrefix("/dl/")] ?: return Res(404)] ?: return Res(404)
            return range(r, f.bytes)
        }
        if (!signedIn(r)) return Res(401, JSONObject().put("error", JSONObject().put("code", "InvalidAuthenticationToken")))
        if (p == "/v1.0/me/drive") return Res(200, JSONObject().put("quota", JSONObject().put("remaining", quota)))
        if (p == "/v1.0/\$batch") {
            val q = r.json().getJSONArray("requests").getJSONObject(0)
            if (q.getString("method") != "PATCH") return Res(400)
            val from = URLDecoder.decode(q.getString("url").replace("+", "%2B"), "UTF-8").removePrefix("/me/drive/special/approot:")
            val to = from.substringBeforeLast('/') + "/" + q.getJSONObject("body").getString("name")
            val status = if (!files.containsKey(from)) 404 else if (files.containsKey(to)) 409 else { files[to] = files.remove(from)!!; 200 }
            return Res(200, JSONObject().put("responses", JSONArray().put(JSONObject().put("id", q.getString("id")).put("status", status).put("body", JSONObject()))))
        }
        if (!p.startsWith(root)) return Res(404)
        val rest = p.removePrefix(root)                    // "", "/children", ":/a/b", ":/a/b:/content"
        val path = if (rest.startsWith(":/")) rest.substring(1).substringBefore(":/").let { if (it.endsWith(":")) it.dropLast(1) else it } else ""
        val what = if (rest.startsWith(":/")) rest.substring(1).substringAfter(":/", "") else rest.removePrefix("/")
        when (what) {
            "" -> return when (r.method) {
                "GET" -> item(path)?.let { Res(200, it.put("id", "x")) } ?: Res(404, JSONObject().put("error", JSONObject().put("code", "itemNotFound")))
                "DELETE" -> if (files.remove(path) != null) Res(204) else Res(404)
                else -> Res(405)
            }
            "children" -> {
                if (!isFolder(path)) return Res(404)
                val (folders, here) = children(path)
                val a = JSONArray()
                for (f in folders.sorted()) a.put(JSONObject().put("name", f).put("folder", JSONObject()))
                for (f in here.sorted()) a.put(JSONObject().put("name", f).put("file", JSONObject()))
                return Res(200, JSONObject().put("value", a))
            }
            "createUploadSession" -> {
                val id = "u" + (++n)
                val mtime = r.json().getJSONObject("item").getJSONObject("fileSystemInfo").getString("lastModifiedDateTime")
                ups[id] = Up(path, mtime)
                sessionsMade++
                return Res(200, JSONObject().put("uploadUrl", "$base/up/$id"))
            }
            "content" -> return when (r.method) {
                "PUT" -> { store(path, r.body, "", small = true); Res(201, item(path)!!) }
                "GET" -> if (files.containsKey(path)) { val t = "d" + (++n); downloads[t] = path; Res(302, ByteArray(0), mapOf("Location" to "$base/dl/$t")) } else Res(404)
                else -> Res(405)
            }
        }
        return Res(404)
    }
}

/** Dropbox's API, as far as ARK Cleanup uses it. */
class FakeDropbox : FakeCloud() {
    override val rotates = false
    private class Up { val got = ByteArrayOutputStream(); var closed = false }
    private val ups = ConcurrentHashMap<String, Up>()
    private var n = 0
    override val app: CloudApp get() = CloudApp.dropbox(clientId, redirect, CloudEndpoints("$base/oauth2/authorize", "$base/oauth2/token", "$base/2", "$base/c/2"))

    private fun err(summary: String, error: JSONObject = JSONObject()) = Res(409, JSONObject().put("error_summary", "$summary/..").put("error", error))

    private fun meta(path: String): JSONObject? {
        val f = files[path] ?: return if (isFolder(path)) JSONObject().put(".tag", "folder").put("name", path.substringAfterLast('/')) else null
        val blocks = ArrayList<String>()
        var o = 0
        while (o < f.bytes.size) { val k = minOf(MoveCore.CHUNK, f.bytes.size - o); blocks.add(sha256(f.bytes.copyOfRange(o, o + k))); o += k }
        return JSONObject().put(".tag", "file").put("name", path.substringAfterLast('/')).put("size", f.bytes.size).put("content_hash", MoveCore.dropboxContentHash(blocks)).put("client_modified", f.mtime)
    }

    override fun handle(r: Req): Res {
        val p = r.path
        if (p == "/oauth2/token") return token(r)
        if (!signedIn(r)) return Res(401, JSONObject().put("error_summary", "expired_access_token/.."))
        val arg = r.headers["dropbox-api-arg"]?.let { a -> if (a.any { it.code > 0x7e }) { problems.add("Dropbox-API-Arg is not plain ASCII"); null } else JSONObject(a) }
        when (p) {
            "/2/auth/token/revoke" -> { access = ""; refresh = ""; return Res(200, JSONObject()) }
            "/2/users/get_space_usage" -> {
                if (r.body.toString(Charsets.UTF_8) != "null") problems.add("a call without arguments must send null")
                return Res(200, JSONObject().put("used", 1000).put("allocation", JSONObject().put(".tag", "individual").put("allocated", 1000 + quota)))
            }
            "/2/files/get_metadata" -> return meta(r.json().getString("path"))?.let { Res(200, it) } ?: err("path/not_found", JSONObject().put(".tag", "path"))
            "/2/files/list_folder" -> {
                val dir = r.json().getString("path")
                if (!isFolder(dir)) return err("path/not_found")
                val (folders, here) = children(dir)
                val a = JSONArray()
                for (f in folders.sorted()) a.put(JSONObject().put(".tag", "folder").put("name", f))
                for (f in here.sorted()) a.put(JSONObject().put(".tag", "file").put("name", f))
                return Res(200, JSONObject().put("entries", a).put("has_more", false).put("cursor", "c"))
            }
            "/2/files/move_v2" -> {
                val from = r.json().getString("from_path"); val to = r.json().getString("to_path")
                if (!files.containsKey(from)) return err("from_lookup/not_found")
                if (files.containsKey(to)) return err("to/conflict/file")
                files[to] = files.remove(from)!!
                return Res(200, JSONObject().put("metadata", meta(to)))
            }
            "/2/files/delete_v2" -> return if (files.remove(r.json().getString("path")) != null) Res(200, JSONObject()) else err("path_lookup/not_found")
            "/c/2/files/upload_session/start" -> {
                val id = "s" + (++n)
                ups[id] = Up().apply { got.write(r.body); closed = arg!!.optBoolean("close") }
                if (!arg!!.optBoolean("close")) { sessionsMade++; bytesTaken += r.body.size }
                return Res(200, JSONObject().put("session_id", id))
            }
            "/c/2/files/upload_session/append_v2", "/c/2/files/upload_session/finish" -> {
                val cur = arg!!.getJSONObject("cursor")
                val u = ups[cur.getString("session_id")] ?: return err("not_found", JSONObject().put(".tag", "not_found"))
                if (cur.getLong("offset") != u.got.size().toLong()) return err("incorrect_offset", JSONObject().put(".tag", "incorrect_offset").put("correct_offset", u.got.size()))
                if (p.endsWith("append_v2")) {
                    if (u.closed) return err("closed", JSONObject().put(".tag", "closed"))
                    u.got.write(r.body); bytesTaken += r.body.size
                    return Res(200, "null".toByteArray())
                }
                val c = arg.getJSONObject("commit")
                if (c.optString("mode") != "overwrite") problems.add("finish must overwrite the part file")
                if (full && !u.closed) return err("path/insufficient_space")
                u.got.write(r.body)
                ups.remove(cur.getString("session_id"))
                store(c.getString("path"), u.got.toByteArray(), c.optString("client_modified"), small = u.closed)
                return Res(200, meta(c.getString("path"))!!)
            }
            "/c/2/files/download" -> {
                val f = files[arg!!.getString("path")] ?: return err("path/not_found")
                return range(r, f.bytes)
            }
        }
        return Res(404)
    }
}
