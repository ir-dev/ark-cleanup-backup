package co.immanuel.arkcleanup

import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasScrollToNodeAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onFirst
import androidx.compose.ui.test.onLast
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.lifecycle.ViewModelProvider
import androidx.test.core.app.ActivityScenario
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.UiScrollable
import androidx.test.uiautomator.UiSelector
import androidx.test.uiautomator.Until
import co.immanuel.arkcleanup.core.SAMPLE_FILES
import co.immanuel.arkcleanup.ui.AppState
import co.immanuel.arkcleanup.ui.MainActivity
import co.immanuel.arkcleanup.ui.Screen
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.FixMethodOrder
import org.junit.runners.MethodSorters
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File

/**
 * The whole app, driven through its real screens on a device or emulator:
 *
 *     ./gradlew connectedDebugAndroidTest
 *
 * Most tests use the sample files (a pretend phone in ARK Cleanup's private storage), so they change
 * nothing on the device. The last one switches on storage access and works on a folder of its own
 * on shared storage, to prove the same flow on real files. Gradle installs the app fresh for a
 * run; when running by hand a second time, switch storage access off first:
 *     adb shell appops set --uid co.immanuel.arkcleanup.debug MANAGE_EXTERNAL_STORAGE default
 */
@RunWith(AndroidJUnit4::class)
@FixMethodOrder(MethodSorters.NAME_ASCENDING)   // the real-storage test switches storage access on, so it must run last
class FlowTest {
    @get:Rule val ui = createEmptyComposeRule()

    private val app: ArkCleanupApp get() = ApplicationProvider.getApplicationContext()
    private val sample: File get() = File(app.filesDir, "sample")
    private lateinit var scenario: ActivityScenario<MainActivity>
    private val state: AppState get() { var s: AppState? = null; scenario.onActivity { s = ViewModelProvider(it)[AppState::class.java] }; return s!! }

    /** Runs a command as Android's shell user, which may write shared storage whatever ARK Cleanup itself is allowed. */
    private fun shell(cmd: String): String =
        InstrumentationRegistry.getInstrumentation().uiAutomation.executeShellCommand(cmd).use { fd -> String(java.io.FileInputStream(fd.fileDescriptor).readBytes()) }

    /** True in the normal build, and on Android 8-10 in any build; false on Android 11+ in the build without "All files access". */
    private val wholeStorage: Boolean get() = app.storage.canAskAllFiles

    @Before fun fresh() {
        app.getSharedPreferences("arkcleanup", 0).edit().clear().commit()
        app.bin.empty()
        sample.deleteRecursively()
        scenario = ActivityScenario.launch(MainActivity::class.java)
    }

    @After fun close() { scenario.close() }

    // ------------------------------------------------------------------ helpers

    private fun waitFor(text: String, ms: Long = 15000) = ui.waitUntil(ms) { ui.onAllNodesWithText(text, substring = true).fetchSemanticsNodes().isNotEmpty() }
    /**
     * Taps the first thing with this text. Something that exists but sits below (or above) the edge of a
     * list, as the foot of a tall card does on a short screen, is brought into view first: a tap
     * aimed at where it would be lands on nothing.
     */
    private fun tap(text: String) = press(ui.onAllNodesWithText(text, substring = true).onFirst())

    private fun press(node: SemanticsNodeInteraction) {
        try { node.performScrollTo() } catch (e: AssertionError) { /* not inside anything that scrolls: it is on screen already */ }
        node.performClick()
    }
    private fun scrollTo(text: String) = ui.onAllNodes(hasScrollToNodeAction()).onFirst().performScrollToNode(hasText(text, substring = true))

    /** Scrolls to something and taps it. A list can still be settling (a card above it growing), so it tries again if the row moved away. */
    private fun scrollTap(text: String) {
        repeat(6) {
            scrollTo(text)
            ui.waitForIdle()
            val nodes = ui.onAllNodesWithText(text, substring = true)
            if (nodes.fetchSemanticsNodes().isNotEmpty()) {
                try { press(nodes.onFirst()); return } catch (e: AssertionError) { /* it moved between the look and the tap */ }
            }
        }
        throw AssertionError("“$text” never stayed on screen long enough to tap")
    }
    private fun exists(path: String) = File(sample, path).exists()

    private fun checkTheSample() {
        waitFor("Try it with sample files")
        tap("Try it with sample files")
        waitFor("You could free up to")
        assertEquals(SAMPLE_FILES.size, sample.walkTopDown().count { it.isFile })
    }

    // ------------------------------------------------------------------ the Clean flow

    @Test fun firstOpenOffersThreeWaysIn() {
        waitFor("Let's find space on")
        ui.onNodeWithText("Try it with sample files").assertIsEnabled()
        if (wholeStorage) {
            ui.onNodeWithText("Allow storage access").assertIsEnabled()
            ui.onNodeWithText("Choose a folder instead").assertIsEnabled()
            // The list of places sits under the first card; with a tall navigation bar it starts below the screen.
            scrollTo("ARK Cleanup is not allowed in yet")
            ui.onNodeWithText("ARK Cleanup is not allowed in yet").assertExists()
        } else {
            // Built without "All files access": nothing may point at a switch that does not exist.
            ui.onNodeWithText("Choose a folder").assertIsEnabled()
            ui.onAllNodesWithText("Check single files").onFirst().assertIsEnabled()   // offered in the first card and again under the places
            ui.onNodeWithText("Allow storage access").assertDoesNotExist()
            scrollTo("Where ARK Cleanup looks")
            ui.onNodeWithText("Nothing yet").assertExists()
            ui.onNodeWithText("Internal storage").assertDoesNotExist()
            ui.onNodeWithText("Allow").assertDoesNotExist()
        }
    }

    /**
     * The way in that needs no permission: a folder chosen in Android's own picker. ARK Cleanup then
     * works through Android's document access, not plain files, so this is a different code path
     * from every other test here, and the only one in the build without "All files access".
     */
    @Test fun aFolderFromAndroidsPickerIsCheckedAndCleaned() {
        val device = UiDevice.getInstance(InstrumentationRegistry.getInstrumentation())
        val dir = "/sdcard/ArkCleanupPick"
        shell("rm -rf $dir")
        shell("mkdir -p $dir/Download $dir/DCIM/.thumbnails $dir/DCIM/Camera")
        shell("dd if=/dev/urandom of=$dir/Download/old-installer.apk bs=1024 count=60")
        shell("dd if=/dev/urandom of=$dir/DCIM/.thumbnails/1.jpg bs=1024 count=5")
        shell("dd if=/dev/urandom of=$dir/DCIM/Camera/photo.jpg bs=1024 count=80")
        shell("cp $dir/DCIM/Camera/photo.jpg $dir/Download/photo-copy.jpg")
        try {
            waitFor("Let's find space on")
            tap(if (wholeStorage) "Choose a folder instead" else "Choose a folder")
            // Android's picker is another app's screen: find the folder, open it, use it, allow.
            if (device.wait(Until.findObject(By.text("ArkCleanupPick")), 15000) == null) {
                try { UiScrollable(UiSelector().scrollable(true)).scrollTextIntoView("ArkCleanupPick") } catch (e: Exception) { /* not a scrolling list on this Android */ }
            }
            val folder = device.wait(Until.findObject(By.text("ArkCleanupPick")), 15000)
            assertNotNull("the picker does not list the folder", folder)
            folder.click()
            // The picker's button is worded differently by version: "Use this folder" (11+), "Select" (8-9), "Allow access to …" (10).
            val use = device.wait(Until.findObject(By.text(java.util.regex.Pattern.compile("(?i)use this folder|select|allow access to .*"))), 15000)
            assertNotNull("the picker has no button to use the folder", use)
            use.click()
            device.wait(Until.findObject(By.text(java.util.regex.Pattern.compile("(?i)allow"))), 6000)?.click()   // Android 10+ asks once more
            waitFor("Ready to check “ArkCleanupPick”", 20000)
            assertEquals(listOf("ArkCleanupPick"), app.prefs.folders.map { it.name })
            tap("Start checking")
            waitFor("Checked ", 60000)
            val found = state.items
            assertEquals(setOf("installer", "thumb-cache", "duplicate"), found.map { it.category }.toSet())
            assertEquals("ArkCleanupPick/Download/photo-copy.jpg", found.single { it.category == "duplicate" }.path)
            assertTrue("a picked folder is not plain files", found.all { it.folder.file(it.entry) == null || wholeStorage && state.allFiles })
            scenario.onActivity { a -> val s = ViewModelProvider(a)[AppState::class.java]; for (it in found) s.selected.add(it.id) }
            waitFor("3 items")
            tap("Free up space")
            waitFor("Give me a checklist instead")
            ui.onNodeWithText("Move to ARK Cleanup's bin").assertDoesNotExist()   // no bin in a picked folder: the sheet must say the removal is final
            waitFor("This cannot be undone.")
            tap("Yes, free up space")
            waitFor(" freed")
            tap("Done")
            val left = shell("ls -R $dir")
            assertFalse(left, left.contains("old-installer.apk")); assertFalse(left, left.contains("photo-copy.jpg")); assertFalse(left, left.contains(".thumbnails"))
            assertTrue(left, left.contains("photo.jpg"))
            assertTrue(app.bin.entries().isEmpty())
        } finally {
            shell("rm -rf $dir")
        }
    }

    @Test fun cleanAllRemovesOnlyScraps() {
        checkTheSample()
        assertTrue(exists("DCIM/.thumbnails/1700000001.jpg"))
        scrollTap("Clean all of this")
        waitFor("Free up 981 KB?")
        ui.onNodeWithText("Remove now").assertExists()            // scraps skip the bin, so the bin is not offered
        ui.onNodeWithText("Move to ARK Cleanup's bin").assertDoesNotExist()
        tap("Yes, free up space")
        waitFor("981 KB freed")
        tap("Done")
        for (gone in listOf("DCIM/.thumbnails", "Pictures/.thumbnails", "DCIM/Camera/.trashed-1767225600-IMG_20251201_083000.jpg", "DCIM/Camera/.pending-1767225600-VID_20251130.mp4",
            "Download/movie.mkv.crdownload", "Documents/.DS_Store", "Documents/Thumbs.db", "Android/media/com.whatsapp/WhatsApp/Media/.Statuses", "Android/media/com.whatsapp/WhatsApp/.Shared")) {
            assertFalse("$gone should be gone", exists(gone))
        }
        for (kept in listOf("DCIM/Camera/IMG_20260301_101500.jpg", "Documents/notes.txt", "Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14", "Download/setup-game-v2.apk")) {
            assertTrue("$kept must stay", exists(kept))
        }
        assertTrue(app.bin.entries().isEmpty())
        assertTrue("the sample never enters the clean-up history", app.prefs.history.isEmpty())
        scrollTo("You could free up to")            // back to the top: on a short screen the cards pushed it off
        waitFor("You could free up to 3.9 MB")
    }

    @Test fun easyToGetBackGoesToTheBinAndCanBeUndone() {
        checkTheSample()
        scrollTap("Choose what to remove")
        waitFor("Easy to get back")
        tap("Select all")
        waitFor("11 items")
        tap("Free up space")
        waitFor("Free up 1.9 MB?")
        ui.onNodeWithText("Move to ARK Cleanup's bin").assertExists()
        tap("Yes, move to the bin")
        waitFor("moved to the bin")
        for (gone in listOf("Pictures/Instagram/IMG_20260301_101500.jpg", "Download/IMG_20260301_101500 (1).jpg", "Download/setup-game-v2.apk", "Download/holiday-pack.zip",
            "Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-10.1.db.crypt14", "Android/media/org.telegram.messenger/Telegram/Telegram Video/4_5123456791.mp4")) {
            assertFalse("$gone should be in the bin", exists(gone))
        }
        // One copy of each duplicate stays, and so does the backup WhatsApp restores from.
        assertTrue(exists("DCIM/Camera/IMG_20260301_101500.jpg")); assertTrue(exists("DCIM/Camera/IMG_20260301_101622.jpg"))
        assertTrue(exists("Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14"))
        assertEquals(11, app.bin.entries().size)
        // Turning the phone rebuilds the screen. The result, and its Undo, must still be there.
        scenario.recreate()
        waitFor("moved to the bin")
        tap("Undo")
        ui.waitUntil(15000) { app.bin.entries().isEmpty() }
        assertTrue(exists("Download/setup-game-v2.apk")); assertTrue(exists("Pictures/Instagram/IMG_20260301_101500.jpg"))
        assertEquals(SAMPLE_FILES.size, sample.walkTopDown().count { it.isFile })
        waitFor("11 items")   // back in the list, still selected-able
    }

    @Test fun worthALookNeedsATickAndAChecklistRemovesNothing() {
        checkTheSample()
        scrollTap("Have a look")
        waitFor("Worth a look")
        tap("Select all")
        waitFor("includes things only you can judge")
        tap("Free up space")
        waitFor("things only you can judge.")
        ui.onNodeWithText("Yes, move to the bin").assertIsNotEnabled()
        tap("I have looked at them and they can go")
        ui.onNodeWithText("Yes, move to the bin").assertIsEnabled()
        tap("Give me a checklist instead")
        tap("Make the checklist")
        waitFor("Your checklist")
        waitFor("[ ] VID_20250712_184500.mp4")
        tap("Done")
        assertEquals(SAMPLE_FILES.size, sample.walkTopDown().count { it.isFile })
    }

    @Test fun hidingAnItemKeepsItOutOfTheSuggestions() {
        checkTheSample()
        scrollTap("Choose what to remove")
        waitFor("Easy to get back")
        tap("Downloads")                       // open the group
        scrollTo("setup-game-v2.apk")
        ui.onAllNodes(hasScrollToNodeAction()).onFirst().performScrollToNode(hasText("Hide this"))
        tap("Hide this")
        waitFor("Hidden. ARK Cleanup will not suggest it again.")
        assertTrue(app.prefs.keep.any { it.endsWith("setup-game-v2.apk") || it.endsWith(".zip") || it.endsWith(".jpg") })
        assertEquals(1, app.prefs.keep.size)
    }

    // ------------------------------------------------------------------ Manage

    @Test fun manageShowsTheSplitAndRemovesDuplicatesGroupByGroup() {
        checkTheSample()
        tap("Manage")
        waitFor("What takes the space")
        scrollTo("Duplicate copies")
        waitFor("2 groups")
        tap("Duplicate copies")
        waitFor("Remove all extras")
        tap("Remove all extras")
        waitFor("Remove 3 items?")
        tap("Yes, move to the bin")
        waitFor("moved to the bin")
        tap("Done")
        waitFor("No two files here are byte for byte the same.")
        assertEquals(3, app.bin.entries().size)
        assertTrue(exists("DCIM/Camera/IMG_20260301_101500.jpg"))
        assertFalse(exists("Download/IMG_20260301_101500 (1).jpg"))
        // The bin screen puts one back and empties the rest.
        scenario.onActivity { ViewModelProvider(it)[AppState::class.java].go(Screen.BinView) }
        waitFor("goes for good in")
        ui.onAllNodesWithText("Put back").onFirst().performClick()
        waitFor("Put back:")
        ui.waitUntil(10000) { app.bin.entries().size == 2 }
        tap("Empty the bin")
        waitFor("Empty the bin?")
        ui.onAllNodesWithText("Empty the bin").onLast().performClick()   // the dialog's own button
        ui.waitUntil(10000) { app.bin.entries().isEmpty() }
        waitFor("The bin is empty.")
    }

    @Test fun duplicateFilesOpenFromTheCleanTabAndFilterByKind() {
        checkTheSample()
        scrollTo("Copies and look-alikes")
        waitFor("2 files saved more than once · 3 extra copies")
        scrollTap("Review duplicates")
        waitFor("Duplicate copies")
        waitFor("2 groups")
        tap("Videos")
        waitFor("Nothing matches.")
        tap("Pictures")
        waitFor("Remove the other 2 copies")
        ui.onNode(hasText("Search file names or folders…")).performTextInput("WhatsApp")
        waitFor("1 group shown · one copy of each stays")
        tap("Remove all extras")
        waitFor("Remove 1 item?")
        tap("Yes, move to the bin")
        waitFor("moved to the bin")
        tap("Done")
        assertFalse(exists("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Documents/IMG_20260301_101622.jpg"))
        assertTrue("the copy that stays", exists("DCIM/Camera/IMG_20260301_101622.jpg"))
        assertTrue("a group the search left out is not touched", exists("Pictures/Instagram/IMG_20260301_101500.jpg"))
    }

    @Test fun similarPhotosAreGroupedAtTheChosenVariationAndOneAlwaysStays() {
        checkTheSample()
        scrollTo("Copies and look-alikes")
        waitFor("17 photos")
        scrollTap("Find similar photos")
        waitFor("photos compared", 30000)
        ui.waitUntil(10000) { state.simGroups.isNotEmpty() }
        val found = state.simGroups.map { g -> g.members.map { it.photo.name } }
        val shown = state.simGroups.map { g -> g.members.map { it.photo.name + " " + it.pct + "%" } }
        assertEquals("the burst and the two shots of 1 March: $shown", listOf(
            listOf("IMG_20250101_120000_BURST001_COVER.jpg", "IMG_20250101_120000_BURST002.jpg", "IMG_20250101_120000_BURST003.jpg"),
            listOf("IMG_20260301_101500.jpg", "IMG_20260301_101622.jpg")), found.sortedBy { it.size }.reversed())
        assertEquals("the burst's cover is its best shot", "IMG_20250101_120000_BURST001_COVER.jpg", found.first { it.size == 3 }[0])
        tap("Select the other 2")
        waitFor("2 photos · best shots stay")
        // The best shot cannot join them: one photo of each group always stays.
        press(ui.onNodeWithContentDescription("Remove IMG_20250101_120000_BURST001_COVER.jpg"))
        waitFor("One photo of each group always stays")
        assertEquals(2, state.simPicked.size)
        ui.onAllNodesWithText("Remove").onLast().performClick()
        waitFor("Remove 2 items?")
        waitFor("are look-alikes of a photo that stays")
        ui.onNodeWithText("Yes, move to the bin").assertIsNotEnabled()
        tap("I have looked at them and they can go")
        tap("Yes, move to the bin")
        waitFor("moved to the bin")
        tap("Done")
        assertFalse(exists("DCIM/Camera/IMG_20250101_120000_BURST002.jpg")); assertFalse(exists("DCIM/Camera/IMG_20250101_120000_BURST003.jpg"))
        assertTrue("the best shot stays", exists("DCIM/Camera/IMG_20250101_120000_BURST001_COVER.jpg"))
        assertEquals(2, app.bin.entries().size)
        ui.waitUntil(10000) { state.simGroups.size == 1 }
        // The slider groups again from what was already drawn, and is remembered.
        ui.onNodeWithContentDescription("How alike the photos of a group must be").performSemanticsAction(SemanticsActions.SetProgress) { it(30f) }
        waitFor("Up to 30% different")
        ui.waitUntil(5000) { app.prefs.similarPct == 30 }
        assertTrue(state.simGroups.all { g -> g.members.all { it.pct <= 30 } })
    }

    @Test fun findFilesFiltersAndTheBrowserRemovesByHand() {
        checkTheSample()
        tap("Manage")
        scrollTap("Find files")
        waitFor("40 files")   // 49 sample files, 9 of them inside folders taken whole
        ui.onNode(hasText("Search by name or folder…")).performTextInput("beach")
        waitFor("1 file ·")
        waitFor("beach.jpg")
        // Back to Manage, then the file browser.
        scenario.onActivity { ViewModelProvider(it)[AppState::class.java].back() }
        scrollTap("Browse Sample phone")
        waitFor("Documents")
        tap("Documents")
        waitFor("notes.txt")
        ui.onNodeWithText("notes.txt").performTouchInput { longClick() }
        waitFor("1 item selected")
        tap("Remove")
        waitFor("Remove 1 item?")
        tap("Yes, move to the bin")
        waitFor("moved to the bin")
        tap("Done")
        assertFalse(exists("Documents/notes.txt"))
        assertEquals("notes.txt", app.bin.entries().single().name)
    }

    // ------------------------------------------------------------------ the other tabs

    @Test fun careAccessAndSettingsOpen() {
        waitFor("Let's find space on")
        tap("Care")
        waitFor("Care for the phone itself")
        ui.onNodeWithText("Speaker clean").assertExists()
        scrollTo("Device check-up")
        scrollTo("Fingerprint or face unlock")
        tap("Access")
        waitFor("What ARK Cleanup may use")
        waitFor("allowed or ready")
        scrollTo(if (wholeStorage) "Files and storage" else "Folders you choose")
        if (!wholeStorage) ui.onNodeWithText("Files and storage").assertDoesNotExist()
        scrollTo("Location (GPS)")
        ui.onNodeWithContentDescription("Settings").performClick()
        waitFor("What counts as clutter")
        scrollTap("Colours")
        tap("Dark")
        ui.waitUntil(5000) { app.prefs.theme == "dark" }
        scrollTap("About ARK Cleanup and your privacy")
        waitFor("ARK Cleanup does not go online")
    }

    @Test fun everyHardwareTestOpensAndCloses() {
        // Granted up front, so the tests themselves run instead of Android's permission questions.
        for (p in listOf("RECORD_AUDIO", "CAMERA", "ACCESS_FINE_LOCATION", "ACCESS_COARSE_LOCATION", "READ_CONTACTS", "BLUETOOTH_SCAN")) shell("pm grant " + app.packageName + " android.permission." + p)
        waitFor("Let's find space on")
        tap("Care")
        waitFor("Care for the phone itself")
        tap("Start")                                   // speaker clean
        waitFor("The tone is loud on purpose")
        ui.onAllNodesWithText("Start").onLast().performClick()   // the sheet's own button, not the one behind it
        waitFor("Stop"); Thread.sleep(1200); tap("Stop"); tap("Close")
        scrollTap("Check my contacts")
        waitFor("ARK Cleanup has not kept any of them"); tap("Done")
        // Opens one test, waits until its sheet shows one of the texts only that sheet has, then closes it again.
        fun test(title: String, sheetTexts: List<String>, closeWith: List<String>) {
            fun onSheet() = sheetTexts.any { ui.onAllNodesWithText(it, substring = true).fetchSemanticsNodes().isNotEmpty() }
            scrollTo(title)
            ui.onNodeWithContentDescription("Test: $title").performClick()
            ui.waitUntil(20000) { onSheet() }
            Thread.sleep(1500)                         // let the hardware actually start
            ui.waitForIdle()
            val close = closeWith.first { ui.onAllNodesWithText(it).fetchSemanticsNodes().isNotEmpty() }
            ui.onAllNodesWithText(close).onLast().performClick()
            ui.waitUntil(10000) { !onSheet() }
        }
        test("Microphone", listOf("Speak, or tap the phone"), listOf("Close"))
        test("Cameras and torch", listOf("Wipe the lens", "did not answer", "could not be opened"), listOf("Close"))
        test("Location (GPS)", listOf("Finding where you are", "Location works", "No position"), listOf("Cancel", "Done"))
        test("Motion sensors, compass and light", listOf("one of the tilt numbers reads about 9.8"), listOf("Done"))
        if (android.os.Build.VERSION.SDK_INT >= 31) test("Bluetooth", listOf("ARK Cleanup only listens for the names", "Bluetooth is switched off"), listOf("Stop", "Done"))
        scrollTo("NFC")
        if (ui.onAllNodes(hasContentDescription("Test: NFC")).fetchSemanticsNodes().isNotEmpty()) {
            ui.onNodeWithContentDescription("Test: NFC").performClick()
            ui.waitUntil(10000) { ui.onAllNodesWithText("NFC", substring = true).fetchSemanticsNodes().size >= 2 }
            Thread.sleep(500)
            ui.onAllNodesWithText("Close").onFirst().performClick()
        }
        scrollTo("Touch screen")
        ui.onNodeWithContentDescription("Test: Touch screen").performClick()
        waitFor("areas felt your finger")
        tap("Finish")
        ui.waitUntil(5000) { ui.onAllNodesWithText("areas felt your finger", substring = true).fetchSemanticsNodes().isEmpty() }
        ui.onNodeWithContentDescription("Test: Touch screen").assertExists()   // back on the check-up list
    }

    /** tools/permissions.txt, in Kotlin: the same list, each with the last API level that keeps it (null: all). */
    private val listedPermissions: List<Pair<String, Int?>> = listOf(
        "android.permission.INTERNET" to null, "android.permission.RUN_USER_INITIATED_JOBS" to null,
        "android.permission.ACCESS_WIFI_STATE" to 30,
        "android.permission.MANAGE_EXTERNAL_STORAGE" to null,
        "android.permission.READ_EXTERNAL_STORAGE" to 29, "android.permission.WRITE_EXTERNAL_STORAGE" to 29,
        "android.permission.PACKAGE_USAGE_STATS" to null, "android.permission.REQUEST_DELETE_PACKAGES" to null,
        "android.permission.POST_NOTIFICATIONS" to null,
        "android.permission.VIBRATE" to null, "android.permission.RECORD_AUDIO" to null, "android.permission.CAMERA" to null,
        "android.permission.READ_CONTACTS" to null, "android.permission.ACCESS_COARSE_LOCATION" to null,
        "android.permission.ACCESS_FINE_LOCATION" to null, "android.permission.BLUETOOTH" to 30,
        "android.permission.BLUETOOTH_SCAN" to null, "android.permission.NFC" to null,
        "android.permission.ACCESS_NETWORK_STATE" to null, "android.permission.USE_BIOMETRIC" to null,
        "android.permission.WAKE_LOCK" to null, "android.permission.RECEIVE_BOOT_COMPLETED" to null,
        "{package}.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION" to null,
    )

    @Test fun theAppAsksForExactlyTheListedPermissions() {
        val info = app.packageManager.getPackageInfo(app.packageName, android.content.pm.PackageManager.GET_PERMISSIONS)
        val asked = info.requestedPermissions?.toSortedSet() ?: sortedSetOf()
        val manage = android.Manifest.permission.MANAGE_EXTERNAL_STORAGE
        val want = listedPermissions.filter { (_, top) -> top == null || android.os.Build.VERSION.SDK_INT <= top }
            .map { it.first.replace("{package}", app.packageName) }
            .filter { it != manage || BuildConfig.ALL_FILES_ACCESS }.toSortedSet()
        assertEquals(want, asked)
        // The build option and the manifest must agree: the screens trust the option.
        assertEquals(BuildConfig.ALL_FILES_ACCESS, asked.contains(manage))
    }

    // ------------------------------------------------------------------ real shared storage

    @Test fun zz_realStorageIsCheckedBinnedAndRestored() {
        assumeTrue("this build cannot be given the whole storage on this Android", wholeStorage)
        scenario.close()
        // Android 11+: the "All files access" switch. Android 8-10: the classic storage permission.
        if (android.os.Build.VERSION.SDK_INT >= 30) shell("appops set --uid " + app.packageName + " MANAGE_EXTERNAL_STORAGE allow")
        else for (p in listOf("READ_EXTERNAL_STORAGE", "WRITE_EXTERNAL_STORAGE")) shell("pm grant " + app.packageName + " android.permission." + p)
        val root = File(android.os.Environment.getExternalStorageDirectory(), "ArkCleanupE2E")
        // Android takes a moment to act on the switch; wait until shared storage really is writable.
        val until = System.currentTimeMillis() + 20000
        while (System.currentTimeMillis() < until) {
            root.deleteRecursively()
            if (app.storage.hasAllFiles() && root.mkdirs()) break
            Thread.sleep(250)
        }
        assertTrue("storage access did not take effect", root.isDirectory)
        fun write(path: String, seed: Int, bytes: Int, ageDays: Int = 3) = File(root, path).apply {
            parentFile!!.mkdirs(); writeBytes(co.immanuel.arkcleanup.core.sampleBytes(seed, bytes)); setLastModified(System.currentTimeMillis() - ageDays * 86400000L)
        }
        try {
            val apk = write("Download/old-installer.apk", 1, 60_000)
            write("DCIM/.thumbnails/1.jpg", 2, 5_000)
            val keepCopy = write("DCIM/Camera/photo.jpg", 3, 80_000)
            val extraCopy = write("Download/photo (1).jpg", 3, 80_000)
            scenario = ActivityScenario.launch(MainActivity::class.java)
            waitFor("Ready to check")
            assertTrue(state.allFiles)
            tap("Start checking")
            waitFor("Checked ", 120000)
            val mine = state.items.filter { it.path.contains("/ArkCleanupE2E/") }
            assertEquals(setOf("installer", "thumb-cache", "duplicate"), mine.map { it.category }.toSet())
            assertEquals("Internal storage/ArkCleanupE2E/Download/photo (1).jpg", mine.single { it.category == "duplicate" }.path)
            // Other apps' private folders were not walked.
            assertTrue(state.result!!.files.none { it.path.startsWith("Internal storage/Android/data/") || it.path.startsWith("Internal storage/Android/obb/") })

            scenario.onActivity { a -> val s = ViewModelProvider(a)[AppState::class.java]; for (it in mine) s.selected.add(it.id) }
            waitFor("3 items")
            tap("Free up space")
            waitFor("Move to ARK Cleanup's bin")
            tap("Yes, move to the bin")
            waitFor("in the bin")
            assertFalse(apk.exists()); assertFalse(extraCopy.exists()); assertFalse(File(root, "DCIM/.thumbnails").exists())
            assertTrue(keepCopy.exists())
            val binned = app.bin.entries()
            assertEquals(setOf("old-installer.apk", "photo (1).jpg"), binned.map { it.name }.toSet())   // the previews were scraps: gone for good
            for (e in binned) assertTrue("the bin sits in ARK Cleanup's own folder on shared storage", e.stored.contains("/Android/media/" + app.packageName + "/.bin/"))
            tap("Undo")
            ui.waitUntil(15000) { app.bin.entries().isEmpty() }
            assertTrue(apk.exists()); assertTrue(extraCopy.exists())
            assertNotNull(state.result)
        } finally {
            root.deleteRecursively()
            app.bin.empty()
        }
    }
}
