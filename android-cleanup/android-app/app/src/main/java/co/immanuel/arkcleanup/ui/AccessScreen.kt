/* The Access tab: every kind of access ARK Cleanup can use, in one place.
 *
 * One entry per capability: what it is, why ARK Cleanup would want it (in plain words, tied to a
 * feature), where it stands now, and a button to ask. Nothing is requested until the person taps,
 * and a phone without NFC or a vibration motor simply shows "Not on this phone".
 *
 * States:  granted      the person said yes
 *          denied       the person said no twice, so Android no longer shows the question
 *          prompt       not asked yet
 *          ready        works without asking (vibration, keeping the screen on, ...)
 *          each         Android shows its own picker every time; nothing is remembered
 *          off          the part exists but is switched off in the phone's settings
 *          unsupported  this phone does not have it
 */
package co.immanuel.arkcleanup.ui

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.hardware.Sensor
import android.hardware.SensorManager
import android.nfc.NfcAdapter
import android.os.Build
import android.provider.Settings
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.data.Notify

val STATE_TEXT = mapOf("granted" to "Allowed", "denied" to "Blocked", "prompt" to "Not asked yet", "ready" to "No permission needed",
    "each" to "Asks each time", "off" to "Switched off", "unsupported" to "Not on this phone")

private val GROUPS = listOf(
    Triple("clean", "For cleaning", "What finding and removing files needs."),
    Triple("care", "For the care tools", "Speaker clean, screen wipe, clipboard and contacts."),
    Triple("check", "For the device check-up", "Sensors and radios, so each part of the phone can be tested."),
)

private class Cap(
    val id: String, val group: String, val icon: String, val title: String, val why: String,
    /** The button's words; empty when there is nothing to ask. */
    val ask: String,
    /** Android permissions behind it, when it is an ordinary "Allow / Don't allow" question. */
    val perms: Array<String> = emptyArray(), val anyOf: Boolean = false,
    val state: ((Context, AppState) -> String)? = null,
    val request: ((Ask, AppState, () -> Unit) -> Unit)? = null,
)

private fun feature(ctx: Context, name: String) = ctx.packageManager.hasSystemFeature(name)

private fun caps(wholeStorage: Boolean): List<Cap> = listOfNotNull(
    // ------------------------------------------------------------ for cleaning
    if (wholeStorage) Cap("files", "clean", "phone", "Files and storage", "Lets ARK Cleanup look through the phone's storage and remove what you pick, with a bin to put things back from. This is the one it works best with.",
        "Allow", state = { _, s -> if (s.allFiles) "granted" else "prompt" }, request = { ask, _, _ -> ask.allFiles() }) else null,
    Cap("folders", "clean", "folder", "Folders you choose", (if (wholeStorage) "The other way in: " else "How ARK Cleanup reaches your files: ") + "Android's own picker hands ARK Cleanup just the folders you choose. It needs no permission, but removals there are final.",
        "Choose a folder", state = { _, s -> if (s.prefs.folders.isNotEmpty()) "granted" else "each" }, request = { ask, _, _ -> ask.pickFolder() }),
    Cap("notifications", "clean", "bell", "Notifications", "A note when a long check finishes while you are in another app, a nudge when it has been a while, and a warning when the phone is nearly full.",
        "Allow", perms = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) arrayOf(Manifest.permission.POST_NOTIFICATIONS) else emptyArray(),
        state = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) null else ({ ctx, _ -> if (Notify.allowed(ctx)) "granted" else "denied" })),
    Cap("usage", "clean", "apps", "Usage access", "Lets the Apps list show how big each app is and when you last opened it. ARK Cleanup reads those two facts and nothing else.",
        "Open the switch", state = { _, s -> if (s.storage.hasUsageAccess()) "granted" else "prompt" }, request = { ask, _, done -> ask.open(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)) { done() } }),
    Cap("background", "clean", "clock", "A short visit in the background", "About once a day Android lets ARK Cleanup empty old things from its bin and check whether a reminder is due. It never looks at your files then.",
        "", state = { _, _ -> "ready" }),
    Cap("wakelock", "clean", "sun", "Keep the screen on", "A long check or a speaker clean should not stop because the screen went dark.", "", state = { _, _ -> "ready" }),
    Cap("homenet", "clean", "wifi", "Home network", "Move to a drive copies the files you pick to your own drive: one plugged into your router, a NAS, or a shared folder on your Wi-Fi. " +
        "ARK Cleanup connects only to addresses inside your home network, and only to the drive you choose; it looks for drives only when you tap Find my drive. " +
        "It never goes on the internet, never uses mobile data, and never reads your Wi-Fi's name. A password you ask it to remember is kept encrypted on this phone and sent only to that drive. " +
        "On Android 14 and later a move you start carries on with the screen off, with a notification showing how far it is.", "", state = { _, _ -> "ready" }),

    // ------------------------------------------------------------ for the care tools
    Cap("vibration", "care", "vibrate", "Vibration", "Shakes water and dust loose during a speaker clean, and tests the vibration motor.", "",
        state = { _, s -> if (s.device.vibrator() != null) "ready" else "unsupported" }),
    Cap("microphone", "care", "mic", "Microphone", "Listens for the test tone to tell you whether the speaker and the microphone both work. Nothing is recorded or kept.",
        "Allow", perms = arrayOf(Manifest.permission.RECORD_AUDIO), state = { ctx, _ -> if (feature(ctx, PackageManager.FEATURE_MICROPHONE)) "" else "unsupported" }),
    Cap("camera", "care", "camera", "Camera and torch", "Shows a live preview so you can spot a smudged lens, tests each camera and switches the torch. Nothing is recorded or kept.",
        "Allow", perms = arrayOf(Manifest.permission.CAMERA), state = { ctx, _ -> if (feature(ctx, PackageManager.FEATURE_CAMERA_ANY)) "" else "unsupported" }),
    Cap("contacts", "care", "people", "Contacts", "Reads names, numbers and email addresses to find the people saved twice. ARK Cleanup changes nothing and keeps nothing.",
        "Allow", perms = arrayOf(Manifest.permission.READ_CONTACTS)),
    Cap("clipboard", "care", "clipboard", "Clipboard", "Clears what you copied last, and can tell you whether something is still sitting there, such as a copied password.", "", state = { _, _ -> "ready" }),
    Cap("fullscreen", "care", "screen", "Full screen", "The screen wipe, the pixel check and the touch test fill the whole display.", "", state = { _, _ -> "ready" }),

    // ------------------------------------------------------------ for the device check-up
    Cap("location", "check", "pinmap", "Location (GPS)", "Checks that the phone can get a position fix and how accurate it is. The position is shown to you and never stored.",
        "Allow", perms = arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION), anyOf = true,
        state = { ctx, _ -> if (feature(ctx, PackageManager.FEATURE_LOCATION)) "" else "unsupported" }),
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S)
        Cap("bluetooth", "check", "bluetooth", "Nearby devices (Bluetooth)", "Checks that the Bluetooth radio can hear nearby devices. ARK Cleanup counts them and connects to none.",
            "Allow", perms = arrayOf(Manifest.permission.BLUETOOTH_SCAN), state = { ctx, _ -> if (feature(ctx, PackageManager.FEATURE_BLUETOOTH_LE)) "" else "unsupported" })
    else Cap("bluetooth", "check", "bluetooth", "Bluetooth", "Reads whether the Bluetooth radio is switched on.", "", state = { ctx, _ -> if (feature(ctx, PackageManager.FEATURE_BLUETOOTH)) "ready" else "unsupported" }),
    Cap("motion", "check", "move", "Motion sensors and compass", "Reads the tilt, rotation and compass sensors to check that the phone senses how it is held.", "",
        state = { ctx, _ -> if (ctx.getSystemService(SensorManager::class.java).getDefaultSensor(Sensor.TYPE_ACCELEROMETER) != null) "ready" else "unsupported" }),
    Cap("light", "check", "bulb", "Light sensor", "Reads the sensor that sets automatic brightness, to check it is not blocked by dirt.", "",
        state = { ctx, _ -> if (ctx.getSystemService(SensorManager::class.java).getDefaultSensor(Sensor.TYPE_LIGHT) != null) "ready" else "unsupported" }),
    Cap("nfc", "check", "nfc", "NFC", "Checks that the NFC reader works by reading the number of a tag or a contactless card held to the back of the phone.",
        "NFC settings", state = { ctx, _ -> val a = NfcAdapter.getDefaultAdapter(ctx); if (a == null) "unsupported" else if (a.isEnabled) "ready" else "off" },
        request = { ask, _, done -> ask.open(Intent(Settings.ACTION_NFC_SETTINGS)) { done() } }),
    Cap("usb", "check", "usb", "USB devices", "Checks the USB port by naming what is plugged in, such as a memory stick or a card reader.", "",
        state = { ctx, _ -> if (feature(ctx, PackageManager.FEATURE_USB_HOST)) "ready" else "unsupported" }),
    Cap("biometric", "check", "finger", "Fingerprint or face unlock", "Only checks whether the phone has a working fingerprint or face sensor. ARK Cleanup never reads it.", "",
        state = { _, s -> if (s.device.biometric().present) "ready" else "unsupported" }),
)

private fun stateOf(cap: Cap, ctx: Context, state: AppState): String {
    val own = try { cap.state?.invoke(ctx, state) ?: "" } catch (e: Exception) { "" }
    if (own.isNotEmpty()) return own
    if (cap.perms.isEmpty()) return "ready"
    val ok = if (cap.anyOf) cap.perms.any { granted(ctx, it) } else granted(ctx, *cap.perms)
    if (ok) return "granted"
    // Android stops showing the question after two refusals; from then on only Settings can change it.
    val activity = ctx as? Activity
    val askedBefore = cap.perms.any { it in state.prefs.asked }
    val canStillAsk = activity == null || cap.perms.any { activity.shouldShowRequestPermissionRationale(it) }
    return if (askedBefore && !canStillAsk) "denied" else "prompt"
}

private fun request(cap: Cap, ask: Ask, state: AppState, done: () -> Unit) {
    val own = cap.request
    if (own != null) own(ask, state, done)
    else if (cap.perms.isNotEmpty()) ask.permissions(cap.perms) { done() }
    else done()
}

/** Worth walking through in "Go through them" when one tap on Android's own question settles it. */
private fun askable(cap: Cap, st: String) = st == "prompt" && cap.perms.isNotEmpty()

@Composable
fun AccessScreen(state: AppState) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val ctx = LocalContext.current
    var tick by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { tick++ }
    val all = remember { caps(state.storage.canAskAllFiles) }
    val rev = state.prefs.rev.intValue
    val states = remember(tick, rev, state.allFiles) { all.associate { it.id to stateOf(it, ctx, state) } }
    var walking by remember { mutableStateOf<List<Cap>?>(null) }
    var step by remember { mutableIntStateOf(0) }

    val allowed = states.values.count { it == "granted" || it == "ready" || it == "each" }
    val open = all.filter { askable(it, states.getValue(it.id)) }
    val blocked = states.values.count { it == "denied" }
    val missing = states.values.count { it == "unsupported" }

    Column(Modifier.fillMaxSize()) {
        BrandBar(state)
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            item("intro") {
                Column {
                    Text("What ARK Cleanup may use", style = MaterialTheme.typography.headlineSmall, modifier = Modifier.semantics { heading() })
                    Muted("ARK Cleanup asks only when you tap, one thing at a time, and says what each is for. You can change your mind in the phone's settings at any time.")
                }
            }
            item("summary") {
                Panel {
                    Text("$allowed of ${all.size} allowed or ready", style = MaterialTheme.typography.titleMedium)
                    Muted(listOfNotNull(if (open.isNotEmpty()) plural(open.size, "question") + " not asked yet" else "Nothing left to ask",
                        if (blocked > 0) "$blocked blocked" else null, if (missing > 0) "$missing not on this phone" else null).joinToString(" · "))
                    if (open.isNotEmpty()) Box(Modifier.padding(top = 10.dp)) { MainButton("Go through them", { walking = open; step = 0 }) }
                }
            }
            item("privacy") { Note("ARK Cleanup connects to nothing but a drive you choose on your home network, and only when you move files there. Whatever it is allowed to see stays on this phone.", "good") }
            for ((gid, title, sub) in GROUPS) {
                item("g:$gid") { SectionTitle(title, sub) }
                item("list:$gid") {
                    Panel(pad = 6.dp) {
                        for ((i, cap) in all.filter { it.group == gid }.withIndex()) {
                            val st = states.getValue(cap.id)
                            if (i > 0) HorizontalDivider(color = t.line, modifier = Modifier.padding(horizontal = 8.dp))
                            Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 10.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                                Box(Modifier.size(40.dp).clip(CircleShape).background(if (st == "unsupported") t.soft else t.accentSoft), contentAlignment = Alignment.Center) {
                                    Ic(cap.icon, 22.dp, if (st == "unsupported") t.muted else t.accent)
                                }
                                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    Text(cap.title, fontWeight = FontWeight.SemiBold, color = if (st == "unsupported") t.muted else t.ink)
                                    StatePill(st)
                                    Muted(cap.why)
                                    when {
                                        st == "denied" -> SoftButton("Change it in Settings", { ask.open(state.storage.appSettingsIntent()) { tick++ } }, small = true, iconName = "open")
                                        cap.id == "files" && st == "granted" -> {}
                                        cap.ask.isNotEmpty() && (st == "prompt" || st == "each" || st == "off") -> SoftButton(cap.ask, { request(cap, ask, state) { tick++ } }, small = true, desc = cap.ask + ": " + cap.title)
                                    }
                                }
                            }
                        }
                    }
                }
            }
            item("help") {
                Panel(pad = 14.dp) {
                    Expand("Something says “Blocked”. How do I change it?") {
                        Muted("After two refusals Android stops showing the question. Open ARK Cleanup's page in Settings, then Permissions, and allow it there.")
                        Muted("“Not on this phone” means the phone does not have that part, so there is nothing to allow.")
                        SoftButton("Open ARK Cleanup's page in Settings", { ask.open(state.storage.appSettingsIntent()) { tick++ } }, small = true, iconName = "open")
                    }
                }
            }
        }
    }

    val list = walking
    if (list != null) {
        val cap = list.getOrNull(step)
        Sheet({ walking = null }) {
            if (cap == null) {
                SheetTitle("That was all of them", "You can come back to this screen whenever you want to change something.")
                SheetActions { MainButton("Done", { walking = null }) }
            } else {
                Muted((step + 1).toString() + " of " + list.size)
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Box(Modifier.size(48.dp).clip(CircleShape).background(t.accentSoft), contentAlignment = Alignment.Center) { Ic(cap.icon, 26.dp, t.accent) }
                    SheetTitle(cap.title)
                }
                Text(cap.why)
                Muted("Android asks next. Whatever you answer, ARK Cleanup moves on to the next one.")
                SheetActions {
                    LinkButton("Skip", { step++ }, color = t.muted)
                    MainButton("Ask me", { request(cap, ask, state) { tick++; step++ } }, big = true)
                }
            }
        }
    }
}

@Composable
private fun StatePill(st: String) {
    val t = LocalTones.current
    val (bg, fg) = when (st) {
        "granted" -> t.greenSoft to t.green
        "denied" -> t.redSoft to t.red
        "prompt", "off" -> t.amberSoft to t.amber
        else -> t.soft to t.muted
    }
    Row { Pill(STATE_TEXT[st] ?: st, bg, fg) }
}
