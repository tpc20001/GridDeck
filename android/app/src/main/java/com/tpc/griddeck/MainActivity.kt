package com.tpc.griddeck

import android.Manifest
import android.app.Activity
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import android.view.Gravity
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.core.app.NotificationManagerCompat

/**
 * App 畫面：第一次使用引導（權限）＋開啟 GridDeck。
 * 真正的格子都在懸浮視窗裡（由服務管理），這個畫面關掉也沒關係。
 */
class MainActivity : Activity() {
    private lateinit var list: LinearLayout
    private val d get() = resources.displayMetrics.density
    private fun dp(v: Int) = (v * d).toInt()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val scroll = ScrollView(this)
        list = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(24), dp(32), dp(24), dp(32)); gravity = Gravity.CENTER_HORIZONTAL }
        scroll.addView(list)
        setContentView(scroll)
        if (intent?.action == ACTION_IMPORT) pickFile()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.action == ACTION_IMPORT) pickFile()
    }

    override fun onResume() {
        super.onResume()
        build()
        // 設定好一次就好：權限都有、上次是開著的 → 直接打開
        if (allOk() && intent?.action == Intent.ACTION_MAIN && GridService.instance == null && App.prefs().getBoolean("autoOpen", true) && !opened) {
            opened = true
            open(GridService.A_FULL)
        }
    }

    private var opened = false

    private fun overlayOk() = Settings.canDrawOverlays(this)
    private fun notifyOk() = NotificationManagerCompat.from(this).areNotificationsEnabled()
    private fun batteryOk() = getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(packageName)
    private fun allOk() = overlayOk() && notifyOk()

    private fun build() {
        list.removeAllViews()
        list.addView(ImageView(this).apply { setImageResource(R.mipmap.ic_launcher) }, LinearLayout.LayoutParams(dp(96), dp(96)))
        list.addView(text("GridDeck 平板版", 26f, true), lp(top = 12))
        list.addView(text("V${BuildConfig.VERSION_NAME}　網頁套件 V${Updater.webVersion(this)}", 14f, false, "#94A3B8"), lp(top = 4))
        list.addView(text("第一次使用：把下面三個權限打開（打一次就好）", 16f, false, "#CBD5E1"), lp(top = 24))

        permRow("① 顯示在其他應用程式上層（必要）", "格子要放在懸浮視窗裡，縮小、切別的 App 才會照跑", overlayOk()) {
            startActivity(Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:$packageName")))
        }
        permRow("② 通知（必要）", "通知列會常駐 GridDeck，系統才不會把它關掉；也能從通知列開始／暫停", notifyOk()) {
            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
                requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
            else startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, packageName))
        }
        permRow("③ 不要省電限制（建議）", "跑很久的時候，系統省電不會把它停掉", batteryOk()) {
            startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")))
        }

        list.addView(button("▶ 開啟 GridDeck", "#14B8A6", allOk()) { open(GridService.A_FULL) }, lp(top = 28))
        list.addView(button("🧪 測試工具", "#38BDF8", allOk()) { open(GridService.A_TEST) }, lp(top = 12))
        list.addView(button("縮成迷你浮窗", "#334155", GridService.instance != null) { open(GridService.A_MINI) }, lp(top = 12))
        list.addView(button("結束 GridDeck", "#7F1D1D", GridService.instance != null) {
            GridService.send(this, GridService.A_EXIT); recreate()
        }, lp(top = 12))
        if (!allOk()) list.addView(text("①② 都打開之後，按「開啟 GridDeck」。", 14f, false, "#F59E0B"), lp(top = 12))
    }

    private fun open(action: String) {
        if (!allOk()) return
        GridService.send(this, action)
        moveTaskToBack(true)
    }

    // ---------------------------------------------------------------- 匯入備份
    private fun pickFile() {
        val i = Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")
        try { startActivityForResult(i, 7) } catch (e: Exception) { Lg.w("打不開檔案選擇器：${e.message}") }
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode != 7) return
        val uri = data?.data
        if (resultCode == RESULT_OK && uri != null) {
            val text = try { contentResolver.openInputStream(uri)?.bufferedReader()?.use { it.readText() } ?: "" } catch (_: Exception) { "" }
            GridService.send(this, GridService.A_IMPORT) { it.putExtra("text", text) }
        }
        GridService.send(this, GridService.A_FULL)
        moveTaskToBack(true)
    }

    // ---------------------------------------------------------------- 小工具
    private fun lp(top: Int = 0) = LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(top) }

    private fun text(s: String, size: Float, bold: Boolean, color: String = "#FFFFFF") = TextView(this).apply {
        text = s; textSize = size; setTextColor(Color.parseColor(color)); gravity = Gravity.CENTER
        if (bold) typeface = Typeface.DEFAULT_BOLD
    }

    private fun button(s: String, color: String, enabled: Boolean, click: () -> Unit) = TextView(this).apply {
        text = s; textSize = 20f; setTextColor(Color.WHITE); gravity = Gravity.CENTER; typeface = Typeface.DEFAULT_BOLD
        setPadding(0, dp(16), 0, dp(16))
        background = GradientDrawable().apply { cornerRadius = dp(14).toFloat(); setColor(Color.parseColor(color)) }
        alpha = if (enabled) 1f else 0.4f
        isEnabled = enabled
        setOnClickListener { click() }
    }

    private fun permRow(title: String, sub: String, ok: Boolean, fix: () -> Unit) {
        val row = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL; setPadding(dp(16), dp(12), dp(16), dp(12))
            background = GradientDrawable().apply { cornerRadius = dp(12).toFloat(); setColor(Color.parseColor("#111A2E")) }
        }
        row.addView(TextView(this).apply {
            text = (if (ok) "✅ " else "⬜ ") + title; textSize = 17f; setTextColor(Color.WHITE); typeface = Typeface.DEFAULT_BOLD
        })
        row.addView(TextView(this).apply { text = sub; textSize = 13f; setTextColor(Color.parseColor("#94A3B8")) })
        if (!ok) row.addView(TextView(this).apply {
            text = "去打開 ›"; textSize = 16f; setTextColor(Color.parseColor("#14B8A6")); setPadding(0, dp(6), 0, 0)
        })
        row.setOnClickListener { if (!ok) fix() }
        list.addView(row, lp(top = 10))
    }

    companion object { const val ACTION_IMPORT = "com.tpc.griddeck.IMPORT" }
}

/** 開機自動啟動（設定裡打開才會） */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(ctx: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED) return
        if (!App.prefs().getBoolean("autoStart", false) || !Settings.canDrawOverlays(ctx)) return
        try { GridService.send(ctx, GridService.A_BOOT) } catch (e: Exception) { Lg.w("開機啟動失敗：${e.message}") }
    }
}
