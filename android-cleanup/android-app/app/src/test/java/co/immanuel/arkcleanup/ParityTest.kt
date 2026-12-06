package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.*
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.ByteArrayInputStream
import java.io.File
import java.time.ZoneOffset

/**
 * The Kotlin core must answer exactly as the web app's JavaScript does. The expected answers in
 * parity.json come from running that JavaScript (tools/make_parity_vectors.mjs).
 */
class ParityTest {
    @get:Rule val tmp = TemporaryFolder()

    private val j: JSONObject by lazy { JSONObject(javaClass.getResource("/parity.json")!!.readText()) }

    private fun JSONArray.strings(): List<String> = (0 until length()).map { getString(it) }
    private fun JSONArray.arrays(): List<JSONArray> = (0 until length()).map { getJSONArray(it) }
    private fun show(v: Any?): String = if (v == null || v == JSONObject.NULL) "null" else v.toString()
    private fun verdict(h: Hit?): String = when {
        h == null -> "null"
        h === LEAVE -> "LEAVE"
        else -> JSONArray(listOf(h.category, h.reason)).toString()
    }

    @Test fun `every file verdict matches the web app`() {
        val r = j.getJSONObject("rules")
        val folders = r.getJSONArray("folders").strings(); val names = r.getJSONArray("names").strings()
        val sizes = r.getJSONArray("sizes"); val ages = r.getJSONArray("ages"); val dict = r.getJSONArray("dict"); val expected = r.getJSONArray("files")
        val siblings = names.mapTo(HashSet()) { it.lowercase() }
        var k = 0
        for (folder in folders) for (name in names) for (s in 0 until sizes.length()) for (a in 0 until ages.length()) {
            val got = verdict(classifyFile(folder.split("/"), name, sizes.getLong(s), ages.getInt(a), siblings))
            assertEquals("$folder/$name size ${sizes.getLong(s)} age ${ages.getInt(a)}", show(dict.get(expected.getInt(k))), got)
            k++
        }
        assertEquals(expected.length(), k)
        assertTrue(k > 50000)
    }

    @Test fun `owners, keeper ranks and protected files match the web app`() {
        val r = j.getJSONObject("rules")
        val folders = r.getJSONArray("folders").strings(); val names = r.getJSONArray("names").strings()
        val dict = r.getJSONArray("dict"); val expected = r.getJSONArray("owners")
        var k = 0
        for (folder in folders) for (name in names) {
            val segs = folder.split("/")
            val v = classifyFile(segs, name, 5000, 400, null)
            val cat = if (v != null && v !== LEAVE) v.category else ""
            val got = JSONArray(listOf(cat, ownerOf(segs, name, cat), ownerOf(segs, name, "thumb-cache"), ownerOf(segs, name, "recovered"), keeperRank(segs, name), isProtected(segs, name),
                if (v === LEAVE) "LEAVE" else v?.reason ?: JSONObject.NULL))
            assertEquals("$folder/$name", show(dict.get(expected.getInt(k))), got.toString())
            k++
        }
        assertEquals(expected.length(), k)
    }

    @Test fun `every folder verdict matches the web app`() {
        val r = j.getJSONObject("rules")
        val folders = r.getJSONArray("folders").strings(); val names = r.getJSONArray("dirNames").strings()
        val dict = r.getJSONArray("dict"); val expected = r.getJSONArray("dirs")
        var k = 0
        for (folder in folders) for (name in names) {
            assertEquals("$folder/$name/", show(dict.get(expected.getInt(k))), verdict(classifyDir(folder.split("/"), name)))
            k++
        }
        assertEquals(expected.length(), k)
    }

    @Test fun `changed thresholds change the verdicts the same way`() {
        val r = j.getJSONObject("rules")
        val t = thresholds(r.getJSONObject("custom"), Thresholds())
        val folders = r.getJSONArray("folders").strings(); val names = r.getJSONArray("names").strings()
        val dict = r.getJSONArray("dict"); val expected = r.getJSONArray("customFiles")
        val siblings = names.mapTo(HashSet()) { it.lowercase() }
        var k = 0
        for (folder in folders) for (name in names) {
            assertEquals("$folder/$name", show(dict.get(expected.getInt(k))), verdict(classifyFile(folder.split("/"), name, 5000, 45, siblings, t)))
            k++
        }
    }

    @Test fun `the catalogue text is word for word the web app's`() {
        val r = j.getJSONObject("rules")
        val plain = r.getJSONArray("plain").arrays()
        assertEquals(plain.map { it.getString(0) }, PLAIN.keys.toList())
        for (p in plain) {
            val mine = PLAIN.getValue(p.getString(0))
            assertEquals(p.getInt(1), mine.tier); assertEquals(p.getString(2), mine.label); assertEquals(p.getString(3), mine.what); assertEquals(p.getString(4), mine.after)
        }
        for (c in r.getJSONArray("cards").arrays()) {
            val mine = TIER_CARDS.getValue(c.getInt(0))
            assertEquals(c.getString(1), mine.title); assertEquals(c.getString(2), mine.tone); assertEquals(c.getString(3), mine.cta); assertEquals(c.getString(4), mine.tagline)
        }
        for (p in r.getJSONArray("pretty").arrays()) assertEquals(p.getString(0), p.getString(1), pretty(p.getString(0)))
        for (n in r.getJSONArray("names2").arrays()) {
            assertEquals(n.getString(1), extOf(n.getString(0))); assertEquals(n.getString(2), stemOf(n.getString(0))); assertEquals(n.getString(3), mediaKind(n.getString(0)))
        }
        val d = r.getJSONObject("defaults")
        assertEquals(thresholds(d, Thresholds(1, 1, 1, 1, 1, 1, 1, 1)), Thresholds())
    }

    @Test fun `sizes, ages and counts are worded the same`() {
        val f = j.getJSONObject("format")
        for (c in f.getJSONArray("human").arrays()) assertEquals(c.getString(1), human(c.getLong(0)))
        for (c in f.getJSONArray("plural").arrays()) assertEquals(c.getString(1), plural(c.getLong(0), "file"))
        for (c in f.getJSONArray("ago").arrays()) { val d = c.getDouble(0); if (d % 1.0 == 0.0) assertEquals(c.getString(1), ago(d.toInt())) }
        val now = j.getJSONArray("scans").getJSONObject(0).getLong("now")
        for (c in f.getJSONArray("when").arrays()) assertEquals(c.getString(1), whenText(now - c.getLong(0), now))
        for (c in f.getJSONArray("compact").arrays()) assertEquals(c.getString(1), compact(c.getLong(0)))
        for (c in f.getJSONArray("hue").arrays()) assertEquals(c.getString(0), c.getInt(1), hue(c.getString(0)))
        for (c in f.getJSONArray("date").arrays()) assertEquals(c.getString(1), dateText(c.getLong(0), ZoneOffset.UTC))
    }

    @Test fun `a file gets the same fingerprint in both apps`() {
        for (h in j.getJSONArray("hashes").arrays()) {
            val bytes = sampleBytes(h.getInt(0), h.getInt(1))
            assertEquals("sample key of ${bytes.size} bytes", h.getString(2), Hasher.sampleKey(ByteArrayInputStream(bytes), bytes.size.toLong()))
            assertEquals("full key of ${bytes.size} bytes", h.getString(3), Hasher.fullKey(ByteArrayInputStream(bytes), bytes.size.toLong()))
        }
    }

    private fun thresholds(o: JSONObject, base: Thresholds) = Thresholds(
        o.optLong("largeBytes", base.largeBytes), o.optInt("staleDays", base.staleDays), o.optInt("screenshotDays", base.screenshotDays), o.optInt("archiveDays", base.archiveDays),
        o.optInt("chatMediaDays", base.chatMediaDays), o.optInt("unfinishedDays", base.unfinishedDays), o.optLong("dupMinBytes", base.dupMinBytes), o.optLong("dupFullMaxBytes", base.dupFullMaxBytes))

    /** Builds the scenario's folders on disk and scans them the way the web app scanned its fake ones. */
    private fun run(s: JSONObject): ScanResult {
        val now = s.getLong("now")
        val dirs = s.getJSONArray("trees").let { trees ->
            (0 until trees.length()).map { i ->
                val t = trees.getJSONObject(i)
                val dir = File(tmp.newFolder(), "tree")
                dir.mkdirs()
                for (f in t.getJSONArray("files").arrays()) {
                    val file = File(dir, f.getString(0))
                    file.parentFile!!.mkdirs()
                    file.writeBytes(sampleBytes(f.getInt(3), f.getInt(1)))
                    assertTrue(file.setLastModified(now - f.getLong(2) * DAY_MS))
                }
                t.getString("name") to dir
            }
        }
        val o = s.getJSONObject("opts")
        val base = thresholds(o, Thresholds())
        val roots = s.getJSONArray("roots").let { rs ->
            (0 until rs.length()).map { i ->
                val r = rs.getJSONObject(i)
                val (treeName, treeDir) = dirs[r.getInt("tree")]
                val sub = r.optString("sub")
                val dir = if (sub.isEmpty()) treeDir else File(treeDir, sub)
                val name = if (sub.isEmpty()) treeName else dir.name
                Root(r.getString("id"), name, FileFolder(dir, name), if (r.optBoolean("sample")) sampleThresholds(base) else null, r.optBoolean("sample"))
            }
        }
        val keep = o.optJSONArray("keep")?.strings()?.toSet() ?: emptySet()
        return scan(roots, ScanOptions(thresholds = base, now = now, keep = keep))
    }

    @Test fun `whole scans give the same list as the web app`() {
        val scans = j.getJSONArray("scans")
        assertTrue(scans.length() >= 7)
        for (i in 0 until scans.length()) {
            val s = scans.getJSONObject(i)
            val what = s.getString("name")
            val res = run(s)
            val got = res.items.map { JSONArray(listOf(it.id, it.path, it.name, if (it.isDir) "dir" else "file", it.size, it.files, it.ageDays, it.tier, it.category, it.label, it.reason, it.owner,
                it.dup, it.copies, it.keep, it.media, it.what, it.after)).toString() }
            val want = s.getJSONArray("items").arrays().map { it.toString() }
            assertEquals("$what: items", want.joinToString("\n"), got.joinToString("\n"))
            val groups = res.groups.keys.sorted().map { k -> JSONArray(listOf(k, JSONArray(res.groups.getValue(k).map { it.id }))).toString() }
            assertEquals("$what: duplicate groups", s.getJSONArray("groups").arrays().joinToString("\n") { it.toString() }, groups.joinToString("\n"))
            val t = res.totals
            assertEquals("$what: totals", s.getJSONArray("totals").toString(),
                JSONArray(listOf(t.all.size, t.all.count, t.byTier.getValue(1).size, t.byTier.getValue(1).count, t.byTier.getValue(2).size, t.byTier.getValue(2).count, t.byTier.getValue(3).size, t.byTier.getValue(3).count)).toString())
            assertEquals("$what: stats", s.getJSONArray("stats").toString(), JSONArray(listOf(res.stats.files, res.stats.dirs, res.stats.bytes, res.stats.overlaps, res.stats.aliases)).toString())
            assertEquals("$what: per place", s.getJSONArray("rootStats").arrays().joinToString("\n") { it.toString() },
                res.stats.roots.joinToString("\n") { JSONArray(listOf(it.id, it.files, it.bytes, it.skipped)).toString() })
            assertEquals("$what: photos a search for similar ones compares", s.getJSONArray("photos").strings().joinToString("\n"), similarCandidates(res).joinToString("\n") { it.id })
            if (s.has("csv")) {
                assertEquals("$what: csv", s.getString("csv"), toCsv(res.items))
                assertEquals("$what: checklist", s.getString("checklist"), checklist(res.items.filter { it.tier >= 2 }.map { it.request() }))
            }
        }
    }

    @Test fun `the bundled sample is the web app's sample`() {
        val files = j.getJSONArray("scans").getJSONObject(0).getJSONArray("trees").getJSONObject(0).getJSONArray("files").arrays()
        assertEquals(files.size, SAMPLE_FILES.size)
        for ((i, f) in files.withIndex()) {
            val mine = SAMPLE_FILES[i]
            assertEquals(f.getString(0), mine.path); assertEquals(f.getInt(1), mine.kb * 1024); assertEquals(f.getInt(2), mine.age); assertEquals(f.getInt(3), mine.seed)
        }
        // buildSample writes the same tree the scenario builder does.
        val dir = tmp.newFolder()
        val now = j.getJSONArray("scans").getJSONObject(0).getLong("now")
        buildSample(dir, now)
        val res = scan(listOf(Root(SAMPLE_ID, SAMPLE_NAME, FileFolder(dir, SAMPLE_NAME), sampleThresholds(), true)), ScanOptions(now = now))
        assertEquals(j.getJSONArray("scans").getJSONObject(0).getJSONArray("items").length(), res.items.size)
        assertEquals(3, res.items.count { it.category == "duplicate" })
    }

    @Test fun `duplicate contacts are found the same way`() {
        for (i in 0 until j.getJSONArray("contacts").length()) {
            val c = j.getJSONArray("contacts").getJSONObject(i)
            val input = c.getJSONArray("input").arrays().map { Contact(it.getString(0), it.getJSONArray(1).strings(), it.getJSONArray(2).strings()) }
            val r = findDuplicateContacts(input)
            assertEquals(c.getInt("checked"), r.checked)
            val got = JSONArray(r.groups.map { g -> JSONArray(listOf(g.reason, JSONArray(g.members.map { JSONArray(listOf(it.name, JSONArray(it.tels), JSONArray(it.emails))) }))) })
            assertEquals(c.getJSONArray("groups").toString(), got.toString())
        }
    }

    @Test fun `the care tools use the web app's numbers`() {
        val c = j.getJSONObject("care")
        val program = c.getJSONArray("program").arrays()
        assertEquals(program.size, SPEAKER_PROGRAM.size)
        for ((i, p) in program.withIndex()) {
            assertEquals(p.getInt(0), SPEAKER_PROGRAM[i].seconds); assertEquals(p.getDouble(1), SPEAKER_PROGRAM[i].fromHz, 0.0); assertEquals(p.getDouble(2), SPEAKER_PROGRAM[i].toHz, 0.0)
        }
        assertEquals(c.getInt("seconds"), SPEAKER_SECONDS)
        for (m in c.getJSONArray("mask").arrays()) assertEquals(m.getString(1), maskNumber(m.getString(0)))
        for (l in c.getJSONArray("level").arrays()) {
            val a = l.getJSONArray(0); val samples = FloatArray(a.length()) { a.getDouble(it).toFloat() }
            assertEquals(l.getDouble(1), levelDb(samples), 1e-4)
        }
        for (h in c.getJSONArray("heard").arrays()) {
            val r = heardTone(h.getDouble(0), h.getDouble(1))
            assertEquals(h.getBoolean(2), r.heard); assertEquals(h.getInt(3), r.gain)
        }
        assertEquals(165.0, speakerHz(0.0), 1e-9); assertEquals(120.0, speakerHz(6.0), 1e-9); assertEquals(800.0, speakerHz(1000.0), 1e-9)
    }

    // ------------------------------------------------------------------ similar photos

    private val sim: JSONObject by lazy { j.getJSONObject("similar") }

    @Test fun `similar photos use the web app's numbers and words`() {
        assertEquals(sim.getInt("grid"), GRID)
        assertEquals(sim.getInt("bits"), BITS)
        assertEquals(sim.getJSONArray("pct").toString(), JSONArray(listOf(Pct.MIN, Pct.MAX, Pct.STANDARD)).toString())
        assertEquals(sim.getLong("minBytes"), SIMILAR_MIN_BYTES)
        assertEquals(sim.getJSONArray("windows").toString(), JSONArray(WINDOWS.map { JSONArray(listOf(it.first, it.second)) }).toString())
        assertEquals(sim.getJSONArray("plain").toString(), JSONArray(listOf(SimilarPlain.LABEL, SimilarPlain.WHAT, SimilarPlain.AFTER)).toString())
        for (l in sim.getJSONArray("limits").arrays()) assertEquals("limit at " + l.getInt(0) + "%", l.getInt(1), limitBits(l.getInt(0)))
        for (p in sim.getJSONArray("pcts").arrays()) assertEquals(p.getInt(1), pctOf(p.getInt(0)))
        for (t in sim.getJSONArray("spans").arrays()) assertEquals(t.getString(1), spanText(t.getLong(0)))
        for (c in sim.getJSONArray("covers").arrays()) assertEquals(c.getString(0), c.getBoolean(1), isBurstCover(c.getString(0)))
    }

    @Test fun `a photo gets the same fingerprint in both apps`() {
        for (g in sim.getJSONArray("greys").arrays()) assertEquals(g.toString(), g.getInt(3), grey(g.getInt(0), g.getInt(1), g.getInt(2)))
        val argb = intArrayOf(0xff102030.toInt(), 0x00ffffff, 0xffff0000.toInt())
        assertEquals(listOf(grey(16, 32, 48), 255, 76), greyOfArgb(argb).toList())
        val pictures = sim.getJSONArray("pictures").arrays()
        assertEquals(32, pictures.size)
        for ((i, p) in pictures.withIndex()) {
            val a = p.getJSONArray(0)
            assertEquals("picture $i", p.getString(1), phash(IntArray(a.length()) { a.getInt(it) }))
        }
        for (d in sim.getJSONArray("pairs").arrays()) assertEquals(d.getInt(2), distance(d.getString(0), d.getString(1)))
    }

    @Test fun `look-alikes are grouped the same way`() {
        val sets = sim.getJSONArray("photoSets").arrays().map { set ->
            set.arrays().map { SimPhoto(it.getString(0), it.getString(1), it.getString(2), it.getLong(3), it.getLong(4), it.getInt(5)) }
        }
        val all = sim.getJSONArray("groupings").arrays()
        assertEquals(45, all.size)
        for (g in all) {
            val photos = sets[g.getInt(0)]
            val pct = g.getInt(1); val window = g.getLong(2)
            val got = JSONArray(groupSimilar(photos.reversed(), pct, window).map { grp ->
                JSONArray(listOf(grp.key, JSONArray(grp.members.map { JSONArray(listOf(it.photo.id, it.bits, it.pct)) }), grp.bits, grp.alike, grp.spare, grp.span))
            })
            assertEquals("set ${g.getInt(0)} at $pct% within $window ms", g.getJSONArray(3).toString(), got.toString())
        }
    }
}
