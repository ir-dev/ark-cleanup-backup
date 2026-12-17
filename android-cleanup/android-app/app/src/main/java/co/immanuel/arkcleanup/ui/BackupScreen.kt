/* ARK Cleanup for Android: the Back up by itself screen and its card on the first screen (move-spec/SPEC.md "The screen
 * in every app"; the Mac's section#backupBox in web/templates/index.html is the reference for the layout).
 *
 *   the answer   headline, sentence and at most one button, toned by its code
 *   the switch   Back up by itself, and its one line
 *   Where        the drive and Change (none yet: Choose a drive), and the room line under it
 *   What         the kinds, the folders with ticks, the folders added, Add a folder…, the kinds hint, WhatsApp
 *   When         while charging, on Wi-Fi; also on battery; also on mobile data
 *   buttons      Back up now · Check my backup · Bring everything back, and the line about the check
 *   Everyone on {drive}, once a run has reached the drive
 *   Make room by itself
 *
 * What to show and what a tap does are decided in core/BackupView.kt (BackupView, BackupDesk), where the JVM tests
 * reach them (BackupScreenTest); this file draws them. A name, a line or a number that came from a drive is only ever
 * shown as text. The drive is chosen with Move to a drive's own picker, check and sign-in (ui/MoveSheet.kt).
 */
package co.immanuel.arkcleanup.ui

import android.Manifest
import android.app.Application
import android.net.Uri
import android.os.Build
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewModelScope
import co.immanuel.arkcleanup.core.BackupDesk
import co.immanuel.arkcleanup.core.BackupSettings
import co.immanuel.arkcleanup.core.BackupStatus
import co.immanuel.arkcleanup.core.BackupView
import co.immanuel.arkcleanup.core.ChatOffer
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.FolderMap
import co.immanuel.arkcleanup.core.FolderRow
import co.immanuel.arkcleanup.core.RoomOffer
import co.immanuel.arkcleanup.data.Notify
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * The backup screen's model: what the screen and the card show, read from the engine off the main thread (every second
 * while a run, a check or Make room is at work, every few seconds otherwise), and every tap as one call to BackupDesk.
 * Lives in AppState, so a turn of the phone keeps an open sheet or question.
 */
class BackupUi(private val state: AppState) {
    private val app: Application get() = state.getApplication()
    val desk = BackupDesk(state.runner)
    /** Taps change backup.json one at a time, in the order they came, and the full looks queue up behind them. */
    private val lane = Dispatchers.IO.limitedParallelism(1)

    /** The answer and everything else Backup.status() says; null until the first look. */
    var st by mutableStateOf<BackupStatus?>(null)
        private set
    var on by mutableStateOf(false)
        private set
    var kinds by mutableStateOf("memories")
        private set
    var onBattery by mutableStateOf(false)
        private set
    var onMetered by mutableStateOf(false)
        private set
    var room by mutableStateOf("never")
        private set
    var folders by mutableStateOf(emptyList<FolderRow>())
        private set
    var chats by mutableStateOf(emptyList<ChatOffer>())
        private set
    var roomOffer by mutableStateOf<RoomOffer?>(null)
        private set
    /** This phone's name, for "{drive} › ARK Cleanup › {device folder} › {target}". */
    var device by mutableStateOf("")
        private set

    /** Add a folder…: Android's folder window is open (MainActivity, Ask.pickBackupFolder). */
    var choosing by mutableStateOf(false)
    /** The sheet that names an added folder's folder on the drive: the folder, its field, its button, what it refused. */
    var map by mutableStateOf<FolderMap?>(null)
        private set
    var mapTarget by mutableStateOf("")
        private set
    var mapButton by mutableStateOf("")
        private set
    var mapWarn by mutableStateOf("")
        private set
    var mapBusy by mutableStateOf(false)
        private set
    /** The questions: Stop backing up {folder}?, Make room now (asked once before anything is removed), notifications. */
    var removing by mutableStateOf<FolderRow?>(null)
    var roomAsk by mutableStateOf<RoomOffer?>(null)
    var askNotify by mutableStateOf(false)
        private set
    /** Make room now from this screen is at work; what it did is said when it ends. */
    var rooming by mutableStateOf(false)
        private set

    /** Main thread only. A tap bumps `gen`, so a look that began before it cannot undo what the screen already shows. */
    private var gen = 0
    private var pending = 0
    private var needed: Boolean? = null

    // ---------------------------------------------------------------------------------------------- looking

    private class Seen(val st: BackupStatus, val set: BackupSettings, val folders: List<FolderRow>, val chats: List<ChatOffer>, val room: RoomOffer?, val device: String)

    private fun settings(s: BackupSettings) { on = s.on; kinds = s.kinds; onBattery = s.onBattery; onMetered = s.onMetered; room = s.room }

    /**
     * Everything the screen shows (`all`), or only the answer and the settings (the card, and the looks in between: the
     * folders, the WhatsApp offer and Make room now change only with a tap or a run).
     */
    suspend fun refresh(all: Boolean = true) {
        val g = gen
        try {
            if (all) {
                val known = device
                val seen = withContext(lane) {
                    Seen(desk.status(), desk.settings(), desk.folders(), desk.chatOffers(), desk.roomOffer(), known.ifEmpty { state.runner.deviceName() })
                }
                st = seen.st
                device = seen.device
                if (g == gen) { settings(seen.set); folders = seen.folders; chats = seen.chats; roomOffer = seen.room }
            } else {
                val (s, set) = withContext(Dispatchers.IO) { desk.status() to desk.settings() }
                st = s
                if (g == gen && pending == 0) settings(set)
            }
        } catch (e: CancellationException) { throw e } catch (e: Exception) { return /* the screen stays as it was; the next look tries again */ }
        // SPEC.md "A reminder": taken down as soon as the answer no longer needs the person.
        val now = st?.needsPerson ?: return
        if (now != needed) { if (!now) Notify.cancelBackup(app); needed = now }
    }

    /** While the screen (`all`) or the card is in front: looks again every second while something is at work, else every few seconds. */
    suspend fun watch(all: Boolean) {
        refresh(all)
        while (true) {
            val was = st?.busy == true
            delay(if (was) 1000L else 4000L)
            refresh(all = false)
            if (all && was && st?.busy != true) refresh(all = true)      // a run, a check or Make room ended: what it changed shows
        }
    }

    // ---------------------------------------------------------------------------------------------- tapping

    /** One tap: its call off the main thread, after the taps before it; what it says, said; then the screen as it is now. */
    private fun tap(call: () -> String) {
        gen++; pending++
        state.viewModelScope.launch {
            try {
                val said = try { withContext(lane) { call() } } catch (e: CancellationException) { throw e } catch (e: Exception) { e.message ?: e.javaClass.simpleName }
                if (said.isNotEmpty()) state.say(said)
            } finally { pending-- }
            refresh()
        }
    }

    /** A tap that may lead on: to the drive picker, the sign-in, or the question about notifications. */
    private fun step(call: () -> BackupDesk.Next) {
        gen++; pending++
        state.viewModelScope.launch {
            val next = try { withContext(lane) { call() } }
                catch (e: CancellationException) { throw e }
                catch (e: Exception) { state.say(e.message ?: e.javaClass.simpleName); BackupDesk.Next.Done }
                finally { pending-- }
            refresh()
            when (next) {
                BackupDesk.Next.Done -> {}
                BackupDesk.Next.TurnedOn -> { if (state.screen != Screen.Backup) state.go(Screen.Backup); askIfDue() }
                is BackupDesk.Next.ChooseDrive -> chooseDrive(next.thenOn)
                is BackupDesk.Next.SignIn -> signIn(next.drive)
            }
        }
    }

    /** The answer's button, on the screen or on the card (SPEC.md "The answer's buttons"). */
    fun press() = step { desk.press() }

    /** The Back up by itself switch. Turned on with no drive chosen, it waits for the drive picker. */
    fun switch(to: Boolean) {
        if (!to || st?.drive != null) on = to
        step { desk.switch(to) }
    }

    /**
     * Move to a drive's picker, check and sign-in, choosing the backup's drive (Where, Set up backup, the switch). Once
     * the drive has passed its check it is the backup's drive; with `thenOn` the backup is turned on with what is ticked
     * and the first run starts.
     */
    fun chooseDrive(thenOn: Boolean = false) {
        state.moveFlow = MoveFlow(state, null, "backup") { rec -> step { desk.driveChosen(rec, thenOn = thenOn) } }
    }

    /**
     * Sign in: straight to the sign-in (or the check) of the backup's own drive, and a run follows. The check must
     * find that drive's own marker at its address (`expect`; SPEC.md "Signing in again proves the drive").
     */
    private fun signIn(drive: DriveRec) {
        val flow = MoveFlow(state, null, "backup", expect = drive.id) { rec -> step { desk.driveChosen(rec, thenRun = true) } }
        state.moveFlow = flow
        flow.chooseRemembered(drive)
    }

    fun kinds(to: String) { kinds = to; tap { desk.kinds(to); "" } }

    fun tick(row: FolderRow, to: Boolean) {
        folders = folders.map { if (it.path == row.path) FolderRow(it.path, it.shown, to, it.target, it.here) else it }
        tap { desk.tick(row.path, to) }          // the last ticked folder stays ticked: "Keep at least one folder ticked."
    }

    fun onBattery(to: Boolean) { onBattery = to; tap { desk.onBattery(to); "" } }
    fun onMetered(to: Boolean) { onMetered = to; tap { desk.onMetered(to); "" } }
    fun room(rule: String) { room = rule; tap { desk.room(rule); "" } }
    fun addChat(offer: ChatOffer) = tap { desk.addChat(offer) }
    fun backUpNow() = tap { desk.backUpNow(); "" }
    fun check() = tap { desk.check() }
    fun remove(row: FolderRow) { removing = null; tap { desk.remove(row.path); "" } }

    /** Bring everything back: the same picker, then the drive's device folders (ui/MoveSheet.kt, purpose "restore"). */
    fun restore() { state.moveFlow = MoveFlow(state, null, "restore") }

    // -- a folder of the person's own (SPEC.md "Folders of your own")

    /** The folder chosen in Android's folder window (null: it was closed): made a real path, then the sheet that names its folder on the drive. */
    fun picked(uri: Uri?) {
        choosing = false
        if (uri == null) return
        state.viewModelScope.launch {
            val (m, said, button) = try {
                withContext(lane) {
                    val (m, said) = desk.picked(state.storage.fileOf(uri)?.path)
                    Triple(m, said, if (m != null) desk.mapButton(m) else "")
                }
            } catch (e: CancellationException) { throw e } catch (e: Exception) { Triple(null, e.message ?: e.javaClass.simpleName, "") }
            if (m != null) openMap(m, button) else if (said.isNotEmpty()) state.say(said)
        }
    }

    /** Change on an added folder: the same sheet, with the folder on the drive it goes to now. */
    fun change(row: FolderRow) {
        val m = desk.mapOf(row)
        state.viewModelScope.launch {
            val button = try { withContext(lane) { desk.mapButton(m) } } catch (e: CancellationException) { throw e } catch (e: Exception) { BackupView.SAVE }
            openMap(m, button)
        }
    }

    private fun openMap(m: FolderMap, button: String) { map = m; mapTarget = m.target; mapButton = button; mapWarn = "" }

    fun target(text: String) { mapTarget = text; mapWarn = "" }

    fun closeMap() { map = null; mapWarn = "" }

    /** Save, or Add and back up now (no drive yet: Add). Refused: the sheet stays and says why. */
    fun saveMap() {
        val m = map ?: return
        if (mapBusy) return
        val target = mapTarget
        mapBusy = true
        gen++
        state.viewModelScope.launch {
            try {
                val said = try { withContext(lane) { desk.save(m, target) } } catch (e: CancellationException) { throw e } catch (e: Exception) { e.message ?: e.javaClass.simpleName }
                if (said.isNotEmpty()) mapWarn = said else if (map === m) closeMap()
            } finally { mapBusy = false }
            refresh()
        }
    }

    // -- Make room now

    /** Make room now, after its one question: at work in the background (the answer shows how far), then it says what it did. */
    fun roomNow() {
        roomAsk = null
        if (rooming) return
        rooming = true
        state.viewModelScope.launch {
            try {
                val (said, removed) = withContext(Dispatchers.IO) { desk.roomNow() }
                state.say(said)
                if (removed > 0) { state.filesChanged(); state.movedRev++ }
            } finally { rooming = false }
            refresh()
        }
    }

    // -- notifications (SPEC.md "A reminder")

    /** Asked once, on Android 13 and later, when the backup has just been turned on; never again, whatever the answer. */
    private fun askIfDue() {
        val prefs = state.prefs
        val askedBefore = prefs.backupNotifyAsked ||
            (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && Manifest.permission.POST_NOTIFICATIONS in prefs.asked)
        if (BackupView.askNotifications(Build.VERSION.SDK_INT, Notify.allowed(app), askedBefore)) askNotify = true
    }

    /** Allow (then Android's own question) or Not now. Declined: no reminders, and nothing else changes. */
    fun answerNotify(allow: Boolean, ask: Ask) {
        askNotify = false
        state.prefs.backupNotifyAsked = true
        if (allow && Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) ask.permissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS)) { }
    }
}

// ------------------------------------------------------------------------------------------------ the screen

@Composable
fun BackupScreen(state: AppState) {
    val ui = state.backupUi
    val t = LocalTones.current
    val ask = LocalAsk.current
    val owner = LocalLifecycleOwner.current
    LaunchedEffect(owner) { owner.repeatOnLifecycle(Lifecycle.State.STARTED) { ui.watch(all = true) } }
    val st = ui.st
    KeepScreenOn(st != null && (st.checking || st.rooming))
    Column(Modifier.fillMaxSize()) {
        TitleBar(state, BackupView.TITLE)
        if (st == null) {
            Box(Modifier.fillMaxWidth().padding(32.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator(color = t.accent) }
            return@Column
        }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 4.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            item("answer") {
                Panel {
                    Answer(BackupView.answer(st)) { ui.press() }
                    OnSwitch(ui.on) { ui.switch(it) }
                }
            }
            if (!state.allFiles) item("access") {
                Note(BackupView.NO_ACCESS, "warn") {
                    if (state.storage.canAskAllFiles) SoftButton(BackupView.ALLOW_ACCESS, { ask.allFiles() }, Modifier.padding(top = 6.dp), small = true)
                }
            }
            item("rows") {
                Panel {
                    Where(ui, st)
                    HorizontalDivider(Modifier.padding(vertical = 10.dp), color = t.line)
                    What(state, ui, st)
                    HorizontalDivider(Modifier.padding(vertical = 10.dp), color = t.line)
                    When(ui)
                }
            }
            item("buttons") { Buttons(ui, st) }
            if (st.family.isNotEmpty()) item("family") { Everyone(st) }
            item("room") { MakeRoom(ui, st) }
        }
    }
    ui.map?.let { MapSheet(ui, it, st?.drive?.label) }
    ui.removing?.let { row ->
        AlertDialog(onDismissRequest = { ui.removing = null },
            text = { Text(BackupView.stopFolder(row.shown, st?.drive?.label)) },
            confirmButton = { MainButton(BackupView.REMOVE, { ui.remove(row) }, danger = true) },
            dismissButton = { LinkButton(BackupView.CANCEL, { ui.removing = null }, color = t.muted) })
    }
    ui.roomAsk?.let { offer ->
        AlertDialog(onDismissRequest = { ui.roomAsk = null },
            text = { Text(offer.question) },
            confirmButton = { MainButton(BackupView.REMOVE, { ui.roomNow() }, danger = true) },
            dismissButton = { LinkButton(BackupView.CANCEL, { ui.roomAsk = null }, color = t.muted) })
    }
    if (ui.askNotify) AlertDialog(onDismissRequest = { ui.answerNotify(false, ask) },
        text = { Text(BackupView.NOTIFY_ASK) },
        confirmButton = { MainButton(BackupView.ALLOW, { ui.answerNotify(true, ask) }) },
        dismissButton = { LinkButton(BackupView.NOT_NOW, { ui.answerNotify(false, ask) }, color = t.muted) })
}

/** The colour of the answer and its soft background (the Mac's .bkAnswer tones). */
private fun Tones.of(tone: String): Pair<Color, Color> = when (tone) {
    "good" -> green to greenSoft
    "going" -> accent to accentSoft
    "warn" -> amber to amberSoft
    "bad" -> red to redSoft
    else -> muted to soft
}

/** The answer (SPEC.md "Is everything safe?"): headline, sentence, how far the job is, and at most one button. */
@Composable
private fun Answer(a: BackupView.Answer, onPress: () -> Unit) {
    val t = LocalTones.current
    val (tone, soft) = t.of(a.tone)
    Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(soft).padding(horizontal = 14.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Box(Modifier.size(12.dp).clip(CircleShape).background(tone))
            Text(a.headline, style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f).semantics { liveRegion = LiveRegionMode.Polite })
        }
        if (a.sentence.isNotEmpty()) Text(a.sentence, style = MaterialTheme.typography.bodyMedium, color = t.ink2)
        a.fraction?.let { ProgressLine(it, color = tone) }
        if (a.button.isNotEmpty()) MainButton(a.button, onPress, enabled = a.enabled)
    }
}

/** The Back up by itself switch and its one line. */
@Composable
private fun OnSwitch(on: Boolean, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().padding(top = 10.dp).clip(RoundedCornerShape(12.dp)).toggleable(on, role = Role.Switch, onValueChange = onChange).heightIn(min = 56.dp).padding(vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Column(Modifier.weight(1f)) {
            Text(BackupView.TITLE, fontWeight = FontWeight.SemiBold)
            Muted(BackupView.INTRO, small = true)
        }
        Switch(on, null)
    }
}

/** One of Where, What and When: its name, then what it holds. */
@Composable
private fun Part(title: String, content: @Composable ColumnScope.() -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(title, style = MaterialTheme.typography.titleSmall, modifier = Modifier.semantics { heading() })
        content()
    }
}

@Composable
private fun Where(ui: BackupUi, st: BackupStatus) {
    val t = LocalTones.current
    val drive = st.drive
    Part(BackupView.WHERE) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Column(Modifier.weight(1f)) {
                if (drive != null) Text(drive.label, fontWeight = FontWeight.SemiBold) else Muted(BackupView.NO_DRIVE)
                // Room on the drive: a caution when it lasts less than two months.
                val runway = BackupView.plain(st.runway.text, 400)
                if (runway.isNotEmpty()) Text(runway, style = MaterialTheme.typography.bodySmall, color = if (st.runway.tight) t.amber else t.muted,
                    fontWeight = if (st.runway.tight) FontWeight.SemiBold else FontWeight.Normal)
            }
            SoftButton(if (drive != null) BackupView.CHANGE else BackupView.CHOOSE_DRIVE, { ui.chooseDrive() }, small = true)
        }
    }
}

@Composable
private fun What(state: AppState, ui: BackupUi, st: BackupStatus) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    Part(BackupView.WHAT) {
        Column(Modifier.selectableGroup()) {
            Radio(ui.kinds == "memories", { ui.kinds("memories") }, BackupView.MEMORIES)
            Radio(ui.kinds == "all", { ui.kinds("all") }, BackupView.ALL)
        }
        for (row in ui.folders) if (row.added) Added(ui, row) else CheckRow(row.on, { ui.tick(row, it) }, row.shown)
        Row {
            SoftButton(if (ui.choosing) BackupView.CHOOSING_FOLDER else BackupView.ADD_FOLDER, { ask.pickBackupFolder() }, small = true,
                enabled = !ui.choosing && state.allFiles, iconName = "plus")
        }
        if (st.mixed) Note(BackupView.KINDS_HINT, "warn")
        // SPEC.md "WhatsApp (Android)": offered when it is on the phone and not in the list; nothing is added unasked.
        for (c in ui.chats) Row(Modifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Ic("image", 20.dp, t.accent)
            Text(c.label, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
            SoftButton(BackupView.ADD, { ui.addChat(c) }, small = true, desc = BackupView.ADD + " " + c.label)
        }
    }
}

/** A folder the person added: "{folder} → {target}", Change, Remove, and whether it is on the phone just now. */
@Composable
private fun Added(ui: BackupUi, row: FolderRow) {
    val t = LocalTones.current
    Column {
        CheckRow(row.on, { ui.tick(row, it) }, row.text)
        Row(Modifier.fillMaxWidth().padding(start = 44.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            if (!row.here) Text(BackupView.NOT_HERE, style = MaterialTheme.typography.bodySmall, color = t.amber, modifier = Modifier.weight(1f))
            else Spacer(Modifier.weight(1f))
            LinkButton(BackupView.CHANGE, { ui.change(row) }, Modifier.semantics { contentDescription = BackupView.CHANGE + " " + row.text })
            LinkButton(BackupView.REMOVE, { ui.removing = row }, Modifier.semantics { contentDescription = BackupView.REMOVE + " " + row.shown }, color = t.muted)
        }
    }
}

@Composable
private fun When(ui: BackupUi) {
    Part(BackupView.WHEN) {
        Text(BackupView.WHILE, style = MaterialTheme.typography.bodyMedium)
        CheckRow(ui.onBattery, { ui.onBattery(it) }, BackupView.ON_BATTERY)
        CheckRow(ui.onMetered, { ui.onMetered(it) }, BackupView.ON_METERED)
    }
}

/** Back up now · Check my backup · Bring everything back, and the one line about the check. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Buttons(ui: BackupUi, st: BackupStatus) {
    val t = LocalTones.current
    val copying = st.busy && !st.checking && !st.rooming
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            MainButton(if (copying) BackupView.NOW_RUNNING else BackupView.NOW, { ui.backUpNow() }, enabled = st.drive != null && !st.busy)
            // Not held back while a check runs: the tap is answered with the busy words, and that check carries on.
            SoftButton(BackupView.CHECK, { ui.check() }, enabled = st.drive != null)
            LinkButton(BackupView.RESTORE, { ui.restore() })
        }
        val (line, bad) = BackupView.checkLine(st)
        if (line.isNotEmpty()) Text(line, style = MaterialTheme.typography.bodyMedium, color = if (bad) t.red else t.muted,
            fontWeight = if (bad) FontWeight.SemiBold else FontWeight.Normal, modifier = Modifier.padding(horizontal = 4.dp))
    }
}

/** Everyone on {drive}: this phone first, as the last run that reached the drive saw them. Every word of it came from the drive. */
@Composable
private fun Everyone(st: BackupStatus) {
    val t = LocalTones.current
    Panel {
        Text(BackupView.plain(st.familyTitle), style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
        Spacer(Modifier.heightIn(min = 6.dp))
        for (p in BackupView.everyone(st)) Row(Modifier.padding(vertical = 3.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(Modifier.padding(top = 6.dp).size(8.dp).clip(CircleShape).background(when (p.tone) { "late" -> t.amber; "unknown" -> t.line; else -> t.green }))
            Text(p.text, style = MaterialTheme.typography.bodyMedium, fontWeight = if (p.own) FontWeight.SemiBold else FontWeight.Normal, modifier = Modifier.weight(1f))
        }
        val note = BackupView.plain(st.familyNote, 600)
        if (note.isNotEmpty()) Muted(note, Modifier.padding(top = 8.dp), small = true)
    }
}

/** Make room by itself: the four choices, the note, and Make room now ({size}) when there is something to remove. */
@Composable
private fun MakeRoom(ui: BackupUi, st: BackupStatus) {
    Panel(pad = 14.dp) {
        Expand(BackupView.ROOM, startOpen = ui.room != "never") {
            Column(Modifier.selectableGroup()) {
                for ((rule, words) in BackupView.ROOM_CHOICES) Radio(ui.room == rule, { ui.room(rule) }, words)
            }
            Muted(BackupView.ROOM_NOTE, small = true)
            ui.roomOffer?.let { offer ->
                Row { SoftButton(offer.button, { ui.roomAsk = offer }, small = true, enabled = !st.busy && !ui.rooming) }
            }
        }
    }
}

@Composable
private fun Radio(selected: Boolean, onSelect: () -> Unit, text: String) {
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).selectable(selected, role = Role.RadioButton, onClick = onSelect).heightIn(min = 48.dp).padding(end = 8.dp),
        verticalAlignment = Alignment.CenterVertically) {
        RadioButton(selected, null, modifier = Modifier.padding(horizontal = 10.dp))
        Text(text, style = MaterialTheme.typography.bodyMedium)
    }
}

/** Back up this folder / Where this folder goes (SPEC.md "Folders of your own"). */
@Composable
private fun MapSheet(ui: BackupUi, m: FolderMap, label: String?) {
    val t = LocalTones.current
    Sheet({ ui.closeMap() }) {
        SheetTitle(if (m.change) BackupView.MAP_CHANGE else BackupView.MAP_ADD, m.shown)
        OutlinedTextField(ui.mapTarget, { ui.target(it) }, label = { Text(BackupView.folderOn(label)) }, singleLine = true, modifier = Modifier.fillMaxWidth(),
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done), keyboardActions = KeyboardActions(onDone = { ui.saveMap() }))
        Muted(BackupView.where(label, ui.device, ui.mapTarget), small = true)
        if (m.change) Muted(BackupView.staysNote(label))
        if (ui.mapWarn.isNotEmpty()) Note(ui.mapWarn, "warn")
        SheetActions {
            LinkButton(BackupView.CANCEL, { ui.closeMap() }, color = t.muted)
            MainButton(ui.mapButton, { ui.saveMap() }, enabled = !ui.mapBusy)
        }
    }
}

// ------------------------------------------------------------------------------------------------ the card

/**
 * On the first screen, below the three cards (SPEC.md "The screen in every app"): the same answer and the same button;
 * anywhere else on the card opens the screen.
 */
@Composable
fun BackupCard(state: AppState) {
    val ui = state.backupUi
    val t = LocalTones.current
    val owner = LocalLifecycleOwner.current
    LaunchedEffect(owner) { owner.repeatOnLifecycle(Lifecycle.State.STARTED) { ui.watch(all = false) } }
    val st = ui.st
    val a = st?.let { BackupView.card(it).answer }
    val (tone, _) = t.of(a?.tone ?: "quiet")
    Panel(onClick = { state.go(Screen.Backup) }) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(Modifier.size(10.dp).clip(CircleShape).background(tone))
            Text(BackupView.TITLE, style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
        }
        if (a == null) return@Panel
        Text(a.headline, style = MaterialTheme.typography.titleSmall, modifier = Modifier.padding(top = 8.dp))
        if (a.sentence.isNotEmpty()) Muted(a.sentence, Modifier.padding(top = 2.dp))
        a.fraction?.let { ProgressLine(it, Modifier.padding(top = 8.dp), color = tone) }
        if (a.button.isNotEmpty()) Row(Modifier.padding(top = 10.dp)) { MainButton(a.button, { ui.press() }, enabled = a.enabled) }
    }
}
