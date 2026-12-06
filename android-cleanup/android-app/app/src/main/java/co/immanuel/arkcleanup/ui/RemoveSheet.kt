/* The one confirmation every removal goes through, whichever screen it started on.
 *
 *   ask      bin, for good, a move to a drive (MoveSheet.kt), or a checklist instead; a tick for anything only the person can judge
 *   working  a progress line; cannot be dismissed
 *   done     what happened, in numbers, with Undo for what went to the bin
 */
package co.immanuel.arkcleanup.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import co.immanuel.arkcleanup.core.Request
import co.immanuel.arkcleanup.core.SimilarPlain
import co.immanuel.arkcleanup.core.checklist
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.plural

private val PARTS = listOf("safe to clean" to 1, "easy to get back" to 2, "worth a look" to 3)

@Composable
fun RemoveSheet(state: AppState, plan: RemovePlan) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val ctx = LocalContext.current
    val reqs = plan.requests
    val removable = remember(plan) { reqs.filter { it.folder.writable } }
    val lookOnly = remember(plan) { reqs.filter { !it.folder.writable } }
    val judged = removable.count { it.tier == 3 }
    // Look-alike photos are judged too, but "Worth a look" is not where they came from.
    val lookAlikes = removable.count { it.tier == 3 && it.label == SimilarPlain.LABEL }
    val skipScraps = state.prefs.scrapsSkipBin
    // What the bin can actually take: real files on a volume with a bin, and not plain scraps when those skip it.
    val binnable = remember(plan, skipScraps) { removable.filter { r -> !r.hollow && !(skipScraps && r.tier == 1) && r.folder.file(r.entry)?.let(state.bin::canHold) == true } }
    val straight = removable.size - binnable.size
    val movable = remember(plan) { removable.filter { it.tier != 1 && !it.hollow } }

    var mode by rememberSaveable(plan) { mutableStateOf(if (removable.isEmpty()) "list" else if (binnable.isNotEmpty() && state.prefs.useBin) "bin" else "forever") }
    var acked by rememberSaveable(plan) { mutableStateOf(false) }
    var listed by remember(plan) { mutableStateOf<List<Request>?>(null) }
    // The removal itself runs in the app's state (AppState.startRemove), so it carries on if the phone is turned.
    val work = state.work
    val step = when {
        listed != null -> "list"
        work == null -> "ask"
        work.out != null -> "done"
        work.failure.isNotEmpty() -> "error"
        else -> "working"
    }
    val close = { state.closePlan() }

    KeepScreenOn(step == "working")
    Sheet(close, locked = step == "working") {
        when (step) {
            "ask" -> {
                val total = reqs.sumOf { it.size }
                SheetTitle(if (plan.fromSuggestions) "Free up " + human(total) + "?" else "Remove " + plural(reqs.size, "item") + "?",
                    if (plan.fromSuggestions) plural(reqs.size, "item") + " · " + PARTS.mapNotNull { (word, tier) -> reqs.filter { it.tier == tier }.takeIf { it.isNotEmpty() }?.let { l -> human(l.sumOf { it.size }) + " " + word } }.joinToString(", ") + "."
                    else human(total) + " in all.")
                if (plan.warning.isNotEmpty()) Note(plan.warning, "warn")
                if (binnable.isNotEmpty()) Choice(mode == "bin", { mode = "bin" }, "Move to ARK Cleanup's bin",
                    "Kept for " + state.prefs.binDays + " days and can be put back until then. The space comes free when the bin empties." +
                        (if (straight > 0) " " + plural(straight, "item") + (if (straight == 1) " is a scrap that skips" else " are scraps that skip") + " the bin and " + (if (straight == 1) "goes" else "go") + " at once." else ""))
                Choice(mode == "forever", { mode = "forever" }, if (binnable.isEmpty()) "Remove now" else "Remove for good",
                    if (binnable.isEmpty() && plan.fromSuggestions && removable.all { it.tier == 1 }) "These are scraps the phone rebuilds or no longer needs. The space comes back at once."
                    else "The space comes back at once. This cannot be undone.", enabled = removable.isNotEmpty())
                // Move to a drive: copied, checked, then removed for good (move-spec/SPEC.md). Scraps hold nothing worth keeping.
                if (movable.isNotEmpty()) Choice(mode == "move", { mode = "move" }, "Move them to a drive instead",
                    "Each file is copied to your drive, checked, and only then removed from this phone. The space comes back as each one is done.")
                Choice(mode == "list", { mode = "list" }, "Give me a checklist instead",
                    "Nothing is removed. You get the list to work through in your Files or Gallery app.")
                if (lookOnly.isNotEmpty()) Note(plural(lookOnly.size, "item") + (if (lookOnly.size == 1) " is" else " are") + " in a place Android only lets ARK Cleanup look at, so " + (if (lookOnly.size == 1) "it goes" else "they go") + " on a checklist.")
                if (judged > 0 && mode != "list") Note(if (lookAlikes == judged) plural(judged, "photo") + (if (judged == 1) " is a look-alike" else " are look-alikes") + " of a photo that stays. Only you can tell which shot you like."
                    else plural(judged, "item") + (if (judged == 1) " comes" else " come") + " from “Worth a look”: things only you can judge.", "warn") {
                    CheckRow(acked, { acked = it }, "I have looked at them and they can go")
                }
                SheetActions {
                    LinkButton("Not now", close, color = t.muted)
                    MainButton(when (mode) { "list" -> "Make the checklist"; "bin" -> "Yes, move to the bin"; "move" -> "Choose a drive"; else -> "Yes, free up space" }, {
                        when (mode) {
                            "list" -> listed = reqs
                            "move" -> state.askMove(movable)
                            else -> state.startRemove(removable, forever = mode == "forever")
                        }
                    }, big = true, enabled = mode == "list" || mode == "move" || judged == 0 || acked)
                }
            }
            "working" -> Column(Modifier.fillMaxWidth().padding(vertical = 12.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
                CircularProgressIndicator(color = t.accent)
                SheetTitle("Freeing up space…")
                Muted((work!!.done + 1).coerceAtMost(work.total).toString() + " of " + work.total + " · " + work.name, maxLines = 1)
                ProgressLine(work.done.toFloat() / work.total.coerceAtLeast(1))
                Muted("Keep ARK Cleanup open until this finishes.", small = true)
            }
            "done" -> {
                val o = work!!.out!!
                val bad = o.results.filter { !it.ok }.mapNotNull { r -> reqs.firstOrNull { it.id == r.id }?.let { it.name + ": " + r.error } }
                Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Box(Modifier.size(64.dp).clip(CircleShape).background(if (o.removed > 0) t.greenSoft else t.soft), contentAlignment = Alignment.Center) {
                        Ic("check", 34.dp, if (o.removed > 0) t.green else t.muted)
                    }
                    Text(when {
                        o.removed == 0 -> "Nothing was removed"
                        o.binned > 0 && o.freed > 0 -> human(o.freed) + " freed, " + human(o.binned) + " in the bin"
                        o.binned > 0 -> human(o.binned) + " moved to the bin"
                        else -> human(o.freed) + " freed"
                    }, style = androidx.compose.material3.MaterialTheme.typography.headlineSmall, textAlign = TextAlign.Center)
                    val lines = ArrayList<String>()
                    if (o.removed > 0) lines.add(plural(o.removed, "item") + " removed.")
                    if (o.kept > 0) lines.add(plural(o.kept, "item") + (if (reqs.all { it.label == SimilarPlain.LABEL }) " kept, because one photo of each group always stays." else " kept, because each was the last copy of a file."))
                    if (o.failed > 0) lines.add(plural(o.failed, "item") + " could not be removed.")
                    if (o.binned > 0) lines.add("The bin keeps things for " + state.prefs.binDays + " days. Empty it to get that space back now.")
                    Text(lines.joinToString(" "), color = t.muted, textAlign = TextAlign.Center)
                }
                if (bad.isNotEmpty()) Pre(bad.joinToString("\n"))
                SheetActions {
                    if (lookOnly.isNotEmpty()) LinkButton("Checklist for the other " + lookOnly.size, { listed = lookOnly })
                    if (o.toBin > 0) {
                        LinkButton("Undo", { state.undo(reqs, o); close() })
                        SoftButton("Open the bin", { close(); state.go(Screen.BinView) })
                    }
                    MainButton("Done", close)
                }
            }
            "list" -> {
                val list = listed ?: emptyList()
                val text = remember(list) { checklist(list) }
                SheetTitle("Your checklist", plural(list.size, "item") + " · " + human(list.sumOf { it.size }) + (if (work?.out == null) ". Nothing was removed." else ".") + " Tick these off in your Files or Gallery app.")
                Pre(text)
                SheetActions {
                    LinkButton("Done", close, color = t.muted)
                    SoftButton("Copy", { copyText(ctx, "ARK Cleanup checklist", text); state.say("Copied.") })
                    MainButton("Share or save", { shareText(ask, text, "ARK Cleanup checklist") })
                }
            }
            else -> {
                SheetTitle("Something went wrong", work?.failure ?: "")
                SheetActions { MainButton("Close", close) }
            }
        }
    }
}

/** One of the choices in a sheet: a radio button with a line of explanation. */
@Composable
fun Choice(selected: Boolean, onSelect: () -> Unit, title: String, text: String, enabled: Boolean = true) {
    val t = LocalTones.current
    val shape = RoundedCornerShape(14.dp)
    Row(Modifier.fillMaxWidth().clip(shape).border(if (selected) 2.dp else 1.dp, if (selected) t.accent else t.line, shape)
        .background(if (selected) t.accentSoft.copy(alpha = if (t.dark) 0.5f else 0.45f) else t.card)
        .selectable(selected, enabled = enabled, role = Role.RadioButton, onClick = onSelect).padding(12.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        RadioButton(selected, null, enabled = enabled)
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.SemiBold, color = if (enabled) t.ink else t.muted)
            Muted(text)
        }
    }
}
