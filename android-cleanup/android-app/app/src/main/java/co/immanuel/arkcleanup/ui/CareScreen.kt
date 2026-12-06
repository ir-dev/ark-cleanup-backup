/* The Care tab: tools that look after the phone itself rather than its files, each using a piece
 * of hardware, and a check-up that reads what the phone reports about itself and tests each part.
 * A permission is only asked for when the tool that needs it is started.
 */
package co.immanuel.arkcleanup.ui

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.AudioManager
import android.os.Build
import android.provider.ContactsContract
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import co.immanuel.arkcleanup.core.Contact
import co.immanuel.arkcleanup.core.ContactReport
import co.immanuel.arkcleanup.core.SPEAKER_SECONDS
import co.immanuel.arkcleanup.core.findDuplicateContacts
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.maskNumber
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.speakerHz
import co.immanuel.arkcleanup.data.Fact
import co.immanuel.arkcleanup.data.TonePlayer
import co.immanuel.arkcleanup.data.beep
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.math.ceil

fun granted(ctx: Context, vararg perms: String): Boolean = perms.all { ContextCompat.checkSelfPermission(ctx, it) == PackageManager.PERMISSION_GRANTED }

/** Runs `then` once the permission is held, asking for it first when it is not. */
fun withPermission(ctx: Context, ask: Ask, state: AppState, perms: Array<String>, denied: String, anyOf: Boolean = false, then: () -> Unit) {
    val ok: () -> Boolean = { if (anyOf) perms.any { granted(ctx, it) } else granted(ctx, *perms) }
    if (ok()) { then(); return }
    ask.permissions(perms) { if (ok()) then() else state.say(denied, "Settings") { ask.open(state.storage.appSettingsIntent(), null) } }
}

private class Check(val id: String, val icon: String, val title: String, val read: () -> Fact, val test: (() -> Unit)? = null, val testLabel: String = "Test")

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun CareScreen(state: AppState) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val ctx = LocalContext.current
    val view = LocalView.current
    val scope = rememberCoroutineScope()
    val dev = state.device
    var sheet by remember { mutableStateOf("") }
    var contacts by remember { mutableStateOf<ContactReport?>(null) }
    var refresh by remember { mutableIntStateOf(0) }
    val closeSheet = { sheet = "" }

    fun clipWipe() {
        val cm = ctx.getSystemService(ClipboardManager::class.java)
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) cm.clearPrimaryClip() else cm.setPrimaryClip(ClipData.newPlainText("", ""))
            state.say("Clipboard cleared.")
        } catch (e: Exception) { state.say("Android did not allow it: " + (e.message ?: "")) }
    }
    fun clipPeek() {
        val text = try { ctx.getSystemService(ClipboardManager::class.java).primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(ctx)?.toString() ?: "" } catch (e: Exception) { "" }
        if (text.isBlank()) state.say("The clipboard is empty, or holds something that is not text.")
        else state.say("The clipboard holds " + plural(text.length, "character") + " of text" + (if (Regex("\\d{6,}").containsMatchIn(text)) ", including a long number" else "") + ". ARK Cleanup has not kept it.")
    }
    fun checkContacts() = withPermission(ctx, ask, state, arrayOf(Manifest.permission.READ_CONTACTS), "Without that permission ARK Cleanup cannot look for contacts saved twice.") {
        scope.launch {
            contacts = withContext(Dispatchers.IO) { findDuplicateContacts(readContacts(ctx)) }
            sheet = "contacts"
        }
    }

    val checks = remember(refresh) {
        listOf(
            Check("battery", "battery", "Battery", { dev.battery() }),
            Check("memory", "chip", "Memory and processor", { dev.memory() }),
            Check("screen", "screen", "Screen", { dev.screen(view.display) }),
            Check("network", "wifi", "Connection", { dev.network() }),
            Check("storage", "disk", "Storage", { Fact(human(state.space.used) + " used of " + human(state.space.total) + ", " + human(state.space.free) + " free") }),
            Check("touch", "hand", "Touch screen", { dev.touch() }, { state.stage = Stage.Touch }),
            Check("vibration", "vibrate", "Vibration motor", { if (dev.vibrator() != null) Fact("Three buzzes: short, short, long") else Fact("This device has no vibration motor", false) },
                { dev.buzz(longArrayOf(0, 200, 120, 200, 120, 500)); state.say("Three buzzes sent. Feel nothing? Check that touch vibration is on in Settings.") }),
            Check("speaker", "speaker", "Speaker", { Fact("Plays two short notes") }, { scope.launch { beep(660.0, 0.35); beep(990.0, 0.35) } }),
            Check("mic", "mic", "Microphone", { if (dev.hasMicrophone()) Fact("Shows a live level; can listen for the speaker") else Fact("This device has no microphone", false) },
                { withPermission(ctx, ask, state, arrayOf(Manifest.permission.RECORD_AUDIO), "Without the microphone permission this test cannot run.") { sheet = "mic" } }),
            Check("camera", "camera", "Cameras and torch", { dev.cameras() },
                { withPermission(ctx, ask, state, arrayOf(Manifest.permission.CAMERA), "Without the camera permission this test cannot run.") { sheet = "camera" } }),
            Check("gps", "pinmap", "Location (GPS)", { dev.gps() },
                { withPermission(ctx, ask, state, arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION), "Without the location permission this test cannot run.", anyOf = true) { sheet = "gps" } }),
            Check("motion", "move", "Motion sensors, compass and light", { dev.sensors() }, { sheet = "motion" }),
            Check("bluetooth", "bluetooth", "Bluetooth", { dev.bluetooth() },
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) ({ withPermission(ctx, ask, state, arrayOf(Manifest.permission.BLUETOOTH_SCAN), "Without the nearby devices permission this test cannot run.") { sheet = "bluetooth" } }) else null),
            Check("nfc", "nfc", "NFC", { dev.nfc() }, { sheet = "nfc" }),
            Check("usb", "usb", "USB port", { dev.usb() }, { refresh++ }, "Look again"),
            Check("biometric", "finger", "Fingerprint or face unlock", { dev.biometric() }),
        )
    }
    val facts = remember(refresh) { androidx.compose.runtime.mutableStateMapOf<String, Fact>() }
    LaunchedEffect(refresh) { for (c in checks) facts[c.id] = withContext(Dispatchers.Default) { try { c.read() } catch (e: Exception) { Fact("Could not be read") } } }

    Column(Modifier.fillMaxSize()) {
        BrandBar(state)
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            item("intro") {
                Column {
                    Text("Care for the phone itself", style = MaterialTheme.typography.headlineSmall, modifier = Modifier.semantics { heading() })
                    Muted("Clear the speaker, wipe the screen without setting anything off, and test each part of the phone.")
                }
            }
            item("speaker") { Tool("speaker", "Speaker clean", "A low tone and vibration shake water and dust out of the speaker grille.") { MainButton("Start", { sheet = "speaker" }) } }
            item("wipe") {
                Tool("screen", "Screen wipe", "Locks the touch screen so you can wipe the glass without opening or deleting anything. White shows smudges, black shows dust.") {
                    SoftButton("White", { state.stage = Stage.Wipe(true) }, small = true); SoftButton("Black", { state.stage = Stage.Wipe(false) }, small = true)
                }
            }
            item("pixels") { Tool("grid", "Pixel check", "Fills the screen with one colour at a time so a dead or stuck pixel stands out.") { SoftButton("Start", { state.stage = Stage.Pixels }, small = true) } }
            item("clipboard") {
                Tool("clipboard", "Clipboard wipe", "Clears the last thing you copied, such as a password or a card number, so no other app can read it.") {
                    MainButton("Wipe", { clipWipe() }); LinkButton("What is on it?", { clipPeek() }, color = t.muted)
                }
            }
            item("contacts") {
                Tool("people", "Duplicate contacts", "Finds the people saved more than once: the same number, the same email address, or the same name. ARK Cleanup only reads; nothing is changed or kept.") {
                    SoftButton("Check my contacts", { checkContacts() }, small = true)
                }
            }
            item("checkTitle") { SectionTitle("Device check-up", "What the phone reports about itself, and a test for each part. Nothing is sent anywhere.") }
            item("checks") {
                Panel(pad = 6.dp) {
                    for ((i, c) in checks.withIndex()) {
                        val fact = facts[c.id]
                        if (i > 0) HorizontalDivider(color = t.line, modifier = Modifier.padding(horizontal = 8.dp))
                        Row(Modifier.fillMaxWidth().heightIn(min = 60.dp).padding(horizontal = 8.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                            Ic(c.icon, 24.dp, if (fact?.present == false) t.muted else t.accent)
                            Column(Modifier.weight(1f)) {
                                Text(c.title, fontWeight = FontWeight.SemiBold, color = if (fact?.present == false) t.muted else t.ink)
                                Muted(fact?.text ?: "…", small = true)
                            }
                            if (c.test != null && fact?.present != false) SoftButton(c.testLabel, c.test, small = true, desc = c.testLabel + ": " + c.title)
                        }
                    }
                }
            }
        }
    }

    when (sheet) {
        "speaker" -> SpeakerSheet(state, closeSheet)
        "mic" -> MicSheet(closeSheet)
        "camera" -> CameraSheet(state, closeSheet)
        "gps" -> GpsSheet(closeSheet)
        "motion" -> MotionSheet(closeSheet)
        "nfc" -> NfcSheet(closeSheet)
        "bluetooth" -> BluetoothSheet(state, closeSheet)
        "contacts" -> contacts?.let { ContactsSheet(it, closeSheet) }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Tool(ic: String, title: String, text: String, actions: @Composable () -> Unit) {
    val t = LocalTones.current
    Panel {
        Row(horizontalArrangement = Arrangement.spacedBy(14.dp)) {
            Box(Modifier.size(44.dp).clip(CircleShape).background(t.accentSoft), contentAlignment = Alignment.Center) { Ic(ic, 24.dp, t.accent) }
            Column(Modifier.weight(1f)) {
                Text(title, style = MaterialTheme.typography.titleSmall)
                Muted(text, Modifier.padding(top = 2.dp, bottom = 10.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) { actions() }
            }
        }
    }
}

// ------------------------------------------------------------------ speaker clean

@Composable
private fun SpeakerSheet(state: AppState, onClose: () -> Unit) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    var player by remember { mutableStateOf<TonePlayer?>(null) }
    var elapsed by remember { mutableDoubleStateOf(0.0) }
    var done by remember { mutableStateOf(false) }
    val am = remember { ctx.getSystemService(AudioManager::class.java) }
    var volume by remember { mutableIntStateOf(100 * am.getStreamVolume(AudioManager.STREAM_MUSIC) / am.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)) }
    val stop = { player?.stop(); player = null; state.device.stopBuzz() }
    DisposableEffect(Unit) { onDispose { stop() } }
    KeepScreenOn(player != null)
    Sheet({ stop(); onClose() }) {
        SheetTitle("Speaker clean", "Turn the media volume all the way up and hold the phone with the speaker facing down. It runs for $SPEAKER_SECONDS seconds.")
        Text(if (done) "Done" else ceil(SPEAKER_SECONDS - elapsed).toInt().coerceAtLeast(0).toString(), fontSize = 56.sp, fontWeight = FontWeight.ExtraBold, textAlign = TextAlign.Center, modifier = Modifier.fillMaxWidth())
        ProgressLine((elapsed / SPEAKER_SECONDS).toFloat())
        if (volume < 70 && player == null) Note("The media volume is at $volume%. Use the volume buttons to turn it up, or the tone will be too quiet to do much.", "warn")
        Note("The tone is loud on purpose. Take headphones off first, and keep it away from your ear.")
        SheetActions {
            LinkButton("Close", { stop(); onClose() }, color = t.muted)
            MainButton(if (player != null) "Stop" else if (done) "Run again" else "Start", {
                if (player != null) { stop(); return@MainButton }
                done = false; elapsed = 0.0
                volume = 100 * am.getStreamVolume(AudioManager.STREAM_MUSIC) / am.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
                val p = TonePlayer()
                player = p
                state.device.buzz(longArrayOf(0, 180, 70), 0)
                p.play(SPEAKER_SECONDS.toDouble(), 1f, ::speakerHz, { elapsed = it }) { finished ->
                    if (player === p) { player = null; state.device.stopBuzz() }
                    if (finished) { done = true; elapsed = SPEAKER_SECONDS.toDouble(); state.say("Finished. Dab the grille dry and try a song.") }
                }
            }, big = true)
        }
    }
}

// ------------------------------------------------------------------ duplicate contacts

private fun readContacts(ctx: Context): List<Contact> {
    class Row(var name: String = "", val tels: MutableList<String> = ArrayList(), val emails: MutableList<String> = ArrayList())
    val byId = LinkedHashMap<Long, Row>()
    ctx.contentResolver.query(ContactsContract.Contacts.CONTENT_URI, arrayOf(ContactsContract.Contacts._ID, ContactsContract.Contacts.DISPLAY_NAME_PRIMARY), null, null, null)?.use { c ->
        while (c.moveToNext()) byId[c.getLong(0)] = Row(c.getString(1) ?: "")
    }
    ctx.contentResolver.query(ContactsContract.Data.CONTENT_URI, arrayOf(ContactsContract.Data.CONTACT_ID, ContactsContract.Data.MIMETYPE, ContactsContract.Data.DATA1),
        ContactsContract.Data.MIMETYPE + " IN (?, ?)", arrayOf(ContactsContract.CommonDataKinds.Phone.CONTENT_ITEM_TYPE, ContactsContract.CommonDataKinds.Email.CONTENT_ITEM_TYPE), null)?.use { c ->
        while (c.moveToNext()) {
            val row = byId[c.getLong(0)] ?: continue
            val value = c.getString(2) ?: continue
            if (c.getString(1) == ContactsContract.CommonDataKinds.Phone.CONTENT_ITEM_TYPE) row.tels.add(value) else row.emails.add(value)
        }
    }
    return byId.values.map { Contact(it.name, it.tels, it.emails) }
}

@Composable
private fun ContactsSheet(report: ContactReport, onClose: () -> Unit) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    Sheet(onClose) {
        SheetTitle(if (report.groups.isNotEmpty()) plural(report.groups.size, "group") + " of look-alikes" else "No duplicates", "Checked " + plural(report.checked, "contact") + ". ARK Cleanup has not kept any of them.")
        if (report.groups.isEmpty()) Note("No two of them share a number, an email address or a name.", "good")
        for (g in report.groups.take(60)) Column(Modifier.fillMaxWidth().clip(ButtonShape).background(t.soft).padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(g.reason, color = t.muted, style = MaterialTheme.typography.labelMedium)
            for (m in g.members) Column {
                Text(m.name, fontWeight = FontWeight.SemiBold)
                Muted((m.tels.map(::maskNumber) + m.emails).joinToString(", ").ifEmpty { "no number" }, small = true)
            }
        }
        if (report.groups.size > 60) Muted("… and " + (report.groups.size - 60) + " more groups.")
        if (report.groups.isNotEmpty()) Note("ARK Cleanup does not change your contacts. To merge them: Contacts › Organise (or Fix & manage) › Merge & fix.")
        SheetActions {
            if (report.groups.isNotEmpty()) SoftButton("Open Contacts", { ask.open(Intent(Intent.ACTION_VIEW, ContactsContract.Contacts.CONTENT_URI), null) }, iconName = "open")
            MainButton("Done", onClose)
        }
    }
}
