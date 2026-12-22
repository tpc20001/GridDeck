package com.tpc.griddeck

import android.annotation.SuppressLint
import android.app.Service
import android.content.Intent
import android.graphics.Color
import android.graphics.PixelFormat
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.Process
import android.os.SystemClock
import android.view.Gravity
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONArray
import org.mozilla.geckoview.GeckoPreferenceController
import org.mozilla.geckoview.GeckoRuntime
import org.mozilla.geckoview.GeckoRuntimeSettings
import java.io.File

/**
 * 「格子程序」：每一格自己一個 Android 程序、自己一套 Firefox 核心（GeckoRuntime），
 * 帳號資料放在自己的資料夾（像電腦版每格一套瀏覽器）。這樣好幾格可以同時跑。
 * 畫面是一個小懸浮視窗，主程式會告訴它要擺在哪一格的位置、多大、要不要顯示。
 * 主程式（GridService）用 Messenger 下指令；這裡回報網頁狀態、圓點位置、點了編號等。
 */
@SuppressLint("ClickableViewAccessibility")
open class CellHostService : Service() {
    private lateinit var wm: WindowManager
    private val main = Handler(Looper.getMainLooper())
    private val inbox = Messenger(Handler(Looper.getMainLooper()) { m -> try { handle(m) } catch (e: Exception) { log("指令錯誤：${e.message}") }; true })
    private var reply: Messenger? = null

    private var runtime: GeckoRuntime? = null
    private var runtimeProfile = ""
    private var page: GeckoPage? = null
    private var popup: GeckoPage? = null
    private var url = ""
    private var desktop = true
    private var tag = "?"
    private var painted = false

    // 畫面
    private var root: FrameLayout? = null
    private lateinit var content: FrameLayout
    private lateinit var holder: FrameLayout
    private lateinit var labelView: TextView
    private lateinit var countText: TextView
    private lateinit var strip: View
    private lateinit var markerLayer: FrameLayout
    private lateinit var shield: View
    private lateinit var popupBox: FrameLayout
    private var curW = 0; private var curH = 0; private var curScale = 1f
    /** 這一格網頁的縮放（像瀏覽器的 80%、125%）：網頁本身用比較大／小的畫面排版，再縮放顯示 */
    private var zoom = 1f
    /** 網頁畫面另外再放大的倍數（只有網頁寬度比格子還窄時才需要），觸控座標要用它換算 */
    private var viewScale = 1f
    private var pageWidth = 0      // 已經告訴 Firefox 的電腦版網頁寬度
    private var nudge = 0
    private val density get() = resources.displayMetrics.density
    private fun dp(v: Number) = (v.toFloat() * density).toInt()

    private val lp = WindowManager.LayoutParams(
        1, 1, WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
        WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS or
            WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL or   // 只收自己這一格的觸控，不然上面的按鈕會按不到
            WindowManager.LayoutParams.FLAG_HARDWARE_ACCELERATED or WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE or
            WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE,
        PixelFormat.TRANSLUCENT
    ).apply { gravity = Gravity.TOP or Gravity.START; alpha = 0f; softInputMode = WindowManager.LayoutParams.SOFT_INPUT_ADJUST_PAN }

    override fun onCreate() {
        super.onCreate()
        wm = getSystemService(WindowManager::class.java)
    }

    override fun onBind(intent: Intent): IBinder = inbox.binder

    override fun onUnbind(intent: Intent): Boolean { quit(); return false }

    private fun log(msg: String) = Lg.w("[格子 $tag] $msg")

    private fun send(what: Int, fill: (Bundle.() -> Unit)? = null) {
        val m = Message.obtain(null, what)
        if (fill != null) m.data = Bundle().apply(fill)
        try { reply?.send(m) } catch (_: Exception) { }
    }

    // ------------------------------------------------------------------ 指令
    private fun handle(m: Message) {
        if (m.replyTo != null) reply = m.replyTo
        val b = m.data
        when (m.what) {
            OPEN -> open(b.getString("profile") ?: "", b.getString("url") ?: "", b.getBoolean("desktop", true), b.getString("tag") ?: "?")
            NAV -> { url = b.getString("url") ?: ""; if (url.isNotBlank()) { setStatus(1); page?.load(url) } }
            RELOAD -> page?.reload()
            LAYOUT -> layout(b.getInt("x"), b.getInt("y"), b.getInt("w"), b.getInt("h"), b.getFloat("scale", 1f),
                b.getBoolean("visible"), b.getBoolean("focusable"), b.getBoolean("touchable"))
            LABEL -> setLabel(b.getString("text") ?: "")
            COUNT -> if (root != null) countText.text = String.format("%05d", b.getInt("n"))
            TOUCH -> touch(b.getInt("action"), b.getFloat("x"), b.getFloat("y"), b.getLong("down"))
            MARKERS -> showMarkers(b.getString("json") ?: "[]")
            HIDE_MARKERS -> if (root != null) markerLayer.removeAllViews()
            LOCK -> if (root != null) shield.visibility = if (b.getBoolean("on")) View.VISIBLE else View.GONE
            EVAL -> evalInfo(b.getString("id") ?: "")
            ZOOM -> { zoom = b.getFloat("z", 1f).coerceIn(0.3f, 3f); applyZoom() }
            QUIT -> quit()
        }
    }

    private fun open(profile: String, u: String, desk: Boolean, t: String) {
        tag = t
        url = u; desktop = desk
        if (runtime == null) {
            // 這個程序自己的 Firefox，資料夾跟著帳號走（登入資料互相分開，關掉再開也記得）
            val dir = File(filesDir, "gecko/" + CellView.profileName(profile)).apply { mkdirs() }
            try {
                runtime = GeckoRuntime.create(applicationContext, GeckoRuntimeSettings.Builder()
                    .arguments(arrayOf("-profile", dir.absolutePath))
                    .consoleOutput(false)
                    .doubleTapZoomingEnabled(false)   // 連點會被當成「雙擊放大」，畫面跑掉、點的位置就偏了
                    .build())
            } catch (e: Throwable) {
                log("Firefox 核心開不起來：${e.javaClass.simpleName} ${e.message}")
                send(R_GONE); return
            }
            // 檢查帳號資料夾有沒有真的被用（有檔案出現＝各格分開成功）
            main.postDelayed({
                val n = dir.listFiles()?.size ?: 0
                log("帳號資料夾 ${dir.name}：${if (n > 0) "有 $n 個檔案（分開成功）" else "是空的（可能沒被使用）"}")
            }, 15000)
            runtimeProfile = profile
            runtime?.setDelegate { log("Firefox 核心關掉了"); send(R_GONE) }
            log("Firefox 核心啟動（帳號 $profile）")
        } else if (runtimeProfile != profile) {
            log("帳號不同，這個程序要重開"); send(R_GONE); quit(); return
        }
        buildWindow()
        page?.close(); holder.removeAllViews()
        painted = false
        val p = GeckoPage(pageHost, this, runtime!!, profile, desk)
        page = p
        holder.addView(p.view, FrameLayout.LayoutParams(-1, -1))
        p.view.alpha = 0f; p.view.animate().alpha(1f).setDuration(350).start()
        if (u.isNotBlank()) { setStatus(1); p.load(u) }
        log("開啟（帳號 $profile）")
    }

    private val pageHost = object : GeckoPage.Host {
        override fun onPageStart() { setStatus(1); send(R_START) }
        override fun onPageStop(ok: Boolean) { if (ok) { setStatus(2); send(R_PAGE) { putBoolean("ok", true) } } }
        override fun onPageError(what: String, url: String?) {
            setStatus(3); log("載入失敗 $what ${Lg.safeUrl(url)}"); send(R_PAGE) { putBoolean("ok", false) }
        }
        override fun onActivity() { send(R_ACT) }
        override fun onEngineCrash(why: String) {
            log("網頁程序結束（$why），重開這一頁")
            val prof = runtimeProfile
            main.post { open(prof, url, desktop, tag) }
        }
        override fun showPopup(p: GeckoPage) {
            closePopup()
            popup = p
            popupBox.removeAllViews()
            val box = LinearLayout(this@CellHostService).apply { orientation = LinearLayout.VERTICAL; setBackgroundColor(Color.WHITE) }
            box.addView(TextView(this@CellHostService).apply {
                text = "✕ 關閉這個視窗"; setTextColor(Color.WHITE); textSize = 16f; gravity = Gravity.CENTER_VERTICAL
                setBackgroundColor(Color.parseColor("#111A2E")); setPadding(dp(14), 0, dp(14), 0)
                setOnClickListener { closePopup() }
            }, LinearLayout.LayoutParams(-1, dp(44)))
            box.addView(p.view, LinearLayout.LayoutParams(-1, 0, 1f))
            popupBox.addView(box, FrameLayout.LayoutParams(-1, -1))
            popupBox.visibility = View.VISIBLE
            p.attachPopupView()
            log("開彈出視窗")
        }
        override fun closePopup() {
            val x = popup ?: return
            popup = null
            main.post { popupBox.removeAllViews(); popupBox.visibility = View.GONE; x.close() }
        }
        override fun log(msg: String) {
            if (msg == "畫面出來了") { if (painted) return; painted = true }   // 同一頁只記一次，不要洗版
            this@CellHostService.log(msg)
        }
    }

    // ------------------------------------------------------------------ 小懸浮視窗（擺在那一格上面）
    private fun buildWindow() {
        if (root != null) return
        val r = object : FrameLayout(this) {
            override fun dispatchKeyEvent(e: KeyEvent): Boolean {
                if (e.keyCode == KeyEvent.KEYCODE_BACK) {
                    if (e.action == KeyEvent.ACTION_UP) { if (popup != null) pageHost.closePopup() else send(R_BACK) }
                    return true
                }
                return super.dispatchKeyEvent(e)
            }
        }
        content = FrameLayout(this).apply { setBackgroundColor(Color.parseColor("#05080F")) }
        holder = FrameLayout(this)
        content.addView(holder, FrameLayout.LayoutParams(-1, -1))
        strip = View(this)
        content.addView(strip, FrameLayout.LayoutParams(-1, dp(3), Gravity.TOP))

        labelView = TextView(this).apply {
            setTextColor(Color.WHITE); setBackgroundColor(Color.BLACK); typeface = Typeface.DEFAULT_BOLD; textSize = 26f
            setPadding(dp(6), 0, dp(6), 0); visibility = View.GONE
            setOnClickListener { send(R_MENU) }
        }
        content.addView(labelView, FrameLayout.LayoutParams(-2, -2, Gravity.TOP or Gravity.START).apply { setMargins(dp(6), dp(8), 0, 0) })

        val countBox = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; setBackgroundColor(Color.BLACK); setPadding(dp(6), 0, dp(6), 0); gravity = Gravity.BOTTOM
        }
        countBox.addView(TextView(this).apply { text = "COUNT"; textSize = 9f; setTextColor(Color.LTGRAY); setPadding(0, 0, dp(4), dp(6)) })
        countText = TextView(this).apply { text = "00000"; textSize = 26f; setTextColor(Color.WHITE); typeface = Typeface.DEFAULT_BOLD }
        countBox.addView(countText)
        content.addView(countBox, FrameLayout.LayoutParams(-2, -2, Gravity.TOP or Gravity.END).apply { setMargins(0, dp(8), dp(6), 0) })

        markerLayer = FrameLayout(this)
        content.addView(markerLayer, FrameLayout.LayoutParams(-1, -1))

        // 跑的時候鎖住：手碰到不會干擾自動點擊；點一下＝那一格的選單
        shield = View(this).apply {
            visibility = View.GONE
            setOnTouchListener { _, e -> if (e.actionMasked == MotionEvent.ACTION_UP) send(R_MENU); true }
        }
        content.addView(shield, FrameLayout.LayoutParams(-1, -1))

        popupBox = FrameLayout(this).apply { visibility = View.GONE; setBackgroundColor(Color.parseColor("#CC000000")) }
        content.addView(popupBox, FrameLayout.LayoutParams(-1, -1))

        r.addView(content, FrameLayout.LayoutParams(1, 1))
        root = r
        try { wm.addView(r, lp) } catch (e: Exception) { log("懸浮視窗開不起來：${e.message}") }
        setStatus(0)
    }

    private fun layout(x: Int, y: Int, w: Int, h: Int, scale: Float, visible: Boolean, focusable: Boolean, touchable: Boolean) {
        val r = root ?: return
        if (w <= 0 || h <= 0) return
        if (w != curW || h != curH) {
            curW = w; curH = h
            content.layoutParams = (content.layoutParams as FrameLayout.LayoutParams).apply { width = w; height = h }
        }
        curScale = scale
        applyZoom()
        content.pivotX = 0f; content.pivotY = 0f
        content.scaleX = scale; content.scaleY = scale
        lp.x = x; lp.y = y
        lp.width = (w * scale).toInt().coerceAtLeast(1); lp.height = (h * scale).toInt().coerceAtLeast(1)
        lp.alpha = if (visible) 1f else 0f
        var f = lp.flags
        f = if (visible && touchable) f and WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE.inv() else f or WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
        f = if (visible && focusable) f and WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE.inv() else f or WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
        lp.flags = f
        try { wm.updateViewLayout(r, lp) } catch (_: Exception) { }
    }

    /**
     * 電腦版網頁在 Firefox 裡固定用 980 寬排版（再縮成格子大小），所以只改畫面大小是放大不了的（V1.1.3～1.1.5 的縮放沒效就是這樣）。
     * 改成直接告訴 Firefox 網頁要多寬：150% ＝ 980 ÷ 1.5。每格是自己的 Firefox，所以每格可以不一樣。
     * Firefox 不接受比格子還窄的寬度，那種情況就把畫面排小一點再放大顯示。
     */
    private fun applyZoom() {
        if (root == null || curW <= 0) return
        if (desktop) {
            val want = BASE_WIDTH / zoom
            val cellDp = curW / density
            viewScale = if (want >= cellDp) 1f else cellDp / want
            setPageWidth(want.toInt())
        } else viewScale = zoom
        placeHolder()
    }

    private fun placeHolder() {
        val lp2 = holder.layoutParams as FrameLayout.LayoutParams
        val w = (curW / viewScale).toInt(); val h = (curH / viewScale).toInt() - nudge
        if (lp2.width != w || lp2.height != h) { lp2.width = w; lp2.height = h; holder.layoutParams = lp2 }
        holder.pivotX = 0f; holder.pivotY = 0f
        holder.scaleX = viewScale; holder.scaleY = viewScale
    }

    private fun setPageWidth(w: Int) {
        if (runtime == null || w == pageWidth) return
        pageWidth = w
        GeckoPreferenceController.setGeckoPref("browser.viewport.desktopWidth", w, GeckoPreferenceController.PREF_BRANCH_DEFAULT).accept({
            // 畫面大小動 1 點再還原，Firefox 才會馬上重新排版（不用重新整理，遊戲不會斷）
            main.postDelayed({ if (root != null) { nudge = 1; placeHolder() } }, 200)
            main.postDelayed({ if (root != null) { nudge = 0; placeHolder() } }, 700)
        }, { e -> log("縮放設定失敗：${e?.message}") })
    }

    private fun setLabel(t: String) {
        if (root == null) return
        labelView.text = t
        labelView.visibility = if (t.isBlank()) View.GONE else View.VISIBLE
    }

    /** 0＝沒開、1＝載入中（黃）、2＝正常（綠）、3＝失敗（紅） */
    private fun setStatus(s: Int) {
        if (root == null) return
        strip.setBackgroundColor(when (s) { 1 -> Color.parseColor("#F59E0B"); 2 -> Color.parseColor("#22C55E"); 3 -> Color.parseColor("#EF4444"); else -> Color.TRANSPARENT })
    }

    // ------------------------------------------------------------------ 觸控（主程式的點擊引擎送過來）
    private fun touch(action: Int, x: Float, y: Float, down: Long) {
        val v = page?.view ?: return
        val props = arrayOf(MotionEvent.PointerProperties().apply { id = 0; toolType = MotionEvent.TOOL_TYPE_FINGER })
        // 格子上的位置 → 網頁畫面上的位置（有縮放的話要換算）
        val coords = arrayOf(MotionEvent.PointerCoords().apply { this.x = x / viewScale; this.y = y / viewScale; pressure = 1f; size = 1f })
        val ev = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, 1, props, coords, 0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0)
        v.dispatchTouchEvent(ev)
        ev.recycle()
    }

    private fun evalInfo(id: String) {
        val p = page
        if (p == null) { send(R_EVAL) { putString("id", id); putString("text", "（這格沒開）") }; return }
        p.session.userAgent.accept({ ua ->
            main.post { send(R_EVAL) { putString("id", id); putString("text", "標題：${p.title}\n瀏覽器資訊：$ua\n核心：Firefox（這一格自己的程序）") } }
        }, { main.post { send(R_EVAL) { putString("id", id); putString("text", "標題：${p.title}") } } })
    }

    // ------------------------------------------------------------------ 位置圓點（可拖曳）
    private fun showMarkers(json: String) {
        if (root == null) return
        markerLayer.removeAllViews()
        val arr = JSONArray(json)
        for (i in 0 until arr.length()) {
            val o = arr.getJSONObject(i)
            val name = o.optString("name", "${i + 1}")
            val size = dp(34)
            val dot = TextView(this).apply {
                text = name; setTextColor(Color.WHITE); textSize = 12f; gravity = Gravity.CENTER; typeface = Typeface.DEFAULT_BOLD
                background = GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setColor(if (name.endsWith("′")) Color.parseColor("#CC38BDF8") else Color.parseColor("#CCF43F5E"))
                    setStroke(dp(2), Color.WHITE)
                }
            }
            markerLayer.addView(dot, FrameLayout.LayoutParams(size, size))
            val dx = o.getDouble("dx"); val dy = o.getDouble("dy")
            markerLayer.post {
                dot.x = markerLayer.width - dp(dx) - size / 2f
                dot.y = markerLayer.height - dp(dy) - size / 2f
            }
            var ox = 0f; var oy = 0f; var sx = 0f; var sy = 0f
            dot.setOnTouchListener { v, e ->
                val s = if (curScale > 0) curScale else 1f
                when (e.actionMasked) {
                    MotionEvent.ACTION_DOWN -> { sx = e.rawX; sy = e.rawY; ox = v.x; oy = v.y }
                    MotionEvent.ACTION_MOVE -> {
                        v.x = (ox + (e.rawX - sx) / s).coerceIn(-size / 2f, markerLayer.width - size / 2f)
                        v.y = (oy + (e.rawY - sy) / s).coerceIn(-size / 2f, markerLayer.height - size / 2f)
                    }
                    MotionEvent.ACTION_UP -> {
                        val cx = v.x + size / 2f; val cy = v.y + size / 2f
                        send(R_MARKER) {
                            putInt("i", i)
                            putDouble("dx", Math.round((markerLayer.width - cx) / density * 10) / 10.0)
                            putDouble("dy", Math.round((markerLayer.height - cy) / density * 10) / 10.0)
                        }
                    }
                }
                true
            }
        }
    }

    // ------------------------------------------------------------------ 結束（換帳號、關格子）：整個程序收掉，記憶體全部還回去
    private var quitting = false
    private fun quit() {
        if (quitting) return
        quitting = true
        log("關閉（釋放記憶體）")
        try { popup?.close() } catch (_: Exception) { }
        try { page?.close() } catch (_: Exception) { }
        root?.let { try { wm.removeView(it) } catch (_: Exception) { } }
        root = null
        stopSelf()
        main.postDelayed({ Process.killProcess(Process.myPid()) }, 400)
    }

    companion object {
        const val OPEN = 1; const val NAV = 2; const val RELOAD = 3; const val LAYOUT = 4; const val LABEL = 5; const val COUNT = 6
        const val TOUCH = 7; const val MARKERS = 8; const val HIDE_MARKERS = 9; const val LOCK = 10; const val EVAL = 11; const val QUIT = 12; const val ZOOM = 13
        const val BASE_WIDTH = 980f
        const val R_START = 101; const val R_PAGE = 102; const val R_ACT = 103; const val R_MENU = 104; const val R_BACK = 105
        const val R_MARKER = 106; const val R_EVAL = 107; const val R_GONE = 108
    }
}

// 每一個是一個獨立的程序（AndroidManifest 裡 process=":c0"…":c11"）
class CellHost0 : CellHostService()
class CellHost1 : CellHostService()
class CellHost2 : CellHostService()
class CellHost3 : CellHostService()
class CellHost4 : CellHostService()
class CellHost5 : CellHostService()
class CellHost6 : CellHostService()
class CellHost7 : CellHostService()
class CellHost8 : CellHostService()
class CellHost9 : CellHostService()
class CellHost10 : CellHostService()
class CellHost11 : CellHostService()
