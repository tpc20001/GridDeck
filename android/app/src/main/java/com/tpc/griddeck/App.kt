package com.tpc.griddeck

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.Executor

class App : Application() {
    override fun onCreate() {
        super.onCreate()
        ctx = this
        GeckoRoute.cellIndex = procName().substringAfterLast(":c", "").toIntOrNull() ?: -1
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "GridDeck 執行中", NotificationManager.IMPORTANCE_LOW))
        Lg.cleanup()
        if (isMainProcess()) logLastExits()
        // 上次被系統關掉（不是自己按結束）：記一筆
        Thread.setDefaultUncaughtExceptionHandler(object : Thread.UncaughtExceptionHandler {
            val prev = Thread.getDefaultUncaughtExceptionHandler()
            override fun uncaughtException(t: Thread, e: Throwable) {
                Lg.w("程式當掉：${e.javaClass.simpleName} ${e.message}")
                prev?.uncaughtException(t, e)
            }
        })
    }

    private fun procName(): String =
        if (android.os.Build.VERSION.SDK_INT >= 28) getProcessName()
        else try { File("/proc/self/cmdline").readText().trim('\u0000', ' ') } catch (_: Exception) { packageName }

    private fun isMainProcess(): Boolean = procName() == packageName

    // Firefox 核心用 application context 綁附屬程序，在這裡換成每格自己專用的（見 GeckoRoute）
    override fun bindService(i: Intent, conn: ServiceConnection, flags: Int): Boolean =
        GeckoRoute.allow(i) && super.bindService(GeckoRoute.route(i), conn, flags)

    @androidx.annotation.RequiresApi(29)
    override fun bindService(i: Intent, flags: Int, ex: Executor, conn: ServiceConnection): Boolean =
        GeckoRoute.allow(i) && super.bindService(GeckoRoute.route(i), flags, ex, conn)

    /** 上次為什麼結束（記憶體不夠被系統收掉、當掉、自己關掉…），寫進記錄檔，方便查「突然跳回桌面」 */
    private fun logLastExits() {
        if (android.os.Build.VERSION.SDK_INT < 30) return
        try {
            val am = getSystemService(android.app.ActivityManager::class.java)
            val since = prefs().getLong("lastExitSeen", 0L)
            var newest = since
            // 代號照 Android 的 ApplicationExitInfo
            val names = mapOf(0 to "不明", 1 to "自己結束", 2 to "被系統訊號結束", 3 to "記憶體不夠，被系統收掉", 4 to "Java 當掉", 5 to "原生程式當掉",
                6 to "沒回應（ANR）", 7 to "啟動失敗", 8 to "權限改變", 9 to "用太多資源", 10 to "使用者要求結束", 11 to "使用者停止",
                12 to "依賴的程式結束", 13 to "其他原因", 14 to "被凍結後結束", 15 to "套件狀態改變", 16 to "更新 App")
            for (e in am.getHistoricalProcessExitReasons(packageName, 0, 12)) {
                if (e.timestamp <= since) continue
                if (e.timestamp > newest) newest = e.timestamp
                val t = java.text.SimpleDateFormat("HH:mm:ss", java.util.Locale.US).format(java.util.Date(e.timestamp))
                Lg.w("【上次結束】$t ${e.processName.removePrefix(packageName)}：${names[e.reason] ?: "沒列到的原因"}（代號 ${e.reason}，訊號 ${e.status}），用了 ${e.rss / 1024} MB，${(e.description ?: "").take(120)}")
            }
            prefs().edit().putLong("lastExitSeen", newest).apply()
        } catch (_: Exception) { }
    }

    companion object {
        const val CHANNEL = "run"
        lateinit var ctx: App
        fun prefs() = ctx.getSharedPreferences("gd", Context.MODE_PRIVATE)
    }
}

/** 記錄檔：只寫哪一格、發生什麼事。網址一律拿掉 ?參數，不寫密碼、cookie、token。保留 7 天。 */
object Lg {
    private val day = SimpleDateFormat("yyyy-MM-dd", Locale.US)
    private val time = SimpleDateFormat("HH:mm:ss", Locale.US)
    private fun dir() = File(App.ctx.filesDir, "logs").apply { mkdirs() }
    private fun todayFile() = File(dir(), day.format(Date()) + ".log")

    @Synchronized
    fun w(msg: String) {
        try { todayFile().appendText(time.format(Date()) + " " + msg + "\n") } catch (_: Exception) { }
        android.util.Log.i("GridDeck", msg)
    }

    fun cleanup() {
        try {
            val cut = System.currentTimeMillis() - 7L * 86_400_000L
            dir().listFiles()?.forEach { if (it.lastModified() < cut) it.delete() }
        } catch (_: Exception) { }
    }

    fun tail(): String = try { todayFile().readText().takeLast(30000) } catch (_: Exception) { "" }

    fun safeUrl(u: String?): String {
        if (u.isNullOrEmpty()) return ""
        val cut = u.indexOfAny(charArrayOf('?', '#'))
        return if (cut >= 0) u.substring(0, cut) else u
    }
}
