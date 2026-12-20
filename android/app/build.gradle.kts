import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.roborazzi)
}

android {
    // The app's permanent id on phones and in stores: never change it (an update must keep it).
    namespace = "io.github.bagofmayo.ambertune"
    compileSdk {
        // Android 17 QPR2 (API 37.2): the Compose libraries need it. It only changes which APIs the code can use.
        version = release(37) {
            minorApiLevel = 2
        }
    }

    defaultConfig {
        applicationId = "io.github.bagofmayo.ambertune"
        minSdk = 26 // Android 8.0 (2017): nearly every phone in use
        targetSdk = 37 // Android 17
        versionCode = 1
        versionName = "1.0.0"
    }

    // The release signing key lives outside the repo (never in git): the folder in AMBERTUNE_SIGNING, else
    // <home>\Ambertune-signing, holding signing.properties (storeFile, storePassword, keyAlias, keyPassword).
    // Without it the release .apk is built unsigned. Every update must be signed with this same key.
    val signingDir = file(System.getenv("AMBERTUNE_SIGNING") ?: "${System.getProperty("user.home")}/Ambertune-signing")
    val signingFile = File(signingDir, "signing.properties")
    if (signingFile.isFile) {
        val props = Properties().apply { signingFile.inputStream().use { load(it) } }
        signingConfigs {
            create("release") {
                storeFile = File(signingDir, props.getProperty("storeFile"))
                storePassword = props.getProperty("storePassword")
                keyAlias = props.getProperty("keyAlias")
                keyPassword = props.getProperty("keyPassword")
            }
        }
    } else {
        logger.warn("No signing key in $signingDir: the release .apk will be unsigned.")
    }

    buildTypes {
        release {
            signingConfigs.findByName("release")?.let { signingConfig = it }
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
    }

    // The open-source works the app uses and their licences (Settings > Help > Open-source licences), shared with the PC.
    sourceSets {
        getByName("main") {
            assets.directories.add("../../notices")
        }
    }

    testOptions {
        unitTests {
            // Robolectric tests draw the real screens, with the app's own resources (icons, strings, colours).
            isIncludeAndroidResources = true
        }
    }
}

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.core.splashscreen)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.compose.material3)
    implementation(libs.media3.exoplayer) // playing songs (gapless, audio processors for the equalizer)
    implementation(libs.media3.session) // the background service, notification, lock screen and headset buttons
    implementation(libs.camerax.camera2) // scanning the PC's pairing QR code
    implementation(libs.camerax.lifecycle)
    implementation(libs.camerax.view)
    implementation(libs.zxing.core) // reading QR codes (and making them in tests)
    debugImplementation(libs.androidx.compose.ui.tooling)
    debugImplementation(libs.androidx.compose.ui.test.manifest)

    testImplementation(libs.junit)
    testImplementation(libs.robolectric)
    testImplementation(platform(libs.androidx.compose.bom))
    testImplementation(libs.androidx.compose.ui.test.junit4)
    testImplementation(libs.roborazzi)
    testImplementation(libs.roborazzi.compose)
    testImplementation(libs.roborazzi.junit.rule)
}
