import java.util.Properties
import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
    alias(libs.plugins.kotlin.compose)
}

// Signing for the Play upload. The key and its passwords stay outside this repository; the build finds
// them, first match wins, through
//   1. the environment variable ARK_CLEANUP_SIGNING or else the Gradle property arkCleanupSigning
//      (in ~/.gradle/gradle.properties): the path of a properties file kept next to the key;
//   2. keystore.properties in this folder (git refuses it);
//   3. ARK_CLEANUP_STORE_FILE, _STORE_PASSWORD, _KEY_ALIAS and _KEY_PASSWORD (the build server).
// A relative storeFile in a properties file is read from that file's folder. With none of these the
// release build is left unsigned; with -PrequireSigning (tools/release.sh) the build stops instead.
// See RELEASE.md, "Before the first upload".
val requireSigning = project.hasProperty("requireSigning")
val signingFile: File? =
    listOf(System.getenv("ARK_CLEANUP_SIGNING"), providers.gradleProperty("arkCleanupSigning").orNull)
        .firstOrNull { !it.isNullOrBlank() }?.trim()
        ?.let { rootProject.file(it.replaceFirst(Regex("^~(?=/|$)"), System.getProperty("user.home"))) }
        ?: rootProject.file("keystore.properties").takeIf { it.exists() }
if (signingFile != null && !signingFile.isFile) {
    val problem = "The signing file $signingFile (ARK_CLEANUP_SIGNING / arkCleanupSigning) is not there. " +
        "Is the folder moved, or not yet downloaded by OneDrive?"
    if (requireSigning) throw GradleException(problem)
    logger.warn("w: $problem The release build is left unsigned.")
}
val signingProps = Properties().apply {
    if (signingFile?.isFile == true) signingFile.inputStream().use { load(it) }
}
fun signing(name: String): String? {
    val env = "ARK_CLEANUP_" + name.replace(Regex("([A-Z])"), "_$1").uppercase()
    return (signingProps.getProperty(name) ?: System.getenv(env))?.takeIf { it.isNotBlank() }
}
val uploadKey: File? = signingProps.getProperty("storeFile")?.takeIf { it.isNotBlank() }
    ?.let { File(it).takeIf(File::isAbsolute) ?: File(signingFile!!.parentFile, it) }
    ?: signing("storeFile")?.let { rootProject.file(it) }
if (requireSigning && uploadKey == null) {
    throw GradleException("No signing set up: no arkCleanupSigning, no keystore.properties here, " +
        "no ARK_CLEANUP_STORE_FILE. See RELEASE.md, \"Before the first upload\".")
}

// Cloud folders (store/cloud-setup.md): the ids of ARK Cleanup's own registrations with Microsoft and Dropbox, from
// the Gradle properties arkOneDriveClientId and arkDropboxAppKey (~/.gradle/gradle.properties, or -P on the command
// line). They are not secrets (a phone app cannot keep one; the sign-in uses PKCE), but they are the owner's to set,
// so none is written in this repository. A cloud without an id is simply not offered in the app.
fun cloudId(name: String): String {
    val v = (providers.gradleProperty(name).orNull ?: "").trim()
    if (!Regex("[A-Za-z0-9-]{0,64}").matches(v)) throw GradleException("$name must be letters, digits and dashes only")
    return v
}
val oneDriveClientId = cloudId("arkOneDriveClientId")
val dropboxAppKey = cloudId("arkDropboxAppKey")

android {
    namespace = "co.immanuel.arkcleanup"
    compileSdk = 36

    defaultConfig {
        applicationId = "co.immanuel.arkcleanup"
        minSdk = 26
        targetSdk = 36
        // A release raises versionName (and the "What's new" text in store/) by hand. versionCode is set by the
        // release workflow through ARK_CLEANUP_VERSION_CODE, made from the release tag (v2026.12.1 -> 26120199), so
        // every bundle Google Play gets is higher than the last; a build without it keeps this one. RELEASE.md.
        versionCode = 1
        versionName = "1.0.0"
        providers.environmentVariable("ARK_CLEANUP_VERSION_CODE").orNull?.trim()?.takeIf { it.isNotEmpty() }?.let {
            versionCode = it.toIntOrNull()?.takeIf { code -> code in 1..2_100_000_000 }
                ?: throw GradleException("ARK_CLEANUP_VERSION_CODE must be a whole number from 1 to 2100000000, not '$it'")
        }
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        // Where the privacy policy lives on the web: the page ships with the web app (pwa-app/app/privacy.html).
        buildConfigField("String", "PRIVACY_URL", "\"https://ark-cleanup-android.immanuel.co/privacy.html\"")
        buildConfigField("String", "ONEDRIVE_CLIENT_ID", "\"$oneDriveClientId\"")
        buildConfigField("String", "DROPBOX_APP_KEY", "\"$dropboxAppKey\"")
        // False in the build without the "All files access" permission (-PwithoutAllFiles, see below).
        buildConfigField("boolean", "ALL_FILES_ACCESS", (!project.hasProperty("withoutAllFiles")).toString())
    }

    signingConfigs {
        create("upload") {
            storeFile = uploadKey
            storePassword = signing("storePassword")
            keyAlias = signing("keyAlias")
            keyPassword = signing("keyPassword")
        }
    }

    buildTypes {
        debug {
            applicationIdSuffix = ".debug"
            versionNameSuffix = "-debug"
        }
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            signingConfig = if (uploadKey != null) signingConfigs.getByName("upload") else null
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
    androidResources {
        localeFilters += listOf("en")
    }
    packaging {
        resources.excludes += setOf("/META-INF/{AL2.0,LGPL2.1}", "/META-INF/*.version", "DebugProbesKt.bin",
            // Move to a drive: smbj would register an smb:// file system and Bouncy Castle a JCE provider; the app
            // uses neither (it calls both libraries directly), so their service files stay out and R8 drops the code.
            "/META-INF/services/java.nio.file.spi.FileSystemProvider", "/META-INF/services/java.security.Provider",
            "/META-INF/versions/*/OSGI-INF/MANIFEST.MF",
            // Data files R8 cannot shrink away: Bouncy Castle's post-quantum tables and certificate-path messages (1.2 MB;
            // smbj uses neither) and a fuzzer test case Commons Net ships by mistake.
            "/org/bouncycastle/**/*.properties", "/org/apache/commons/net/fuzzer/**")
    }
    lint {
        abortOnError = true
        checkReleaseBuilds = true
        warningsAsErrors = true
        // Tool and library versions are raised on purpose, one tested step at a time (RELEASE.md), not whenever a newer one appears.
        // OldTargetApi likewise: the move to API 37 is its own tested step (AndroidManifest.xml, TODO(target 37)).
        disable += setOf("AndroidGradlePluginVersion", "GradleDependency", "NewerVersionAvailable", "OldTargetApi")
    }
}

// The same app without the "All files access" permission, for the case that Google Play refuses it:
//     ./gradlew bundleRelease -PwithoutAllFiles        (or tools/release.sh --without-all-files)
// On Android 11+ that build reaches files only through folders and files the person picks; the screens
// then leave out the "Allow storage access" route. Android 8-10 keep the classic storage permission.
if (project.hasProperty("withoutAllFiles")) {
    android.sourceSets.getByName("debug").manifest.srcFile("src/withoutAllFiles/AndroidManifest.xml")
    android.sourceSets.getByName("release").manifest.srcFile("src/withoutAllFiles/AndroidManifest.xml")
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
    }
}

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.work.runtime)
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.androidx.exifinterface)
    implementation(libs.smbj)
    implementation(libs.dcerpc)
    implementation(libs.commons.net)
    implementation(platform(libs.compose.bom))
    implementation(libs.compose.ui)
    implementation(libs.compose.ui.graphics)
    implementation(libs.compose.ui.tooling.preview)
    implementation(libs.compose.foundation)
    implementation(libs.compose.material3)
    debugImplementation(libs.compose.ui.tooling)
    debugImplementation(libs.compose.ui.test.manifest)

    testImplementation(libs.junit)
    testImplementation(libs.json)

    androidTestImplementation(platform(libs.compose.bom))
    androidTestImplementation(libs.compose.ui.test.junit4)
    androidTestImplementation(libs.androidx.test.junit)
    androidTestImplementation(libs.androidx.test.runner)
    androidTestImplementation(libs.androidx.test.espresso)
    androidTestImplementation(libs.androidx.test.uiautomator)
}
