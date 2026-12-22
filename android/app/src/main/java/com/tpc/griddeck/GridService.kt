package com.tpc.griddeck

import android.app.Notification
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.ComponentCallbacks2
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.provider.Settings
import android.widget.Toast
import androidx.core.app.NotificationCompat
import org.json.JSONObject

/**
 * 前景服務：通知列常駐，所有格子都放在它擁有的懸浮視窗裡。
 * App 縮小、切到別的 App、介面被關掉，格子和自動點擊都照跑。
 */
class GridService : Service() {
    lateinit var bridge: Bridge
    lateinit var engine: Engine
    lateinit var overlay: Overlay
    val main = Handler(Looper.getMainLooper())
    private var wake: PowerManager.WakeLock? = null
    private var progress = "待命"
    private var started = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        instance = this
        startFg()
        if (!Settings.canDrawOverlays(this)) {
            Toast.makeText(this, "請先允許 GridDeck「顯示在其他應用程式上層」", Toast.LENGTH_LONG).show()
            stopSelf()
            return
        }
        bridge = Bridge(this)
        engine = Engine(this)
        overlay = Overlay(this)
        overlay.show()
        started = true
        App.prefs().edit().putBoolean("wasRunning", true).apply()
        Lg.w("服務啟動 V${BuildConfig.VERSION_NAME}（外殼 ${BuildConfig.SHELL}）")
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (!started) return START_NOT_STICKY
        when (intent?.action) {
            A_FULL -> overlay.setMini(false)
            A_MINI -> overlay.setMini(true)
            A_TEST -> { overlay.setMini(false); bridge.emit("cmd", JSONObject().put("cmd", "test")) }
            A_START -> bridge.emit("cmd", JSONObject().put("cmd", "start"))
            A_PAUSE -> bridge.emit("cmd", JSONObject().put("cmd", "pause"))
            A_STOP -> bridge.emit("cmd", JSONObject().put("cmd", "stop"))
            A_BOOT -> bridge.emit("cmd", JSONObject().put("cmd", "boot"))
            A_IMPORT -> bridge.emit("import", JSONObject().put("text", intent.getStringExtra("text") ?: ""))
            A_EXIT -> { App.prefs().edit().putBoolean("wasRunning", false).apply(); stopSelf() }
        }
        return START_STICKY
    }

    private fun pi(action: String, rc: Int): PendingIntent =
        PendingIntent.getService(this, rc, Intent(this, GridService::class.java).setAction(action),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    private fun buildNotif(): Notification =
        NotificationCompat.Builder(this, App.CHANNEL)
            .setSmallIcon(R.drawable.ic_notify)
            .setContentTitle("GridDeck")
            .setContentText(progress.replace("\n", "｜"))
            .setStyle(NotificationCompat.BigTextStyle().bigText(progress))
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(pi(A_FULL, 1))
            .addAction(0, "▶ 開始", pi(A_START, 2))
            .addAction(0, "⏸ 暫停／繼續", pi(A_PAUSE, 3))
            .addAction(0, "■ 停止", pi(A_STOP, 4))
            .build()

    private fun startFg() {
        val n = buildNotif()
        if (Build.VERSION.SDK_INT >= 34) startForeground(1, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        else startForeground(1, n)
    }

    fun setProgress(text: String) {
        progress = text
        try { getSystemService(NotificationManager::class.java).notify(1, buildNotif()) } catch (_: Exception) { }
        overlay.setProgress(text)
    }

    /** 跑自動點擊時：CPU 不睡、（設定允許的話）螢幕不關 */
    fun setRunning(on: Boolean, keepScreen: Boolean) {
        try {
            if (on) {
                if (wake == null) wake = getSystemService(PowerManager::class.java)
                    .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "GridDeck:run").apply { setReferenceCounted(false) }
                wake?.acquire(12 * 60 * 60 * 1000L)
            } else wake?.release()
        } catch (_: Exception) { }
        overlay.keepScreen(on && keepScreen)
    }

    override fun onConfigurationChanged(newConfig: android.content.res.Configuration) {
        super.onConfigurationChanged(newConfig)
        if (started) main.postDelayed({ overlay.onRotate() }, 300)
    }

    @Deprecated("Deprecated in Java")
    override fun onTrimMemory(level: Int) {
        super.onTrimMemory(level)
        if (started && level in ComponentCallbacks2.TRIM_MEMORY_RUNNING_LOW..ComponentCallbacks2.TRIM_MEMORY_RUNNING_CRITICAL) {
            Lg.w("系統記憶體偏低（等級 $level）")
            bridge.emit("lowmem", JSONObject().put("level", level))
        }
    }

    override fun onDestroy() {
        if (started) {
            try { engine.stopAll() } catch (_: Exception) { }
            try { overlay.destroy() } catch (_: Exception) { }
        }
        try { wake?.release() } catch (_: Exception) { }
        instance = null
        Lg.w("服務結束")
        super.onDestroy()
    }

    companion object {
        var instance: GridService? = null
        const val A_FULL = "full"
        const val A_MINI = "mini"
        const val A_TEST = "test"
        const val A_START = "start"
        const val A_PAUSE = "pause"
        const val A_STOP = "stop"
        const val A_BOOT = "boot"
        const val A_IMPORT = "import"
        const val A_EXIT = "exit"

        fun send(ctx: Context, action: String, extra: ((Intent) -> Unit)? = null) {
            val i = Intent(ctx, GridService::class.java).setAction(action)
            extra?.invoke(i)
            ctx.startForegroundService(i)
        }
    }
}
