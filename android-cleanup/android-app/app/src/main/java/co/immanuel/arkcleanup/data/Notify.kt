/* Notifications and the once-a-day background visit.
 *
 * ARK Cleanup posts three kinds of notification, each on its own channel so it can be muted alone:
 *   a check finished while ARK Cleanup was not on screen
 *   it has been a while since the last clean-up
 *   the phone is nearly full
 * The background visit also empties the bin of things older than the chosen number of days.
 */
package co.immanuel.arkcleanup.data

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import co.immanuel.arkcleanup.R
import co.immanuel.arkcleanup.ArkCleanupApp
import co.immanuel.arkcleanup.core.DAY_MS
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.percent
import co.immanuel.arkcleanup.ui.MainActivity
import java.util.concurrent.TimeUnit

object Notify {
    const val CHECKS = "checks"
    const val REMINDERS = "reminders"
    const val SPACE = "space"
    const val EXTRA_GO = "go"

    fun channels(ctx: Context) {
        val nm = ctx.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHECKS, "Finished checks", NotificationManager.IMPORTANCE_DEFAULT).apply { description = "When a long check finishes while ARK Cleanup is not on screen." })
        nm.createNotificationChannel(NotificationChannel(REMINDERS, "Clean-up reminders", NotificationManager.IMPORTANCE_LOW).apply { description = "A nudge when it has been a while since the last clean-up." })
        nm.createNotificationChannel(NotificationChannel(SPACE, "Storage nearly full", NotificationManager.IMPORTANCE_DEFAULT).apply { description = "When the phone is almost out of space." })
    }

    fun allowed(ctx: Context): Boolean {
        if (!NotificationManagerCompat.from(ctx).areNotificationsEnabled()) return false
        return Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU || ContextCompat.checkSelfPermission(ctx, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED
    }

    private fun post(ctx: Context, id: Int, channel: String, title: String, text: String, go: String) {
        if (!allowed(ctx)) return
        val open = Intent(ctx, MainActivity::class.java).putExtra(EXTRA_GO, go).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val pending = PendingIntent.getActivity(ctx, id, open, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        val n = NotificationCompat.Builder(ctx, channel).setSmallIcon(R.drawable.ic_stat_ark).setContentTitle(title).setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text)).setContentIntent(pending).setAutoCancel(true).build()
        try { NotificationManagerCompat.from(ctx).notify(id, n) } catch (e: SecurityException) { /* permission withdrawn in the meantime */ }
    }

    fun checkDone(ctx: Context, total: Long) = post(ctx, 1, CHECKS, "ARK Cleanup finished checking", if (total > 0) human(total) + " could be freed." else "Nothing obvious to clean up.", "clean")
    fun reminder(ctx: Context, days: Int) = post(ctx, 2, REMINDERS, "Time for a clean-up?", "It has been " + (if (days >= 28) "a month" else "$days days") + " since ARK Cleanup last checked this phone.", "scan")
    fun lowSpace(ctx: Context, free: Long, pctFull: Int) = post(ctx, 3, SPACE, "This phone is $pctFull% full", human(free) + " left. ARK Cleanup can look for things that are safe to remove.", "scan")
    fun cancelDone(ctx: Context) = NotificationManagerCompat.from(ctx).cancel(1)
}

/** Runs about once a day when Android finds a good moment. Never touches the person's files, only ARK Cleanup's own bin. */
class DailyWorker(ctx: Context, params: WorkerParameters) : CoroutineWorker(ctx, params) {
    override suspend fun doWork(): Result {
        val app = applicationContext as ArkCleanupApp
        val prefs = app.prefs
        val now = System.currentTimeMillis()
        try {
            app.bin.reconcile(now)
            app.bin.purgeOlderThan(now - prefs.binDays * DAY_MS)
        } catch (e: Exception) { /* the next visit tries again */ }

        val remind = prefs.remindDays
        val lastSeen = maxOf(prefs.last?.at ?: 0L, prefs.firstRunAt)
        if (remind > 0 && lastSeen > 0 && now - lastSeen >= remind * DAY_MS && now - prefs.lastReminderAt >= remind * DAY_MS) {
            Notify.reminder(applicationContext, ((now - lastSeen) / DAY_MS).toInt())
            prefs.lastReminderAt = now
        }
        if (prefs.lowSpaceAlert && now - prefs.lastLowSpaceAt >= 7 * DAY_MS) {
            val space = app.storage.phoneSpace()
            if (space.total > 0 && space.free < space.total / 20) {
                Notify.lowSpace(applicationContext, space.free, percent(space.used, space.total))
                prefs.lastLowSpaceAt = now
            }
        }
        return Result.success()
    }

    companion object {
        fun schedule(ctx: Context) {
            val work = PeriodicWorkRequestBuilder<DailyWorker>(1, TimeUnit.DAYS).setInitialDelay(6, TimeUnit.HOURS).build()
            WorkManager.getInstance(ctx).enqueueUniquePeriodicWork("ark-cleanup-daily", ExistingPeriodicWorkPolicy.KEEP, work)
        }
    }
}
