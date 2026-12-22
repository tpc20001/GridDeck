package com.tpc.griddeck

import android.app.ActivityManager
import android.content.ContentValues
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.PowerManager
import android.provider.MediaStore
import android.provider.Settings
import android.webkit.JavascriptInterface
import android.widget.Toast
import androidx.core.app.NotificationManagerCompat
import androidx.webkit.WebViewCompat
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * 介面（網頁套件）⇄ 原生 的橋。介面用 GDN.xxx() 呼叫這裡；這裡用 onNative(type, data) 通知介面。
 * 呼叫是從背景執行緒進來的，動到畫面的一律丟回主執行緒。
 */
class Bridge(private val svc: GridService) {
    private fun ui(f: () -> Unit) = svc.main.post { try { f() } catch (e: Exception) { Lg.w("橋接錯誤：${e.message}") } }
    private val ov get() = svc.overlay

    fun emit(type: String, data: JSONObject) {
        val js = "window.onNative&&window.onNative(${JSONObject.quote(type)},$data)"
        svc.main.post { try { ov.control.evaluateJavascript(js, null) } catch (_: Exception) { } }
    }

    fun onEngineChanged() { emit("engine", JSONObject().put("running", svc.engine.anyRunning())) }

    // ---------------------------------------------------------------- 資訊
    @JavascriptInterface
    fun info(): String {
        val pkg = try { WebViewCompat.getCurrentWebViewPackage(svc) } catch (_: Exception) { null }
        return JSONObject()
            .put("version", BuildConfig.VERSION_NAME)
            .put("shell", BuildConfig.SHELL)
            .put("web", Updater.webVersion(svc))
            .put("multiProfile", CellView.multiProfile())
            .put("webview", (pkg?.packageName ?: "?") + " " + (pkg?.versionName ?: ""))
            .put("android", Build.VERSION.RELEASE)
            .put("model", Build.MANUFACTURER + " " + Build.MODEL)
            .put("ua", CellView.DESKTOP_UA)
            .put("engine", CellView.engine())
            .toString()
    }

    @JavascriptInterface
    fun memory(): String {
        val am = svc.getSystemService(ActivityManager::class.java)
        val mi = ActivityManager.MemoryInfo(); am.getMemoryInfo(mi)
        var live = 0
        ov.cells.values.forEach { if (it.live) live++ }
        return JSONObject()
            .put("totalMB", mi.totalMem / 1048576).put("availMB", mi.availMem / 1048576)
            .put("low", mi.lowMemory).put("thresholdMB", mi.threshold / 1048576)
            .put("appMB", Runtime.getRuntime().totalMemory() / 1048576).put("live", live)
            .toString()
    }

    @JavascriptInterface
    fun perms(): String {
        val pm = svc.getSystemService(PowerManager::class.java)
        return JSONObject()
            .put("overlay", Settings.canDrawOverlays(svc))
            .put("notify", NotificationManagerCompat.from(svc).areNotificationsEnabled())
            .put("battery", pm.isIgnoringBatteryOptimizations(svc.packageName))
            .put("autoStart", App.prefs().getBoolean("autoStart", false))
            .toString()
    }

    // ---------------------------------------------------------------- 版面
    @JavascriptInterface fun layout(cols: Int, rows: Int, gap: Int) = ui { ov.setLayout(cols, rows, gap) }
    @JavascriptInterface fun focus(slot: Int) = ui { ov.focusCell(slot) }
    @JavascriptInterface fun mini(on: Boolean) = ui { ov.setMini(on) }
    @JavascriptInterface fun expand(on: Boolean) = ui { ov.expand(on) }
    @JavascriptInterface fun bar(dp: Int) = ui { ov.setBar(dp) }
    @JavascriptInterface fun lock(on: Boolean) = ui { ov.lock(on) }
    /** 外觀設定（上下留白、底色），讓之後的外觀調整可以熱更新 */
    @JavascriptInterface fun windowOpts(json: String) = ui { ov.windowOpts(JSONObject(json)) }
    /** 網頁核心：gecko（Firefox，預設）或 webview（Android 內建）。之後新開的格子才會用新的 */
    @JavascriptInterface fun engine(name: String) { App.prefs().edit().putString("engine", if (name == "webview") "webview" else "gecko").apply() }

    // ---------------------------------------------------------------- 格子
    @JavascriptInterface fun open(slot: Int, profile: String, url: String, desktop: Boolean) = ui { ov.cell(slot).open(profile, url, desktop) }
    @JavascriptInterface fun close(slot: Int) = ui { svc.engine.stop(slot); ov.cells[slot]?.close() }
    @JavascriptInterface fun navigate(slot: Int, url: String) = ui { ov.cells[slot]?.navigate(url) }
    @JavascriptInterface fun reload(slot: Int) = ui { ov.cells[slot]?.reload() }
    @JavascriptInterface fun label(slot: Int, text: String) = ui { ov.cell(slot).setLabel(text) }
    @JavascriptInterface fun count(slot: Int, n: Int) = ui { ov.cell(slot).setCount(n) }
    /** 這一格網頁的縮放（1.0＝100%） */
    @JavascriptInterface fun zoom(slot: Int, z: Double) = ui { ov.cell(slot).setZoom(z.toFloat()) }
    @JavascriptInterface fun mute(slot: Int, on: Boolean) = ui { ov.cells[slot]?.setMuted(on) }

    @JavascriptInterface
    fun cellInfo(): String {
        val arr = JSONArray()
        for ((i, c) in ov.cells.toSortedMap()) {
            arr.put(JSONObject().put("slot", i).put("live", c.live).put("ready", c.ready)
                .put("profile", c.profile).put("taps", c.taps).put("running", svc.engine.running(i))
                .put("idleSec", if (c.lastActivity == 0L) -1 else (android.os.SystemClock.uptimeMillis() - c.lastActivity) / 1000))
        }
        return arr.toString()
    }

    /** 在某一格網頁裡跑一小段 JS（測試工具用），結果用 onNative('eval') 回傳 */
    @JavascriptInterface
    fun evalIn(slot: Int, js: String, id: String) = ui {
        val c = ov.cells[slot]
        if (c == null) emit("eval", JSONObject().put("id", id).put("result", "（這格沒開）"))
        else c.eval(js) { emit("eval", JSONObject().put("id", id).put("result", it)) }
    }

    @JavascriptInterface
    fun deleteAccountData(profile: String): Boolean = CellView.deleteProfile(profile)

    // ---------------------------------------------------------------- 自動點擊
    @JavascriptInterface fun run(spec: String) = ui { svc.engine.run(JSONObject(spec)) }
    @JavascriptInterface fun stop(slot: Int) = ui { svc.engine.stop(slot) }
    @JavascriptInterface fun stopAll() = ui { svc.engine.stopAll() }
    @JavascriptInterface fun pause(on: Boolean) = ui { svc.engine.pauseAll(on) }
    @JavascriptInterface fun minGap(sec: Double) = ui { svc.engine.minGapMs = (sec * 1000).toLong().coerceAtLeast(0) }

    /** 單點一下（測試工具用） */
    @JavascriptInterface
    fun tapOnce(slot: Int, dx: Double, dy: Double) = ui {
        val spec = JSONObject().put("slot", slot).put("rounds", 1).put("tag", "test")
            .put("steps", JSONArray().put(JSONObject().put("mode", "click").put("dx", dx).put("dy", dy)))
        svc.engine.run(spec)
    }

    @JavascriptInterface
    fun markers(slot: Int, json: String) = ui {
        val arr = JSONArray(json)
        val pts = ArrayList<Pair<Double, Double>>(); val names = ArrayList<String>()
        for (i in 0 until arr.length()) {
            val o = arr.getJSONObject(i)
            pts.add(Pair(o.getDouble("dx"), o.getDouble("dy"))); names.add(o.optString("name", "${i + 1}"))
        }
        ov.cell(slot).showMarkers(pts, names)
    }

    @JavascriptInterface fun hideMarkers() = ui { ov.cells.values.forEach { it.hideMarkers() } }

    // ---------------------------------------------------------------- 狀態、通知、螢幕
    @JavascriptInterface fun progress(text: String) = ui { svc.setProgress(text) }
    @JavascriptInterface fun running(on: Boolean, keepScreen: Boolean) = ui { svc.setRunning(on, keepScreen) }
    @JavascriptInterface fun toast(text: String) = ui { Toast.makeText(svc, text, Toast.LENGTH_SHORT).show() }
    @JavascriptInterface fun log(text: String) = Lg.w("[介面] $text")
    @JavascriptInterface fun logs(): String = Lg.tail()

    // ---------------------------------------------------------------- 存檔
    private fun dataFile(name: String) = File(svc.filesDir, "data/" + name.replace(Regex("[^A-Za-z0-9_.-]"), "_")).apply { parentFile?.mkdirs() }

    @JavascriptInterface
    fun save(name: String, text: String) {
        try {
            val f = dataFile(name); val tmp = File(f.path + ".tmp")
            tmp.writeText(text); if (!tmp.renameTo(f)) { f.writeText(text); tmp.delete() }
        } catch (e: Exception) { Lg.w("存檔失敗：${e.message}") }
    }

    @JavascriptInterface
    fun load(name: String): String = try { dataFile(name).takeIf { it.exists() }?.readText() ?: "" } catch (_: Exception) { "" }

    /** 備份：存到「下載」資料夾 */
    @JavascriptInterface
    fun exportFile(name: String, text: String): String {
        return try {
            if (Build.VERSION.SDK_INT >= 29) {
                val cv = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, name)
                    put(MediaStore.Downloads.MIME_TYPE, if (name.endsWith(".txt")) "text/plain" else "application/json")
                }
                val uri = svc.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, cv) ?: return ""
                svc.contentResolver.openOutputStream(uri)?.use { it.write(text.toByteArray()) }
                "下載/$name"
            } else {
                val f = File(svc.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS), name)
                f.writeText(text); f.absolutePath
            }
        } catch (e: Exception) { Lg.w("備份失敗：${e.message}"); "" }
    }

    /** 匯入：打開檔案選擇器（要用 App 畫面），選好之後用 onNative('import') 送回來 */
    @JavascriptInterface
    fun importFile() = ui {
        ov.setMini(true)
        svc.startActivity(Intent(svc, MainActivity::class.java).setAction(MainActivity.ACTION_IMPORT).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }

    // ---------------------------------------------------------------- 系統設定、更新
    @JavascriptInterface
    fun openSettings(what: String) = ui {
        val i = when (what) {
            "overlay" -> Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:${svc.packageName}"))
            "battery" -> Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:${svc.packageName}"))
            "notify" -> Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, svc.packageName)
            else -> Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:${svc.packageName}"))
        }
        ov.setMini(true)
        try { svc.startActivity(i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (e: Exception) { Lg.w("打不開設定：${e.message}") }
    }

    @JavascriptInterface fun autoStart(on: Boolean) { App.prefs().edit().putBoolean("autoStart", on).apply() }

    @JavascriptInterface
    fun openUrl(url: String) = ui {
        ov.setMini(true)
        try { svc.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (_: Exception) { }
    }

    @JavascriptInterface fun checkUpdate() { Updater.check { emit("update", it) } }

    @JavascriptInterface
    fun applyUpdate(webUrl: String) {
        Updater.installWeb(svc, webUrl) { ok, msg ->
            emit("updated", JSONObject().put("ok", ok).put("msg", msg))
            if (ok) svc.main.postDelayed({ ov.reloadControl() }, 600)
        }
    }

    /** 下載新版 APK 並打開安裝畫面；第一次要先允許「安裝未知應用程式」 */
    @JavascriptInterface
    fun installApk(url: String) {
        if (!svc.packageManager.canRequestPackageInstalls()) {
            emit("apk", JSONObject().put("ok", false).put("msg", "請先允許 GridDeck「安裝未知應用程式」，打開後回來再按一次「下載並安裝」"))
            ui {
                ov.setMini(true)
                svc.startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${svc.packageName}")).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            }
            return
        }
        Updater.installApk(svc, url,
            { pct -> emit("apkprog", JSONObject().put("pct", pct)) },
            { ok, msg ->
                emit("apk", JSONObject().put("ok", ok).put("msg", msg))
                if (ok) ui { ov.setMini(true) }
            })
    }

    @JavascriptInterface fun reloadUi() = ui { ov.reloadControl() }

    @JavascriptInterface
    fun exit() = ui {
        App.prefs().edit().putBoolean("wasRunning", false).apply()
        svc.engine.stopAll()
        svc.stopSelf()
    }
}
