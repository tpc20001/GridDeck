package com.tpc.griddeck

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Typeface
import android.view.MotionEvent
import android.view.View
import org.json.JSONArray
import kotlin.math.hypot

/**
 * 🎯 設定點擊位置用的圓點：看得到的點很小，正中心就是真正會點的地方。
 * 手指不會擋住圓點：
 *  ・按在圓點上往旁邊拉，圓點先不動；拉開約 2 公分後距離固定，圓點就隔著這段距離跟著手指走。
 *  ・直接按在圓點旁邊的空白處拖，也是隔著當下的距離跟著走。
 */
@SuppressLint("ViewConstructor", "ClickableViewAccessibility")
class MarkerLayer(ctx: Context, private val scale: () -> Float, private val moved: (Int, Double, Double) -> Unit) : View(ctx) {
    private class Dot(val name: String, val color: Int, val dx: Double, val dy: Double) { var x = 0f; var y = 0f }

    private val density = resources.displayMetrics.density
    private val leash = 126f * density   // 2 公分（1 吋＝160dp＝2.54 公分）
    private val onDot = 26f * density
    private val dots = ArrayList<Dot>()
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }
    private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply { textSize = 13f * density; typeface = Typeface.DEFAULT_BOLD }

    private var active = -1
    private var following = false
    private var offX = 0f; private var offY = 0f
    private var fx = 0f; private var fy = 0f

    init { visibility = GONE }

    fun show(json: String) {
        dots.clear(); active = -1
        val arr = JSONArray(json)
        for (i in 0 until arr.length()) {
            val o = arr.getJSONObject(i)
            val name = o.optString("name", "${i + 1}")
            val c = try { Color.parseColor(o.optString("color", "")) } catch (_: Exception) { if (name.endsWith("′")) Color.parseColor("#38BDF8") else Color.parseColor("#F43F5E") }
            dots.add(Dot(name, c, o.getDouble("dx"), o.getDouble("dy")))
        }
        place()
        visibility = if (dots.isEmpty()) GONE else VISIBLE
        invalidate()
    }

    fun clear() { dots.clear(); active = -1; visibility = GONE }

    private fun place() = dots.forEach { it.x = width - (it.dx * density).toFloat(); it.y = height - (it.dy * density).toFloat() }

    override fun onSizeChanged(w: Int, h: Int, ow: Int, oh: Int) { place() }

    override fun onDraw(c: Canvas) {
        val d = density
        for ((i, p) in dots.withIndex()) {
            if (i == active && !following) {   // 還沒拉到 2 公分：畫一條線，讓你知道拉了多遠
                line.color = Color.WHITE; line.strokeWidth = 1.5f * d; c.drawLine(p.x, p.y, fx, fy, line)
            }
            for (pass in 0..1) {               // 先畫黑邊再畫顏色，什麼底色都看得到
                line.color = if (pass == 0) Color.BLACK else p.color
                line.strokeWidth = (if (pass == 0) 4f else 2f) * d
                c.drawCircle(p.x, p.y, 8f * d, line)
                c.drawLine(p.x - 15 * d, p.y, p.x - 4 * d, p.y, line); c.drawLine(p.x + 4 * d, p.y, p.x + 15 * d, p.y, line)
                c.drawLine(p.x, p.y - 15 * d, p.x, p.y - 4 * d, line); c.drawLine(p.x, p.y + 4 * d, p.x, p.y + 15 * d, line)
            }
            fill.color = Color.WHITE; c.drawCircle(p.x, p.y, 1.8f * d, fill)
            val tx = if (p.x > width - 30 * d) p.x - 24 * d else p.x + 12 * d
            val ty = if (p.y < 26 * d) p.y + 24 * d else p.y - 12 * d
            text.style = Paint.Style.STROKE; text.strokeWidth = 3f * d; text.color = Color.BLACK; c.drawText(p.name, tx, ty, text)
            text.style = Paint.Style.FILL; text.color = Color.WHITE; c.drawText(p.name, tx, ty, text)
        }
    }

    // 視窗自己可能被縮放，所以位移用螢幕座標除以縮放
    private var rawX = 0f; private var rawY = 0f; private var baseX = 0f; private var baseY = 0f

    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (dots.isEmpty()) return false
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                rawX = e.rawX; rawY = e.rawY; baseX = e.x; baseY = e.y; fx = e.x; fy = e.y
                active = dots.indices.minByOrNull { hypot(dots[it].x - fx, dots[it].y - fy) } ?: return false
                val p = dots[active]
                following = hypot(p.x - fx, p.y - fy) > onDot
                offX = p.x - fx; offY = p.y - fy
            }
            MotionEvent.ACTION_MOVE -> {
                val p = dots.getOrNull(active) ?: return true
                val s = scale().let { if (it > 0) it else 1f }
                fx = baseX + (e.rawX - rawX) / s; fy = baseY + (e.rawY - rawY) / s
                if (!following && hypot(p.x - fx, p.y - fy) >= leash) { following = true; offX = p.x - fx; offY = p.y - fy }
                if (following) { p.x = (fx + offX).coerceIn(0f, width.toFloat()); p.y = (fy + offY).coerceIn(0f, height.toFloat()) }
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                val i = active; val p = dots.getOrNull(i)
                active = -1
                if (p != null && following) moved(i, r1((width - p.x) / density), r1((height - p.y) / density))
            }
        }
        invalidate()
        return true
    }

    private fun r1(v: Float) = Math.round(v * 10) / 10.0
}
