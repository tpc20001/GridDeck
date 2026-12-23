package com.tpc.griddeck

import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import org.json.JSONObject

/** 16 個格子程序輪流用；剛收掉的那個晚一點才再用（讓它先關乾淨） */
object HostPool {
    private val classes: Array<Class<out CellHostService>> = arrayOf(
        CellHost0::class.java, CellHost1::class.java, CellHost2::class.java, CellHost3::class.java,
        CellHost4::class.java, CellHost5::class.java, CellHost6::class.java, CellHost7::class.java,
        CellHost8::class.java, CellHost9::class.java, CellHost10::class.java, CellHost11::class.java,
        CellHost12::class.java, CellHost13::class.java, CellHost14::class.java, CellHost15::class.java)
    private val used = BooleanArray(classes.size)
    private val freedAt = LongArray(classes.size)

    fun acquire(): Int {
        var best = -1
        for (i in classes.indices) if (!used[i] && (best < 0 || freedAt[i] < freedAt[best])) best = i
        if (best >= 0) used[best] = true
        return best
    }
    fun release(i: Int) { if (i in used.indices) { used[i] = false; freedAt[i] = System.currentTimeMillis() } }
    fun cls(i: Int) = classes[i]
}

/**
 * 主程式這邊的「遙控器」：一格的 Firefox 跑在自己的程序（CellHostService）裡，
 * 這裡負責開、關、擺位置、送觸控，並把那邊的消息轉回 CellView。
 */
class RemoteCell(private val cell: CellView, private val ctx: Context) : ServiceConnection {
    private var idx = -1
    private var out: Messenger? = null
    private val pending = ArrayList<Message>()
    var alive = false; private set
    /** 那一格的小視窗建好了（建好之後，主控列視窗要重新疊到最上面） */
    var windowUp = false; private set
    private var bound = false
    private val evalCbs = HashMap<String, (String) -> Unit>()

    private val inbox = Messenger(Handler(Looper.getMainLooper()) { m -> try { onReply(m) } catch (e: Exception) { Lg.w("格子回報錯誤：${e.message}") }; true })

    companion object { /** 影片自動播放（設定） */ var autoplayOn = true }

    fun open(profile: String, url: String, desktop: Boolean, label: String, count: Int) {
        if (idx < 0) {
            idx = HostPool.acquire()
            if (idx < 0) { Lg.w("[${cell.slot}] 格子程序不夠用了"); return }
            bound = ctx.bindService(Intent(ctx, HostPool.cls(idx)), this, Context.BIND_AUTO_CREATE or Context.BIND_IMPORTANT)
            if (!bound) { Lg.w("[${cell.slot}] 開不了格子程序"); HostPool.release(idx); idx = -1; return }
        }
        alive = true
        autoplay(autoplayOn)   // 要在開網頁之前
        send(CellHostService.OPEN) { putString("profile", profile); putString("url", url); putBoolean("desktop", desktop); putString("tag", "${cell.slot + 1}") }
        label(label); count(count)
    }

    fun nav(url: String) = send(CellHostService.NAV) { putString("url", url) }
    fun reload() = send(CellHostService.RELOAD)
    fun back() = send(CellHostService.BACK)
    fun autoplay(on: Boolean) = send(CellHostService.AUTOPLAY) { putBoolean("on", on) }
    fun label(t: String) = send(CellHostService.LABEL) { putString("text", t) }
    fun count(n: Int) = send(CellHostService.COUNT) { putInt("n", n) }
    fun lock(on: Boolean) = send(CellHostService.LOCK) { putBoolean("on", on) }
    fun markers(json: String) = send(CellHostService.MARKERS) { putString("json", json) }
    fun hideMarkers() = send(CellHostService.HIDE_MARKERS)
    fun zoom(z: Float) = send(CellHostService.ZOOM) { putFloat("z", z) }
    fun touch(action: Int, x: Float, y: Float, down: Long) =
        send(CellHostService.TOUCH) { putInt("action", action); putFloat("x", x); putFloat("y", y); putLong("down", down) }

    private var lastLayout = ""

    /** 位置、大小沒變就不要重送：每送一次，那一格的視窗就會重排一次（閃爍的來源之一） */
    fun layout(x: Int, y: Int, w: Int, h: Int, scale: Float, visible: Boolean, focusable: Boolean, touchable: Boolean) {
        val key = "$x,$y,$w,$h,$scale,$visible,$focusable,$touchable"
        if (key == lastLayout || idx < 0) return
        lastLayout = key
        send(CellHostService.LAYOUT) {
            putInt("x", x); putInt("y", y); putInt("w", w); putInt("h", h); putFloat("scale", scale)
            putBoolean("visible", visible); putBoolean("focusable", focusable); putBoolean("touchable", touchable)
        }
    }

    fun eval(cb: (String) -> Unit) {
        val id = "e" + System.nanoTime()
        evalCbs[id] = cb
        send(CellHostService.EVAL) { putString("id", id) }
    }

    fun close() {
        if (idx < 0) return
        send(CellHostService.QUIT)
        alive = false
        val i = idx
        idx = -1
        out = null; pending.clear()
        if (bound) try { ctx.unbindService(this) } catch (_: Exception) { }
        bound = false
        HostPool.release(i)
    }

    private fun send(what: Int, fill: (Bundle.() -> Unit)? = null) {
        if (idx < 0) return
        val m = Message.obtain(null, what)
        if (fill != null) m.data = Bundle().apply(fill)
        m.replyTo = inbox
        val o = out
        if (o == null) { pending.add(m); return }
        try { o.send(m) } catch (e: Exception) { Lg.w("[${cell.slot}] 送不到格子程序：${e.message}") }
    }

    override fun onServiceConnected(name: ComponentName?, binder: IBinder?) {
        val o = Messenger(binder)
        out = o
        val list = ArrayList(pending); pending.clear()
        for (m in list) try { o.send(m) } catch (_: Exception) { }
        cell.syncRemote()
    }

    override fun onServiceDisconnected(name: ComponentName?) {
        out = null
        if (alive) {
            Lg.w("[${cell.slot}] 格子程序意外結束，重開這格")
            cell.onRemoteGone()
        }
    }

    private fun onReply(m: Message) {
        val b = m.data
        when (m.what) {
            CellHostService.R_START -> cell.onPageStart()
            CellHostService.R_PAGE -> if (b.getBoolean("ok")) cell.onPageStop(true) else cell.onPageError("", null)
            CellHostService.R_ACT -> cell.onActivity()
            CellHostService.R_MENU -> cell.menu()
            CellHostService.R_BACK -> cell.backKey()
            CellHostService.R_NOBACK -> cell.noBack()
            CellHostService.R_WIN -> { if (!windowUp) lastLayout = ""; windowUp = true; cell.windowUp() }
            CellHostService.R_MARKER -> cell.markerMoved(b.getInt("i"), b.getDouble("dx"), b.getDouble("dy"))
            CellHostService.R_EVAL -> evalCbs.remove(b.getString("id") ?: "")?.invoke(b.getString("text") ?: "")
            CellHostService.R_GONE -> { if (alive) cell.onRemoteGone() }
        }
    }

    @Suppress("unused")
    private fun info() = JSONObject().put("idx", idx).put("alive", alive)
}
