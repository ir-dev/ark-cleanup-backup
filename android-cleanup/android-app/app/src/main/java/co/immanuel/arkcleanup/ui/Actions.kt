/* Handing a file to another app: open it, or share it. ARK Cleanup itself never sends anything anywhere. */
package co.immanuel.arkcleanup.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.webkit.MimeTypeMap
import co.immanuel.arkcleanup.core.Entry
import co.immanuel.arkcleanup.core.Folder
import co.immanuel.arkcleanup.core.extOf

fun mimeOf(name: String): String = MimeTypeMap.getSingleton().getMimeTypeFromExtension(extOf(name)) ?: "*/*"

fun openEntry(state: AppState, ask: Ask, folder: Folder, e: Entry) {
    val uri = state.storage.shareUri(folder, e)
    if (uri == null) { state.say("This one cannot be handed to another app."); return }
    ask.open(Intent(Intent.ACTION_VIEW).setDataAndType(uri, mimeOf(e.name)).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), null)
}

fun shareEntries(state: AppState, ask: Ask, list: List<Pair<Folder, Entry>>) {
    val uris = ArrayList<Uri>()
    for ((folder, e) in list) if (!e.isDir) state.storage.shareUri(folder, e)?.let { uris.add(it) }
    if (uris.isEmpty()) { state.say("Folders cannot be shared; pick the files inside."); return }
    val types = list.filter { !it.second.isDir }.map { mimeOf(it.second.name) }.toSet()
    val type = if (types.size == 1) types.first() else "*/*"
    val send = if (uris.size == 1) Intent(Intent.ACTION_SEND).putExtra(Intent.EXTRA_STREAM, uris[0])
    else Intent(Intent.ACTION_SEND_MULTIPLE).putParcelableArrayListExtra(Intent.EXTRA_STREAM, uris)
    send.type = type
    send.clipData = ClipData.newRawUri("", uris[0]).apply { for (u in uris.drop(1)) addItem(ClipData.Item(u)) }
    send.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    ask.open(Intent.createChooser(send, null), null)
}

fun shareText(ask: Ask, text: String, title: String) {
    ask.open(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, text).putExtra(Intent.EXTRA_SUBJECT, title), null), null)
}

fun copyText(ctx: Context, label: String, text: String) {
    ctx.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText(label, text))
}
