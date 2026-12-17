/* ARK Cleanup for Android: where a move runs (NETWORK-STORAGE.md "Long moves").
 *
 *  - Android 14+, a drive on the home network: a user-initiated data transfer job, started by tapping Move while
 *    ARK Cleanup is on screen. Android shows its progress notification and lets it carry on with the screen off or the
 *    app closed. It asks for Wi-Fi, unmetered, and no internet (a Wi-Fi whose internet is down still works).
 *  - Android 8–13, and a USB drive plugged into the phone on any version: the move runs in the app, with the screen
 *    kept on. When ARK Cleanup is closed it carries on in WorkManager steps of about 9 minutes, each picking up where
 *    the journal left off. There is no foreground service (decision 3), so this is slower in the background.
 *  - When the Wi-Fi drops: the move waits, checks the drive's marker when it is back, and carries on.
 *  - A cloud folder or a server beyond home (second round): the same, except that the job and the steps ask for the
 *    internet instead of the home Wi-Fi, and not for mobile data unless "Also on mobile data" is on.
 *  - Back up by itself is not a move the person started: it never uses the user-initiated job. Its schedule is
 *    WorkManager's alone (data/BackupWork.kt).
 */
package co.immanuel.arkcleanup.data

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import androidx.annotation.RequiresApi
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.work.Constraints
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters
import co.immanuel.arkcleanup.ArkCleanupApp
import co.immanuel.arkcleanup.R
import co.immanuel.arkcleanup.core.Backup
import co.immanuel.arkcleanup.core.BackupHands
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.RoomResult
import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.Turn
import co.immanuel.arkcleanup.core.DriveCheck
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.FolderDest
import co.immanuel.arkcleanup.core.MoveState
import co.immanuel.arkcleanup.core.Mover
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.net.FtpDest
import co.immanuel.arkcleanup.net.SmbDest
import co.immanuel.arkcleanup.ui.MainActivity
import java.io.File
import java.util.concurrent.ConcurrentHashMap
import kotlin.concurrent.thread

class MoveRunner(private val app: ArkCleanupApp) : BackupHands {
    val discovery = Discovery(app)
    val secrets = DriveSecrets(app)
    /** Passwords typed this time and not remembered, by drive. Gone when the app's process ends. */
    private val typed = ConcurrentHashMap<String, String>()
    /** Every file of a picked thing is moved (the screens drop it from their lists). Called on the move's thread. */
    @Volatile var onItemMoved: ((String) -> Unit)? = null
    /** ARK Cleanup is on screen. */
    @Volatile var visible = false
    @Volatile private var thread: Thread? = null

    val mover: Mover by lazy {
        Mover(app.filesDir, PhoneSources(app), ::dest, battery = discovery::battery, hot = discovery::hot, wifi = discovery::wifiFigures,
            relocate = ::relocate, onRemoved = { app.storage.rescan(listOf(it)) }, onItemMoved = { id -> onItemMoved?.invoke(id) })
    }

    /** OneDrive and Dropbox. A cloud (like a server beyond home) is used on mobile data only when the person turned that on. */
    val clouds: Clouds by lazy { Clouds(secrets) { !discovery.metered() || backup.store.load().onMetered } }

    /** Back up by itself, Make room by itself (core/Backup.kt); its schedule is data/BackupWork.kt. */
    override val backup: Backup by lazy {
        Backup(app.filesDir, PhoneSources(app), ::backupDest, mover.drives, mover.moved, discovery::deviceName,
            relative = { src -> discovery.relative(src, src, app.storage) }, conditions = discovery::conditions, battery = discovery::battery, hot = discovery::hot,
            moveBusy = ::moveBusy, space = { app.storage.phoneSpace().let { it.free to it.total } }, onRemoved = { app.storage.rescan(listOf(it)) },
            tops = { app.storage.volumes().sortedByDescending { it.primary }.map { it.dir.path } }, defaultFolders = ::backupFolders,
            hour24 = { android.text.format.DateFormat.is24HourFormat(app) })
    }

    /** DCIM, Pictures and Movies on the phone's own storage (SPEC.md "What"). */
    fun backupFolders(): List<String> {
        val top = phoneTop() ?: return emptyList()
        return listOf("DCIM", "Pictures", "Movies").map { File(top, it).path }
    }

    /** The top of the phone's own storage: where Bring everything back puts files. */
    fun phoneTop(): File? = app.storage.volumes().firstOrNull { it.primary }?.dir

    /** A move the person started is at work (or will carry on by itself): a backup waits. A move the person paused does not hold it up. */
    private fun moveBusy(): Boolean {
        if (mover.isRunning || thread?.isAlive == true) return true
        val j = mover.job ?: return false
        return !j.held && j.status in setOf("starting", "running", "waiting", "paused")
    }

    /** A backup never asks for a password: without one kept on the phone, the drive "needs you to sign in again". */
    private fun backupDest(rec: DriveRec): Dest {
        if ((rec.kind == "smb" || rec.kind == "ftp") && !rec.guest && rec.user.isNotEmpty() && password(rec).isEmpty()) throw co.immanuel.arkcleanup.core.SignIn()
        return dest(rec)
    }

    /** One turn of the backup (from data/BackupWork.kt), with its one silent notification while files are being copied. */
    fun backupTurn(reason: String, untilMs: Long): Turn {
        val rec = mover.drives.get(backup.store.load().driveId)
        val home = rec?.home == true
        if (home) discovery.holdProcessOnWifi(true)
        var shown = false
        val ticker = thread(isDaemon = true, name = "ark-cleanup-backup-note") {
            try {
                while (true) {
                    Thread.sleep(1500)
                    val s = backup.status()
                    if (s.running && s.total > 0 && rec != null) { BackupWork.note(app, rec.label, s.done, s.total); shown = true }
                }
            } catch (e: InterruptedException) { /* the turn ended */ }
        }
        try {
            return backup.turn(reason, untilMs)
        } finally {
            ticker.interrupt()
            try { ticker.join(2000) } catch (e: InterruptedException) { }
            if (shown) BackupWork.clearNote(app)
            if (home && !mover.isRunning) discovery.holdProcessOnWifi(false)
        }
    }

    /**
     * The person changed the backup's settings: set the schedule to match, and start at once when it was just turned on.
     * Turned off: everything stops at once, a Back up now under way included (SPEC.md "Turning it off").
     */
    override fun backupChanged(change: (co.immanuel.arkcleanup.core.BackupSettings) -> Unit) {
        val wasOn = backup.store.load().on
        val first = backup.configure(change)
        if (wasOn && !backup.store.load().on) BackupWork.off(app) else BackupWork.sync(app, changed = true, first = first)
    }

    /** Back up now, from the screen: a turn the person asked for, at once (data/BackupWork.kt). */
    override fun backUpNow() = BackupWork.now(app)

    /** A turn by itself as soon as its conditions hold: a folder was just added to the backup. */
    override fun backUpSoon() = BackupWork.turn(app, "more")

    override fun phoneTopPath(): String? = phoneTop()?.path

    /** A folder as the backup screen names it: its place below the storage, as a move would have it ("DCIM/Camera"). */
    override fun shownFolder(path: String): String = discovery.relative(path, path, app.storage)

    override fun deviceName(): String = discovery.deviceName()

    /**
     * Check my backup, from the screen (core/Backup.startCheck): in the background of the app, tied to the Wi-Fi for a
     * drive at home as a backup turn is. backup.status() shows how far it is and what it found. False: ARK Cleanup is
     * busy with a move, the backup or another check, and nothing was started.
     */
    override fun backupCheck(): Boolean {
        val home = mover.drives.get(backup.store.load().driveId)?.home == true
        if (home) discovery.holdProcessOnWifi(true)
        val started = backup.startCheck { if (home && !mover.isRunning) discovery.holdProcessOnWifi(false) }
        if (!started && home && !mover.isRunning && !backup.isRunning) discovery.holdProcessOnWifi(false)
        return started
    }

    /**
     * A drive chosen for the backup or for Bring everything back (ui/MoveSheet.kt): the check alone (Mover.checkDrive:
     * the marker, this phone's folder, the Read me), tied to the Wi-Fi for a drive at home as a move's check is. It
     * answers the drive as it is now remembered, and its free room (-1: not known). Long: never on the main thread.
     * `vet`: [holdsBackup] for a drive chosen for anything but the backup.
     */
    fun checkDrive(rec: DriveRec, expect: String? = null, vet: ((String) -> Unit)? = null): Pair<DriveRec, Long> {
        if (rec.home && discovery.wifi() == null) throw MoveError("connect to your home Wi-Fi first")
        if (rec.home) discovery.holdProcessOnWifi(true)
        try { return mover.checkDrive(rec, discovery.deviceName(), expect, vet) }
        finally { if (rec.home && !mover.isRunning && !backup.isRunning) discovery.holdProcessOnWifi(false) }
    }

    /**
     * Work on a drive that the person started from the backup screen (Make room now, Bring everything back): connected,
     * and tied to the Wi-Fi for a drive at home, as a move is. Long: never on the main thread.
     */
    fun <T> onDrive(rec: DriveRec, block: (Dest) -> T): T {
        if (rec.home && discovery.wifi() == null) throw MoveError("connect to your home Wi-Fi first")
        if (rec.home) discovery.holdProcessOnWifi(true)
        try {
            val d = dest(rec)
            try { d.connect(); return block(d) } finally { try { d.close() } catch (e: Exception) { } }
        } finally { if (rec.home && !mover.isRunning && !backup.isRunning) discovery.holdProcessOnWifi(false) }
    }

    override fun makeRoomNow(): RoomResult = backupRoomNow()

    /** Make room now, from the screen (core/Backup.makeRoomNow): backup.status() says how far it is. Long: never on the main thread. */
    fun backupRoomNow(): RoomResult {
        val home = mover.drives.get(backup.store.load().driveId)?.home == true
        if (home) discovery.holdProcessOnWifi(true)
        try { return backup.makeRoomNow() } finally { if (home && !mover.isRunning && !backup.isRunning) discovery.holdProcessOnWifi(false) }
    }

    /**
     * The check's vet for a drive chosen for `purpose` ("move", "backup", "restore"): one that carries the backup drive's
     * id at another place is refused before anything is written there, unless it is chosen for the backup itself
     * (SPEC.md "The backup's id at another place"; DriveCheck.holdsBackup).
     */
    fun holdsBackup(rec: DriveRec, purpose: String): (String) -> Unit =
        DriveCheck.holdsBackup(rec, purpose, backup.store.load().driveId, mover.drives)

    // -- drives and passwords
    fun keyOf(rec: DriveRec): String = rec.id.ifEmpty { rec.kind + "://" + rec.user + "@" + rec.host + ":" + rec.port + "/" + rec.share + rec.base }

    fun password(rec: DriveRec): String = typed[keyOf(rec)] ?: (if (rec.id.isNotEmpty()) secrets.get(rec.id) else null) ?: ""

    fun setPassword(rec: DriveRec, password: String) { typed[keyOf(rec)] = password }

    /** After the check gave the drive its id: keep the password under that id, and encrypted on the phone if asked. */
    fun keepPassword(before: DriveRec, after: DriveRec, password: String, remember: Boolean) {
        typed.remove(keyOf(before))
        typed[keyOf(after)] = password
        if (remember && password.isNotEmpty()) secrets.put(after.id, password) else secrets.forget(after.id)
    }

    /**
     * Forget this drive: its password or cloud sign-in is deleted (a cloud is told to throw the sign-in away where it
     * can be; a network call, so not on the main thread), and a backup that went to it is turned off. What is on the
     * drive stays there.
     */
    fun forget(id: String) {
        val rec = mover.drives.get(id)
        if (backup.store.load().driveId == id) backupChanged { it.on = false; it.driveId = "" }
        mover.drives.forget(id)
        if (rec?.cloud == true) clouds.forget(rec)
        secrets.forget(id)
        typed.remove(id)
    }

    /**
     * The only place a destination is made. SMB always through the home-network guard. FTP through it too, and off
     * the home network only for a drive marked `beyond` (a server the person typed and accepted). The clouds through
     * net/Cloud.kt, to their own hosts.
     */
    fun dest(rec: DriveRec): Dest = when (rec.kind) {
        "smb" -> SmbDest(discovery.guard, rec.host, rec.port, rec.share, rec.user, password(rec), rec.guest)
        "ftp" -> FtpDest(discovery.guard, rec.host, rec.port, rec.user, password(rec), rec.base, rec.tls, rec.pin, rec.beyond, rec.plainOk)
        "onedrive", "dropbox" -> clouds.dest(rec)
        else -> FolderDest(File(rec.path), rec.fs)
    }

    /** A USB drive mounted again under another path: the same volume id, or the same marker. */
    private fun relocate(rec: DriveRec): File? {
        val vols = app.storage.volumes()
        vols.firstOrNull { rec.volume.isNotEmpty() && it.id == rec.volume && it.dir.isDirectory }?.let { return it.dir }
        for (v in vols) if (!v.primary) try {
            if (co.immanuel.arkcleanup.core.DriveCheck.readMarker(FolderDest(v.dir)) == rec.id) return v.dir
        } catch (e: Exception) { }
        return null
    }

    // -- running
    private fun usesJob(rec: DriveRec) = rec.network && Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE

    /** Start (or carry on) the move. Called from the screen, so ARK Cleanup is visible, as a user-initiated job needs. */
    fun start() {
        val j = mover.job ?: return
        if (mover.isRunning || thread?.isAlive == true) return
        if (usesJob(j.drive) && MoveJob.schedule(app, j.files.sumOf { it.size - it.offset }, j.drive.home, backup.store.load().onMetered)) return
        thread = thread(name = "ark-cleanup-move") { runBlocking() }
    }

    fun pause() { mover.pause(); mover.endStep() }

    fun carryOn() { mover.carryOn(); start() }

    /** The drive no longer took the password: the new one, kept the way the old one was, then carry on. */
    fun signInAgain(rec: DriveRec, password: String) {
        setPassword(rec, password)
        if (rec.id.isNotEmpty() && secrets.has(rec.id)) secrets.put(rec.id, password)
        carryOn()
    }

    fun stop() {
        mover.stop()
        if (!mover.isRunning) done()
    }

    /** Runs the move in this thread until it ends (or `untilMs`, a System.nanoTime()/1e6 time). */
    fun runBlocking(untilMs: Long = Long.MAX_VALUE, notify: ((Notification) -> Unit)? = null): String {
        // SPEC.md: a move started by hand takes over. The backup stops after its current chunk and keeps its journal.
        backup.takeOver()
        val net = mover.job?.drive?.home == true      // only a drive at home ties the app to the Wi-Fi; a cloud needs the internet
        if (net) discovery.holdProcessOnWifi(true)
        val ticker = thread(isDaemon = true, name = "ark-cleanup-move-note") {
            try {
                Thread.sleep(500)
                while (true) {
                    progressNote()?.let { n -> if (notify != null) notify(n) else if (!visible) post(n) }
                    Thread.sleep(2000)
                }
            } catch (e: InterruptedException) { /* the run ended */ }
        }
        try {
            return mover.run(untilMs)
        } finally {
            ticker.interrupt()
            if (net) discovery.holdProcessOnWifi(false)
            done()
        }
    }

    /** ARK Cleanup went off screen: a move running in the app carries on in WorkManager steps. */
    fun hidden() {
        visible = false
        val j = mover.job ?: return
        if (j.held || j.status !in setOf("starting", "running", "waiting", "paused")) return
        if (usesJob(j.drive) && !(thread?.isAlive == true)) return   // the job carries it
        MoveWorker.enqueue(app, j.drive, ExistingWorkPolicy.KEEP)
    }

    fun shown() {
        visible = true
        NotificationManagerCompat.from(app).cancel(DONE_ID)
    }

    // -- notifications
    fun state(): MoveState? = mover.state()

    fun progressNote(): Notification? {
        val s = mover.state() ?: return null
        if (s.finished) return null
        val title = when (s.status) {
            "waiting" -> "Waiting for the drive…"
            "paused" -> "Move paused"
            else -> "Moving to ${s.drive.label}"
        }
        val text = when {
            s.signIn -> "Sign in to ${s.drive.label} again to carry on."
            s.status == "waiting" -> "It carries on by itself when the drive is back."
            s.status == "paused" -> s.advice.firstOrNull() ?: "${s.moved} of ${s.count} moved."
            else -> listOfNotNull(s.eta, if (s.speed > 0) human(s.speed.toLong()) + "/s" else null).joinToString(" · ").ifEmpty { "${s.moved} of ${s.count} moved" }
        }
        return NotificationCompat.Builder(app, CHANNEL).setSmallIcon(R.drawable.ic_stat_ark).setContentTitle(title).setContentText(text)
            .setProgress(1000, (s.progress * 1000).toInt(), false).setOngoing(s.status != "paused").setOnlyAlertOnce(true).setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_PROGRESS).setContentIntent(openApp()).build()
    }

    private fun done() {
        val nm = NotificationManagerCompat.from(app)
        nm.cancel(NOTE_ID)
        val s = mover.state() ?: return
        if (!s.finished || visible) return
        val title = if (s.moved == 1) "Moved 1 file" else "Moved ${s.moved} files"
        val text = human(s.freed) + " free again on this phone." + (if (s.stayed > 0) " ${s.stayed} stayed here: " + s.reasons.joinToString("; ") else "")
        val n = NotificationCompat.Builder(app, CHANNEL).setSmallIcon(R.drawable.ic_stat_ark).setContentTitle(title).setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text)).setAutoCancel(true).setContentIntent(openApp()).build()
        if (Notify.allowed(app)) try { nm.notify(DONE_ID, n) } catch (e: SecurityException) { }
    }

    private fun post(n: Notification) { if (Notify.allowed(app)) try { NotificationManagerCompat.from(app).notify(NOTE_ID, n) } catch (e: SecurityException) { } }

    private fun openApp(): PendingIntent = PendingIntent.getActivity(app, NOTE_ID,
        Intent(app, MainActivity::class.java).putExtra(Notify.EXTRA_GO, "move").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP),
        PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)

    companion object {
        const val CHANNEL = "moves"
        const val NOTE_ID = 41
        const val DONE_ID = 42

        fun channel(ctx: Context) {
            ctx.getSystemService(NotificationManager::class.java).createNotificationChannel(
                NotificationChannel(CHANNEL, "Moves to a drive", NotificationManager.IMPORTANCE_LOW).apply { description = "How far a move to your drive is, and when it is done." })
        }

        /** A cloud or a server beyond home: the internet, and not on mobile data unless the person turned that on. */
        fun internet(onMetered: Boolean): NetworkRequest = NetworkRequest.Builder().addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .apply { if (!onMetered) addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED) }.build()

        /** Wi-Fi, unmetered, and no need for the internet: a home drive is reached even when the internet is down. */
        fun homeWifi(): NetworkRequest = NetworkRequest.Builder()
            .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
            .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .build()
    }
}

/** Android 14+: the user-initiated data transfer job. */
@RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
object MoveJob {
    /** Below WorkManager's job numbers (ArkCleanupApp.workManagerConfiguration), so neither replaces the other. */
    const val ID = 4201

    fun schedule(ctx: Context, bytes: Long, home: Boolean = true, onMetered: Boolean = false): Boolean = try {
        val info = JobInfo.Builder(ID, ComponentName(ctx, MoveJobService::class.java))
            .setUserInitiated(true)
            .setRequiredNetwork(if (home) MoveRunner.homeWifi() else MoveRunner.internet(onMetered))
            .setEstimatedNetworkBytes(JobInfo.NETWORK_BYTES_UNKNOWN.toLong(), bytes.coerceAtLeast(1))
            .build()
        ctx.getSystemService(JobScheduler::class.java).schedule(info) == JobScheduler.RESULT_SUCCESS
    } catch (e: Exception) { false }   // not allowed now (ARK Cleanup not on screen): the move runs in the app instead
}

@RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
class MoveJobService : JobService() {
    override fun onStartJob(params: JobParameters): Boolean {
        val r = (application as ArkCleanupApp).runner
        val first = r.progressNote() ?: return false
        setNotification(params, MoveRunner.NOTE_ID, first, JOB_END_NOTIFICATION_POLICY_REMOVE)
        thread(name = "ark-cleanup-move-job") {
            val end = try { r.runBlocking { n -> setNotification(params, MoveRunner.NOTE_ID, n, JOB_END_NOTIFICATION_POLICY_REMOVE) } } catch (e: Exception) { "failed" }
            jobFinished(params, end == "paused" && r.mover.job?.held == false)
        }
        return true
    }

    /** Android stops the job (Wi-Fi gone, or the person stopped it in the task manager): end the step, carry on later. */
    override fun onStopJob(params: JobParameters): Boolean {
        val r = (application as ArkCleanupApp).runner
        r.mover.endStep()
        return r.mover.job?.held == false && params.stopReason != JobParameters.STOP_REASON_USER
    }
}

/** Android 8–13 (and USB drives): one step of a move while ARK Cleanup is closed. */
class MoveWorker(ctx: Context, params: WorkerParameters) : Worker(ctx, params) {
    override fun doWork(): Result {
        val r = (applicationContext as ArkCleanupApp).runner
        val j = r.mover.job ?: return Result.success()
        if (j.held || j.status in setOf("done", "stopped", "failed")) return Result.success()
        val until = System.nanoTime() / 1_000_000L + STEP_MS
        if (r.mover.isRunning) {
            // The move is running in the app's own thread: keep it company (Android keeps the app alive meanwhile).
            while (r.mover.isRunning && System.nanoTime() / 1_000_000L < until && !isStopped) Thread.sleep(1000)
            if (r.mover.isRunning) {
                if (r.visible) return Result.success()   // back on screen: the app carries on
                r.mover.endStep()
                var wait = 0
                while (r.mover.isRunning && wait++ < 30) Thread.sleep(500)
            }
        } else r.runBlocking(until)
        val now = r.mover.job
        if (now != null && !now.held && now.status in setOf("paused", "waiting", "running", "starting") && !r.visible && !isStopped)
            enqueue(applicationContext, now.drive, ExistingWorkPolicy.APPEND_OR_REPLACE)
        return Result.success()
    }

    override fun onStopped() { (applicationContext as ArkCleanupApp).runner.mover.endStep() }

    companion object {
        private const val NAME = "ark-cleanup-move"
        private const val STEP_MS = 9 * 60 * 1000L

        fun enqueue(ctx: Context, drive: DriveRec, policy: ExistingWorkPolicy) {
            val c = Constraints.Builder()
            if (drive.home) {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) c.setRequiredNetworkRequest(MoveRunner.homeWifi(), NetworkType.UNMETERED)
                else c.setRequiredNetworkType(NetworkType.UNMETERED)
            } else if (drive.internet) {
                c.setRequiredNetworkType(if ((ctx.applicationContext as ArkCleanupApp).runner.backup.store.load().onMetered) NetworkType.CONNECTED else NetworkType.UNMETERED)
            }
            WorkManager.getInstance(ctx).enqueueUniqueWork(NAME, policy, OneTimeWorkRequestBuilder<MoveWorker>().setConstraints(c.build()).build())
        }
    }
}
