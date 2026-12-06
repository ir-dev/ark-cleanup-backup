/* ARK Cleanup for Android: the phone's side of Move to a drive. Passwords, and the phone's files.
 *
 * Remembered drives themselves (drives.json, no passwords), the journals (moves/) and the Moved list (moved.json) are
 * kept by core/Mover.kt in filesDir. App data is kept out of cloud backup (data_extraction_rules.xml).
 */
package co.immanuel.arkcleanup.data

import android.content.Context
import android.net.Uri
import androidx.core.net.toUri
import android.provider.DocumentsContract
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.Sources
import co.immanuel.arkcleanup.core.Stat
import org.json.JSONObject
import java.io.File
import java.io.FileNotFoundException
import java.io.IOException
import java.io.InputStream
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Passwords for remembered drives, only when the person ticked "Remember on this phone". Each is encrypted with an
 * AES-GCM key that Android Keystore makes and keeps (it never leaves the Keystore), and is sent only to its own drive.
 * Forget this drive deletes it.
 */
class DriveSecrets(ctx: Context) {
    private val file = File(ctx.filesDir, "drive-secrets.json")

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance(STORE).apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, STORE)
        gen.init(KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setKeySize(256).build())
        return gen.generateKey()
    }

    private fun all(): JSONObject = try { if (file.isFile) JSONObject(file.readText()) else JSONObject() } catch (e: Exception) { JSONObject() }
    private fun save(o: JSONObject) {
        val tmp = File(file.parentFile, file.name + ".tmp")
        tmp.writeText(o.toString())
        if (!tmp.renameTo(file)) { file.delete(); tmp.renameTo(file) }
    }

    @Synchronized fun put(driveId: String, password: String) {
        if (driveId.isEmpty()) return
        val c = Cipher.getInstance(TRANSFORM)
        c.init(Cipher.ENCRYPT_MODE, key())
        val sealed = Base64.encodeToString(c.iv, Base64.NO_WRAP) + ":" + Base64.encodeToString(c.doFinal(password.toByteArray(Charsets.UTF_8)), Base64.NO_WRAP)
        save(all().put(driveId, sealed))
    }

    @Synchronized fun get(driveId: String): String? {
        val sealed = all().optString(driveId).takeIf { it.contains(':') } ?: return null
        return try {
            val c = Cipher.getInstance(TRANSFORM)
            c.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, Base64.decode(sealed.substringBefore(':'), Base64.NO_WRAP)))
            String(c.doFinal(Base64.decode(sealed.substringAfter(':'), Base64.NO_WRAP)), Charsets.UTF_8)
        } catch (e: Exception) { null }   // the key is gone (a restore to another phone, a reset): ask again
    }

    @Synchronized fun forget(driveId: String) { val o = all(); o.remove(driveId); save(o) }

    fun has(driveId: String): Boolean = all().has(driveId)

    private companion object {
        const val STORE = "AndroidKeyStore"
        const val ALIAS = "ark-cleanup-drive-passwords"
        const val TRANSFORM = "AES/GCM/NoPadding"
    }
}

/** The files being moved: plain paths (All files access), or documents from Android's picker (content://). */
class PhoneSources(private val ctx: Context) : Sources {
    private fun doc(source: String): Uri? = if (source.startsWith("content://")) source.toUri() else null

    override fun stat(source: String): Stat? {
        val uri = doc(source) ?: return FileSources.stat(source)
        try {
            ctx.contentResolver.query(uri, arrayOf(DocumentsContract.Document.COLUMN_SIZE, DocumentsContract.Document.COLUMN_LAST_MODIFIED, DocumentsContract.Document.COLUMN_MIME_TYPE), null, null, null)?.use { c ->
                if (!c.moveToFirst() || c.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR) return null
                return Stat(if (c.isNull(0)) 0 else c.getLong(0), if (c.isNull(1)) 0 else c.getLong(1))
            }
        } catch (e: SecurityException) { throw e } catch (e: Exception) { /* gone */ }
        return null
    }

    override fun open(source: String): InputStream {
        val uri = doc(source) ?: return FileSources.open(source)
        return ctx.contentResolver.openInputStream(uri) ?: throw FileNotFoundException(source)
    }

    override fun remove(source: String): Long {
        val uri = doc(source) ?: return FileSources.remove(source)
        val size = stat(source)?.size ?: 0
        if (!DocumentsContract.deleteDocument(ctx.contentResolver, uri)) throw IOException("Android did not remove it.")
        return size
    }
}
