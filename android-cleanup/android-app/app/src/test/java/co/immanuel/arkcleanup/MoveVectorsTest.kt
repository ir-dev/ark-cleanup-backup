package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.MoveCore
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * "Move to a drive" must answer exactly as the reference (mac-cleanup/ark_cleanup/movecore.py) does. The answers in
 * move-vectors.json come from running that Python (python3 move-spec/make_vectors.py, from the repository root).
 */
class MoveVectorsTest {
    private val v: JSONObject by lazy { JSONObject(javaClass.getResource("/move-vectors.json")!!.readText()) }
    private fun rows(key: String): List<JSONObject> { val a = v.getJSONArray(key); return (0 until a.length()).map { a.getJSONObject(it) } }
    private fun JSONArray.strings(): List<String> = (0 until length()).map { getString(it) }
    private fun JSONObject.optIntOrNull(k: String): Int? = if (has(k) && !isNull(k)) getInt(k) else null
    private fun JSONObject.optDoubleOrNull(k: String): Double? = if (has(k) && !isNull(k)) getDouble(k) else null
    private fun JSONObject.optBoolOrNull(k: String): Boolean? = if (has(k) && !isNull(k)) getBoolean(k) else null

    @Test fun constants() {
        val c = v.getJSONObject("constants")
        assertEquals(c.getLong("chunk"), MoveCore.CHUNK.toLong())
        assertEquals(c.getLong("fatLimit"), MoveCore.FAT_LIMIT)
        assertEquals(c.getLong("tightBytes"), MoveCore.TIGHT_BYTES)
        assertEquals(c.getString("root"), MoveCore.ROOT)
        assertEquals(c.getString("marker"), MoveCore.MARKER)
        assertEquals(c.getString("index"), MoveCore.INDEX)
        assertEquals(c.getString("partSuffix"), MoveCore.PART_SUFFIX)
    }

    @Test fun homeAddresses() = rows("is_home_address").forEach { assertEquals(it.getString("in"), it.getBoolean("out"), MoveCore.isHomeAddress(it.getString("in"))) }

    @Test fun safeNames() = rows("safe_name").forEach { assertEquals(it.getString("in"), it.getString("out"), MoveCore.safeName(it.getString("in"))) }

    @Test fun remotePaths() = rows("remote_path").forEach { assertEquals(it.toString(), it.getString("out"), MoveCore.remotePath(it.getString("device"), it.getString("relative"))) }

    @Test fun collisionNames() = rows("collision_name").forEach { assertEquals(it.getString("out"), MoveCore.collisionName(it.getString("name"), it.getInt("n"))) }

    @Test fun partNames() = rows("part_name").forEach { assertEquals(it.getString("out"), MoveCore.partName(it.getString("in"))) }

    @Test fun resume() = rows("resume_from").forEach { assertEquals(it.toString(), it.getLong("out"), MoveCore.resumeFrom(it.getLong("journal"), it.getLong("part"), it.getLong("chunk"))) }

    @Test fun chunks() = rows("chunk_count").forEach { assertEquals(it.getLong("out"), MoveCore.chunkCount(it.getLong("size"))) }

    @Test fun fit() = rows("fit_check").forEach { r ->
        val items = r.getJSONArray("items").let { a -> (0 until a.length()).map { MoveCore.FitItem(a.getJSONObject(it).getString("id"), a.getJSONObject(it).getLong("size")) } }
        val got = MoveCore.fitCheck(r.getLong("free"), items, if (r.isNull("fs")) null else r.getString("fs"))
        val o = r.getJSONObject("out")
        val want = MoveCore.Fit(o.getBoolean("fits"), o.getBoolean("unknown"), o.getLong("needed"), o.getLong("overBy"), o.getJSONArray("tooBig").strings(), o.getJSONArray("pick").strings())
        assertEquals(r.toString(), want, got)
    }

    @Test fun tight() = rows("device_space_tight").forEach { assertEquals(it.toString(), it.getBoolean("out"), MoveCore.deviceSpaceTight(it.getLong("free"), it.getLong("total"))) }

    @Test fun estimates() = rows("estimate").forEach { r ->
        val got = MoveCore.estimate(r.getLong("bytes"), r.getLong("files"), r.getDouble("write"), r.getDouble("read"), r.getDouble("perFile"), r.getBoolean("verify"), r.getDouble("cv"))
        if (r.isNull("out")) assertNull(r.toString(), got)
        else { val o = r.getJSONObject("out"); assertEquals(r.toString(), MoveCore.Estimate(o.getLong("seconds"), o.getLong("low"), o.getLong("high")), got) }
    }

    @Test fun etaTexts() = rows("eta_text").forEach { assertEquals(it.getString("out"), MoveCore.etaText(it.getLong("low"), it.getLong("high"))) }

    @Test fun diagnoses() = rows("diagnose").forEach { r ->
        val i = r.getJSONObject("in")
        val s = MoveCore.Sample(i.optIntOrNull("rssi"), i.optIntOrNull("linkMbps"), if (i.has("band")) i.getString("band") else null, i.optDoubleOrNull("throughputBps"),
            i.optDoubleOrNull("stalledSeconds"), i.optIntOrNull("battery"), i.optBoolOrNull("charging"), i.optBoolOrNull("hot"))
        assertEquals(r.toString(), r.getJSONArray("out").strings(), MoveCore.diagnose(s))
        for (code in MoveCore.diagnose(s)) assert(MoveCore.ADVICE.containsKey(code))
    }

    @Test fun pauses() = rows("should_pause").forEach { r ->
        assertEquals(r.toString(), r.getBoolean("out"), MoveCore.shouldPause(if (r.isNull("battery")) null else r.getInt("battery"), if (r.isNull("charging")) null else r.getBoolean("charging")))
    }

    // ------------------------------------------------------------------ the second round (vectors "version": 2)

    private fun JSONObject.strOrNull(k: String): String? = if (has(k) && !isNull(k)) getString(k) else null
    private fun JSONObject.longOrNull(k: String): Long? = if (has(k) && !isNull(k)) getLong(k) else null
    private fun JSONObject.objects(k: String): List<JSONObject> = getJSONArray(k).let { a -> (0 until a.length()).map { a.getJSONObject(it) } }

    /** Every section of the file has a test here: a section added to the vectors fails until its test is written. */
    @Test fun everySectionIsTested() {
        assertEquals(3, v.getInt("version"))
        val known = setOf("about", "version", "constants", "is_home_address", "safe_name", "remote_path", "collision_name", "part_name", "resume_from",
            "chunk_count", "fit_check", "device_space_tight", "estimate", "eta_text", "diagnose", "should_pause", "constants2", "server_trust", "is_memory",
            "auto_may_run", "auto_retry_seconds", "auto_due", "backup_pick", "room", "free_up_pick", "restore_relative", "restore_pick",
            "folder_name_ok", "ftp_folder", "clean_target", "target_problem", "dropbox_content_hash", "quick_xor_hash",
            "constants3", "iso_seconds", "index_totals", "family_rows", "health_days", "backup_health", "health_words", "family_line", "check_pick",
            "check_text", "damaged_name", "runway", "nudge_due", "readme",
            "is_damaged", "as_of", "cannot_why", "sound_remote", "check_candidates", "readme_due")
        assertEquals(emptySet<String>(), v.keys().asSequence().toSet() - known)
        assertEquals(emptySet<String>(), known - v.keys().asSequence().toSet())
    }

    @Test fun constants2() {
        val c = v.getJSONObject("constants2")
        assertEquals(c.getLong("autoEvery"), MoveCore.AUTO_EVERY)
        assertEquals(c.getLong("autoRetryFirst"), MoveCore.AUTO_RETRY_FIRST)
        assertEquals(c.getLong("autoRetryMax"), MoveCore.AUTO_RETRY_MAX)
        assertEquals(c.getInt("autoBattery"), MoveCore.AUTO_BATTERY)
        assertEquals(c.getLong("settleMs"), MoveCore.SETTLE_MS)
        assertEquals(c.getInt("roomDays"), MoveCore.ROOM_DAYS)
        assertEquals(c.getLong("roomFloor"), MoveCore.ROOM_FLOOR)
        assertEquals(c.getLong("roomGoal"), MoveCore.ROOM_GOAL)
        assertEquals(c.getString("restored"), MoveCore.RESTORED)
        assertEquals(9, c.length())
    }

    @Test fun serverTrust() = rows("server_trust").forEach { r ->
        assertEquals(r.toString(), r.getString("out"), MoveCore.serverTrust(r.getBoolean("home"), r.getBoolean("tls"), r.getBoolean("certOk"),
            r.strOrNull("fingerprint"), r.strOrNull("pinned"), r.getBoolean("plainOk")))
    }

    @Test fun memories() = rows("is_memory").forEach { assertEquals(it.getString("in"), it.getBoolean("out"), MoveCore.isMemory(it.getString("in"))) }

    @Test fun autoMayRun() = rows("auto_may_run").forEach { r ->
        val i = r.getJSONObject("in")
        val s = MoveCore.Auto(i.optBoolOrNull("charging"), i.optIntOrNull("battery"), i.optBoolOrNull("saver"), i.optBoolOrNull("hot"), i.optBoolOrNull("online"),
            i.optBoolOrNull("metered"), i.optBoolOrNull("local"), i.optBoolOrNull("onBattery"), i.optBoolOrNull("onMetered"))
        assertEquals(r.toString(), r.getString("out"), MoveCore.autoMayRun(s))
        if (r.getString("out").isNotEmpty()) assert(MoveCore.autoText(r.getString("out"), "My drive") != null)
    }

    @Test fun autoRetry() = rows("auto_retry_seconds").forEach { assertEquals(it.toString(), it.getLong("out"), MoveCore.autoRetrySeconds(it.getInt("failures"))) }

    @Test fun autoDue() = rows("auto_due").forEach { assertEquals(it.toString(), it.getBoolean("out"), MoveCore.autoDue(it.getLong("now"), it.longOrNull("lastTry"), it.getInt("failures"))) }

    @Test fun backupPick() = rows("backup_pick").forEach { r ->
        val files = r.objects("files").map { MoveCore.Local(it.getString("id"), it.getString("source"), it.getString("name"), it.getLong("size"), it.getLong("mtime")) }
        val index = r.objects("index").map { MoveCore.Held(it.strOrNull("source"), it.longOrNull("size"), it.longOrNull("mtime"), MoveCore.isDamaged(it)) }
        assertEquals(r.toString(), r.getJSONArray("out").strings(), MoveCore.backupPick(files, index, r.getLong("now"), r.getString("kinds")))
    }

    @Test fun room() = rows("room").forEach {
        assertEquals(it.toString(), it.getLong("floor"), MoveCore.roomFloor(it.getLong("total")))
        assertEquals(it.toString(), it.getLong("goal"), MoveCore.roomGoal(it.getLong("total")))
    }

    @Test fun freeUpPick() = rows("free_up_pick").forEach { r ->
        val entries = r.objects("entries").map { MoveCore.Safe(it.getString("id"), it.getLong("size"), it.getLong("safe")) }
        assertEquals(r.toString(), r.getJSONArray("out").strings(), MoveCore.freeUpPick(entries, r.getString("rule"), r.getLong("now"), r.getLong("free"), r.getLong("total")))
    }

    @Test fun restoreRelative() = rows("restore_relative").forEach { assertEquals(it.getString("in"), it.getString("out"), MoveCore.restoreRelative(it.getString("in"))) }

    @Test fun restorePick() = rows("restore_pick").forEach { r ->
        val entries = r.objects("entries").map { MoveCore.Version(it.getString("remote"), it.strOrNull("source"), it.optLong("mtime", 0), it.optString("moved", "")) }
        assertEquals(r.toString(), r.getJSONArray("out").strings(), MoveCore.restorePick(entries))
    }

    // Choose a folder on an FTP server (SPEC.md "The person chooses the folder").
    @Test fun folderNameOk() = rows("folder_name_ok").forEach { assertEquals(it.getString("in"), it.getBoolean("out"), MoveCore.folderNameOk(it.getString("in"))) }

    @Test fun ftpFolder() = rows("ftp_folder").forEach { assertEquals(it.toString(), it.strOrNull("out"), MoveCore.ftpFolder(it.getString("cwd"), it.getString("name"))) }

    @Test fun cleanTarget() = rows("clean_target").forEach { assertEquals(it.toString(), it.getString("out"), MoveCore.cleanTarget(it.getString("in"))) }

    @Test fun targetProblem() = rows("target_problem").forEach { assertEquals(it.toString(), it.getString("out"), MoveCore.targetProblem(it.getString("in"))) }

    @Test fun dropboxContentHash() = rows("dropbox_content_hash").forEach { assertEquals(it.getString("out"), MoveCore.dropboxContentHash(it.getJSONArray("chunks").strings())) }

    @Test fun quickXorHash() = rows("quick_xor_hash").forEach { r ->
        val data = if (r.has("text")) r.getString("text").toByteArray(Charsets.UTF_8) else ByteArray(r.getInt("pattern")) { ((it * 7 + 3) % 256).toByte() }
        assertEquals(r.toString(), r.getString("out"), MoveCore.quickXorHash(data))
        // Fed in uneven pieces, the answer is the same.
        val q = MoveCore.QuickXor()
        var at = 0; var step = 1
        while (at < data.size) { val n = minOf(step, data.size - at); q.update(data, at, n); at += n; step = step * 3 + 1 }
        assertEquals(r.toString(), r.getString("out"), q.base64())
    }

    // ------------------------------------------------------------------ the third round (vectors "version": 3): a backup a family can live with

    /** A value as the JSON holds it, null for none and for JSON's null. */
    private fun JSONObject.raw(k: String): Any? = opt(k).takeIf { it != JSONObject.NULL }

    @Test fun constants3() {
        val c = v.getJSONObject("constants3")
        assertEquals(c.getString("status"), MoveCore.STATUS)
        assertEquals(c.getString("readme"), MoveCore.README)
        assertEquals(c.getString("readmeFirst"), MoveCore.README_FIRST)
        assertEquals(c.getInt("staleDays"), MoveCore.STALE_DAYS)
        assertEquals(c.getInt("checkRestDays"), MoveCore.CHECK_REST_DAYS)
        assertEquals(c.getInt("checkFiles"), MoveCore.CHECK_FILES)
        assertEquals(c.getLong("checkBytes"), MoveCore.CHECK_BYTES)
        assertEquals(c.getInt("checkNowFiles"), MoveCore.CHECK_NOW_FILES)
        assertEquals(c.getLong("checkNowBytes"), MoveCore.CHECK_NOW_BYTES)
        assertEquals(c.getLong("checkEvery"), MoveCore.CHECK_EVERY)
        assertEquals(c.getInt("recentDays"), MoveCore.RECENT_DAYS)
        assertEquals(c.getInt("nudgeDays"), MoveCore.NUDGE_DAYS)
        assertEquals(c.getLong("maxCount"), MoveCore.MAX_COUNT)
        assertEquals(c.getInt("statusMaxBytes"), MoveCore.STATUS_MAX_BYTES)
        assertEquals(c.getInt("familyMax"), MoveCore.FAMILY_MAX)
        assertEquals(c.getJSONArray("systems").strings(), MoveCore.SYSTEMS)
        assertEquals(c.getJSONArray("readmeOld").strings(), MoveCore.README_OLD)
        assertEquals(c.getString("fat32Reason"), MoveCore.FAT32_REASON)
        assertEquals(c.getString("deniedReason"), MoveCore.DENIED_REASON)
        // The engine's own reasons are these texts, so cannotWhy knows them.
        assertEquals(MoveCore.FAT32_REASON, co.immanuel.arkcleanup.core.Reasons.FAT)
        assertEquals(MoveCore.DENIED_REASON, co.immanuel.arkcleanup.core.Reasons.NOT_ALLOWED)
        assertEquals(19, c.length())
    }

    @Test fun isoSeconds() = rows("iso_seconds").forEach { assertEquals(it.toString(), it.getLong("out"), MoveCore.isoSeconds(it.raw("in"))) }

    /** The arithmetic in isoSeconds against the library, day by day across leap years and centuries. */
    @Test fun isoSecondsAgreesWithTheCalendar() {
        for (year in listOf(1970, 1999, 2000, 2024, 2026, 2100, 2400)) for (month in 1..12) {
            val last = java.time.YearMonth.of(year, month).lengthOfMonth()
            for (day in listOf(1, 15, last)) {
                val text = String.format(java.util.Locale.ROOT, "%04d-%02d-%02dT13:14:15Z", year, month, day)
                assertEquals(text, java.time.LocalDateTime.of(year, month, day, 13, 14, 15).toEpochSecond(java.time.ZoneOffset.UTC), MoveCore.isoSeconds(text))
            }
        }
    }

    @Test fun indexTotals() = rows("index_totals").forEach { r ->
        val o = r.getJSONObject("out")
        assertEquals(r.toString(), MoveCore.Totals(o.getLong("files"), o.getLong("bytes"), o.getLong("recent")), MoveCore.indexTotals(r.objects("entries"), r.getLong("now")))
    }

    private fun familyRow(o: JSONObject) = MoveCore.FamilyRow(o.optString("folder", ""), o.optString("device", ""), o.optString("system", ""), o.optLong("files", -1),
        o.optLong("bytes", -1), o.optLong("recent", -1), o.optLong("lastOk", 0), o.optLong("days", -1), o.optBoolean("late", false), o.optBoolean("own", false))

    @Test fun familyRows() = rows("family_rows").forEach { r ->
        val folders = r.objects("folders").map { MoveCore.FamilyFolder(it.getString("folder"), it.optJSONObject("status")) }
        assertEquals(r.toString(), r.objects("out").map(::familyRow), MoveCore.familyRows(folders, r.getString("own"), r.getLong("now")))
    }

    @Test fun healthDays() = rows("health_days").forEach { assertEquals(it.toString(), it.getLong("out"), MoveCore.healthDays(it.getLong("now"), it.longOrNull("lastOk"), it.longOrNull("since"))) }

    @Test fun backupHealth() = rows("backup_health").forEach { r ->
        val i = r.getJSONObject("in")
        val s = MoveCore.Health(i.optBoolOrNull("on"), i.optBoolOrNull("drive"), i.optBoolOrNull("running"), i.longOrNull("now"), i.longOrNull("lastOk"), i.longOrNull("since"),
            i.longOrNull("waiting"), i.strOrNull("wait"), i.longOrNull("damaged"), i.longOrNull("lost"), i.longOrNull("cannot"))
        assertEquals(r.toString(), r.getString("out"), MoveCore.backupHealth(s))
    }

    @Test fun healthWords() = rows("health_words").forEach { r ->
        val f = r.getJSONObject("facts")
        val facts = MoveCore.Facts(f.strOrNull("device"), f.strOrNull("drive"), f.optLong("days", 0), f.optLong("waiting", 0), f.optLong("safe", 0), f.strOrNull("when"),
            f.strOrNull("auto"), f.strOrNull("wait"), f.strOrNull("job"), f.strOrNull("progress"), f.optLong("damaged", 0), f.optLong("lost", 0),
            f.optJSONArray("names")?.strings() ?: emptyList(), f.optLong("cannot", 0), f.strOrNull("why"), f.optJSONArray("cannotNames")?.strings() ?: emptyList())
        val o = r.getJSONObject("out")
        assertEquals(r.toString(), MoveCore.Words(o.getString("headline"), o.getString("sentence"), o.getString("button")), MoveCore.healthWords(r.getString("code"), facts))
    }

    @Test fun familyLine() = rows("family_line").forEach { r ->
        assertEquals(r.toString(), r.getString("out"), MoveCore.familyLine(familyRow(r.getJSONObject("row")), r.getString("deviceWord"), r.getString("size"), r.getString("when")))
    }

    @Test fun checkPick() = rows("check_pick").forEach { r ->
        val entries = r.objects("entries").map { MoveCore.Copy(it.getString("id"), it.getLong("size"), it.getLong("checked")) }
        assertEquals(r.toString(), r.getJSONArray("out").strings(), MoveCore.checkPick(entries, r.getLong("now"), r.getInt("maxFiles"), r.getLong("maxBytes")))
    }

    @Test fun checkText() = rows("check_text").forEach {
        assertEquals(it.toString(), it.getString("out"), MoveCore.checkText(it.getLong("checked"), it.getLong("bad"), it.getString("drive"), it.getLong("skipped"), it.getLong("copies")))
    }

    @Test fun damagedName() = rows("damaged_name").forEach { assertEquals(it.toString(), it.getString("out"), MoveCore.damagedName(it.getString("name"), it.getInt("n"))) }

    @Test fun runway() = rows("runway").forEach { r ->
        val o = r.getJSONObject("out")
        assertEquals(r.toString(), MoveCore.Runway(o.getLong("days"), o.getBoolean("tight"), o.getString("text")), MoveCore.runway(r.getLong("free"), r.getLong("recent"), r.getString("drive")))
    }

    @Test fun nudgeDue() = rows("nudge_due").forEach { assertEquals(it.toString(), it.getBoolean("out"), MoveCore.nudgeDue(it.getLong("now"), it.longOrNull("last"), it.getString("health"))) }

    /** The Read me is the same bytes from every app: its text, its length and its SHA-256. */
    @Test fun readme() {
        val r = v.getJSONObject("readme")
        val text = MoveCore.readmeText()
        val bytes = text.toByteArray(Charsets.UTF_8)
        assertEquals(r.getString("name"), MoveCore.README)
        assertEquals(r.getString("text"), text)
        assertEquals(r.getInt("bytes"), bytes.size)
        assertEquals(r.getString("sha256"), co.immanuel.arkcleanup.core.sha256(bytes))
        assertTrue(text.startsWith(MoveCore.README_FIRST + "\r\n"))
        assertTrue("plain ASCII, so any editor shows it right", text.all { it.code < 128 })
        assertFalse("CR LF line ends only", text.replace("\r\n", "").contains('\n'))
        assertEquals(4, r.length())
    }

    // ------------------------------------------------------------------ what the review of the Mac reference added (2026-12-16)

    /** The values of a JSON array as the JSON holds them: null for JSON's null, anything else as it is. */
    private fun JSONArray.values(): List<Any?> = (0 until length()).map { opt(it).takeIf { x -> x != JSONObject.NULL } }

    @Test fun isDamaged() = rows("is_damaged").forEach { assertEquals(it.toString(), it.getBoolean("out"), MoveCore.isDamaged(it.getJSONObject("entry"))) }

    @Test fun isDamagedNeedsAnEntry() {
        assertFalse(MoveCore.isDamaged(null))
        assertFalse(MoveCore.isDamaged("2026-12-01T00:00:00Z"))
    }

    @Test fun asOf() = rows("as_of").forEach { assertEquals(it.toString(), it.getString("out"), MoveCore.asOf(it.getString("in"))) }

    @Test fun cannotWhy() = rows("cannot_why").forEach { assertEquals(it.toString(), it.getString("out"), MoveCore.cannotWhy(it.raw("in"))) }

    @Test fun soundRemote() = rows("sound_remote").forEach { assertEquals(it.toString(), it.getBoolean("out"), MoveCore.soundRemote(it.raw("in"))) }

    @Test fun checkCandidates() = rows("check_candidates").forEach { r ->
        val want = r.objects("out").map { MoveCore.Copy(it.getString("id"), it.getLong("size"), it.getLong("checked")) }
        assertEquals(r.toString(), want, MoveCore.checkCandidates(r.getJSONArray("entries").values()))
    }

    @Test fun readmeDue() = rows("readme_due").forEach { assertEquals(it.toString(), it.getBoolean("out"), MoveCore.readmeDue(it.strOrNull("sha256"))) }

    /** README_OLD is empty in this version; a text an earlier version wrote is due again, in any case of hex. */
    @Test fun readmeDueRenewsAnOldText() {
        val old = "ab".repeat(32)
        assertTrue(MoveCore.readmeDue(old, listOf(old)))
        assertTrue(MoveCore.readmeDue(old.uppercase(), listOf(old)))
        assertFalse(MoveCore.readmeDue("cd".repeat(32), listOf(old)))
        assertTrue(MoveCore.readmeDue(null, listOf(old)))
    }
}
