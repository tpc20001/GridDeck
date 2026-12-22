package com.tpc.griddeck

import android.content.Context
import org.mozilla.geckoview.AllowOrDeny
import org.mozilla.geckoview.GeckoResult
import org.mozilla.geckoview.GeckoRuntime
import org.mozilla.geckoview.GeckoSession
import org.mozilla.geckoview.GeckoSessionSettings
import org.mozilla.geckoview.GeckoView
import org.mozilla.geckoview.WebRequestError

/**
 * Firefox 核心（GeckoView）的一格網頁。
 * Google 不讓 App 內建的 Android WebView 登入；Firefox 是完整的瀏覽器，Google 允許用它登入。
 * 每個帳號一個 contextId（跟 Firefox 的「容器」一樣），登入資料互相分開，關掉再開也會記住。
 */
class GeckoPage(private val cell: CellView, ctx: Context, val profile: String, desktop: Boolean, isPopup: Boolean = false) {
    val session: GeckoSession
    val view: GeckoView = GeckoView(ctx)
    var title = ""; private set

    private val settings: GeckoSessionSettings = GeckoSessionSettings.Builder()
        .contextId(CellView.profileName(profile))
        .usePrivateMode(false)
        .useTrackingProtection(false)
        .userAgentMode(if (desktop) GeckoSessionSettings.USER_AGENT_MODE_DESKTOP else GeckoSessionSettings.USER_AGENT_MODE_MOBILE)
        .viewportMode(if (desktop) GeckoSessionSettings.VIEWPORT_MODE_DESKTOP else GeckoSessionSettings.VIEWPORT_MODE_MOBILE)
        .build()

    init {
        session = GeckoSession(settings)
        session.progressDelegate = object : GeckoSession.ProgressDelegate {
            override fun onPageStart(s: GeckoSession, url: String) { if (!isPopup) cell.onPageStart() }
            override fun onPageStop(s: GeckoSession, success: Boolean) { if (!isPopup) cell.onPageStop(success) }
            override fun onProgressChange(s: GeckoSession, progress: Int) { if (!isPopup) cell.onActivity() }
        }
        session.contentDelegate = object : GeckoSession.ContentDelegate {
            override fun onTitleChange(s: GeckoSession, t: String?) { title = t ?: "" }
            override fun onCrash(s: GeckoSession) { if (isPopup) cell.closePopup() else cell.onEngineCrash("當掉") }
            override fun onKill(s: GeckoSession) { if (isPopup) cell.closePopup() else cell.onEngineCrash("被系統收回") }
            override fun onCloseRequest(s: GeckoSession) { if (isPopup) cell.closePopup() }
        }
        session.navigationDelegate = object : GeckoSession.NavigationDelegate {
            override fun onLoadRequest(s: GeckoSession, request: GeckoSession.NavigationDelegate.LoadRequest): GeckoResult<AllowOrDeny>? {
                val u = request.uri
                // 叫你打開 App 的連結（intent://、market:// 之類）一律擋掉，留在網頁版
                val ok = u.startsWith("http") || u.startsWith("about:") || u.startsWith("data:") || u.startsWith("blob:") || u.startsWith("resource:")
                return GeckoResult.fromValue(if (ok) AllowOrDeny.ALLOW else AllowOrDeny.DENY)
            }
            override fun onNewSession(s: GeckoSession, uri: String): GeckoResult<GeckoSession>? {
                // 彈出視窗（例如 Google 登入）：用同一個帳號開，顯示在上面
                val pop = GeckoPage(cell, view.context, profile, desktop, isPopup = true)
                cell.showGeckoPopup(pop)
                return GeckoResult.fromValue(pop.session)
            }
            override fun onLoadError(s: GeckoSession, uri: String?, error: WebRequestError): GeckoResult<String>? {
                if (!isPopup) cell.onPageError("Gecko ${error.category}/${error.code}", uri)
                return null
            }
        }
        view.setViewBackend(GeckoView.BACKEND_TEXTURE_VIEW)   // 迷你浮窗要能縮放、淡入，所以用 TextureView
        if (!isPopup) {
            runtime(ctx)
            session.open(runtime(ctx))
            view.setSession(session)
        }
    }

    /** 彈出視窗：GeckoView 會自己把 session 打開，這裡只把畫面接上 */
    fun attachPopupView() { view.setSession(session) }

    fun load(url: String) { session.loadUri(url) }
    fun reload() { session.reload() }

    fun close() {
        try { view.releaseSession() } catch (_: Exception) { }
        try { session.close() } catch (_: Exception) { }
    }

    companion object {
        /** 整個 App 只能有一個 Firefox 核心 */
        fun runtime(ctx: Context): GeckoRuntime = GeckoRuntime.getDefault(ctx.applicationContext)

        fun clearData(ctx: Context, profile: String) {
            try { runtime(ctx).storageController.clearDataForSessionContext(CellView.profileName(profile)) } catch (e: Exception) { Lg.w("清除帳號資料失敗：${e.message}") }
        }
    }
}
