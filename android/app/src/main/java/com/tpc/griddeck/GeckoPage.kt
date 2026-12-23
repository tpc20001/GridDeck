package com.tpc.griddeck

import android.content.Context
import org.mozilla.geckoview.AllowOrDeny
import org.mozilla.geckoview.GeckoResult
import org.mozilla.geckoview.GeckoPreferenceController
import org.mozilla.geckoview.GeckoRuntime
import org.mozilla.geckoview.GeckoSession
import org.mozilla.geckoview.GeckoSessionSettings
import org.mozilla.geckoview.GeckoView
import org.mozilla.geckoview.WebRequestError

/**
 * Firefox 核心（GeckoView）的一個網頁。現在只在「格子程序」（CellHostService，每格自己一個程序）裡用：
 * Firefox 核心一個程序只能好好跑一個畫面，所以每一格都是一個獨立的 Firefox。
 * Google 不讓 App 內建的 Android WebView 登入；Firefox 是完整的瀏覽器，Google 允許用它登入。
 */
class GeckoPage(
    private val host: Host,
    ctx: Context,
    private val runtime: GeckoRuntime,
    val profile: String,
    private val desktop: Boolean,
    private val isPopup: Boolean = false,
) {
    companion object {
        /** 影片自動播放（設定裡的開關；每個格子程序各自一份） */
        @Volatile var autoplay = true

        private fun isAutoplay(p: GeckoSession.PermissionDelegate.ContentPermission) =
            p.permission == GeckoSession.PermissionDelegate.PERMISSION_AUTOPLAY_AUDIBLE ||
                p.permission == GeckoSession.PermissionDelegate.PERMISSION_AUTOPLAY_INAUDIBLE

        /** 換設定：Firefox 會記住每個網站以前的答案，所以記住的也要一起改。重新整理後生效 */
        fun applyAutoplay(rt: GeckoRuntime, on: Boolean, log: (String) -> Unit) {
            autoplay = on
            val br = GeckoPreferenceController.PREF_BRANCH_DEFAULT
            val fail = { e: Throwable? -> log("自動播放設定失敗：${e?.message}") }
            GeckoPreferenceController.setGeckoPref("media.autoplay.default", if (on) 0 else 5, br).accept({ }, { fail(it) })
            // 關掉時：只有真的用手點影片才播，自動點擊點到別的地方不會讓它自己播起來
            GeckoPreferenceController.setGeckoPref("media.autoplay.blocking_policy", if (on) 0 else 2, br).accept({ }, { fail(it) })
            val v = if (on) GeckoSession.PermissionDelegate.ContentPermission.VALUE_ALLOW else GeckoSession.PermissionDelegate.ContentPermission.VALUE_DENY
            rt.storageController.allPermissions.accept({ list -> list?.filter { isAutoplay(it) }?.forEach { rt.storageController.setPermission(it, v) } }, { fail(it) })
        }
    }

    interface Host {
        fun onPageStart()
        fun onPageStop(ok: Boolean)
        fun onPageError(what: String, url: String?)
        fun onActivity()
        fun onEngineCrash(why: String)
        fun showPopup(p: GeckoPage)
        fun closePopup()
        fun log(msg: String)
    }

    val session: GeckoSession
    /**
     * 每一格都要像「正在用的那一頁」：同時只有一個視窗能有焦點，其他格的網頁會以為你離開了，
     * 遊戲就自己暫停、或不收點擊。所以不管哪個視窗有焦點，都告訴網頁它是有焦點的。
     */
    val view: GeckoView = object : GeckoView(ctx) {
        override fun onWindowFocusChanged(has: Boolean) { super.onWindowFocusChanged(has); keepAwake() }
    }
    fun keepAwake() {
        if (!session.isOpen) return
        session.setFocused(true)
        session.setPriorityHint(GeckoSession.PRIORITY_HIGH)
    }
    var title = ""; private set
    @Volatile private var canBack = false

    private val settings: GeckoSessionSettings = GeckoSessionSettings.Builder()
        .contextId("gd_" + profile.replace(Regex("[^A-Za-z0-9_-]"), "_"))
        .usePrivateMode(false)
        .useTrackingProtection(false)
        .userAgentMode(if (desktop) GeckoSessionSettings.USER_AGENT_MODE_DESKTOP else GeckoSessionSettings.USER_AGENT_MODE_MOBILE)
        .viewportMode(if (desktop) GeckoSessionSettings.VIEWPORT_MODE_DESKTOP else GeckoSessionSettings.VIEWPORT_MODE_MOBILE)
        .build()

    init {
        session = GeckoSession(settings)
        session.progressDelegate = object : GeckoSession.ProgressDelegate {
            override fun onPageStart(s: GeckoSession, url: String) { if (!isPopup) host.onPageStart() }
            override fun onPageStop(s: GeckoSession, success: Boolean) { keepAwake(); if (!isPopup) host.onPageStop(success) }
            override fun onProgressChange(s: GeckoSession, progress: Int) { if (!isPopup) host.onActivity() }
        }
        // 影片、聲音能不能自動播放看設定（autoplay）；其他權限（位置、相機、通知）照樣拒絕
        session.permissionDelegate = object : GeckoSession.PermissionDelegate {
            override fun onContentPermissionRequest(s: GeckoSession, perm: GeckoSession.PermissionDelegate.ContentPermission): GeckoResult<Int>? {
                val ok = autoplay && isAutoplay(perm)
                return GeckoResult.fromValue(if (ok) GeckoSession.PermissionDelegate.ContentPermission.VALUE_ALLOW else GeckoSession.PermissionDelegate.ContentPermission.VALUE_DENY)
            }
        }
        session.contentDelegate = object : GeckoSession.ContentDelegate {
            override fun onTitleChange(s: GeckoSession, t: String?) { title = t ?: "" }
            override fun onCrash(s: GeckoSession) { if (isPopup) host.closePopup() else host.onEngineCrash("當掉") }
            override fun onKill(s: GeckoSession) { if (isPopup) host.closePopup() else host.onEngineCrash("被系統收回") }
            override fun onCloseRequest(s: GeckoSession) { if (isPopup) host.closePopup() }
            override fun onFirstContentfulPaint(s: GeckoSession) { if (!isPopup) host.log("畫面出來了") }
        }
        session.navigationDelegate = object : GeckoSession.NavigationDelegate {
            override fun onCanGoBack(s: GeckoSession, canGoBack: Boolean) { canBack = canGoBack }
            override fun onLoadRequest(s: GeckoSession, request: GeckoSession.NavigationDelegate.LoadRequest): GeckoResult<AllowOrDeny>? {
                val u = request.uri
                // 叫你打開 App 的連結（intent://、market:// 之類）一律擋掉，留在網頁版
                val ok = u.startsWith("http") || u.startsWith("about:") || u.startsWith("data:") || u.startsWith("blob:") || u.startsWith("resource:")
                return GeckoResult.fromValue(if (ok) AllowOrDeny.ALLOW else AllowOrDeny.DENY)
            }
            override fun onNewSession(s: GeckoSession, uri: String): GeckoResult<GeckoSession>? {
                // 彈出視窗（例如 Google 登入）：用同一個帳號開，蓋在這一格上面。Gecko 會自己打開它
                val pop = GeckoPage(host, view.context, runtime, profile, desktop, isPopup = true)
                host.showPopup(pop)
                return GeckoResult.fromValue(pop.session)
            }
            override fun onLoadError(s: GeckoSession, uri: String?, error: WebRequestError): GeckoResult<String>? {
                if (!isPopup) host.onPageError("Gecko ${error.category}/${error.code}", uri)
                return null
            }
        }
        view.setViewBackend(GeckoView.BACKEND_TEXTURE_VIEW)   // 迷你浮窗要能縮放，所以用 TextureView
        if (!isPopup) {
            session.open(runtime)
            view.setSession(session)
        }
    }

    /** 彈出視窗：等 Gecko 把 session 打開之後再接上畫面 */
    fun attachPopupView() { if (session.isOpen) view.setSession(session) else view.post { attachPopupView() } }

    fun load(url: String) { session.loadUri(url) }
    fun reload() { session.reload() }
    /** 上一頁；沒有上一頁就回 false */
    fun goBack(): Boolean { if (!canBack) return false; session.goBack(); return true }

    fun close() {
        try { view.releaseSession() } catch (_: Exception) { }
        try { session.close() } catch (_: Exception) { }
    }
}
