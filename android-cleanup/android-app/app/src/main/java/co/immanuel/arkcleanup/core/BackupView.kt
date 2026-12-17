/* ARK Cleanup for Android: what the Back up by itself screen and its card on the first screen decide (move-spec/SPEC.md
 * "The screen in every app"), apart from how they look. ui/BackupScreen.kt draws what this file answers.
 *
 *  - BackupView: the answer and what its button does, the rows of Everyone on the drive, the words of the screen that
 *    SPEC.md lists and no rule in MoveCore writes, and how a text that came from a drive is shown.
 *  - BackupDesk: every tap on the screen, as one call each. It changes backup.json through the engine (Backup.kt) and
 *    asks the phone (BackupHands: data/MoveRunner.kt) for the schedule and the runs.
 *  - BackupPlan: what Android waits for before it starts a turn (data/BackupWork.kt sets WorkManager to it).
 *  - BackupReminder: the one notification of SPEC.md "A reminder".
 *
 * Nothing here removes a file, writes to the drive or follows a path a drive gave: it reads Backup.status(), which is
 * made of what is on the phone, and a name, a number or a sentence that began on a drive is only ever handed on as text.
 *
 * Pure Kotlin, no Android classes: the JVM tests run all of it against the engine and a folder (BackupScreenTest).
 */
package co.immanuel.arkcleanup.core

import java.io.File

/** What the screen needs done that only the phone can do: the schedule and the runs. data/MoveRunner.kt on a phone. */
interface BackupHands {
    val backup: Backup
    /** Change backup.json and set the schedule to match. Turning it on, or another drive while it is on, starts a run at once (SPEC.md "Turning it on"). */
    fun backupChanged(change: (BackupSettings) -> Unit)
    /** Back up now: a run the person asked for. It works in the background. */
    fun backUpNow()
    /** A run by itself as soon as its own conditions hold (the charger, the Wi-Fi). Nothing when the backup is off. */
    fun backUpSoon()
    /** Check my backup, in the background. False: ARK Cleanup is busy, and nothing was started. */
    fun backupCheck(): Boolean
    /** Make room now, after its one question (Backup.makeRoomNow, tied to the Wi-Fi for a drive at home). Long: never on the main thread. */
    fun makeRoomNow(): RoomResult
    /** The top of the phone's own storage; null when there is none to read. */
    fun phoneTopPath(): String?
    /** A folder on the phone as the screen names it: its path below the storage ("DCIM/Camera"). */
    fun shownFolder(path: String): String
    /** This phone's name (SPEC.md "Device name"). */
    fun deviceName(): String
}

object BackupView {
    private const val DEVICE = Backup.DEVICE_WORD

    // -- the words of the screen that SPEC.md "Wording" lists and no rule writes. {device} is "phone".
    const val TITLE = "Back up by itself"
    const val INTRO = "ARK Cleanup copies new photos and videos to your drive and checks every copy. Nothing is removed from this $DEVICE."
    const val CHOOSING = "ARK Cleanup copies new photos and videos there and checks every copy. Nothing is removed from this $DEVICE."
    const val WHERE = "Where"
    const val WHAT = "What"
    const val WHEN = "When"
    const val NO_DRIVE = "No drive chosen yet"
    const val CHOOSE_DRIVE = "Choose a drive"
    const val CHANGE = "Change"
    const val REMOVE = "Remove"
    const val GUIDE = "How do I set this up?"
    const val MEMORIES = "Photos and videos"
    const val ALL = "Everything in these folders"
    const val ADD_FOLDER = "Add a folder…"
    const val CHOOSING_FOLDER = "Choose a folder in the window that opened…"
    const val NOT_HERE = "Not on this $DEVICE just now"
    const val KINDS_HINT = "Only photos and videos are copied from these folders. To include documents too, choose Everything in these folders."
    const val KEEP_ONE = "Keep at least one folder ticked."
    const val ADD = "Add"
    const val ADD_AND_RUN = "Add and back up now"
    const val MAP_ADD = "Back up this folder"
    const val MAP_CHANGE = "Where this folder goes"
    const val SAVE = "Save"
    const val CANCEL = "Cancel"
    const val WHILE = "While charging, on Wi-Fi"
    const val ON_BATTERY = "Also on battery (above 40%)"
    const val ON_METERED = "Also on mobile data"
    const val NOW = "Back up now"
    const val NOW_RUNNING = "Backing up…"
    const val CHECK = "Check my backup"
    const val RESTORE = "Bring everything back"
    const val RESTORE_CHOOSING = "Choose the drive your files are on."
    const val RESTORE_TEXT = "Files go back where they were. Anything already here is left alone."
    /** A drive with nothing of ARK Cleanup's on it, and a restore that brought nothing back (the Mac's words). */
    const val RESTORE_EMPTY = "Nothing to bring back."
    const val RESTORE_EMPTY_WHY = "ARK Cleanup has not put any files on this drive yet."
    const val RESTORE_NONE = "Nothing was brought back"
    /** Check my backup tapped while a check is under way: that check carries on and keeps showing how far it is. */
    const val CHECK_BUSY = Backup.BUSY + "."
    /** Without storage access ARK Cleanup cannot read the folders it backs up (the words of the first screen). */
    const val NO_ACCESS = "ARK Cleanup is not allowed in yet"
    const val ALLOW_ACCESS = "Allow storage access"
    const val ROOM = "Make room by itself"
    const val ROOM_NOTE = "A file is removed only after ARK Cleanup has read its copy on the drive again and found it the same."
    const val ROOM_NOTHING = "Nothing could be removed just now."
    const val NOTIFY_ASK = "Allow notifications, so ARK Cleanup can tell you when the backup needs you."
    const val ALLOW = "Allow"
    const val NOT_NOW = "Not now"

    /** Make room by itself: the four choices, by the value backup.json keeps. */
    val ROOM_CHOICES = listOf(
        "never" to "Keep everything on this $DEVICE",
        "age" to "Remove what has been safe on the drive for 30 days",
        "tight" to "Only when this $DEVICE is almost full",
        "moved" to "Remove each file as soon as it is safe on the drive",
    )

    /** SPEC.md "WhatsApp (Android)": what the screen offers, the folder below the phone's storage, and the folder on the drive it goes to. */
    val CHAT_FOLDERS = listOf(
        Triple("WhatsApp photos and videos", "Android/media/com.whatsapp/WhatsApp/Media", "WhatsApp"),
        Triple("WhatsApp Business photos and videos", "Android/media/com.whatsapp.w4b/WhatsApp Business/Media", "WhatsApp Business"),
    )

    private fun drive(label: String?): String = label?.takeIf { it.isNotEmpty() } ?: "the drive"

    fun folderOn(label: String?): String = "Folder on " + drive(label)
    fun staysNote(label: String?): String = "Files already on ${drive(label)} stay where they are. New ones go to the new folder."
    fun stopFolder(folder: String, label: String?): String = "Stop backing up $folder? What is already on ${drive(label)} stays there."
    fun restoreTitle(label: String?): String = "Bring back from " + drive(label)
    /** "{device folder} · {n} files · {size}", and for this phone's own folder the Mac's " · from this phone". */
    fun restoreRow(folder: String, files: Int, size: Long, own: Boolean = false): String =
        plain(folder) + " · " + plural(files, "file") + " · " + human(size) + (if (own) " · from this $DEVICE" else "")
    fun restoreProgress(done: Int, n: Int): String = "Bringing back $done of $n"
    fun restoreDone(brought: Int): String = if (brought == 1) "Brought back 1 file" else "Brought back $brought files"
    /** The Mac's own singular: "1 was already here." */
    fun restoreAlready(k: Int): String = if (k <= 0) "" else if (k == 1) "1 was already here." else "$k were already here."
    fun restoreFailed(k: Int): String = if (k <= 0) "" else "$k could not be brought back: the copy on the drive did not match."
    fun restoreNoRoom(free: Long, needed: Long): String = "This $DEVICE has ${human(free)} free; bringing these back needs ${human(needed)}."
    fun roomNow(bytes: Long): String = "Make room now (" + human(bytes) + ")"
    fun roomAsk(files: Int, bytes: Long, label: String?): String =
        "Remove ${plural(files, "file")} (${human(bytes)}) from this $DEVICE? Each one is safe on ${drive(label)}, and ARK Cleanup checks its copy again first. You can bring any of them back."
    fun roomMade(bytes: Long, label: String?): String = "Made ${human(bytes)} of room. Those files are safe on ${drive(label)}."
    fun roomFailed(reason: String): String = "Could not make room: $reason."

    /** "{drive} › ARK Cleanup › {device folder} › {target}": where an added folder's files go, as the person types the target. */
    fun where(label: String?, device: String, target: String?): String {
        val t = MoveCore.cleanTarget(target)
        return (listOf(drive(label), MoveCore.ROOT, MoveCore.deviceFolder(device)) + (if (t.isEmpty()) listOf("…") else t.split('/'))).joinToString(" › ")
    }

    // -- text that came from a drive

    /**
     * A text for the screen. A device's name, a folder's name and a file's name come from a drive that anyone at home
     * can write to, so what is shown of them is plain text of a sane length on one line: line breaks and other control
     * characters become a space, the marks that turn the reading direction of what follows are left out (a name must
     * not be able to rearrange the sentence it stands in), and anything longer than `max` is cut with "…". Markup stays
     * as the letters it is: the screen never reads text as anything but text.
     */
    fun plain(text: String?, max: Int = 240): String {
        if (text.isNullOrEmpty()) return ""
        val sb = StringBuilder(minOf(text.length, max + 1))
        for (c in text) {
            if (sb.length >= max) {
                if (Character.isHighSurrogate(sb[sb.length - 1])) sb.setLength(sb.length - 1)
                return sb.append('…').toString()
            }
            when {
                c in '\u202A'..'\u202E' || c in '\u2066'..'\u2069' || c == '\u200E' || c == '\u200F' || c == '\u061C' -> {}
                c == '\u2028' || c == '\u2029' || Character.isISOControl(c) -> sb.append(' ')
                else -> sb.append(c)
            }
        }
        return sb.toString()
    }

    // -- the answer (SPEC.md "Is everything safe?")

    /** What pressing the answer's button does (SPEC.md "The answer's buttons"). */
    enum class Press { NONE, CHOOSE_DRIVE, TURN_ON, BACK_UP_NOW, SIGN_IN, OK }

    /**
     * The answer as the screen and the card show it: MoveCore.healthWords' headline, sentence and button, with what the
     * button does. `tone` names the colour: "good" (safe), "going" (working, first, waiting), "warn" (late, act,
     * cannot), "bad" (damaged) or "quiet" (off). `fraction` is how far the running job is, when it has counted.
     */
    class Answer(val code: String, val headline: String, val sentence: String, val button: String, val enabled: Boolean, val tone: String, val press: Press, val fraction: Float?)

    fun press(st: BackupStatus): Press = if (st.button.isEmpty()) Press.NONE else when (st.health) {
        "off" -> if (st.drive != null) Press.TURN_ON else Press.CHOOSE_DRIVE     // a drive already chosen and checked: it is simply switched on again
        "late" -> Press.BACK_UP_NOW
        "act" -> if (st.wait == "sign_in") Press.SIGN_IN else Press.NONE
        "damaged" -> Press.OK
        else -> Press.NONE
    }

    fun answer(st: BackupStatus): Answer {
        // The Mac's tones (ui.css .bkAnswer): a file that cannot be backed up is a caution, like late and act.
        val tone = when (st.health) { "safe" -> "good"; "working", "first", "waiting" -> "going"; "late", "act", "cannot" -> "warn"; "damaged" -> "bad"; else -> "quiet" }
        val (done, total) = when { st.checking -> st.checkDone to st.checkTotal; st.rooming -> st.roomDone to st.roomTotal; else -> st.done to st.total }
        val fraction = if (st.busy && total > 0) (done.toFloat() / total).coerceIn(0f, 1f) else null
        val what = press(st)
        // A button nothing stands behind is not shown, and none is for pressing while a run, Make room or a check is at work.
        return Answer(st.health, plain(st.headline), plain(st.sentence, 700), if (what == Press.NONE) "" else st.button, !st.busy, tone, what, fraction)
    }

    /** The card on the first screen: the title, the same answer and the same button. */
    class Card(val title: String, val answer: Answer)

    fun card(st: BackupStatus): Card = Card(TITLE, answer(st))

    // -- Everyone on {drive}

    /** One row: `tone` is "good", "late" (no backup for a week or more) or "unknown" (no backup date yet). */
    class Person(val text: String, val own: Boolean, val tone: String)

    fun everyone(st: BackupStatus): List<Person> = st.family.map { f ->
        Person(plain(f.line.ifEmpty { f.row.folder }), f.row.own, if (f.row.lastOk <= 0) "unknown" else if (f.row.late) "late" else "good")
    }

    /** The one line about the check (Backup.status has made it); `bad` when it reports trouble. */
    fun checkLine(st: BackupStatus): Pair<String, Boolean> = plain(st.checkLine, 400) to st.checkBad

    // -- notifications (SPEC.md "A reminder": asked for once, on Android 13 and later, when the backup is turned on)

    fun askNotifications(sdk: Int, allowed: Boolean, askedBefore: Boolean): Boolean = sdk >= 33 && !allowed && !askedBefore
}

/** A folder of the What part. `target` is null for a usual folder; an added folder has the folder on the drive its files go to. */
class FolderRow(val path: String, val shown: String, val on: Boolean, val target: String?, val here: Boolean) {
    val added: Boolean get() = target != null
    /** "{folder} → {target}" for an added folder. */
    val text: String get() = if (target == null) shown else "$shown → $target"
}

/** A WhatsApp folder the screen can offer (SPEC.md "WhatsApp (Android)"). */
class ChatOffer(val label: String, val path: String, val target: String)

/** The sheet that names the folder on the drive: "Back up this folder" (`change` false) or "Where this folder goes". */
class FolderMap(val path: String, val shown: String, val target: String, val change: Boolean)

/** What Make room now would do: for the button, and for the one question before it. */
class RoomOffer(val files: Int, val bytes: Long, val button: String, val question: String)

/** Every tap on the Back up by itself screen and its card. */
class BackupDesk(private val hands: BackupHands) {
    private val backup: Backup get() = hands.backup

    /** What the screen does after a tap, when the tap alone was not all of it. */
    sealed interface Next {
        data object Done : Next
        /** The backup has just been turned on: the screen may ask for notifications now. */
        data object TurnedOn : Next
        /** Open the drive picker; once a drive has passed its check, call driveChosen with these. */
        data class ChooseDrive(val thenOn: Boolean) : Next
        /** Open the sign-in for the backup's drive; afterwards a run follows (driveChosen with thenRun). */
        data class SignIn(val drive: DriveRec) : Next
    }

    fun status(): BackupStatus = backup.status()
    fun settings(): BackupSettings = backup.store.load()
    private fun label(): String? = backup.drives.get(settings().driveId)?.label

    // -- the answer's button, the switch, the drive

    /** The answer's button (SPEC.md "The answer's buttons"). Nothing while a run, Make room or a check is at work. */
    fun press(): Next {
        val st = status()
        if (st.busy) return Next.Done
        return when (BackupView.press(st)) {
            BackupView.Press.CHOOSE_DRIVE -> Next.ChooseDrive(thenOn = true)
            BackupView.Press.TURN_ON -> turnOn()
            BackupView.Press.BACK_UP_NOW -> { hands.backUpNow(); Next.Done }
            BackupView.Press.SIGN_IN -> st.drive?.let { Next.SignIn(it) } ?: Next.ChooseDrive(thenOn = false)
            BackupView.Press.OK -> { backup.acknowledge(); Next.Done }
            BackupView.Press.NONE -> Next.Done
        }
    }

    /** The Back up by itself switch. Turning it on with no drive chosen opens the drive picker first. */
    fun switch(on: Boolean): Next {
        if (!on) { hands.backupChanged { it.on = false }; return Next.Done }
        return turnOn()
    }

    private fun turnOn(): Next {
        val s = settings()
        if (backup.drives.get(s.driveId) == null) return Next.ChooseDrive(thenOn = true)
        if (s.on) return Next.Done
        hands.backupChanged { it.on = true }
        return Next.TurnedOn
    }

    /**
     * A drive has passed its check (the picker, or the sign-in). It becomes the backup's drive; with `thenOn` the
     * backup is turned on with what is ticked, and the first run starts: that one choice is the whole set-up. With
     * `thenRun` (after Sign in) a run follows. A drive ARK Cleanup does not know changes nothing.
     */
    fun driveChosen(rec: DriveRec, thenOn: Boolean = false, thenRun: Boolean = false): Next {
        if (rec.id.isEmpty() || backup.drives.get(rec.id) == null) return Next.Done
        val was = settings()
        hands.backupChanged { it.driveId = rec.id; if (thenOn) it.on = true }
        if (thenRun) hands.backUpNow()
        return if (thenOn && !was.on) Next.TurnedOn else Next.Done
    }

    // -- What. The kinds, the ticks and Make room's choice change only what a turn copies or removes, not when Android
    //    starts one: they go to backup.json alone, and what is queued stays queued.

    fun kinds(kinds: String) { if (kinds == "memories" || kinds == "all") backup.store.change { it.kinds = kinds } }

    /**
     * The folders with a tick box: the usual ones the phone has, any other folder already chosen, then the folders the
     * person added, each with the folder on the drive it goes to.
     */
    fun folders(): List<FolderRow> {
        val s = settings()
        val ticked = s.folders.map(OwnFolders::norm).toSet()
        val added = s.added
        val mine = added.map { it.path }.toSet()
        val usual = LinkedHashSet<String>()
        for (f in OwnFolders.usual(hands.phoneTopPath()) + s.folders) OwnFolders.norm(f).let { if (it !in mine) usual.add(it) }
        return usual.map { FolderRow(it, hands.shownFolder(it), it in ticked, null, true) } +
            added.map { FolderRow(it.path, hands.shownFolder(it.path), it.path in ticked, it.target, File(it.path).isDirectory) }
    }

    /** Tick or untick a folder. "" when done; the words to say when it would leave no folder ticked (nothing changes then). */
    fun tick(path: String, on: Boolean): String {
        val p = OwnFolders.norm(path)
        var refused = false
        backup.store.change { s ->
            val before = s.folders.map(OwnFolders::norm).distinct()
            val after = before.filter { it != p } + (if (on) listOf(p) else emptyList())
            if (after.isEmpty()) refused = true else if (after != before) s.folders = after
        }
        return if (refused) BackupView.KEEP_ONE else ""
    }

    /** The WhatsApp folders on this phone that are not in the list yet and may be added. Nothing is added unasked. */
    fun chatOffers(): List<ChatOffer> {
        val top = hands.phoneTopPath() ?: return emptyList()
        val s = settings()
        return BackupView.CHAT_FOLDERS.mapNotNull { (label, rel, target) ->
            val path = OwnFolders.norm(File(top, rel).path)
            if (backup.checkFolder(path, s).isEmpty()) ChatOffer(label, path, target) else null
        }
    }

    /** Add on a WhatsApp offer: the folder, with its target, like any folder of the person's own. "" when done, else why not. */
    fun addChat(offer: ChatOffer): String {
        val no = backup.addFolder(offer.path, offer.target)
        if (no != null) return no.text(label())
        hands.backUpSoon()
        return ""
    }

    /**
     * The folder the person chose in Android's folder window, as a real path (null: it is not on the phone's storage).
     * Either the sheet that names its folder on the drive, or the words that say why it cannot be added.
     */
    fun picked(path: String?): Pair<FolderMap?, String> {
        if (path == null) return null to Refusal("system").text(label())
        val p = OwnFolders.norm(path)
        val code = backup.checkFolder(p)
        if (code.isNotEmpty()) return null to Refusal(code).text(label())
        return FolderMap(p, hands.shownFolder(p), backup.defaultTarget(p), change = false) to ""
    }

    /** Change on an added folder: the same sheet, with the folder on the drive it goes to now. */
    fun mapOf(row: FolderRow): FolderMap = FolderMap(row.path, row.shown, row.target.orEmpty(), change = true)

    /** The sheet's main button: Save, or Add and back up now (no drive chosen yet: Add). */
    fun mapButton(map: FolderMap): String = if (map.change) BackupView.SAVE else if (label() != null) BackupView.ADD_AND_RUN else BackupView.ADD

    fun where(target: String?): String = BackupView.where(label(), hands.deviceName(), target)

    /** The sheet's main button was pressed. "" when done (and, for a new folder with a drive chosen, Back up now has started), else why not. */
    fun save(map: FolderMap, target: String): String {
        val no = if (map.change) backup.retarget(map.path, target) else backup.addFolder(map.path, target)
        if (no != null) return no.text(label())
        if (!map.change && label() != null) hands.backUpNow()
        return ""
    }

    /** Remove on an added folder. What is on the drive stays there. */
    fun remove(path: String) = backup.removeFolder(path)

    // -- When, Make room

    /** The two switches of When: Android waits for other things now, so the schedule is set afresh. */
    fun onBattery(on: Boolean) = hands.backupChanged { it.onBattery = on }
    fun onMetered(on: Boolean) = hands.backupChanged { it.onMetered = on }
    fun room(rule: String) { if (BackupView.ROOM_CHOICES.any { it.first == rule }) backup.store.change { it.room = rule } }

    /** What Make room now would remove, as far as the last look at the drive's index knows. Null: nothing. It stats files: not on the main thread. */
    fun roomOffer(): RoomOffer? {
        val (files, bytes) = try { backup.roomPreview() } catch (e: Exception) { 0 to 0L }
        if (files <= 0) return null
        return RoomOffer(files, bytes, BackupView.roomNow(bytes), BackupView.roomAsk(files, bytes, label()))
    }

    /** What Make room now did, in the screen's words. */
    fun roomSaid(result: RoomResult?, error: String?): String = when {
        !error.isNullOrEmpty() -> BackupView.roomFailed(BackupView.plain(error))
        result != null && result.count > 0 -> BackupView.roomMade(result.freed, label())
        else -> BackupView.ROOM_NOTHING
    }

    /**
     * Make room now, once the person has answered its one question (roomOffer().question) with Remove. What it did, in
     * the screen's words, and how many files left the phone. Busy, no drive, a drive that is away: "Could not make
     * room: {reason}." and nothing is removed. Long: never on the main thread; status() says how far it is meanwhile.
     */
    fun roomNow(): Pair<String, Int> {
        val r = try { hands.makeRoomNow() }
            catch (e: MoveError) { return roomSaid(null, e.reason) to 0 }
            catch (e: Exception) { return roomSaid(null, e.message?.takeIf { it.isNotEmpty() } ?: e.javaClass.simpleName) to 0 }
        return roomSaid(r, null) to r.count
    }

    // -- the buttons

    fun backUpNow() { if (!status().busy) hands.backUpNow() }

    /**
     * Check my backup. "" when it started, or when it could not and the check line under the buttons already says why
     * (Backup.status: "Could not check your backup: {reason}."). While a check is under way that line is empty, so the
     * tap is answered with the busy words, and that check carries on showing how far it is (SPEC.md "Check my backup").
     */
    fun check(): String {
        if (hands.backupCheck()) return ""
        return if (status().checking) BackupView.CHECK_BUSY else ""
    }
}

/**
 * What Android waits for before it starts a turn of the backup (SPEC.md "When › Android"): the charger unless "Also on
 * battery"; and the network the drive needs, one that is not metered unless "Also on mobile data". `network` is
 * "none" (a drive plugged into the phone), "home" (the home Wi-Fi, whether or not it reaches the internet) or
 * "internet" (a cloud, or a server beyond home).
 */
data class BackupPlan(val charging: Boolean, val network: String, val unmetered: Boolean) {
    companion object {
        /** Null: the backup is off or has no drive, and nothing is scheduled (what was scheduled is cancelled). */
        fun of(s: BackupSettings, drive: DriveRec?): BackupPlan? {
            if (!s.on || s.driveId.isEmpty()) return null
            val network = when { drive == null || !drive.network -> "none"; drive.home -> "home"; else -> "internet" }
            return BackupPlan(!s.onBattery, network, !s.onMetered)
        }
    }
}

/**
 * The reminder (SPEC.md "A reminder"). Looked at after every backup turn and at the app's daily visit; both only read
 * what is on the phone. When the answer is late, act or damaged and none was shown in the last week, `post` gets the
 * answer's headline and sentence. When the answer is no longer one of those, the reminder is taken down. `allowed`:
 * a notification can be shown now. Without it nothing is posted and nothing is noted, so a reminder that was counted
 * is always one the person could see.
 */
object BackupReminder {
    /** True when a reminder was posted. */
    fun look(backup: Backup, allowed: Boolean, post: (title: String, text: String) -> Unit, takeDown: () -> Unit): Boolean {
        if (!backup.status().needsPerson) { takeDown(); return false }
        if (!allowed) return false
        val st = backup.reminderDue() ?: return false
        post(BackupView.plain(st.headline), BackupView.plain(st.sentence, 700))
        return true
    }
}
