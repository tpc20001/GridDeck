package com.tpc.griddeck

import android.os.SystemClock
import android.view.MotionEvent
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.max
import kotlin.math.min

/**
 * 自動點擊引擎（原生計時，不受畫面更新影響）。
 * 介面送一份「工作」進來：哪一格、步驟、跑幾輪；這裡照表送觸控，跑完回報。
 * 全場最小間隔（minGap）：好幾格同時跑時，任兩下之間至少隔這麼久（防漏點／發牌用）。
 */
class Engine(private val svc: GridService) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val jobs = HashMap<Int, Job>()
    @Volatile var paused = false; private set
    var minGapMs = 0L
    private var lastTap = 0L
    private var pausedAt = 0L
    var pausedTotal = 0L; private set

    fun running(slot: Int) = jobs[slot]?.isActive == true
    fun anyRunning() = jobs.values.any { it.isActive }

    fun pauseAll(on: Boolean) {
        if (on == paused) return
        paused = on
        if (on) pausedAt = SystemClock.uptimeMillis() else pausedTotal += SystemClock.uptimeMillis() - pausedAt
        Lg.w(if (on) "自動點擊暫停（介入）" else "自動點擊繼續")
    }

    fun run(spec: JSONObject): Boolean {
        val slot = spec.getInt("slot")
        val cell = svc.overlay.cells[slot] ?: return false
        stop(slot)
        val steps = spec.optJSONArray("steps") ?: JSONArray()
        val rounds = spec.optInt("rounds", 1)
        val roundGap = spec.optDouble("roundGap", 0.0)
        val jitter = spec.optDouble("jitter", 0.0)
        val tag = spec.optString("tag", "")
        val job = scope.launch {
            var r = 0
            val start = cell.taps
            var ok = true
            try {
                while (isActive && (rounds <= 0 || r < rounds)) {
                    r++
                    svc.bridge.emit("round", JSONObject().put("slot", slot).put("round", r).put("tag", tag))
                    for (i in 0 until steps.length()) {
                        val s = steps.getJSONObject(i)
                        if (!s.optBoolean("enabled", true)) continue
                        svc.bridge.emit("step", JSONObject().put("slot", slot).put("step", i).put("round", r).put("tag", tag))
                        waitSec(s.optDouble("pre", 0.0))
                        val dx = s.optDouble("dx", 60.0); val dy = s.optDouble("dy", 60.0)
                        when (s.optString("mode", "click")) {
                            "repeat" -> {
                                val n = max(1, s.optInt("count", 1))
                                val gap = s.optDouble("interval", 0.1)
                                val rnd = s.optDouble("irand", 0.0)   // 隨機間隔（± 秒）
                                for (k in 0 until n) {
                                    if (k > 0) waitSec(if (rnd > 0) max(0.02, gap + (Math.random() * 2 - 1) * rnd) else gap)
                                    tap(cell, dx, dy, jitter, 0)
                                }
                            }
                            "hold" -> tap(cell, dx, dy, jitter, (s.optDouble("hold", 1.0) * 1000).toLong())
                            "double" -> { tap(cell, dx, dy, 0.0, 0); delay(70); tap(cell, dx, dy, 0.0, 0) }
                            "swipe" -> swipe(cell, dx, dy, s.optDouble("dx2", dx), s.optDouble("dy2", dy + 120), s.optDouble("hold", 0.4))
                            else -> tap(cell, dx, dy, jitter, 0)
                        }
                        waitSec(s.optDouble("post", 0.0))
                    }
                    if (rounds <= 0 || r < rounds) waitSec(roundGap)
                }
            } catch (e: CancellationException) {
                ok = false
                throw e
            } catch (e: Exception) {
                ok = false
                Lg.w("[$slot] 自動點擊錯誤：${e.message}")
            } finally {
                if (jobs[slot] === coroutineContext[Job]) jobs.remove(slot)
                svc.bridge.emit("done", JSONObject().put("slot", slot).put("rounds", r).put("ok", ok)
                    .put("taps", cell.taps - start).put("tag", tag))
                svc.bridge.onEngineChanged()
            }
        }
        jobs[slot] = job
        svc.bridge.onEngineChanged()
        return true
    }

    fun stop(slot: Int) { jobs.remove(slot)?.cancel() }

    fun stopAll() {
        val all = jobs.values.toList()
        jobs.clear()
        all.forEach { it.cancel() }
        if (paused) pauseAll(false)
    }

    fun shutdown() { stopAll(); scope.cancel() }

    /** 等幾秒；暫停（介入）中時間不算 */
    private suspend fun waitSec(sec: Double) {
        var left = (sec * 1000).toLong()
        while (left > 0) {
            if (paused) { delay(50); continue }
            val d = min(left, 50L)
            delay(d)
            left -= d
        }
    }

    /** 輪到才放行：暫停中等著；全場最小間隔用「預約」的方式排隊，先到先點 */
    private suspend fun gate() {
        while (paused) delay(50)
        if (minGapMs > 0) {
            val now = SystemClock.uptimeMillis()
            val next = lastTap + minGapMs
            if (now < next) { lastTap = next; delay(next - now) } else lastTap = now
        }
        while (paused) delay(50)
    }

    private suspend fun tap(cell: CellView, dx: Double, dy: Double, jitter: Double, holdMs: Long) {
        gate()
        val p = cell.point(dx, dy, jitter) ?: return
        val down = SystemClock.uptimeMillis()
        cell.touch(MotionEvent.ACTION_DOWN, p.first, p.second, down)
        if (holdMs > 0) delay(holdMs) else delay(12)
        cell.touch(MotionEvent.ACTION_UP, p.first, p.second, down)
        cell.addTap()
    }

    private suspend fun swipe(cell: CellView, dx: Double, dy: Double, dx2: Double, dy2: Double, sec: Double) {
        gate()
        val a = cell.point(dx, dy, 0.0) ?: return
        val b = cell.point(dx2, dy2, 0.0) ?: return
        val down = SystemClock.uptimeMillis()
        cell.touch(MotionEvent.ACTION_DOWN, a.first, a.second, down)
        val steps = max(4, (sec * 60).toInt())
        for (k in 1..steps) {
            delay(max(4L, (sec * 1000 / steps).toLong()))
            val t = k.toFloat() / steps
            cell.touch(MotionEvent.ACTION_MOVE, a.first + (b.first - a.first) * t, a.second + (b.second - a.second) * t, down)
        }
        cell.touch(MotionEvent.ACTION_UP, b.first, b.second, down)
        cell.addTap()
    }
}
