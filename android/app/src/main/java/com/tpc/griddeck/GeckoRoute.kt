package com.tpc.griddeck

import android.content.ComponentName
import android.content.Intent
import android.os.SystemClock
import org.mozilla.gecko.process.GeckoServiceChildProcess
import org.mozilla.gecko.process.GeckoServiceGpuProcess

/**
 * 每一格的 Firefox 要有「自己專用」的附屬程序（繪圖 gpu、工具 utility、網路 socket、影片外掛 gmplugin）。
 *
 * 為什麼：GeckoView 整個 App 只宣告一個 gpu／utility 服務。第二個 Firefox 核心去綁，會得到「忙碌中，屬於別的核心」，
 * 然後 GeckoProcessManager 會「無限重試」，每試一次就多送一個 Binder 給系統，
 * 十幾秒就超過上限，Android 用「Too many Binders sent to SYSTEM」把整個 App 收掉（V1.1.0～V1.1.5 跳回桌面的原因）。
 *
 * 做法：App 攔住格子程序的 bindService，把 GeckoChildProcessServices$gpu 換成這一格自己的 CellGpuN。
 * 網頁內容程序（tab0～tab39）本來就有 40 個、隨機挑，撞到會換一個，不用改。
 */
object GeckoRoute {
    private const val PREFIX = "org.mozilla.gecko.process.GeckoChildProcessServices$"
    private val mine = mapOf("gpu" to "CellGpu", "utility" to "CellUtl", "socket" to "CellSok", "gmplugin" to "CellGmp")

    /** 目前這個程序是第幾個格子程序（":c3" → 3）；不是格子程序＝-1 */
    var cellIndex = -1

    fun route(i: Intent): Intent {
        val cls = i.component?.className ?: return i
        if (cellIndex < 0 || !cls.startsWith(PREFIX)) return i
        val to = mine[cls.removePrefix(PREFIX)] ?: return i
        return Intent(i).setComponent(ComponentName(App.ctx.packageName, "com.tpc.griddeck.$to$cellIndex"))
    }

    // 保險：不管什麼原因，短時間內一直重綁就擋下來，不要再讓系統把整個 App 收掉
    private val recent = ArrayDeque<Long>()
    private var blockedLogged = false

    @Synchronized
    fun allow(i: Intent): Boolean {
        val cls = i.component?.className ?: return true
        if (cellIndex < 0 || !(cls.startsWith(PREFIX) || cls.startsWith("com.tpc.griddeck.Cell"))) return true
        val now = SystemClock.uptimeMillis()
        while (recent.isNotEmpty() && now - recent.first() > 10_000) recent.removeFirst()
        if (recent.size >= 200) {
            if (!blockedLogged) { blockedLogged = true; Lg.w("[格子程序 $cellIndex] Firefox 一直重連附屬程序（${cls.substringAfterLast('.')}），先擋下來") }
            return false
        }
        recent.addLast(now)
        return true
    }
}

class CellGpu0 : GeckoServiceGpuProcess()
class CellGpu1 : GeckoServiceGpuProcess()
class CellGpu2 : GeckoServiceGpuProcess()
class CellGpu3 : GeckoServiceGpuProcess()
class CellGpu4 : GeckoServiceGpuProcess()
class CellGpu5 : GeckoServiceGpuProcess()
class CellGpu6 : GeckoServiceGpuProcess()
class CellGpu7 : GeckoServiceGpuProcess()
class CellGpu8 : GeckoServiceGpuProcess()
class CellGpu9 : GeckoServiceGpuProcess()
class CellGpu10 : GeckoServiceGpuProcess()
class CellGpu11 : GeckoServiceGpuProcess()
class CellGpu12 : GeckoServiceGpuProcess()
class CellGpu13 : GeckoServiceGpuProcess()
class CellGpu14 : GeckoServiceGpuProcess()
class CellGpu15 : GeckoServiceGpuProcess()
class CellUtl0 : GeckoServiceChildProcess()
class CellUtl1 : GeckoServiceChildProcess()
class CellUtl2 : GeckoServiceChildProcess()
class CellUtl3 : GeckoServiceChildProcess()
class CellUtl4 : GeckoServiceChildProcess()
class CellUtl5 : GeckoServiceChildProcess()
class CellUtl6 : GeckoServiceChildProcess()
class CellUtl7 : GeckoServiceChildProcess()
class CellUtl8 : GeckoServiceChildProcess()
class CellUtl9 : GeckoServiceChildProcess()
class CellUtl10 : GeckoServiceChildProcess()
class CellUtl11 : GeckoServiceChildProcess()
class CellUtl12 : GeckoServiceChildProcess()
class CellUtl13 : GeckoServiceChildProcess()
class CellUtl14 : GeckoServiceChildProcess()
class CellUtl15 : GeckoServiceChildProcess()
class CellSok0 : GeckoServiceChildProcess()
class CellSok1 : GeckoServiceChildProcess()
class CellSok2 : GeckoServiceChildProcess()
class CellSok3 : GeckoServiceChildProcess()
class CellSok4 : GeckoServiceChildProcess()
class CellSok5 : GeckoServiceChildProcess()
class CellSok6 : GeckoServiceChildProcess()
class CellSok7 : GeckoServiceChildProcess()
class CellSok8 : GeckoServiceChildProcess()
class CellSok9 : GeckoServiceChildProcess()
class CellSok10 : GeckoServiceChildProcess()
class CellSok11 : GeckoServiceChildProcess()
class CellSok12 : GeckoServiceChildProcess()
class CellSok13 : GeckoServiceChildProcess()
class CellSok14 : GeckoServiceChildProcess()
class CellSok15 : GeckoServiceChildProcess()
class CellGmp0 : GeckoServiceChildProcess()
class CellGmp1 : GeckoServiceChildProcess()
class CellGmp2 : GeckoServiceChildProcess()
class CellGmp3 : GeckoServiceChildProcess()
class CellGmp4 : GeckoServiceChildProcess()
class CellGmp5 : GeckoServiceChildProcess()
class CellGmp6 : GeckoServiceChildProcess()
class CellGmp7 : GeckoServiceChildProcess()
class CellGmp8 : GeckoServiceChildProcess()
class CellGmp9 : GeckoServiceChildProcess()
class CellGmp10 : GeckoServiceChildProcess()
class CellGmp11 : GeckoServiceChildProcess()
class CellGmp12 : GeckoServiceChildProcess()
class CellGmp13 : GeckoServiceChildProcess()
class CellGmp14 : GeckoServiceChildProcess()
class CellGmp15 : GeckoServiceChildProcess()
