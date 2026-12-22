package com.tpc.griddeck

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class App : Application() {
    override fun onCreate() {
        super.onCreate()
        ctx = this
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "GridDeck 執行中", NotificationManager.IMPORTANCE_LOW))
        Lg.cleanup()
        // 上次被系統關掉（不是自己按結束）：記一筆
        Thread.setDefaultUncaughtExceptionHandler(object : Thread.UncaughtExceptionHandler {
            val prev = Thread.getDefaultUncaughtExceptionHandler()
            override fun uncaughtException(t: Thread, e: Throwable) {
                Lg.w("程式當掉：${e.javaClass.simpleName} ${e.message}")
                prev?.uncaughtException(t, e)
            }
        })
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
