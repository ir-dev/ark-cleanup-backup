/* Installed apps by size and by when they were last opened, with the two things Android lets
 * another app start for the person: the app's own settings page (where "Clear cache" lives) and
 * the uninstall dialog. ARK Cleanup never removes an app or its data by itself.
 */
package co.immanuel.arkcleanup.ui

import android.content.Intent
import android.graphics.Bitmap
import android.provider.Settings
import androidx.compose.foundation.Image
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
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.core.graphics.drawable.toBitmap
import androidx.core.net.toUri
import co.immanuel.arkcleanup.core.dateText
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.whenText
import co.immanuel.arkcleanup.data.AppRow
import co.immanuel.arkcleanup.data.loadApps
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private val iconCache = android.util.LruCache<String, Bitmap>(120)

@Composable
private fun AppIcon(pkg: String, size: Dp = 44.dp) {
    val ctx = LocalContext.current
    val px = with(LocalDensity.current) { size.roundToPx() }
    var bmp by remember(pkg) { mutableStateOf(iconCache.get(pkg)) }
    if (bmp == null) LaunchedEffect(pkg) {
        bmp = withContext(Dispatchers.IO) { try { ctx.packageManager.getApplicationIcon(pkg).toBitmap(px, px).also { iconCache.put(pkg, it) } } catch (e: Exception) { null } }
    }
    val b = bmp
    if (b != null) Image(b.asImageBitmap(), null, Modifier.size(size)) else Box(Modifier.size(size))
}

@Composable
fun AppsScreen(state: AppState) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val ctx = LocalContext.current
    var reload by remember { mutableIntStateOf(0) }
    var usage by remember { mutableStateOf(state.storage.hasUsageAccess()) }
    var sort by rememberSaveable { mutableStateOf("size") }
    var system by rememberSaveable { mutableStateOf(false) }
    var detail by remember { mutableStateOf<AppRow?>(null) }
    val now = System.currentTimeMillis()

    val apps by produceState<List<AppRow>?>(null, reload, usage) { value = withContext(Dispatchers.IO) { loadApps(ctx, usage) } }
    val shown = remember(apps, sort, system, usage) {
        val list = (apps ?: emptyList()).filter { system || !it.system }
        when {
            sort == "size" && usage -> list.sortedByDescending { it.total }
            sort == "unused" && usage -> list.sortedBy { if (it.lastUsed > 0) it.lastUsed else it.installedAt / 2 }   // never opened sorts before anything opened
            sort == "unused" -> list.sortedBy { it.updatedAt }
            else -> list.sortedBy { it.label.lowercase() }
        }
    }
    fun used(a: AppRow): String = when {
        !usage -> "Installed " + dateText(a.installedAt)
        a.lastUsed > 0 -> "Opened " + whenText(a.lastUsed, now)
        else -> "Not opened in the last two years"
    }

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Apps", apps?.let { plural(shown.size, "app") + (if (usage) " · " + human(shown.sumOf { a -> a.total.coerceAtLeast(0) }) else "") })
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (!usage) item("usage") {
                Note("Android only tells an app how big other apps are, and when they were last opened, once you switch on “usage access” for it. ARK Cleanup uses it for this list and nothing else.") {
                    SoftButton("Allow usage access", { ask.open(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)) { usage = state.storage.hasUsageAccess(); reload++ } }, Modifier.padding(top = 8.dp), small = true, iconName = "open")
                }
            }
            item("sort") {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    for ((key, label) in listOf("size" to "Largest", "unused" to "Least used", "name" to "Name")) {
                        if (key == "size" && !usage) continue
                        FilterChip(selected = sort == key || (key == "name" && sort == "size" && !usage), onClick = { sort = key }, label = { Text(label) },
                            colors = FilterChipDefaults.filterChipColors(selectedContainerColor = t.accentSoft, selectedLabelColor = t.ink))
                    }
                    FilterChip(selected = system, onClick = { system = !system }, label = { Text("Built-in apps") },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = t.accentSoft, selectedLabelColor = t.ink))
                }
            }
            if (apps == null) item("loading") { EmptyNote("Reading the app list…") }
            items(shown, key = { it.pkg }) { a ->
                Panel(pad = 10.dp, onClick = { detail = a }) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        AppIcon(a.pkg)
                        Column(Modifier.weight(1f)) {
                            Text(a.label, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Muted(used(a) + (if (a.cacheBytes > 5 * 1024 * 1024) " · " + human(a.cacheBytes) + " cache" else ""), small = true, maxLines = 1)
                        }
                        if (a.total >= 0) Text(human(a.total), fontWeight = FontWeight.Bold)
                        Ic("right", 18.dp, t.muted)
                    }
                }
            }
        }
    }
    detail?.let { a ->
        Sheet({ detail = null }) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                AppIcon(a.pkg, 52.dp)
                SheetTitle(a.label, used(a))
            }
            Facts(listOfNotNull(
                if (a.total >= 0) "Takes" to human(a.total) + " in all" else null,
                if (a.appBytes >= 0) "The app" to human(a.appBytes) else null,
                if (a.dataBytes >= 0) "Its data" to human((a.dataBytes - a.cacheBytes).coerceAtLeast(0)) + " (your accounts, settings, downloads inside the app)" else null,
                if (a.cacheBytes >= 0) "Its cache" to human(a.cacheBytes) + " (safe to clear; the app refills it)" else null,
                "Installed" to dateText(a.installedAt) + ", updated " + dateText(a.updatedAt),
            ))
            Muted("To clear the cache: App info › Storage & cache › Clear cache. “Clear storage” is different: it signs you out and erases the app's data.")
            if (a.system) Note("This app came with the phone. Android can switch it off but not remove it.")
            SheetActions {
                LinkButton("Close", { detail = null }, color = t.muted)
                SoftButton("App info", { ask.open(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, ("package:" + a.pkg).toUri())) { reload++ } }, iconName = "open")
                if (!a.system) MainButton("Uninstall…", { detail = null; ask.open(Intent(Intent.ACTION_DELETE, ("package:" + a.pkg).toUri())) { reload++ } }, danger = true)
            }
        }
    }
}
