/* Installed apps: how much each takes and when it was last opened.
 *
 * Only apps that have an icon in the launcher are listed (that needs no special permission).
 * Sizes and "last opened" come from Android's usage access, a switch the person turns on in
 * Settings; without it the list still works, by name and install date.
 */
package co.immanuel.arkcleanup.data

import android.app.usage.StorageStatsManager
import android.app.usage.UsageStatsManager
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.os.Process

class AppRow(
    val pkg: String, val label: String, val system: Boolean, val installedAt: Long, val updatedAt: Long,
    /** -1 when Android will not say (usage access is off). */
    val appBytes: Long, val dataBytes: Long, val cacheBytes: Long,
    /** 0 when never opened in the last two years, or unknown. */
    val lastUsed: Long,
) {
    val total: Long get() = if (appBytes < 0) -1 else appBytes + dataBytes
}

fun loadApps(ctx: Context, withUsage: Boolean): List<AppRow> {
    val pm = ctx.packageManager
    val launchers = pm.queryIntentActivities(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER), 0)
    val packages = launchers.mapNotNull { it.activityInfo?.packageName }.toSet() - ctx.packageName
    val now = System.currentTimeMillis()
    val used: Map<String, Long> = if (!withUsage) emptyMap() else try {
        ctx.getSystemService(UsageStatsManager::class.java).queryAndAggregateUsageStats(now - 730L * 86400000L, now).mapValues { it.value.lastTimeUsed }
    } catch (e: Exception) { emptyMap() }
    val stats = ctx.getSystemService(StorageStatsManager::class.java)
    val out = ArrayList<AppRow>()
    for (pkg in packages) {
        try {
            val info = pm.getApplicationInfo(pkg, 0)
            val pi = pm.getPackageInfo(pkg, 0)
            var app = -1L; var data = -1L; var cache = -1L
            if (withUsage) {
                try {
                    val s = stats.queryStatsForPackage(info.storageUuid, pkg, Process.myUserHandle())
                    app = s.appBytes; data = s.dataBytes; cache = s.cacheBytes
                } catch (e: Exception) { /* Android will not say for this one */ }
            }
            // A year-2000-ish timestamp means "never" on some phones.
            val last = (used[pkg] ?: 0L).takeIf { it > 946684800000L } ?: 0L
            out.add(AppRow(pkg, pm.getApplicationLabel(info).toString(), info.flags and ApplicationInfo.FLAG_SYSTEM != 0 && info.flags and ApplicationInfo.FLAG_UPDATED_SYSTEM_APP == 0,
                pi.firstInstallTime, pi.lastUpdateTime, app, data, cache, last))
        } catch (e: PackageManager.NameNotFoundException) {
            // uninstalled a moment ago
        }
    }
    return out
}

fun isInstalled(ctx: Context, pkg: String): Boolean = try { ctx.packageManager.getApplicationInfo(pkg, 0); true } catch (e: PackageManager.NameNotFoundException) { false }
