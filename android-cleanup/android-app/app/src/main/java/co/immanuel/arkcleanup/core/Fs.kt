/* ARK Cleanup for Android: the one way the scanner, the remover and the file screens touch storage.
 *
 * A Folder is anything that can be listed: a real directory (FileFolder, below), a folder granted
 * through Android's picker, or a handful of files the person picked. The scanner only sees this
 * interface, which is why the same code runs on a phone and in the unit tests' temp directory.
 */
package co.immanuel.arkcleanup.core

import java.io.File
import java.io.FileInputStream
import java.io.IOException
import java.io.InputStream
import java.nio.file.Files
import java.nio.file.LinkOption
import java.nio.file.attribute.BasicFileAttributes

/** One thing inside a folder, as it was when the folder was listed. `ref` is the folder's own handle for it, if it needs one. */
class Entry(val name: String, val isDir: Boolean, val size: Long, val mtime: Long, val ref: String? = null)

/** What a file looks like right now. */
class Stat(val size: Long, val mtime: Long)

interface Folder {
    val name: String
    /** False when Android gave view-only access: things here can be looked at but not removed. */
    val writable: Boolean
    /** Where this folder is, for showing to the person and for telling two folders apart. */
    val location: String
    /** Everything directly inside, in no particular order. Throws IOException when it cannot be opened. */
    fun list(): List<Entry>
    fun folder(e: Entry): Folder
    /** The file as it is now, or null when it is no longer there. */
    fun stat(e: Entry): Stat?
    fun open(e: Entry): InputStream
    /** Removes a file, or a folder with everything in it. False when it was already gone. Throws IOException when refused. */
    fun remove(e: Entry): Boolean
    /** The real file behind an entry, when there is one (needed for the bin, for moving and for renaming). */
    fun file(e: Entry): File? = null
    /** A content:// address for an entry, when the folder came from Android's picker. */
    fun uri(e: Entry): String? = null
}

/** A real directory. */
class FileFolder(val dir: File, override val name: String = dir.name, private val readOnly: Boolean = false) : Folder {
    override val writable: Boolean get() = !readOnly && dir.canWrite()
    override val location: String get() = dir.absolutePath

    override fun list(): List<Entry> {
        val names = dir.list() ?: throw IOException("Android would not open this folder")
        val out = ArrayList<Entry>(names.size)
        for (n in names) {
            val e = entryOf(File(dir, n)) ?: continue
            out.add(e)
        }
        return out
    }

    override fun folder(e: Entry): Folder = FileFolder(File(dir, e.name), e.name, readOnly)

    override fun stat(e: Entry): Stat? {
        val now = entryOf(File(dir, e.name)) ?: return null
        return if (now.isDir) null else Stat(now.size, now.mtime)
    }

    override fun open(e: Entry): InputStream = FileInputStream(File(dir, e.name))

    override fun remove(e: Entry): Boolean {
        val f = File(dir, e.name)
        if (!Files.exists(f.toPath(), LinkOption.NOFOLLOW_LINKS)) return false
        if (!deleteTree(f)) throw IOException("It is read-only or in use right now.")
        return true
    }

    override fun file(e: Entry): File = File(dir, e.name)

    companion object {
        /** One look at a file: kind, size and date. Null for something that vanished or is neither a file nor a folder. */
        fun entryOf(f: File): Entry? {
            return try {
                val a = Files.readAttributes(f.toPath(), BasicFileAttributes::class.java, LinkOption.NOFOLLOW_LINKS)
                when {
                    a.isDirectory -> Entry(f.name, true, 0, a.lastModifiedTime().toMillis())
                    a.isRegularFile -> Entry(f.name, false, a.size(), a.lastModifiedTime().toMillis())
                    else -> null   // a link or a device: never followed, never offered
                }
            } catch (e: IOException) {
                null
            } catch (e: SecurityException) {
                null
            }
        }

        /** Removes a file or a whole folder. Links are removed, never followed. */
        fun deleteTree(f: File): Boolean {
            val isRealDir = try {
                Files.readAttributes(f.toPath(), BasicFileAttributes::class.java, LinkOption.NOFOLLOW_LINKS).isDirectory
            } catch (e: IOException) { return !f.exists() }
            var ok = true
            if (isRealDir) for (c in f.listFiles() ?: emptyArray()) ok = deleteTree(c) && ok
            return f.delete() && ok
        }
    }
}

/** A name that is not taken yet in `dir`: "photo.jpg", then "photo (2).jpg", "photo (3).jpg". */
fun freeName(dir: File, name: String): String {
    if (!File(dir, name).exists()) return name
    val dot = name.lastIndexOf('.')
    val stem = if (dot > 0) name.substring(0, dot) else name
    val ext = if (dot > 0) name.substring(dot) else ""
    var i = 2
    while (File(dir, "$stem ($i)$ext").exists()) i++
    return "$stem ($i)$ext"
}

/** Characters Android's shared storage refuses in a file name. */
fun validName(name: String): Boolean = name.isNotBlank() && name != "." && name != ".." && name.none { it == '/' || it == '\u0000' || it == '\\' || it == ':' || it == '*' || it == '?' || it == '"' || it == '<' || it == '>' || it == '|' } && name.length <= 200
