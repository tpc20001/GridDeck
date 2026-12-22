package com.tpc.griddeck

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.util.zip.ZipInputStream
import kotlin.concurrent.thread

/**
 * 線上更新（從 GitHub Releases，標籤 android-v 開頭）。
 * - 網頁套件（介面＋邏輯）：下載 web-版本.zip，解壓縮就換好，不用重裝 App（熱更新）。
 * - 外殼（原生）：只有新版需要更新的外殼代號（minShell）比現在大時，才請你下載新的 APK。
 */
object Updater {
    const val REPO = "tpc20001/GridDeck"

    fun cmp(a: String, b: String): Int {
        val x = a.split(".").map { it.toIntOrNull() ?: 0 }
        val y = b.split(".").map { it.toIntOrNull() ?: 0 }
        for (i in 0 until maxOf(x.size, y.size)) {
            val d = x.getOrElse(i) { 0 } - y.getOrElse(i) { 0 }
            if (d != 0) return d
        }
        return 0
    }

    private fun webDir(ctx: Context) = File(ctx.filesDir, "web")

    /** 下載下來的網頁套件可以用嗎：外殼夠新、而且版本不比 APK 裡附的舊 */
    private fun downloadedOk(ctx: Context): JSONObject? {
        return try {
            val m = File(webDir(ctx), "manifest.json")
            if (!m.exists() || !File(webDir(ctx), "index.html").exists()) return null
            val j = JSONObject(m.readText())
            if (j.optInt("minShell", 0) > BuildConfig.SHELL) return null
            if (cmp(j.optString("version", "0"), BuildConfig.VERSION_NAME) < 0) return null
            j
        } catch (_: Exception) { null }
    }

    fun controlUrl(ctx: Context): String =
        if (downloadedOk(ctx) != null) "file://" + File(webDir(ctx), "index.html").absolutePath
        else "file:///android_asset/web/index.html"

    fun webVersion(ctx: Context): String = downloadedOk(ctx)?.optString("version") ?: BuildConfig.VERSION_NAME

    private fun get(url: String): String {
        val c = URL(url).openConnection() as HttpURLConnection
        c.setRequestProperty("User-Agent", "GridDeck-Android")
        c.setRequestProperty("Accept", "application/vnd.github+json")
        c.connectTimeout = 15000; c.readTimeout = 20000
        return c.inputStream.bufferedReader().use { it.readText() }
    }

    fun check(cb: (JSONObject) -> Unit) = thread {
        try {
            val arr = JSONArray(get("https://api.github.com/repos/$REPO/releases?per_page=30"))
            var best: JSONObject? = null; var bestV = "0"
            for (i in 0 until arr.length()) {
                val r = arr.getJSONObject(i)
                val tag = r.optString("tag_name")
                if (r.optBoolean("draft") || !tag.startsWith("android-v")) continue
                val v = tag.removePrefix("android-v")
                if (best == null || cmp(v, bestV) > 0) { best = r; bestV = v }
            }
            if (best == null) { cb(JSONObject().put("ok", false).put("msg", "GitHub 上還沒有平板版的發布")); return@thread }
            var web = ""; var apk = ""
            val assets = best.optJSONArray("assets") ?: JSONArray()
            for (i in 0 until assets.length()) {
                val a = assets.getJSONObject(i); val n = a.optString("name")
                if (n.startsWith("web-") && n.endsWith(".zip")) web = a.optString("browser_download_url")
                if (n.endsWith(".apk")) apk = a.optString("browser_download_url")
            }
            val minShell = Regex("minShell=(\\d+)").find(best.optString("body"))?.groupValues?.get(1)?.toIntOrNull() ?: 0
            cb(JSONObject().put("ok", true).put("version", bestV).put("web", web).put("apk", apk)
                .put("minShell", minShell).put("needApk", minShell > BuildConfig.SHELL)
                .put("current", webVersion(App.ctx)).put("shell", BuildConfig.SHELL)
                .put("newer", cmp(bestV, webVersion(App.ctx)) > 0).put("page", best.optString("html_url")))
        } catch (e: Exception) {
            cb(JSONObject().put("ok", false).put("msg", "檢查更新失敗：${e.message}"))
        }
    }

    fun installWeb(ctx: Context, url: String, cb: (Boolean, String) -> Unit) = thread {
        val tmp = File(ctx.cacheDir, "web_new")
        try {
            tmp.deleteRecursively(); tmp.mkdirs()
            val c = URL(url).openConnection() as HttpURLConnection
            c.setRequestProperty("User-Agent", "GridDeck-Android")
            c.instanceFollowRedirects = true
            c.connectTimeout = 15000; c.readTimeout = 60000
            ZipInputStream(c.inputStream).use { zin ->
                val base = tmp.canonicalPath + File.separator
                while (true) {
                    val e = zin.nextEntry ?: break
                    val out = File(tmp, e.name)
                    if (!out.canonicalPath.startsWith(base)) continue   // 防止解壓到別的地方
                    if (e.isDirectory) out.mkdirs() else { out.parentFile?.mkdirs(); out.outputStream().use { zin.copyTo(it) } }
                }
            }
            val m = File(tmp, "manifest.json")
            if (!m.exists() || !File(tmp, "index.html").exists()) { cb(false, "更新包不完整"); return@thread }
            val j = JSONObject(m.readText())
            if (j.optInt("minShell", 0) > BuildConfig.SHELL) { cb(false, "這次更新需要新的 App，請下載 APK"); return@thread }
            val dir = webDir(ctx)
            dir.deleteRecursively()
            if (!tmp.renameTo(dir)) { tmp.copyRecursively(dir, true); tmp.deleteRecursively() }
            Lg.w("網頁套件更新到 V${j.optString("version")}")
            cb(true, "已更新到 V${j.optString("version")}")
        } catch (e: Exception) {
            Lg.w("更新失敗：${e.message}")
            cb(false, "更新失敗：${e.message}")
        }
    }
}
