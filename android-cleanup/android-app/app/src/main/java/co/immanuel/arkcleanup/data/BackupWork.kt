/* ARK Cleanup for Android: when Back up by itself runs (move-spec/SPEC.md "Back up by itself › When").
 *
 * WorkManager only. No foreground service, no exact alarm, no wake-up of its own:
 *  - one periodic job, about hourly, that Android runs only while its conditions hold: charging (unless "Also on
 *    battery"), battery not low, and the network the drive needs (Wi-Fi that is not metered, unless "Also on mobile
 *    data"; none for a drive plugged into the phone);
 *  - one job that Android starts when a new photo or video appears, under the same conditions;
 *  - a turn lasts a few minutes at most. When files are still waiting, the next turn is queued at once.
 * WorkManager keeps its jobs across the app being closed and the phone restarting, and the journal (core/Mover.kt)
 * keeps the place: the next turn carries on from the last checked chunk without a tap.
 *
 * A turn shows one silent notification while it is copying, and none when there was nothing to copy.
 */
package co.immanuel.arkcleanup.data

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import android.provider.MediaStore
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.work.Constraints
import androidx.work.Data
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.Worker
import androidx.work.WorkerParameters
import co.immanuel.arkcleanup.ArkCleanupApp
import co.immanuel.arkcleanup.R
import co.immanuel.arkcleanup.core.BackupSettings
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.ui.MainActivity
import java.time.Duration
import java.util.concurrent.TimeUnit

object BackupWork {
    private const val PERIODIC = "ark-cleanup-backup"
    private const val NEW = "ark-cleanup-backup-new"
    private const val MORE = "ark-cleanup-backup-more"
    const val CHANNEL = "backup"
    const val NOTE_ID = 43
    /** One turn. Android stops a job like this after ten minutes; a turn ends well before, at the end of a chunk. */
    const val TURN_MS = 4 * 60 * 1000L

    fun channel(ctx: Context) {
        ctx.getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL, "Back up by itself", NotificationManager.IMPORTANCE_LOW).apply { description = "Shown, silently, while new photos and videos are being copied to your drive." })
    }

    /** The conditions Android itself waits for before it starts a turn. MoveCore.autoMayRun is asked again inside the turn. */
    private fun constraints(s: BackupSettings, drive: DriveRec?): Constraints.Builder {
        val c = Constraints.Builder().setRequiresBatteryNotLow(true).setRequiresCharging(!s.onBattery)
        when {
            drive == null || !drive.network -> {}                                  // a drive plugged into the phone needs no network
            drive.home -> {
                // The home Wi-Fi, whether or not it reaches the internet.
                val type = if (s.onMetered) NetworkType.CONNECTED else NetworkType.UNMETERED
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                    val want = NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                    if (!s.onMetered) want.addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
                    c.setRequiredNetworkRequest(want.build(), type)
                } else c.setRequiredNetworkType(type)
            }
            else -> c.setRequiredNetworkType(if (s.onMetered) NetworkType.CONNECTED else NetworkType.UNMETERED)   // a cloud, or a server beyond home
        }
        return c
    }

    private fun data(reason: String) = Data.Builder().putString("reason", reason).build()

    /** Android starts this one when a new photo or video appears (and the conditions hold). It is used up each time, and set again. */
    private fun watch(ctx: Context, s: BackupSettings, drive: DriveRec?, policy: ExistingWorkPolicy) {
        val c = constraints(s, drive)
            .addContentUriTrigger(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, true)
            .addContentUriTrigger(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, true)
            .setTriggerContentUpdateDelay(Duration.ofMinutes(3))            // a burst of photos is one turn, and each file has settled
            .setTriggerContentMaxDelay(Duration.ofMinutes(15))
        WorkManager.getInstance(ctx).enqueueUniqueWork(NEW, policy, OneTimeWorkRequestBuilder<BackupWorker>().setConstraints(c.build()).setInputData(data("new")).build())
    }

    /**
     * Set the schedule to what backup.json says: at app start (`changed` false: what is queued stays), and after the
     * person changed something (`changed` true: the conditions are set afresh). `first`: the backup was just turned
     * on, or given another drive: a turn is queued at once, under the same conditions.
     */
    fun sync(app: ArkCleanupApp, changed: Boolean, first: Boolean = false) {
        val wm = WorkManager.getInstance(app)
        val s = app.runner.backup.store.load()
        if (!s.on || s.driveId.isEmpty()) {
            wm.cancelUniqueWork(PERIODIC); wm.cancelUniqueWork(NEW); wm.cancelUniqueWork(MORE)
            return
        }
        val drive = app.runner.mover.drives.get(s.driveId)
        val periodic = PeriodicWorkRequestBuilder<BackupWorker>(1, TimeUnit.HOURS).setConstraints(constraints(s, drive).build()).setInputData(data("periodic")).build()
        wm.enqueueUniquePeriodicWork(PERIODIC, if (changed) ExistingPeriodicWorkPolicy.UPDATE else ExistingPeriodicWorkPolicy.KEEP, periodic)
        watch(app, s, drive, if (changed) ExistingWorkPolicy.REPLACE else ExistingWorkPolicy.KEEP)
        if (first) turn(app, "first", ExistingWorkPolicy.REPLACE)
        else if (changed) wm.cancelUniqueWork(MORE)      // queued under the old conditions; the hourly look queues it again
    }

    /** One more turn as soon as the conditions hold: files are still waiting, or the backup was just turned on. */
    fun turn(app: ArkCleanupApp, reason: String, policy: ExistingWorkPolicy = ExistingWorkPolicy.APPEND_OR_REPLACE) {
        val s = app.runner.backup.store.load()
        if (!s.on) return
        val drive = app.runner.mover.drives.get(s.driveId)
        WorkManager.getInstance(app).enqueueUniqueWork(MORE, policy, OneTimeWorkRequestBuilder<BackupWorker>().setConstraints(constraints(s, drive).build()).setInputData(data(reason)).build())
    }

    fun watchAgain(app: ArkCleanupApp) {
        val s = app.runner.backup.store.load()
        if (s.on) watch(app, s, app.runner.mover.drives.get(s.driveId), ExistingWorkPolicy.APPEND_OR_REPLACE)
    }

    fun note(ctx: Context, drive: String, done: Int, total: Int) {
        if (!Notify.allowed(ctx)) return
        val open = PendingIntent.getActivity(ctx, NOTE_ID, Intent(ctx, MainActivity::class.java).putExtra(Notify.EXTRA_GO, "backup")
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP), PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        val n = NotificationCompat.Builder(ctx, CHANNEL).setSmallIcon(R.drawable.ic_stat_ark).setContentTitle("Backing up to $drive")
            .setContentText("Backing up: $done of $total").setProgress(total.coerceAtLeast(1), done.coerceAtMost(total), false)
            .setOngoing(true).setOnlyAlertOnce(true).setSilent(true).setCategory(NotificationCompat.CATEGORY_PROGRESS).setContentIntent(open).build()
        try { NotificationManagerCompat.from(ctx).notify(NOTE_ID, n) } catch (e: SecurityException) { }
    }

    fun clearNote(ctx: Context) = NotificationManagerCompat.from(ctx).cancel(NOTE_ID)
}

/** One turn of Back up by itself. */
class BackupWorker(ctx: Context, params: WorkerParameters) : Worker(ctx, params) {
    override fun doWork(): Result {
        val app = applicationContext as ArkCleanupApp
        val reason = inputData.getString("reason") ?: "periodic"
        if (reason == "new") BackupWork.watchAgain(app)          // the trigger is used up: listen for the next new photo
        val t = app.runner.backupTurn(reason, System.nanoTime() / 1_000_000L + BackupWork.TURN_MS)
        // Files are still waiting and nothing stands in the way: the next turn, at once (Android checks the conditions again first).
        if (t.more && !isStopped) BackupWork.turn(app, "more")
        return Result.success()
    }

    /** Android ends the turn (the charger was pulled, the Wi-Fi went, the time is up): stop after the current chunk, keep the journal. */
    override fun onStopped() { (applicationContext as ArkCleanupApp).runner.backup.halt() }
}
