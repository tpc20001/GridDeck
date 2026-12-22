plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

// 版本號看 android/version.txt；外殼代號看 android/shell.txt（原生程式有改才加 1，網頁套件會檢查）
val ver = rootProject.file("version.txt").readText().trim()
val shellLevel = rootProject.file("shell.txt").readText().trim().toInt()
val vp = ver.split(".").map { it.toInt() }
val ksFile: String? = System.getenv("KS_FILE")

android {
    namespace = "com.tpc.griddeck"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.tpc.griddeck"
        minSdk = 26
        targetSdk = 35
        versionCode = vp[0] * 10000 + vp[1] * 100 + vp[2]
        versionName = ver
        buildConfigField("int", "SHELL", shellLevel.toString())
        // 平板都是 64 位元 ARM；只放這一種，APK 才不會太大
        // 模擬器測試用 GD_ABI=x86_64
        ndk { abiFilters += listOf(System.getenv("GD_ABI") ?: "arm64-v8a") }
    }

    buildFeatures { buildConfig = true }

    signingConfigs {
        create("release") {
            if (ksFile != null) {
                storeFile = file(ksFile)
                storePassword = System.getenv("KS_PASS")
                keyAlias = "griddeck"
                keyPassword = System.getenv("KS_PASS")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = if (ksFile != null) signingConfigs.getByName("release") else signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
    lint { checkReleaseBuilds = false; abortOnError = false }
    // Firefox 核心的 .so 壓縮放進 APK，下載檔小很多
    packaging { jniLibs { useLegacyPackaging = true } }
}

dependencies {
    implementation("androidx.core:core-ktx:1.13.1")
    implementation("androidx.webkit:webkit:1.12.1")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.8.1")
    implementation("org.mozilla.geckoview:geckoview:140.0.20250707120347")
}
