/* Move to a drive: the sheet (move-spec/SPEC.md "Wording"; {device} is "phone").
 *
 *   pick      remembered drives, a drive plugged into the phone, Find my drive, an address; How do I set this up?
 *   find      looking on the home network (only now, because the person tapped)
 *   signin    the sharing user name and password, Remember on this phone, Try as guest
 *   share     which shared folder, when the router has several
 *   folder    Choose a folder on {drive}: a new FTP server only (SPEC.md "The person chooses the folder")
 *   checking  found, signed in, free space, speed
 *   ready     room, time, notes, Move N files
 *   progress  one bar, time left, speed, a row per file; Pause, Carry on, Stop
 *   done      what was moved and what stayed
 *   guide     the set-up steps, with the video
 * And the Moved list (Manage › Moved to a drive), with Bring back.
 */
package co.immanuel.arkcleanup.ui

import android.os.Environment
import android.os.StatFs
import android.provider.Settings
import android.widget.VideoView
import androidx.core.net.toUri
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.viewModelScope
import co.immanuel.arkcleanup.R
import co.immanuel.arkcleanup.core.DriveAddress
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.MovedRec
import co.immanuel.arkcleanup.core.NotHome
import co.immanuel.arkcleanup.core.Picked
import co.immanuel.arkcleanup.core.Plan
import co.immanuel.arkcleanup.core.Request
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.core.Smb1Only
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.data.Found
import co.immanuel.arkcleanup.net.FtpDest
import co.immanuel.arkcleanup.net.SmbServer
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

/** The set-up steps (SPEC.md "Set-up guide"), shown under the video and on their own when there is no video. */
val GUIDE_STEPS = listOf(
    "Find the USB port on your router." to "It is usually on the back. A blue port (USB 3) is faster.",
    "Plug in your drive." to "A large hard disk may need its own power supply. exFAT or NTFS formats hold files over 4 GB, if your router supports them.",
    "Turn on sharing for the drive." to "Open your router's app or settings page and switch on USB sharing. It may be called Storage sharing, File sharing or Network drive.",
    "Come back to ARK Cleanup on the same Wi-Fi." to "Then tap Find my drive.",
    "Sign in if asked." to "Use the sharing user name and password from your router, not the Wi-Fi password. Some routers need none.",
    "Choose files and tap Move to a drive." to "Each file is copied, checked, and only then removed here.",
)

private fun capital(s: String) = s.replaceFirstChar { it.uppercase() }.let { if (it.endsWith(".")) it else "$it." }

/** What went wrong, in the words the person sees. */
private fun words(e: Throwable): String = when (e) {
    is NotHome -> e.message ?: ""
    is SignIn -> "The user name or password was not accepted."
    is DriveGone -> "No drive answered. Check that it is plugged in and sharing is switched on, then try again."
    is MoveError -> capital(e.reason)
    is IllegalArgumentException -> e.message ?: "That address could not be read."
    else -> e.message ?: e.javaClass.simpleName
}

/** One move being set up, or the move under way. Lives in AppState, so turning the phone keeps it. */
class MoveFlow(val state: AppState, val requests: List<Request>?) {
    var step by mutableStateOf(if (requests == null) "progress" else "pick")
    private var beforeGuide = "pick"
    var busy by mutableStateOf("")
    var error by mutableStateOf("")
    var found by mutableStateOf<List<Found>?>(null)
    var drive by mutableStateOf<DriveRec?>(null)
    var shares by mutableStateOf(emptyList<String>())
    var shareName by mutableStateOf("")
    var address by mutableStateOf("")
    var user by mutableStateOf("")
    var password by mutableStateOf("")
    var remember by mutableStateOf(true)
    var lines by mutableStateOf(emptyList<String>())
    var plan by mutableStateOf<Plan?>(null)
    var only by mutableStateOf<List<String>?>(null)
    var smb1 by mutableStateOf("")
    /** Choose a folder on an FTP server: the folder shown, the folders in it, whether ARK Cleanup has one there. */
    var folder by mutableStateOf("/")
    var folders by mutableStateOf<List<String>?>(null)
    var folderHere by mutableStateOf(false)
    /** The New folder field's text while it is open; null while it is closed. */
    var naming by mutableStateOf<String?>(null)
    /** The person has chosen this new FTP drive's folder: a sign-in asked for again later goes straight to the check. */
    private var folderChosen = false
    private val runner get() = state.runner
    private val device by lazy { runner.discovery.deviceName() }
    private var works = 0

    private fun work(label: String, onError: (Throwable) -> Unit = {}, block: suspend () -> Unit) {
        // A block may hand over to the next step's work (Use this folder, then the check): only the newest clears busy.
        val me = ++works
        busy = label
        error = ""
        state.viewModelScope.launch {
            try { block() }
            catch (e: CancellationException) { throw e }
            catch (e: Smb1Only) { smb1 = e.address; step = "smb1" }
            catch (e: Exception) { error = words(e); onError(e) }
            finally { if (works == me) busy = "" }
        }
    }

    fun guide() { beforeGuide = step; step = "guide" }
    fun leaveGuide() { step = beforeGuide }
    fun backToPick() { error = ""; plan = null; only = null; naming = null; step = "pick" }

    /** A drive the person just chose: nothing about the last one carries over. */
    private fun chose(rec: DriveRec) { drive = rec; folderChosen = false; folders = null; naming = null }

    fun remembered(): List<DriveRec> = runner.mover.drives.all()

    fun chooseRemembered(rec: DriveRec) {
        chose(rec)
        user = rec.user
        password = ""
        if (rec.network && !rec.guest && rec.user.isNotEmpty() && runner.password(rec).isEmpty()) step = "signin" else check()
    }

    fun forget(rec: DriveRec) { runner.forget(rec.id); state.say("ARK Cleanup forgot ${rec.label} and its password.") }

    fun chooseUsb(v: co.immanuel.arkcleanup.data.Volume) {
        chose(DriveRec(kind = "folder", label = v.name, path = v.dir.path, volume = v.id))
        check()
    }

    fun find() {
        step = "find"
        found = null
        work("Looking on your home network…") {
            if (runner.discovery.wifi() == null) throw MoveError("connect to your home Wi-Fi first")
            found = withContext(Dispatchers.IO) { runner.discovery.find() }
        }
    }

    fun chooseFound(f: Found) {
        chose(DriveRec(kind = f.kind, label = f.label, host = f.host, port = f.port))
        user = ""; password = ""
        step = "signin"
    }

    fun typed() {
        work("") {
            val a = DriveAddress.parse(address)
            withContext(Dispatchers.IO) { runner.discovery.guard.check(a.host) }   // refused here if it is not at home
            chose(DriveRec(kind = a.kind, label = a.host + (if (a.share.isNotEmpty()) "/" + a.share else ""), host = a.host, port = a.port, share = a.share, base = a.base, user = a.user))
            user = a.user
            password = ""
            step = "signin"
        }
    }

    fun signIn(guest: Boolean) {
        val d0 = drive ?: return
        val d = d0.copy(user = if (guest) "" else user.trim(), guest = guest)
        drive = d
        runner.setPassword(d, if (guest) "" else password)
        if (d.kind == "smb" && d.share.isEmpty()) {
            work("Signing in…", onError = { if (it is SignIn) step = "signin" }) {
                val list = withContext(Dispatchers.IO) {
                    runner.discovery.holdProcessOnWifi(true)
                    try {
                        SmbServer.open(runner.discovery.guard, d.host, d.port, d.user, runner.password(d), guest).use { srv ->
                            // Signed in, but the drive will not list its folders (some refuse; dcerpc also names a class
                            // Android lacks, java.rmi, on a malformed reply): the person types the folder's name instead.
                            try { srv.shares() } catch (e: Exception) { null } catch (e: LinkageError) { null }
                        }
                    } finally { runner.discovery.holdProcessOnWifi(false) }
                }
                when {
                    list == null -> { shares = emptyList(); step = "share" }
                    list.isEmpty() -> error = "This drive shares no folders yet. Switch on sharing for the drive in your router's settings."
                    list.size == 1 -> chooseShare(list[0])
                    else -> { shares = list; step = "share" }
                }
            }
        } else if (d.kind == "ftp" && d.id.isEmpty() && !folderChosen) openFolders()
        else check()
    }

    // -- FTP: the person chooses the folder (SPEC.md "The person chooses the folder"). A new server only: a remembered
    //    drive keeps its folder and goes straight to the check. Nothing is written while the person looks around: only
    //    New folder makes one, and Use this folder tests the folder (ARK Cleanup's folder made there, or found) before
    //    the usual check. Each look is its own short visit, signed in and out, off the main thread.

    private suspend fun <T> onFtp(d: DriveRec, block: (FtpDest) -> T): T = withContext(Dispatchers.IO) {
        if (d.home && runner.discovery.wifi() == null) throw MoveError("connect to your home Wi-Fi first")
        if (d.home) runner.discovery.holdProcessOnWifi(true)
        try {
            val dest = runner.dest(d) as FtpDest
            try { dest.connect(); block(dest) } finally { dest.close() }
        } finally { if (d.home) runner.discovery.holdProcessOnWifi(false) }
    }

    /** The drive with another folder (or the certificate first seen), its password kept under it. */
    private fun rebase(d: DriveRec) { val pw = runner.password(drive ?: d); drive = d; runner.setPassword(d, pw) }

    private fun show(path: String, list: FtpDest.Folders) { folder = path; folders = list.names; folderHere = list.here }

    /** Signs in (still on the sign-in step, as SMB's share list does), then shows the folder Choose a folder opens at. */
    private fun openFolders() {
        val d0 = drive ?: return
        work("Signing in…", onError = { if (it is SignIn) step = "signin" }) {
            val (d, list) = onFtp(d0) { dest ->
                val at = dest.startAt(d0.base)
                // The certificate seen now is the one every later visit must show (FtpDest pins it).
                d0.copy(base = at, tls = dest.tls, pin = dest.pin) to dest.folders(at, d0.label)
            }
            if (step != "signin" || drive != d0) return@work      // the person went back meanwhile
            rebase(d)
            naming = null
            show(d.base, list)
            step = "folder"
        }
    }

    /** Opens a folder the list showed, or ".." for Up one folder (never above the top: MoveCore.ftpFolder). */
    fun openFolder(name: String) {
        val d = drive ?: return
        if (busy.isNotEmpty()) return
        val to = MoveCore.ftpFolder(folder, name) ?: return
        naming = null
        work("Looking…") {
            val list = onFtp(d) { it.folders(to, d.label) }
            if (step == "folder" && drive == d) show(to, list)
        }
    }

    fun newFolder() { error = ""; naming = "" }

    fun createFolder() {
        val d = drive ?: return
        val name = naming ?: return
        if (name.isBlank() || busy.isNotEmpty()) return      // the keyboard's Done works while the buttons are off
        if (!MoveCore.folderNameOk(name)) { error = FtpDest.BAD_NAME; return }
        val cwd = folder
        work("Making the folder…") {
            val (path, list) = onFtp(d) { dest -> dest.makeFolder(cwd, name).let { it to dest.folders(it, d.label) } }
            if (step == "folder" && drive == d) { naming = null; show(path, list) }
        }
    }

    /** Use this folder: tested, then it is the drive's folder and the usual check runs. Refused: the person stays here. */
    fun useFolder() {
        val d = drive ?: return
        if (busy.isNotEmpty()) return
        val at = folder
        work("Trying the folder…") {
            onFtp(d) { it.useFolder(at) }
            if (step != "folder" || drive != d || state.moveFlow !== this@MoveFlow) return@work
            rebase(d.copy(base = at))
            folderChosen = true
            naming = null
            check()
        }
    }

    fun chooseShare(name: String) {
        val d = drive ?: return
        val pw = runner.password(d)
        drive = d.copy(share = name, label = "$name on ${d.host}")
        runner.setPassword(drive!!, pw)
        check()
    }

    fun check() {
        val d0 = drive ?: return
        val reqs = requests ?: return
        step = "checking"
        lines = emptyList()
        plan = null
        only = null
        work("Checking your drive…", onError = { if (it is SignIn && d0.network) step = "signin" }) {
            val pw = runner.password(d0)
            val p = withContext(Dispatchers.IO) {
                if (d0.network && runner.discovery.wifi() == null) throw MoveError("connect to your home Wi-Fi first")
                if (d0.network) runner.discovery.holdProcessOnWifi(true)
                try {
                    var d = d0
                    val dest = runner.dest(d)
                    try {
                        dest.connect()
                        // FTP: the folder is the one the person chose (or the remembered drive's); never picked here.
                        if (dest is FtpDest) d = d.copy(tls = dest.tls, pin = dest.pin)
                    } finally { dest.close() }
                    if (d != d0) runner.setPassword(d, pw)
                    withContext(Dispatchers.Main) { lines = listOfNotNull("Found ${d.label}", if (d.network) "Signed in" else null) }
                    runner.mover.plan(reqs.map { Picked(it.id, it.tier, it.folder, it.entry) }, d, device,
                        { f, e -> f.file(e)?.path ?: f.uri(e) }, { src, shown -> runner.discovery.relative(src, shown, state.storage) })
                } finally { if (d0.network) runner.discovery.holdProcessOnWifi(false) }
            }
            runner.keepPassword(d0, p.drive, pw, remember || (p.drive.id.isNotEmpty() && runner.secrets.has(p.drive.id) && password.isEmpty()))
            drive = p.drive
            lines = lines + listOf(if (p.free >= 0) human(p.free) + " free" else "Free space not known",
                "Writes about " + human(p.speed.writeBps.toLong()) + "/s, reads about " + human(p.speed.readBps.toLong()) + "/s")
            plan = p
            step = "ready"
        }
    }

    /** The files that would go now: all of them, or the biggest that fit when the person chose that. */
    fun goingIds(p: Plan): List<String> = only ?: p.files.filter { it.id !in p.fit.tooBig }.map { it.id }

    fun start() {
        val p = plan ?: return
        val reqs = requests ?: return
        work("") {
            withContext(Dispatchers.IO) { state.runner.mover.begin(p.id, goingIds(p)) }
            state.moveStarted(reqs)
            step = "progress"
        }
    }
}

@Composable
fun MoveSheet(state: AppState, flow: MoveFlow) {
    val t = LocalTones.current
    val s = state.moveState
    val step = if (flow.step == "progress" && s?.finished == true) "done" else flow.step
    KeepScreenOn(step == "progress" && s?.active == true)
    Sheet({ state.closeMove() }) {
        when (step) {
            "pick" -> Pick(state, flow)
            "find" -> {
                SheetTitle("Find my drive")
                if (flow.busy.isNotEmpty()) Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    CircularProgressIndicator(color = t.accent)
                    Muted("Looking on your home network…")
                }
                val list = flow.found
                if (flow.error.isNotEmpty()) Note(flow.error, "warn")
                else if (list != null && list.isEmpty()) Note("No shared drive found on this network.", "warn") {
                    Muted("Check that the drive is plugged into the router and sharing is switched on, then try again.")
                }
                if (list != null) for (f in list) Panel(onClick = { flow.chooseFound(f) }, pad = 12.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        Ic(if (f.kind == "ftp") "files" else "disk", 22.dp, t.accent)
                        Column(Modifier.weight(1f)) {
                            Text(f.label, fontWeight = FontWeight.SemiBold)
                            Muted(if (f.kind == "ftp") "FTP" else "Shared folders", small = true)
                        }
                        Ic("right", 18.dp, t.muted)
                    }
                }
                SheetActions {
                    LinkButton("How do I set this up?", { flow.guide() })
                    SoftButton("Back", { flow.backToPick() })
                    if (flow.busy.isEmpty()) MainButton("Try again", { flow.find() })
                }
            }
            "signin" -> {
                val d = flow.drive
                SheetTitle("Sign in to ${d?.label ?: "the drive"}", "Use the sharing user name and password from your router. This is not your Wi-Fi password.")
                if (flow.error.isNotEmpty()) Note(flow.error, "warn")
                OutlinedTextField(flow.user, { flow.user = it }, label = { Text("User name") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(flow.password, { flow.password = it }, label = { Text("Password") }, singleLine = true, visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password), modifier = Modifier.fillMaxWidth())
                CheckRow(flow.remember, { flow.remember = it }, "Remember on this phone")
                SheetActions {
                    SoftButton("Back", { flow.backToPick() })
                    LinkButton("Try as guest", { flow.signIn(true) }, enabled = flow.busy.isEmpty())
                    MainButton(if (flow.busy.isNotEmpty()) "Signing in…" else "Sign in", { flow.signIn(false) }, enabled = flow.busy.isEmpty() && flow.user.isNotBlank())
                }
            }
            "share" -> {
                SheetTitle("Which shared folder?", if (flow.shares.isEmpty()) "This drive did not list its shared folders. Type the name of the one to use, as your router's settings show it."
                    else "Your router shares these. ARK Cleanup writes only inside its own folder, ARK Cleanup, in the one you choose.")
                if (flow.shares.isEmpty()) {
                    OutlinedTextField(flow.shareName, { flow.shareName = it }, label = { Text("Shared folder") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                }
                for (name in flow.shares) Panel(onClick = { flow.chooseShare(name) }, pad = 12.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        Ic("folder", 22.dp, t.accent)
                        Text(name, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                        Ic("right", 18.dp, t.muted)
                    }
                }
                SheetActions {
                    SoftButton("Back", { flow.backToPick() })
                    if (flow.shares.isEmpty()) MainButton("Use this folder", { flow.chooseShare(flow.shareName.trim().trim('/', '\\')) }, enabled = flow.shareName.isNotBlank())
                }
            }
            "folder" -> FtpFolder(flow)
            "smb1" -> {
                SheetTitle(Smb1Only.SMB1_TITLE, Smb1Only.text(flow.smb1))
                SheetActions {
                    SoftButton("Back", { flow.backToPick() })
                    MainButton("Try ftp://${flow.smb1}", { flow.address = "ftp://${flow.smb1}"; flow.typed() })
                }
            }
            "checking" -> {
                SheetTitle("Checking your drive…")
                for (line in flow.lines) Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) { Ic("check", 18.dp, t.green); Text(line) }
                if (flow.busy.isNotEmpty()) CircularProgressIndicator(color = t.accent)
                if (flow.error.isNotEmpty()) {
                    Note(flow.error, "warn")
                    SheetActions {
                        LinkButton("How do I set this up?", { flow.guide() })
                        SoftButton("Back", { flow.backToPick() })
                        MainButton("Try again", { flow.check() })
                    }
                }
            }
            "ready" -> Ready(state, flow)
            "progress" -> Progress(state, flow)
            "done" -> Done(state, s)
            "guide" -> Guide { flow.leaveGuide() }
        }
    }
}

@Composable
private fun Pick(state: AppState, flow: MoveFlow) {
    val t = LocalTones.current
    val reqs = flow.requests.orEmpty()
    var how by remember { mutableStateOf("") }
    val usb = remember { state.runner.discovery.usbDrives(state.storage) }
    val known = remember(state.movedRev, flow.busy) { flow.remembered() }
    SheetTitle("Where should they go?", human(reqs.sumOf { it.size }) + " · " + co.immanuel.arkcleanup.core.plural(reqs.size, "item") +
        ". Each file is copied to your drive, checked, and only then removed from this phone.")
    if (flow.error.isNotEmpty()) Note(flow.error, "warn")
    for (d in known) Panel(onClick = { flow.chooseRemembered(d) }, pad = 12.dp) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Ic(if (d.kind == "folder") "usb" else "disk", 22.dp, t.accent)
            Column(Modifier.weight(1f)) {
                Text(d.label, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                // An FTP drive is one folder on its server (SPEC.md): shown after the line when it is not the top.
                Muted((if (d.kind == "ftp") "FTP · " else "") + (if (d.lastSeen.length >= 10) "Last used " + d.lastSeen.take(10) else "Remembered") +
                    (if (d.kind == "ftp" && d.base != "/") " · " + d.base.split('/').filter { it.isNotEmpty() }.joinToString(" › ") else ""), small = true)
            }
            LinkButton("Forget", { flow.forget(d) }, color = t.muted)
        }
    }
    Choice(how == "usb", { how = "usb" }, "A drive plugged into this phone", "A USB stick or disk connected to this phone.")
    if (how == "usb") {
        if (usb.isEmpty()) Muted("No drive is plugged in. Connect one with a USB-C cable or adapter, then come back.")
        for (v in usb) SoftButton(v.name + " · " + human(v.free) + " free", { flow.chooseUsb(v) }, iconName = "usb")
    }
    Choice(how == "router", { how = "router" }, "A drive on your router, or a NAS", "Shared over your Wi-Fi. ARK Cleanup looks only when you tap Find my drive.")
    if (how == "router") Row { MainButton("Find my drive", { flow.find() }) }
    Choice(how == "address", { how = "address" }, "Type an address", "For example 192.168.1.1, or ftp://192.168.1.1")
    if (how == "address") {
        OutlinedTextField(flow.address, { flow.address = it }, label = { Text("Address") }, singleLine = true, modifier = Modifier.fillMaxWidth(),
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri))
        Row { MainButton("Connect", { flow.typed() }, enabled = flow.address.isNotBlank() && flow.busy.isEmpty()) }
    }
    SheetActions {
        LinkButton("How do I set this up?", { flow.guide() })
        LinkButton("Not now", { state.closeMove() }, color = t.muted)
    }
}

/** Choose a folder on {drive} (SPEC.md "The person chooses the folder" and "Wording", FTP folder). */
@Composable
private fun FtpFolder(flow: MoveFlow) {
    val t = LocalTones.current
    val d = flow.drive ?: return
    val idle = flow.busy.isEmpty()
    val segs = flow.folder.split('/').filter { it.isNotEmpty() }
    SheetTitle("Choose a folder on ${d.label}", "Your files go into an ARK Cleanup folder inside the folder you choose.")
    Text((listOf(d.label) + segs).joinToString(" › "), fontWeight = FontWeight.SemiBold)
    if (segs.isNotEmpty()) FolderRow("Up one folder", "up", idle) { flow.openFolder("..") }
    val list = flow.folders.orEmpty()
    for (name in list) FolderRow(name, "folder", idle) { flow.openFolder(name) }
    if (list.isEmpty()) Muted("No folders here.", small = true)
    if (flow.folderHere) Muted("ARK Cleanup already has a folder here.", small = true)
    val naming = flow.naming
    if (naming == null) Row { SoftButton("New folder", { flow.newFolder() }, enabled = idle, small = true, iconName = "newfolder") }
    else {
        OutlinedTextField(naming, { flow.naming = it }, label = { Text("Name of the new folder") }, singleLine = true, modifier = Modifier.fillMaxWidth(),
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done), keyboardActions = KeyboardActions(onDone = { flow.createFolder() }))
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            LinkButton("Cancel", { flow.naming = null }, color = t.muted)
            SoftButton("Create", { flow.createFolder() }, enabled = idle && naming.isNotBlank(), small = true)
        }
    }
    if (!idle) CircularProgressIndicator(color = t.accent)
    if (flow.error.isNotEmpty()) Note(flow.error, "warn")
    SheetActions {
        SoftButton("Back", { flow.backToPick() }, enabled = idle)
        MainButton("Use this folder", { flow.useFolder() }, enabled = idle)
    }
}

/** A row of Choose a folder: Up one folder, or a folder to open. Not tappable while a look is under way. */
@Composable
private fun FolderRow(text: String, icon: String, enabled: Boolean, onClick: () -> Unit) {
    val t = LocalTones.current
    Panel(onClick = if (enabled) onClick else null, pad = 12.dp) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Ic(icon, 22.dp, if (enabled) t.accent else t.muted)
            Text(text, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
            if (icon == "folder") Ic("right", 18.dp, t.muted)
        }
    }
}

@Composable
private fun Ready(state: AppState, flow: MoveFlow) {
    val t = LocalTones.current
    val p = flow.plan ?: return
    val d = p.drive
    val going = flow.goingIds(p).toSet()
    val goingFiles = p.files.filter { it.id in going }
    val goingBytes = goingFiles.sumOf { it.size }
    val est = MoveCore.estimate(goingBytes, goingFiles.size.toLong(), p.speed.writeBps, p.speed.readBps, p.speed.perFileS, true, 0.0)
    val space = state.space
    SheetTitle(d.label)
    for (line in flow.lines) Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) { Ic("check", 18.dp, t.green); Text(line) }
    HorizontalDivider(color = t.line)
    if (MoveCore.deviceSpaceTight(space.free, space.total)) Note("Your phone is almost full.", "warn") {
        Muted("Free a little room first, so the move can run safely.")
        SoftButton("Clean up scraps first", { state.closeMove(); state.go(Screen.Tier(1)) }, small = true)
    }
    if (!p.fit.fits && !p.fit.unknown && flow.only == null) Note("Your drive has ${human(p.free)} free; you picked ${human(p.fit.needed)}.", "warn") {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            SoftButton("Choose the biggest that fit", { flow.only = p.fit.pick }, small = true, enabled = p.fit.pick.isNotEmpty())
            SoftButton("Pick again", { state.closeMove() }, small = true)
        }
    }
    if (p.fit.tooBig.isNotEmpty()) Note(if (p.fit.tooBig.size == 1) "1 file is over 4 GB. The drive's format (FAT32) cannot hold files that big, so it stays here."
        else "${p.fit.tooBig.size} files are over 4 GB. The drive's format (FAT32) cannot hold files that big, so they stay here.")
    if (p.fit.unknown) Note("This drive does not say how much room it has. If it fills up, ARK Cleanup stops cleanly and keeps the rest here.")
    if (d.kind == "ftp" && d.tls == false) Note("This connection is not encrypted. That is usual for a router's drive at home.")
    if (p.leftOut.scraps > 0) Muted(co.immanuel.arkcleanup.core.plural(p.leftOut.scraps, "item") + " from Safe to clean " + (if (p.leftOut.scraps == 1) "stays" else "stay") + " out: there is nothing in them worth keeping.", small = true)
    if (p.leftOut.gone + p.leftOut.unreadable > 0) Muted(co.immanuel.arkcleanup.core.plural(p.leftOut.gone + p.leftOut.unreadable, "item") + " could not be read and " + (if (p.leftOut.gone + p.leftOut.unreadable == 1) "stays" else "stay") + " here.", small = true)
    if (est != null && goingFiles.isNotEmpty()) Text(MoveCore.etaBefore(est.low, est.high) + " for " + human(goingBytes), fontWeight = FontWeight.SemiBold)
    if (flow.error.isNotEmpty()) Note(flow.error, "warn")
    val canStart = goingFiles.isNotEmpty() && (p.fit.fits || p.fit.unknown || flow.only != null) && flow.busy.isEmpty()
    SheetActions {
        SoftButton("Back", { flow.backToPick() })
        MainButton(if (goingFiles.size == 1) "Move 1 file" else "Move ${goingFiles.size} files", { flow.start() }, enabled = canStart, big = true)
    }
}

@Composable
private fun Progress(state: AppState, flow: MoveFlow) {
    val t = LocalTones.current
    val s = state.moveState
    if (s == null) { CircularProgressIndicator(color = t.accent); return }
    when (s.status) {
        "waiting" -> SheetTitle("Waiting for the drive…", "It carries on by itself when the drive is back.")
        "paused" -> SheetTitle("Moving to ${s.drive.label}", if (s.interrupted) "Paused when ARK Cleanup was closed. Carry on when you are ready." else "Paused.")
        else -> SheetTitle("Moving to ${s.drive.label}", listOfNotNull(s.eta, if (s.speed > 0) human(s.speed.toLong()) + "/s" else null).joinToString(" · ").ifEmpty { null })
    }
    ProgressLine(s.progress.toFloat())
    Muted("${s.moved} of ${s.count} moved · ${human(s.freed)} free again", small = true)
    if (s.signIn) {
        // SPEC.md: a password that no longer works asks again at Carry on; it never fails the move.
        var pw by remember { mutableStateOf("") }
        Note("Sign in to ${s.drive.label}", "warn") {
            Muted("The drive no longer takes the password. Use the sharing user name and password from your router. This is not your Wi-Fi password.")
            OutlinedTextField(pw, { pw = it }, label = { Text("Password") }, singleLine = true, visualTransformation = PasswordVisualTransformation(),
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password), modifier = Modifier.fillMaxWidth())
        }
        SheetActions {
            LinkButton("Stop", { state.runner.stop() }, color = t.red)
            MainButton("Carry on", { state.runner.signInAgain(s.drive, pw) }, enabled = pw.isNotEmpty())
        }
        return
    }
    for (a in s.advice) Note(a)
    if (flow.error.isNotEmpty()) Note(flow.error, "warn")
    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
        for (r in s.files.take(60)) Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(r.name, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            Text(r.text, color = when (r.state) { "failed", "skipped" -> t.red; "done", "removed", "safe" -> t.green; else -> t.muted }, maxLines = 2)
        }
        if (s.files.size > 60) Muted("and ${s.files.size - 60} more", small = true)
    }
    Muted("Stop finishes the current step: files already moved stay moved, the rest stay here, and the unfinished copy is deleted from the drive.", small = true)
    SheetActions {
        LinkButton("Stop", { state.runner.stop() }, color = t.red)
        if (s.status == "paused") MainButton("Carry on", { state.runner.carryOn() })
        else if (s.status != "waiting") SoftButton("Pause", { state.runner.pause() })
        SoftButton("Hide", { state.closeMove() })
    }
}

@Composable
private fun Done(state: AppState, s: co.immanuel.arkcleanup.core.MoveState?) {
    if (s == null) return
    val t = LocalTones.current
    if (s.status == "failed" && s.moved == 0 && s.error.isNotEmpty() && s.stayed == 0) {
        SheetTitle("The move could not start", capital(s.error))
    } else {
        SheetTitle(if (s.moved == 1) "Moved 1 file" else "Moved ${s.moved} files",
            human(s.freed) + " free again on this phone. They are in ARK Cleanup › ${s.folder} on ${s.drive.label}." +
                (if (s.stayed > 0) " ${s.stayed} stayed here: " + s.reasons.joinToString("; ") + "." else "") +
                (if (s.status == "stopped") " The rest stay here." else ""))
    }
    SheetActions {
        LinkButton("See moved files", { state.closeMove(); state.go(Screen.Moved) }, color = t.accent)
        MainButton("Done", { state.closeMove() })
    }
}

@Composable
private fun Guide(onBack: () -> Unit) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    val motion = remember { Settings.Global.getFloat(ctx.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) != 0f }
    var play by remember { mutableStateOf(false) }
    SheetTitle("Use a drive on your router")
    if (motion) {
        if (!play) Row { LinkButton("Watch the video", { play = true }) }
        else AndroidView(factory = { c ->
            VideoView(c).apply {
                setVideoURI(("android.resource://" + c.packageName + "/" + R.raw.drive_guide).toUri())
                setOnPreparedListener { it.isLooping = false; start() }
                setOnErrorListener { _, _, _ -> play = false; true }   // no video: the steps below say it all
            }
        }, modifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f))
    }
    for ((i, st) in GUIDE_STEPS.withIndex()) Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Text("${i + 1}", fontWeight = FontWeight.Bold, color = t.accent)
        Column(Modifier.weight(1f)) {
            Text(st.first, fontWeight = FontWeight.SemiBold)
            Muted(st.second)
        }
    }
    SheetActions { MainButton("Back", onBack) }
}

// ------------------------------------------------------------------------------------------------ the Moved list

@Composable
fun MovedScreen(state: AppState) {
    val t = LocalTones.current
    val rev = state.movedRev
    val list = remember(rev) { state.runner.mover.moved.all() }
    var asking by remember { mutableStateOf<Pair<MovedRec, DriveRec>?>(null) }
    var busy by remember { mutableStateOf("") }
    val waiting = list.filter { it.broughtBack == null }

    fun bringBack(rec: MovedRec, pw: String?) {
        val drive = state.runner.mover.drives.get(rec.driveId) ?: run { state.say("ARK Cleanup no longer knows that drive."); return }
        if (pw != null) state.runner.setPassword(drive, pw)
        else if (drive.network && !drive.guest && drive.user.isNotEmpty() && state.runner.password(drive).isEmpty()) { asking = rec to drive; return }
        busy = rec.id
        state.viewModelScope.launch {
            try {
                val back = withContext(Dispatchers.IO) {
                    if (drive.network) state.runner.discovery.holdProcessOnWifi(true)
                    try {
                        state.runner.mover.bringBack(rec.id, state.runner.dest(drive),
                            File(Environment.getExternalStorageDirectory(), Environment.DIRECTORY_DOWNLOADS)) { f ->
                            // the same figure as the rest of the app (Storage.spaceOf); unknown: let the copy itself find out
                            try { StatFs(generateSequence(f) { it.parentFile }.first { it.exists() }.path).availableBytes } catch (e: Exception) { Long.MAX_VALUE }
                        }
                    } finally { if (drive.network) state.runner.discovery.holdProcessOnWifi(false) }
                }
                state.filesChanged(listOf(back.path))
                state.movedRev++
                state.say("Back in ${back.parentFile?.name ?: back.parent}. The copy on the drive stays there too.")
            } catch (e: CancellationException) { throw e } catch (e: Exception) {
                if (e is SignIn) asking = rec to drive else state.say("Could not bring it back: " + words(e).replaceFirstChar { it.lowercase() })
            } finally { busy = "" }
        }
    }

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Moved to a drive", if (waiting.isEmpty()) null else co.immanuel.arkcleanup.core.plural(waiting.size, "file") + " · " + human(waiting.sumOf { it.size }))
        val st = state.moveState
        if (st != null && !st.finished) Panel(Modifier.padding(horizontal = 16.dp), onClick = { state.openMove() }) {
            Text("A move is under way", fontWeight = FontWeight.SemiBold)
            Muted(listOfNotNull("${st.moved} of ${st.count} moved", st.eta).joinToString(" · "))
        }
        if (list.isEmpty()) { EmptyNote("Nothing has been moved to a drive yet.\n\nSelect files, then tap Move to a drive."); return@Column }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp, top = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(list, key = { it.id }) { m ->
                Panel(pad = 12.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Column(Modifier.weight(1f)) {
                            Text(m.name + " · " + human(m.size) + " · " + m.driveLabel + " · " + m.moved.take(10), maxLines = 2, overflow = TextOverflow.Ellipsis)
                            if (m.broughtBack != null) Muted("Brought back " + m.broughtBack.take(10) + ". The copy on the drive stays there too.", small = true)
                        }
                        if (m.broughtBack == null) SoftButton(if (busy == m.id) "Bringing back…" else "Bring back", { bringBack(m, null) }, small = true, enabled = busy.isEmpty(), iconName = "restore")
                    }
                }
            }
        }
    }
    asking?.let { (rec, drive) ->
        var pw by remember { mutableStateOf("") }
        AlertDialog(onDismissRequest = { asking = null },
            title = { Text("Sign in to ${drive.label}") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Muted("Use the sharing user name and password from your router. This is not your Wi-Fi password.")
                    OutlinedTextField(pw, { pw = it }, label = { Text("Password") }, singleLine = true, visualTransformation = PasswordVisualTransformation(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password), modifier = Modifier.fillMaxWidth())
                }
            },
            confirmButton = { MainButton("Sign in", { asking = null; bringBack(rec, pw) }) },
            dismissButton = { LinkButton("Not now", { asking = null }, color = t.muted) })
    }
}
