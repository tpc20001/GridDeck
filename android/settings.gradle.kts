pluginManagement {
    repositories { google(); mavenCentral(); gradlePluginPortal() }
}
dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google(); mavenCentral()
        maven { url = uri("https://maven.mozilla.org/maven2/") }   // Firefox 核心（GeckoView）
    }
}
rootProject.name = "GridDeckAndroid"
include(":app")
