package com.tpc.griddeck

import android.annotation.SuppressLint
import android.graphics.Color
import android.graphics.PixelFormat
import android.graphics.drawable.GradientDrawable
import android.text.TextUtils
import android.view.Gravity
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.webkit.ConsoleMessage
import android.webkit.JsPromptResult
import android.webkit.JsResult
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONObject

/**
 * 懸浮視窗：上面是主控列（網頁套件，可熱更新），下面是格子。
 * 全螢幕模式＝蓋滿整個畫面；迷你模式＝縮成小浮窗（格子照常在跑、照常被點），可以拖來拖去。
 */
@SuppressLint("SetJavaScriptEnabled", "ClickableViewAccessibility")
class Overlay(val svc: GridService) {
    private val wm = svc.getSystemService(WindowManager::class.java)
    private val density = svc.resources.displayMetrics.density
    fun dp(v: Number) = (v.toFloat() * density).toInt()

    /** 返回鍵：有彈出視窗先關它；設定面板開著就關面板；不然縮成迷你浮窗 */
    val root = object : FrameLayout(svc) {
        override fun dispatchKeyEvent(e: KeyEvent): Boolean {
            if (e.keyCode == KeyEvent.KEYCODE_BACK) { if (e.action == KeyEvent.ACTION_UP) onBack(); return true }
            return super.dispatchKeyEvent(e)
        }

        // 迷你小窗：就算手指按在「⏸ － ＋ ⤢」這些按鈕上，拖超過一小段就當成拖曳（不算按按鈕）。
        // 小窗收到螢幕左邊只剩一小條時，露出來的剛好是按鈕，這樣才抓得回來。
        private val drag by lazy { dragger() }
        private var downX = 0f; private var downY = 0f
        override fun onInterceptTouchEvent(e: MotionEvent): Boolean {
            if (!mini) return false
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { downX = e.rawX; downY = e.rawY; drag.onTouch(this, e) }
                MotionEvent.ACTION_MOVE -> if (Math.abs(e.rawX - downX) > dp(10) || Math.abs(e.rawY - downY) > dp(10)) return true
            }
            return false
        }
        override fun onTouchEvent(e: MotionEvent): Boolean = if (mini) drag.onTouch(this, e) else super.onTouchEvent(e)
    }
    private var popupClose: (() -> Unit)? = null

    fun backKey() = onBack()

    /** 每格的 Firefox 小視窗要不要露出來：設定、對話框是疊在最上面的懸浮窗，格子照樣看得到；只有 Android 內建核心的彈出視窗要藏 */
    fun remoteVisible() = attached && popupHost.visibility != View.VISIBLE
    fun scaleNow() = if (mini) miniNow() else 1f

    /** 迷你浮窗現在的縮放：螢幕轉直向變窄時，太大就自動縮到放得下（等比例，不影響點擊位置） */
    private fun miniNow(): Float {
        if (fullW <= 0 || fullH <= 0) return miniScale
        val (sw, sh) = fullScreenSize()
        return minOf(miniScale, sw.toFloat() / fullW, (sh - dp(miniBarDp)).toFloat() * 0.9f / fullH)
    }

    // 橫向、直向各記一個位置，轉來轉去都回到原來的地方
    private fun miniKey(k: String): String { val (sw, sh) = fullScreenSize(); return if (sw >= sh) k else k + "P" }
    private fun loadMiniPos() {
        lp.x = App.prefs().getInt(miniKey("miniX"), dp(24)); lp.y = App.prefs().getInt(miniKey("miniY"), dp(120))
    }
    /** 小窗可以拖到螢幕邊邊收起來，但至少留約 1 公分看得到、抓得回來（轉直向也一樣） */
    private var scrW = 0; private var scrH = 0
    private fun clampMini(fresh: Boolean = true) {
        if (fresh || scrW <= 0) { val s = fullScreenSize(); scrW = s.first; scrH = s.second }   // 拖的過程中不重問螢幕大小
        val keep = dp(63)   // 63dp ≈ 1 公分
        val left = keep - lp.width; val right = maxOf(left, scrW - keep)
        val top = insetTop.coerceAtLeast(0); val bottom = maxOf(top, scrH - insetBottom - keep)
        lp.x = lp.x.coerceIn(left, right)      // 左右：可以收到只剩 1 公分
        lp.y = lp.y.coerceIn(top, bottom)      // 上面不躲到狀態列後面；下面留上面那一條（在按鍵列上方）
    }
    fun syncRemotes() { grid.post { cells.values.forEach { it.syncRemote() } } }

    /** 返回鍵＝回到上一個畫面：關彈出視窗 → 關設定／對話框 → 取消放大 → 最後問你要縮成迷你還是結束 */
    private fun onBack() {
        when {
            popupHost.visibility == View.VISIBLE -> { popupClose?.invoke(); hidePopup() }
            expanded -> svc.bridge.emit("back", JSONObject())
            focus >= 0 -> { focusCell(-1); svc.bridge.emit("unfocus", JSONObject()) }
            !mini -> svc.bridge.emit("exitAsk", JSONObject())
        }
    }

    /** 按主畫面鍵（或最近使用的 App）：自動縮成迷你浮窗，照樣在跑 */
    private val homeKey = object : android.content.BroadcastReceiver() {
        override fun onReceive(c: android.content.Context, i: android.content.Intent) {
            val r = i.getStringExtra("reason") ?: return
            if ((r == "homekey" || r == "recentapps") && !mini) { Lg.w("按了主畫面鍵，縮成迷你"); setMini(true) }
        }
    }
    val grid = FrameLayout(svc)
    val control = WebView(svc)

    /**
     * 主控列自己一個懸浮視窗（底是透明的）：平常只有上面一條；打開設定或詢問視窗時變成整個畫面，
     * 疊在所有格子上面，後面的格子還看得到（只是淡化）。
     */
    private val ctl = object : FrameLayout(svc) {
        override fun dispatchKeyEvent(e: KeyEvent): Boolean {
            if (e.keyCode == KeyEvent.KEYCODE_BACK) { if (e.action == KeyEvent.ACTION_UP) onBack(); return true }
            return super.dispatchKeyEvent(e)
        }
    }
    private val ctlLp = WindowManager.LayoutParams(
        1, 1, WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
        WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS or
            WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL or WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or
            WindowManager.LayoutParams.FLAG_HARDWARE_ACCELERATED,
        PixelFormat.TRANSLUCENT
    ).apply { gravity = Gravity.TOP or Gravity.START; softInputMode = WindowManager.LayoutParams.SOFT_INPUT_ADJUST_NOTHING }
    private var ctlUnder = false   // 有新的格子視窗疊到主控列上面了
    private val raiseLater = Runnable { raiseControl() }

    /** 後加的懸浮視窗會疊在上面，所以有新格子時，把主控列拿下來再放一次 */
    private fun raiseControl() {
        root.removeCallbacks(raiseLater)
        if (!attached || !ctlUnder) return
        ctlUnder = false
        try { wm.removeViewImmediate(ctl) } catch (_: Exception) { }
        try { wm.addView(ctl, ctlLp) } catch (e: Exception) { Lg.w("主控列疊不上去：${e.message}") }
    }

    fun cellWindowUp() {
        ctlUnder = true
        if (expanded && !mini) raiseControl() else { root.removeCallbacks(raiseLater); root.postDelayed(raiseLater, 1200) }
    }

    private fun updateCtl() {
        val full = fullScreenSize()
        val t = if (padTopOverride >= 0) dp(padTopOverride) else insetTop
        val b = if (padBottomOverride >= 0) dp(padBottomOverride) else insetBottom
        ctlLp.width = full.first
        ctlLp.x = 0; ctlLp.y = t
        ctlLp.height = if (expanded && !mini) (full.second - t - b).coerceAtLeast(dp(barDp)) else dp(barDp)
        ctlLp.alpha = if (mini) 0f else 1f
        val nf = WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE; val nt = WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE
        ctlLp.flags = if (expanded && !mini) ctlLp.flags and nf.inv() else ctlLp.flags or nf
        ctlLp.flags = if (mini) ctlLp.flags or nt else ctlLp.flags and nt.inv()
        if (attached) try { wm.updateViewLayout(ctl, ctlLp) } catch (_: Exception) { }
    }
    private val miniBar = LinearLayout(svc)
    private val miniText = TextView(svc)
    private val shield = View(svc)
    val popupHost = FrameLayout(svc)
    val cells = HashMap<Int, CellView>()

    var cols = 2; var rows = 2; var gapDp = 2; var focus = -1
    var mini = false; private set
    private var expanded = false
    private var imeH = 0
    private var barDp = 52
    private var miniScale = App.prefs().getFloat("miniScale", 0.32f)
    private var fullW = 0; private var fullH = 0
    private val miniBarDp = 52
    private var attached = false
    private var locked = false
    // 全螢幕時要避開：上面的狀態列（時間、電量）、下面的按鍵列（返回、主頁）
    private var insetTop = sysDimen("status_bar_height")
    private var insetBottom = sysDimen("navigation_bar_height")

    private fun sysDimen(name: String): Int {
        val id = svc.resources.getIdentifier(name, "dimen", "android")
        return if (id > 0) svc.resources.getDimensionPixelSize(id) else 0
    }

    // 介面（網頁套件）可以調的外觀設定，之後改這些不用重裝 App：上下留白（-1＝自動）、底色
    private var padTopOverride = -1
    private var padBottomOverride = -1

    fun windowOpts(j: JSONObject) {
        padTopOverride = j.optInt("padTop", padTopOverride)
        padBottomOverride = j.optInt("padBottom", padBottomOverride)
        if (j.has("bg")) try { (root.background as? GradientDrawable)?.setColor(Color.parseColor(j.getString("bg"))) } catch (_: Exception) { }
        applyMode()
    }

    private fun applyPadding() {
        val t = if (padTopOverride >= 0) dp(padTopOverride) else insetTop
        val b = if (padBottomOverride >= 0) dp(padBottomOverride) else insetBottom
        if (mini) root.setPadding(0, 0, 0, 0) else root.setPadding(0, t, 0, b)
    }
    private var cellW = 0; private var cellH = 0

    private val lp = WindowManager.LayoutParams(
        WindowManager.LayoutParams.MATCH_PARENT, WindowManager.LayoutParams.MATCH_PARENT,
        WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
        WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN or WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS or WindowManager.LayoutParams.FLAG_HARDWARE_ACCELERATED,
        PixelFormat.TRANSLUCENT
    ).apply {
        gravity = Gravity.TOP or Gravity.START
        softInputMode = WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE
    }

    init {
        grid.setBackgroundColor(Color.BLACK)
        root.addView(grid, FrameLayout.LayoutParams(-1, -1).apply { topMargin = dp(barDp) })

        setupControl()
        ctl.addView(control, FrameLayout.LayoutParams(-1, -1))
        // 鍵盤跳出來時告訴介面，把設定視窗往上縮，打字的格子才不會被擋住
        ctl.setOnApplyWindowInsetsListener { _, ins ->
            if (android.os.Build.VERSION.SDK_INT >= 30) {
                val h = (ins.getInsets(android.view.WindowInsets.Type.ime()).bottom - insetBottom).coerceAtLeast(0)
                if (h != imeH) { imeH = h; svc.bridge.emit("ime", JSONObject().put("h", (h / density).toInt())) }
            }
            ins
        }

        setupMiniBar()
        root.addView(miniBar, FrameLayout.LayoutParams(-1, dp(miniBarDp)))
        miniBar.visibility = View.GONE

        // 迷你模式時蓋在格子上面：擋掉誤觸，拖它也能移動浮窗（自動點擊是直接送進網頁，不受影響）
        shield.visibility = View.GONE
        val drag = dragger()
        shield.setOnTouchListener { v, e ->
            if (mini) return@setOnTouchListener drag.onTouch(v, e)
            // 全螢幕鎖住時：手碰不到網頁（不會干擾自動點擊）；點一下＝打開那一格的選單
            if (e.actionMasked == MotionEvent.ACTION_UP) {
                val slot = slotAt(e.x, e.y)
                if (slot >= 0) svc.bridge.emit("cellmenu", JSONObject().put("slot", slot))
            }
            true
        }
        root.addView(shield, 1, FrameLayout.LayoutParams(-1, -1).apply { topMargin = dp(miniBarDp) })   // 在格子上面、主控列下面

        popupHost.visibility = View.GONE
        popupHost.setBackgroundColor(Color.parseColor("#CC000000"))
        root.addView(popupHost, FrameLayout.LayoutParams(-1, -1))

        root.setOnApplyWindowInsetsListener { _, ins ->
            val t: Int; val b: Int
            if (android.os.Build.VERSION.SDK_INT >= 30) {
                // 用「不管現在有沒有顯示」的大小：按鍵列一下出現一下消失時，格子才不會跟著跳
                val i = ins.getInsetsIgnoringVisibility(android.view.WindowInsets.Type.systemBars()); t = i.top; b = i.bottom
            } else {
                @Suppress("DEPRECATION") run { t = ins.systemWindowInsetTop; b = ins.systemWindowInsetBottom }
            }
            if ((t > 0 || b > 0) && (t != insetTop || b != insetBottom)) { insetTop = t; insetBottom = b; applyPadding(); updateCtl() }
            ins
        }
        applyPadding()

        grid.addOnLayoutChangeListener { _, l, t, r, b, ol, ot, or, ob ->
            if (!mini && (r - l != or - ol || b - t != ob - ot)) grid.post { layoutCells() }
        }
    }

    // ------------------------------------------------------------------ 主控列（網頁套件）
    private fun setupControl() {
        control.setBackgroundColor(Color.TRANSPARENT)
        control.settings.javaScriptEnabled = true
        control.settings.domStorageEnabled = true
        @Suppress("DEPRECATION")
        control.settings.allowFileAccess = true
        control.addJavascriptInterface(svc.bridge, "GDN")
        control.webChromeClient = object : WebChromeClient() {
            override fun onConsoleMessage(m: ConsoleMessage): Boolean {
                if (m.messageLevel() == ConsoleMessage.MessageLevel.ERROR) Lg.w("[介面錯誤] ${m.message()} @${m.lineNumber()}")
                return true
            }
            override fun onJsAlert(v: WebView?, u: String?, msg: String?, r: JsResult): Boolean { r.confirm(); return true }
            override fun onJsConfirm(v: WebView?, u: String?, msg: String?, r: JsResult): Boolean { r.confirm(); return true }
            override fun onJsPrompt(v: WebView?, u: String?, msg: String?, d: String?, r: JsPromptResult): Boolean { r.cancel(); return true }
        }
        control.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, req: WebResourceRequest): Boolean {
                val u = req.url.toString()
                if (u.startsWith("http")) { svc.bridge.openUrl(u); return true }
                return false
            }
        }
        reloadControl()
    }

    fun reloadControl() { control.loadUrl(Updater.controlUrl(svc)) }

    fun setBar(dpH: Int) { barDp = dpH; applyMode() }
    fun expand(on: Boolean) {
        expanded = on
        if (on && ctlUnder) { updateCtl(); raiseControl() } else updateCtl()
    }

    // ------------------------------------------------------------------ 迷你浮窗
    private fun setupMiniBar() {
        miniBar.orientation = LinearLayout.HORIZONTAL
        miniBar.gravity = Gravity.CENTER_VERTICAL
        miniBar.setBackgroundColor(Color.parseColor("#111A2E"))
        miniBar.setPadding(dp(8), 0, dp(4), 0)
        miniText.setTextColor(Color.WHITE)
        miniText.textSize = 11f
        miniText.maxLines = 3
        miniText.setLineSpacing(0f, 0.95f)
        miniText.ellipsize = TextUtils.TruncateAt.END
        miniText.text = "GridDeck"
        miniBar.addView(miniText, LinearLayout.LayoutParams(0, -1, 1f).apply { }.also { miniText.gravity = Gravity.CENTER_VERTICAL })
        fun btn(t: String, click: () -> Unit) = TextView(svc).apply {
            text = t; setTextColor(Color.WHITE); textSize = 16f; gravity = Gravity.CENTER
            setPadding(dp(10), 0, dp(10), 0)
            setOnClickListener { click() }
            miniBar.addView(this, LinearLayout.LayoutParams(-2, -1))
        }
        btn("⏸") { svc.bridge.emit("cmd", JSONObject().put("cmd", "pause")) }
        btn("－") { resizeMini(-0.04f) }
        btn("＋") { resizeMini(0.04f) }
        btn("⤢") { setMini(false) }
        miniBar.setOnTouchListener(dragger())
        val bg = GradientDrawable().apply { cornerRadius = dp(10).toFloat(); setColor(Color.BLACK) }
        root.background = bg
    }

    private fun dragger(): View.OnTouchListener {
        var sx = 0f; var sy = 0f; var ox = 0; var oy = 0
        return View.OnTouchListener { _, e ->
            if (!mini) return@OnTouchListener false
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { sx = e.rawX; sy = e.rawY; ox = lp.x; oy = lp.y; scrW = 0 }
                MotionEvent.ACTION_MOVE -> {
                    lp.x = ox + (e.rawX - sx).toInt(); lp.y = oy + (e.rawY - sy).toInt()
                    clampMini(false)
                    update()
                }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                    clampMini(); update()
                    App.prefs().edit().putInt(miniKey("miniX"), lp.x).putInt(miniKey("miniY"), lp.y).apply()
                }
            }
            true
        }
    }

    private fun resizeMini(d: Float) {
        miniScale = (miniNow() + d).coerceIn(0.15f, 0.8f)
        App.prefs().edit().putFloat("miniScale", miniScale).apply()
        applyMode()
    }

    fun setMini(on: Boolean) {
        if (on == mini) return
        if (on && (fullW <= 0 || fullH <= 0)) { fullW = grid.width; fullH = grid.height }
        mini = on
        if (on) loadMiniPos()
        applyMode()
        svc.bridge.emit("mini", JSONObject().put("on", on))
    }

    private fun applyMode() {
        val glp = grid.layoutParams as FrameLayout.LayoutParams
        if (mini) {
            miniBar.visibility = View.VISIBLE
            shield.visibility = View.VISIBLE
            glp.width = fullW; glp.height = fullH; glp.topMargin = dp(miniBarDp)
            grid.pivotX = 0f; grid.pivotY = 0f
            val k = miniNow()
            grid.scaleX = k; grid.scaleY = k
            lp.width = (fullW * k).toInt().coerceAtLeast(dp(220))
            lp.height = (fullH * k).toInt() + dp(miniBarDp)
            clampMini()
            // 邊邊那一條往回拖時，不要被系統當成「返回」手勢
            if (android.os.Build.VERSION.SDK_INT >= 29)
                root.systemGestureExclusionRects = listOf(android.graphics.Rect(0, 0, lp.width, lp.height))
            lp.flags = lp.flags or WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
            root.clipToOutline = true
        } else {
            miniBar.visibility = View.GONE
            shield.visibility = if (locked) View.VISIBLE else View.GONE
            grid.scaleX = 1f; grid.scaleY = 1f
            glp.width = -1; glp.height = -1; glp.topMargin = dp(barDp)
            // 全螢幕：蓋到整個螢幕（連下面按鍵列後面也是深色底），內容再用 padding 避開狀態列和按鍵列
            val full = fullScreenSize()
            lp.width = full.first; lp.height = full.second
            lp.x = 0; lp.y = 0
            lp.flags = lp.flags and WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE.inv()
            root.clipToOutline = false
        }
        applyPadding()
        grid.layoutParams = glp
        (shield.layoutParams as FrameLayout.LayoutParams).let { it.topMargin = if (mini) dp(miniBarDp) else dp(barDp); shield.layoutParams = it }
        (popupHost.layoutParams as FrameLayout.LayoutParams).let { it.topMargin = if (mini) 0 else dp(barDp); popupHost.layoutParams = it }
        updateCtl()
        update()
        if (!mini) grid.post { layoutCells() }
    }

    fun setProgress(t: String) { miniText.text = t }

    private fun fullScreenSize(): Pair<Int, Int> {
        return if (android.os.Build.VERSION.SDK_INT >= 30) {
            val b = wm.currentWindowMetrics.bounds; Pair(b.width(), b.height())
        } else {
            val m = android.util.DisplayMetrics()
            @Suppress("DEPRECATION") wm.defaultDisplay.getRealMetrics(m)
            Pair(m.widthPixels, m.heightPixels)
        }
    }

    /** 轉橫、轉直時重新蓋滿整個螢幕 */
    fun onRotate() { if (mini) loadMiniPos(); applyMode() }

    fun isLocked() = locked

    /** 影片自動播放開關：重新整理後生效 */
    fun autoplay(on: Boolean) {
        RemoteCell.autoplayOn = on
        cells.values.forEach { it.setAutoplay(on) }
    }

    /** 跑自動點擊時鎖住格子：手碰到也不會干擾（暫停／介入時解開） */
    fun lock(on: Boolean) {
        locked = on
        if (!mini) shield.visibility = if (on) View.VISIBLE else View.GONE
        cells.values.forEach { it.remote?.lock(on) }
    }

    private fun slotAt(x: Float, y: Float): Int {
        if (focus >= 0) return focus
        if (cellW <= 0 || cellH <= 0) return -1
        val g = dp(gapDp)
        val c = (x / (cellW + g)).toInt(); val r = (y / (cellH + g)).toInt()
        return if (c in 0 until cols && r in 0 until rows) r * cols + c else -1
    }

    fun keepScreen(on: Boolean) {
        lp.flags = if (on) lp.flags or WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON
        else lp.flags and WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON.inv()
        update()
    }

    private fun update() {
        if (attached) try { wm.updateViewLayout(root, lp) } catch (_: Exception) { }
        syncRemotes()
    }

    fun show() {
        if (attached) return
        wm.addView(root, lp)
        updateCtl()
        wm.addView(ctl, ctlLp)
        attached = true
        try {
            @Suppress("DEPRECATION")
            androidx.core.content.ContextCompat.registerReceiver(svc, homeKey,
                android.content.IntentFilter(android.content.Intent.ACTION_CLOSE_SYSTEM_DIALOGS),
                androidx.core.content.ContextCompat.RECEIVER_EXPORTED)
        } catch (e: Exception) { Lg.w("主畫面鍵偵測失敗：${e.message}") }
    }

    fun destroy() {
        try { svc.unregisterReceiver(homeKey) } catch (_: Exception) { }
        cells.values.forEach { it.close() }
        root.removeCallbacks(raiseLater)
        if (attached) try { wm.removeViewImmediate(ctl) } catch (_: Exception) { }
        try { ctl.removeAllViews(); control.destroy() } catch (_: Exception) { }
        if (attached) try { wm.removeView(root) } catch (_: Exception) { }
        attached = false
    }

    // ------------------------------------------------------------------ 格子排版
    fun cell(i: Int): CellView = cells.getOrPut(i) {
        CellView(this, i).also { grid.addView(it, FrameLayout.LayoutParams(1, 1)) }
    }

    fun setLayout(c: Int, r: Int, gap: Int) {
        cols = c.coerceIn(1, 6); rows = r.coerceIn(1, 6); gapDp = gap.coerceIn(0, 12)
        layoutCells()
    }

    fun focusCell(i: Int) { focus = i; layoutCells() }

    fun layoutCells() {
        val w = if (mini) fullW else grid.width
        val h = if (mini) fullH else grid.height
        if (w <= 0 || h <= 0) return
        if (!mini) { fullW = w; fullH = h }
        val n = cols * rows
        for (i in 0 until n) cell(i)
        val g = dp(gapDp)
        val cw = (w - g * (cols - 1)) / cols
        val ch = (h - g * (rows - 1)) / rows
        cellW = cw; cellH = ch
        for ((i, c) in cells) {
            val p = c.layoutParams as FrameLayout.LayoutParams
            if (i >= n) { c.visibility = View.GONE; continue }
            if (focus in 0 until n) {
                if (i == focus) { p.width = w; p.height = h; p.leftMargin = 0; p.topMargin = 0; c.visibility = View.VISIBLE; c.bringToFront() }
                else c.visibility = View.INVISIBLE
            } else {
                p.width = cw; p.height = ch
                p.leftMargin = (i % cols) * (cw + g); p.topMargin = (i / cols) * (ch + g)
                c.visibility = View.VISIBLE
            }
            c.layoutParams = p
        }
        syncRemotes()
        svc.bridge.emit("layout", JSONObject().put("w", (cw / density).toInt()).put("h", (ch / density).toInt()))
    }

    // ------------------------------------------------------------------ 彈出視窗（Google 登入等）
    fun showPopup(v: View, onClose: () -> Unit) {
        popupHost.removeAllViews()
        val box = LinearLayout(svc).apply { orientation = LinearLayout.VERTICAL; setBackgroundColor(Color.WHITE) }
        val bar = TextView(svc).apply {
            text = "✕ 關閉這個視窗"; setTextColor(Color.WHITE); textSize = 16f
            setBackgroundColor(Color.parseColor("#111A2E")); gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(14), 0, dp(14), 0)
            setOnClickListener { onClose(); hidePopup() }
        }
        popupClose = onClose
        box.addView(bar, LinearLayout.LayoutParams(-1, dp(44)))
        (v.parent as? ViewGroup)?.removeView(v)
        box.addView(v, LinearLayout.LayoutParams(-1, 0, 1f))
        val m = dp(if (mini) 0 else 24)
        popupHost.addView(box, FrameLayout.LayoutParams(-1, -1).apply { setMargins(m, m, m, m) })
        popupHost.visibility = View.VISIBLE
        if (mini) setMini(false)
        syncRemotes()
    }

    fun hidePopup() { popupHost.removeAllViews(); popupHost.visibility = View.GONE; popupClose = null; syncRemotes() }
}
