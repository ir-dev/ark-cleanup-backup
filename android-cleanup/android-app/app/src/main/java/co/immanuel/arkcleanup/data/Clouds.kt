/* ARK Cleanup for Android: OneDrive and Dropbox on the phone's side (move-spec/SPEC.md "A cloud, signed in from a phone").
 *
 *  - Which clouds this build offers: those whose id was given at build time (store/cloud-setup.md). None by default.
 *  - The sign-in opens in the person's own browser, as a Custom Tab where the browser offers one; never a web view
 *    inside ARK Cleanup, which could see what is typed. The answer comes back through ui/OAuthReturnActivity and is
 *    used only when it carries the `state` this phone made a moment ago.
 *  - The refresh token is kept the way a drive's password is: in drive-secrets.json, encrypted with an Android
 *    Keystore key (data/Drives.kt). The access token is in memory only. Forget this drive deletes both, and tells
 *    the cloud to throw the sign-in away where the cloud offers that.
 */
package co.immanuel.arkcleanup.data

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.core.net.toUri
import co.immanuel.arkcleanup.BuildConfig
import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.net.CloudApp
import co.immanuel.arkcleanup.net.CloudAuth
import co.immanuel.arkcleanup.net.CloudHttp
import co.immanuel.arkcleanup.net.CloudSession
import co.immanuel.arkcleanup.net.DropboxDest
import co.immanuel.arkcleanup.net.OneDriveDest
import org.json.JSONObject
import java.util.concurrent.ConcurrentHashMap

class Clouds(
    private val secrets: DriveSecrets,
    /** False while the phone is on mobile data and the person has not allowed it: nothing is sent to a cloud. */
    private val mayUse: () -> Boolean,
) {
    /** The clouds this build can sign in to. */
    val apps: List<CloudApp> = listOfNotNull(
        BuildConfig.ONEDRIVE_CLIENT_ID.takeIf { it.isNotEmpty() }?.let { CloudApp.oneDrive(it, redirect("onedrive")) },
        BuildConfig.DROPBOX_APP_KEY.takeIf { it.isNotEmpty() }?.let { CloudApp.dropbox(it, redirect("dropbox")) },
    )

    fun app(kind: String): CloudApp? = apps.firstOrNull { it.kind == kind }

    private val https = ConcurrentHashMap<String, CloudHttp>()
    private val sessions = ConcurrentHashMap<String, CloudSession>()

    private fun http(app: CloudApp, gated: Boolean = true): CloudHttp = https.getOrPut(app.kind + gated) { CloudHttp(app.endpoints, if (gated) mayUse else { { true } }) }

    /** Where the token of a drive is kept: under its id, or, until the first check has given it one, under "new:<kind>". */
    private fun key(rec: DriveRec): String = rec.id.ifEmpty { "new:" + rec.kind }

    private fun session(app: CloudApp, key: String): CloudSession =
        sessions.getOrPut(key) { CloudSession(CloudAuth(app, http(app)), secrets.get(key) ?: "") { fresh -> secrets.put(key, fresh) } }

    fun signedIn(rec: DriveRec): Boolean = secrets.has(key(rec))

    fun dest(rec: DriveRec): Dest {
        val app = app(rec.kind) ?: throw MoveError("this version of ARK Cleanup cannot sign in to ${rec.label}")
        val s = session(app, key(rec))
        return if (app.kind == "onedrive") OneDriveDest(app, http(app), s) else DropboxDest(app, http(app), s)
    }

    /** The first check gave the drive its id: its token moves from "new:<kind>" to that id. */
    fun adopt(kind: String, id: String) {
        val from = "new:$kind"
        if (id.isEmpty() || !secrets.has(from)) return
        secrets.get(from)?.let { secrets.put(id, it) }
        secrets.forget(from)
        sessions.remove(from)
        sessions.remove(id)
    }

    // -- signing in
    /**
     * Open the cloud's sign-in page in the person's browser. What is needed to finish (the `state` and the PKCE
     * verifier) is kept, encrypted, until the browser comes back; `driveId` says which remembered drive is signing in
     * again ("" for a new one). False when the phone has no browser.
     */
    fun begin(activity: Activity, kind: String, driveId: String = ""): Boolean {
        val app = app(kind) ?: return false
        val start = CloudAuth(app, http(app, gated = false)).begin()
        secrets.put(PENDING, JSONObject().put("kind", kind).put("state", start.state).put("verifier", start.verifier).put("driveId", driveId)
            .put("at", System.currentTimeMillis()).toString())
        // A Custom Tab when the browser has them (this extra is all it takes), else the browser itself.
        val view = Intent(Intent.ACTION_VIEW, start.url.toUri()).putExtras(Bundle().apply { putBinder("android.support.customtabs.extra.SESSION", null) })
        return try { activity.startActivity(view); true } catch (e: ActivityNotFoundException) { secrets.forget(PENDING); false }
    }

    class Returned(val kind: String, val driveId: String)

    /** Is this the answer to a sign-in (and not some other link)? */
    fun isReturn(uri: Uri?): Boolean = uri != null && uri.scheme == BuildConfig.APPLICATION_ID && uri.host == "oauth"

    /**
     * The browser came back. Swaps the code for the tokens (a network call: not on the main thread) and keeps the
     * refresh token. Throws SignIn when the answer is not the one this phone was waiting for, or the person said no.
     */
    fun finish(uri: Uri): Returned {
        val p = secrets.get(PENDING)?.let { try { JSONObject(it) } catch (e: Exception) { null } } ?: throw SignIn()
        secrets.forget(PENDING)                                   // one try per sign-in, whatever happens next
        val kind = p.optString("kind")
        val app = app(kind) ?: throw SignIn()
        if (uri.lastPathSegment != kind || System.currentTimeMillis() - p.optLong("at") > PENDING_MS) throw SignIn()
        val auth = CloudAuth(app, http(app, gated = false))
        val t = auth.finish(p.optString("state"), p.optString("verifier"), uri.getQueryParameter("state"), uri.getQueryParameter("code"))
        val driveId = p.optString("driveId")
        val k = driveId.ifEmpty { "new:$kind" }
        secrets.put(k, t.refresh ?: throw SignIn())
        sessions[k] = CloudSession(CloudAuth(app, http(app)), t.refresh) { fresh -> secrets.put(k, fresh) }.apply { adopt(t) }
        return Returned(kind, driveId)
    }

    /** Forget this drive: the cloud is told to throw the sign-in away where it can be (Dropbox), then it is deleted here. */
    fun forget(rec: DriveRec) {
        val k = key(rec)
        val app = app(rec.kind)
        val s = sessions.remove(k)
        if (app != null && secrets.has(k)) try {
            val auth = CloudAuth(app, http(app, gated = false))
            auth.revoke(s ?: CloudSession(auth, secrets.get(k) ?: ""))
        } catch (e: Exception) { /* it is deleted here all the same */ }
        s?.forget()
        secrets.forget(k)
    }

    companion object {
        private const val PENDING = "pending:oauth"
        private const val PENDING_MS = 15 * 60 * 1000L
        /** Where the browser sends the person back to: this app's own scheme (its package name), so no other page can stand in for it. */
        fun redirect(kind: String) = BuildConfig.APPLICATION_ID + "://oauth/" + kind
    }
}
