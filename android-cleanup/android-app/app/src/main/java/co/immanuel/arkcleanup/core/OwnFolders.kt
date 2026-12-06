/* ARK Cleanup for Android: Folders of your own (move-spec/SPEC.md, the section of that name). Any folder on the phone
 * added to Back up by itself, with the folder below this phone's folder on the drive that its files go to. The Mac's
 * backup.py is the reference; Backup.addFolder / retarget / removeFolder change backup.json with these rules.
 *
 * The screen asks for the folder with Android's own folder picker (data/Storage.fileOf turns the picked folder into
 * the real path, which needs all-files access, as the backup itself does) and shows each refusal in Refusal.text's words.
 *
 * Pure Kotlin: the JVM tests run all of it against a temp folder.
 */
package co.immanuel.arkcleanup.core

import java.io.File
import java.nio.file.Files
import java.util.Locale

/** A folder the person added, and the folder below this phone's folder on the drive that its files go to ("Work/Client X"). */
data class AddedFolder(val path: String, val target: String)

/** Why a folder cannot be added, or a name on the drive cannot be used. For "taken_target": the folder that already goes to that target. */
class Refusal(val code: String, val folder: String = "", val target: String = "") {
    /** In the shared words (SPEC.md "Backup: folder refused" and "name refused"), {drive} the backup's drive (null: none chosen yet). */
    fun text(drive: String?): String = OwnFolders.text(code, drive, folder, target)
    override fun toString() = "Refusal($code)"
}

object OwnFolders {
    /** The folders the screen always offers to tick, when the phone's own storage has them. Any other folder is "added". */
    val USUAL = listOf("DCIM", "Pictures", "Movies", "Download", "Documents", "Music")

    fun usual(top: String?): List<String> = if (top == null) emptyList() else USUAL.map { File(top, it) }.filter { it.isDirectory }.map { it.path }

    /** An absolute path written one way: no trailing slash, no . or .. (links are not followed). */
    fun norm(path: String): String = File(path).absoluteFile.normalize().path

    private fun inside(path: String, top: String): Boolean = path == top || path.startsWith(top.trimEnd('/') + "/")

    /**
     * "" when the person may add this folder, else the code: "gone" (not a folder), "hidden" (a link, or a name
     * starting with a dot on the way down), "too_big" (a whole storage volume or a folder above one), "system" (the
     * apps' own Android/data and Android/obb, or anywhere outside the storage volumes). Android/media, where apps such
     * as WhatsApp keep the photos people send, may be added.
     *
     * @param tops the tops of the storage volumes (the phone's own storage, a memory card, a USB drive).
     */
    fun folderProblem(path: String, tops: List<String>): String {
        if (!path.startsWith("/")) return "gone"
        val p = norm(path)
        val f = File(p)
        if (!f.isDirectory) return "gone"
        if (Files.isSymbolicLink(f.toPath())) return "hidden"
        val roots = tops.filter { it.startsWith("/") }.map(::norm)
        if (p == "/" || roots.any { inside(it, p) }) return "too_big"
        val top = roots.filter { inside(p, it) }.maxByOrNull { it.length } ?: return "system"
        val parts = p.substring(top.length).split('/').filter { it.isNotEmpty() }
        if (parts[0].equals("Android", ignoreCase = true) && (parts.size == 1 || parts[1].lowercase(Locale.ROOT) in setOf("data", "obb"))) return "system"
        if (parts.any { it.startsWith(".") }) return "hidden"
        return ""
    }

    /**
     * Where an added folder goes unless the person says otherwise: the place a move would give it (its path below the
     * phone's storage, made safe), or for a folder anywhere else its own name. "" when that is not a usable name.
     */
    fun defaultTarget(path: String, relative: (String) -> String): String {
        var rel = try { relative(norm(path)) } catch (e: Exception) { "" }
        if (rel.isEmpty() || rel == "." || rel.startsWith("Other/") || rel.startsWith("..") || rel.startsWith("/")) rel = File(norm(path)).name
        val target = rel.split('/').filter { it.isNotEmpty() }.joinToString("/") { MoveCore.safeName(it) }
        return if (MoveCore.targetProblem(target).isEmpty()) target else ""
    }

    /**
     * A file's place below this phone's folder on the drive when it lies in a ticked added folder: the innermost one's
     * target and the path below it. Null when it is in none (the usual place then: SPEC.md "relative").
     */
    fun relativeIn(path: String, s: BackupSettings): String? {
        var top = ""
        var target = ""
        val ticked = s.folders.map { it.trimEnd('/') }.toSet()
        for (a in s.added) {
            val p = a.path.trimEnd('/')
            if (p.length > top.length && path.startsWith("$p/") && p in ticked) { top = p; target = a.target }
        }
        return if (top.isEmpty()) null else target + "/" + path.substring(top.length + 1)
    }

    fun text(code: String, drive: String?, folder: String = "", target: String = ""): String {
        val d = drive?.takeIf { it.isNotEmpty() } ?: "the drive"
        return when (code) {
            "gone" -> "That folder is not on this phone any more."
            "listed" -> "That folder is already in the list."
            "too_big" -> "That folder holds too much to back up as one. Choose a folder inside it."
            "system" -> "ARK Cleanup does not back up the folders of Android or of your apps."
            "hidden" -> "ARK Cleanup does not back up hidden folders, links or app packages."
            "on_drive" -> "That folder is on $d, where the backup goes."
            "no_target" -> "Type the name of a folder on $d."
            "bad_target" -> "Use names without \\ : * ? \" < > | that do not start or end with a dot."
            "own_target" -> "ARK Cleanup is the name of its own folder there. Choose another name."
            "taken_target" -> "$folder already goes to $target. Choose another name."
            else -> "That folder is not in the list any more."
        }
    }
}
