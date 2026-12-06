package co.immanuel.arkcleanup

import android.graphics.Bitmap
import androidx.compose.ui.test.hasScrollToNodeAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onFirst
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import androidx.lifecycle.ViewModelProvider
import androidx.test.core.app.ActivityScenario
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import co.immanuel.arkcleanup.ui.AppState
import co.immanuel.arkcleanup.ui.MainActivity
import co.immanuel.arkcleanup.ui.Screen
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File

/**
 * Takes a picture of every screen, for looking them over and for the store listing. Skipped in a
 * normal test run; tools/screenshots.sh runs it and copies the pictures out of the device.
 */
@RunWith(AndroidJUnit4::class)
class Screenshots {
    @get:Rule val ui = createEmptyComposeRule()
    private val app: ArkCleanupApp get() = ApplicationProvider.getApplicationContext()
    private lateinit var scenario: ActivityScenario<MainActivity>
    private lateinit var out: File

    private fun state(block: (AppState) -> Unit) = scenario.onActivity { block(ViewModelProvider(it)[AppState::class.java]) }
    private fun waitFor(text: String, ms: Long = 20000) = ui.waitUntil(ms) { ui.onAllNodesWithText(text, substring = true).fetchSemanticsNodes().isNotEmpty() }
    private fun tap(text: String) = ui.onAllNodesWithText(text, substring = true).onFirst().performClick()
    private fun scrollTo(text: String) = ui.onAllNodes(hasScrollToNodeAction()).onFirst().performScrollToNode(hasText(text, substring = true))

    private fun shot(name: String) {
        ui.waitForIdle()
        Thread.sleep(700)   // thumbnails and the ring's sweep
        val bmp = InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot()
        File(out, "$name.png").outputStream().use { bmp.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }

    private fun walk(prefix: String) {
        waitFor("Let's find space on")
        shot("$prefix-01-start")
        tap("Try it with sample files")
        waitFor("You could free up to")
        shot("$prefix-02-result")
        scrollTo("Have a look")
        shot("$prefix-03-cards")
        scrollTo("Choose what to remove"); ui.waitForIdle(); scrollTo("Choose what to remove"); tap("Choose what to remove")
        waitFor("Easy to get back")
        tap("Downloads")
        shot("$prefix-04-list")
        tap("Select all")
        tap("Free up space")
        waitFor("Move to ARK Cleanup's bin")
        shot("$prefix-05-confirm")
        tap("Yes, move to the bin")
        waitFor("moved to the bin")
        shot("$prefix-06-done")
        tap("Done")
        state { it.tab(Screen.Manage) }
        waitFor("What takes the space")
        shot("$prefix-07-manage")
        scrollTo("Biggest folders")
        shot("$prefix-08-manage-tools")
        state { it.go(Screen.Browse("sample", listOf("DCIM", "Camera"))) }
        waitFor("IMG_20260301_101500.jpg")
        shot("$prefix-09-browser")
        state { it.back(); it.go(Screen.Find("all")) }
        waitFor("Search by name or folder")
        shot("$prefix-10-find")
        state { it.back(); it.go(Screen.BinView) }
        waitFor("goes for good in")
        shot("$prefix-11-bin")
        state { it.back(); it.go(Screen.Apps) }
        waitFor("Built-in apps")
        ui.waitUntil(20000) { ui.onAllNodesWithText("Reading the app list…").fetchSemanticsNodes().isEmpty() }
        shot("$prefix-12-apps")
        state { it.tab(Screen.Care) }
        waitFor("Care for the phone itself")
        shot("$prefix-13-care")
        scrollTo("Storage")
        shot("$prefix-14-checkup")
        state { it.tab(Screen.Access) }
        waitFor("allowed or ready")
        shot("$prefix-15-access")
        state { it.go(Screen.Settings) }
        waitFor("What counts as clutter")
        shot("$prefix-16-settings")
        state { it.back(); it.go(Screen.About) }
        waitFor("Your privacy")
        shot("$prefix-17-about")
        // Undo the one removal, so the duplicates screen has something to show.
        for (e in app.bin.entries()) app.bin.restore(e.id)
        state { it.tab(Screen.Clean); it.startScan() }
        waitFor("You could free up to")
        state { it.go(Screen.Duplicates) }
        waitFor("Remove all extras")
        shot("$prefix-18-duplicates")
        state { it.back() }
        scrollTo("Find similar photos")
        shot("$prefix-19-copies")
        state { it.go(Screen.Similar) }
        waitFor("photos compared", 30000)
        shot("$prefix-20-similar")
        scrollTo("Select the other 2")
        shot("$prefix-21-similar-groups")
    }

    @Test fun everyScreen() {
        assumeTrue("run with -e shots 1", InstrumentationRegistry.getArguments().getString("shots") == "1")
        out = File(app.getExternalFilesDir(null), "shots").apply { deleteRecursively(); mkdirs() }
        for (theme in listOf("light", "dark")) {
            app.getSharedPreferences("arkcleanup", 0).edit().clear().putString("theme", theme).commit()
            app.bin.empty()
            File(app.filesDir, "sample").deleteRecursively()
            scenario = ActivityScenario.launch(MainActivity::class.java)
            try { walk(theme) } finally { scenario.close() }
        }
    }
}
