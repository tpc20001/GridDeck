package com.tpc.griddeck

import android.annotation.SuppressLint
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.http.SslError
import android.os.Message
import android.os.SystemClock
import android.view.Gravity
import android.view.InputDevice
import android.view.MotionEvent
import android.view.View
import android.webkit.CookieManager
import android.webkit.JsPromptResult
import android.webkit.JsResult
import android.webkit.RenderProcessGoneDetail
import android.webkit.SslErrorHandler
import android.webkit.WebChromeClient
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import androidx.webkit.ProfileStore
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import org.json.JSONObject

/**
 * 一格：一個帳號（Profile）＋一個網頁。沒在用的時候可以整個關掉，只留編號（省記憶體）。
 * 左上角大字編號、右上角 COUNT、上緣狀態色條，都是黑底白字。
 */
@SuppressLint("SetJavaScriptEnabled", "ViewConstructor", "ClickableViewAccessibility")
class CellView(private val ov: Overlay, val slot: Int) : FrameLayout(ov.svc) {
    var web: WebView? = null; private set
    var gk: GeckoPage? = null; private set
    /** 這格有沒有開著網頁（不管用哪個核心） */
    val live get() = web != null || gk != null
    private val pageView: View? get() = web ?: gk?.view
    var profile = ""; private set
    var url = ""; private set
    var ready = false; private set
    var desktop = true
    var taps = 0; private set
    var lastActivity = 0L; private set
    private var label = ""
    private var muted = false

    private val holder = FrameLayout(context)
    private val placeholder = TextView(context)
    private val labelView = TextView(context)
    private val countWord = TextView(context)
    private val countText = TextView(context)
    private val strip = View(context)
    private val markerLayer = FrameLayout(context)
    private val retry = Runnable { if (!ready && live && url.isNotEmpty()) { Lg.w("[$slot] 斷線重試"); reload() } }

    init {
        setBackgroundColor(Color.parseColor("#05080F"))
        addView(holder, LayoutParams(-1, -1))
        placeholder.setTextColor(Color.parseColor("#64748B"))
        placeholder.textSize = 18f
        placeholder.gravity = Gravity.CENTER
        placeholder.text = "待命"
        addView(placeholder, LayoutParams(-1, -1))
        addView(strip, LayoutParams(-1, ov.dp(3), Gravity.TOP))

        labelView.setTextColor(Color.WHITE)
        labelView.setBackgroundColor(Color.BLACK)
        labelView.typeface = Typeface.DEFAULT_BOLD
        labelView.textSize = 26f
        labelView.setPadding(ov.dp(6), 0, ov.dp(6), 0)
        labelView.visibility = View.GONE
        // 點左上角編號：這一格的選單（放大、重新整理、靜音、關閉）
        labelView.setOnClickListener { ov.svc.bridge.emit("cellmenu", JSONObject().put("slot", slot)) }
        placeholder.setOnClickListener { ov.svc.bridge.emit("cellmenu", JSONObject().put("slot", slot)) }
        addView(labelView, LayoutParams(-2, -2, Gravity.TOP or Gravity.START).apply { setMargins(ov.dp(6), ov.dp(8), 0, 0) })

        val countBox = LinearLayout(context).apply {
            orientation = LinearLayout.HORIZONTAL
            setBackgroundColor(Color.BLACK)
            setPadding(ov.dp(6), 0, ov.dp(6), 0)
            gravity = Gravity.BOTTOM
        }
        countWord.text = "COUNT"; countWord.textSize = 9f; countWord.setTextColor(Color.LTGRAY)
        countWord.setPadding(0, 0, ov.dp(4), ov.dp(6))
        countText.text = "00000"; countText.textSize = 26f; countText.setTextColor(Color.WHITE); countText.typeface = Typeface.DEFAULT_BOLD
        countBox.addView(countWord); countBox.addView(countText)
        addView(countBox, LayoutParams(-2, -2, Gravity.TOP or Gravity.END).apply { setMargins(0, ov.dp(8), ov.dp(6), 0) })

        addView(markerLayer, LayoutParams(-1, -1))
        setStatus(0)
    }

    // ---------------------------------------------------------------- 外觀
    fun setLabel(t: String) {
        label = t
        labelView.text = t
        labelView.visibility = if (t.isBlank()) View.GONE else View.VISIBLE
        if (web == null) placeholder.text = if (t.isBlank()) "待命" else "$t\n待命"
    }

    fun setCount(n: Int) { taps = n.coerceIn(0, 99999); countText.text = String.format("%05d", taps) }

    fun addTap() { taps = if (taps >= 99999) 0 else taps + 1; countText.text = String.format("%05d", taps) }

    /** 0＝沒開、1＝載入中（黃）、2＝正常（綠）、3＝失敗（紅） */
    private fun setStatus(s: Int) {
        strip.setBackgroundColor(when (s) { 1 -> Color.parseColor("#F59E0B"); 2 -> Color.parseColor("#22C55E"); 3 -> Color.parseColor("#EF4444"); else -> Color.TRANSPARENT })
    }

    // ---------------------------------------------------------------- 開／關
    fun open(prof: String, u: String, desk: Boolean) {
        val eng = engine()
        val same = live && prof == profile && desk == desktop && (eng == "gecko") == (gk != null)
        if (same) { if (u != url) navigate(u); return }
        close()
        profile = prof; desktop = desk
        val v: View
        if (eng == "gecko") {
            val g = GeckoPage(this, ov.svc, prof, desk)
            gk = g; v = g.view
        } else {
            val w = makeWeb(prof)
            web = w; v = w
        }
        holder.addView(v, LayoutParams(-1, -1))
        v.alpha = 0f
        v.animate().alpha(1f).setDuration(350).start()
        placeholder.visibility = View.GONE
        Lg.w("[$slot] 開啟（帳號 $prof，${if (eng == "gecko") "Firefox 核心" else "Android 內建核心"}）")
        navigate(u)
    }

    fun navigate(u: String) {
        url = u
        if (!live || u.isBlank()) return
        ready = false; setStatus(1)
        gk?.load(u) ?: web?.loadUrl(u)
    }

    fun reload() { gk?.reload() ?: web?.reload() }

    fun close() {
        removeCallbacks(retry)
        if (!live) return
        val w = web; val g = gk
        web = null; gk = null; ready = false
        holder.removeAllViews()
        if (w != null) try { w.stopLoading(); w.loadUrl("about:blank"); w.destroy() } catch (_: Exception) { }
        g?.close()
        placeholder.visibility = View.VISIBLE
        placeholder.text = if (label.isBlank()) "待命" else "$label\n待命"
        setStatus(0)
        Lg.w("[$slot] 關閉（釋放記憶體）")
    }

    fun setMuted(on: Boolean) {
        muted = on
        web?.evaluateJavascript("document.querySelectorAll('video,audio').forEach(function(m){m.muted=$on});", null)
    }

    fun eval(js: String, cb: (String) -> Unit) {
        val g = gk
        if (g != null) {
            // Firefox 核心不能直接跑 JS：回報標題、網址、瀏覽器資訊
            g.session.userAgent.accept({ ua -> post { cb("標題：${g.title}\n網址：${Lg.safeUrl(url)}\n瀏覽器資訊：$ua\n核心：Firefox（GeckoView）") } },
                { post { cb("標題：${g.title}\n核心：Firefox（GeckoView）") } })
            return
        }
        web?.evaluateJavascript(js) { cb(it ?: "") } ?: cb("（這格沒開）")
    }

    // ---------------------------------------------------------------- Firefox 核心的事件
    fun onActivity() { lastActivity = SystemClock.uptimeMillis() }
    fun onPageStart() { ready = false; setStatus(1); onActivity() }
    fun onPageStop(ok: Boolean) {
        onActivity()
        if (!ok) return   // 失敗會另外走 onPageError
        ready = true; setStatus(2); removeCallbacks(retry)
        ov.svc.bridge.emit("page", JSONObject().put("slot", slot).put("ok", true))
    }
    fun onPageError(what: String, u: String?) {
        ready = false; setStatus(3)
        Lg.w("[$slot] 載入失敗 $what ${Lg.safeUrl(u)}")
        ov.svc.bridge.emit("page", JSONObject().put("slot", slot).put("ok", false))
        removeCallbacks(retry); postDelayed(retry, 15_000)
    }
    fun onEngineCrash(why: String) {
        Lg.w("[$slot] 網頁程序結束（$why），重建這格")
        val p = profile; val u = url
        post { close(); open(p, u, desktop); ov.svc.bridge.emit("crash", JSONObject().put("slot", slot)) }
    }
    private var popup: GeckoPage? = null
    fun showGeckoPopup(p: GeckoPage) {
        closePopup()
        popup = p
        p.attachPopupView()
        ov.showPopup(p.view) { val x = popup; popup = null; x?.close() }
        Lg.w("[$slot] 開彈出視窗（Firefox 核心）")
    }
    fun closePopup() {
        val x = popup ?: return
        popup = null
        post { ov.hidePopup(); x.close() }
    }

    private fun makeWeb(prof: String): WebView {
        val w = WebView(ov.svc)
        applyProfile(w, prof)
        val s = w.settings
        s.javaScriptEnabled = true
        s.domStorageEnabled = true
        @Suppress("DEPRECATION")
        s.databaseEnabled = true
        s.mediaPlaybackRequiresUserGesture = false
        s.setSupportMultipleWindows(true)
        s.javaScriptCanOpenWindowsAutomatically = true
        s.useWideViewPort = true
        s.loadWithOverviewMode = true
        s.builtInZoomControls = true
        s.displayZoomControls = false
        if (desktop) s.userAgentString = DESKTOP_UA
        cookies(w, prof).setAcceptThirdPartyCookies(w, true)
        w.webViewClient = client
        w.webChromeClient = chrome
        return w
    }

    // ---------------------------------------------------------------- 網頁事件
    private val client = object : WebViewClient() {
        override fun onPageStarted(view: WebView, u: String?, favicon: android.graphics.Bitmap?) {
            if (view != web) return
            ready = false; setStatus(1); lastActivity = SystemClock.uptimeMillis()
        }
        override fun onPageFinished(view: WebView, u: String?) {
            if (view != web) return
            ready = true; setStatus(2); lastActivity = SystemClock.uptimeMillis()
            removeCallbacks(retry)
            if (muted) setMuted(true)
            ov.svc.bridge.emit("page", JSONObject().put("slot", slot).put("ok", true))
        }
        override fun onReceivedError(view: WebView, req: WebResourceRequest, err: WebResourceError) {
            if (view != web || !req.isForMainFrame) return
            ready = false; setStatus(3)
            Lg.w("[$slot] 載入失敗 ${err.errorCode} ${Lg.safeUrl(req.url.toString())}")
            ov.svc.bridge.emit("page", JSONObject().put("slot", slot).put("ok", false))
            removeCallbacks(retry); postDelayed(retry, 15_000)
        }
        override fun onReceivedSslError(view: WebView, handler: SslErrorHandler, error: SslError) { handler.cancel() }
        override fun shouldOverrideUrlLoading(view: WebView, req: WebResourceRequest): Boolean {
            val scheme = req.url.scheme ?: return false
            return scheme != "http" && scheme != "https" && scheme != "about" && scheme != "data" && scheme != "blob"
        }
        override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
            Lg.w("[$slot] 網頁程序結束（${if (detail.didCrash()) "當掉" else "被系統收回"}），重建這格")
            if (view == web) {
                val p = profile; val u = url
                web = null
                holder.removeView(view)
                try { view.destroy() } catch (_: Exception) { }
                post { open(p, u, desktop); ov.svc.bridge.emit("crash", JSONObject().put("slot", slot)) }
            } else try { view.destroy() } catch (_: Exception) { }
            return true
        }
    }

    private val chrome = object : WebChromeClient() {
        override fun onProgressChanged(view: WebView?, p: Int) { lastActivity = SystemClock.uptimeMillis() }
        override fun onJsAlert(v: WebView?, u: String?, msg: String?, r: JsResult): Boolean { r.confirm(); return true }
        override fun onJsConfirm(v: WebView?, u: String?, msg: String?, r: JsResult): Boolean { r.confirm(); return true }
        override fun onJsPrompt(v: WebView?, u: String?, msg: String?, d: String?, r: JsPromptResult): Boolean { r.cancel(); return true }
        override fun onCreateWindow(view: WebView, isDialog: Boolean, isUserGesture: Boolean, resultMsg: Message): Boolean {
            val pop = makeWeb(profile)
            pop.webViewClient = object : WebViewClient() {
                override fun onReceivedSslError(v: WebView, h: SslErrorHandler, e: SslError) { h.cancel() }
            }
            pop.webChromeClient = object : WebChromeClient() {
                override fun onCloseWindow(window: WebView) { ov.hidePopup(); try { window.destroy() } catch (_: Exception) { } }
            }
            ov.showPopup(pop) { try { pop.destroy() } catch (_: Exception) { } }
            (resultMsg.obj as WebView.WebViewTransport).webView = pop
            resultMsg.sendToTarget()
            Lg.w("[$slot] 開彈出視窗")
            return true
        }
    }

    // ---------------------------------------------------------------- 觸控（真實觸控事件，送進這格網頁，不動到你的手）
    /** 位置：離格子右下角 dx、dy（dp）。回傳實際送出的像素座標 */
    fun point(dx: Double, dy: Double, jitter: Double): Pair<Float, Float>? {
        val w = pageView ?: return null
        if (w.width <= 0) return null
        var x = w.width - ov.dp(dx).toFloat()
        var y = w.height - ov.dp(dy).toFloat()
        if (jitter > 0) {
            val j = ov.dp(jitter).toFloat()
            x += ((Math.random() * 2 - 1) * j).toFloat(); y += ((Math.random() * 2 - 1) * j).toFloat()
        }
        return Pair(x.coerceIn(1f, w.width - 1f), y.coerceIn(1f, w.height - 1f))
    }

    fun touch(action: Int, x: Float, y: Float, downTime: Long): Boolean {
        val w = pageView ?: return false
        val props = arrayOf(MotionEvent.PointerProperties().apply { id = 0; toolType = MotionEvent.TOOL_TYPE_FINGER })
        val coords = arrayOf(MotionEvent.PointerCoords().apply { this.x = x; this.y = y; pressure = 1f; size = 1f })
        val ev = MotionEvent.obtain(downTime, SystemClock.uptimeMillis(), action, 1, props, coords, 0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0)
        val ok = w.dispatchTouchEvent(ev)
        ev.recycle()
        lastActivity = SystemClock.uptimeMillis()
        return ok
    }

    // ---------------------------------------------------------------- 位置圓點（設定時顯示，可拖曳）
    fun showMarkers(points: List<Pair<Double, Double>>, names: List<String>) {
        markerLayer.removeAllViews()
        for ((i, p) in points.withIndex()) {
            val size = ov.dp(34)
            val dot = TextView(context).apply {
                text = names.getOrElse(i) { "${i + 1}" }
                setTextColor(Color.WHITE); textSize = 12f; gravity = Gravity.CENTER; typeface = Typeface.DEFAULT_BOLD
                background = GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setColor(if (names.getOrElse(i) { "" }.endsWith("′")) Color.parseColor("#CC38BDF8") else Color.parseColor("#CCF43F5E"))
                    setStroke(ov.dp(2), Color.WHITE)
                }
            }
            val lp = LayoutParams(size, size)
            markerLayer.addView(dot, lp)
            markerLayer.post {
                dot.x = width - ov.dp(p.first) - size / 2f
                dot.y = height - ov.dp(p.second) - size / 2f
            }
            var ox = 0f; var oy = 0f; var sx = 0f; var sy = 0f
            dot.setOnTouchListener { v, e ->
                when (e.actionMasked) {
                    MotionEvent.ACTION_DOWN -> { sx = e.rawX; sy = e.rawY; ox = v.x; oy = v.y }
                    MotionEvent.ACTION_MOVE -> {
                        v.x = (ox + e.rawX - sx).coerceIn(-size / 2f, width - size / 2f)
                        v.y = (oy + e.rawY - sy).coerceIn(-size / 2f, height - size / 2f)
                    }
                    MotionEvent.ACTION_UP -> {
                        val cx = v.x + size / 2f; val cy = v.y + size / 2f
                        val d = ov.svc.resources.displayMetrics.density
                        ov.svc.bridge.emit("marker", JSONObject().put("slot", slot).put("i", i)
                            .put("dx", Math.round((width - cx) / d * 10) / 10.0).put("dy", Math.round((height - cy) / d * 10) / 10.0))
                    }
                }
                true
            }
        }
    }

    fun hideMarkers() { markerLayer.removeAllViews() }

    companion object {
        /** 電腦版網頁（跟 Chrome 的「要求電腦版網站」一樣），網頁才不會一直叫你下載 App */
        const val DESKTOP_UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"

        fun multiProfile() = WebViewFeature.isFeatureSupported(WebViewFeature.MULTI_PROFILE)

        fun profileName(p: String) = "gd_" + p.replace(Regex("[^A-Za-z0-9_-]"), "_")

        fun applyProfile(w: WebView, p: String) {
            if (!multiProfile()) return
            val name = profileName(p)
            ProfileStore.getInstance().getOrCreateProfile(name)
            WebViewCompat.setProfile(w, name)
        }

        fun cookies(w: WebView, p: String): CookieManager =
            if (multiProfile()) ProfileStore.getInstance().getOrCreateProfile(profileName(p)).cookieManager
            else CookieManager.getInstance()

        fun deleteProfile(p: String): Boolean {
            GeckoPage.clearData(App.ctx, p)
            return try { multiProfile() && ProfileStore.getInstance().deleteProfile(profileName(p)) } catch (e: Exception) { Lg.w("刪除帳號資料失敗：${e.message}"); false }
        }

        /** 網頁核心："gecko"＝Firefox（預設，Google 可以登入）、"webview"＝Android 內建 */
        fun engine(): String = App.prefs().getString("engine", "gecko") ?: "gecko"
    }
}
