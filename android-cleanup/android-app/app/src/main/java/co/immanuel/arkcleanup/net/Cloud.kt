/* ARK Cleanup for Android: what OneDrive and Dropbox share (move-spec/SPEC.md "A cloud, signed in from a phone").
 *
 *  - Sign-in is OAuth 2 with PKCE in the person's own browser: no client secret, no web view, `state` checked. The
 *    refresh token is kept like a password (data/Drives.kt, encrypted with an Android Keystore key); the access token
 *    lives in memory only (CloudSession).
 *  - HTTPS with the platform's own HttpURLConnection: no HTTP library. Every request goes through CloudHttp, which
 *    lets it out only to the cloud's own hosts, fixed below, or to an upload or download address that cloud itself
 *    handed out in an answer (OneDrive), and to those the sign-in is never sent.
 *  - ARK Cleanup gets its own folder at the cloud ("App folder") and cannot see the person's other files there.
 */
package co.immanuel.arkcleanup.net

import co.immanuel.arkcleanup.core.DriveFull
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.NotHome
import co.immanuel.arkcleanup.core.Refused
import co.immanuel.arkcleanup.core.SignIn
import org.json.JSONObject
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64

/** Where one cloud is reached. Fixed for the real clouds; the tests point them at a fake on this computer. */
class CloudEndpoints(
    /** The sign-in page, opened in the browser. */
    val authorize: String,
    val token: String,
    /** OneDrive: Microsoft Graph. Dropbox: its RPC address. */
    val api: String,
    /** Dropbox: where file contents go. */
    val content: String = "",
) {
    companion object {
        val ONEDRIVE = CloudEndpoints("https://login.microsoftonline.com/common/oauth2/v2.0/authorize", "https://login.microsoftonline.com/common/oauth2/v2.0/token", "https://graph.microsoft.com/v1.0")
        val DROPBOX = CloudEndpoints("https://www.dropbox.com/oauth2/authorize", "https://api.dropboxapi.com/oauth2/token", "https://api.dropboxapi.com/2", "https://content.dropboxapi.com/2")
    }
}

/** One cloud as this build knows it. `clientId` is a build setting (store/cloud-setup.md); a cloud without one is not offered. */
class CloudApp(val kind: String, val name: String, val clientId: String, val redirect: String, val scopes: String, val endpoints: CloudEndpoints) {
    companion object {
        const val ONEDRIVE_SCOPES = "Files.ReadWrite.AppFolder offline_access"
        fun oneDrive(clientId: String, redirect: String, endpoints: CloudEndpoints = CloudEndpoints.ONEDRIVE) = CloudApp("onedrive", "OneDrive", clientId, redirect, ONEDRIVE_SCOPES, endpoints)
        fun dropbox(appKey: String, redirect: String, endpoints: CloudEndpoints = CloudEndpoints.DROPBOX) = CloudApp("dropbox", "Dropbox", appKey, redirect, "", endpoints)
    }
}

class HttpReply(val code: Int, val body: ByteArray, private val header: (String) -> String?) {
    fun header(name: String): String? = header.invoke(name)
    val text: String get() = body.toString(Charsets.UTF_8)
    fun json(): JSONObject = try { JSONObject(text) } catch (e: Exception) { JSONObject() }
    val ok: Boolean get() = code in 200..299
}

/**
 * The only way out to a cloud. A request leaves only for an origin (scheme, host, port) of the cloud's own endpoints,
 * or, with `handedOut`, for an HTTPS address the cloud gave in one of its answers. Redirects are never followed by
 * themselves.
 */
class CloudHttp(
    endpoints: CloudEndpoints,
    /** False while the phone is on mobile data and the person has not allowed it: nothing is sent. */
    private val mayUse: () -> Boolean = { true },
) {
    private fun origin(u: URL): String = u.protocol.lowercase() + "://" + u.host.lowercase() + ":" + (if (u.port > 0) u.port else u.defaultPort)
    private val own: Set<String> = listOf(endpoints.token, endpoints.api, endpoints.content).filter { it.isNotEmpty() }.map { origin(URL(it)) }.toSet()
    /** The real clouds are HTTPS only. (The tests' fake is plain HTTP on this computer.) */
    private val secure = endpoints.api.startsWith("https://")

    fun isOwn(url: String): Boolean = try { origin(URL(url)) in own } catch (e: Exception) { false }

    private fun connection(method: String, url: String, headers: Map<String, String>, handedOut: Boolean): HttpURLConnection {
        val u = try { URL(url) } catch (e: Exception) { throw NotHome(url) }
        val allowed = origin(u) in own || (handedOut && (u.protocol == "https" || !secure) && u.host.isNotEmpty())
        if (!allowed) throw NotHome(u.host)
        if (!mayUse()) throw DriveGone()
        val c = u.openConnection() as HttpURLConnection
        c.requestMethod = method
        c.instanceFollowRedirects = false
        c.connectTimeout = 15_000
        c.readTimeout = 60_000
        c.useCaches = false
        for ((k, v) in headers) c.setRequestProperty(k, v)
        return c
    }

    fun call(method: String, url: String, headers: Map<String, String> = emptyMap(), body: ByteArray? = null, off: Int = 0, len: Int = body?.size ?: 0, handedOut: Boolean = false): HttpReply {
        val c = connection(method, url, headers, handedOut)
        try {
            if (body != null) {
                c.doOutput = true
                c.setFixedLengthStreamingMode(len)
                c.outputStream.use { it.write(body, off, len) }
            }
            val code = c.responseCode
            val bytes = (if (code >= 400) c.errorStream else c.inputStream)?.use { it.readBytes() } ?: ByteArray(0)
            return HttpReply(code, bytes) { c.getHeaderField(it) }
        } catch (e: MoveError) {
            throw e
        } catch (e: IOException) {
            throw DriveGone(e)
        } finally {
            c.disconnect()
        }
    }

    /** A download: the answer's code, and its body to read when the code is 200 or 206. The caller closes it. */
    fun open(url: String, headers: Map<String, String>, handedOut: Boolean = false, method: String = "GET", body: ByteArray? = null): Pair<HttpReply, InputStream?> {
        val c = connection(method, url, headers, handedOut)
        try {
            if (body != null) { c.doOutput = true; c.setFixedLengthStreamingMode(body.size); c.outputStream.use { it.write(body) } }
            val code = c.responseCode
            if (code == 200 || code == 206) {
                val ins = c.inputStream
                return HttpReply(code, ByteArray(0)) { c.getHeaderField(it) } to object : InputStream() {
                    override fun read(): Int = ins.read()
                    override fun read(b: ByteArray, o: Int, l: Int): Int = ins.read(b, o, l)
                    override fun close() { try { ins.close() } finally { c.disconnect() } }
                }
            }
            val bytes = (if (code >= 400) c.errorStream else c.inputStream)?.use { it.readBytes() } ?: ByteArray(0)
            c.disconnect()
            return HttpReply(code, bytes) { c.getHeaderField(it) } to null
        } catch (e: MoveError) {
            c.disconnect(); throw e
        } catch (e: IOException) {
            c.disconnect(); throw DriveGone(e)
        }
    }

    companion object {
        fun enc(s: String): String = URLEncoder.encode(s, "UTF-8").replace("+", "%20")
        fun form(vararg pairs: Pair<String, String>): ByteArray = pairs.joinToString("&") { enc(it.first) + "=" + enc(it.second) }.toByteArray(Charsets.UTF_8)

        /** What an answer that is not a success means, when the cloud did not say more: busy or broken is "gone for now". */
        fun failure(r: HttpReply): MoveError = when {
            r.code == 507 -> DriveFull()
            r.code == 429 || r.code >= 500 || r.code == 408 -> DriveGone()
            else -> Refused()
        }
    }
}

/** What the sign-in gave. `refresh` is null when the cloud did not send a new one (the old one stays good). */
class Tokens(val access: String, val refresh: String?, val expiresInS: Long)

/** OAuth 2 with PKCE (RFC 7636): the pieces that are the same for both clouds. */
class CloudAuth(val app: CloudApp, private val http: CloudHttp) {
    /** The address to open in the browser. `state` and the verifier behind `challenge` are kept until the browser comes back. */
    fun authorizeUrl(state: String, challenge: String): String {
        val q = arrayListOf("client_id" to app.clientId, "response_type" to "code", "redirect_uri" to app.redirect, "state" to state,
            "code_challenge" to challenge, "code_challenge_method" to "S256")
        if (app.kind == "onedrive") { q.add("scope" to app.scopes); q.add("response_mode" to "query"); q.add("prompt" to "select_account") }
        else q.add("token_access_type" to "offline")
        return app.endpoints.authorize + "?" + q.joinToString("&") { CloudHttp.enc(it.first) + "=" + CloudHttp.enc(it.second) }
    }

    private fun tokens(vararg form: Pair<String, String>): Tokens {
        val r = http.call("POST", app.endpoints.token, mapOf("Content-Type" to "application/x-www-form-urlencoded", "Accept" to "application/json"), CloudHttp.form(*form))
        if (!r.ok) {
            // The cloud no longer takes this sign-in (revoked, expired, the app's access removed): the person signs in again.
            if (r.code == 400 || r.code == 401) throw SignIn()
            throw CloudHttp.failure(r)
        }
        val o = r.json()
        val access = o.optString("access_token")
        if (access.isEmpty()) throw SignIn()
        return Tokens(access, o.optString("refresh_token").takeIf { it.isNotEmpty() }, o.optLong("expires_in", 3600))
    }

    /** A sign-in that has been started: what the browser is sent to, and what this phone keeps until it comes back. */
    class Started(val url: String, val state: String, val verifier: String)

    fun begin(): Started {
        val state = random(24)
        val verifier = random(48)
        return Started(authorizeUrl(state, challenge(verifier)), state, verifier)
    }

    /**
     * The browser came back. Only an answer that carries the very `state` this phone made is used; anything else is
     * dropped without a word to the cloud (it did not come from the sign-in this phone started).
     */
    fun finish(state: String, verifier: String, returnedState: String?, code: String?): Tokens {
        if (state.isEmpty() || returnedState != state || code.isNullOrEmpty()) throw SignIn()
        return exchange(code, verifier)
    }

    /** The browser came back with a code: swap it, with the verifier only this phone knows, for the tokens. */
    fun exchange(code: String, verifier: String): Tokens {
        val t = tokens("grant_type" to "authorization_code", "code" to code, "redirect_uri" to app.redirect, "client_id" to app.clientId, "code_verifier" to verifier)
        if (t.refresh == null) throw SignIn()   // without it nothing could run by itself later
        return t
    }

    fun refresh(refreshToken: String): Tokens =
        if (app.kind == "onedrive") tokens("grant_type" to "refresh_token", "refresh_token" to refreshToken, "client_id" to app.clientId, "scope" to app.scopes)
        else tokens("grant_type" to "refresh_token", "refresh_token" to refreshToken, "client_id" to app.clientId)

    /**
     * Forget this drive: tell the cloud to throw the sign-in away, where it offers that (Dropbox). Microsoft has no
     * such address for an app like this one; there the person removes ARK Cleanup's access in their Microsoft account.
     * True when the cloud confirmed it.
     */
    fun revoke(session: CloudSession): Boolean {
        if (app.kind != "dropbox") return false
        return try { http.call("POST", app.endpoints.api + "/auth/token/revoke", mapOf("Authorization" to "Bearer " + session.token(), "Content-Type" to "application/json"), "null".toByteArray()).ok } catch (e: MoveError) { false }
    }

    companion object {
        private val url64 = Base64.getUrlEncoder().withoutPadding()
        fun random(bytes: Int = 32): String = url64.encodeToString(ByteArray(bytes).also { SecureRandom().nextBytes(it) })
        fun challenge(verifier: String): String = url64.encodeToString(MessageDigest.getInstance("SHA-256").digest(verifier.toByteArray(Charsets.US_ASCII)))
    }
}

/**
 * One signed-in cloud while the app runs. The access token is kept here, in memory, and asked for again shortly
 * before it runs out; a refresh token the cloud replaces (Microsoft does) is handed to `keep` to be stored.
 */
class CloudSession(private val auth: CloudAuth, @Volatile private var refreshToken: String, private val keep: (String) -> Unit = {}) {
    private var access = ""
    private var untilMs = 0L

    val signedIn: Boolean get() = refreshToken.isNotEmpty()

    @Synchronized fun token(force: Boolean = false): String {
        if (refreshToken.isEmpty()) throw SignIn()
        val now = System.nanoTime() / 1_000_000L
        if (force || access.isEmpty() || now >= untilMs) {
            access = ""
            val t = auth.refresh(refreshToken)
            access = t.access
            untilMs = now + (t.expiresInS - 120).coerceAtLeast(30) * 1000
            if (t.refresh != null && t.refresh != refreshToken) { refreshToken = t.refresh; try { keep(t.refresh) } catch (e: Exception) { } }
        }
        return access
    }

    /** Use the tokens the sign-in just gave, without asking again. */
    @Synchronized fun adopt(t: Tokens) {
        access = t.access
        untilMs = System.nanoTime() / 1_000_000L + (t.expiresInS - 120).coerceAtLeast(30) * 1000
        if (t.refresh != null) refreshToken = t.refresh
    }

    @Synchronized fun forget() { access = ""; refreshToken = "" }
}

/** What both cloud destinations do the same way. */
abstract class CloudDest(protected val http: CloudHttp, protected val session: CloudSession) {
    /** A request with the sign-in. An access token the cloud no longer takes is asked for again, once. */
    protected fun authed(method: String, url: String, headers: Map<String, String> = emptyMap(), body: ByteArray? = null, off: Int = 0, len: Int = body?.size ?: 0): HttpReply {
        var r = http.call(method, url, headers + ("Authorization" to "Bearer " + session.token()), body, off, len)
        if (r.code == 401) r = http.call(method, url, headers + ("Authorization" to "Bearer " + session.token(force = true)), body, off, len)
        if (r.code == 401) throw SignIn()
        return r
    }

    /** rel below the cloud's app folder: the leading "ARK Cleanup" is the app folder itself. */
    protected fun below(rel: String): List<String> {
        val parts = rel.split('/').filter { it.isNotEmpty() && it != "." && it != ".." }
        return if (parts.firstOrNull() == co.immanuel.arkcleanup.core.MoveCore.ROOT) parts.drop(1) else parts
    }

    protected fun skip(ins: InputStream, n: Long) {
        var left = n
        val buf = ByteArray(64 * 1024)
        while (left > 0) { val k = ins.read(buf, 0, minOf(buf.size.toLong(), left).toInt()); if (k < 0) break; left -= k }
    }
}
