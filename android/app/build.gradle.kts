import org.jetbrains.kotlin.gradle.dsl.JvmTarget

// AGP 9 compiles Kotlin itself (built-in Kotlin): no org.jetbrains.kotlin.android plugin. The Compose compiler
// plugin's version is the Kotlin version used (it brings that Kotlin Gradle plugin along).
plugins {
    id("com.android.application") version "9.5.3"
    id("org.jetbrains.kotlin.plugin.compose") version "2.5.0"
    id("com.google.devtools.ksp") version "2.3.15"
}

// The number of commits behind this tree: the app's versionCode (see defaultConfig).
val commitCount: Int = runCatching {
    providers.exec {
        commandLine("git", "rev-list", "--count", "HEAD")
        workingDir = rootDir
        isIgnoreExitValue = true
    }.standardOutput.asText.get().trim().toInt()
}.getOrElse {
    logger.warn("versionCode : git introuvable, versionCode = 1 (le telephone accepterait une version plus ancienne par-dessus).")
    1
}

android {
    namespace = "com.akashicrecords"
    compileSdk = 37
    // The build-tools installed on this machine (AGP would otherwise download its own default).
    buildToolsVersion = "36.0.0"

    defaultConfig {
        applicationId = "com.akashicrecords"
        minSdk = 24
        // Kept at 34: 35+ forces edge-to-edge on Android 15+, and the app is not laid out for it (the platform
        // theme draws the system bars; content would slide under them).
        targetSdk = 34

        // yt-dlp ships native Python per ABI: phones (arm64) + emulator (x86_64) only, to keep the APK small.
        ndk { abiFilters += listOf("arm64-v8a", "x86_64") }
        // Rises with every commit (git rev-list --count HEAD): Android then refuses an older APK over a newer one
        // (INSTALL_FAILED_VERSION_DOWNGRADE) instead of letting it open a database too new for it and crash-loop.
        // Without git (a source copy without .git), 1, said in the build output.
        versionCode = commitCount
        versionName = "1.0.$commitCount"
    }

    buildTypes {
        release {
            // R8: removes unused code and optimises the rest (Compose screens open and scroll faster). Names are
            // kept (-dontobfuscate in proguard-rules.pro) so a crash report stays readable.
            isMinifyEnabled = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            // Signed with the same (debug) key as every APK installed so far, so the release build updates
            // the installed app in place and keeps its data. Release is what goes on the phone: a debug
            // build is debuggable, which makes Compose screens several times slower to open.
            signingConfig = signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        isCoreLibraryDesugaringEnabled = true
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    // youtubedl-android runs its bundled Python from extracted .so files.
    packaging {
        jniLibs { useLegacyPackaging = true }
    }
    buildFeatures {
        compose = true
    }
}

kotlin {
    compilerOptions { jvmTarget = JvmTarget.JVM_17 }
}

ksp {
    arg("room.schemaLocation", "$projectDir/schemas")
}

dependencies {
    coreLibraryDesugaring("com.android.tools:desugar_jdk_libs:2.1.5")
    implementation("androidx.core:core-ktx:1.19.1")
    implementation("androidx.activity:activity-compose:1.13.0")
    // 2026.11+ (Compose 1.13) needs compileSdk 37.1; the SDK installed here has 37.0.
    implementation(platform("androidx.compose:compose-bom:2026.09.00"))
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.material3:material3")
    // Calendar reminders (periodic check, survives reboots).
    implementation("androidx.work:work-runtime-ktx:2.12.0")
    // Home-screen widgets (agenda, journal, music).
    implementation("androidx.glance:glance-appwidget:1.2.0")
    implementation("androidx.compose.material:material-icons-core")
    implementation("androidx.media3:media3-exoplayer:1.11.1")
    implementation("androidx.media3:media3-session:1.11.1")
    // Applies the baseline profiles the Compose and AndroidX libraries ship: without it a side-loaded APK runs
    // that code interpreted / just-in-time for a long while, and screens open and scroll slower.
    implementation("androidx.profileinstaller:profileinstaller:1.4.1")
    // yt-dlp + Python + ffmpeg bundled for on-phone downloads (same tool as the desktop downloader).
    implementation("io.github.junkfood02.youtubedl-android:library:0.17.2")
    implementation("io.github.junkfood02.youtubedl-android:ffmpeg:0.17.2")
    implementation("androidx.room:room-runtime:2.8.5")
    implementation("androidx.room:room-ktx:2.8.5")
    ksp("androidx.room:room-compiler:2.8.5")
    // Profile slots: their database is SQLCipher 4 (default settings, raw key), the same engine as the PC's slot
    // database. The default database stays on Android's own SQLite.
    implementation("net.zetetic:sqlcipher-android:4.6.1@aar")
    implementation("androidx.sqlite:sqlite:2.6.2")
    testImplementation("junit:junit:4.13.2")
    // The real org.json for JVM tests (the Android jar only has stubs of it).
    testImplementation("org.json:json:20240303")
    // A real SQLite for JVM tests of the sync engine (SyncEngineCatchUpTest): the same build Room's compiler uses.
    testImplementation("org.xerial:sqlite-jdbc:3.41.2.2")
}
