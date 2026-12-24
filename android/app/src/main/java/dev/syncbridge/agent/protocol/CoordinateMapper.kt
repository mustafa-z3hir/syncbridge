package dev.syncbridge.agent.protocol

data class ScreenPoint(val x: Float, val y: Float)

object CoordinateMapper {
    fun mapNormalized(normX: Float, normY: Float, widthPx: Int, heightPx: Int): ScreenPoint {
        val w = widthPx.coerceAtLeast(1)
        val h = heightPx.coerceAtLeast(1)
        val cx = normX.coerceIn(0f, 1f)
        val cy = normY.coerceIn(0f, 1f)
        return ScreenPoint(
            x = cx * (w - 1).toFloat(),
            y = cy * (h - 1).toFloat(),
        )
    }
}
