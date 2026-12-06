/* Where files live on an Android phone, and the ways ARK Cleanup is allowed to reach them.
 *
 *   all files access   Android 11+: one switch in Settings; ARK Cleanup then reads storage as real files
 *   storage permission Android 8-10: the classic permission, same effect on the built-in storage
 *   a folder you add   Android's own folder picker; works without either of the above
 *   files you pick     Android's file picker; for single files when nothing else is granted
 *
 * Other apps' private folders (Android/data, Android/obb) are out of reach for every app.
 */
package co.immanuel.arkcleanup.data

import android.Manifest
import android.app.AppOpsManager
import android.app.usage.StorageStatsManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.Process
import android.os.StatFs
import android.os.storage.StorageManager
import android.provider.DocumentsContract
import android.provider.Settings
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import androidx.core.net.toUri
import co.immanuel.arkcleanup.BuildConfig
import co.immanuel.arkcleanup.core.BinArea
import co.immanuel.arkcleanup.core.Entry
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.Folder
import co.immanuel.arkcleanup.core.Stat
import java.io.File
import java.io.FileNotFoundException
import java.io.IOException
import java.io.InputStream

class Volume(val id: String, val name: String, val dir: File, val primary: Boolean, val removable: Boolean, val total: Long, val free: Long)
class Space(val total: Long, val free: Long) { val used: Long get() = (total - free).coerceAtLeast(0) }

class Storage(private val ctx: Context) {
    private val sm = ctx.getSystemService(StorageManager::class.java)

    // ---------------------------------------------------------------- access

    /** Can ARK Cleanup read and change shared storage as plain files? */
    fun hasAllFiles(): Boolean =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) Environment.isExternalStorageManager()
        else ContextCompat.checkSelfPermission(ctx, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED

    /** The Settings page with the "All files access" switch for ARK Cleanup (Android 11+). */
    fun allFilesIntents(): List<Intent> {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return emptyList()
        return listOf(
            Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, ("package:" + ctx.packageName).toUri()),
            Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION),
            appSettingsIntent(),
        )
    }

    /**
     * Can this build ever be given the whole storage on this Android? Not on Android 11+ when it was
     * built without the "All files access" permission: there, folders and files the person picks are
     * the only way in, and the screens must not offer a switch that does not exist.
     */
    val canAskAllFiles: Boolean = Build.VERSION.SDK_INT < Build.VERSION_CODES.R || BuildConfig.ALL_FILES_ACCESS

    /** Where Android's folder picker opens: the top of the built-in storage, where DCIM, Pictures and the rest are. */
    fun pickerStart(): Uri = DocumentsContract.buildDocumentUri("com.android.externalstorage.documents", "primary:")

    fun appSettingsIntent() = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, ("package:" + ctx.packageName).toUri())

    fun hasUsageAccess(): Boolean {
        val ops = ctx.getSystemService(AppOpsManager::class.java)
        @Suppress("DEPRECATION")
        val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) ops.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), ctx.packageName)
        else ops.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), ctx.packageName)
        return mode == AppOpsManager.MODE_ALLOWED
    }

    // ---------------------------------------------------------------- volumes

    /** The phone's built-in storage and any memory card or USB drive, as far as they are mounted. */
    fun volumes(): List<Volume> {
        val out = ArrayList<Volume>()
        for (v in sm.storageVolumes) {
            if (v.state != Environment.MEDIA_MOUNTED && v.state != Environment.MEDIA_MOUNTED_READ_ONLY) continue
            val dir = (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) v.directory else null)
                ?: if (v.isPrimary) Environment.getExternalStorageDirectory() else v.uuid?.let { File("/storage/$it") }
                ?: continue
            val space = if (v.isPrimary) phoneSpace() else spaceOf(dir)
            val name = if (v.isPrimary) "Internal storage" else (v.getDescription(ctx)?.takeIf { it.isNotBlank() } ?: "Memory card")
            out.add(Volume(if (v.isPrimary) "vol:primary" else "vol:" + (v.uuid ?: dir.name), name, dir, v.isPrimary, v.isRemovable, space.total, space.free))
        }
        return out
    }

    /** How full the phone is. Needs no permission. */
    fun phoneSpace(): Space {
        try {
            val stats = ctx.getSystemService(StorageStatsManager::class.java)
            return Space(stats.getTotalBytes(StorageManager.UUID_DEFAULT), stats.getFreeBytes(StorageManager.UUID_DEFAULT))
        } catch (e: Exception) {
            return spaceOf(Environment.getDataDirectory())
        }
    }

    private fun spaceOf(dir: File): Space = try { val s = StatFs(dir.path); Space(s.totalBytes, s.availableBytes) } catch (e: Exception) { Space(0, 0) }

    /** The folder on each volume that holds ARK Cleanup's bin. Removed by Android when ARK Cleanup is uninstalled. */
    fun binAreas(): List<BinArea> {
        val out = ArrayList<BinArea>()
        out.add(BinArea(ctx.filesDir, File(ctx.filesDir, "bin")))   // for the sample files
        @Suppress("DEPRECATION")
        for (media in ctx.externalMediaDirs) {
            if (media == null) continue
            // <volume>/Android/media/<package>
            val root = media.parentFile?.parentFile?.parentFile ?: continue
            out.add(BinArea(root, File(media, ".bin")))
        }
        return out
    }

    /** Folders that are ARK Cleanup's own and must never be looked into by a scan. */
    fun ownFolders(): Set<String> {
        val out = HashSet<String>()
        for (a in binAreas()) out.add(a.dir.absolutePath)
        @Suppress("DEPRECATION")
        for (media in ctx.externalMediaDirs) if (media != null) out.add(media.absolutePath)
        return out
    }

    // ---------------------------------------------------------------- folders from Android's picker

    /** Is Android still honouring the grant for this folder? */
    fun stillGranted(tree: Uri): Boolean = ctx.contentResolver.persistedUriPermissions.any { it.uri == tree && it.isReadPermission }

    fun keepGrant(tree: Uri) {
        val flags = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
        try { ctx.contentResolver.takePersistableUriPermission(tree, flags) }
        catch (e: SecurityException) { ctx.contentResolver.takePersistableUriPermission(tree, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
    }

    fun dropGrant(tree: Uri) {
        try { ctx.contentResolver.releasePersistableUriPermission(tree, Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION) } catch (e: Exception) { /* already gone */ }
    }

    /** The real directory behind a picked folder, when it is on shared storage and ARK Cleanup may read files directly. */
    fun fileOf(tree: Uri): File? {
        if (tree.authority != "com.android.externalstorage.documents" || !hasAllFiles()) return null
        val id = try { DocumentsContract.getTreeDocumentId(tree) } catch (e: Exception) { return null }
        val cut = id.indexOf(':')
        if (cut < 0) return null
        val volume = id.substring(0, cut)
        val rel = id.substring(cut + 1)
        val base = if (volume == "primary") Environment.getExternalStorageDirectory() else File("/storage/$volume")
        val dir = if (rel.isEmpty()) base else File(base, rel)
        return dir.takeIf { it.isDirectory && it.canRead() }
    }

    /** A picked folder as something the scanner can read: real files when possible (faster, and the bin works), otherwise through Android's picker access. */
    fun folderOf(tree: Uri, name: String): Folder {
        fileOf(tree)?.let { return FileFolder(it, name) }
        val writable = ctx.contentResolver.persistedUriPermissions.any { it.uri == tree && it.isWritePermission }
        return DocFolder(ctx, tree, DocumentsContract.getTreeDocumentId(tree), name, writable)
    }

    fun nameOf(tree: Uri): String {
        fileOf(tree)?.let { return it.name }
        val doc = DocumentsContract.buildDocumentUriUsingTree(tree, DocumentsContract.getTreeDocumentId(tree))
        try {
            ctx.contentResolver.query(doc, arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) c.getString(0)?.takeIf { it.isNotBlank() }?.let { return it }
            }
        } catch (e: Exception) { /* fall through */ }
        return DocumentsContract.getTreeDocumentId(tree).substringAfterLast(':').substringAfterLast('/').ifEmpty { "Folder" }
    }

    // ---------------------------------------------------------------- handing files to other apps

    /** A content:// address another app may open, for "Open" and "Share". */
    fun shareUri(folder: Folder, e: Entry): Uri? {
        folder.uri(e)?.let { return it.toUri() }
        val f = folder.file(e) ?: return null
        return try { FileProvider.getUriForFile(ctx, ctx.packageName + ".files", f) } catch (x: IllegalArgumentException) { null }
    }

    fun exportFile(name: String, text: String): Uri {
        val dir = File(ctx.cacheDir, "export").apply { mkdirs() }
        val f = File(dir, name)
        f.writeText(text)
        return FileProvider.getUriForFile(ctx, ctx.packageName + ".files", f)
    }

    /** Tells Android's media index that these files changed, so the gallery follows. */
    fun rescan(paths: List<String>) {
        if (paths.isEmpty()) return
        try { MediaScannerConnection.scanFile(ctx, paths.toTypedArray(), null, null) } catch (e: Exception) { /* the index catches up by itself */ }
    }
}

// ------------------------------------------------------------------ a folder reached through Android's picker

private val DOC_COLUMNS = arrayOf(
    DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME, DocumentsContract.Document.COLUMN_MIME_TYPE,
    DocumentsContract.Document.COLUMN_SIZE, DocumentsContract.Document.COLUMN_LAST_MODIFIED, DocumentsContract.Document.COLUMN_FLAGS)

class DocFolder(private val ctx: Context, private val tree: Uri, private val docId: String, override val name: String, private val canWrite: Boolean) : Folder {
    override val writable: Boolean get() = canWrite
    override val location: String get() = DocumentsContract.buildDocumentUriUsingTree(tree, docId).toString()

    private fun docUri(e: Entry): Uri = DocumentsContract.buildDocumentUriUsingTree(tree, e.ref ?: throw FileNotFoundException(e.name))

    override fun list(): List<Entry> {
        val children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId)
        val out = ArrayList<Entry>()
        try {
            val c = ctx.contentResolver.query(children, DOC_COLUMNS, null, null, null) ?: throw IOException("Android would not open this folder")
            c.use {
                while (c.moveToNext()) {
                    val name = c.getString(1) ?: continue
                    val isDir = c.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR
                    out.add(Entry(name, isDir, if (isDir || c.isNull(3)) 0 else c.getLong(3), if (c.isNull(4)) 0 else c.getLong(4), c.getString(0)))
                }
            }
        } catch (e: IOException) {
            throw e
        } catch (e: Exception) {
            throw IOException("Android would not open this folder")   // the grant was withdrawn, or the folder is gone
        }
        return out
    }

    override fun folder(e: Entry): Folder = DocFolder(ctx, tree, e.ref ?: "", e.name, canWrite)

    override fun stat(e: Entry): Stat? {
        try {
            ctx.contentResolver.query(docUri(e), DOC_COLUMNS, null, null, null)?.use { c ->
                if (!c.moveToFirst() || c.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR) return null
                return Stat(if (c.isNull(3)) 0 else c.getLong(3), if (c.isNull(4)) 0 else c.getLong(4))
            }
        } catch (x: Exception) { /* gone */ }
        return null
    }

    override fun open(e: Entry): InputStream = ctx.contentResolver.openInputStream(docUri(e)) ?: throw FileNotFoundException(e.name)

    override fun remove(e: Entry): Boolean {
        return try {
            if (DocumentsContract.deleteDocument(ctx.contentResolver, docUri(e))) true else throw IOException("Android did not remove it.")
        } catch (x: FileNotFoundException) {
            false
        } catch (x: IllegalArgumentException) {
            false   // the provider no longer knows the document: it is gone
        }
    }

    override fun uri(e: Entry): String = docUri(e).toString()
}

/** Single files the person picked. They can be read, and removed where Android's picker allows it. */
class PickedFolder(private val ctx: Context, uris: List<Uri>, override val name: String = "Picked files") : Folder {
    private class Picked(val uri: Uri, val entry: Entry, val deletable: Boolean)
    private val picked = ArrayList<Picked>()

    init {
        val seen = HashSet<String>()
        for (u in uris) {
            try {
                ctx.contentResolver.query(u, null, null, null, null)?.use { c ->
                    if (!c.moveToFirst()) return@use
                    fun col(n: String) = c.getColumnIndex(n)
                    val name = col(DocumentsContract.Document.COLUMN_DISPLAY_NAME).takeIf { it >= 0 }?.let { c.getString(it) } ?: return@use
                    if (!seen.add(name)) return@use   // two picked files with one name: the first one stands
                    val size = col(DocumentsContract.Document.COLUMN_SIZE).takeIf { it >= 0 && !c.isNull(it) }?.let { c.getLong(it) } ?: 0L
                    val mtime = col(DocumentsContract.Document.COLUMN_LAST_MODIFIED).takeIf { it >= 0 && !c.isNull(it) }?.let { c.getLong(it) } ?: 0L
                    val flags = col(DocumentsContract.Document.COLUMN_FLAGS).takeIf { it >= 0 && !c.isNull(it) }?.let { c.getInt(it) } ?: 0
                    picked.add(Picked(u, Entry(name, false, size, mtime, u.toString()), flags and DocumentsContract.Document.FLAG_SUPPORTS_DELETE != 0))
                }
            } catch (e: Exception) { /* a file that cannot be described is left out */ }
        }
    }

    val count: Int get() = picked.size
    override val writable: Boolean get() = picked.any { it.deletable }
    override val location: String get() = "picked:"
    override fun list(): List<Entry> = picked.map { it.entry }
    override fun folder(e: Entry): Folder = throw IOException("Not a folder")
    private fun find(e: Entry) = picked.firstOrNull { it.entry.ref == e.ref } ?: throw FileNotFoundException(e.name)

    override fun stat(e: Entry): Stat? {
        val p = picked.firstOrNull { it.entry.ref == e.ref } ?: return null
        try {
            ctx.contentResolver.query(p.uri, null, null, null, null)?.use { c ->
                if (!c.moveToFirst()) return null
                val s = c.getColumnIndex(DocumentsContract.Document.COLUMN_SIZE); val m = c.getColumnIndex(DocumentsContract.Document.COLUMN_LAST_MODIFIED)
                return Stat(if (s >= 0 && !c.isNull(s)) c.getLong(s) else 0, if (m >= 0 && !c.isNull(m)) c.getLong(m) else 0)
            }
        } catch (x: Exception) { /* gone */ }
        return null
    }

    override fun open(e: Entry): InputStream = ctx.contentResolver.openInputStream(find(e).uri) ?: throw FileNotFoundException(e.name)

    override fun remove(e: Entry): Boolean {
        val p = find(e)
        if (!p.deletable) throw IOException("Android does not let this one be removed from here. Remove it in your Files app.")
        return try {
            if (DocumentsContract.deleteDocument(ctx.contentResolver, p.uri)) { picked.remove(p); true } else throw IOException("Android did not remove it.")
        } catch (x: FileNotFoundException) { false } catch (x: IllegalArgumentException) { false }
    }

    override fun uri(e: Entry): String = find(e).uri.toString()
}
