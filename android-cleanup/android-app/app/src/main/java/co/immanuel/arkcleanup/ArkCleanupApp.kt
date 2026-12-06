package co.immanuel.arkcleanup

import android.app.Application
import android.content.Intent
import androidx.core.content.pm.ShortcutInfoCompat
import androidx.core.content.pm.ShortcutManagerCompat
import androidx.core.graphics.drawable.IconCompat
import androidx.work.Configuration
import co.immanuel.arkcleanup.ui.MainActivity
import co.immanuel.arkcleanup.core.Bin
import co.immanuel.arkcleanup.data.BackupWork
import co.immanuel.arkcleanup.data.DailyWorker
import co.immanuel.arkcleanup.data.MoveRunner
import co.immanuel.arkcleanup.data.Notify
import co.immanuel.arkcleanup.data.Prefs
import co.immanuel.arkcleanup.data.Storage
import java.io.File

/** The few things the screens and the background visit share. Everything stays on the phone, apart from the files
 *  the person moves or backs up to a drive they chose themselves: one at home, a cloud folder they signed in to, or
 *  a server they typed (Move to a drive, data/MoveRunner.kt; Back up by itself, data/BackupWork.kt). */
class ArkCleanupApp : Application(), Configuration.Provider {
    val prefs: Prefs by lazy { Prefs(this) }
    val storage: Storage by lazy { Storage(this) }
    val bin: Bin by lazy { Bin(File(filesDir, "bin-index.json")) { storage.binAreas() } }
    val runner: MoveRunner by lazy { MoveRunner(this) }

    /** WorkManager numbers its jobs from 10 000 up, clear of the move job (MoveJob.ID); started on first use. */
    override val workManagerConfiguration: Configuration
        get() = Configuration.Builder().setJobSchedulerJobIdRange(10_000, 1_000_000).build()

    override fun onCreate() {
        super.onCreate()
        Notify.channels(this)
        MoveRunner.channel(this)
        BackupWork.channel(this)
        // Back up by itself: make sure its schedule is there (WorkManager keeps it across restarts; this is the belt to those braces).
        kotlin.concurrent.thread(name = "ark-cleanup-backup-sync") { try { BackupWork.sync(this, changed = false) } catch (e: Exception) { /* the next start tries again */ } }
        if (prefs.firstRunAt == 0L) prefs.firstRunAt = System.currentTimeMillis()
        DailyWorker.schedule(this)
        shortcuts()
    }

    /** Press and hold the app icon: straight to a check, to the file tools or to the care tools. */
    private fun shortcuts() {
        fun one(id: String, short: Int, long: Int, icon: Int) = ShortcutInfoCompat.Builder(this, id)
            .setShortLabel(getString(short)).setLongLabel(getString(long)).setIcon(IconCompat.createWithResource(this, icon))
            .setIntent(Intent(this, MainActivity::class.java).setAction(Intent.ACTION_VIEW).putExtra(Notify.EXTRA_GO, id)).build()
        try {
            ShortcutManagerCompat.setDynamicShortcuts(this, listOf(
                one("scan", R.string.shortcut_scan_short, R.string.shortcut_scan_long, R.drawable.ic_shortcut_scan),
                one("manage", R.string.shortcut_manage_short, R.string.shortcut_manage_long, R.drawable.ic_shortcut_manage),
                one("care", R.string.shortcut_care_short, R.string.shortcut_care_long, R.drawable.ic_shortcut_care),
            ))
        } catch (e: Exception) {
            // a launcher without shortcut support
        }
    }
}
