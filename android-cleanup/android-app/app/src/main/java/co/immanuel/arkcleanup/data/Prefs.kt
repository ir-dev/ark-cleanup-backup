/* What ARK Cleanup remembers between visits, all of it on the phone: settings, the folders the person
 * added, hidden items, folders never to look in, the clean-up history and the last result.
 * Nothing here ever leaves the phone (the only connections the app makes are Move to a drive's, to the person's own drive at home).
 */
package co.immanuel.arkcleanup.data

import android.content.Context
import androidx.compose.runtime.mutableIntStateOf
import androidx.core.content.edit
import co.immanuel.arkcleanup.core.KB
import co.immanuel.arkcleanup.core.MB
import co.immanuel.arkcleanup.core.Thresholds
import org.json.JSONArray
import org.json.JSONObject

class SavedFolder(val id: String, val uri: String, val name: String)
class HistoryEntry(val at: Long, val freed: Long, val binned: Long, val count: Int)
class LastCheck(val at: Long, val total: Long, val count: Int, val bytes: Long, val files: Int)

class Prefs(ctx: Context) {
    private val sp = ctx.applicationContext.getSharedPreferences("arkcleanup", Context.MODE_PRIVATE)

    /** Bumped on every write. Reading any setting inside a composable subscribes to it. */
    val rev = mutableIntStateOf(0)

    private fun int(key: String, def: Int): Int { rev.intValue; return sp.getInt(key, def) }
    private fun bool(key: String, def: Boolean): Boolean { rev.intValue; return sp.getBoolean(key, def) }
    private fun str(key: String, def: String): String { rev.intValue; return sp.getString(key, def) ?: def }
    private fun long(key: String, def: Long): Long { rev.intValue; return sp.getLong(key, def) }
    private fun set(key: String): Set<String> { rev.intValue; return HashSet(sp.getStringSet(key, emptySet()) ?: emptySet()) }
    private fun put(block: android.content.SharedPreferences.Editor.() -> Unit) { sp.edit { block() }; rev.intValue++ }

    // ---------------------------------------------------------------- what counts as clutter
    var largeMb: Int get() = int("largeMb", 100); set(v) = put { putInt("largeMb", v) }
    var staleDays: Int get() = int("staleDays", 180); set(v) = put { putInt("staleDays", v) }
    var screenshotDays: Int get() = int("screenshotDays", 90); set(v) = put { putInt("screenshotDays", v) }
    var archiveDays: Int get() = int("archiveDays", 30); set(v) = put { putInt("archiveDays", v) }
    var chatMediaDays: Int get() = int("chatMediaDays", 365); set(v) = put { putInt("chatMediaDays", v) }
    var dupMinKb: Int get() = int("dupMinKb", 32); set(v) = put { putInt("dupMinKb", v) }

    fun thresholds() = Thresholds(largeBytes = largeMb * MB, staleDays = staleDays, screenshotDays = screenshotDays, archiveDays = archiveDays,
        chatMediaDays = chatMediaDays, dupMinBytes = dupMinKb * KB)

    // ---------------------------------------------------------------- how things are removed
    var useBin: Boolean get() = bool("useBin", true); set(v) = put { putBoolean("useBin", v) }
    var scrapsSkipBin: Boolean get() = bool("scrapsSkipBin", true); set(v) = put { putBoolean("scrapsSkipBin", v) }
    var binDays: Int get() = int("binDays", 30); set(v) = put { putInt("binDays", v) }

    // ---------------------------------------------------------------- reminders
    /** Days between "time for a clean-up" reminders; 0 switches them off. */
    var remindDays: Int get() = int("remindDays", 30); set(v) = put { putInt("remindDays", v) }
    var lowSpaceAlert: Boolean get() = bool("lowSpaceAlert", true); set(v) = put { putBoolean("lowSpaceAlert", v) }
    var notifyWhenDone: Boolean get() = bool("notifyWhenDone", true); set(v) = put { putBoolean("notifyWhenDone", v) }
    var lastReminderAt: Long get() = long("lastReminderAt", 0); set(v) = put { putLong("lastReminderAt", v) }
    var lastLowSpaceAt: Long get() = long("lastLowSpaceAt", 0); set(v) = put { putLong("lastLowSpaceAt", v) }
    var firstRunAt: Long get() = long("firstRunAt", 0); set(v) = put { putLong("firstRunAt", v) }
    /** The backup screen has asked once for notifications (move-spec/SPEC.md "A reminder"): it never asks again, whatever the answer. */
    var backupNotifyAsked: Boolean get() = bool("backupNotifyAsked", false); set(v) = put { putBoolean("backupNotifyAsked", v) }

    // ---------------------------------------------------------------- look
    /** "system", "light" or "dark". */
    var theme: String get() = str("theme", "system"); set(v) = put { putString("theme", v) }
    var dynamicColor: Boolean get() = bool("dynamicColor", false); set(v) = put { putBoolean("dynamicColor", v) }
    var showDotFiles: Boolean get() = bool("showDotFiles", true); set(v) = put { putBoolean("showDotFiles", v) }
    var browserSort: String get() = str("browserSort", "name"); set(v) = put { putString("browserSort", v) }
    // Similar photos: how alike, taken how close together, and in which order
    var similarPct: Int get() = int("similarPct", 10); set(v) = put { putInt("similarPct", v) }
    var similarWindow: Long get() = long("similarWindow", 0); set(v) = put { putLong("similarWindow", v) }
    var similarSort: String get() = str("similarSort", "alike"); set(v) = put { putString("similarSort", v) }

    // ---------------------------------------------------------------- lists
    /** Paths the person chose to hide from the suggestions. */
    var keep: Set<String> get() = set("keep"); set(v) = put { putStringSet("keep", HashSet(v)) }
    /** Places switched off in "Where ARK Cleanup looks". */
    var offPlaces: Set<String> get() = set("offPlaces"); set(v) = put { putStringSet("offPlaces", HashSet(v)) }
    /** Runtime permissions ARK Cleanup has asked for at least once (needed to tell "not asked" from "blocked"). */
    var asked: Set<String> get() = set("asked"); set(v) = put { putStringSet("asked", HashSet(v)) }

    /** Folders never to look in: where they are -> the name shown. */
    var excluded: Map<String, String>
        get() { val o = obj("excluded"); return o.keys().asSequence().associateWith { o.optString(it) } }
        set(v) = put { putString("excluded", JSONObject(v).toString()) }

    var folders: List<SavedFolder>
        get() = arr("folders").map { SavedFolder(it.getString("id"), it.getString("uri"), it.optString("name")) }
        set(v) = put { putString("folders", JSONArray(v.map { JSONObject().put("id", it.id).put("uri", it.uri).put("name", it.name) }).toString()) }

    var history: List<HistoryEntry>
        get() = arr("history").map { HistoryEntry(it.optLong("at"), it.optLong("freed"), it.optLong("binned"), it.optInt("count")) }
        set(v) = put { putString("history", JSONArray(v.takeLast(200).map { JSONObject().put("at", it.at).put("freed", it.freed).put("binned", it.binned).put("count", it.count) }).toString()) }

    var last: LastCheck?
        get() { val o = obj("last"); return if (o.has("at")) LastCheck(o.optLong("at"), o.optLong("total"), o.optInt("count"), o.optLong("bytes"), o.optInt("files")) else null }
        set(v) = put { if (v == null) remove("last") else putString("last", JSONObject().put("at", v.at).put("total", v.total).put("count", v.count).put("bytes", v.bytes).put("files", v.files).toString()) }

    private fun obj(key: String): JSONObject { rev.intValue; return try { JSONObject(sp.getString(key, "{}") ?: "{}") } catch (e: Exception) { JSONObject() } }
    private fun arr(key: String): List<JSONObject> {
        rev.intValue
        return try { val a = JSONArray(sp.getString(key, "[]") ?: "[]"); (0 until a.length()).map { a.getJSONObject(it) } } catch (e: Exception) { emptyList() }
    }

    /** Back to how ARK Cleanup was when first opened. Folders added and the bin are left alone. */
    fun resetSettings() = put {
        for (k in listOf("largeMb", "staleDays", "screenshotDays", "archiveDays", "chatMediaDays", "dupMinKb", "useBin", "scrapsSkipBin", "binDays", "remindDays",
            "lowSpaceAlert", "notifyWhenDone", "theme", "dynamicColor", "showDotFiles", "browserSort")) remove(k)
    }
}
