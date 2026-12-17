/* The one activity: the frame around every screen (tabs, the "what you picked" bar, messages),
 * the Back gesture, and the few things only an activity can do (ask Android for access, open
 * Android's pickers and settings pages).
 */
package co.immanuel.arkcleanup.ui

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Snackbar
import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SnackbarResult
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import co.immanuel.arkcleanup.R
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.request
import co.immanuel.arkcleanup.data.Notify

/** What screens may ask the activity to do. Each of these puts an Android screen or dialog in front of the person. */
class Ask(
    /** Opens the "All files access" switch (Android 11+) or asks for the storage permission (Android 8-10). */
    val allFiles: () -> Unit,
    val pickFolder: () -> Unit,
    val pickFiles: () -> Unit,
    /** Back up by itself, Add a folder…: Android's folder picker; the folder goes to the backup screen (BackupUi.picked). */
    val pickBackupFolder: () -> Unit,
    /** Asks for runtime permissions; the answer says which were granted. */
    val permissions: (Array<String>, (Map<String, Boolean>) -> Unit) -> Unit,
    /** Opens another screen (Settings, another app) and calls back when the person returns. */
    val open: (Intent, (() -> Unit)?) -> Unit,
)

val LocalAsk = staticCompositionLocalOf<Ask> { error("Ask is provided by App()") }
val LocalState = staticCompositionLocalOf<AppState> { error("AppState is provided by App()") }

class MainActivity : ComponentActivity() {
    private val state: AppState by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        if (savedInstanceState == null) state.handle(intent?.getStringExtra(Notify.EXTRA_GO))
        setContent {
            ArkCleanupTheme(state.prefs.theme, state.prefs.dynamicColor) {
                val dark = LocalTones.current.dark
                DisposableEffect(dark) {
                    val style = SystemBarStyle.auto(Color.Transparent.toArgb(), Color.Transparent.toArgb()) { dark }
                    enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
                    onDispose { }
                }
                App(state)
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        state.handle(intent.getStringExtra(Notify.EXTRA_GO))
    }

    override fun onStart() { super.onStart(); state.foreground = true; state.runner.shown() }
    override fun onStop() { super.onStop(); state.foreground = false; state.runner.hidden() }
}

private val TABS = listOf(Triple(Screen.Clean, "Clean", "sparkle"), Triple(Screen.Manage, "Manage", "manage"), Triple(Screen.Care, "Care", "heart"), Triple(Screen.Access, "Access", "shield"))

@Composable
fun App(state: AppState) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    val snack = remember { SnackbarHostState() }

    var onPermissions by remember { mutableStateOf<((Map<String, Boolean>) -> Unit)?>(null) }
    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { granted ->
        state.prefs.asked = state.prefs.asked + granted.keys
        val then = onPermissions; onPermissions = null
        state.refreshPlaces()
        then?.invoke(granted)
    }
    var onReturn by remember { mutableStateOf<(() -> Unit)?>(null) }
    val intentLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        val then = onReturn; onReturn = null
        state.refreshPlaces()
        then?.invoke()
    }
    val treeLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri: Uri? -> if (uri != null) state.addFolder(uri) }
    val filesLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris -> state.addPicked(uris) }
    // Straight to the backup screen's model, not through a callback, so a turn of the phone meanwhile loses nothing.
    val backupTreeLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri: Uri? -> state.backupUi.picked(uri) }

    val ask = remember {
        Ask(
            allFiles = {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    var opened = false
                    for (intent in state.storage.allFilesIntents()) {
                        try { onReturn = { if (state.allFiles) state.say("ARK Cleanup can now look through this phone's storage.") }; intentLauncher.launch(intent); opened = true; break }
                        catch (e: ActivityNotFoundException) { continue }
                    }
                    if (!opened) state.say("Open Settings › Apps › Special app access › All files access, and switch ARK Cleanup on.")
                } else {
                    onPermissions = { if (state.allFiles) state.say("ARK Cleanup can now look through this phone's storage.") else state.say("Without that permission ARK Cleanup can only check folders you add one by one.") }
                    permissionLauncher.launch(arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE))
                }
            },
            pickFolder = { try { treeLauncher.launch(state.storage.pickerStart()) } catch (e: ActivityNotFoundException) { state.say("This phone has no folder picker.") } },
            pickFiles = { try { filesLauncher.launch(arrayOf("*/*")) } catch (e: ActivityNotFoundException) { state.say("This phone has no file picker.") } },
            pickBackupFolder = {
                try { state.backupUi.choosing = true; backupTreeLauncher.launch(state.storage.pickerStart()) }
                catch (e: ActivityNotFoundException) { state.backupUi.choosing = false; state.say("This phone has no folder picker.") }
            },
            permissions = { perms, then -> onPermissions = then; permissionLauncher.launch(perms) },
            open = { intent, then ->
                try { onReturn = then; intentLauncher.launch(intent) }
                catch (e: ActivityNotFoundException) { onReturn = null; state.say("Nothing on this phone can open that.") }
                catch (e: SecurityException) { onReturn = null; state.say("Android did not allow that to be opened.") }
            },
        )
    }

    // Access can change while the person is in Settings: look again whenever ARK Cleanup comes back to the front.
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { if (state.scan.status != "running") state.refreshPlaces() }

    val message = state.message
    LaunchedEffect(message?.id) {
        val m = message ?: return@LaunchedEffect
        snack.currentSnackbarData?.dismiss()
        if (m.action == null && (state.sheets > 0 || state.stage != null)) {
            // A sheet or a full-screen tool is in front: only Android's own toast shows above those.
            Toast.makeText(ctx, m.text, Toast.LENGTH_LONG).show()
            if (state.message?.id == m.id) state.message = null
            return@LaunchedEffect
        }
        val r = snack.showSnackbar(m.text, m.action, withDismissAction = false, duration = if (m.action != null) SnackbarDuration.Long else SnackbarDuration.Short)
        if (r == SnackbarResult.ActionPerformed) m.onAction?.invoke()
        if (state.message?.id == m.id) state.message = null
    }

    val screen = state.screen
    val showTabs = state.stack.size == 1 || screen is Screen.Tier
    val running = state.scan.status == "running"
    KeepScreenOn(running)

    CompositionLocalProvider(LocalAsk provides ask, LocalState provides state) {
        Box(Modifier.fillMaxSize().background(t.bg)) {
            Scaffold(
                containerColor = t.bg, contentColor = t.ink,
                bottomBar = {
                    Column {
                        if (screen == Screen.Clean || screen is Screen.Tier) PickedBar(state)
                        if (showTabs) {
                            HorizontalDivider(color = t.line)
                            NavigationBar(containerColor = t.card, tonalElevation = 0.dp) {
                                for ((s, label, ic) in TABS) NavigationBarItem(
                                    selected = state.tab == s, onClick = { state.tab(s) }, icon = { Ic(ic, 24.dp) }, label = { Text(label, fontWeight = FontWeight.SemiBold) },
                                    colors = NavigationBarItemDefaults.colors(selectedIconColor = t.accent, selectedTextColor = t.accent, indicatorColor = t.accentSoft, unselectedIconColor = t.muted, unselectedTextColor = t.muted),
                                )
                            }
                        }
                    }
                },
            ) { pad ->
                Box(Modifier.fillMaxSize().padding(pad), contentAlignment = Alignment.TopCenter) {
                    Box(Modifier.readable()) {
                        when (screen) {
                            Screen.Clean -> CleanScreen(state)
                            is Screen.Tier -> TierScreen(state, screen.tier)
                            Screen.Manage -> ManageScreen(state)
                            is Screen.Browse -> BrowserScreen(state, screen)
                            is Screen.Find -> FindScreen(state, screen.preset)
                            Screen.Duplicates -> DuplicatesScreen(state)
                            Screen.Similar -> SimilarScreen(state)
                            Screen.BinView -> BinScreen(state)
                            Screen.Apps -> AppsScreen(state)
                            Screen.Hollow -> HollowScreen(state)
                            Screen.Care -> CareScreen(state)
                            Screen.Access -> AccessScreen(state)
                            Screen.Settings -> SettingsScreen(state)
                            Screen.About -> AboutScreen(state)
                            Screen.History -> HistoryScreen(state)
                            Screen.Hidden -> HiddenScreen(state)
                            Screen.Excluded -> ExcludedScreen(state)
                            Screen.Moved -> MovedScreen(state)
                            Screen.Backup -> BackupScreen(state)
                        }
                    }
                }
            }
            // Messages appear at the top: the bottom of a screen is where its buttons are.
            SnackbarHost(snack, Modifier.align(Alignment.TopCenter).statusBarsPadding().padding(top = 4.dp).widthIn(max = 640.dp)) { data ->
                Snackbar(data, containerColor = t.ink, contentColor = t.card, actionColor = t.accentSoft, shape = ButtonShape)
            }
            state.plan?.let { RemoveSheet(state, it) }
            state.moveFlow?.let { MoveSheet(state, it) }
            state.stage?.let { StageOverlay(state, it) }
        }
    }
    BackHandler(enabled = state.canGoBack && state.stage == null) { state.back() }
}

/** The bar that totals what the person picked on the Clean screens. */
@Composable
private fun PickedBar(state: AppState) {
    val t = LocalTones.current
    val items = state.selectedItems()
    if (items.isEmpty() || state.scan.status == "running") return
    Surface(color = t.card, shadowElevation = 12.dp, modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(horizontal = 16.dp, vertical = 10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Column(Modifier.weight(1f)) {
                    Text(human(items.sumOf { it.size }) + " selected", fontWeight = FontWeight.Bold, fontSize = 17.sp)
                    Muted(plural(items.size, "item") + (if (items.any { it.tier == 3 }) " · includes things only you can judge" else ""), small = true)
                }
                LinkButton("Clear", { state.selected.clear() }, color = t.muted)
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End), modifier = Modifier.fillMaxWidth()) {
                // Scraps (Safe to clean) hold nothing worth keeping, so only the rest can be moved.
                if (items.any { it.tier != 1 }) SoftButton("Move to a drive", { state.askMove(items.filter { it.tier != 1 }.map { it.request() }) }, iconName = "moveto")
                MainButton("Free up space", { state.askRemove(items.map { it.request() }, fromSuggestions = true) })
            }
        }
    }
}

/** The top of a tab: the ARK mark and the ARK Cleanup wordmark, with the tab's own buttons on the right. */
@Composable
fun BrandBar(state: AppState, actions: @Composable RowScope.() -> Unit = {}) {
    val t = LocalTones.current
    Row(Modifier.fillMaxWidth().heightIn(min = 64.dp).padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        Image(painterResource(R.drawable.ark_mark), contentDescription = null, modifier = Modifier.size(32.dp))
        Spacer(Modifier.width(10.dp))
        Wordmark(Modifier.weight(1f).semantics { heading() })
        actions()
        IconBtn("settings", "Settings", { state.go(Screen.Settings) }, t.muted)
    }
}

/** The ARK Harbour wordmark (brand/README.md): ARK in the accent, the product name in ink, the same on every app. */
@Composable
fun Wordmark(modifier: Modifier = Modifier) {
    val t = LocalTones.current
    val text = buildAnnotatedString {
        withStyle(SpanStyle(color = t.accent, fontWeight = FontWeight.ExtraBold, letterSpacing = 0.04.em)) { append("ARK") }
        append(" ")
        withStyle(SpanStyle(color = t.ink, fontWeight = FontWeight.Bold, letterSpacing = (-0.01).em)) { append("Cleanup") }
    }
    Text(text, style = MaterialTheme.typography.titleLarge, maxLines = 1, modifier = modifier)
}

/** The top of a screen one level down: Back, a title, and the screen's own buttons. */
@Composable
fun TitleBar(state: AppState, title: String, sub: String? = null, actions: @Composable RowScope.() -> Unit = {}) {
    Row(Modifier.fillMaxWidth().heightIn(min = 64.dp).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        IconBtn("back", "Back", { state.back() })
        Column(Modifier.weight(1f).padding(horizontal = 4.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.semantics { heading() })
            if (sub != null) Muted(sub, small = true, maxLines = 1)
        }
        actions()
    }
}
